using System;
using System.Collections.Generic;
using System.Globalization;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Walls;

public static class ContactPatch
{
    private static double[] Values(Vec3 v) => new[] { v.X, v.Y, v.Z };

    public static WallDefinition Create(string location, Vec3 point, Vec3 inward, double thickness)
    {
        var n = inward.Normalized();
        var up = Math.Abs(n.Y) > 0.95 ? new Vec3(0, 0, 1) : new Vec3(0, 1, 0);
        var u = up.Cross(n).Normalized();
        var v = n.Cross(u);
        var id = string.Format(CultureInfo.InvariantCulture, "{0}.contact.{1:0.000}.{2:0.000}.{3:0.000}.{4:0.000}.{5:0.000}.{6:0.000}",
            location, point.X, point.Y, point.Z, n.X, n.Y, n.Z);
        var wall = new WallDefinition
        {
            WallId = id, VolumeCut = true,
            Origin = Values(point), Normal = Values(n), U = Values(u), V = Values(v),
            Thickness = Math.Max(0.025, thickness), CutBefore = 0.08, CutAfter = 0.08,
            Region = new() { new[] { -Reach, -Reach }, new[] { Reach, -Reach }, new[] { Reach, Reach }, new[] { -Reach, Reach } }
        };
        wall.Damage.SnapToFloor = false;
        WallMaterials.Apply(wall, WallMaterials.Concrete);
        return wall;
    }

    public const double Reach = 1.35;

    // Limits the patch to the surface it lies on: a ceiling, floor or adjoining wall found at these distances along
    // -u, +u, -v, +v ends it there.
    public static void Bound(WallDefinition wall, double left, double right, double down, double up)
    {
        static double Limit(double distance) => Math.Max(0.35, Math.Min(Reach, distance));
        wall.Region = new() { new[] { -Limit(left), -Limit(down) }, new[] { Limit(right), -Limit(down) },
            new[] { Limit(right), Limit(up) }, new[] { -Limit(left), Limit(up) } };
        static PanelEdge Edge(double distance) => distance < Reach ? PanelEdge.Rough : PanelEdge.Plain;
        wall.Edges = new[] { Edge(left), Edge(right), Math.Abs(wall.Normal[1]) < 0.1 ? PanelEdge.Plain : Edge(down), Edge(up) };
    }

    // The charge's hole passes a border where only the patch ends, not the surface: it needs a patch of its own.
    public static bool CutsShort(WallDefinition patch, Point2 point, ImpactSource source)
    {
        var (width, height) = WallState.PlacedSize(patch, source);
        var (min, max) = patch.RegionPolygon().Bounds();
        const double open = Reach - 0.02;
        return min.U < -open && point.U - width < min.U || max.U > open && point.U + width > max.U ||
            min.V < -open && point.V - height < min.V || max.V > open && point.V + height > max.V;
    }

    // The patch ends where the object that was hit ends: a fence cloth stops above the ground, and a
    // patch reaching down past it counted that empty strip as material holding a torch-cut piece up.
    private static void Trim(WallDefinition wall, SurgeryPart part, WallFrame frame)
    {
        double near = -wall.CutBefore - 0.02, far = wall.Thickness + wall.CutAfter + 0.02;
        double minU = double.MaxValue, minV = double.MaxValue, maxU = double.MinValue, maxV = double.MinValue;
        foreach (var sub in part.Source.SubMeshes)
            for (var i = 0; i < sub.Count; i += 3)
            {
                var inside = true;
                for (var k = 0; k < 3 && inside; k++)
                {
                    var depth = frame.Depth(part.LocalToWorld.Point(part.Source.Position(sub[i + k])));
                    inside = depth >= near && depth <= far;
                }
                if (!inside) continue;
                for (var k = 0; k < 3; k++)
                {
                    var p = frame.Project(part.LocalToWorld.Point(part.Source.Position(sub[i + k])));
                    minU = Math.Min(minU, p.U); maxU = Math.Max(maxU, p.U);
                    minV = Math.Min(minV, p.V); maxV = Math.Max(maxV, p.V);
                }
            }
        var (min, max) = wall.RegionPolygon().Bounds();
        minU = Math.Max(min.U, minU - 0.01); maxU = Math.Min(max.U, maxU + 0.01);
        minV = Math.Max(min.V, minV - 0.01); maxV = Math.Min(max.V, maxV + 0.01);
        if (maxU - minU < 0.1 || maxV - minV < 0.1) return;
        // Where the object itself ends nothing holds a ragged remainder.
        var ends = new[] { minU > min.U, maxU < max.U, minV > min.V, maxV < max.V };
        for (var side = 0; side < wall.Edges.Length; side++)
            if (ends[side]) wall.Edges[side] = PanelEdge.Plain;
        wall.Region = new() { new[] { minU, minV }, new[] { maxU, minV }, new[] { maxU, maxV }, new[] { minU, maxV } };
    }

