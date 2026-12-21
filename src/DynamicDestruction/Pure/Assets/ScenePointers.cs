using System;
using System.Collections.Generic;
using System.IO;

namespace DynamicDestruction.Pure.Assets;

// Fallback for meshes that share name, counts and bounds. Only used for indexed built-in
// levels. A repeated hierarchy path is usable only if every candidate points at the same mesh.
internal sealed class ScenePointers
{
    private readonly Dictionary<(string, bool), (string File, long Id)> _targets = new();

    public (string File, long Id) Find(string path, bool collider) =>
        _targets.TryGetValue((path, collider), out var result) ? result : default;

    public ScenePointers(string path)
    {
        var index = SerializedFileIndex.Read(path);
        using var stream = SerializedFileIndex.OpenShared(path);
        var names = new Dictionary<long, string>();
        var parents = new Dictionary<long, long>();
        var transforms = new Dictionary<long, long>();
        var links = new List<(long Owner, bool Collider, string File, long Mesh)>();
        // Records can appear in any order. Read the component tables with a sliding buffer.
        var page = new byte[65536];
        var cursor = new ByteReader(page);
        long start = -1;
        var length = 0;
        foreach (var info in index.Objects)
        {
            if (info.ClassId != 1 && info.ClassId != 4 && !(info.ClassId == 33 && info.ByteSize == 24)
                && !(info.ClassId == 64 && info.ByteSize == 64)) continue;
            if (info.ByteSize > page.Length) continue;
            if (info.ByteStart < start || info.ByteStart + info.ByteSize > start + length)
            {
                stream.Position = start = info.ByteStart;
                length = stream.Read(page, 0, page.Length);
                while (length < info.ByteSize)
                {
                    var read = stream.Read(page, length, page.Length - length);
                    if (read == 0) throw new EndOfStreamException(path);
                    length += read;
                }
            }
            var offset = (int)(info.ByteStart - start);
            cursor.Position = offset;
            if (info.ClassId == 1)
            {
                var count = cursor.I32();
                var at = 8L + 12L * count;
                if (count < 0 || at + 4 > info.ByteSize) continue;
                cursor.Position = offset + (int)at;
                var size = cursor.I32();
                if (size >= 0 && at + 4 + size <= info.ByteSize)
                    names[info.PathId] = System.Text.Encoding.UTF8.GetString(page, cursor.Position, size);
                continue;
            }
            if (info.ByteSize < 24 || cursor.I32() != 0) continue;
            var owner = cursor.I64();
            cursor.Position = offset + (int)info.ByteSize - 12;
            var file = cursor.I32();
            var reference = cursor.I64();
            if (info.ClassId == 4)
            {
                if (file != 0) continue;
                transforms[info.PathId] = owner;
                parents[owner] = reference;
            }
            else if (file > 0 && file <= index.Externals.Count)
                links.Add((owner, info.ClassId == 64, GameMeshLibrary.ResourcePath(index.Externals[file - 1]), reference));
        }
        var paths = new Dictionary<long, string>();
        string? Resolve(long owner, int depth)
        {
            if (depth > 128) return null;
            if (paths.TryGetValue(owner, out var cached)) return cached;
            if (!names.TryGetValue(owner, out var name) || !parents.TryGetValue(owner, out var parent)) return null;
            if (parent == 0) return name;
            if (!transforms.TryGetValue(parent, out var ancestor)) return null;
            var prefix = Resolve(ancestor, depth + 1);
            if (prefix == null) return null;
            return paths[owner] = prefix + "/" + name;
        }
        foreach (var link in links)
        {
            var hierarchy = Resolve(link.Owner, 0);
            if (hierarchy == null) continue;
            var key = (hierarchy, link.Collider);
            var target = (link.File, link.Mesh);
            if (_targets.TryGetValue(key, out var old) && !old.Equals(target)) _targets[key] = default;
            else _targets[key] = target;
        }
    }
}
