using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Assets;

// Safe for concurrent reads after construction; meant to run on a worker.
public sealed class GameMeshLibrary
{
    private const int NameProbeBytes = 260;
    private readonly string _dataDirectory;
    private readonly Dictionary<string, List<Entry>> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<int, ScenePointers> _scenes = new();
    private readonly object _gate = new();

    private GameMeshLibrary(string dataDirectory) => _dataDirectory = dataDirectory;

    private const string Builtins = "Resources/unity default resources";
    internal static string ResourcePath(string name) => name == "Library/unity default resources" ? Builtins : name;
    private static string AssetName(string path) => Path.GetFileName(path) == "unity default resources" ? Builtins : Path.GetFileName(path);

    public string UnityVersion { get; private set; } = "";
    public int MeshCount { get; private set; }
    public IReadOnlyList<string> Files { get; private set; } = Array.Empty<string>();

    public static GameMeshLibrary Open(string dataDirectory, IEnumerable<string> fileNames, string requiredUnityVersion, bool followReferences = true)
    {
        var library = new GameMeshLibrary(dataDirectory);
        var files = new List<string>();
        var direct = new HashSet<string>(fileNames, StringComparer.OrdinalIgnoreCase);
        var references = new Dictionary<string, HashSet<long>>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in direct) Index(name, null);
        foreach (var pair in references)
            if (!direct.Contains(pair.Key) && File.Exists(Path.Combine(dataDirectory, pair.Key))) Index(pair.Key, pair.Value);

        void Index(string fileName, HashSet<long>? wanted)
        {
            var path = Path.Combine(dataDirectory, fileName);
            var index = SerializedFileIndex.Read(path);
            // EFT ships the primitive library from a different 6000.5 patch. Keep the
            // version exception local to that exact built-in file and player pair.
            var builtin = fileName == Builtins && requiredUnityVersion == "6000.5.7f1" && index.UnityVersion == "6000.5.2f1";
            if (!builtin && !string.Equals(index.UnityVersion, requiredUnityVersion, StringComparison.Ordinal))
                throw new NotSupportedException(fileName + " was built by Unity " + index.UnityVersion + "; supported: " + requiredUnityVersion + ".");
            library.UnityVersion = requiredUnityVersion;
            files.Add(fileName);
            using var stream = SerializedFileIndex.OpenShared(path);
            var scene = followReferences && wanted == null && fileName.StartsWith("level", StringComparison.OrdinalIgnoreCase);
            // Unity stores large blocks of components consecutively. Seeking the file stream
            // for each 12-byte reference discards its buffer on some player runtimes.
            var page = new byte[65536];
            var pointer = new ByteReader(page);
            long start = -1;
            var length = 0;
            foreach (var info in index.Objects)
            {
                // 6000.5 player layout: MeshFilter and MeshCollider end in a 12-byte mesh PPtr.
                if (scene && ((info.ClassId == 33 && info.ByteSize == 24) || (info.ClassId == 64 && info.ByteSize == 64)))
                {
                    var offset = info.ByteStart + info.ByteSize - 12;
                    if (offset < start || offset + 12 > start + length)
                    {
                        stream.Position = start = offset;
                        length = stream.Read(page, 0, page.Length);
                        while (length < 12)
                        {
                            var read = stream.Read(page, length, page.Length - length);
                            if (read == 0) throw new EndOfStreamException(path);
                            length += read;
                        }
                    }
                    pointer.Position = (int)(offset - start);
                    var file = pointer.I32();
                    if (file <= 0 || file > index.Externals.Count) continue;
                    var external = ResourcePath(index.Externals[file - 1]);
                    var pathId = pointer.I64();
#if OFFLINE_TESTS
                    if (info.ClassId == 64) library._colliderRefs.Add((external, pathId));
#endif
                    if (!IsSharedFile(external)) continue;
                    if (direct.Contains(external)) continue;
                    if (!references.TryGetValue(external, out var ids)) references[external] = ids = new HashSet<long>();
                    ids.Add(pathId);
                    continue;
                }
                if (info.ClassId != SerializedFileIndex.ClassMesh || (wanted != null && !wanted.Contains(info.PathId))) continue;
                var name = MeshAssetReader.TryReadName(index.ReadObjectPrefix(stream, info, NameProbeBytes));
                if (name == null) continue;
                if (!library._byName.TryGetValue(name, out var list)) library._byName[name] = list = new List<Entry>(1);
                list.Add(new Entry(index.Path, info));
                library.MeshCount++;
            }
        }
        library.Files = files;
        return library;
    }

    private static bool IsSharedFile(string file)
    {
        if (file == "resources.assets" || file == Builtins) return true;
        if (!file.StartsWith("sharedassets", StringComparison.Ordinal) || !file.EndsWith(".assets", StringComparison.Ordinal) || file.Length <= 19) return false;
        for (var i = 12; i < file.Length - 7; i++)
            if (file[i] < '0' || file[i] > '9') return false;
        return true;
    }

    // Returns null if none or several match: ambiguity is never guessed.
    public MeshAsset? Load(string name, int vertexCount, int subMeshCount, out string detail, (Vec3 Center, Vec3 Extent)? bounds = null,
        (int Level, string Path, bool Collider)? address = null)
    {
        if (!_byName.TryGetValue(name, out var entries))
        {
            detail = "no mesh named " + name;
            return null;
        }
        var matches = new List<Entry>();
        foreach (var entry in entries)
        {
            try { if (!entry.Known) LoadEntry(entry, false); }
            catch (NotSupportedException error) { detail = error.Message; return null; }
            catch (FormatException error) { detail = error.Message; return null; }
            if (entry.VertexCount == vertexCount && entry.SubMeshCount == subMeshCount) matches.Add(entry);
        }
        if (matches.Count > 1 && bounds.HasValue)
        {
            // Match all six local AABB coordinates. Repeated indistinguishable names stay unresolved.
            var (center, extent) = bounds.Value;
            for (var i = matches.Count - 1; i >= 0; i--)
            {
                var box = matches[i].Bounds!;
                if (!((center - new Vec3(box[0], box[1], box[2])).Length < 0.001 &&
                      (extent - new Vec3(box[3], box[4], box[5])).Length < 0.001)) matches.RemoveAt(i);
            }
        }
        if (matches.Count > 1 && address.HasValue)
        {
            var (level, path, collider) = address.Value;
            var sceneName = "level" + level.ToString(System.Globalization.CultureInfo.InvariantCulture);
            lock (_gate)
            {
                if (!_scenes.TryGetValue(level, out var scene))
                {
                    foreach (var file in Files)
                        if (sceneName == file)
                        {
                            _scenes[level] = scene = new ScenePointers(Path.Combine(_dataDirectory, file));
                            break;
                        }
                }
                if (scene != null)
                {
                    var reference = scene.Find(path, collider);
                    foreach (var entry in matches)
                        if (entry.Info.PathId == reference.Id && AssetName(entry.File) == reference.File)
                        {
                            detail = "scene pointer";
                            return LoadEntry(entry);
                        }
                }
            }
        }
        var first = matches.Count > 0 ? LoadEntry(matches[0]) : null;
        for (var i = matches.Count - 1; i > 0; i--)
            if (first!.SameGeometry(LoadEntry(matches[i]))) matches.RemoveAt(i);
        if (matches.Count != 1)
        {
            detail = matches.Count + " of " + entries.Count + " meshes named " + name + " match vertices=" + vertexCount + " subMeshes=" + subMeshCount;
            return null;
        }
        detail = "ok";
        return first;
    }

