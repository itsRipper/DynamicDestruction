using System;
using System.Collections.Generic;
using System.Threading;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;

namespace DynamicDestruction.Pure.Discovery;

public sealed class SurfaceMesh
{
    public SurfaceMesh(string shellPath, IReadOnlyList<Vec3> triangles)
    {
        ShellPath = shellPath;
        Triangles = triangles;
    }

    // The object whose children are the collider, render and ballistic meshes (the shell).
    public string ShellPath { get; }
    public IReadOnlyList<Vec3> Triangles { get; }
}

public enum SlabKind
{
    Wall,
    Floor,
}

// Front face at depth 0 looking along -Normal, back face at Thickness looking along +Normal.
public sealed class SlabCandidate
{
    public SlabCandidate(SlabKind kind, WallFrame frame, double thickness, ConvexPolygon2 region, List<string> frontShells, List<string> backShells, List<string> innerShells, double? split, int component,
        ConvexPolygon2? core = null, PanelEdge[]? edges = null, double[]? ground = null, List<double[]>? doors = null, Point2? anchor = null)
    {
        Anchor = anchor ?? region.Bounds().Min;
        Edges = edges ?? Array.Empty<PanelEdge>();
        Ground = ground ?? Array.Empty<double>();
        Doors = doors ?? new List<double[]>();
        Core = core ?? region;
        Kind = kind;
        Frame = frame;
        Thickness = thickness;
        Region = region;
        FrontShells = frontShells;
        BackShells = backShells;
        Split = split;
        Component = component;
        var all = new SortedSet<string>(frontShells, StringComparer.Ordinal);
        all.UnionWith(backShells);
        all.UnionWith(innerShells);
        ShellPaths = new List<string>(all);
    }

    public SlabKind Kind { get; }
    public WallFrame Frame { get; }
    public double Thickness { get; }
    public ConvexPolygon2 Region { get; }
    public List<string> ShellPaths { get; }
    public List<string> FrontShells { get; }
    public List<string> BackShells { get; }
    // Depth (from the front face) where two shells' solids meet, if any.
    public double? Split { get; }
    // Panels cut from one connected slab share this number (they meet edge to edge).
    public int Component { get; }
    public double Area => Region.Area;
    public ConvexPolygon2 Core { get; }
    public PanelEdge[] Edges { get; }
    // Lower end of the slab's material under each cell column of the core (walls).
    public double[] Ground { get; }
    public List<double[]> Doors { get; }
    // The corner the panel is named after.
    public Point2 Anchor { get; }
}

public sealed class DiscoveryStats
{
    public double RasterMs { get; set; }
    public double SolidMs { get; set; }
    public double ComponentMs { get; set; }
    public double PanelMs { get; set; }
    public int Directions { get; set; }
    public int Cells { get; set; }
    public int SolidCells { get; set; }
    public int Components { get; set; }
    public int SkippedFaces { get; set; }

    public override string ToString() => string.Format(System.Globalization.CultureInfo.InvariantCulture,
        "raster={0:0}ms solids={1:0}ms components={2:0}ms panels={3:0}ms directions={4} cells={5} solidCells={6} slabs={7} unpairedFaces={8}",
        RasterMs, SolidMs, ComponentMs, PanelMs, Directions, Cells, SolidCells, Components, SkippedFaces);
}

public sealed class DiscoveryOptions
{
    public const float CaptureSize = 1f;
    public static DiscoveryOptions Raid() => new() { MinThickness = 0.025, MinPanelArea = 1.2, IncludeSlopes = true };
    public bool IncludeSlopes { get; set; }

    public double Cell { get; set; } = 0.2;
    public double MinThickness { get; set; } = 0.05;
    public double MaxWallThickness { get; set; } = 0.8;
    public double MaxFloorThickness { get; set; } = 1.0;
    // Solid intervals closer than this along the normal are one slab (faces of adjacent shells).
    public double JoinGap { get; set; } = 0.02;
    // Neighbouring cells belong to one slab if both faces agree within this (m).
    public double PlaneTolerance { get; set; } = 0.015;
    // Two normals are one direction within this angle (degrees).
    public double AngleTolerance { get; set; } = 0.25;
    public double MinPanelWidth { get; set; } = 1.0;
    public double MinPanelHeight { get; set; } = 1.0;
    public double MinPanelArea { get; set; } = 2.0;
    public double MinPierWidth { get; set; } = 0.6;
    public double MinPierArea { get; set; } = 0.7;
    // Panels are inset by this from the sampled coverage (cell centres are up to half a cell inside).
    public double Inset { get; set; } = 0.1;
    // Panels reach this far into neighbouring panels of the same slab (m), so holes at a shared border merge.
    public double PanelOverlap { get; set; } = 1.0;
}

