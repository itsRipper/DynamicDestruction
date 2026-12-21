using System;
using System.Collections.Generic;

namespace DynamicDestruction.Pure.Geometry;

public sealed class CutSpec
{
    public CutSpec(WallFrame frame, double depthMin, double depthMax, double depthTolerance, ConvexPolygon2 hole, bool clipDepth = false)
    {
        if (depthMax < depthMin) throw new ArgumentException("Depth range is inverted.");
        Frame = frame;
        DepthMin = depthMin;
        DepthMax = depthMax;
        DepthTolerance = depthTolerance;
        Hole = hole;
        ClipDepth = clipDepth;
    }

    public WallFrame Frame { get; }
    public double DepthMin { get; }
    public double DepthMax { get; }
    public double DepthTolerance { get; }
    public ConvexPolygon2 Hole { get; }
    public bool ClipDepth { get; }

    public bool InSlab(double depth) => depth >= DepthMin - DepthTolerance && depth <= DepthMax + DepthTolerance;
}

public readonly struct BoundaryVertex
{
    public BoundaryVertex(int vertex, int edge, double along, double depth)
    {
        Vertex = vertex;
        Edge = edge;
        Along = along;
        Depth = depth;
    }

    public int Vertex { get; }
    public int Edge { get; }
    public double Along { get; }
    public double Depth { get; }
}

public sealed class CutStats
{
    public int TrianglesIn;
    public int Kept;
    public int Removed;
    public int Clipped;
    public int TrianglesOut;
    public int VerticesAdded;
    // Triangles that overlap the hole outline but leave the slab (not cut; e.g. floors crossing the wall).
    public int Straddling;
    // Untouched triangles split at a neighbour's cut point to avoid T-junctions.
    public int Repaired;
    public double RemovedArea;

    public override string ToString() =>
        "in=" + TrianglesIn + " kept=" + Kept + " removed=" + Removed + " clipped=" + Clipped + " out=" + TrianglesOut +
        " addedVerts=" + VerticesAdded + " straddling=" + Straddling + " repaired=" + Repaired + " removedArea=" + RemovedArea.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
}

public sealed class CutResult
{
    public CutResult(MeshData mesh, CutStats stats, List<BoundaryVertex> boundary, double[] removedAreaPerSubMesh, int templateVertex, TriangleMask? mask = null)
    {
        Mask = mask;
        Mesh = mesh;
        Stats = stats;
        Boundary = boundary;
        RemovedAreaPerSubMesh = removedAreaPerSubMesh;
        TemplateVertex = templateVertex;
    }

    public MeshData Mesh { get; }
    public TriangleMask? Mask { get; }
    public CutStats Stats { get; }
    public List<BoundaryVertex> Boundary { get; }
    public double[] RemovedAreaPerSubMesh { get; }
    // A source vertex of a cut or removed triangle (attribute template for rims), or -1.
    public int TemplateVertex { get; }
    public bool Changed => Stats.Removed + Stats.Clipped > 0;

    // Sub-mesh that lost the most area (where rims go), or 0.
    public int DominantSubMesh
    {
        get
        {
            var best = 0;
            for (var index = 1; index < RemovedAreaPerSubMesh.Length; index++)
                if (RemovedAreaPerSubMesh[index] > RemovedAreaPerSubMesh[best]) best = index;
            return best;
        }
    }
}

// Splits each affected triangle into the convex pieces of "triangle minus hole" (one per hole edge: outside that edge,
// inside all previous ones), attributes interpolated. Crack-free by construction: points on a source edge are computed
// from its endpoints in canonical order (identical in both neighbouring triangles), points where two hole lines meet are
// solved once per triangle, and points shared by pieces are inserted into adjoining piece edges before triangulation.
public static class HoleCutter
{
    // 10 micrometres: stored positions are float32 (about 4e-6 m resolution at 40 m from the origin).
    private const double Epsilon = 1e-5;
    // Only exactly degenerate output is dropped: micro-slivers (a hole corner a few micrometres from a
    // mesh edge) are kept because dropping them opens cracks.
    private const double MinTriangleArea = 1e-14;

    public static CutResult Cut(MeshData source, Affine localToWorld, CutSpec spec) => Cut(source, localToWorld, spec, null);

    // Triangles outside mask are copied untested; they must not reach the hole (TriangleMask.Near with the region).
    public static CutResult Cut(MeshData source, Affine localToWorld, CutSpec spec, TriangleMask? mask) => Cut(source, localToWorld, spec, mask, false);

