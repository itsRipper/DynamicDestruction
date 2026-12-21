using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Debris;

// Acquiring when all slots are live recycles the oldest, so physics cost never exceeds the budget.
public sealed class DebrisSlots
{
    private readonly double[] _expires;
    private readonly double[] _spawned;
    private readonly bool[] _live;

    public DebrisSlots(int capacity)
    {
        if (capacity < 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _expires = new double[capacity];
        _spawned = new double[capacity];
        _live = new bool[capacity];
    }

    public int Capacity => _live.Length;
    public int LiveCount { get; private set; }
    public int Recycled { get; private set; }

    public bool IsLive(int slot) => _live[slot];
    public double Expires(int slot) => _expires[slot];

    public int Acquire(double now, double lifetime)
    {
        var slot = -1;
        var oldest = -1;
        for (var index = 0; index < _live.Length; index++)
        {
            if (!_live[index]) { slot = index; break; }
            if (oldest < 0 || _spawned[index] < _spawned[oldest]) oldest = index;
        }
        if (slot < 0)
        {
            if (oldest < 0) return -1;
            slot = oldest;
            Recycled++;
        }
        else LiveCount++;
        _live[slot] = true;
        _spawned[slot] = now;
        _expires[slot] = now + lifetime;
        return slot;
    }

    public void Extend(int slot, double expires)
    {
        if (_live[slot]) _expires[slot] = expires;
    }

    public void Release(int slot)
    {
        if (!_live[slot]) return;
        _live[slot] = false;
        LiveCount--;
    }

    public void Expired(double now, List<int> into)
    {
        for (var index = 0; index < _live.Length; index++)
            if (_live[index] && _expires[index] <= now) into.Add(index);
    }
}

// Convex on purpose: the collider is a convex mesh collider of exactly this mesh, so what is drawn is what rests
// on the floor (a larger box collider made chunks hover).
public static class ChunkShape
{
    public static (Vec3[] Positions, Vec3[] Normals, Point2[] Uvs) Generate(int variant, double flatness)
    {
        var state = 0xA0761D6478BD642FUL * (ulong)(variant + 1);
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var points = new List<Vec3>(10);
            for (var index = 0; index < 8; index++)
            {
                var x = ((index & 1) == 0 ? -0.5 : 0.5) * (0.75 + 0.5 * Next(ref state));
                var y = ((index & 2) == 0 ? -0.5 : 0.5) * flatness * (0.75 + 0.5 * Next(ref state));
                var z = ((index & 4) == 0 ? -0.5 : 0.5) * (0.75 + 0.5 * Next(ref state));
                points.Add(new Vec3(x, y, z));
            }
            // Two bulges on random side faces break the box silhouette.
            for (var bulge = 0; bulge < 2; bulge++)
            {
                var angle = Next(ref state) * Math.PI * 2;
                var radius = 0.55 + 0.2 * Next(ref state);
                points.Add(new Vec3(Math.Cos(angle) * radius, (Next(ref state) - 0.5) * flatness * 0.6, Math.Sin(angle) * radius));
            }
            var hull = Hull(points);
            if (hull == null) continue;
            var positions = new List<Vec3>(hull.Count * 3);
            var normals = new List<Vec3>(hull.Count * 3);
            var uvs = new List<Point2>(hull.Count * 3);
            foreach (var (a, b, c) in hull) Triangle(points[a], points[b], points[c], positions, normals, uvs);
            return (positions.ToArray(), normals.ToArray(), uvs.ToArray());
        }
        throw new InvalidOperationException("no chunk hull");
    }

    // Brute force: a triangle is a face when every other point lies behind it. Null when the result is not a closed
    // surface (coplanar input).
    public static List<(int, int, int)>? Hull(IReadOnlyList<Vec3> points)
    {
        var faces = new List<(int, int, int)>();
        var centre = new Vec3(0, 0, 0);
        foreach (var p in points) centre = centre + p * (1.0 / points.Count);
        for (var i = 0; i < points.Count; i++)
            for (var j = i + 1; j < points.Count; j++)
                for (var k = j + 1; k < points.Count; k++)
                {
                    var normal = (points[j] - points[i]).Cross(points[k] - points[i]);
                    var length = normal.Length;
                    if (length < 1e-9) continue;
                    normal = normal * (1 / length);
                    var above = 0;
                    var below = 0;
                    for (var m = 0; m < points.Count; m++)
                    {
                        if (m == i || m == j || m == k) continue;
                        var side = normal.Dot(points[m] - points[i]);
                        if (side > 1e-9) above++;
                        else if (side < -1e-9) below++;
                        else { above++; below++; } // coplanar fourth point: ambiguous face
                    }
                    if (above > 0 && below > 0) continue;
                    // Outward = away from the centre.
                    faces.Add(normal.Dot(points[i] - centre) > 0 ? (i, j, k) : (i, k, j));
                }
        // Closed 2-manifold: every directed edge exactly once, and its reverse exactly once.
        var edges = new HashSet<(int, int)>();
        foreach (var (a, b, c) in faces)
            foreach (var edge in new[] { (a, b), (b, c), (c, a) })
                if (!edges.Add(edge)) return null;
        foreach (var (from, to) in edges)
            if (!edges.Contains((to, from))) return null;
        return faces.Count >= 4 ? faces : null;
    }

    private static void Triangle(Vec3 a, Vec3 b, Vec3 c, List<Vec3> positions, List<Vec3> normals, List<Point2> uvs)
    {
        // Unity's front-face normal (as Mesh.RecalculateNormals) is (b - a) x (c - a): make it point outwards.
        var normal = (b - a).Cross(c - a);
        if (normal.Dot(a + b + c) < 0)
        {
            (b, c) = (c, b);
            normal = -normal;
        }
        normal = normal.Normalized();
        foreach (var p in new[] { a, b, c })
        {
            positions.Add(p);
            normals.Add(normal);
            // Box projection along the dominant normal axis.
            var ax = Math.Abs(normal.X);
            var ay = Math.Abs(normal.Y);
            var az = Math.Abs(normal.Z);
            uvs.Add(ax >= ay && ax >= az ? new Point2(p.Z, p.Y) : ay >= az ? new Point2(p.X, p.Z) : new Point2(p.X, p.Y));
        }
    }

    private static double Next(ref ulong state)
    {
        state += 0x9E3779B97F4A7C15UL;
        var z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (z >> 11) * (1.0 / (1UL << 53));
    }
}
