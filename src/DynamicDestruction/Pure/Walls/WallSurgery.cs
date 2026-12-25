using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Walls;

public sealed class SurgeryPart
{
    public SurgeryPart(string id, PartRole role, int shellIndex, MeshData source, Affine localToWorld, IReadOnlyList<PartRole>? uses = null)
    {
        Id = id;
        Role = role;
        Uses = uses ?? new[] { role };
        foreach (var use in Uses)
            if (use == PartRole.MovementCollider || use == PartRole.BallisticCollider) HasCollision = true;
        ShellIndex = shellIndex;
        Source = source;
        LocalToWorld = localToWorld;
    }

    public string Id { get; }
    // If several objects share the mesh: any role that gets rims wins (see PartRoles.GetsRims).
    public PartRole Role { get; }
    // Every role the mesh plays: one mesh can be the shadow caster, the ballistic and the movement
    // collider at once (Factory's exterior walls), and the survey must count it for each.
    public IReadOnlyList<PartRole> Uses { get; }
    public bool HasCollision { get; }
    public int ShellIndex { get; }
    public MeshData Source { get; }
    public Affine LocalToWorld { get; }

    private TriangleMask? _regionMask;
    private WallBox _maskBox;
    private (Vec3, Vec3, Vec3, Vec3) _maskFrame;

    // Triangles that can be touched by holes inside box (cached: the source never
    // changes; one wall's rebuilds never run concurrently). Callers copy it before cutting.
    public TriangleMask RegionMask(WallFrame frame, WallBox box)
    {
        // The loading worker and a rebuild worker can ask for one shared part at once.
        lock (_maskLock)
        {
            var axes = (frame.Origin, frame.Normal, frame.U, frame.V);
            if (_regionMask == null || !_maskBox.Equals(box) || !_maskFrame.Equals(axes))
            {
                _regionMask = TriangleMask.Near(Source, LocalToWorld, frame, box);
                _maskBox = box;
                _maskFrame = axes;
            }
            return _regionMask.Copy();
        }
    }

    private readonly object _maskLock = new();
}

public sealed class SurgeryOutput
{
    public SurgeryOutput(SurgeryPart part, CutResult cut, int rimTriangles, double milliseconds)
    {
        Part = part;
        Cut = cut;
        RimTriangles = rimTriangles;
        Milliseconds = milliseconds;
    }

    public SurgeryPart Part { get; }
    public CutResult Cut { get; }
    public int RimTriangles { get; }
    public double Milliseconds { get; }
    public bool Changed => Cut.Changed;
}

// Geometry decisions made with every part present. Shared mesh
// rebuilds may see only a subset of an unchanged neighbour's parts.
public sealed class SurfacePlan
{
    internal readonly HashSet<(int Hole, SurgeryPart Part)> RimOwners = new();
    internal readonly List<ConvexPolygon2> Outlines = new();
    public IReadOnlyList<ConvexPolygon2> Holes => Outlines;
}

public sealed class SurfaceJob
{
    public SurfaceJob(WallDefinition definition, IReadOnlyList<ConvexPolygon2> holes, SurfacePlan? published = null)
    {
        Published = published;
        Plan = published ?? new SurfacePlan();
        Definition = definition;
        Holes = holes;
    }

    public WallDefinition Definition { get; }
    public IReadOnlyList<ConvexPolygon2> Holes { get; }
    internal SurfacePlan? Published { get; }
    public SurfacePlan Plan { get; internal set; }
}

public static class WallSurgery
{
    // Outline edges shorter than this are merged away before cutting (they only make slivers).
    public const double MinOutlineEdge = 0.005;

    public static CutSpec Spec(WallDefinition definition, ConvexPolygon2 hole) =>
        new CutSpec(definition.Frame(), -definition.CutBefore, definition.Thickness + definition.CutAfter, definition.DepthTolerance, hole.Simplified(MinOutlineEdge), definition.VolumeCut || definition.FullColliderRims);

    public static List<SurgeryOutput> Run(WallDefinition definition, IReadOnlyList<SurgeryPart> parts, ConvexPolygon2 hole) =>
        Run(definition, parts, new[] { hole });

