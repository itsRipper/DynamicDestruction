using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Walls;

public sealed class WallFitResult
{
    public WallFitResult(WallDefinition definition) => Definition = definition;

    public bool Ok => Problem == null;
    public string? Problem { get; set; }
    public WallDefinition Definition { get; set; }
    // Per input part: does it belong to the wall (faces in the slab over the region)?
    public bool[] Selected { get; set; } = Array.Empty<bool>();
    public WallMaterial Material { get; set; } = WallMaterials.Concrete;
    public string MaterialSource { get; set; } = "default";
    public double FrontShift { get; set; }
    public double BackShift { get; set; }
    public double VisualFront { get; set; }
    public double VisualBack { get; set; }
    public double Movement { get; set; }
    public int SelectedParts { get; set; }

    public override string ToString()
    {
        var c = CultureInfo.InvariantCulture;
        var text = new StringBuilder(Ok ? "ok" : "problem=" + Problem);
        text.Append(" material=").Append(Material.Key).Append('(').Append(MaterialSource).Append(')');
        text.Append(" t=").Append(Definition.Thickness.ToString("0.000", c));
        text.Append(" shift=").Append(FrontShift.ToString("0.000", c)).Append('/').Append(BackShift.ToString("0.000", c));
        text.Append(" cut=").Append(Definition.CutBefore.ToString("0.00", c)).Append('/').Append(Definition.CutAfter.ToString("0.00", c));
        text.Append(" visual=").Append(VisualFront.ToString("0.00", c)).Append('/').Append(VisualBack.ToString("0.00", c));
        text.Append(" movement=").Append(Movement.ToString("0.00", c));
        text.Append(" parts=").Append(SelectedParts).Append('/').Append(Selected.Length);
        text.Append(" open=").Append(Definition.Damage.OpenEnergy.ToString("0.00", c));
        return text.ToString();
    }
}

// Fits a discovered panel to the meshes actually there instead of rejecting it: the visible wall can live in other
// objects than the collider, be a few centimetres thicker, or a floor can have its ceiling layer below it. The fit:
// - keeps only candidate parts with faces parallel to the panel, over its region and within a band around the slab
//   (neighbouring props and crossing walls drop out);
// - moves the front and back faces out to visible layers just outside the collider solid (NearBand: plaster skins,
//   tiles), which then get rims;
// - cuts further layers within WallFarBand / FloorFarBand without rims (cladding, suspended ceilings under floors);
// - gives visual rims to the shell that shows most of each side, colliders rims over the whole slab;
// - classifies the material from the ballistic colliders (most area wins, visual material names second) and sets
//   damage for it and the thickness.
// A panel fails only when nothing visible covers it or no movement collider does. Pure; runs on the loading worker.
public static class WallFit
{
    public const double NearBand = 0.12;
    public const double WallFarBand = 0.15;
    public const double FloorFarBand = 0.4;
    public const double PlaneCoverage = 0.15;
    public const double MinVisual = 0.3;
    public const double MinMovement = 0.3;
    // About 6 degrees: faces of this slab, not bevels or slopes.
    private const double NormalCos = 0.995;
    private const double Bucket = 0.005;
    private const double MergeGap = 0.012;

    private sealed class Plane
    {
        public double Depth;
        public int Facing;
        public double Area;
        public double DepthSum;
        public readonly Dictionary<PartRole, double> Roles = new();
    }

    private readonly struct Face
    {
        public Face(int part, double depth, int facing, double area, double min, double max)
        {
            Min = min;
            Max = max;
            Part = part;
            Depth = depth;
            Facing = facing;
            Area = area;
        }

        public double Min { get; }
        public double Max { get; }
        public int Part { get; }
        public double Depth { get; }
        public int Facing { get; }
        public double Area { get; }
    }