    // inPlace: source is a private intermediate (already cut by this surgery) and is edited instead of copied. Each
    // sub-mesh's input is read completely before its list is replaced and vertices are only appended, so the result is
    // identical; copying a building shell's streams per cell piece dominated the cut.
    public static CutResult Cut(MeshData source, Affine localToWorld, CutSpec spec, TriangleMask? mask, bool inPlace, bool collectBoundary = true, List<int>[]? origins = null)
    {
        if (mask != null && !mask.Matches(source)) throw new ArgumentException("Triangle mask does not match the mesh.");
        var result = inPlace ? source : source.Clone();
        var stats = new CutStats();
        var boundary = new List<BoundaryVertex>();
        var removedArea = new double[source.SubMeshes.Count];
        var templateVertex = -1;
        var context = new Context(source, result, localToWorld, spec);
        var (holeMin, holeMax) = spec.Hole.Bounds();
        var keptFlags = new List<List<bool>>(source.SubMeshes.Count);
        var outMask = mask == null ? null : new List<List<bool>>(source.SubMeshes.Count);

        for (var subMesh = 0; subMesh < source.SubMeshes.Count; subMesh++)
        {
            var input = source.SubMeshes[subMesh];
            var sourceIds = origins != null && subMesh < origins.Length ? origins[subMesh] : null;
            var outputIds = sourceIds == null ? null : new List<int>(input.Count / 3);
            var output = new List<int>(input.Count + 64);
            var kept = new List<bool>(input.Count / 3);
            var inMask = mask?[subMesh];
            var nextMask = inMask == null ? null : new List<bool>(inMask.Count + 16);
            for (var at = 0; at < input.Count; at += 3)
            {
                stats.TrianglesIn++;
                var i0 = input[at];
                var i1 = input[at + 1];
                var i2 = input[at + 2];
                if (inMask != null && !inMask[at / 3])
                {
                    // Far from the region: kept as is, never repaired.
                    stats.Kept++;
                    output.Add(i0);
                    output.Add(i1);
                    output.Add(i2);
                    kept.Add(false);
                    nextMask!.Add(false);
                    continue;
                }
                var start = output.Count;
                var outcome = context.Classify(i0, i1, i2, holeMin, holeMax);
                switch (outcome)
                {
                    case Outcome.Keep:
                    case Outcome.Straddle:
                        if (outcome == Outcome.Straddle) stats.Straddling++;
                        stats.Kept++;
                        output.Add(i0);
                        output.Add(i1);
                        output.Add(i2);
                        kept.Add(true);
                        nextMask?.Add(true);
                        break;
                    case Outcome.Remove:
                        stats.Removed++;
                        removedArea[subMesh] += context.TriangleArea();
                        if (templateVertex < 0) templateVertex = i0;
                        break;
                    default:
                        stats.Clipped++;
                        if (templateVertex < 0) templateVertex = i0;
                        var before = output.Count;
                        var keptArea = context.Clip(output);
                        for (var added = before; added < output.Count; added += 3)
                        {
                            kept.Add(false);
                            nextMask?.Add(true);
                        }
                        removedArea[subMesh] += Math.Max(0, context.TriangleArea() - keptArea);
                        break;
                }
                if (sourceIds != null)
                {
                    // Appended rim triangles sort after every source triangle.
                    var id = at / 3 < sourceIds.Count ? sourceIds[at / 3] : int.MaxValue;
                    for (var j = start; j < output.Count; j += 3) outputIds!.Add(id);
                }
            }
            result.SubMeshes[subMesh] = output;
            if (outputIds != null) origins![subMesh] = outputIds;
            keptFlags.Add(kept);
            if (nextMask != null) outMask!.Add(nextMask);
        }

        // Second pass: untouched triangles that share an edge with a split point (where a hole line
        // extended past the hole crosses that edge in a clipped neighbour) get the same point, so the
        // neighbouring triangles meet vertex for vertex (no T-junction).
        for (var subMesh = 0; subMesh < result.SubMeshes.Count; subMesh++)
        {
            var triangles = result.SubMeshes[subMesh];
            if (!context.HasSplits)
            {
                stats.TrianglesOut += triangles.Count / 3;
                continue;
            }
            var repaired = new List<int>(triangles.Count + 16);
            var ids = origins != null && subMesh < origins.Length ? origins[subMesh] : null;
            var repairedIds = ids == null ? null : new List<int>(ids.Count);
            var flags = outMask?[subMesh];
            var repairedMask = flags == null ? null : new List<bool>(flags.Count + 16);
            for (var at = 0; at < triangles.Count; at += 3)
            {
                var before = repaired.Count;
                if (!keptFlags[subMesh][at / 3] || !context.Repair(triangles[at], triangles[at + 1], triangles[at + 2], repaired))
                {
                    repaired.Add(triangles[at]);
                    repaired.Add(triangles[at + 1]);
                    repaired.Add(triangles[at + 2]);
                }
                else stats.Repaired++;
                if (ids != null)
                    for (var j = before; j < repaired.Count; j += 3) repairedIds!.Add(ids[at / 3]);
                if (repairedMask != null)
                    for (var added = before; added < repaired.Count; added += 3) repairedMask.Add(flags![at / 3]);
            }
            if (repairedIds != null) origins![subMesh] = repairedIds;
            result.SubMeshes[subMesh] = repaired;
            if (repairedMask != null) outMask![subMesh] = repairedMask;
            stats.TrianglesOut += repaired.Count / 3;
        }

        stats.VerticesAdded = result.VertexCount - source.VertexCount;
        foreach (var area in removedArea) stats.RemovedArea += area;
        if (collectBoundary) context.CollectBoundary(boundary);
        return new CutResult(result, stats, boundary, removedArea, templateVertex, outMask == null ? null : new TriangleMask(outMask));
    }

