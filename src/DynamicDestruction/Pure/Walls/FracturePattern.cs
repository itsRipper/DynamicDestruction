using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Walls;

public sealed class FractureCell
{
    public FractureCell(int i, int j, ConvexPolygon2 polygon, double threshold)
    {
        I = i;
        J = j;
        Polygon = polygon;
        Centroid = polygon.Centroid();
        Area = polygon.Area;
        Threshold = threshold;
    }

    public int I { get; }
    public int J { get; }
    public long Key => Pack(I, J);
    public ConvexPolygon2 Polygon { get; }
    public Point2 Centroid { get; }
    public double Area { get; }
    // 0.8..1.2: ragged hole edges.
    public double Threshold { get; }

    public static long Pack(int i, int j) => ((long)i << 32) ^ (uint)j;
}

// The fixed irregular pattern a wall breaks along: sites on a jittered, row-staggered grid of Spacing seeded by
// the wall id; each cell is the site's Voronoi cell clipped to the wall region. Cells are built lazily (a hall
// wall has thousands) and cached; deterministic per wall, so replays and other clients break the same cells.
public sealed class FracturePattern
{
    private const double Jitter = 0.38;
    private readonly ConvexPolygon2 _region;
    private readonly ulong _seed;
    private readonly Dictionary<long, FractureCell?> _cells = new();
    private readonly Point2 _min;
    private readonly Point2 _max;

    public FracturePattern(ConvexPolygon2 region, double spacing, ulong seed)
    {
        if (spacing <= 0) throw new ArgumentException("Spacing must be positive.");
        _region = region;
        Spacing = spacing;
        _seed = seed;
        (_min, _max) = region.Bounds();
    }

    public double Spacing { get; }

    public Point2 Site(int i, int j)
    {
        var state = _seed ^ ((ulong)(uint)i * 0x9E3779B97F4A7C15UL) ^ ((ulong)(uint)j * 0xC2B2AE3D27D4EB4FUL);
        var ju = (Next(ref state) * 2 - 1) * Jitter;
        var jv = (Next(ref state) * 2 - 1) * Jitter;
        var stagger = (j & 1) == 0 ? 0 : 0.5;
        return new Point2((i + 0.5 + stagger + ju) * Spacing, (j + 0.5 + jv) * Spacing);
    }

    public FractureCell? Cell(int i, int j)
    {
        var key = FractureCell.Pack(i, j);
        if (_cells.TryGetValue(key, out var cached)) return cached;
        var site = Site(i, j);
        var reach = Spacing * 2.2;
        ConvexPolygon2? polygon = null;
        if (site.U > _min.U - reach && site.U < _max.U + reach && site.V > _min.V - reach && site.V < _max.V + reach)
        {
            polygon = ConvexPolygon2.Rectangle(site.U - reach, site.U + reach, site.V - reach, site.V + reach).Intersect(_region);
            for (var dj = -2; dj <= 2 && polygon != null; dj++)
                for (var di = -2; di <= 2 && polygon != null; di++)
                {
                    if (di == 0 && dj == 0) continue;
                    var other = Site(i + di, j + dj);
                    var direction = other - site;
                    // Half-plane of points closer to this site than to the other one.
                    polygon = polygon.ClipHalfPlane((site + other) * 0.5, direction);
                }
        }
        FractureCell? cell = null;
        if (polygon != null && polygon.Area > 1e-6)
        {
            var state = _seed ^ 0x5851F42D4C957F2DUL ^ ((ulong)(uint)i * 0xD6E8FEB86659FD93UL) ^ ((ulong)(uint)j * 0xA0761D6478BD642FUL);
            cell = new FractureCell(i, j, polygon, 0.8 + 0.4 * Next(ref state));
        }
        _cells[key] = cell;
        return cell;
    }

    public void CellsNear(Point2 centre, double radius, List<FractureCell> output)
    {
        output.Clear();
        var margin = radius + Spacing;
        var j0 = (int)Math.Floor((centre.V - margin) / Spacing);
        var j1 = (int)Math.Floor((centre.V + margin) / Spacing);
        var i0 = (int)Math.Floor((centre.U - margin) / Spacing) - 1;
        var i1 = (int)Math.Floor((centre.U + margin) / Spacing);
        for (var j = j0; j <= j1; j++)
            for (var i = i0; i <= i1; i++)
            {
                if ((Site(i, j) - centre).Length > margin) continue;
                var cell = Cell(i, j);
                if (cell != null) output.Add(cell);
            }
    }

    public IReadOnlyList<FractureCell> Neighbours(FractureCell cell)
    {
        if (_neighbours.TryGetValue(cell.Key, out var cached)) return cached;
        var list = new List<FractureCell>(8);
        for (var dj = -2; dj <= 2; dj++)
            for (var di = -2; di <= 2; di++)
            {
                if (di == 0 && dj == 0) continue;
                var other = Cell(cell.I + di, cell.J + dj);
                if (other != null && Touch(cell.Polygon, other.Polygon)) list.Add(other);
            }
        _neighbours[cell.Key] = list;
        return list;
    }

    private readonly Dictionary<long, List<FractureCell>> _neighbours = new();

    public static bool Touch(ConvexPolygon2 a, ConvexPolygon2 b)
    {
        var shared = 0;
        foreach (var p in a.Points)
            if (b.DistanceToOutline(p) < 1e-6) shared++;
        return shared >= 2;
    }

    public static ulong Seed(string wallId)
    {
        var hash = 14695981039346656037UL;
        foreach (var ch in wallId)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }
        return hash ^ 0x2545F4914F6CDD1DUL;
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
