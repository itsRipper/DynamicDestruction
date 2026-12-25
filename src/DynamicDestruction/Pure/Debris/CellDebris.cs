using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;

namespace DynamicDestruction.Pure.Debris;

// Front ring at the wall's front face, back ring at its back face, same vertex order.
public sealed class SlabPiece
{
    public SlabPiece(Vec3 centre, Vec3[] front, Vec3[] back, Point2[] outline, Vec3 normal, Vec3 velocity, Vec3 angularVelocity, double mass)
    {
        Centre = centre;
        Front = front;
        Back = back;
        Outline = outline;
        Normal = normal;
        Velocity = velocity;
        AngularVelocity = angularVelocity;
        Mass = mass;
    }

    public Vec3 Centre { get; }
    // Per ring vertex: UV0 (2 floats) and RGBA (4 floats), or null.
    public float[]? SkinUv { get; set; }
    public float[]? SkinColour { get; set; }
    // Counter-clockwise seen from the front side.
    public Vec3[] Front { get; }
    public Vec3[] Back { get; }
    public Point2[] Outline { get; }
    // Front face looks along minus this.
    public Vec3 Normal { get; }
    public Vec3 Velocity { get; }
    public Vec3 AngularVelocity { get; }
    public double Mass { get; }
    public Vec3 ExitVelocity { get; set; }
    public double Radius
    {
        get
        {
            var radius = 0.0;
            foreach (var p in Front) radius = Math.Max(radius, p.Length);
            foreach (var p in Back) radius = Math.Max(radius, p.Length);
            return radius;
        }
    }
}

// Slabs are shrunk by Inset so they start clear of the remaining wall and its rims (no solver push-out, no resting
// on an edge) and launched away from the blast side: fast near it, merely dropping far from it.
public static class CellDebris
{
    public const double Inset = 0.015;
    // Whole cells (0.3-0.6 m) would lie about as wall-sized slabs leaning on each other.
    public const double MaxFragment = 0.25;

    // drop: pieces that came loose rather than blew out; they mostly fall.
    public static List<SlabPiece> Plan(WallDefinition wall, DebrisProfile profile, IReadOnlyList<ConvexPolygon2> outlines, Vec3 blast, double strength, bool drop,
        int maxPieces, ulong seed, DebrisSkin? skin = null, Func<Vec3, bool>? gone = null)
    {
        var pieces = new List<SlabPiece>();
        if (maxPieces <= 0 || outlines.Count == 0) return pieces;
        var frame = wall.Frame();
        var blastPoint = frame.Project(blast);
        var blastDepth = frame.Depth(blast);
        var away = blastDepth <= wall.Thickness / 2 ? frame.Normal : -frame.Normal;
        // What a floor lets go of drops out of the bottom.
        if (drop && Math.Abs(frame.Normal.Y) > 0.7 && away.Y > 0) away = -away;
        var state = seed ^ 0x9FB21C651E98DF25UL;
        var fragments = new List<ConvexPolygon2>(outlines.Count * 4);
        foreach (var outline in outlines) Fragment(outline, fragments, ref state);
        var order = new List<(ConvexPolygon2 Polygon, Point2 Centroid, int Index)>(fragments.Count);
        for (var index = 0; index < fragments.Count; index++) order.Add((fragments[index], fragments[index].Centroid(), index));
        order.Sort((a, b) =>
        {
            var c = (a.Centroid - blastPoint).Length.CompareTo((b.Centroid - blastPoint).Length);
            return c != 0 ? c : a.Index.CompareTo(b.Index);
        });
        var colour = new float[4];
        var speedScale = Math.Sqrt(Math.Max(0.1, strength));
        var depthInset = Math.Min(0.01, wall.Thickness * 0.1);
        foreach (var item in order)
        {
            if (pieces.Count >= maxPieces) break;
            var outline = item.Polygon.Grown(-Inset);
            if (outline.Area < 0.002) continue;
            var centre2 = outline.Centroid();
            var centre = frame.World(centre2, wall.Thickness / 2);
            if (gone != null && gone(centre)) continue;
            var count = outline.Count;
            var front = new Vec3[count];
            var back = new Vec3[count];
            var uv = new Point2[count];
            for (var index = 0; index < count; index++)
            {
                var p = outline[index];
                front[index] = frame.World(p, depthInset) - centre;
                back[index] = frame.World(p, wall.Thickness - depthInset) - centre;
                uv[index] = p;
            }
            // Fast at the blast, a drop far from it; collapses mostly drop.
            var distance = Math.Sqrt(Math.Pow((centre2 - blastPoint).Length, 2) + blastDepth * blastDepth);
            var falloff = Math.Max(0.05, 1 - distance / 3.0);
            var speed = Math.Min(profile.MaxSpeed, DebrisPlanner.BaseSpeed * speedScale * falloff) * (0.7 + 0.4 * Next(ref state)) * (drop ? 0.25 : 1);
            var radial = frame.WorldDirection(centre2 - blastPoint);
            var radialLength = radial.Length;
            var direction = away * 0.8 + (radialLength > 1e-6 ? radial * (0.45 / radialLength) : new Vec3(0, 0, 0)) + new Vec3(0, 0.25, 0);
            direction = direction * (1 / Math.Max(1e-6, direction.Length));
            var spin = 1.5 + 5 * Next(ref state) * falloff;
            var axis = new Vec3(Next(ref state) - 0.5, Next(ref state) - 0.5, Next(ref state) - 0.5);
            axis = axis.Length > 1e-6 ? axis * (spin / axis.Length) : new Vec3(0, spin, 0);
            var mass = Math.Max(0.2, profile.Density * outline.Area * wall.Thickness * 0.7);
            var piece = new SlabPiece(centre, front, back, uv, frame.Normal, direction * speed, axis, mass)
            {
                // Out of the wall's thickness within a quarter second, before gravity drops it onto the hole's lower edge.
                ExitVelocity = away * Math.Max(Math.Max(1.5, speed * 0.8), (wall.Thickness + 0.1) * 4)
            };
            if (skin != null && !skin.Empty)
            {
                piece.SkinUv = new float[count * 2];
                piece.SkinColour = new float[count * 4];
                for (var index = 0; index < count; index++)
                {
                    skin.Sample(outline[index], out piece.SkinUv[index * 2], out piece.SkinUv[index * 2 + 1], colour);
                    Array.Copy(colour, 0, piece.SkinColour, index * 4, 4);
                }
            }
            pieces.Add(piece);
        }
        return pieces;
    }