    // ballistic: material name per part (enum or object name), or null.
    public static WallFitResult Run(WallDefinition definition, IReadOnlyList<SurgeryPart> parts, IReadOnlyList<string> shells,
        IReadOnlyList<string?>? ballistic = null, IReadOnlyList<string?>? visualMaterials = null)
    {
        var frame = definition.Frame();
        var region = definition.RegionPolygon();
        var regionArea = region.Area;
        var (regionMin, regionMax) = region.Bounds();
        var thickness = definition.Thickness;
        var floor = Math.Abs(frame.Normal.Y) >= 0.7;
        var farBand = floor ? FloorFarBand : WallFarBand;
        var band = NearBand + farBand;
        var tolerance = Math.Max(definition.DepthTolerance, 0.01);

        // 1. Parallel faces over the region near the slab, per part.
        var faces = new List<Face>();
        var partArea = new double[parts.Count];
        // Faces of any direction inside the slab: the lining of a window belongs to the wall, whichever mesh it is in.
        var innerArea = new double[parts.Count];
        var hung = new bool[parts.Count];
        for (var index = 0; index < parts.Count; index++)
        {
            var part = parts[index];
            var mesh = part.Source;
            var mirrored = part.LocalToWorld.Determinant < 0;
            hung[index] = !floor && Hung(part, frame, thickness);
            if (hung[index]) continue;
            foreach (var indices in mesh.SubMeshes)
                for (var at = 0; at + 2 < indices.Count; at += 3)
                {
                    var a = part.LocalToWorld.Point(mesh.Position(indices[at]));
                    var b = part.LocalToWorld.Point(mesh.Position(indices[at + 1]));
                    var c = part.LocalToWorld.Point(mesh.Position(indices[at + 2]));
                    var da = frame.Depth(a);
                    var db = frame.Depth(b);
                    var dc = frame.Depth(c);
                    var depth = (da + db + dc) / 3;
                    if (depth < -band || depth > thickness + band) continue;
                    var pa = frame.Project(a);
                    var pb = frame.Project(b);
                    var pc = frame.Project(c);
                    if (Math.Max(pa.U, Math.Max(pb.U, pc.U)) < regionMin.U || Math.Min(pa.U, Math.Min(pb.U, pc.U)) > regionMax.U
                        || Math.Max(pa.V, Math.Max(pb.V, pc.V)) < regionMin.V || Math.Min(pa.V, Math.Min(pb.V, pc.V)) > regionMax.V) continue;
                    var cross = (b - a).Cross(c - a);
                    var length = cross.Length;
                    if (length < 1e-10) continue;
                    var alignment = cross.Dot(frame.Normal) / length * (mirrored ? -1 : 1);
                    if (!floor && Uses(part, PartRole.Visual) && Math.Min(da, Math.Min(db, dc)) > -tolerance && Math.Max(da, Math.Max(db, dc)) < thickness + tolerance &&
                        region.Contains(new Point2((pa.U + pb.U + pc.U) / 3, (pa.V + pb.V + pc.V) / 3))) innerArea[index] += length / 2;
                    if (Math.Abs(alignment) < NormalCos) continue;
                    var area = Clipped(region, pa, pb, pc);
                    if (area <= 0) continue;
                    faces.Add(new Face(index, depth, alignment > 0 ? 1 : -1, area,
                        Math.Min(da, Math.Min(db, dc)), Math.Max(da, Math.Max(db, dc))));
                    partArea[index] += area;
                }
        }
        var selected = new bool[parts.Count];
        var minPartArea = Math.Min(0.05, 0.02 * regionArea);
        for (var index = 0; index < parts.Count; index++)
            selected[index] = !hung[index] && (partArea[index] >= minPartArea || innerArea[index] >= minPartArea);

        // 2. Planes (merged depth buckets) per facing, with area per role.
        var planes = Planes(faces, parts, selected);

        // 3. The visible solid: layers just outside the collider faces become part of it.
        var front = 0.0;
        var back = thickness;
        foreach (var plane in planes)
        {
            if (Visual(plane) < PlaneCoverage * regionArea) continue;
            if (plane.Facing < 0 && plane.Depth < -tolerance && plane.Depth >= -NearBand) front = Math.Min(front, plane.Depth);
            if (plane.Facing > 0 && plane.Depth > thickness + tolerance && plane.Depth <= thickness + NearBand) back = Math.Max(back, plane.Depth);
        }
        // 4. Further layers are cut without rims.
        var cutBefore = 0.0;
        var cutAfter = 0.0;
        foreach (var plane in planes)
        {
            if (plane.Area < PlaneCoverage * regionArea) continue;
            if (plane.Depth < front - tolerance && plane.Depth >= front - farBand) cutBefore = Math.Max(cutBefore, front - plane.Depth);
            if (plane.Depth > back + tolerance && plane.Depth <= back + farBand) cutAfter = Math.Max(cutAfter, plane.Depth - back);
        }

        // 5. Coverage inside what will be cut.
        double visualFront = 0, visualBack = 0, movementFront = 0, movementBack = 0;
        var shellFront = new Dictionary<string, double>(StringComparer.Ordinal);
        var shellBack = new Dictionary<string, double>(StringComparer.Ordinal);
        var votes = new List<(WallMaterial, double)>();
        var visualVotes = new List<(WallMaterial, double)>();
        var lo = front - cutBefore - tolerance;
        var hi = back + cutAfter + tolerance;
        foreach (var face in faces)
        {
            if (!selected[face.Part] || face.Depth < lo || face.Depth > hi) continue;
            var part = parts[face.Part];
            var inSolid = face.Depth >= front - tolerance && face.Depth <= back + tolerance;
            // Direction clustering can tilt a long triangle by 0.25 degrees. The cutter needs
            // all three vertices inside the band, even when only its middle covers this panel.
            if (inSolid && face.Area >= PlaneCoverage * regionArea && face.Max - face.Min <= NearBand)
            {
                if (face.Min < lo) cutBefore = Math.Max(cutBefore, front - face.Min);
                if (face.Max > hi) cutAfter = Math.Max(cutAfter, face.Max - back);
            }
            if (Uses(part, PartRole.Visual))
            {
                if (face.Facing < 0) visualFront += face.Area;
                else visualBack += face.Area;
                if (inSolid)
                {
                    var shell = shells[face.Part];
                    var side = face.Facing < 0 ? shellFront : shellBack;
                    side[shell] = (side.TryGetValue(shell, out var sum) ? sum : 0) + face.Area;
                }
                var named = visualMaterials != null && visualMaterials[face.Part] != null ? WallMaterials.FromVisual(visualMaterials[face.Part]!) : null;
                if (named != null && inSolid) visualVotes.Add((named, face.Area));
            }
            if (Uses(part, PartRole.MovementCollider))
            {
                if (face.Facing < 0) movementFront += face.Area;
                else movementBack += face.Area;
            }
            if (inSolid && ballistic != null && ballistic[face.Part] != null && Uses(part, PartRole.BallisticCollider))
            {
                var material = WallMaterials.FromBallistic(ballistic[face.Part]!);
                if (material != null) votes.Add((material, face.Area));
            }
        }

        var fitted = definition.Clone();
        fitted.Origin = ToArray(frame.Origin + frame.Normal * front);
        fitted.Thickness = Math.Round(back - front, 4);
        fitted.CutBefore = Math.Round(cutBefore, 4);
        fitted.CutAfter = Math.Round(cutAfter, 4);
        // A depth-clipped vertex rounded back to float can protrude a few microns
        // into the clearance band. Leave 1 mm beyond that band for transformed meshes.
        fitted.DepthTolerance += 0.001;
        fitted.FullColliderRims = true;
        fitted.Shells = RimShells(definition, shells, selected, shellFront, shellBack, front, fitted.Thickness);

        var result = new WallFitResult(fitted)
        {
            Selected = selected,
            FrontShift = front,
            BackShift = back - thickness,
            VisualFront = Math.Min(1, visualFront / regionArea),
            VisualBack = Math.Min(1, visualBack / regionArea),
            Movement = Math.Min(1, Math.Max(movementFront, movementBack) / regionArea),
        };
        foreach (var kept in selected)
            if (kept) result.SelectedParts++;
        MeasureOpenings(fitted, parts, selected);
        var materialFound = WallMaterials.Dominant(votes);
        if (materialFound != null) result.MaterialSource = "ballistic";
        else if ((materialFound = WallMaterials.Dominant(visualVotes)) != null) result.MaterialSource = "visual";
        result.Material = materialFound ?? WallMaterials.Concrete;
        WallMaterials.Apply(fitted, result.Material);

        var visible = Math.Max(result.VisualFront, result.VisualBack);
        if (visible < MinVisual)
        {
            // Sparse railings, grates and sheet assemblies use a solid movement proxy.
            // Require positive material evidence and some visible geometry. Never cap
            // the proxy like a continuous wall or create a panel from an empty blocker.
            if (visible >= 0.02 && materialFound != null && result.Movement >= MinMovement && fitted.Shells.Count > 0)
            {
                fitted.VolumeCut = true;
                fitted.FullColliderRims = false;
                fitted.CutBefore = Math.Max(0.08, fitted.CutBefore);
                fitted.CutAfter = Math.Max(0.08, fitted.CutAfter);
            }
            else if (result.Movement < MinMovement || !FitIrregular(result, parts, shells, ballistic, visualMaterials))
                result.Problem = "nothing visible covers the panel (visual " + F(result.VisualFront) + "/" + F(result.VisualBack) + ")";
        }
        else if (result.Movement < MinMovement)
            result.Problem = "no movement collider covers the panel (" + F(result.Movement) + ")";
        else if (fitted.Shells.Count == 0)
            result.Problem = "no shell";
        return result;
    }