// Rasterises each direction cluster's faces into a grid in the plane and sweeps the faces along the normal per cell like a
// ray through solids (front face enters, back face leaves), which also joins slabs built from several shells with internal
// faces. Cells with matching solid intervals are flood-filled into slabs, each covered with large rectangles that become
// wall definitions (convex regions).
public static class SlabDiscovery
{

    private readonly struct Hit
    {
        public Hit(double depth, int facing, int shell)
        {
            Depth = depth;
            Facing = facing;
            Shell = shell;
        }

        public double Depth { get; }
        // -1 = looks along -normal (a front face), +1 = along +normal (a back face).
        public int Facing { get; }
        public int Shell { get; }
    }

    private sealed class Direction
    {
        public Direction(Vec3 normal, SlabKind kind, Vec3 floorU)
        {
            Normal = normal;
            Kind = kind;
            if (Math.Abs(normal.Y) > 1e-7 && Math.Abs(normal.Y) < 0.99999999)
            {
                U = new Vec3(0, 1, 0).Cross(normal).Normalized();
                V = normal.Cross(U).Normalized();
            }
            else if (kind == SlabKind.Floor)
            {
                U = floorU;
                V = new Vec3(0, 1, 0).Cross(floorU); // u x v = +Y; Factory: u +X, v -Z
            }
            else
            {
                V = new Vec3(0, 1, 0);
                U = V.Cross(normal).Normalized(); // u x v = normal (admin wall: normal +Z, u +X, v +Y)
            }
        }

        public Vec3 Normal { get; }
        public Vec3 U { get; }
        public Vec3 V { get; }
        public SlabKind Kind { get; }
        public List<Face> Faces { get; } = new List<Face>();
        public Dictionary<long, List<Hit>> Cells { get; } = new Dictionary<long, List<Hit>>(CellKeyComparer.Instance);
    }

    private readonly struct Face
    {
        public Face(double au, double av, double bu, double bv, double cu, double cv, double depth, int facing, int shell)
        {
            Au = au; Av = av; Bu = bu; Bv = bv; Cu = cu; Cv = cv;
            Depth = depth;
            Facing = facing;
            Shell = shell;
        }

        public double Au { get; }
        public double Av { get; }
        public double Bu { get; }
        public double Bv { get; }
        public double Cu { get; }
        public double Cv { get; }
        public double Depth { get; }
        public int Facing { get; }
        public int Shell { get; }
    }

    private readonly struct Solid
    {
        public Solid(double front, double back, int frontShell, int backShell, double split, int[] inner)
        {
            Front = front;
            Back = back;
            FrontShell = frontShell;
            BackShell = backShell;
            Split = split;
            Inner = inner;
        }

        // Absolute depth of the first internal face pair inside this solid (NaN: none).
        public double Split { get; }
        // Shells with faces inside the solid (Area_04 in the hall 3 / boiler room wall): cut too, no rims.
        public int[] Inner { get; }
        public double Front { get; }
        public double Back { get; }
        public int FrontShell { get; }
        public int BackShell { get; }
    }

