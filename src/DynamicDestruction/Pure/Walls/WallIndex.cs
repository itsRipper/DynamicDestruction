using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Walls;

// Uniform grid over world-space boxes; each box is filed under every bucket it overlaps. Built once per raid,
// read on the main thread.
public sealed class WallIndex
{
    private readonly double _bucket;
    private readonly Dictionary<(int, int, int), List<int>> _buckets = new();
    private readonly List<(Vec3 Min, Vec3 Max)> _boxes = new();
    private int[] _stamp = new int[0];
    private int _stampId;

    public WallIndex(double bucket = 8.0) => _bucket = bucket;

    public int Count => _boxes.Count;

    public void Clear()
    {
        _buckets.Clear();
        _boxes.Clear();
    }

    public int Add(Vec3 min, Vec3 max)
    {
        _boxes.Add((min, max));
        File(_boxes.Count - 1);
        return _boxes.Count - 1;
    }

    // Buckets of the old box keep the id: a query checks the box itself.
    public void Move(int id, Vec3 min, Vec3 max)
    {
        _boxes[id] = (min, max);
        File(id);
    }

    private void File(int id)
    {
        var (min, max) = _boxes[id];
        var (i0, j0, k0) = Cell(min);
        var (i1, j1, k1) = Cell(max);
        for (var i = i0; i <= i1; i++)
            for (var j = j0; j <= j1; j++)
                for (var k = k0; k <= k1; k++)
                {
                    if (!_buckets.TryGetValue((i, j, k), out var list)) _buckets[(i, j, k)] = list = new List<int>(4);
                    list.Add(id);
                }
    }

    public static (Vec3 Min, Vec3 Max) Bounds(WallDefinition definition, double margin = 0)
    {
        var frame = definition.Frame();
        var (lo, hi) = definition.RegionPolygon().Bounds();
        var min = new Vec3(double.MaxValue, double.MaxValue, double.MaxValue);
        var max = new Vec3(double.MinValue, double.MinValue, double.MinValue);
        for (var corner = 0; corner < 8; corner++)
        {
            var p = frame.World(new Point2((corner & 1) == 0 ? lo.U : hi.U, (corner & 2) == 0 ? lo.V : hi.V), (corner & 4) == 0 ? 0 : definition.Thickness);
            min = new Vec3(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y), Math.Min(min.Z, p.Z));
            max = new Vec3(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y), Math.Max(max.Z, p.Z));
        }
        var grow = new Vec3(margin, margin, margin);
        return (min - grow, max + grow);
    }

    public void Query(Vec3 point, double radius, List<int> result)
    {
        result.Clear();
        if (_stamp.Length < _boxes.Count) _stamp = new int[_boxes.Count];
        _stampId++;
        var reach = new Vec3(radius, radius, radius);
        var (i0, j0, k0) = Cell(point - reach);
        var (i1, j1, k1) = Cell(point + reach);
        for (var i = i0; i <= i1; i++)
            for (var j = j0; j <= j1; j++)
                for (var k = k0; k <= k1; k++)
                {
                    if (!_buckets.TryGetValue((i, j, k), out var list)) continue;
                    foreach (var id in list)
                    {
                        if (_stamp[id] == _stampId) continue;
                        _stamp[id] = _stampId;
                        if (Distance(_boxes[id], point) <= radius) result.Add(id);
                    }
                }
        result.Sort();
    }

    private static double Distance((Vec3 Min, Vec3 Max) box, Vec3 p)
    {
        var dx = Math.Max(0, Math.Max(box.Min.X - p.X, p.X - box.Max.X));
        var dy = Math.Max(0, Math.Max(box.Min.Y - p.Y, p.Y - box.Max.Y));
        var dz = Math.Max(0, Math.Max(box.Min.Z - p.Z, p.Z - box.Max.Z));
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    private (int, int, int) Cell(Vec3 p) =>
        ((int)Math.Floor(p.X / _bucket), (int)Math.Floor(p.Y / _bucket), (int)Math.Floor(p.Z / _bucket));
}
