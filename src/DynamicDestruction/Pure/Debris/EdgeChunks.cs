using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;

namespace DynamicDestruction.Pure.Debris;

public readonly struct EdgeChunk
{
    public EdgeChunk(Vec3 centre, double size, Vec3 euler, int shape)
    {
        Centre = centre;
        Size = size;
        Euler = euler;
        Shape = shape;
    }

    public Vec3 Centre { get; }
    public double Size { get; }
    // Euler degrees in Unity's order.
    public Vec3 Euler { get; }
    public int Shape { get; }
}

// Only where wall is left behind the edge: edges between pieces of one opening and at the panel's border lie in the air.
// gone: material another panel of the same slab already removed.
public static class EdgeChunks
{
    public static bool Crumbles(WallDefinition wall) =>
        wall.Material is "concrete" or "brick" or "plaster" && wall.Thickness >= 0.06;

    public static List<EdgeChunk> Plan(WallDefinition wall, IReadOnlyList<ConvexPolygon2> holes, Func<Vec3, bool>? gone = null, int maxChunks = 220)
    {
        var chunks = new List<EdgeChunk>();
        if (!Crumbles(wall) || holes.Count == 0) return chunks;
        var frame = wall.Frame();
        var region = wall.RegionPolygon();
        var thickness = wall.Thickness;
        var brick = wall.Material == "brick";
        var baseSize = Math.Min(0.16, Math.Max(0.05, thickness * 0.45)) * (brick ? 1.2 : 1);
        var spacing = baseSize * 1.1;
        var rows = Math.Max(1, (int)Math.Round(thickness / (baseSize * 1.2)));
        var seed = (int)(FracturePattern.Seed(wall.WallId) & 0x7fffffff);
        for (var h = 0; h < holes.Count; h++)
        {
            var hole = holes[h];
            for (var e = 0; e < hole.Count; e++)
            {
                var a = hole[e];
                var b = hole[(e + 1) % hole.Count];
                var length = (b - a).Length;
                if (length < 1e-6) continue;
                var steps = Math.Max(1, (int)(length / spacing));
                var inward = hole.Outward(e) * -1;
                for (var s = 0; s < steps; s++)
                {
                    // Seeded by place: lumps stay put when others along the opening disappear.
                    var place = a + (b - a) * ((s + 0.5) / steps);
                    var random = new Random(seed ^ (int)Math.Round(place.U * 100) * 7919 ^ (int)Math.Round(place.V * 100) * 104729);
                    var t = (s + 0.2 + random.NextDouble() * 0.6) / steps;
                    var at = a + (b - a) * t;
                    if (!Backed(region, holes, at - inward * 0.03)) continue;
                    for (var row = 0; row < rows; row++)
                    {
                        if (random.NextDouble() < 0.25) continue;
                        var size = baseSize * (0.55 + random.NextDouble() * 0.7);
                        // Half embedded in the edge: the centre sits a little inside the opening.
                        var into = size * (0.1 + random.NextDouble() * 0.25);
                        var depth = thickness * (row + 0.2 + random.NextDouble() * 0.6) / rows;
                        if (gone != null && gone(frame.World(at - inward * 0.03, depth))) continue;
                        var centre = frame.World(at + inward * into, depth);
                        var euler = new Vec3(random.NextDouble() * 360, random.NextDouble() * 360, random.NextDouble() * 360);
                        chunks.Add(new EdgeChunk(centre, size, euler, random.Next(DebrisPlanner.ShapeVariants)));
                        if (chunks.Count >= maxChunks) return chunks;
                    }
                }
            }
        }
        return chunks;
    }

    public static bool Backed(ConvexPolygon2 region, IReadOnlyList<ConvexPolygon2> holes, Point2 point)
    {
        if (!region.Contains(point)) return false;
        foreach (var hole in holes)
            if (hole.Contains(point)) return false;
        return true;
    }
}
