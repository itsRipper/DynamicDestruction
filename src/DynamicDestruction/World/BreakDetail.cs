using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Logging;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure.Debris;
using DynamicDestruction.Pure.Geometry;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DynamicDestruction.World;

internal sealed class BreakDetail
{
    private const float Radius = 0.007f;
    private const int Sides = 5;

    private readonly ManualLogSource _log;
    private readonly Material? _rust;
    private readonly Dictionary<LiveWall, (GameObject Root, Mesh Rebar, Mesh Edges)> _walls = new();
    private readonly List<Vector3> _vertices = new();
    private readonly List<Vector3> _normals = new();
    private readonly List<Vector2> _uv = new();
    private readonly List<int> _triangles = new();
    private readonly (Vec3[] Positions, Vec3[] Normals, Point2[] Uvs)[] _shapes = new (Vec3[], Vec3[], Point2[])[DebrisPlanner.ShapeVariants];

    public BreakDetail(ManualLogSource log, Material? rust)
    {
        _log = log;
        _rust = rust;
        for (var i = 0; i < _shapes.Length; i++) _shapes[i] = ChunkShape.Generate(i, 0.7);
    }

    public bool Shows(LiveWall wall) => _walls.ContainsKey(wall);

    public void Apply(LiveWall wall, List<ConvexPolygon2> holes, Func<Vec3, bool> gone)
    {
        var reinforced = _rust != null && Rebar.Reinforced(wall.Definition);
        var crumbles = wall.DebrisMaterial != null && EdgeChunks.Crumbles(wall.Definition);
        if (!reinforced && !crumbles) return;
        var timer = Stopwatch.StartNew();
        var frame = wall.Frame;
        var blast = wall.LastBlast is Vector3 point ? UnityMeshes.Vec(point) : frame.World(new Point2(0, 0), -1);
        var bars = reinforced ? Rebar.Plan(wall.Definition, holes, blast, gone) : new List<Vec3[]>();
        var lumps = crumbles ? EdgeChunks.Plan(wall.Definition, holes, gone) : new List<EdgeChunk>();
        if (bars.Count == 0 && lumps.Count == 0)
        {
            Clear(wall);
            return;
        }
        if (!_walls.TryGetValue(wall, out var entry))
        {
            var root = new GameObject("DD_BreakDetail") { layer = DebrisPool.Layer };
            root.transform.position = UnityMeshes.Vector(frame.Origin);
            entry = (root, Part(root, "DD_Rebar", _rust), Part(root, "DD_EdgeChunks", wall.DebrisMaterial));
            _walls[wall] = entry;
        }
        // The wall's debris material is known once its first debris spawned.
        entry.Root.transform.GetChild(1).GetComponent<MeshRenderer>().sharedMaterial = wall.DebrisMaterial;
        var origin = entry.Root.transform.position;
        BuildBars(entry.Rebar, bars, origin);
        var rebarTriangles = _triangles.Count / 3;
        BuildLumps(entry.Edges, lumps, origin);
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_BREAK_DETAIL", ("wall", wall.Id), ("bars", bars.Count), ("lumps", lumps.Count),
            ("tris", rebarTriangles + _triangles.Count / 3), ("ms", timer.Elapsed.TotalMilliseconds)));
    }

    public void Clear(LiveWall wall)
    {
        if (!_walls.TryGetValue(wall, out var entry)) return;
        _walls.Remove(wall);
        Release(entry);
    }

    public void ClearAll()
    {
        foreach (var entry in _walls.Values) Release(entry);
        _walls.Clear();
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

    private void BuildLumps(Mesh mesh, List<EdgeChunk> lumps, Vector3 origin)
    {
        _vertices.Clear();
        _normals.Clear();
        _uv.Clear();
        _triangles.Clear();
        foreach (var lump in lumps)
        {
            var (positions, normals, uvs) = _shapes[lump.Shape];
            var rotation = Quaternion.Euler((float)lump.Euler.X, (float)lump.Euler.Y, (float)lump.Euler.Z);
            var centre = UnityMeshes.Vector(lump.Centre) - origin;
            var size = (float)lump.Size;
            for (var i = 0; i < positions.Length; i++)
            {
                _triangles.Add(_vertices.Count);
                _vertices.Add(centre + rotation * (UnityMeshes.Vector(positions[i]) * size));
                _normals.Add(rotation * UnityMeshes.Vector(normals[i]));
                // Same texel density as the wall (1 unit = 1 m), offset per lump.
                _uv.Add(new Vector2((float)uvs[i].U * size + centre.x, (float)uvs[i].V * size + centre.y));
            }
        }
        Upload(mesh);
    }

    private void BuildBars(Mesh mesh, List<Vec3[]> bars, Vector3 origin)
    {
        _vertices.Clear();
        _normals.Clear();
        _uv.Clear();
        _triangles.Clear();
        foreach (var bar in bars)
        {
            var along = 0f;
            for (var i = 0; i < bar.Length; i++)
            {
                var centre = UnityMeshes.Vector(bar[i]) - origin;
                var tangent = (UnityMeshes.Vector(bar[Math.Min(i + 1, bar.Length - 1)]) - UnityMeshes.Vector(bar[Math.Max(i - 1, 0)])).normalized;
                var side = Vector3.Cross(tangent, Mathf.Abs(tangent.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                var up = Vector3.Cross(side, tangent);
                if (i > 0) along += Vector3.Distance(UnityMeshes.Vector(bar[i]), UnityMeshes.Vector(bar[i - 1]));
                var ring = _vertices.Count;
                for (var s = 0; s <= Sides; s++)
                {
                    var angle = s * Mathf.PI * 2 / Sides;
                    var normal = side * Mathf.Cos(angle) + up * Mathf.Sin(angle);
                    _vertices.Add(centre + normal * Radius);
                    _normals.Add(normal);
                    _uv.Add(new Vector2(along * 4, s / (float)Sides));
                }
                if (i == 0) continue;
                var previous = ring - (Sides + 1);
                for (var s = 0; s < Sides; s++)
                {
                    _triangles.Add(previous + s);
                    _triangles.Add(ring + s);
                    _triangles.Add(previous + s + 1);
                    _triangles.Add(previous + s + 1);
                    _triangles.Add(ring + s);
                    _triangles.Add(ring + s + 1);
                }
            }
        }
        Upload(mesh);
    }

    private void Upload(Mesh mesh)
    {
        mesh.Clear();
        mesh.vertices = _vertices.ToArray();
        mesh.normals = _normals.ToArray();
        mesh.uv = _uv.ToArray();
        mesh.triangles = _triangles.ToArray();
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
    }
}
