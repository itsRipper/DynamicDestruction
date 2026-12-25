using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using DynamicDestruction.Pure.Assets;
using DynamicDestruction.Pure.Discovery;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DynamicDestruction.World;

// Raid-start discovery of destructible slabs. The main thread snapshots every structural
// movement collider (layer 18, static, at least 1 m in two dimensions) with its shell object and world matrix;
// the worker reads their meshes from the game files, discovers slabs, applies the Enclosure boundary rule and
// builds definitions for every interior panel. Shells are addressed
// by key (ShellKey), not by hierarchy path, since paths are not unique in EFT scenes.
internal sealed class SurfaceCatalog
{
    private const int MovementLayer = 18;
    private TerrainCollider[] _terrain = Array.Empty<TerrainCollider>();
    private readonly List<(SlabCandidate Slab, WallDefinition Definition)> _outdoor = new();
    private Enclosure? _ground;

    private bool TerrainBelow(Vec3 p) => TerrainSupport.Below(_terrain, p);

    // Main thread after discovery. Use actual terrain hits, including terrain holes.
    public int IncludeOutdoor(List<WallDefinition> definitions)
    {
        var before = definitions.Count;
        Func<Vec3, bool> below = TerrainBelow;
        if (_ground != null)
            foreach (var (slab, definition) in _outdoor)
                if (_ground.Breakable(slab, below))
                {
                    WallMaterials.Apply(definition, WallMaterials.Concrete);
                    definitions.Add(definition);
                }
        _captures.Clear();
        _ground = null;
        _outdoor.Clear();
        _terrain = Array.Empty<TerrainCollider>();
        return definitions.Count - before;
    }

    private readonly Dictionary<string, Transform> _shells = new();

    private readonly struct Capture
    {
        public Capture(string shellKey, string mesh, int vertices, int subMeshes, Bounds bounds, Affine world, ulong instance, (int, string, bool) address)
        {
            ShellKey = shellKey;
            Mesh = mesh;
            Vertices = vertices;
            SubMeshes = subMeshes;
            Center = UnityMeshes.Vec(bounds.center);
            Extents = UnityMeshes.Vec(bounds.extents);
            World = world;
            Instance = instance;
            Address = address;
        }

        public string ShellKey { get; }
        public string Mesh { get; }
        public int Vertices { get; }
        public int SubMeshes { get; }
        public Vec3 Center { get; }
        public Vec3 Extents { get; }
        public ulong Instance { get; }
        public (int, string, bool) Address { get; }
        public Affine World { get; }
    }

    private readonly HashSet<string> _vehicleShells = new();
    private readonly HashSet<string> _masonry = new();
    private readonly List<Capture> _captures = new();

    public int ColliderCount => _captures.Count;
    public List<string> Files { get; } = new List<string>();
    public double CaptureMs { get; private set; }

    public static bool IsShellKey(string path) => path.StartsWith("dd:shell:", StringComparison.Ordinal);

    public Transform? Shell(string key) => _shells.TryGetValue(key, out var shell) ? shell : null;

    // Concrete or brick colliders mark a compact building module (a shaft, a basement room), not furniture.
    private static bool Masonry(Transform shell)
    {
        foreach (var ballistic in shell.GetComponentsInChildren<EFT.Ballistics.BallisticCollider>(true))
            if (WallMaterials.FromBallistic(ballistic.TypeOfMaterial.ToString()) is { } material && SurfacePolicy.Masonry(material))
                return true;
        return false;
    }

    public void CaptureScene(string dataDirectory, VehicleFilter vehicles)
    {
        var timer = Stopwatch.StartNew();
        _terrain = UnityEngine.Object.FindObjectsOfType<TerrainCollider>();
        var keys = new Dictionary<Transform, string>();
        var addresses = new Dictionary<ulong, (int, string, bool)>();
        foreach (var collider in UnityEngine.Object.FindObjectsOfType<MeshCollider>())
        {
            if (collider == null || !collider.enabled || collider.isTrigger || collider.sharedMesh == null) continue;
            var go = collider.gameObject;
            if (go.layer != MovementLayer || !go.activeInHierarchy || collider.attachedRigidbody != null) continue;
            var shell = collider.transform.parent;
            if (shell == null) continue;
            var size = collider.bounds.size;
            var sizes = new[] { size.x, size.y, size.z };
            Array.Sort(sizes);
            if (sizes[1] < DiscoveryOptions.CaptureSize) continue;
            if (!keys.TryGetValue(shell, out var key))
            {
                key = "dd:shell:" + keys.Count.ToString(CultureInfo.InvariantCulture);
                keys[shell] = key;
                _shells[key] = shell;
                if (sizes[2] < SurfacePolicy.BuildingSize && Masonry(shell)) _masonry.Add(key);
            }
            // Keep static vehicles in the spatial survey. Removing their faces
            // changes plane grouping and room support beyond the truck itself.
            var mesh = collider.sharedMesh;
            if (vehicles.Contains(collider, mesh))
            {
                key += ":vehicle";
                _vehicleShells.Add(key);
                _shells[key] = shell;
            }
            var id = EntityId.ToULong(mesh.GetEntityId());
            if (!addresses.TryGetValue(id, out var address)) addresses[id] = address = UnityMeshes.Address(collider);
            _captures.Add(new Capture(key, mesh.name, mesh.vertexCount, mesh.subMeshCount, mesh.bounds, UnityMeshes.Affine(collider.transform.localToWorldMatrix), id, address));
        }
        // Each built-in scene N has its objects in levelN and shared assets in sharedassetsN.assets.
        for (var index = 0; index < SceneManager.sceneCount; index++)
        {
            var scene = SceneManager.GetSceneAt(index);
            if (!scene.isLoaded || scene.buildIndex < 0) continue;
            foreach (var name in new[] { "sharedassets" + scene.buildIndex + ".assets", "level" + scene.buildIndex })
                if (File.Exists(Path.Combine(dataDirectory, name)) && !Files.Contains(name)) Files.Add(name);
        }
        CaptureMs = timer.Elapsed.TotalMilliseconds;
    }

