using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;

namespace DynamicDestruction.Pure.Debris;

public enum DebrisMaterial
{
    Concrete,
    Brick,
    Plaster,
    Metal,
    Wood,
}

public sealed class DebrisProfile
{
    public DebrisMaterial Material { get; set; } = DebrisMaterial.Concrete;
    public double MinSize { get; set; } = 0.06;
    public double MaxSize { get; set; } = 0.22;
    public double PerSquareMetre { get; set; } = 14;
    // kg/m³; mass = density x volume, volume ~ 0.5 x size³ for irregular chunks.
    public double Density { get; set; } = 2300;
    public double Bounciness { get; set; } = 0.1;
    public double Friction { get; set; } = 0.8;
    // 1 = cube-like, 0.3 = slabs (plaster flakes, sheet metal).
    public double Flatness { get; set; } = 0.75;
    // m/s for a reference grenade; light flakes are slowed by air quickly.
    public double MaxSpeed { get; set; } = 9;
    // Linear air drag (Rigidbody.drag): flakes tumble and drop, chunks fly.
    public double Drag { get; set; } = 0.1;

    public static DebrisProfile For(WallDebris debris)
    {
        var material = debris.Material switch
        {
            "brick" => DebrisMaterial.Brick,
            "plaster" => DebrisMaterial.Plaster,
            "metal" => DebrisMaterial.Metal,
            "wood" => DebrisMaterial.Wood,
            _ => DebrisMaterial.Concrete,
        };
        var profile = For(material);
        profile.PerSquareMetre *= debris.Amount;
        return profile;
    }

    public static DebrisProfile For(DebrisMaterial material) => material switch
    {
        DebrisMaterial.Brick => new DebrisProfile { Material = material, MinSize = 0.08, MaxSize = 0.2, PerSquareMetre = 16, Density = 1900, Flatness = 0.55, MaxSpeed = 8 },
        DebrisMaterial.Plaster => new DebrisProfile { Material = material, MinSize = 0.04, MaxSize = 0.14, PerSquareMetre = 20, Density = 1200, Flatness = 0.3, MaxSpeed = 6, Drag = 0.8 },
        DebrisMaterial.Metal => new DebrisProfile { Material = material, MinSize = 0.08, MaxSize = 0.3, PerSquareMetre = 5, Density = 7800, Bounciness = 0.3, Friction = 0.5, Flatness = 0.08, MaxSpeed = 7, Drag = 0.3 },
        DebrisMaterial.Wood => new DebrisProfile { Material = material, MinSize = 0.06, MaxSize = 0.35, PerSquareMetre = 8, Density = 600, Bounciness = 0.2, Friction = 0.6, Flatness = 0.25, MaxSpeed = 7, Drag = 0.4 },
        _ => new DebrisProfile { Material = material },
    };
}

public readonly struct DebrisPiece
{
    public DebrisPiece(Vec3 position, Vec3 velocity, Vec3 angularVelocity, double size, int shape, double mass)
    {
        Position = position;
        Velocity = velocity;
        AngularVelocity = angularVelocity;
        Size = size;
        Shape = shape;
        Mass = mass;
    }

    public Vec3 Position { get; }
    public Vec3 Velocity { get; }
    public Vec3 AngularVelocity { get; }
    public double Size { get; }
    public int Shape { get; }
    public double Mass { get; }
}

// Chunks are sampled from the wall area opened by this revision only (inside the new holes, outside those already
// shown) and thrown away from the explosion's side, speed falling off with distance. Every chunk starts fully inside
// the opening (overlapping the floor or remaining wall makes the solver shoot it out); speed is capped per material.
public static class DebrisPlanner
{
    public const int ShapeVariants = 6;
    public const double BaseSpeed = 6.0;
    // Farthest point of a size-1 chunk from its centre in any rotation: hull corners reach 0.625 per axis (ChunkShape),
    // so sqrt(3) x 0.625. The collider is the hull itself.
    public const double Reach = 1.09;

    public static List<DebrisPiece> Plan(WallDefinition wall, DebrisProfile profile, IReadOnlyList<ConvexPolygon2> previous, IReadOnlyList<ConvexPolygon2> current,
        Vec3 blast, double strength, int maxPieces, ulong seed)
    {
        var pieces = new List<DebrisPiece>();
        if (maxPieces <= 0 || current.Count == 0) return pieces;
        var frame = wall.Frame();
        var opened = OpenedArea(previous, current, seed, out var samplesInside, out var samples);
        var count = (int)Math.Min(maxPieces, Math.Round(opened * profile.PerSquareMetre));
        if (count <= 0) return pieces;

        // The blast pushes chunks out of the side opposite to it (and some back towards it).
        var blastDepth = frame.Depth(blast);
        var away = blastDepth <= wall.Thickness / 2 ? frame.Normal : -frame.Normal;
        var state = seed ^ 0xD1B54A32D192ED03UL;
        var speedScale = Math.Sqrt(Math.Max(0.1, strength));
        var attempts = 0;
        while (pieces.Count < count && attempts < count * 40)
        {
            attempts++;
            var point = PointIn(current, ref state);
            var size = profile.MinSize + (profile.MaxSize - profile.MinSize) * Math.Pow(Next(ref state), 1.6); // mostly small
            if (Inside(previous, point) || !Fits(current, point, size * Reach)) continue;
            var depth = Next(ref state) * wall.Thickness;
            var position = frame.World(point, depth);
            var fromBlast = position - blast;
            var distance = Math.Max(0.5, fromBlast.Length);
            var speed = Math.Min(BaseSpeed * speedScale / Math.Sqrt(distance) * (0.6 + 0.6 * Next(ref state)), profile.MaxSpeed * Math.Min(2, speedScale));
            // Mostly along the push direction, spread by the radial direction from the blast and noise.
            var radial = fromBlast.Length > 1e-6 ? fromBlast * (1 / fromBlast.Length) : away;
            var backwards = Next(ref state) < 0.15;
            var direction = (backwards ? -away : away) * 1.0 + radial * 0.6 + RandomUnit(ref state) * 0.35 + new Vec3(0, 0.25, 0);
            var velocity = direction.Normalized() * speed;
            var spin = RandomUnit(ref state) * (4 + Next(ref state) * 14);
            var mass = profile.Density * 0.5 * size * size * size * Math.Max(0.05, profile.Flatness);
            pieces.Add(new DebrisPiece(position, velocity, spin, size, (int)(Next(ref state) * ShapeVariants) % ShapeVariants, mass));
        }
        return pieces;
    }