    // Includes vertices left by earlier cuts, for the rims of several holes.
    public static List<BoundaryVertex> Boundary(MeshData mesh, Affine localToWorld, CutSpec spec) => Boundary(mesh, localToWorld, spec, null);

    public static List<BoundaryVertex> Boundary(MeshData mesh, Affine localToWorld, CutSpec spec, TriangleMask? mask)
    {
        var used = new HashSet<int>();
        for (var subMesh = 0; subMesh < mesh.SubMeshes.Count; subMesh++)
        {
            var triangles = mesh.SubMeshes[subMesh];
            var flags = mask != null && mask.Matches(mesh) ? mask[subMesh] : null;
            for (var at = 0; at < triangles.Count; at++)
                if (flags == null || flags[at / 3]) used.Add(triangles[at]);
        }
        var hole = spec.Hole;
        var (min, max) = hole.Bounds();
        var boundary = new List<BoundaryVertex>();
        foreach (var vertex in used)
        {
            var world = localToWorld.Point(mesh.Position(vertex));
            var depth = spec.Frame.Depth(world);
            if (!spec.InSlab(depth)) continue;
            var p = spec.Frame.Project(world);
            if (p.U < min.U - 1e-3 || p.U > max.U + 1e-3 || p.V < min.V - 1e-3 || p.V > max.V + 1e-3) continue;
            AddBoundary(boundary, hole, vertex, p, depth);
        }
        boundary.Sort((x, y) => x.Edge != y.Edge ? x.Edge.CompareTo(y.Edge) : x.Along.CompareTo(y.Along));
        return boundary;
    }

    private static void AddBoundary(List<BoundaryVertex> boundary, ConvexPolygon2 hole, int vertex, Point2 p, double depth)
    {
        for (var edge = 0; edge < hole.Count; edge++)
        {
            if (Math.Abs(hole.Signed(edge, p)) > 1e-4) continue;
            var a = hole[edge];
            var b = hole[(edge + 1) % hole.Count];
            var direction = b - a;
            var t = (p - a).Dot(direction) / direction.Dot(direction);
            if (t < -1e-6 || t > 1 + 1e-6) continue;
            boundary.Add(new BoundaryVertex(vertex, edge, Math.Max(0, Math.Min(1, t)), depth));
        }
    }

    private enum Outcome
    {
        Keep,
        Straddle,
        Remove,
        Clip,
    }

    private struct PolyVertex
    {
        public double W0, W1, W2;
        // Hole lines the vertex lies on (bit per edge).
        public long Lines;
        public long Key;
        public int Index;
        /// <summary>For points on a source edge: the two corners (canonical order), parameter and hole line.</summary>
        public int EdgeFirst, EdgeSecond, EdgeLine;
        public double EdgeT;
        public bool OnEdge;
    }

    private sealed class Context
    {
        private readonly MeshData _source;
        private readonly MeshData _result;
        private readonly Affine _localToWorld;
        private readonly CutSpec _spec;
        private readonly int _edges;
        private readonly Vec3[] _world = new Vec3[3];
        private readonly int[] _corner = new int[3];
        private readonly double[,] _signed;
        private readonly VertexValues[] _cornerValues = { new VertexValues(), new VertexValues(), new VertexValues() };
        private readonly VertexValues _scratch = new();
        private readonly Dictionary<long, int> _edgeVertices = new();
        private readonly Dictionary<long, int> _triangleVertices = new();
        public bool HasSplits => _splits.Count != 0;
        private Vec3 _min = new(double.MaxValue, double.MaxValue, double.MaxValue);
        private Vec3 _max = new(double.MinValue, double.MinValue, double.MinValue);

