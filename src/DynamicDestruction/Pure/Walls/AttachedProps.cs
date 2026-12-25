using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Walls;

public enum PropVerdict
{
    Keep,
    KeepGrounded,
    // Only partly over a hole; hiding it would remove more than the hole did.
    KeepLarge,
    Hide,
}

public static class AttachedProps
{
    // Objects whose bounds reach this close to either wall face count as attached (m).
    public const double Band = 0.35;
    // Bottom within this height (m) of the region floor counts as standing on it.
    public const double GroundTolerance = 0.15;
    public const double HideFraction = 0.25;
    // Objects longer than this along the wall (m) need LargeHideFraction.
    public const double LargeExtent = 3.0;
    public const double LargeHideFraction = 0.6;
    // Objects deeper than this (m) are free-standing, not hung.
    public const double MaxDepthSpan = 1.5;

    // Wall share within FrameRing of an embedded frame that takes it down.
    public const double FrameHideFraction = 0.55;
    public const double FrameRing = 0.4;

    public const double FloorHideFraction = 0.5;

    public static bool IsFloor(WallDefinition definition) => definition.Normal.Length == 3 && Math.Abs(definition.Normal[1]) > 0.9;

    public static bool NearSlab(WallDefinition definition, WallBox box) =>
        box.DepthMax >= -Band && box.DepthMin <= definition.Thickness + Band;

    public static PropVerdict Decide(WallDefinition definition, WallBox box, IReadOnlyList<ConvexPolygon2> holes, out double fraction)
    {
        fraction = 0;
        if (holes.Count == 0 || !NearSlab(definition, box)) return PropVerdict.Keep;
        if (IsFloor(definition))
        {
            // Floors: whatever rests on the top face (or hangs under the ceiling face) over a hole would
            // float; it goes with the floor (furniture is not simulated).
            fraction = OverHoles(box, holes);
            return fraction >= FloorHideFraction ? PropVerdict.Hide : PropVerdict.Keep;
        }
        if (box.DepthMax - box.DepthMin > MaxDepthSpan) return PropVerdict.Keep;
        fraction = OverHoles(box, holes);
        if (fraction <= 0) return PropVerdict.Keep;
        // A panel can start far above the floor its wall stands on.
        var ground = definition.RegionPolygon().Bounds().Min.V;
        foreach (var foot in definition.Ground) ground = Math.Min(ground, foot);
        if (box.VMin <= ground + GroundTolerance)
        {
            // A door or window frame set into the wall stands on the floor but is held by the wall
            // around it: once most of that is gone, nothing holds it up.
            var embedded = box.DepthMin >= -0.15 && box.DepthMax <= definition.Thickness + 0.15;
            return embedded && Surround(box, definition.RegionPolygon(), holes) >= FrameHideFraction ? PropVerdict.Hide : PropVerdict.KeepGrounded;
        }
        var large = Math.Max(box.UMax - box.UMin, box.VMax - box.VMin) > LargeExtent;
        if (fraction >= (large ? LargeHideFraction : HideFraction)) return PropVerdict.Hide;
        return large ? PropVerdict.KeepLarge : PropVerdict.Keep;
    }

    // Share of the wall in a ring around the box (above and beside it, inside the region) that is open.
    public static double Surround(WallBox box, ConvexPolygon2 region, IReadOnlyList<ConvexPolygon2> holes)
    {
        var inner = (box.UMax - box.UMin) * (box.VMax - box.VMin);
        var (min, max) = region.Bounds();
        var grown = new WallBox(Math.Max(min.U, box.UMin - FrameRing), Math.Min(max.U, box.UMax + FrameRing),
            box.VMin, Math.Min(max.V, box.VMax + FrameRing), box.DepthMin, box.DepthMax);
        var outer = (grown.UMax - grown.UMin) * (grown.VMax - grown.VMin);
        if (outer - inner <= 1e-6) return 0;
        var open = OverHoles(grown, holes) * outer - OverHoles(box, holes) * inner;
        return Math.Max(0, open / (outer - inner));
    }

    public static double OverHoles(WallBox box, IReadOnlyList<ConvexPolygon2> holes)
    {
        // Flat objects (a cable, a sign seen edge-on) still have a footprint: pad to 2 cm.
        const double pad = 0.01;
        var uMin = box.UMin;
        var uMax = box.UMax;
        var vMin = box.VMin;
        var vMax = box.VMax;
        if (uMax - uMin < 2 * pad) { uMin -= pad; uMax += pad; }
        if (vMax - vMin < 2 * pad) { vMin -= pad; vMax += pad; }
        var rectangle = ConvexPolygon2.Rectangle(uMin, uMax, vMin, vMax);
        var covered = 0.0;
        foreach (var hole in holes)
        {
            var overlap = hole.Intersect(rectangle);
            if (overlap != null) covered += overlap.Area;
        }
        return Math.Min(1, covered / rectangle.Area);
    }
}