    public static List<SlabCandidate> Find(IReadOnlyList<SurfaceMesh> meshes, DiscoveryOptions? options = null, DiscoveryStats? stats = null,
        CancellationToken cancel = default)
    {
        options ??= new DiscoveryOptions();
        stats ??= new DiscoveryStats();
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var shells = new List<string>();
        var shellIndex = new Dictionary<string, int>();
        var directions = new List<Direction>();
        var slopes = new Dictionary<(int, int, int), Direction>();
        var cos = Math.Cos(options.AngleTolerance * Math.PI / 180);
        var floorU = FloorAxis(meshes);
        foreach (var mesh in meshes)
        {
            if (!shellIndex.TryGetValue(mesh.ShellPath, out var shell))
            {
                shell = shells.Count;
                shellIndex[mesh.ShellPath] = shell;
                shells.Add(mesh.ShellPath);
            }
            var triangles = mesh.Triangles;
            for (var t = 0; t + 2 < triangles.Count; t += 3)
                Collect(directions, options.IncludeSlopes ? slopes : null, triangles[t], triangles[t + 1], triangles[t + 2], shell, cos, floorU);
        }
        foreach (var slope in slopes.Values)
            if (slope.Faces.Count >= 2) directions.Add(slope);
        stats.Directions = directions.Count;

        var result = new List<SlabCandidate>();
        var component = 0;
        foreach (var direction in directions)
        {
            cancel.ThrowIfCancellationRequested();
            timer.Restart();
            Rasterise(direction, options, stats);
            stats.RasterMs += timer.Elapsed.TotalMilliseconds;
            stats.Cells += direction.Cells.Count;
            timer.Restart();
            var solids = Solids(direction, options);
            direction.Cells.Clear(); // one direction's grid in memory at a time
            stats.SolidMs += timer.Elapsed.TotalMilliseconds;
            stats.SolidCells += solids.Count;
            timer.Restart();
            var components = Components(solids, options);
            stats.ComponentMs += timer.Elapsed.TotalMilliseconds;
            timer.Restart();
            foreach (var cells in components)
            {
                component++;
                Panels(direction, solids, cells, shells, options, component, result);
            }
            stats.PanelMs += timer.Elapsed.TotalMilliseconds;
        }
        stats.Components = component;
        result.Sort((a, b) => b.Area.CompareTo(a.Area));
        return result;
    }

    // Canonical normal: positive first non-zero component (x, then y, then z).
    private static bool IsCanonical(Vec3 n)
    {
        if (Math.Abs(n.X) > 1e-6) return n.X > 0;
        if (Math.Abs(n.Y) > 1e-6) return n.Y > 0;
        return n.Z > 0;
    }

    // Floor grids follow the dominant wall direction (area-weighted, modulo 90 degrees), so the panels of a rotated
    // building are not cut into slivers by a world-aligned grid. One axis per map.
    private static Vec3 FloorAxis(IReadOnlyList<SurfaceMesh> meshes)
    {
        var bins = new double[90];
        foreach (var mesh in meshes)
            for (var t = 0; t + 2 < mesh.Triangles.Count; t += 3)
            {
                var cross = (mesh.Triangles[t + 1] - mesh.Triangles[t]).Cross(mesh.Triangles[t + 2] - mesh.Triangles[t]);
                var length = cross.Length;
                if (length < 1e-6 || Math.Abs(cross.Y / length) > 0.02) continue;
                var degrees = Math.Atan2(cross.Z, cross.X) * 180 / Math.PI;
                var bin = (int)Math.Floor(((degrees % 90) + 90.5) % 90);
                bins[bin % 90] += length;
            }
        var best = 0;
        for (var bin = 1; bin < 90; bin++)
            if (bins[bin] > bins[best]) best = bin;
        var weighted = 0.0;
        var weight = 0.0;
        for (var offset = -1; offset <= 1; offset++)
        {
            var bin = (best + offset + 90) % 90;
            weighted += (best + offset) * bins[bin];
            weight += bins[bin];
        }
        var angle = (weight > 0 ? weighted / weight : 0) * Math.PI / 180;
        return new Vec3(Math.Cos(angle), 0, Math.Sin(angle));
    }

    private static void Collect(List<Direction> directions, Dictionary<(int, int, int), Direction>? slopes, Vec3 a, Vec3 b, Vec3 c, int shell, double cos, Vec3 floorU)
    {
        var cross = (b - a).Cross(c - a);
        var length = cross.Length;
        if (length < 1e-6) return;
        var normal = cross * (1 / length);
        SlabKind kind;
        Direction direction;
        int facing;
        if (slopes != null && Math.Abs(normal.Y) >= 0.02 && Math.Abs(normal.Y) < 0.99996 && length >= 0.05)
        {
            // Keep pitched roofs and ramps in their actual plane. Quantized lookup avoids
            // a linear search through thousands of arbitrary normals on a large map.
            kind = Math.Abs(normal.Y) >= 0.7 ? SlabKind.Floor : SlabKind.Wall;
            facing = Math.Sign(normal.Y);
            var n = normal * facing;
            var key = ((int)Math.Round(n.X * 400), (int)Math.Round(n.Y * 400), (int)Math.Round(n.Z * 400));
            if (!slopes.TryGetValue(key, out direction!)) slopes[key] = direction = new Direction(n, kind, floorU);
        }
        else
        {
            if (Math.Abs(normal.Y) > 0.99) kind = SlabKind.Floor;
            else if (Math.Abs(normal.Y) < 0.02) kind = SlabKind.Wall;
            else return;
            if (kind == SlabKind.Wall) normal = new Vec3(normal.X, 0, normal.Z).Normalized();
            else normal = new Vec3(0, Math.Sign(normal.Y), 0);
            var canonical = IsCanonical(normal) ? normal : -normal;
            facing = IsCanonical(normal) ? 1 : -1;
            direction = Cluster(directions, canonical, kind, cos, floorU);
        }
        var depth = (a.Dot(direction.Normal) + b.Dot(direction.Normal) + c.Dot(direction.Normal)) / 3;
        direction.Faces.Add(new Face(a.Dot(direction.U), a.Dot(direction.V), b.Dot(direction.U), b.Dot(direction.V), c.Dot(direction.U), c.Dot(direction.V), depth, facing, shell));
    }