    // Probe the original file mesh, including both windings. Bounds alone admit objects
    // from different floors and the far side of a shared building shell.
    private static bool Outside(double a, double b, double c, double mid, double radius) =>
        a < mid - radius && b < mid - radius && c < mid - radius ||
        a > mid + radius && b > mid + radius && c > mid + radius;

    private static int Coverage(SurgeryPart part, WallFrame frame, double thickness, out int front, out int back)
    {
        front = back = 0;
        var hits = 0;
        var reach = thickness + 0.2;
        var start = frame.Origin - frame.Normal * 0.1;
        var mid = start + frame.Normal * (reach / 2);
        var radius = reach / 2 + 0.101;
        foreach (var sub in part.Source.SubMeshes)
            for (var i = 0; i < sub.Count; i += 3)
            {
                var a = part.LocalToWorld.Point(part.Source.Position(sub[i]));
                var b = part.LocalToWorld.Point(part.Source.Position(sub[i + 1]));
                var c = part.LocalToWorld.Point(part.Source.Position(sub[i + 2]));
                if (Outside(a.X, b.X, c.X, mid.X, radius) || Outside(a.Y, b.Y, c.Y, mid.Y, radius) ||
                    Outside(a.Z, b.Z, c.Z, mid.Z, radius)) continue;
                var normal = (b - a).Cross(c - a);
                var flat = Math.Abs(normal.Dot(frame.Normal)) > normal.Length * 0.96;
                for (var sample = 0; sample < 5; sample++)
                {
                    var bit = 1 << sample;
                    if ((front & back & bit) != 0) continue;
                    var origin = sample switch
                    {
                        1 => start + frame.U * 0.1, 2 => start - frame.U * 0.1,
                        3 => start + frame.V * 0.1, 4 => start - frame.V * 0.1,
                        _ => start
                    };
                    if (MeshChecks.RayTriangle(origin, frame.Normal, a, b, c, false, out var distance) && distance <= reach)
                    {
                        hits |= bit;
                        if (flat && Math.Abs(distance - 0.1) < 0.035) front |= bit;
                        if (flat && Math.Abs(distance - 0.1 - thickness) < 0.035) back |= bit;
                    }
                }
                if ((front & back) == 31) return hits;
            }
        return hits;
    }

    // The discovery rule (SurfacePolicy) applied to the object that was hit.
    private static bool Furniture(SurgeryPart part, WallFrame frame, WallDefinition wall)
    {
        var mesh = part.Source;
        Vec3? min = null, max = null;
        foreach (var sub in mesh.SubMeshes)
            foreach (var index in sub)
            {
                var p = part.LocalToWorld.Point(mesh.Position(index));
                min = min is { } a ? new Vec3(Math.Min(a.X, p.X), Math.Min(a.Y, p.Y), Math.Min(a.Z, p.Z)) : p;
                max = max is { } b ? new Vec3(Math.Max(b.X, p.X), Math.Max(b.Y, p.Y), Math.Max(b.Z, p.Z)) : p;
            }
        if (min == null || !SurfacePolicy.Compact(max!.Value - min.Value)) return false;
        var triangles = new List<Vec3>();
        foreach (var sub in mesh.SubMeshes)
            foreach (var index in sub)
                triangles.Add(part.LocalToWorld.Point(mesh.Position(index)));
        return !SurfacePolicy.FlatPanel(triangles, frame, wall.Thickness, wall.RegionPolygon());
    }