    public List<WallDefinition> Discover(GameMeshLibrary library, string prefix, bool floors, List<WallDefinition> anchors,
        CancellationToken cancel, out string summary)
    {
        var timer = Stopwatch.StartNew();
        var meshes = new List<SurfaceMesh>();
        var cache = new Dictionary<ulong, MeshData?>();
        var missing = 0;
        foreach (var capture in _captures)
        {
            cancel.ThrowIfCancellationRequested();
            var key = capture.Instance;
            if (!cache.TryGetValue(key, out var data))
            {
                var asset = library.Load(capture.Mesh, capture.Vertices, capture.SubMeshes, out _,
                    (capture.Center, capture.Extents), capture.Address);
                try { data = asset != null ? MeshData.FromAsset(asset) : null; }
                catch (Exception error) when (error is ArgumentException or FormatException or NotSupportedException)
                {
                    data = null;
                }
                cache[key] = data;
            }
            if (data == null)
            {
                missing++;
                continue;
            }
            var mirrored = capture.World.Determinant < 0;
            var points = new List<Vec3>();
            foreach (var sub in data.SubMeshes)
                for (var t = 0; t + 2 < sub.Count; t += 3)
                {
                    var a = capture.World.Point(data.Position(sub[t]));
                    var b = capture.World.Point(data.Position(sub[t + 1]));
                    var c = capture.World.Point(data.Position(sub[t + 2]));
                    points.Add(a);
                    points.Add(mirrored ? c : b);
                    points.Add(mirrored ? b : c);
                }
            meshes.Add(new SurfaceMesh(capture.ShellKey, points));
        }
        var loadMs = timer.Elapsed.TotalMilliseconds;
        var stats = new DiscoveryStats();
        cancel.ThrowIfCancellationRequested();
        var found = SlabDiscovery.Find(meshes, DiscoveryOptions.Raid(), stats, cancel);
        cancel.ThrowIfCancellationRequested();
        var enclosure = Enclosure.Build(meshes);
        var compact = SurfacePolicy.CompactShells(meshes);
        var result = new List<WallDefinition>();
        var ids = new HashSet<string>();
        int exterior = 0, skippedFloors = 0, furniture = 0;
        foreach (var slab in found)
        {
            if (SurfacePolicy.VehiclePanel(slab, _vehicleShells)) continue;
            if (SurfacePolicy.FurniturePanel(slab, compact, _masonry)) { furniture++; continue; }
            var definition = SlabDefinitions.ToDefinition(slab, prefix);
            // Ids come from plane and corner; make the rare duplicate unique (the structure graph maps by id).
            var id = definition.WallId;
            for (var n = 2; !ids.Add(definition.WallId); n++) definition.WallId = id + "." + n.ToString(CultureInfo.InvariantCulture);
            // Exterior walls, roofs and switched-off floors stay intact but still carry load (anchors in
            // the structure graph).
            if (slab.Kind == SlabKind.Floor && !floors) { skippedFloors++; anchors.Add(definition); continue; }
            if (!enclosure.Breakable(slab))
            {
                exterior++;
                anchors.Add(definition);
                if (_terrain.Length > 0)
                {
                    _ground = enclosure;
                    _outdoor.Add((slab, definition));
                }
                continue;
            }
            // Until the fit at preparation measures it, a panel is concrete of its thickness (the most
            // common and the hardest of the usual materials: early impacts never over-damage it).
            WallMaterials.Apply(definition, WallMaterials.Concrete);
            result.Add(definition);
        }
        summary = string.Format(CultureInfo.InvariantCulture,
            "colliders={0} meshes={1} missing={2} loadMs={3:0} panels={4} kept={5} pendingOrProtected={6} floorsOff={7} furniture={8} ms={9:0} {10}",
            _captures.Count, cache.Count, missing, loadMs, found.Count, result.Count, exterior, skippedFloors, furniture, timer.Elapsed.TotalMilliseconds, stats);
        return result;
    }

}