    public static void BlownOut(WallDefinition definition, WallState state, string wallId, int revision, List<ConvexPolygon2> previous,
        List<ConvexPolygon2> holes, List<ConvexPolygon2> released, List<ConvexPolygon2> outlines)
    {
        var newHoles = new List<ConvexPolygon2>();
        var area = 0.0;
        Point2 min = new(double.MaxValue, double.MaxValue), max = new(double.MinValue, double.MinValue);
        foreach (var hole in holes)
        {
            if (previous.Contains(hole) || released.Contains(hole) || state.IsStroke(hole)) continue;
            newHoles.Add(hole);
            area += hole.Area;
            var (a, b) = hole.Bounds();
            min = new Point2(Math.Min(min.U, a.U), Math.Min(min.V, a.V));
            max = new Point2(Math.Max(max.U, b.U), Math.Max(max.V, b.V));
        }
        if (newHoles.Count == 0) return;
        var spacing = Math.Max(0.15, Math.Min(0.5, Math.Sqrt(area / 12)));
        var pattern = new FracturePattern(definition.CoreRegionPolygon(), spacing, FracturePattern.Seed(wallId) ^ (ulong)revision * 0x9E3779B97F4A7C15UL);
        var cells = new List<FractureCell>();
        pattern.CellsNear((min + max) * 0.5, (max - min).Length / 2 + spacing, cells);
        foreach (var cell in cells)
        {
            if (Inside(previous, cell.Centroid) || Inside(released, cell.Centroid)) continue;
            foreach (var hole in newHoles)
            {
                if (!hole.Contains(cell.Centroid)) continue;
                var piece = cell.Polygon.Intersect(hole);
                if (piece != null && piece.Area > 0.003) outlines.Add(piece);
                break;
            }
        }
    }

    public static bool Inside(List<ConvexPolygon2> polygons, Point2 point)
    {
        foreach (var polygon in polygons)
            if (polygon.Contains(point)) return true;
        return false;
    }

    // Split along the longer side, a little off-centre and off-axis, until every piece is small.
    private static void Fragment(ConvexPolygon2 piece, List<ConvexPolygon2> into, ref ulong state)
    {
        var (min, max) = piece.Bounds();
        var size = max - min;
        if (Math.Max(size.U, size.V) <= MaxFragment)
        {
            into.Add(piece);
            return;
        }
        var angle = (Next(ref state) - 0.5) * 0.6 + (size.U >= size.V ? 0 : Math.PI / 2);
        var normal = new Point2(Math.Cos(angle), Math.Sin(angle));
        var at = min + size * (0.4 + 0.2 * Next(ref state));
        var near = piece.ClipHalfPlane(at, normal);
        var far = piece.ClipHalfPlane(at, normal * -1);
        if (near == null || far == null)
        {
            into.Add(piece);
            return;
        }
        Fragment(near, into, ref state);
        Fragment(far, into, ref state);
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