    // A small object fixed to the wall, most of it in front of the face. Cut with the wall, the rest would hang in the air;
    // left alone, AttachedProps takes it down whole.
    private static bool Hung(SurgeryPart part, WallFrame frame, double thickness)
    {
        const double size = 2.5, clear = 0.1;
        double inside = 0, total = 0, near = double.MaxValue, far = double.MinValue;
        var (min, max) = (new Point2(double.MaxValue, double.MaxValue), new Point2(double.MinValue, double.MinValue));
        var mesh = part.Source;
        foreach (var sub in mesh.SubMeshes)
            for (var t = 0; t + 2 < sub.Count; t += 3)
            {
                var a = part.LocalToWorld.Point(mesh.Position(sub[t]));
                var b = part.LocalToWorld.Point(mesh.Position(sub[t + 1]));
                var c = part.LocalToWorld.Point(mesh.Position(sub[t + 2]));
                for (var corner = 0; corner < 3; corner++)
                {
                    var p = corner == 0 ? a : corner == 1 ? b : c;
                    var q = frame.Project(p);
                    var depth = frame.Depth(p);
                    min = new Point2(Math.Min(min.U, q.U), Math.Min(min.V, q.V));
                    max = new Point2(Math.Max(max.U, q.U), Math.Max(max.V, q.V));
                    near = Math.Min(near, depth);
                    far = Math.Max(far, depth);
                }
                if (max.U - min.U > size || max.V - min.V > size || far - near > size) return false;
                var area = (b - a).Cross(c - a).Length;
                var middle = (frame.Depth(a) + frame.Depth(b) + frame.Depth(c)) / 3;
                total += area;
                if (middle > -0.02 && middle < thickness + 0.02) inside += area;
            }
        return total > 0 && far - near > clear && (near < -clear || far > thickness + clear) && inside < 0.5 * total;
    }