        private void Include(Vec3 p)
        {
            _min = new Vec3(Math.Min(_min.X, p.X), Math.Min(_min.Y, p.Y), Math.Min(_min.Z, p.Z));
            _max = new Vec3(Math.Max(_max.X, p.X), Math.Max(_max.Y, p.Y), Math.Max(_max.Z, p.Z));
        }

        private bool NearSplit(Vec3 p) => p.X >= _min.X && p.X <= _max.X && p.Y >= _min.Y && p.Y <= _max.Y && p.Z >= _min.Z && p.Z <= _max.Z;

        private readonly List<int> _boundaryCandidates = new();
        private readonly Dictionary<(Vec3Key, Vec3Key), List<(double T, int Line)>> _splits = new();
        private int _triangleSerial;

        public Context(MeshData source, MeshData result, Affine localToWorld, CutSpec spec)
        {
            _source = source;
            _result = result;
            _localToWorld = localToWorld;
            _spec = spec;
            _edges = spec.Hole.Count + (spec.ClipDepth ? 2 : 0);
            if (spec.Hole.Count > 60) throw new ArgumentException("Hole polygons are limited to 60 edges.");
            _signed = new double[_edges, 3];
        }

        public Outcome Classify(int i0, int i1, int i2, Point2 holeMin, Point2 holeMax)
        {
            _corner[0] = i0;
            _corner[1] = i1;
            _corner[2] = i2;
            var inSlab = true;
            double minU = double.MaxValue, minV = double.MaxValue, maxU = double.MinValue, maxV = double.MinValue;
            for (var k = 0; k < 3; k++)
            {
                _world[k] = _localToWorld.Point(_source.Position(_corner[k]));
                if (!_spec.InSlab(_spec.Frame.Depth(_world[k]))) inSlab = false;
                var p = _spec.Frame.Project(_world[k]);
                minU = Math.Min(minU, p.U);
                minV = Math.Min(minV, p.V);
                maxU = Math.Max(maxU, p.U);
                maxV = Math.Max(maxV, p.V);
            }
            var overlapsBounds = maxU > holeMin.U && minU < holeMax.U && maxV > holeMin.V && minV < holeMax.V;
            if (!overlapsBounds) return Outcome.Keep;
            var allInside = true;
            for (var edge = 0; edge < _edges; edge++)
            {
                var allOutsideThisEdge = true;
                for (var k = 0; k < 3; k++)
                {
                    // Two extra half-spaces turn the projected outline into a finite prism.
                    // All distances are linear in barycentric coordinates, so the same
                    // edge splitting, seam repair and attribute interpolation apply.
                    var s = edge < _spec.Hole.Count
                        ? _spec.Hole.Signed(edge, _spec.Frame.Project(_world[k]))
                        : edge == _spec.Hole.Count
                            ? _spec.DepthMin - _spec.DepthTolerance - _spec.Frame.Depth(_world[k])
                            : _spec.Frame.Depth(_world[k]) - _spec.DepthMax - _spec.DepthTolerance;
                    _signed[edge, k] = s;
                    if (s < -Epsilon) allOutsideThisEdge = false;
                    if (s >= -Epsilon) allInside = false;
                }
                // Entirely on the outer side of (or on) one hole line: touches no hole interior.
                if (allOutsideThisEdge) return Outcome.Keep;
            }
            if (!inSlab && !_spec.ClipDepth) return Outcome.Straddle;
            return allInside ? Outcome.Remove : Outcome.Clip;
        }

        public double TriangleArea() => (_world[1] - _world[0]).Cross(_world[2] - _world[0]).Length / 2;

        private Vec3 _sourceNormal;

        private void SetSourceNormal()
        {
            var a = _localToWorld.Point(_source.Position(_corner[0]));
            _sourceNormal = (_localToWorld.Point(_source.Position(_corner[1])) - a).Cross(_localToWorld.Point(_source.Position(_corner[2])) - a);
        }

