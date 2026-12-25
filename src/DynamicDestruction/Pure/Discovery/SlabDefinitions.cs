using System;
using System.Collections.Generic;
using System.Globalization;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;

namespace DynamicDestruction.Pure.Discovery;

public static class SlabDefinitions
{
    public static WallDefinition ToDefinition(SlabCandidate slab, string prefix)
    {
        var frame = slab.Frame;
        var (min, max) = slab.Region.Bounds();
        var definition = new WallDefinition
        {
            WallId = Id(slab, prefix),
            Origin = ToArray(frame.Origin),
            Normal = ToArray(frame.Normal),
            U = ToArray(frame.U),
            V = ToArray(frame.V),
            Thickness = Math.Round(slab.Thickness, 4),
            Region = Points(slab.Region),
            CoreRegion = Points(slab.Core),
            Edges = slab.Edges,
            Doors = slab.Doors,
            Ground = slab.Ground,
            GroundFrom = slab.Core.Bounds().Min.U,
            GroundStep = slab.Ground.Length == 0 ? 0 : (slab.Core.Bounds().Max.U - slab.Core.Bounds().Min.U) / slab.Ground.Length,
            Shells = Shells(slab),
        };
        definition.Damage.SnapToFloor = slab.Kind == SlabKind.Wall;
        var opening = DevOpening(slab.Kind, min, max);
        if (opening != null) definition.DevOpening = Points(opening);
        return definition;
    }

    // Stable across runs, independent of discovery order.
    public static string Id(SlabCandidate slab, string prefix)
    {
        var n = slab.Frame.Normal;
        var heading = slab.Kind == SlabKind.Floor ? "y" : Math.Round(Math.Atan2(n.X, n.Z) * 180 / Math.PI).ToString(CultureInfo.InvariantCulture);
        if (Math.Abs(n.Y) > 0.001 && Math.Abs(n.Y) < 0.99999999)
            heading = string.Format(CultureInfo.InvariantCulture, "s{0:0.000}_{1:0.000}_{2:0.000}", n.X, n.Y, n.Z);
        var depth = slab.Frame.Origin.Dot(n);
        var min = slab.Anchor;
        return string.Format(CultureInfo.InvariantCulture, "{0}.auto.{1}{2}.d{3:0.00}.u{4:0.0}.v{5:0.0}",
            prefix, slab.Kind == SlabKind.Floor ? "f" : "w", heading, depth, min.U, min.V);
    }

    // One shell with both faces rims the whole slab; with two shells each rims its side of the internal faces
    // (the hall 3 / boiler room wall: Area_03 0..0.30, boiler room 0.30..0.538), other shells none.
    private static List<WallShell> Shells(SlabCandidate slab)
    {
        var shells = new List<WallShell>();
        var thickness = Math.Round(slab.Thickness, 4);
        var split = Math.Round(slab.Split ?? thickness / 2, 4);
        var front = slab.FrontShells.Count == 1 ? slab.FrontShells[0] : null;
        var back = slab.BackShells.Count == 1 ? slab.BackShells[0] : null;
        foreach (var path in slab.ShellPaths)
        {
            var shell = new WallShell { Path = path };
            if (path == front && path == back) shell.Rims.Add(new[] { 0.0, thickness });
            else if (path == front) shell.Rims.Add(new[] { 0.0, split });
            else if (path == back) shell.Rims.Add(new[] { split, thickness });
            shells.Add(shell);
        }
        return shells;
    }

    private static ConvexPolygon2? DevOpening(SlabKind kind, Point2 min, Point2 max)
    {
        var width = kind == SlabKind.Floor ? 1.2 : 0.9;
        var height = kind == SlabKind.Floor ? 1.2 : 2.0;
        if (max.U - min.U < width + 0.3 || max.V - min.V < height + (kind == SlabKind.Floor ? 0.3 : 0.1)) return null;
        var centre = (min.U + max.U) / 2;
        var v0 = kind == SlabKind.Floor ? (min.V + max.V - height) / 2 : min.V;
        return ConvexPolygon2.Rectangle(centre - width / 2, centre + width / 2, v0, v0 + height);
    }

    private static double[] ToArray(Vec3 v) => new[] { Math.Round(v.X, 6), Math.Round(v.Y, 6), Math.Round(v.Z, 6) };

    private static List<double[]> Points(ConvexPolygon2 polygon)
    {
        var points = new List<double[]>();
        foreach (var p in polygon.Points) points.Add(new[] { Math.Round(p.U, 4), Math.Round(p.V, 4) });
        return points;
    }
}