    // Discovery works in cells of 20 cm: follow the wall's faces from each open side to where they end.
    private static void MeasureOpenings(WallDefinition wall, IReadOnlyList<SurgeryPart> parts, bool[] selected)
    {
        if (Array.IndexOf(wall.Edges, PanelEdge.Open) < 0) return;
        const double limit = 0.25, step = 0.01;
        const int rows = 9;
        var frame = wall.Frame();
        var (min, max) = wall.RegionPolygon().Bounds();
        var (coreMin, coreMax) = wall.CoreRegionPolygon().Bounds();
        var faces = new List<(Point2 A, Point2 B, Point2 C)>();
        for (var index = 0; index < parts.Count; index++)
        {
            if (!selected[index] || !Uses(parts[index], PartRole.MovementCollider)) continue;
            var mesh = parts[index].Source;
            var world = parts[index].LocalToWorld;
            foreach (var sub in mesh.SubMeshes)
                for (var t = 0; t + 2 < sub.Count; t += 3)
                {
                    var a = world.Point(mesh.Position(sub[t]));
                    var b = world.Point(mesh.Position(sub[t + 1]));
                    var c = world.Point(mesh.Position(sub[t + 2]));
                    if (!OnFace(a) || !OnFace(b) || !OnFace(c)) continue;
                    var (p, q, r) = (frame.Project(a), frame.Project(b), frame.Project(c));
                    if (Math.Max(p.U, Math.Max(q.U, r.U)) < min.U - limit || Math.Min(p.U, Math.Min(q.U, r.U)) > max.U + limit ||
                        Math.Max(p.V, Math.Max(q.V, r.V)) < min.V - limit || Math.Min(p.V, Math.Min(q.V, r.V)) > max.V + limit) continue;
                    faces.Add((p, q, r));
                }
        }
        wall.OpenReach = new double[4];
        for (var side = 0; side < 4; side++)
        {
            if (wall.Edge(side) != PanelEdge.Open) continue;
            for (var row = 0; row < rows; row++)
            {
                var along = (row + 0.5) / rows;
                Point2 At(double x) => side switch
                {
                    0 => new Point2(min.U - x, coreMin.V + (coreMax.V - coreMin.V) * along),
                    1 => new Point2(max.U + x, coreMin.V + (coreMax.V - coreMin.V) * along),
                    2 => new Point2(coreMin.U + (coreMax.U - coreMin.U) * along, min.V - x),
                    _ => new Point2(coreMin.U + (coreMax.U - coreMin.U) * along, max.V + x),
                };
                var reach = 0.0;
                while (reach < limit && Covered(At(reach + step / 2))) reach += step;
                // A row that runs on lies beside the opening.
                if (reach < limit) wall.OpenReach[side] = Math.Max(wall.OpenReach[side], reach);
            }
        }

        bool OnFace(Vec3 p)
        {
            var depth = frame.Depth(p);
            return Math.Abs(depth) < 0.02 || Math.Abs(depth - wall.Thickness) < 0.02;
        }

        bool Covered(Point2 p)
        {
            foreach (var (a, b, c) in faces)
            {
                var d1 = (b - a).Cross(p - a);
                var d2 = (c - b).Cross(p - b);
                var d3 = (a - c).Cross(p - c);
                if (d1 >= 0 && d2 >= 0 && d3 >= 0 || d1 <= 0 && d2 <= 0 && d3 <= 0) return true;
            }
            return false;
        }
    }