    // A front face needs some back-facing plane between MinThickness and the maximum behind it, a back face some
    // front-facing plane in front of it (ground floors, exterior walls and ceilings under the roof are skipped). Rows are
    // walked as spans, so cost follows the covered area.
    private static void Rasterise(Direction direction, DiscoveryOptions options, DiscoveryStats stats)
    {
        var maxThickness = direction.Kind == SlabKind.Floor ? options.MaxFloorThickness : options.MaxWallThickness;
        const double bin = 0.01;
        var fronts = new HashSet<long>();
        var backs = new HashSet<long>();
        foreach (var face in direction.Faces) (face.Facing < 0 ? fronts : backs).Add((long)Math.Floor(face.Depth / bin));
        var lo = (long)Math.Floor(options.MinThickness / bin) - 1;
        var hi = (long)Math.Ceiling(maxThickness / bin) + 1;
        var cell = options.Cell;
        foreach (var face in direction.Faces)
        {
            var at = (long)Math.Floor(face.Depth / bin);
            var paired = false;
            for (var offset = lo; offset <= hi && !paired; offset++)
                paired = face.Facing < 0 ? backs.Contains(at + offset) : fronts.Contains(at - offset);
            if (!paired)
            {
                stats.SkippedFaces++;
                continue;
            }
            var vMin = Math.Min(face.Av, Math.Min(face.Bv, face.Cv));
            var vMax = Math.Max(face.Av, Math.Max(face.Bv, face.Cv));
            // A hair of slack: a cell centre exactly on the diagonal two triangles share must land in
            // at least one of them (rounding can otherwise drop it from both and split a panel).
            const double slack = 1e-7;
            var j0 = (int)Math.Ceiling(vMin / cell - 0.5 - slack);
            var j1 = (int)Math.Floor(vMax / cell - 0.5 + slack);
            for (var j = j0; j <= j1; j++)
            {
                var pv = (j + 0.5) * cell;
                var uMin = double.MaxValue;
                var uMax = double.MinValue;
                Span(face.Au, face.Av, face.Bu, face.Bv, pv, ref uMin, ref uMax);
                Span(face.Bu, face.Bv, face.Cu, face.Cv, pv, ref uMin, ref uMax);
                Span(face.Cu, face.Cv, face.Au, face.Av, pv, ref uMin, ref uMax);
                if (uMin > uMax) continue;
                var i0 = (int)Math.Ceiling(uMin / cell - 0.5 - slack);
                var i1 = (int)Math.Floor(uMax / cell - 0.5 + slack);
                for (var i = i0; i <= i1; i++)
                {
                    var key = Key(i, j);
                    if (!direction.Cells.TryGetValue(key, out var hits)) direction.Cells[key] = hits = new List<Hit>(2);
                    // Faces are tessellated: one plane hit once per cell and facing.
                    var duplicate = false;
                    foreach (var hit in hits)
                        if (hit.Facing == face.Facing && Math.Abs(hit.Depth - face.Depth) < 0.002) { duplicate = true; break; }
                    if (!duplicate) hits.Add(new Hit(face.Depth, face.Facing, face.Shell));
                }
            }
        }
        direction.Faces.Clear();
    }

