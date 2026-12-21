using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Discovery;

// Height field of every ceiling (down-facing, also sloped roofs) and floor (up-facing) collider face on a coarse grid.
// A point is inside a building when it has a ceiling above and a floor below.
public sealed class Enclosure
{
    public const double Cell = 1.0;
    public const double MaxCeiling = 15.0;
    public const double MaxFloor = 6.0;
    public const double SideOffset = 0.6;

    private readonly Dictionary<long, List<double>> _ceilings = new(CellKeyComparer.Instance);
    private readonly Dictionary<long, List<double>> _floors = new(CellKeyComparer.Instance);

    public static Enclosure Build(IReadOnlyList<SurfaceMesh> meshes)
    {
        var enclosure = new Enclosure();
        foreach (var mesh in meshes)
            for (var t = 0; t + 2 < mesh.Triangles.Count; t += 3)
                enclosure.Add(mesh.Triangles[t], mesh.Triangles[t + 1], mesh.Triangles[t + 2]);
        return enclosure;
    }

    public const double MaxDrop = 12.0;

    public bool CeilingAbove(Vec3 p) => Has(_ceilings, p, height => height > p.Y && height - p.Y <= MaxCeiling);
    public bool FloorBelow(Vec3 p) => Has(_floors, p, height => height < p.Y && p.Y - height <= MaxFloor);
    public bool Inside(Vec3 p) => CeilingAbove(p) && FloorBelow(p);

    // Of three samples per side (quarter, middle, three quarters along u; across the panel for floors), at least two must be inside.
    public bool Interior(SlabCandidate slab)
    {
        var (min, max) = slab.Region.Bounds();
        var front = 0;
        var back = 0;
        for (var sample = 1; sample <= 3; sample++)
        {
            var u = min.U + (max.U - min.U) * sample / 4;
            var v = (min.V + max.V) / 2;
            var point = new Point2(u, v);
            if (Inside(slab.Frame.World(point, -SideOffset))) front++;
            if (Inside(slab.Frame.World(point, slab.Thickness + SideOffset))) back++;
        }
        return front >= 2 && back >= 2;
    }

    public bool GroundBelow(Vec3 p, double maxDrop) => Has(_floors, p, height => height < p.Y && p.Y - height <= maxDrop);

    // A panel may open unless what lies behind it is not playable space: no ground under it within MaxDrop (walls against
    // soil, ground slabs, the void outside a map's shell). Walls need ground on both sides, floors below them. Two of three
    // samples per side decide.
    public bool Breakable(SlabCandidate slab, Func<Vec3, bool>? terrain = null)
    {
        bool Supported(Vec3 p) => GroundBelow(p, MaxDrop) || terrain?.Invoke(p) == true;
        var (min, max) = slab.Region.Bounds();
        var floor = slab.Kind == SlabKind.Floor;
        var front = 0;
        var back = 0;
        for (var sample = 1; sample <= 3; sample++)
        {
            var point = new Point2(min.U + (max.U - min.U) * sample / 4, floor ? min.V + (max.V - min.V) * sample / 4 : (min.V + max.V) / 2);
            if (Supported(slab.Frame.World(point, -SideOffset))) front++;
            if (Supported(slab.Frame.World(point, slab.Thickness + SideOffset))) back++;
        }
        if (!floor) return front >= 2 && back >= 2;
        // Floors: only the side below matters (its samples must have something under them).
        var frontIsBelow = slab.Frame.World(new Point2(min.U, min.V), -SideOffset).Y < slab.Frame.World(new Point2(min.U, min.V), slab.Thickness + SideOffset).Y;
        return (frontIsBelow ? front : back) >= 2;
    }

    // C (ceiling above), F (floor below), CF (inside) or - (neither) per side sample.
    public string Describe(SlabCandidate slab)
    {
        var (min, max) = slab.Region.Bounds();
        var text = new System.Text.StringBuilder("front=");
        for (var side = 0; side < 2; side++)
        {
            if (side == 1) text.Append(" back=");
            for (var sample = 1; sample <= 3; sample++)
            {
                var point = new Point2(min.U + (max.U - min.U) * sample / 4, (min.V + max.V) / 2);
                var p = slab.Frame.World(point, side == 0 ? -SideOffset : slab.Thickness + SideOffset);
                var c = CeilingAbove(p);
                var f = FloorBelow(p);
                text.Append(c && f ? "CF" : c ? "C" : f ? "F" : "-").Append(sample < 3 ? "," : "");
            }
        }
        return text.ToString();
    }

    private void Add(Vec3 a, Vec3 b, Vec3 c)
    {
        var cross = (b - a).Cross(c - a);
        var length = cross.Length;
        if (length < 1e-6) return;
        var ny = cross.Y / length;
        if (Math.Abs(ny) < 0.3) return; // walls
        var target = ny < 0 ? _ceilings : _floors;
        // Plane height at (x, z): y = a.y - (nx (x - a.x) + nz (z - a.z)) / ny.
        var nx = cross.X / length;
        var nz = cross.Z / length;
        var zMin = Math.Min(a.Z, Math.Min(b.Z, c.Z));
        var zMax = Math.Max(a.Z, Math.Max(b.Z, c.Z));
        var j0 = (int)Math.Floor(zMin / Cell);
        var j1 = (int)Math.Floor(zMax / Cell);
        for (var j = j0; j <= j1; j++)
        {
            // Cells touched by the triangle in this row (span over the row's z range, conservative).
            var rowMin = Math.Max(zMin, j * Cell);
            var rowMax = Math.Min(zMax, (j + 1) * Cell);
            var xMin = double.MaxValue;
            var xMax = double.MinValue;
            foreach (var z in new[] { rowMin, rowMax, (rowMin + rowMax) / 2 })
            {
                Span(a, b, z, ref xMin, ref xMax);
                Span(b, c, z, ref xMin, ref xMax);
                Span(c, a, z, ref xMin, ref xMax);
            }
            if (xMin > xMax) continue;
            var i0 = (int)Math.Floor(xMin / Cell);
            var i1 = (int)Math.Floor(xMax / Cell);
            for (var i = i0; i <= i1; i++)
            {
                var x = Math.Max(xMin, Math.Min(xMax, (i + 0.5) * Cell));
                var z = Math.Max(rowMin, Math.Min(rowMax, (j + 0.5) * Cell));
                var height = a.Y - (nx * (x - a.X) + nz * (z - a.Z)) / ny;
                var key = RectangleCover.Key(i, j);
                if (!target.TryGetValue(key, out var list)) target[key] = list = new List<double>(2);
                list.Add(height);
            }
        }
    }

    private static void Span(Vec3 p, Vec3 q, double z, ref double xMin, ref double xMax)
    {
        if ((p.Z - z) * (q.Z - z) > 0) return;
        if (Math.Abs(q.Z - p.Z) < 1e-12)
        {
            xMin = Math.Min(xMin, Math.Min(p.X, q.X));
            xMax = Math.Max(xMax, Math.Max(p.X, q.X));
            return;
        }
        var x = p.X + (z - p.Z) * (q.X - p.X) / (q.Z - p.Z);
        xMin = Math.Min(xMin, x);
        xMax = Math.Max(xMax, x);
    }

    private static bool Has(Dictionary<long, List<double>> field, Vec3 p, Func<double, bool> accept)
    {
        var key = RectangleCover.Key((int)Math.Floor(p.X / Cell), (int)Math.Floor(p.Z / Cell));
        if (!field.TryGetValue(key, out var heights)) return false;
        foreach (var height in heights)
            if (accept(height)) return true;
        return false;
    }
}