#if OFFLINE_TESTS
    private readonly HashSet<(string, long)> _colliderRefs = new();

    public IEnumerable<MeshAsset> ColliderSamples()
    {
        foreach (var pair in _byName)
        {
            if (pair.Value.Count != 1 || pair.Key.IndexOf("collider", StringComparison.OrdinalIgnoreCase) < 0) continue;
            var entry = pair.Value[0];
            if (_colliderRefs.Contains((AssetName(entry.File), entry.Info.PathId))) yield return LoadEntry(entry);
        }
    }
#endif

    private MeshAsset LoadEntry(Entry entry, bool geometry = true)
    {
        lock (_gate)
        {
            var asset = entry.Loaded;
            if (asset == null)
            {
                using var input = SerializedFileIndex.OpenShared(entry.File, 1);
                asset = MeshAssetReader.Read(SerializedFileIndex.ReadExactly(input, entry.Info.ByteStart, checked((int)entry.Info.ByteSize)));
                entry.Loaded = asset;
            }
            if (geometry && asset.IsStreamed && asset.VertexData.Length == 0)
            {
                var resource = Path.Combine(_dataDirectory, Path.GetFileName(asset.StreamPath));
                using var stream = SerializedFileIndex.OpenShared(resource, 1);
                asset.AttachStreamedData(SerializedFileIndex.ReadExactly(stream, checked((long)asset.StreamOffset), checked((int)asset.StreamSize)));
            }
            return asset;
        }
    }

    private sealed class Entry
    {
        public Entry(string file, SerializedObjectInfo info)
        {
            File = file;
            Info = info;
        }

        public string File { get; }
        public SerializedObjectInfo Info { get; }
        // Known after the first read.
        public int VertexCount { get; private set; }
        public int SubMeshCount { get; private set; }
        public float[]? Bounds => Volatile.Read(ref _bounds);
        public bool Known => Bounds != null;

        private float[]? _bounds;
        private WeakReference<MeshAsset>? _loaded;

        // Weak, so meshes read only for comparison can be freed; they add up to several hundred MB per raid.
        public MeshAsset? Loaded
        {
            get => _loaded != null && _loaded.TryGetTarget(out var asset) ? asset : null;
            set
            {
                _loaded = new WeakReference<MeshAsset>(value!);
                VertexCount = value!.VertexCount;
                SubMeshCount = value.SubMeshes.Count;
                Volatile.Write(ref _bounds, value.LocalBoundsCenterExtent);
            }
        }
    }
}