    // A ramp collider often encloses individual steps, and pipe clusters have no
    // broad parallel faces. Measure coverage along the actual movement proxy.
    private static bool FitIrregular(WallFitResult result, IReadOnlyList<SurgeryPart> parts, IReadOnlyList<string> shells,
        IReadOnlyList<string?>? ballistic, IReadOnlyList<string?>? visual)
    {
        var wall = result.Definition;
        var frame = wall.Frame();
        var (lo, hi) = wall.CoreRegionPolygon().Bounds();
        // Sample near the outer edges too. Thin rails often leave the middle entirely open.
        var starts = new Vec3[64];
        for (var i = 0; i < starts.Length; i++)
            starts[i] = frame.World(new Point2(lo.U + (hi.U - lo.U) * (i % 8 + 0.15) / 7.3,
                lo.V + (hi.V - lo.V) * (i / 8 + 0.15) / 7.3), -0.08);
        var reach = wall.Thickness + 0.16;
        var hits = new ulong[parts.Count];
        ulong Probe(int samples)
        {
            var full = samples == 64 ? ulong.MaxValue : (1UL << samples) - 1;
            Array.Clear(hits, 0, hits.Length);
            ulong seen = 0, solid = 0;
            for (var p = 0; p < parts.Count; p++)
            {
                var part = parts[p];
                foreach (var indices in part.Source.SubMeshes)
                    for (var t = 0; t < indices.Count && hits[p] != full; t += 3)
                    {
                        var a = part.LocalToWorld.Point(part.Source.Position(indices[t]));
                        var b = part.LocalToWorld.Point(part.Source.Position(indices[t + 1]));
                        var c = part.LocalToWorld.Point(part.Source.Position(indices[t + 2]));
                        var da = frame.Depth(a);
                        var db = frame.Depth(b);
                        var dc = frame.Depth(c);
                        if (Math.Max(da, Math.Max(db, dc)) < -0.08 || Math.Min(da, Math.Min(db, dc)) > wall.Thickness + 0.08) continue;
                        var u = frame.Project(a);
                        var v = frame.Project(b);
                        var w = frame.Project(c);
                        if (Math.Max(u.U, Math.Max(v.U, w.U)) < lo.U || Math.Min(u.U, Math.Min(v.U, w.U)) > hi.U ||
                            Math.Max(u.V, Math.Max(v.V, w.V)) < lo.V || Math.Min(u.V, Math.Min(v.V, w.V)) > hi.V) continue;
                        for (var j = 0; j < samples; j++)
                            if ((hits[p] & (1UL << j)) == 0 &&
                                MeshChecks.RayTriangle(starts[j], frame.Normal, a, b, c, false, out var d) && d <= reach)
                                hits[p] |= 1UL << j;
                    }
                if (Uses(part, PartRole.Visual)) seen |= hits[p];
                if (Uses(part, PartRole.MovementCollider) && result.Selected[p]) solid |= hits[p];
            }
            return Count(seen & solid) >= 2 ? solid : 0;
        }
        static int Count(ulong bits)
        {
            var count = 0;
            while (bits != 0) { count++; bits &= bits - 1; }
            return count;
        }
        var solid = Probe(starts.Length);
        if (solid == 0)
        {
            // Narrow members can fall between every grid line. Probe distinct points on
            // the actual skin, still requiring collision at two separated locations.
            var samples = 0;
            var core = wall.CoreRegionPolygon();
            foreach (var part in parts)
            {
                if (!Uses(part, PartRole.Visual) || samples == starts.Length) continue;
                foreach (var indices in part.Source.SubMeshes)
                    for (var t = 0; t < indices.Count && samples < starts.Length; t += 3)
                    {
                        var centre = part.LocalToWorld.Point((part.Source.Position(indices[t]) +
                            part.Source.Position(indices[t + 1]) + part.Source.Position(indices[t + 2])) * (1.0 / 3));
                        var depth = frame.Depth(centre);
                        if (depth < -0.08 || depth > wall.Thickness + 0.08) continue;
                        var point = frame.Project(centre);
                        if (!core.Contains(point)) continue;
                        var start = frame.World(point, -0.08);
                        var distinct = true;
                        for (var j = 0; j < samples; j++)
                            if ((starts[j] - start).Length < 0.05) { distinct = false; break; }
                        if (distinct) starts[samples++] = start;
                    }
            }
            if (samples < 2 || (solid = Probe(samples)) == 0) return false;
        }
        var types = new List<(WallMaterial, double)>();
        var skins = new List<(WallMaterial, double)>();
        var owners = new HashSet<string>();
        wall.Shells.Clear();
        result.SelectedParts = 0;
        for (var i = 0; i < parts.Count; i++)
        {
            var weight = Count(hits[i] & solid);
            result.Selected[i] |= weight != 0;
            if (!result.Selected[i]) continue;
            if (owners.Add(shells[i])) wall.Shells.Add(new WallShell { Path = shells[i] });
            result.SelectedParts++;
            if (weight == 0) continue;
            if (Uses(parts[i], PartRole.BallisticCollider) && ballistic?[i] is string kind &&
                WallMaterials.FromBallistic(kind) is WallMaterial type) types.Add((type, weight));
            if (Uses(parts[i], PartRole.Visual) && visual?[i] is string name &&
                WallMaterials.FromVisual(name) is WallMaterial skin) skins.Add((skin, weight));
        }
        if (result.MaterialSource != "ballistic")
        {
            result.Material = WallMaterials.Dominant(types) ?? WallMaterials.Dominant(skins) ?? result.Material;
            result.MaterialSource = types.Count != 0 ? "ballistic" : skins.Count != 0 ? "visual" : result.MaterialSource;
            WallMaterials.Apply(wall, result.Material);
        }
        wall.VolumeCut = true;
        wall.FullColliderRims = false;
        wall.CutBefore = Math.Max(wall.CutBefore, 0.08);
        wall.CutAfter = Math.Max(wall.CutAfter, 0.08);
        return true;
    }