    // Widens [uMin, uMax] by where edge p-q crosses the row v (both ends if the edge lies on it).
    private static void Span(double pu, double pv, double qu, double qv, double v, ref double uMin, ref double uMax)
    {
        if ((pv - v) * (qv - v) > 0) return;
        if (Math.Abs(qv - pv) < 1e-12)
        {
            uMin = Math.Min(uMin, Math.Min(pu, qu));
            uMax = Math.Max(uMax, Math.Max(pu, qu));
            return;
        }
        var u = pu + (v - pv) * (qu - pu) / (qv - pv);
        uMin = Math.Min(uMin, u);
        uMax = Math.Max(uMax, u);
    }

    private static Direction Cluster(List<Direction> directions, Vec3 canonical, SlabKind kind, double cos, Vec3 floorU)
    {
        foreach (var direction in directions)
            if (direction.Kind == kind && direction.Normal.Dot(canonical) >= cos) return direction;
        var created = new Direction(canonical, kind, floorU);
        directions.Add(created);
        return created;
    }

    private static long Key(int i, int j) => RectangleCover.Key(i, j);
    private static int KeyI(long key) => RectangleCover.KeyI(key);
    private static int KeyJ(long key) => RectangleCover.KeyJ(key);

    private static Dictionary<long, List<Solid>> Solids(Direction direction, DiscoveryOptions options)
    {
        var maxThickness = direction.Kind == SlabKind.Floor ? options.MaxFloorThickness : options.MaxWallThickness;
        var result = new Dictionary<long, List<Solid>>(CellKeyComparer.Instance);
        foreach (var pair in direction.Cells)
        {
            var hits = pair.Value;
            if (hits.Count < 2) continue;
            hits.Sort((x, y) => x.Depth.CompareTo(y.Depth));
            var intervals = new List<Solid>();
            // Open front faces, outermost first. A front face with no back face within the maximum thickness is one-sided (an
            // exterior skin, the ground, a face seen from inside a solid with no back): it is dropped once the sweep passes that
            // depth, otherwise it would keep the whole line "inside" and hide every slab behind it.
            var open = new List<Hit>(2);
            var innerEnter = double.NaN;
            var split = double.NaN;
            List<int>? inner = null;
            // A solid closed inside an open front (e.g. a one-sided ceiling face 12 cm under a floor slab). Emitted on its own
            // when that outer front turns out one-sided.
            Solid? nested = null;
            foreach (var hit in hits)
            {
                while (open.Count > 0 && hit.Depth - open[0].Depth > maxThickness + options.JoinGap)
                {
                    open.RemoveAt(0);
                    if (open.Count == 0 && nested != null)
                    {
                        Join(intervals, nested.Value, options.JoinGap);
                        nested = null;
                    }
                    // The next open front (if any) starts the solid now; its own inner bookkeeping restarts.
                    split = double.NaN;
                    innerEnter = open.Count > 1 ? open[1].Depth : double.NaN;
                    inner?.Clear();
                    for (var index = 1; index < open.Count; index++) AddInner(ref inner, open[index].Shell);
                }
                if (hit.Facing < 0)
                {
                    if (open.Count == 0)
                    {
                        split = double.NaN;
                        innerEnter = double.NaN;
                        inner?.Clear();
                    }
                    else
                    {
                        if (double.IsNaN(innerEnter)) innerEnter = hit.Depth;
                        AddInner(ref inner, hit.Shell);
                    }
                    open.Add(hit);
                }
                else if (open.Count > 0)
                {
                    if (open.Count > 1)
                    {
                        var nestedFront = open[open.Count - 1];
                        open.RemoveAt(open.Count - 1);
                        if (open.Count == 1) nested = new Solid(nestedFront.Depth, hit.Depth, nestedFront.Shell, hit.Shell, double.NaN, NoShells);
                        if (double.IsNaN(split) && !double.IsNaN(innerEnter)) split = (innerEnter + hit.Depth) / 2;
                        AddInner(ref inner, hit.Shell);
                    }
                    else
                    {
                        var first = open[0];
                        open.Clear();
                        nested = null;
                        Join(intervals, new Solid(first.Depth, hit.Depth, first.Shell, hit.Shell, split, inner != null && inner.Count > 0 ? inner.ToArray() : NoShells), options.JoinGap);
                    }
                }
                // A back face with nothing entered is open space (a one-sided face seen from behind): skipped.
            }
            if (nested != null) Join(intervals, nested.Value, options.JoinGap);
            List<Solid>? kept = null;
            foreach (var solid in intervals)
            {
                var thickness = solid.Back - solid.Front;
                if (thickness < options.MinThickness || thickness > maxThickness) continue;
                (kept ??= new List<Solid>(1)).Add(solid);
            }
            if (kept != null) result[pair.Key] = kept;
        }
        return result;
    }

