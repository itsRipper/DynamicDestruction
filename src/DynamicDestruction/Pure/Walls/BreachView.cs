using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Walls;

// Inside when Normal . x + Distance >= 0.
public readonly struct HalfSpace
{
    public HalfSpace(Vec3 normal, double distance)
    {
        Normal = normal;
        Distance = distance;
    }

    public Vec3 Normal { get; }
    public double Distance { get; }

    public static HalfSpace Through(Vec3 point, Vec3 inward) => new HalfSpace(inward, -inward.Dot(point));

    public double Signed(Vec3 point) => Normal.Dot(point) + Distance;
}

// The cone from the eye through the hole outline, beyond the wall face the view leaves through, up to Range.
// Perfect Culling's bake does not know the hole, so the runtime keeps the culling
// groups inside this cone enabled.
// Conservative: the outline grows by Margin and is taken at the first face the view crosses (the widest cone).
// From in front of the wall the view goes +normal, from behind -normal, from inside the slab both ways (the bake
// cell there shows neither room).
// Probe is the slab just beyond the hole: bake cells there already know what is visible from behind it, which
// bounds what the cone must test.
public static class BreachView
{
    public const double Margin = 0.25;
    public const double Range = 60.0;
    // Keeps the cone apex behind the outline plane so the cone stays proper (m).
    public const double ApexGap = 0.02;
    public const double ProbeDepth = 1.0;

    public static bool LooksForward(double eyeDepth, double thickness) => eyeDepth < thickness;

    public static bool LooksBackward(double eyeDepth) => eyeDepth > 0;

    // The face a view in that direction crosses first (its outline gives the widest cone).
    public static double FaceFor(double eyeDepth, double thickness, bool forward) =>
        forward ? (eyeDepth < 0 ? 0 : thickness) : (eyeDepth > thickness ? thickness : 0);

    public static List<List<HalfSpace>> Cones(WallFrame frame, double thickness, ConvexPolygon2 hole, Vec3 eye)
    {
        var cones = new List<List<HalfSpace>>(2);
        var grown = Grown(hole, Margin);
        var depth = frame.Depth(eye);
        foreach (var forward in new[] { true, false })
        {
            if (forward ? !LooksForward(depth, thickness) : !LooksBackward(depth)) continue;
            var planes = new List<HalfSpace>(grown.Count + 2);
            if (ConeInto(frame, grown, eye, FaceFor(depth, thickness, forward), forward, planes)) cones.Add(planes);
        }
        return cones;
    }

    public static bool ConeInto(WallFrame frame, ConvexPolygon2 grown, Vec3 eye, double faceDepth, bool forward, List<HalfSpace> planes)
    {
        planes.Clear();
        var centre = frame.World(WallState.Centre(grown), faceDepth);
        if ((centre - eye).Length > Range) return false;
        var depth = frame.Depth(eye);
        var limit = forward ? faceDepth - ApexGap : faceDepth + ApexGap;
        var apex = forward ? (depth > limit ? eye - frame.Normal * (depth - limit) : eye)
                           : (depth < limit ? eye + frame.Normal * (limit - depth) : eye);

        for (var edge = 0; edge < grown.Count; edge++)
        {
            var a = frame.World(grown[edge], faceDepth);
            var b = frame.World(grown[(edge + 1) % grown.Count], faceDepth);
            var normal = (a - apex).Cross(b - apex);
            if (normal.Length < 1e-12) continue;
            normal = normal.Normalized();
            if (normal.Dot(centre - apex) < 0) normal = -normal;
            planes.Add(HalfSpace.Through(apex, normal));
        }
        // Beyond the face the view leaves through (the room on the eye's side is not hidden by the wall).
        planes.Add(HalfSpace.Through(frame.World(new Point2(0, 0), faceDepth), forward ? frame.Normal : -frame.Normal));
        // Range along the viewing direction through the hole.
        var axis = (centre - apex).Normalized();
        planes.Add(HalfSpace.Through(apex + axis * Range, -axis));
        return true;
    }

    public static WallBox Probe(double thickness, ConvexPolygon2 grown, bool forward)
    {
        var (min, max) = grown.Bounds();
        return forward
            ? new WallBox(min.U, max.U, min.V, max.V, thickness, thickness + ProbeDepth)
            : new WallBox(min.U, max.U, min.V, max.V, -ProbeDepth, 0);
    }

    public static bool Overlaps(IReadOnlyList<HalfSpace> planes, Vec3 min, Vec3 max)
    {
        for (var index = 0; index < planes.Count; index++)
        {
            var plane = planes[index];
            var n = plane.Normal;
            var positive = new Vec3(n.X >= 0 ? max.X : min.X, n.Y >= 0 ? max.Y : min.Y, n.Z >= 0 ? max.Z : min.Z);
            if (plane.Signed(positive) < 0) return false;
        }
        return true;
    }

    // Outline grown by at least margin in every direction (hull of each corner moved ± margin in u and v).
    public static ConvexPolygon2 Grown(ConvexPolygon2 hole, double margin)
    {
        var points = new Point2[hole.Count * 4];
        for (var index = 0; index < hole.Count; index++)
        {
            var p = hole[index];
            points[index * 4] = new Point2(p.U - margin, p.V - margin);
            points[index * 4 + 1] = new Point2(p.U + margin, p.V - margin);
            points[index * 4 + 2] = new Point2(p.U + margin, p.V + margin);
            points[index * 4 + 3] = new Point2(p.U - margin, p.V + margin);
        }
        return ConvexPolygon2.Hull(points) ?? hole;
    }
}
