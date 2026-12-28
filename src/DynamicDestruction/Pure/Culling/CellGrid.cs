using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Culling;

// Baked culling cells by position: a wall reads the few around it instead of all 200,000.
public sealed class CellGrid
{
    private const double Size = 8;
    // Bigger cells are listed apart, or one of them would widen every query.
    private const double LargeRadius = 8;

    private readonly Dictionary<(int, int, int), List<int>> _buckets = new();
    private readonly List<int> _large = new();
    private double _reach;

    public void Add(int id, Vec3 centre, double radius)
    {
        if (radius > LargeRadius)
        {
            _large.Add(id);
            return;
        }
        _reach = Math.Max(_reach, radius);
        var key = (Bucket(centre.X), Bucket(centre.Y), Bucket(centre.Z));
        if (!_buckets.TryGetValue(key, out var bucket)) _buckets[key] = bucket = new List<int>();
        bucket.Add(id);
    }

    // Every cell that may touch the box, each once; the caller tests them exactly.
    public void Query(Vec3 min, Vec3 max, List<int> result)
    {
        result.Clear();
        result.AddRange(_large);
        for (var x = Bucket(min.X - _reach); x <= Bucket(max.X + _reach); x++)
            for (var y = Bucket(min.Y - _reach); y <= Bucket(max.Y + _reach); y++)
                for (var z = Bucket(min.Z - _reach); z <= Bucket(max.Z + _reach); z++)
                    if (_buckets.TryGetValue((x, y, z), out var bucket)) result.AddRange(bucket);
    }

    private static int Bucket(double value) => (int)Math.Floor(value / Size);
}