    private static readonly int[] NoShells = new int[0];

    private static void AddInner(ref List<int>? inner, int shell)
    {
        inner ??= new List<int>(2);
        if (!inner.Contains(shell)) inner.Add(shell);
    }

    private static void Join(List<Solid> intervals, Solid next, double gap)
    {
        if (intervals.Count > 0)
        {
            var last = intervals[intervals.Count - 1];
            if (next.Front - last.Back <= gap)
            {
                var inner = new List<int>(last.Inner);
                foreach (var shell in new[] { last.BackShell, next.FrontShell })
                    if (!inner.Contains(shell)) inner.Add(shell);
                foreach (var shell in next.Inner)
                    if (!inner.Contains(shell)) inner.Add(shell);
                intervals[intervals.Count - 1] = new Solid(last.Front, next.Back, last.FrontShell, next.BackShell,
                    double.IsNaN(last.Split) ? (last.Back + next.Front) / 2 : last.Split, inner.ToArray());
                return;
            }
        }
        intervals.Add(next);
    }

    private static List<List<(long Key, Solid Solid)>> Components(Dictionary<long, List<Solid>> solids, DiscoveryOptions options)
    {
        var result = new List<List<(long, Solid)>>();
        var visited = new HashSet<(long, int)>(CellKeyComparer.Instance);
        var keys = new List<long>(solids.Keys);
        keys.Sort();
        var queue = new Queue<(long, int)>();
        foreach (var key in keys)
            for (var index = 0; index < solids[key].Count; index++)
            {
                if (!visited.Add((key, index))) continue;
                var cells = new List<(long, Solid)>();
                queue.Enqueue((key, index));
                while (queue.Count > 0)
                {
                    var (current, slot) = queue.Dequeue();
                    var solid = solids[current][slot];
                    cells.Add((current, solid));
                    var i = KeyI(current);
                    var j = KeyJ(current);
                    foreach (var neighbour in new[] { Key(i + 1, j), Key(i - 1, j), Key(i, j + 1), Key(i, j - 1) })
                    {
                        if (!solids.TryGetValue(neighbour, out var list)) continue;
                        for (var other = 0; other < list.Count; other++)
                        {
                            if (visited.Contains((neighbour, other))) continue;
                            if (Math.Abs(list[other].Front - solid.Front) > options.PlaneTolerance || Math.Abs(list[other].Back - solid.Back) > options.PlaneTolerance) continue;
                            visited.Add((neighbour, other));
                            queue.Enqueue((neighbour, other));
                        }
                    }
                }
                result.Add(cells);
            }
        return result;
    }