        public double Clip(List<int> output)
        {
            _triangleSerial++;
            _triangleVertices.Clear();
            SetSourceNormal();
            for (var k = 0; k < 3; k++) _source.Read(_corner[k], _cornerValues[k]);

            var pieces = new List<List<PolyVertex>>(_edges);
            for (var edge = 0; edge < _edges; edge++)
            {
                var polygon = new List<PolyVertex>(8) { Corner(0), Corner(1), Corner(2) };
                polygon = ClipBy(polygon, edge, outside: true);
                for (var previous = 0; previous < edge && polygon.Count >= 3; previous++)
                    polygon = ClipBy(polygon, previous, outside: false);
                polygon = Clean(polygon);
                if (polygon.Count >= 3 && PolygonArea(polygon) > MinTriangleArea) pieces.Add(polygon);
            }

            // Vertices shared between pieces may sit in the middle of a neighbouring piece's edge.
            var all = new List<PolyVertex>();
            var seen = new HashSet<int>();
            foreach (var piece in pieces)
                foreach (var vertex in piece)
                    if (seen.Add(vertex.Index)) all.Add(vertex);
            // Record the split points actually used, for the untouched neighbours (Repair).
            foreach (var vertex in all)
            {
                if (!vertex.OnEdge) continue;
                var key = (new Vec3Key(_source.Position(_corner[vertex.EdgeFirst])), new Vec3Key(_source.Position(_corner[vertex.EdgeSecond])));
                if (!_splits.TryGetValue(key, out var list))
                {
                    Include(_source.Position(_corner[vertex.EdgeFirst]));
                    Include(_source.Position(_corner[vertex.EdgeSecond]));
                    _splits[key] = list = new List<(double, int)>(2);
                }
                var known = false;
                foreach (var entry in list) known |= entry.Line == vertex.EdgeLine;
                if (!known) list.Add((vertex.EdgeT, vertex.EdgeLine));
            }
            var keptArea = 0.0;
            foreach (var piece in pieces)
            {
                var polygon = InsertTJunctions(piece, all);
                keptArea += Triangulate(polygon, output);
            }
            return keptArea;
        }

        private PolyVertex Corner(int k, bool withLines = true)
        {
            long lines = 0;
            for (var edge = 0; withLines && edge < _edges; edge++)
                if (Math.Abs(_signed[edge, k]) <= Epsilon) lines |= 1L << edge;
            if (lines != 0) _boundaryCandidates.Add(_corner[k]);
            return new PolyVertex { W0 = k == 0 ? 1 : 0, W1 = k == 1 ? 1 : 0, W2 = k == 2 ? 1 : 0, Lines = lines, Index = _corner[k], Key = -1 - k };
        }

        private double SignedAt(int edge, in PolyVertex v) =>
            v.W0 * _signed[edge, 0] + v.W1 * _signed[edge, 1] + v.W2 * _signed[edge, 2];

        private List<PolyVertex> ClipBy(List<PolyVertex> polygon, int edge, bool outside)
        {
            var output = new List<PolyVertex>(polygon.Count + 2);
            var sign = outside ? -1.0 : 1.0; // keep where sign * s <= 0
            for (var index = 0; index < polygon.Count; index++)
            {
                var a = polygon[index];
                var b = polygon[(index + 1) % polygon.Count];
                var fa = sign * SignedAt(edge, a);
                var fb = sign * SignedAt(edge, b);
                if ((a.Lines & (1L << edge)) != 0) fa = 0;
                if ((b.Lines & (1L << edge)) != 0) fb = 0;
                var aIn = fa <= Epsilon;
                var bIn = fb <= Epsilon;
                if (aIn) output.Add(a);
                if ((fa < -Epsilon && fb > Epsilon) || (fa > Epsilon && fb < -Epsilon))
                    output.Add(Intersection(a, b, edge));
            }
            return output;
        }

        private PolyVertex Intersection(in PolyVertex a, in PolyVertex b, int edge)
        {
            // On a source triangle edge: both endpoints have the same zero weight.
            var zero = a.W0 == 0 && b.W0 == 0 ? 0 : a.W1 == 0 && b.W1 == 0 ? 1 : a.W2 == 0 && b.W2 == 0 ? 2 : -1;
            if (zero >= 0) return OnSourceEdge((zero + 1) % 3, (zero + 2) % 3, edge);
            var shared = (a.Lines & b.Lines) & ~(1L << edge);
            if (shared != 0)
            {
                var other = LowestBit(shared);
                var solved = LineCrossing(edge, other);
                if (solved.HasValue) return solved.Value;
            }
            // Generic fallback (unexpected geometry): interpolate, vertex not shared.
            var fa = SignedAt(edge, a);
            var fb = SignedAt(edge, b);
            var t = fa / (fa - fb);
            var vertex = new PolyVertex
            {
                W0 = a.W0 + (b.W0 - a.W0) * t,
                W1 = a.W1 + (b.W1 - a.W1) * t,
                W2 = a.W2 + (b.W2 - a.W2) * t,
                Lines = (a.Lines & b.Lines) | (1L << edge),
            };
            vertex.Key = ((long)_triangleSerial << 20) | 0x80000 | (long)_triangleVertices.Count;
            vertex.Index = Emit(vertex);
            _triangleVertices[vertex.Key] = vertex.Index;
            return vertex;
        }

