using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Walls;

// One physical slab is often covered by several panels: discovered ones side by side and contact patches across them.
public static class SharedSlab
{
    // Whether these holes of a panel already removed the material at a world point.
    public static bool OpenAt(WallDefinition wall, WallFrame frame, IReadOnlyList<ConvexPolygon2> holes, Vec3 world)
    {
        var depth = frame.Depth(world);
        if (depth < -wall.CutBefore - wall.DepthTolerance || depth > wall.Thickness + wall.CutAfter + wall.DepthTolerance) return false;
        var point = frame.Project(world);
        foreach (var hole in holes)
            if (hole.Contains(point)) return true;
        return false;
    }

    // Where the same charge acts on a neighbouring panel its hole reaches into, or null.
    public static Point2? Continue(WallDefinition wall, Point2 point, ImpactSource source, WallDefinition neighbour)
    {
        var frame = wall.Frame();
        var other = neighbour.Frame();
        if (Math.Abs(frame.Normal.Dot(other.Normal)) < 0.97) return null;
        var core = wall.CoreRegionPolygon();
        var beside = neighbour.CoreRegionPolygon();
        var centre = WallState.PlacedCentre(wall, core, point);
        var own = wall.CutRegionPolygon();
        var reached = neighbour.CutRegionPolygon();
        var middle = wall.Thickness / 2;
        var world = frame.World(centre, middle);
        var depth = other.Depth(world);
        if (depth < -neighbour.DepthTolerance || depth > neighbour.Thickness + neighbour.DepthTolerance) return null;
        var (width, height) = WallState.PlacedSize(wall, source);
        for (var i = 0; i < 96; i++)
        {
            var angle = i * Math.PI / 16;
            // A narrow panel can lie between the centre and the outline.
            var part = 1 - i / 32 * 0.3;
            var edge = centre + new Point2(Math.Cos(angle) * width, Math.Sin(angle) * height) * part;
            if (!core.Contains(edge) && beside.Contains(other.Project(frame.World(edge, middle))) && Joined(edge)) return other.Project(world);
        }
        return null;

        // A floor slab or cross wall between the panels stops the blast.
        bool Joined(Point2 edge)
        {
            var steps = (int)((edge - centre).Length / 0.05) + 1;
            for (var k = 0; k < steps; k++)
            {
                var p = centre + (edge - centre) * (k / (double)steps);
                if (!own.Contains(p, 0.03) && !reached.Contains(other.Project(frame.World(p, middle)), 0.03)) return false;
            }
            return true;
        }
    }
}