    private static void Panels(Direction direction, Dictionary<long, List<Solid>> solids, List<(long Key, Solid Solid)> cells, List<string> shells, DiscoveryOptions options, int component, List<SlabCandidate> result)
    {
        var minCells = (int)Math.Ceiling(options.MinPanelArea / (options.Cell * options.Cell));
        if (cells.Count < minCells) return;
        var front = 0.0;
        var back = 0.0;
        var byKey = new Dictionary<long, Solid>(cells.Count, CellKeyComparer.Instance);
        foreach (var (key, solid) in cells)
        {
            front += solid.Front;
            back += solid.Back;
            byKey[key] = solid;
        }
        front /= cells.Count;
        back /= cells.Count;
        var origin = direction.Normal * front; // u, v coordinates stay absolute (origin lies on the normal axis)
        var frame = new WallFrame(origin, direction.Normal, direction.U, direction.V);
        var minWidth = (int)Math.Ceiling(options.MinPanelWidth / options.Cell - 1e-9);
        var minHeight = (int)Math.Ceiling(options.MinPanelHeight / options.Cell - 1e-9);
        var cover = new RectangleCover(byKey.Keys);
        var piers = false;
        while (true)
        {
            var rectangle = cover.Next(minWidth, minHeight, minCells);
            if (rectangle == null)
            {
                // What is left of a wall between windows: no contact patch can replace it where its two faces are different colliders.
                var narrow = (int)Math.Ceiling(options.MinPierWidth / options.Cell - 1e-9);
                if (piers || direction.Kind != SlabKind.Wall) break;
                piers = true;
                minWidth = minHeight = narrow;
                minCells = Math.Min(minCells, (int)Math.Ceiling(options.MinPierArea / (options.Cell * options.Cell)));
                continue;
            }
            var (i0, j0, i1, j1) = rectangle.Value;
            var frontShells = new SortedSet<string>(StringComparer.Ordinal);
            var backShells = new SortedSet<string>(StringComparer.Ordinal);
            var innerShells = new SortedSet<string>(StringComparer.Ordinal);
            var split = 0.0;
            var splits = 0;
            for (var i = i0; i <= i1; i++)
                for (var j = j0; j <= j1; j++)
                {
                    var solid = byKey[Key(i, j)];
                    frontShells.Add(shells[solid.FrontShell]);
                    backShells.Add(shells[solid.BackShell]);
                    foreach (var shell in solid.Inner) innerShells.Add(shells[shell]);
                    if (double.IsNaN(solid.Split)) continue;
                    split += solid.Split - front;
                    splits++;
                }
            var cell = options.Cell;
            // A door leaf stands in the opening. A thin slab (fence, sheet metal) is not its own leaf.
            bool Leaf(int i, int j)
            {
                if (direction.Kind == SlabKind.Wall && !byKey.ContainsKey(Key(i, j)) && solids.TryGetValue(Key(i, j), out var others))
                    foreach (var other in others)
                        if (other.Back - other.Front <= LeafThickness && other.Back > front && other.Front < back) return true;
                return false;
            }
            // Reach into neighbouring panels of the same slab: holes near a shared border then overlap
            // and merge in one shared rebuild (rims inside the other hole are trimmed), instead of being
            // clipped on both sides of the border, which would leave a sheet of rims across the opening.
            var reach = (int)Math.Round(options.PanelOverlap / cell);
            // A slab that ends just past the overlap is followed to its end, so panels meeting there break off alike.
            // Floors keep their extent: it decides which of them are protected.
            var past = direction.Kind == SlabKind.Wall ? 2 : 0;
            int Side(Func<int, (int I0, int J0, int I1, int J1)> strip, out bool goesOn)
            {
                var cells = Extend(byKey, reach + past, strip);
                goesOn = cells >= reach + past;
                return goesOn ? reach : cells;
            }
            var left = Side(e => (i0 - e, j0, i0 - e, j1), out var leftOn);
            var right = Side(e => (i1 + e, j0, i1 + e, j1), out var rightOn);
            var down = Side(e => (i0, j0 - e, i1, j0 - e), out var downOn);
            var up = Side(e => (i0, j1 + e, i1, j1 + e), out var upOn);
            var inset = options.Inset;
            var named = new Point2((i0 - Math.Min(left, reach)) * cell + (left > 0 ? 0 : inset), (j0 - Math.Min(down, reach)) * cell + (down > 0 ? 0 : inset));
            bool Passage(int i, int j)
            {
                var key = Key(i, j);
                if (direction.Cells.TryGetValue(key, out var hits))
                    foreach (var hit in hits)
                        if (hit.Depth > front - options.PlaneTolerance && hit.Depth < back + options.PlaneTolerance) return false;
                return true;
            }
            var edges = new[]
            {
                leftOn ? PanelEdge.Plain : Edge(byKey, cell, left, j0, j1, (e, at) => (i0 - e, at), Passage, Leaf),
                rightOn ? PanelEdge.Plain : Edge(byKey, cell, right, j0, j1, (e, at) => (i1 + e, at), Passage, Leaf),
                downOn ? PanelEdge.Plain : Edge(byKey, cell, down, i0, i1, (e, at) => (at, j0 - e), Passage, Leaf),
                upOn ? PanelEdge.Plain : Edge(byKey, cell, up, i0, i1, (e, at) => (at, j1 + e), Passage, Leaf),
            };
            if (piers && !(edges[0] == PanelEdge.Open && edges[1] == PanelEdge.Open)) continue;
            double Inset(int extended, bool goesOn, PanelEdge edge) => extended > 0 && (goesOn || edge == PanelEdge.Open || direction.Kind == SlabKind.Floor) ? 0 : inset;
            var region = ConvexPolygon2.Rectangle((i0 - left) * cell + Inset(left, leftOn, edges[0]), (i1 + 1 + right) * cell - Inset(right, rightOn, edges[1]),
                (j0 - down) * cell + Inset(down, downOn, edges[2]), (j1 + 1 + up) * cell - Inset(up, upOn, edges[3]));
            var ground = Array.Empty<double>();
            if (direction.Kind == SlabKind.Wall)
            {
                ground = new double[i1 - i0 + 1];
                for (var i = i0; i <= i1; i++)
                {
                    var j = j0;
                    while (byKey.ContainsKey(Key(i, j - 1))) j--;
                    ground[i - i0] = j * cell + inset;
                    if (j <= j0 - down && edges[2] == PanelEdge.Rough) edges[2] = PanelEdge.Plain; // the foot of the wall
                }
            }
            result.Add(new SlabCandidate(direction.Kind, frame, back - front, region, new List<string>(frontShells), new List<string>(backShells),
                new List<string>(innerShells), splits > 0 ? split / splits : (double?)null, component,
                ConvexPolygon2.Rectangle(i0 * cell + inset, (i1 + 1) * cell - inset, j0 * cell + inset, (j1 + 1) * cell - inset), edges, ground,
                Doors(i0 - left - 1, j0 - down - 1, i1 + right + 1, j1 + up + 1, cell, Leaf, (i, j) => byKey.ContainsKey(Key(i, j))), named));
        }
    }

