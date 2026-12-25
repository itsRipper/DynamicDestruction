using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;

namespace DynamicDestruction.Pure.Debris;

// The grid is fixed in wall coordinates, so bars stay put while a hole grows.
public static class Rebar
{
    public const double Spacing = 0.2;
    public const double Cover = 0.045;
    public const double MinThickness = 0.12;
    private const double Embed = 0.03;

    public static bool Reinforced(WallDefinition wall) =>
        wall.Material == WallMaterials.Concrete.Key && wall.Thickness >= MinThickness;

    public static List<Vec3[]> Plan(WallDefinition wall, IReadOnlyList<ConvexPolygon2> holes, Vec3 blast, Func<Vec3, bool>? gone = null, int maxBars = 160)
    {
        var bars = new List<Vec3[]>();
        if (!Reinforced(wall) || holes.Count == 0) return bars;
        var frame = wall.Frame();
        var region = wall.RegionPolygon();
        var thickness = wall.Thickness;
        // Bars bend away from the blast, out of the far face.
        var away = frame.Depth(blast) < thickness / 2 ? 1.0 : -1.0;
        var layers = thickness >= 0.2 ? new[] { Cover, thickness - Cover } : new[] { thickness / 2 };
        double minU = double.MaxValue, minV = double.MaxValue, maxU = double.MinValue, maxV = double.MinValue;
        foreach (var hole in holes)
            foreach (var p in hole.Points)
            {
                minU = Math.Min(minU, p.U); maxU = Math.Max(maxU, p.U);
                minV = Math.Min(minV, p.V); maxV = Math.Max(maxV, p.V);
            }
        var seed = (int)(FracturePattern.Seed(wall.WallId) & 0x7fffffff);
        var spans = new List<(double A, double B)>();
        for (var layer = 0; layer < layers.Length; layer++)
            for (var axis = 0; axis < 2; axis++)
            {
                // Horizontal bars (along U) at fixed V, vertical bars at fixed U; the second layer is offset.
                var offset = layer * Spacing / 2;
                var (from, to) = axis == 0 ? (minV, maxV) : (minU, maxU);
                for (var k = (int)Math.Ceiling((from - offset) / Spacing); k * Spacing + offset <= to; k++)
                {
                    var at = k * Spacing + offset;
                    var origin = axis == 0 ? new Point2(0, at) : new Point2(at, 0);
                    var direction = axis == 0 ? new Point2(1, 0) : new Point2(0, 1);
                    Spans(holes, origin, direction, spans);
                    foreach (var (a, b) in spans)
                    {
                        if (b - a < 0.06) continue;
                        var random = new Random(seed ^ (layer * 7919 + axis * 104729 + k * 15485863) ^ (int)Math.Round(a * 50));
                        var depth = layers[layer];
                        Point2 At(double t) => origin + direction * t;
                        // A bar only comes out of concrete that is still there.
                        bool Held(double t) => EdgeChunks.Backed(region, holes, At(t)) && (gone == null || !gone(frame.World(At(t), depth)));
                        var fromA = Held(a - 0.03);
                        var fromB = Held(b + 0.03);
                        if (!fromA && !fromB) continue;
                        var length = b - a;
                        if (fromA && fromB && length < 0.5 && random.NextDouble() < 0.55)
                        {
                            // Intact: bowed out across the gap.
                            var bow = Math.Min(0.25, length * 0.35) * (0.4 + random.NextDouble() * 0.6) * away;
                            var points = new Vec3[7];
                            for (var i = 0; i < points.Length; i++)
                            {
                                var s = i / (double)(points.Length - 1);
                                var t = a - Embed + (length + 2 * Embed) * s;
                                points[i] = frame.World(At(t), depth + bow * Math.Sin(Math.PI * Clamp01((t - a) / length)));
                            }
                            bars.Add(points);
                        }
                        else
                        {
                            // Snapped: a stub from each edge, bent out of the concrete.
                            foreach (var end in new[] { -1, 1 })
                            {
                                if (random.NextDouble() < 0.15 || !(end < 0 ? fromA : fromB)) continue;
                                var start = end < 0 ? a : b;
                                var inward = -end;
                                var stub = Math.Min(length * 0.5, 0.08 + random.NextDouble() * 0.3);
                                var bend = (0.3 + random.NextDouble() * 0.9) * away;
                                var twist = (random.NextDouble() - 0.5) * 0.25;
                                var side = axis == 0 ? new Point2(0, 1) : new Point2(1, 0);
                                var points = new Vec3[6];
                                for (var i = 0; i < points.Length; i++)
                                {
                                    var s = i / (double)(points.Length - 1);
                                    var along = -Embed + (stub + Embed) * s;
                                    var free = Math.Max(0, along) / stub;
                                    var p = At(start + inward * along) + side * (twist * stub * free * free);
                                    points[i] = frame.World(p, depth + bend * stub * free * free);
                                }
                                bars.Add(points);
                            }
                        }
                        if (bars.Count >= maxBars) return bars;
                    }
                }
            }
        return bars;
    }

    public static void Spans(IReadOnlyList<ConvexPolygon2> holes, Point2 origin, Point2 direction, List<(double A, double B)> spans)
    {
        spans.Clear();
        foreach (var hole in holes)
        {
            double lo = double.MinValue, hi = double.MaxValue;
            for (var edge = 0; edge < hole.Count && lo < hi; edge++)
            {
                var start = hole.Signed(edge, origin);
                var rate = direction.Dot(hole.Outward(edge));
                if (Math.Abs(rate) < 1e-12)
                {
                    if (start > 0) hi = lo;
                    continue;
                }
                var t = -start / rate;
                if (rate > 0) hi = Math.Min(hi, t);
                else lo = Math.Max(lo, t);
            }
            if (hi - lo > 1e-6) spans.Add((lo, hi));
        }
        spans.Sort((x, y) => x.A.CompareTo(y.A));
        var merged = 0;
        for (var i = 0; i < spans.Count; i++)
        {
            if (merged > 0 && spans[i].A <= spans[merged - 1].B + 1e-6)
                spans[merged - 1] = (spans[merged - 1].A, Math.Max(spans[merged - 1].B, spans[i].B));
            else spans[merged++] = spans[i];
        }
        spans.RemoveRange(merged, spans.Count - merged);
    }

    private static double Clamp01(double x) => x < 0 ? 0 : x > 1 ? 1 : x;
}