    // Chips off the face on the blast side, flying back towards the blast: feedback that a hard wall took damage.
    // More of them the closer the wall is to opening (progress 0..1).
    public static List<DebrisPiece> Chips(WallDefinition wall, DebrisProfile profile, Point2 point, Vec3 blast, double progress, int maxPieces, ulong seed)
    {
        var pieces = new List<DebrisPiece>();
        var count = (int)Math.Min(maxPieces, Math.Round(2 + 7 * Math.Max(0, Math.Min(1, progress))));
        if (count <= 0) return pieces;
        var frame = wall.Frame();
        var front = frame.Depth(blast) <= wall.Thickness / 2;
        var outward = front ? -frame.Normal : frame.Normal;
        var region = wall.RegionPolygon();
        var state = seed ^ 0x8BB84B93962EACC9UL;
        var attempts = 0;
        while (pieces.Count < count && attempts++ < count * 20)
        {
            var angle = Next(ref state) * Math.PI * 2;
            var radius = 0.45 * Math.Sqrt(Next(ref state));
            var at = new Point2(point.U + Math.Cos(angle) * radius, point.V + Math.Sin(angle) * radius);
            if (!region.Contains(at)) continue;
            var size = profile.MinSize * (0.5 + 0.8 * Next(ref state));
            var depth = front ? -wall.CutBefore - size * Reach - 0.01 : wall.Thickness + wall.CutAfter + size * Reach + 0.01;
            var position = frame.World(at, depth);
            var speed = Math.Min(profile.MaxSpeed, 2.0 + 3.0 * Next(ref state));
            var direction = outward * 1.0 + RandomUnit(ref state) * 0.5 + new Vec3(0, 0.3, 0);
            var mass = profile.Density * 0.5 * size * size * size * Math.Max(0.05, profile.Flatness);
            pieces.Add(new DebrisPiece(position, direction.Normalized() * speed, RandomUnit(ref state) * (6 + Next(ref state) * 12), size,
                (int)(Next(ref state) * ShapeVariants) % ShapeVariants, mass));
        }
        return pieces;
    }

    public static double OpenedArea(IReadOnlyList<ConvexPolygon2> previous, IReadOnlyList<ConvexPolygon2> current, ulong seed, out int inside, out int samples)
    {
        inside = 0;
        samples = 0;
        if (current.Count == 0) return 0;
        double uMin = double.MaxValue, uMax = double.MinValue, vMin = double.MaxValue, vMax = double.MinValue;
        foreach (var hole in current)
        {
            var (min, max) = hole.Bounds();
            uMin = Math.Min(uMin, min.U);
            uMax = Math.Max(uMax, max.U);
            vMin = Math.Min(vMin, min.V);
            vMax = Math.Max(vMax, max.V);
        }
        const int grid = 48;
        var du = (uMax - uMin) / grid;
        var dv = (vMax - vMin) / grid;
        for (var i = 0; i < grid; i++)
            for (var j = 0; j < grid; j++)
            {
                var p = new Point2(uMin + (i + 0.5) * du, vMin + (j + 0.5) * dv);
                samples++;
                if (Inside(current, p) && !Inside(previous, p)) inside++;
            }
        return inside * du * dv;
    }

    public static bool Fits(IReadOnlyList<ConvexPolygon2> holes, Point2 p, double reach)
    {
        if (!Inside(holes, p)) return false;
        for (var corner = 0; corner < 8; corner++)
        {
            var angle = corner * Math.PI / 4;
            if (!Inside(holes, new Point2(p.U + reach * Math.Cos(angle), p.V + reach * Math.Sin(angle)))) return false;
        }
        return true;
    }

    private static bool Inside(IReadOnlyList<ConvexPolygon2> holes, Point2 p)
    {
        for (var index = 0; index < holes.Count; index++)
            if (holes[index].Contains(p)) return true;
        return false;
    }

    private static Point2 PointIn(IReadOnlyList<ConvexPolygon2> holes, ref ulong state)
    {
        var hole = holes[(int)(Next(ref state) * holes.Count) % holes.Count];
        var (min, max) = hole.Bounds();
        return new Point2(min.U + (max.U - min.U) * Next(ref state), min.V + (max.V - min.V) * Next(ref state));
    }

    private static Vec3 RandomUnit(ref ulong state)
    {
        var z = Next(ref state) * 2 - 1;
        var angle = Next(ref state) * Math.PI * 2;
        var r = Math.Sqrt(Math.Max(0, 1 - z * z));
        return new Vec3(r * Math.Cos(angle), r * Math.Sin(angle), z);
    }

    // SplitMix64 step mapped to [0, 1); no runtime Random, so plans stay deterministic.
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