    // Cuts after a part's first edit its own copy in place (tests compare against copying).
    public static bool InPlace { get; set; } = true;

    // Leaves cores for the game's own job workers and the loading thread.
    private static readonly int CutThreads = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2));

    // How far beyond the region (and the slab) triangles are still tested (m).
    public const double MaskMargin = 0.05;

    // Thin dressings that sit on a fitted floor (fabric, scattered rubble) can leave a
    // physical lid over a cut. Extend only that part, never the slab or crossing geometry.
    private const double FloorRelief = 0.13;
    private static bool TopLayer(SurgeryPart part, WallDefinition wall, WallFrame frame)
    {
        if (!wall.FullColliderRims || frame.Normal.Y < 0.99 || wall.CutAfter >= FloorRelief) return false;
        var min = double.MaxValue;
        var max = double.MinValue;
        for (var i = 0; i < part.Source.VertexCount; i++)
        {
            var d = frame.Depth(part.LocalToWorld.Point(part.Source.Position(i)));
            if (d < -wall.DepthTolerance || d > wall.Thickness + FloorRelief) return false;
            min = Math.Min(min, d);
            max = Math.Max(max, d);
        }
        return min <= wall.Thickness + wall.DepthTolerance &&
            max > wall.Thickness + wall.CutAfter + wall.DepthTolerance;
    }

    // A vertical cut can extend behind the inside paint to catch relief.
    // Keep it above the finished floor. Test three positions on each side of
    // the depth limit so a loose prop or a wall cap cannot supply the sill.
    private static ConvexPolygon2 AboveFloor(WallDefinition wall, ConvexPolygon2 hole, WallFrame frame,
        WallBox box, int job, IReadOnlyList<SurgeryPart> parts, IReadOnlyList<int[]> shells)
    {
        if (!wall.FullColliderRims || frame.V.Y < 0.999) return hole;
        var (lo, hi) = hole.Bounds();
        if (hi.U - lo.U < 0.35 || hi.V - lo.V < 0.55) return hole;
        var height = Math.Min(0.24, (hi.V - lo.V) * 0.2);
        var floor = lo.V;
        var samples = new Vec3[12];
        for (var side = 0; side < 2; side++)
        {
            var edge = side == 0 ? -wall.CutBefore - wall.DepthTolerance :
                wall.Thickness + wall.CutAfter + wall.DepthTolerance;
            for (var i = 0; i < 6; i++)
                samples[side * 6 + i] = frame.World(new Point2(lo.U + (hi.U - lo.U) * (0.3 + 0.2 * (i % 3)),
                    lo.V + height), edge + (i < 3 ? -0.025 : 0.025));
        }
        var levels = new Dictionary<int, int>();
        for (var index = 0; index < parts.Count; index++)
        {
            var part = parts[index];
            if (shells[index][job] < 0 || part.Role != PartRole.Visual || !StructuralSkin(part.Id)) continue;
            var mask = part.RegionMask(frame, box);
            for (var sub = 0; sub < mask.SubMeshCount; sub++)
            {
                var indices = part.Source.SubMeshes[sub];
                var flags = mask[sub];
                for (var t = 0; t < flags.Count; t++)
                {
                    if (!flags[t]) continue;
                    var a = part.LocalToWorld.Point(part.Source.Position(indices[t * 3]));
                    var v = frame.Project(a).V;
                    if (v < lo.V - 0.001 || v > lo.V + height) continue;
                    var b = part.LocalToWorld.Point(part.Source.Position(indices[t * 3 + 1]));
                    var c = part.LocalToWorld.Point(part.Source.Position(indices[t * 3 + 2]));
                    if (Math.Abs(frame.Project(b).V - v) > 0.001 || Math.Abs(frame.Project(c).V - v) > 0.001) continue;
                    var level = (int)Math.Round(v * 1000);
                    levels.TryGetValue(level, out var bits);
                    for (var i = 0; i < samples.Length; i++)
                        if ((bits & (1 << i)) == 0 && MeshChecks.RayTriangle(samples[i], -frame.V, a, b, c, false, out _))
                            bits |= 1 << i;
                    levels[level] = bits;
                    if ((bits & 63) == 63 || (bits >> 6) == 63) floor = Math.Max(floor, level * 0.001 + 0.0015);
                }
            }
        }
        if (floor <= lo.V) return hole;
        return hole.Intersect(ConvexPolygon2.Rectangle(lo.U - 1, hi.U + 1, floor, hi.V + 1)) ?? hole;
    }

    public static WallBox MaskBox(WallDefinition definition, IReadOnlyList<ConvexPolygon2> holes)
    {
        var (min, max) = (holes.Count == 0 ? definition.RegionPolygon() : holes[0]).Bounds();
        double uMin = min.U, uMax = max.U, vMin = min.V, vMax = max.V;
        foreach (var hole in holes)
        {
            var (hMin, hMax) = hole.Bounds();
            uMin = Math.Min(uMin, hMin.U);
            uMax = Math.Max(uMax, hMax.U);
            vMin = Math.Min(vMin, hMin.V);
            vMax = Math.Max(vMax, hMax.V);
        }
        var tolerance = definition.DepthTolerance;
        var after = definition.FullColliderRims && definition.Normal[1] >= 0.99
            ? Math.Max(FloorRelief, definition.CutAfter) : definition.CutAfter;
        return new WallBox(uMin, uMax, vMin, vMax, -definition.CutBefore - tolerance, definition.Thickness + after + tolerance).Grown(MaskMargin);
    }

    // Union of convex holes: (1) every hole is cut in turn (each cut is exact and crack-free on its
    // input, so the result is the union); (2) rims per hole from the final outline vertices, with
    // breakpoints where other outlines cross; (3) every hole is cut again so rims of one hole that
    // run through another hole are trimmed (rims lie on their own outline and are kept by it).
    public static List<SurgeryOutput> Run(WallDefinition definition, IReadOnlyList<SurgeryPart> parts, IReadOnlyList<ConvexPolygon2> holes) =>
        Run(definition, parts, holes, CancellationToken.None);

    public static List<SurgeryOutput> Run(WallDefinition definition, IReadOnlyList<SurgeryPart> parts, IReadOnlyList<ConvexPolygon2> holes, CancellationToken cancel,
        bool useMasks = true)
    {
        var shellOf = new int[parts.Count][];
        for (var index = 0; index < parts.Count; index++) shellOf[index] = new[] { parts[index].ShellIndex };
        return RunShared(new[] { new SurfaceJob(definition, holes) }, parts, shellOf, cancel, useMasks);
    }

    // Several walls whose shells share meshes (discovered panels: one room shell carries all its walls): every part is cut
    // by the holes of every wall that includes its shell and gets rims from each of those walls' own rim ranges.
    // shellOf[part][job] is the part's shell index in that job's definition, or -1. Parts no job touches come back unchanged.
    public static List<SurgeryOutput> RunShared(IReadOnlyList<SurfaceJob> jobs, IReadOnlyList<SurgeryPart> parts, IReadOnlyList<int[]> shellOf, CancellationToken cancel,
        bool useMasks = true, bool separateVisualRims = false)
    {
        var frames = new WallFrame[jobs.Count];
        var maskBoxes = new WallBox[jobs.Count];
        var specs = new List<CutSpec>[jobs.Count];
        var crossings = new IReadOnlyList<double>[jobs.Count][][];
        var openings = new int[jobs.Count][];
        for (var job = 0; job < jobs.Count; job++)
        {
            var definition = jobs[job].Definition;
            frames[job] = definition.Frame();
            maskBoxes[job] = MaskBox(definition, jobs[job].Holes);
            specs[job] = new List<CutSpec>(jobs[job].Holes.Count);
            var surface = jobs[job];
            if (surface.Published == null)
            {
                surface.Plan = new SurfacePlan();
                foreach (var hole in surface.Holes)
                    surface.Plan.Outlines.Add(AboveFloor(definition, hole, frames[job], maskBoxes[job], job, parts, shellOf));
            }
            foreach (var hole in surface.Plan.Holes) specs[job].Add(Spec(definition, hole));
            var outlines = new List<ConvexPolygon2>(specs[job].Count);
            foreach (var spec in specs[job]) outlines.Add(spec.Hole);
            crossings[job] = Crossings(outlines);
            openings[job] = Openings(outlines);
        }

        // Phase 1: cut every part by the holes of every wall it belongs to. Parts are independent and
        // cut in parallel (a 7-wall hut on Customs: 8 parts of ~100 ms in sequence); rim ownership
        // below depends on part order and is replayed in order afterwards.
        var cutArray = new PartCut[parts.Count];
        var relevant = new List<int>[parts.Count];
        var removals = new List<(int Job, int Hole, double Area)>[parts.Count];
        void CutPart(int partIndex)
        {
            var part = parts[partIndex];
            var timer = Stopwatch.StartNew();
            var partJobs = new List<int>(1);
            for (var job = 0; job < jobs.Count; job++)
                if (shellOf[partIndex][job] >= 0 && specs[job].Count > 0) partJobs.Add(job);
            relevant[partIndex] = partJobs;
            var cut = new PartCut(part);
            var removed = removals[partIndex] = new List<(int, int, double)>();
            if (useMasks && partJobs.Count != 0)
            {
                for (var i = partJobs.Count - 1; i >= 0; i--)
                {
                    var job = partJobs[i];
                    var mask = part.RegionMask(frames[job], maskBoxes[job]);
                    if (mask.Count == 0) { partJobs.RemoveAt(i); continue; }
                    if (cut.Mask == null) { cut.Mask = mask; continue; }
                    for (var sub = 0; sub < mask.SubMeshCount; sub++)
                        for (var t = 0; t < mask[sub].Count; t++) cut.Mask[sub][t] |= mask[sub][t];
                }
                if (partJobs.Count > 1 || partJobs.Count == 1 && specs[partJobs[0]].Count > 1) cut.ExtractRegion();
            }
            foreach (var job in partJobs)
            {
                var wall = jobs[job].Definition;
                var extend = TopLayer(part, wall, frames[job]);
                for (var hole = 0; hole < specs[job].Count; hole++)
                {
                    var original = specs[job][hole];
                    var spec = extend ? new CutSpec(original.Frame, original.DepthMin, wall.Thickness + FloorRelief,
                        original.DepthTolerance, original.Hole, original.ClipDepth) : original;
                    cancel.ThrowIfCancellationRequested();
                    var result = HoleCutter.Cut(cut.Mesh, part.LocalToWorld, spec, cut.Mask, cut.Owned && InPlace, false, cut.Origins);
                    cut.Owned = true;
                    cut.Mask = result.Mask;
                    Accumulate(cut.Stats, result.Stats);
                    if (result.Stats.RemovedArea > 1e-9)
                    {
                        cut.Touched.Add((job, hole));
                        removed.Add((job, hole, result.Stats.RemovedArea));
                    }
                    for (var index = 0; index < cut.Removed.Length; index++) cut.Removed[index] += result.RemovedAreaPerSubMesh[index];
                    if (cut.Template < 0) cut.Template = result.TemplateVertex;
                    cut.Mesh = result.Mesh;
                }
            }
            cut.Milliseconds = timer.Elapsed.TotalMilliseconds;
            cutArray[partIndex] = cut;
        }
        if (parts.Count < 2) { for (var partIndex = 0; partIndex < parts.Count; partIndex++) CutPart(partIndex); }
        else
        {
            try
            {
                Parallel.For(0, parts.Count, new ParallelOptions { MaxDegreeOfParallelism = CutThreads }, CutPart);
            }
            catch (AggregateException error)
            {
                cancel.ThrowIfCancellationRequested();
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerExceptions[0]).Throw();
            }
        }
        var cuts = new List<PartCut>(cutArray);

        // How much of an opening's outline runs along the slab's faces on this part. Window panes and frames in the opening
        // are cut too, but edges drawn on them leave the wall around them paper-thin.
        var faces = new Dictionary<(int Part, int Job, int Opening), double>();
        double Outline(int partIndex, int job, int opening)
        {
            if (faces.TryGetValue((partIndex, job, opening), out var known)) return known;
            var cut = cuts[partIndex];
            var thickness = jobs[job].Definition.Thickness;
            var total = 0.0;
            foreach (var (other, hole) in cut.Touched)
            {
                if (other != job || openings[job][hole] != opening) continue;
                var outline = specs[job][hole].Hole;
                var spans = new (double From, double To)[outline.Count * 2];
                for (var i = 0; i < spans.Length; i++) spans[i] = (1, 0);
                foreach (var vertex in HoleCutter.Boundary(cut.Mesh, cut.Part.LocalToWorld, specs[job][hole], cut.Mask))
                {
                    if (vertex.Depth >= 0.03 && vertex.Depth <= thickness - 0.03) continue;
                    ref var span = ref spans[vertex.Edge * 2 + (vertex.Depth < 0.03 ? 0 : 1)];
                    span = (Math.Min(span.From, vertex.Along), Math.Max(span.To, vertex.Along));
                }
                for (var i = 0; i < spans.Length; i++)
                    if (spans[i].To > spans[i].From)
                        total += (spans[i].To - spans[i].From) * (outline[(i / 2 + 1) % outline.Count] - outline[i / 2]).Length;
            }
            return faces[(partIndex, job, opening)] = total;
        }

        // Several panels can share a renderer. Choose the visual owner separately
        // for each aperture, never from the total damage to an entire building.
        // Pieces of one blast overlap. Choose edge owners per connected opening so two
        // coincident proxies cannot each win some of its pieces.
        var visible = new HashSet<(int Job, int Opening)>();
        var owners = new Dictionary<(int Job, int Opening, PartRole Role, string Shell, string Lod), (int Part, double Area)>();
        var partArea = new Dictionary<(int Job, int Opening, PartRole Role, string Shell, string Lod), double>();
        for (var partIndex = 0; partIndex < parts.Count; partIndex++)
        {
            var part = parts[partIndex];
            partArea.Clear();
            foreach (var (job, hole, removedArea) in removals[partIndex])
            {
                var wall = jobs[job].Definition;
                if (!((part.Role == PartRole.Visual && (!wall.FullColliderRims || StructuralSkin(part.Id))) ||
                    wall.FullColliderRims && part.Role == PartRole.Shadow)) continue;
                var opening = openings[job][hole];
                if (part.Role == PartRole.Visual) visible.Add((job, opening));
                var key = (job, opening, part.Role, wall.FullColliderRims ? "" : wall.Shells[shellOf[partIndex][job]].Path, RimLod(wall, part.Id));
                var area = (partArea.TryGetValue(key, out var sum) ? sum : 0) + removedArea;
                partArea[key] = area;
                if (wall.FullColliderRims && part.Role == PartRole.Visual && (area = Outline(partIndex, job, opening)) <= 0) continue;
                if (!owners.TryGetValue(key, out var prior) || prior.Part == partIndex ||
                    (wall.FullColliderRims && part.HasCollision != parts[prior.Part].HasCollision &&
                        (part.Role != PartRole.Visual || Math.Min(area, prior.Area) > 0.5 * Math.Max(area, prior.Area))
                        ? part.HasCollision : area > prior.Area))
                    owners[key] = (partIndex, area);
            }
        }

        // Layers in the cut bands (a ceiling under a floor, a finish on a wall) are cut
        // without their own edge. Close each measured opening from the outermost cut
        // skin to the innermost so it does not read as separate paper-thin sheets.
        var reach = new Dictionary<(int Job, int Opening), (double Min, double Max)>();
        foreach (var cut in cuts)
        {
            if (cut.Part.Role != PartRole.Visual || !StructuralSkin(cut.Part.Id)) continue;
            foreach (var (job, hole) in cut.Touched)
            {
                var definition = jobs[job].Definition;
                if (!definition.FullColliderRims || definition.CutBefore <= 0 && definition.CutAfter <= 0) continue;
                var min = 0.0;
                var max = definition.Thickness;
                var opening = openings[job][hole];
                if (reach.TryGetValue((job, opening), out var known)) (min, max) = known;
                foreach (var vertex in HoleCutter.Boundary(cut.Mesh, cut.Part.LocalToWorld, specs[job][hole], cut.Mask))
                {
                    if (vertex.Depth < min && vertex.Depth >= -definition.CutBefore - 0.002) min = vertex.Depth;
                    if (vertex.Depth > max && vertex.Depth <= definition.Thickness + definition.CutAfter + 0.002) max = vertex.Depth;
                }
                reach[(job, opening)] = (min, max);
            }
        }

        // Phase 2. Only the dominant mesh in each LOD gets a strip, otherwise
        // painted overlays and shadow proxies can produce coincident surfaces.
        var outputs = new List<SurgeryOutput>(parts.Count);
        for (var partIndex = 0; partIndex < cuts.Count; partIndex++)
        {
            var cut = cuts[partIndex];
            var part = cut.Part;
            var timer = Stopwatch.StartNew();
            var mesh = cut.Mesh;
            var mask = cut.Mask;
            var stats = cut.Stats;
            var changed = stats.Removed + stats.Clipped > 0;
            var rims = 0;
            var holeCount = 0;
            foreach (var job in relevant[partIndex]) holeCount += specs[job].Count;
            if (changed && PartRoles.GetsRims(part.Role))
            {
                // Keep new interior faces out of the intact painted surface material.
                var separate = separateVisualRims && part.Role == PartRole.Visual;
                if (separate)
                {
                    mesh.SubMeshes.Add(new List<int>());
                    mask?.Extend(mesh);
                }
                foreach (var job in relevant[partIndex])
                {
                    var definition = jobs[job].Definition;
                    if (definition.VolumeCut) continue; // Sparse and curved geometry has no continuous slab to cap.
                    // Fences, grilles and sheet panels: a strip only repeats their texture across the cut. Hollow metal
                    // platforms and walls still need one to close the gap between their faces.
                    if (definition.Material == WallMaterials.SheetMetal.Key && definition.Thickness < 0.08) continue;
                    // One real skin per LOD bridges both faces, even if the fitted
                    // panel spans multiple rooms and this hit misses a shell.
                    var full = definition.FullColliderRims;
                    // Some shadow casters share the mesh with a ballistic collider.
                    // A compulsory collision edge takes precedence over LOD deduplication.
                    var solid = full && part.HasCollision;
                    if (!solid && full && part.Role == PartRole.Visual && !StructuralSkin(part.Id)) continue;
                    var shell = definition.Shells[shellOf[partIndex][job]];
                    var ranges = full ? null : shell.RimRanges();
                    for (var hole = 0; hole < specs[job].Count; hole++)
                    {
                        if (full)
                            ranges = new List<RimRange> { reach.TryGetValue((job, openings[job][hole]), out var span)
                                ? new RimRange(span.Min, span.Max) : new RimRange(0, definition.Thickness) };
                        if (ranges!.Count == 0 || !cut.Touched.Contains((job, hole))) continue;
                        var surface = jobs[job];
                        var physical = solid && (part.Role != PartRole.Visual || Outline(partIndex, job, openings[job][hole]) > 0);
                        if (surface.Published != null)
                        {
                            if (!surface.Published.RimOwners.Contains((hole, part))) continue;
                        }
                        else
                        {
                            if (!physical && full && part.Role == PartRole.Shadow && !visible.Contains((job, openings[job][hole]))) continue;
                            if (!physical && (part.Role == PartRole.Visual || full && part.Role == PartRole.Shadow) &&
                                (!owners.TryGetValue((job, openings[job][hole], part.Role, full ? "" : shell.Path, RimLod(definition, part.Id)), out var owner) ||
                                    owner.Part != partIndex)) continue;
                            surface.Plan.RimOwners.Add((hole, part));
                        }
                        var boundary = HoleCutter.Boundary(mesh, part.LocalToWorld, specs[job][hole], mask);
                        var outline = new CutResult(mesh, stats, boundary, cut.Removed, cut.Template);
                        foreach (var range in ranges)
                        {
                            rims += RimBuilder.Build(outline, part.LocalToWorld, specs[job][hole], range, separate ? mesh.SubMeshes.Count - 1 : outline.DominantSubMesh, definition.RimUvPerMetre, crossings[job][hole]);
                            // Rim triangles are appended: the mask grows with them so the next boundary search stays masked.
                            mask?.Extend(mesh);
                        }
                    }
                }
                if (holeCount > 1 && rims > 0)
                {
                    mask?.Extend(mesh);
                    foreach (var job in relevant[partIndex])
                        foreach (var spec in specs[job])
                        {
                            cancel.ThrowIfCancellationRequested();
                            var trim = HoleCutter.Cut(mesh, part.LocalToWorld, spec, mask, InPlace, false, cut.Origins);
                            mesh = trim.Mesh;
                            mask = trim.Mask;
                        }
                }
            }
            if (mesh.SubMeshes.Count > part.Source.SubMeshes.Count && mesh.SubMeshes[mesh.SubMeshes.Count - 1].Count == 0)
                mesh.SubMeshes.RemoveAt(mesh.SubMeshes.Count - 1);
            cut.Rejoin(mesh);
            stats.TrianglesOut = mesh.TriangleCount;
            stats.VerticesAdded = mesh.VertexCount - part.Source.VertexCount;
            var output = new CutResult(mesh, stats, new List<BoundaryVertex>(), cut.Removed, cut.Template);
            outputs.Add(new SurgeryOutput(part, output, rims, cut.Milliseconds + timer.Elapsed.TotalMilliseconds));
        }
        return outputs;
    }

    private sealed class PartCut
    {
        public PartCut(SurgeryPart part)
        {
            Part = part;
            Mesh = part.Source;
            Removed = new double[part.Source.SubMeshes.Count];
        }

        public SurgeryPart Part { get; }
        public MeshData Mesh { get; set; }
        public TriangleMask? Mask { get; set; }
        // The mesh is this surgery's own copy (after the first cut): later cuts edit it in place.
        public bool Owned { get; set; }
        public CutStats Stats { get; } = new CutStats();
        public double[] Removed { get; }
        public int Template { get; set; } = -1;
        public double Milliseconds { get; set; }
        // The part's shell (by path) for rim ownership; empty when no wall cuts the part.
        public readonly HashSet<(int Job, int Hole)> Touched = new();

        private TriangleMask? _region;
        public List<int>[]? Origins { get; private set; }

        // Carry the source triangle number through splits so the static runs can be spliced
        // back once, in exactly the order of a full cut (including transparent surfaces).
        public void ExtractRegion()
        {
            _region = Mask!;
            Mask = null;
            Mesh = Part.Source.Clone();
            Owned = true;
            Origins = new List<int>[Mesh.SubMeshes.Count];
            for (var sub = 0; sub < Origins.Length; sub++)
            {
                var ids = Origins[sub] = new List<int>();
                var source = Part.Source.SubMeshes[sub];
                var target = Mesh.SubMeshes[sub];
                target.Clear();
                for (var t = 0; t < _region[sub].Count; t++)
                {
                    if (!_region[sub][t]) continue;
                    ids.Add(t);
                    for (var k = 0; k < 3; k++) target.Add(source[t * 3 + k]);
                }
            }
        }

        public void Rejoin(MeshData result)
        {
            if (Origins == null || _region == null) return;
            Stats.TrianglesIn = Part.Source.TriangleCount;
            for (var sub = 0; sub < Origins.Length; sub++)
            {
                var source = Part.Source.SubMeshes[sub];
                var region = result.SubMeshes[sub];
                var ids = Origins[sub];
                var output = new List<int>(source.Count + region.Count);
                var next = 0;
                for (var t = 0; t < _region[sub].Count; t++)
                {
                    if (!_region[sub][t])
                    {
                        Stats.Kept++;
                        for (var k = 0; k < 3; k++) output.Add(source[t * 3 + k]);
                        continue;
                    }
                    while (next < ids.Count && ids[next] == t)
                    {
                        for (var k = 0; k < 3; k++) output.Add(region[next * 3 + k]);
                        next++;
                    }
                }
                for (var i = next * 3; i < region.Count; i++) output.Add(region[i]);
                result.SubMeshes[sub] = output;
            }
        }

    }

    // Factory uses large Cube helper meshes coincident with the actual walls.
    // Keep cutting them, but never extrude their material across the opening.
    public static bool StructuralSkin(string name) =>
        !name.Equals("Cube", StringComparison.OrdinalIgnoreCase) &&
        name.IndexOf("_SHADOW_", StringComparison.OrdinalIgnoreCase) < 0 &&
        name.IndexOf("stencil", StringComparison.OrdinalIgnoreCase) < 0 &&
        name.IndexOf("decal", StringComparison.OrdinalIgnoreCase) < 0;

    private static string RimLod(WallDefinition wall, string name)
    {
        var lod = LodLevel(name);
        return wall.FullColliderRims && lod.Length == 0 ? "LOD0" : lod;
    }

    // "LOD1" from "..._SHADOW_LOD1" / "..._VP_LOD0"; empty when the name has no LOD level.
    public static string LodLevel(string name)
    {
        var at = name.LastIndexOf("LOD", StringComparison.OrdinalIgnoreCase);
        if (at < 0 || at + 3 >= name.Length || !char.IsDigit(name[at + 3])) return "";
        return name.Substring(at, 4).ToUpperInvariant();
    }

    // For each hole and edge: where other holes' outlines cross that edge (0..1 along it).
    // For each hole, the lowest index of the overlapping holes it is connected to.
    private static int[] Openings(IReadOnlyList<ConvexPolygon2> holes)
    {
        var root = new int[holes.Count];
        for (var i = 0; i < root.Length; i++) root[i] = i;
        int Find(int i) => root[i] == i ? i : root[i] = Find(root[i]);
        for (var a = 0; a < holes.Count; a++)
            for (var b = a + 1; b < holes.Count; b++)
                if (holes[a].Intersect(holes[b]) != null)
                {
                    int ra = Find(a), rb = Find(b);
                    root[Math.Max(ra, rb)] = Math.Min(ra, rb);
                }
        for (var i = 0; i < root.Length; i++) root[i] = Find(i);
        return root;
    }

    private static IReadOnlyList<double>[][] Crossings(IReadOnlyList<ConvexPolygon2> holes)
    {
        var result = new IReadOnlyList<double>[holes.Count][];
        for (var a = 0; a < holes.Count; a++)
        {
            result[a] = new IReadOnlyList<double>[holes[a].Count];
            for (var edge = 0; edge < holes[a].Count; edge++)
            {
                var list = new List<double>();
                var p = holes[a][edge];
                var q = holes[a][(edge + 1) % holes[a].Count];
                for (var b = 0; b < holes.Count; b++)
                {
                    if (b == a) continue;
                    for (var other = 0; other < holes[b].Count; other++)
                    {
                        var r = holes[b][other];
                        var s = holes[b][(other + 1) % holes[b].Count];
                        if (SegmentCrossing(p, q, r, s, out var t)) list.Add(t);
                    }
                }
                list.Sort();
                result[a][edge] = list;
            }
        }
        return result;
    }

    private static bool SegmentCrossing(Point2 p, Point2 q, Point2 r, Point2 s, out double t)
    {
        t = 0;
        var d1 = q - p;
        var d2 = s - r;
        var denominator = d1.Cross(d2);
        if (System.Math.Abs(denominator) < 1e-12) return false;
        t = (r - p).Cross(d2) / denominator;
        var u = (r - p).Cross(d1) / denominator;
        return t > 1e-9 && t < 1 - 1e-9 && u >= 0 && u <= 1;
    }

    private static void Accumulate(CutStats total, CutStats cut)
    {
        // Input counts are those of the first cut; the rest sum over the holes.
        if (total.TrianglesIn == 0) total.TrianglesIn = cut.TrianglesIn;
        total.Kept = cut.Kept;
        total.Removed += cut.Removed;
        total.Clipped += cut.Clipped;
        total.TrianglesOut = cut.TrianglesOut;
        total.VerticesAdded += cut.VerticesAdded;
        total.Straddling += cut.Straddling;
        total.Repaired += cut.Repaired;
        total.RemovedArea += cut.RemovedArea;
    }
}