    public static WallFitResult Fit(WallDefinition source, IReadOnlyList<SurgeryPart> parts,
        IReadOnlyList<string> shells, IReadOnlyList<string?> ballistic, IReadOnlyList<string?> visual, int primary, bool unpaired = false)
    {
        var wall = source.Clone();
        wall.Shells.Clear();
        var result = new WallFitResult(wall) { Selected = new bool[parts.Count] };
        if (primary < 0 || primary >= parts.Count) { result.Problem = "contact geometry unavailable"; return result; }
        var frame = wall.Frame();
        Trim(wall, parts[primary], frame);
        var groups = new HashSet<string>();
        var physical = false;
        var ownSkin = false;
        int frontSkin = 0, backSkin = 0;
        var paired = false;
        var visible = false;
        WallMaterial? ballisticType = null, visualType = null;
        var hardest = new Dictionary<string, WallMaterial>();
        var underImpact = new HashSet<string>();
        for (var i = 0; i < parts.Count; i++)
        {
            var hit = Coverage(parts[i], frame, wall.Thickness, out var front, out var back);
            if (i == primary) paired = (front & back) == 31;
            if (hit == 0) continue;
            var centre = (hit & 1) != 0;
            if (centre) underImpact.Add(shells[i]);
            foreach (var role in parts[i].Uses)
            {
                if (role == PartRole.Visual)
                {
                    visible = true;
                    if (WallSurgery.StructuralSkin(parts[i].Id))
                    {
                        ownSkin |= centre && shells[i] == shells[primary];
                        frontSkin |= front;
                        backSkin |= back;
                    }
                    if (visual[i] != null) visualType ??= WallMaterials.FromVisual(visual[i]!);
                }
                if (role == PartRole.MovementCollider || role == PartRole.BallisticCollider)
                    physical |= i == primary && centre;
                if (role == PartRole.BallisticCollider && ballistic[i] != null &&
                    WallMaterials.FromBallistic(ballistic[i]!) is { } material)
                {
                    if (centre && (i == primary || ballisticType == null)) ballisticType = material;
                    if (!hardest.TryGetValue(shells[i], out var known) || material.OpenEnergy > known.OpenEnergy) hardest[shells[i]] = material;
                }
            }
            if (groups.Add(shells[i])) wall.Shells.Add(new WallShell { Path = shells[i] });
            result.Selected[i] = true;
            result.SelectedParts++;
        }
        if (!physical || !visible) result.Problem = "contact lacks matching collision and visible geometry";
        result.Material = ballisticType ?? visualType ?? WallMaterials.Concrete;
        if ((ballisticType == null || !SurfacePolicy.Masonry(ballisticType)) && Furniture(parts[primary], frame, wall))
            result.Problem ??= "furniture, not a building part";
        result.MaterialSource = ballisticType != null ? "ballistic" : visualType != null ? "visual" : "default";
        if (unpaired && (result.Material == WallMaterials.Concrete || result.Material == WallMaterials.ThickMetal))
            result.Problem = "no back face on a high resistance surface";
        // A floor is as hard as its hardest layer under the impact: cutting only the soft covering of a stacked floor
        // left its pieces lying on the uncut concrete below.
        var bearing = new HashSet<string>();
        if (Math.Abs(frame.Normal.Y) > 0.7)
            foreach (var pair in hardest)
                if (pair.Key != shells[primary] && underImpact.Contains(pair.Key) && pair.Value.OpenEnergy > result.Material.OpenEnergy)
                    bearing.Add(pair.Key);
        foreach (var shell in bearing)
            if (hardest[shell].OpenEnergy > result.Material.OpenEnergy) result.Material = hardest[shell];
        // A blast on one object must not cut a harder neighbour inside the same volume
        // At the Factory gate a 10 cm patch on a concrete beam otherwise removes 9 m2 of the gate leaf.
        foreach (var pair in hardest)
            if (pair.Key != shells[primary] && pair.Value.OpenEnergy > result.Material.OpenEnergy) Drop(pair.Key);
        // Only close a measured slab. One thin skin, trim or a coincident light
        // blocker cannot stand in for the other face of a solid wall.
        // A covering on a harder slab closes the same way: its top and the slab's underside are the faces.
        if (!unpaired && (paired || bearing.Count > 0) && wall.Thickness >= 0.09 && (frontSkin & backSkin) == 31)
        {
            wall.VolumeCut = false;
            wall.FullColliderRims = true;
            result.VisualFront = result.VisualBack = result.Movement = 1;
        }
        // Angled contacts on clutter can overlap the slab below. If this
        // prop has its own renderer, constrain the cut to its assembly.
        else if (ownSkin && !paired)
        {
            foreach (var shell in groups)
                if (shell != shells[primary] && !bearing.Contains(shell)) Drop(shell);
        }
        // Without a measured slab the volume only stands for the object that was hit:
        // a crate contact must not cut the container standing next to it.
        else
        {
            foreach (var shell in groups)
                if (shell != shells[primary] && !underImpact.Contains(shell)) Drop(shell);
        }
        var seen = false;
        for (var i = 0; i < parts.Count && !seen; i++) seen = result.Selected[i] && WallFit.Uses(parts[i], PartRole.Visual);
        if (!seen) result.Problem ??= "no visible geometry on the object that was hit";
        WallMaterials.Apply(wall, result.Material);
        return result;

        void Drop(string shell)
        {
            for (var i = 0; i < parts.Count; i++)
            {
                if (!result.Selected[i] || shells[i] != shell) continue;
                result.Selected[i] = false;
                result.SelectedParts--;
            }
            wall.Shells.RemoveAll(kept => kept.Path == shell);
        }
    }
}