    // Every kept part's shell, in first-seen order. Visual rims: the shell showing most of the front gets
    // [0, middle], the one showing most of the back [middle, t] (one shell for both: [0, t]); the middle
    // is the discovered split between two shells' solids when there was one.
    private static List<WallShell> RimShells(WallDefinition original, IReadOnlyList<string> shells, bool[] selected, Dictionary<string, double> front,
        Dictionary<string, double> back, double shift, double thickness)
    {
        var frontOwner = Best(front);
        var backOwner = Best(back);
        var middle = thickness / 2;
        foreach (var shell in original.Shells)
            foreach (var rim in shell.Rims)
                if (rim[0] <= 1e-6 && rim[1] < original.Thickness - 1e-6 && rim[1] - shift > 0.02 && rim[1] - shift < thickness - 0.02) middle = rim[1] - shift;
        var result = new List<WallShell>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < shells.Count; index++)
        {
            if (!selected[index] || !seen.Add(shells[index])) continue;
            var shell = new WallShell { Path = shells[index] };
            var key = shells[index];
            var isFront = key == frontOwner;
            var isBack = key == backOwner;
            if ((isFront && (isBack || backOwner == null)) || (isBack && frontOwner == null)) shell.Rims.Add(new[] { 0.0, thickness });
            else if (isFront) shell.Rims.Add(new[] { 0.0, Math.Round(middle, 4) });
            else if (isBack) shell.Rims.Add(new[] { Math.Round(middle, 4), thickness });
            result.Add(shell);
        }
        return result;
    }

    private static string? Best(Dictionary<string, double> coverage)
    {
        string? best = null;
        var area = 0.0;
        foreach (var pair in coverage)
            if (pair.Value > area || (pair.Value == area && best != null && string.CompareOrdinal(pair.Key, best) < 0))
            {
                best = pair.Key;
                area = pair.Value;
            }
        return best;
    }

    private static List<Plane> Planes(List<Face> faces, IReadOnlyList<SurgeryPart> parts, bool[] selected)
    {
        var buckets = new Dictionary<(long, int), Plane>();
        foreach (var face in faces)
        {
            if (!selected[face.Part]) continue;
            var key = ((long)Math.Round(face.Depth / Bucket), face.Facing);
            if (!buckets.TryGetValue(key, out var plane)) buckets[key] = plane = new Plane { Facing = face.Facing };
            plane.Area += face.Area;
            plane.DepthSum += face.Depth * face.Area;
            var uses = parts[face.Part].Uses;
            for (var index = 0; index < uses.Count; index++)
            {
                var use = uses[index];
                plane.Roles[use] = (plane.Roles.TryGetValue(use, out var sum) ? sum : 0) + face.Area;
            }
        }
        var sorted = new List<Plane>(buckets.Values);
        foreach (var plane in sorted) plane.Depth = plane.DepthSum / plane.Area;
        sorted.Sort((x, y) => x.Facing != y.Facing ? x.Facing.CompareTo(y.Facing) : x.Depth.CompareTo(y.Depth));
        var merged = new List<Plane>();
        foreach (var plane in sorted)
        {
            var last = merged.Count > 0 ? merged[merged.Count - 1] : null;
            if (last != null && last.Facing == plane.Facing && plane.Depth - last.Depth <= MergeGap)
            {
                last.DepthSum += plane.DepthSum;
                last.Area += plane.Area;
                last.Depth = last.DepthSum / last.Area;
                foreach (var pair in plane.Roles) last.Roles[pair.Key] = (last.Roles.TryGetValue(pair.Key, out var sum) ? sum : 0) + pair.Value;
                continue;
            }
            merged.Add(plane);
        }
        return merged;
    }

    private static double Visual(Plane plane) => plane.Roles.TryGetValue(PartRole.Visual, out var area) ? area : 0;

    internal static bool Uses(SurgeryPart part, PartRole role)
    {
        for (var index = 0; index < part.Uses.Count; index++)
            if (part.Uses[index] == role) return true;
        return false;
    }

    private static double Clipped(ConvexPolygon2 region, Point2 pa, Point2 pb, Point2 pc)
    {
        var signed = (pb - pa).Cross(pc - pa);
        if (Math.Abs(signed) < 1e-12) return 0;
        return signed > 0 ? region.OverlapArea(pa, pb, pc) : region.OverlapArea(pa, pc, pb);
    }

    private static double[] ToArray(Vec3 v) => new[] { Math.Round(v.X, 6), Math.Round(v.Y, 6), Math.Round(v.Z, 6) };

    private static string F(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);
}
