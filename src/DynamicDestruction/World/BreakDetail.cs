using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using BepInEx.Logging;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure.Debris;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DynamicDestruction.World;

internal sealed class BreakDetail
{
    private readonly ManualLogSource _log;
    private readonly RaidWork _work;
    private readonly Material? _rust;
    private readonly Dictionary<LiveWall, (GameObject Root, Mesh Rebar, Mesh Edges)> _walls = new();
    // The latest request per wall; an older one that finishes later is dropped.
    private readonly Dictionary<LiveWall, int> _requests = new();
    private int _request;
    private readonly (Vec3[] Positions, Vec3[] Normals, Point2[] Uvs)[] _shapes = new (Vec3[], Vec3[], Point2[])[DebrisPlanner.ShapeVariants];

    public BreakDetail(ManualLogSource log, RaidWork work, Material? rust)
    {
        _work = work;
        _log = log;
        _rust = rust;
        for (var i = 0; i < _shapes.Length; i++) _shapes[i] = ChunkShape.Generate(i, 0.7);
    }

    public bool Shows(LiveWall wall) => _requests.ContainsKey(wall);

    // sharing: open walls next to or across this one; what they removed holds nothing here.
    public void Apply(LiveWall wall, IReadOnlyList<ConvexPolygon2> shown, IReadOnlyList<LiveWall> sharing)
    {
        var definition = wall.Definition;
        var reinforced = _rust != null && Rebar.Reinforced(definition);
        var crumbles = wall.DebrisMaterial != null && EdgeChunks.Crumbles(definition);
        if (!reinforced && !crumbles) return;
        var request = _requests[wall] = ++_request;
        var frame = wall.Frame;
        var blast = wall.LastBlast is Vector3 point ? UnityMeshes.Vec(point) : frame.World(new Point2(0, 0), -1);
        var holes = new List<ConvexPolygon2>(shown);
        var open = new List<(WallDefinition Definition, WallFrame Frame, List<ConvexPolygon2> Holes)>(sharing.Count);
        foreach (var other in sharing) open.Add((other.Definition, other.Frame, new List<ConvexPolygon2>(other.ShownHoles)));
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var timer = Stopwatch.StartNew();
                bool Gone(Vec3 world)
                {
                    foreach (var other in open)
                        if (SharedSlab.OpenAt(other.Definition, other.Frame, other.Holes, world)) return true;
                    return false;
                }
                var bars = ShapeMesh.Bars(reinforced ? Rebar.Plan(definition, holes, blast, Gone) : new List<Vec3[]>(), frame.Origin);
                var lumps = ShapeMesh.Lumps(crumbles ? EdgeChunks.Plan(definition, holes, Gone) : new List<EdgeChunk>(), _shapes, frame.Origin);
                var workerMs = timer.Elapsed.TotalMilliseconds;
                _work.Post(() =>
                {
                    if (_requests.TryGetValue(wall, out var latest) && latest == request) Show(wall, frame.Origin, bars, lumps, workerMs);
                });
            }
            catch (Exception error) { _log.LogError(TraceLine.Format("DD_BREAK_DETAIL_FAILED", ("wall", definition.WallId), ("error", error))); }
        });
    }

    private void Show(LiveWall wall, Vec3 origin, ShapeMesh bars, ShapeMesh lumps, double workerMs)
    {
        var timer = Stopwatch.StartNew();
        if (bars.Triangles.Count == 0 && lumps.Triangles.Count == 0)
        {
            Clear(wall);
            return;
        }
        if (!_walls.TryGetValue(wall, out var entry))
        {
            var root = new GameObject("DD_BreakDetail") { layer = DebrisPool.Layer };
            root.transform.position = UnityMeshes.Vector(origin);
            entry = (root, Part(root, "DD_Rebar", _rust), Part(root, "DD_EdgeChunks", wall.DebrisMaterial));
            _walls[wall] = entry;
        }
        // The wall's debris material is known once its first debris spawned.
        entry.Root.transform.GetChild(1).GetComponent<MeshRenderer>().sharedMaterial = wall.DebrisMaterial;
        UnityMeshes.Fill(entry.Rebar, bars);
        UnityMeshes.Fill(entry.Edges, lumps);
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_BREAK_DETAIL", ("wall", wall.Id), ("tris", (bars.Triangles.Count + lumps.Triangles.Count) / 3),
            ("workerMs", workerMs), ("ms", timer.Elapsed.TotalMilliseconds)));
    }

    public void Clear(LiveWall wall)
    {
        _requests.Remove(wall);
        if (!_walls.TryGetValue(wall, out var entry)) return;
        _walls.Remove(wall);
        Release(entry);
    }

    public void ClearAll()
    {
        foreach (var entry in _walls.Values) Release(entry);
        _walls.Clear();
        _requests.Clear();
    }

    private static void Release((GameObject Root, Mesh Rebar, Mesh Edges) entry)
    {
        if (entry.Root != null) Object.Destroy(entry.Root);
        if (entry.Rebar != null) Object.Destroy(entry.Rebar);
        if (entry.Edges != null) Object.Destroy(entry.Edges);
    }

    private static Mesh Part(GameObject root, string name, Material? material)
    {
        var go = new GameObject(name) { layer = root.layer };
        go.transform.SetParent(root.transform, false);
        var mesh = new Mesh { name = name };
        mesh.MarkDynamic();
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        go.AddComponent<MeshRenderer>().sharedMaterial = material;
        return mesh;
    }
}