        private PolyVertex OnSourceEdge(int ka, int kb, int edge)
        {
            // Canonical order by position, so the neighbouring triangle computes the same bits.
            var pa = _source.Position(_corner[ka]);
            var pb = _source.Position(_corner[kb]);
            if (Less(pb, pa))
            {
                var swap = ka;
                ka = kb;
                kb = swap;
            }
            var fa = _signed[edge, ka];
            var fb = _signed[edge, kb];
            var t = fa / (fa - fb);
            var vertex = new PolyVertex { Lines = 1L << edge, OnEdge = true, EdgeFirst = ka, EdgeSecond = kb, EdgeT = t, EdgeLine = edge };
            SetWeight(ref vertex, ka, 1 - t);
            SetWeight(ref vertex, kb, t);
            var ia = _corner[ka];
            var ib = _corner[kb];
            var key = ((long)Math.Min(ia, ib) * 0x100000 + Math.Max(ia, ib)) * 64 + edge;
            if (_edgeVertices.TryGetValue(key, out var existing))
            {
                vertex.Index = existing;
            }
            else
            {
                vertex.Index = Emit(vertex);
                _edgeVertices[key] = vertex.Index;
            }
            vertex.Key = key;
            // Points on the source edge that also lie on another hole line.
            for (var other = 0; other < _edges; other++)
                if (other != edge && Math.Abs(SignedAt(other, vertex)) <= Epsilon) vertex.Lines |= 1L << other;
            return vertex;
        }

        private PolyVertex? LineCrossing(int lineA, int lineB)
        {
            var low = Math.Min(lineA, lineB);
            var high = Math.Max(lineA, lineB);
            var key = ((long)_triangleSerial << 20) | (long)(low * 64 + high);
            // Cramer's rule for w0 + w1 + w2 = 1, sA(w) = 0, sB(w) = 0.
            double a0 = _signed[low, 0], a1 = _signed[low, 1], a2 = _signed[low, 2];
            double b0 = _signed[high, 0], b1 = _signed[high, 1], b2 = _signed[high, 2];
            var det = (a1 * b2 - a2 * b1) - (a0 * b2 - a2 * b0) + (a0 * b1 - a1 * b0);
            if (Math.Abs(det) < 1e-14) return null;
            var w0 = (a1 * b2 - a2 * b1) / det;
            var w1 = (a2 * b0 - a0 * b2) / det;
            var w2 = 1 - w0 - w1;
            var vertex = new PolyVertex { W0 = w0, W1 = w1, W2 = w2, Lines = (1L << low) | (1L << high), Key = key };
            if (_triangleVertices.TryGetValue(key, out var existing)) vertex.Index = existing;
            else
            {
                vertex.Index = Emit(vertex);
                _triangleVertices[key] = vertex.Index;
            }
            return vertex;
        }

        private int Emit(in PolyVertex vertex)
        {
            _scratch.Blend(_cornerValues[0], vertex.W0, _cornerValues[1], vertex.W1, _cornerValues[2], vertex.W2);
            _scratch.Renormalize();
            // Position from the source positions in double precision (the stored float32 positions).
            var position = _source.Position(_corner[0]) * vertex.W0 + _source.Position(_corner[1]) * vertex.W1 + _source.Position(_corner[2]) * vertex.W2;
            _scratch.SetPosition(position);
            var index = _result.Append(_scratch);
            if (vertex.Lines != 0) _boundaryCandidates.Add(index);
            return index;
        }

        private List<PolyVertex> Clean(List<PolyVertex> polygon)
        {
            var cleaned = new List<PolyVertex>(polygon.Count);
            foreach (var vertex in polygon)
                if (cleaned.Count == 0 || cleaned[cleaned.Count - 1].Index != vertex.Index) cleaned.Add(vertex);
            while (cleaned.Count > 1 && cleaned[0].Index == cleaned[cleaned.Count - 1].Index) cleaned.RemoveAt(cleaned.Count - 1);
            return cleaned;
        }