    private static List<double[]> Doors(int i0, int j0, int i1, int j1, double cell, Func<int, int, bool> leaf, Func<int, int, bool> wall)
    {
        const double frame = 0.1;
        var doors = new List<double[]>();
        var from = int.MinValue;
        int low = 0, high = 0;
        for (var i = i0; i <= i1 + 1; i++)
        {
            int min = int.MaxValue, max = int.MinValue;
            for (var j = j0; j <= j1 && i <= i1; j++)
                if (leaf(i, j)) { min = Math.Min(min, j); max = Math.Max(max, j); }
            if (max >= min)
            {
                if (from == int.MinValue) (from, low, high) = (i, min, max);
                else (low, high) = (Math.Min(low, min), Math.Max(high, max));
            }
            else if (from != int.MinValue)
            {
                // Leaves at different heights share a box: one that is mostly wall protects nothing.
                var solid = 0;
                for (var a = from; a < i; a++)
                    for (var b = low; b <= high; b++)
                        if (wall(a, b)) solid++;
                if ((i - from) * cell >= MinPassage && solid * 2 < (i - from) * (high - low + 1))
                    doors.Add(new[] { from * cell - frame, low * cell - frame, i * cell + frame, (high + 1) * cell + frame });
                from = int.MinValue;
            }
        }
        return doors;
    }

    private const double LeafThickness = 0.1;
    // Between two parts of one slab: wider than a wall or floor that joins it, no wider than a gate.
    private const double MinPassage = 0.6;
    private const double MaxPassage = 5.0;

    // What ends a side that reaches `extended` cells past the panel.
    private static PanelEdge Edge(Dictionary<long, Solid> slab, double cell, int extended, int from, int to, Func<int, int, (int I, int J)> at,
        Func<int, int, bool> passage, Func<int, int, bool> leaf)
    {
        var ends = false;
        var goesOn = 0;
        for (var k = from; k <= to; k++)
        {
            var (i, j) = at(extended + 1, k);
            if (slab.ContainsKey(Key(i, j))) { goesOn++; continue; }
            if (leaf(i, j)) continue; // its frame covers the wall's end
            ends = true;
            var width = 0;
            while (width * cell <= MaxPassage)
            {
                (i, j) = at(extended + 1 + width, k);
                if (slab.ContainsKey(Key(i, j))) break;
                if (!passage(i, j)) return PanelEdge.Rough;
                width++;
            }
            if (width * cell < MinPassage || width * cell > MaxPassage) return PanelEdge.Rough;
        }
        if (!ends) return PanelEdge.Plain;
        // Pillars between windows go on past the side: a cut along it would run straight through them.
        return goesOn * 5 > to - from + 1 ? PanelEdge.Rough : PanelEdge.Open;
    }

    private static int Extend(Dictionary<long, Solid> cells, int reach, Func<int, (int I0, int J0, int I1, int J1)> strip)
    {
        for (var e = 1; e <= reach; e++)
        {
            var (i0, j0, i1, j1) = strip(e);
            var solid = 0;
            var total = 0;
            for (var i = i0; i <= i1; i++)
                for (var j = j0; j <= j1; j++)
                {
                    total++;
                    if (cells.ContainsKey(Key(i, j))) solid++;
                }
            if (solid * 2 < total) return e - 1;
        }
        return reach;
    }
}