        private List<PolyVertex> InsertTJunctions(List<PolyVertex> piece, List<PolyVertex> all)
        {
            var output = new List<PolyVertex>(piece.Count + 4);
            for (var index = 0; index < piece.Count; index++)
            {
                var a = piece[index];
                var b = piece[(index + 1) % piece.Count];
                output.Add(a);
                var pa = _result.Position(a.Index);
                var pb = _result.Position(b.Index);
                var direction = pb - pa;
                var lengthSquared = direction.Dot(direction);
                if (lengthSquared < 1e-18) continue;
                // What the edge runs along: a source triangle edge (a shared zero weight) or hole lines.
                var zero = a.W0 == 0 && b.W0 == 0 ? 0 : a.W1 == 0 && b.W1 == 0 ? 1 : a.W2 == 0 && b.W2 == 0 ? 2 : -1;
                var lines = a.Lines & b.Lines;
                if (zero < 0 && lines == 0) continue;
                List<(double T, PolyVertex V)>? inserts = null;
                foreach (var candidate in all)
                {
                    if (candidate.Index == a.Index || candidate.Index == b.Index) continue;
                    // Only points known to lie on the same support: never a point that is merely close.
                    var onSupport = (zero >= 0 && Weight(candidate, zero) == 0) || (candidate.Lines & lines) != 0;
                    if (!onSupport) continue;
                    var offset = _result.Position(candidate.Index) - pa;
                    var t = offset.Dot(direction) / lengthSquared;
                    if (t <= 1e-9 || t >= 1 - 1e-9) continue;
                    if ((offset - direction * t).Length > 1e-4) continue;
                    (inserts ??= new List<(double, PolyVertex)>()).Add((t, candidate));
                }
                if (inserts == null) continue;
                inserts.Sort((x, y) => x.T.CompareTo(y.T));
                foreach (var insert in inserts) output.Add(insert.V);
            }
            return output;
        }

        private double Triangulate(List<PolyVertex> polygon, List<int> output)
        {
            var count = polygon.Count;
            var hasCollinear = false;
            for (var index = 0; index < count && !hasCollinear; index++)
            {
                var prev = _result.Position(polygon[(index + count - 1) % count].Index);
                var here = _result.Position(polygon[index].Index);
                var next = _result.Position(polygon[(index + 1) % count].Index);
                var cross = (here - prev).Cross(next - here).Length;
                var scale = (here - prev).Length * (next - here).Length;
                if (cross <= 1e-6 * Math.Max(scale, 1e-12)) hasCollinear = true;
            }
            var area = 0.0;
            if (!hasCollinear && FanIsConsistent(polygon))
            {
                for (var index = 1; index + 1 < count; index++)
                    area += Emit3(polygon[0].Index, polygon[index].Index, polygon[index + 1].Index, output);
                return area;
            }
            // A fan around an interior centroid never degenerates on collinear boundary vertices.
            var centroid = new PolyVertex();
            foreach (var vertex in polygon)
            {
                centroid.W0 += vertex.W0 / count;
                centroid.W1 += vertex.W1 / count;
                centroid.W2 += vertex.W2 / count;
            }
            centroid.Index = Emit(centroid);
            for (var index = 0; index < count; index++)
                area += Emit3(centroid.Index, polygon[index].Index, polygon[(index + 1) % count].Index, output);
            return area;
        }

        private bool FanIsConsistent(List<PolyVertex> polygon)
        {
            var origin = _result.Position(polygon[0].Index);
            var total = new Vec3(0, 0, 0);
            for (var index = 1; index + 1 < polygon.Count; index++)
                total += (_result.Position(polygon[index].Index) - origin).Cross(_result.Position(polygon[index + 1].Index) - origin);
            for (var index = 1; index + 1 < polygon.Count; index++)
            {
                var normal = (_result.Position(polygon[index].Index) - origin).Cross(_result.Position(polygon[index + 1].Index) - origin);
                if (normal.Dot(total) <= 0) return false;
            }
            return true;
        }

        private double Emit3(int a, int b, int c, List<int> output)
        {
            var wa = _localToWorld.Point(_result.Position(a));
            var wb = _localToWorld.Point(_result.Position(b));
            var wc = _localToWorld.Point(_result.Position(c));
            var normal = (wb - wa).Cross(wc - wa);
            var area = normal.Length / 2;
            if (area <= MinTriangleArea) return 0;
            output.Add(a);
            output.Add(b);
            output.Add(c);
            return area;
        }

        private double PolygonArea(List<PolyVertex> polygon)
        {
            var origin = _localToWorld.Point(_result.Position(polygon[0].Index));
            var sum = new Vec3(0, 0, 0);
            for (var index = 1; index + 1 < polygon.Count; index++)
            {
                var b = _localToWorld.Point(_result.Position(polygon[index].Index)) - origin;
                var c = _localToWorld.Point(_result.Position(polygon[index + 1].Index)) - origin;
                sum += b.Cross(c);
            }
            return sum.Length / 2;
        }

        public bool Repair(int i0, int i1, int i2, List<int> output)
        {
            // A matching edge must have both endpoints in the split bounds, even across UV seams.
            if (!NearSplit(_source.Position(i0)) && !NearSplit(_source.Position(i1))) return false;
            _corner[0] = i0;
            _corner[1] = i1;
            _corner[2] = i2;
            List<PolyVertex>[]? inserts = null;
            var loaded = false;
            for (var k = 0; k < 3; k++)
            {
                var ka = k;
                var kb = (k + 1) % 3;
                var first = Less(_source.Position(_corner[kb]), _source.Position(_corner[ka])) ? kb : ka;
                var second = first == ka ? kb : ka;
                if (!_splits.TryGetValue((new Vec3Key(_source.Position(_corner[first])), new Vec3Key(_source.Position(_corner[second]))), out var list)) continue;
                if (!loaded)
                {
                    SetSourceNormal();
                    for (var c = 0; c < 3; c++) _source.Read(_corner[c], _cornerValues[c]);
                    loaded = true;
                }
                inserts ??= new[] { new List<PolyVertex>(), new List<PolyVertex>(), new List<PolyVertex>() };
                foreach (var (t, line) in list)
                {
                    var vertex = new PolyVertex { Lines = 1L << line, OnEdge = true, EdgeFirst = first, EdgeSecond = second, EdgeLine = line };
                    SetWeight(ref vertex, first, 1 - t);
                    SetWeight(ref vertex, second, t);
                    var ia = _corner[first];
                    var ib = _corner[second];
                    var key = ((long)Math.Min(ia, ib) * 0x100000 + Math.Max(ia, ib)) * 64 + line;
                    if (_edgeVertices.TryGetValue(key, out var existing)) vertex.Index = existing;
                    else
                    {
                        vertex.Index = Emit(vertex);
                        _edgeVertices[key] = vertex.Index;
                    }
                    vertex.Key = key;
                    // Order along this triangle's edge direction ka -> kb.
                    vertex.EdgeT = first == ka ? t : 1 - t;
                    inserts[k].Add(vertex);
                }
                inserts[k].Sort((x, y) => x.EdgeT.CompareTo(y.EdgeT));
            }
            if (inserts == null) return false;

            var splitEdges = 0;
            var only = -1;
            for (var k = 0; k < 3; k++)
                if (inserts[k].Count > 0)
                {
                    splitEdges++;
                    only = k;
                }
            if (splitEdges == 1)
            {
                // Fan from the corner opposite the split edge: no extra vertex needed.
                var opposite = _corner[(only + 2) % 3];
                var previous = _corner[only];
                foreach (var vertex in inserts[only])
                {
                    Emit3(opposite, previous, vertex.Index, output);
                    previous = vertex.Index;
                }
                Emit3(opposite, previous, _corner[(only + 1) % 3], output);
                return true;
            }
            var polygon = new List<PolyVertex>(9);
            for (var k = 0; k < 3; k++)
            {
                polygon.Add(Corner(k, withLines: false));
                polygon.AddRange(inserts[k]);
            }
            Triangulate(polygon, output);
            return true;
        }

        public void CollectBoundary(List<BoundaryVertex> boundary)
        {
            var hole = _spec.Hole;
            var used = new HashSet<int>();
            foreach (var subMesh in _result.SubMeshes) foreach (var index in subMesh) used.Add(index);
            var candidates = new HashSet<int>(_boundaryCandidates);
            foreach (var vertex in candidates)
            {
                if (!used.Contains(vertex)) continue;
                var world = _localToWorld.Point(_result.Position(vertex));
                AddBoundary(boundary, hole, vertex, _spec.Frame.Project(world), _spec.Frame.Depth(world));
            }
            boundary.Sort((x, y) => x.Edge != y.Edge ? x.Edge.CompareTo(y.Edge) : x.Along.CompareTo(y.Along));
        }

        private static bool Less(Vec3 a, Vec3 b) => a.X != b.X ? a.X < b.X : a.Y != b.Y ? a.Y < b.Y : a.Z < b.Z;

        private static double Weight(in PolyVertex vertex, int k) => k == 0 ? vertex.W0 : k == 1 ? vertex.W1 : vertex.W2;

        private static void SetWeight(ref PolyVertex vertex, int k, double weight)
        {
            if (k == 0) vertex.W0 = weight;
            else if (k == 1) vertex.W1 = weight;
            else vertex.W2 = weight;
        }

        private readonly struct Vec3Key : IEquatable<Vec3Key>
        {
            private readonly double _x, _y, _z;

            public Vec3Key(Vec3 p)
            {
                _x = p.X;
                _y = p.Y;
                _z = p.Z;
            }

            public bool Equals(Vec3Key other) => _x == other._x && _y == other._y && _z == other._z;
            public override bool Equals(object? obj) => obj is Vec3Key other && Equals(other);
            public override int GetHashCode() => unchecked((_x.GetHashCode() * 397 ^ _y.GetHashCode()) * 397 ^ _z.GetHashCode());
        }

        private static int LowestBit(long mask)
        {
            for (var bit = 0; bit < 64; bit++)
                if ((mask & (1L << bit)) != 0) return bit;
            return -1;
        }
    }
}
