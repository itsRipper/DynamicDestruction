using System;
using System.Collections.Generic;

namespace DynamicDestruction.Pure.Geometry;

public readonly struct RimRange
{
    public RimRange(double from, double to)
    {
        if (to <= from) throw new ArgumentException("Rim range must have positive depth.");
        From = from;
        To = to;
    }

    public double From { get; }
    public double To { get; }
}

// Strip vertices along each side are the cut mesh's own boundary vertices at that depth (zipper triangulation), so the
// rim meets the cut faces vertex for vertex. Other attributes are copied from the nearest boundary vertex so vertex-painted
// materials blend the same way at the edge. UV0 is planar: metres along the outline x depth.
public static class RimBuilder
{
    // Fitted slabs can have a finish, substrate and trim within 2 cm.
    // Snapping to any of them shortens the edge and can fold thin strips.
    private const double FittedTolerance = 0.00025;

    // extraBreaks: optional per hole edge, extra breakpoints (0..1 along the edge) on both sides, e.g. where other holes'
    // outlines cross it, so the rim gets a straight vertical edge there.
    public static int Build(CutResult cut, Affine localToWorld, CutSpec spec, RimRange range, int subMesh, double uvPerMetre,
        IReadOnlyList<double>[]? extraBreaks = null)
    {
        if (cut.TemplateVertex < 0 && cut.Boundary.Count == 0) return 0;
        var tolerance = spec.ClipDepth ? FittedTolerance : 0.02;
        var mesh = cut.Mesh;
        var worldToLocal = localToWorld.Inverse();
        var mirrored = localToWorld.Determinant < 0;
        var hole = spec.Hole;
        var frame = spec.Frame;
        var triangles = mesh.SubMeshes[subMesh];
        var before = triangles.Count;
        var template = new VertexValues();
        var values = new VertexValues();
        var perimeter = 0.0;
        var near2 = Faces(mesh, localToWorld, frame, hole, range.From);
        var far2 = Faces(mesh, localToWorld, frame, hole, range.To);
        // Without any face of this mesh at the rim depths, keep the old full strips.
        var gated = near2.Count + far2.Count > 0;

        for (var edge = 0; edge < hole.Count; edge++)
        {
            var a = hole[edge];
            var b = hole[(edge + 1) % hole.Count];
            var length = (b - a).Length;
            var extra = extraBreaks != null && edge < extraBreaks.Length ? extraBreaks[edge] : null;
            var near = Side(cut, edge, range.From, extra, tolerance);
            var far = Side(cut, edge, range.To, extra, tolerance);
            // A side without faces of this mesh (e.g. the wall's inner faces belong to another shell)
            // takes the other side's breakpoints: straight strips, no diagonal across crossings.
            if (!HasOwn(near) && HasOwn(far)) near = Synthetic(far);
            else if (!HasOwn(far) && HasOwn(near)) far = Synthetic(near);
            var inward = frame.WorldDirection(hole.Outward(edge) * -1.0);
            var along = frame.WorldDirection((b - a) * (1.0 / length));
            var localNormal = worldToLocal.Direction(inward).Normalized();
            var localTangent = worldToLocal.Direction(along).Normalized();

            // The outline of a hole can run past the end of the wall (a doorway, an unverified contact
            // patch): only stretches with wall surface just outside them get a strip, never open air.
            var breaks = new List<double>(near.Count + far.Count);
            foreach (var point in near) breaks.Add(point.Along);
            foreach (var point in far) breaks.Add(point.Along);
            breaks.Sort();
            var outward = hole.Outward(edge);
            var start = -1.0;
            for (var k = 0; k + 1 < breaks.Count; k++)
            {
                if (breaks[k + 1] - breaks[k] < 1e-9) continue;
                var probe = a + (b - a) * ((breaks[k] + breaks[k + 1]) / 2) + outward * 0.015;
                var solid = !gated || Covers(near2, probe) || Covers(far2, probe);
                if (solid && start < 0) start = breaks[k];
                if (!solid && start >= 0)
                {
                    Strip(start, breaks[k]);
                    start = -1;
                }
            }
            if (start >= 0) Strip(start, 1.0);
            perimeter += length;

            void Strip(double from, double to)
            {
                var nearRun = Slice(near, from, to);
                var farRun = Slice(far, from, to);
                var nearIndices = new List<int>(nearRun.Count);
                var farIndices = new List<int>(farRun.Count);
                foreach (var point in nearRun) nearIndices.Add(Add(point, range.From));
                foreach (var point in farRun) farIndices.Add(Add(point, range.To));
                Zip(nearRun, nearIndices, farRun, farIndices, mirrored ? -inward : inward, triangles, mesh, localToWorld);
            }

            int Add((double Along, int Vertex) point, double depth)
            {
                Vec3 world;
                if (point.Vertex >= 0 && Math.Abs(frame.Depth(localToWorld.Point(mesh.Position(point.Vertex))) - depth) <= tolerance)
                    world = localToWorld.Point(mesh.Position(point.Vertex));
                else
                    world = frame.World(a + (b - a) * point.Along, depth);
                var templateVertex = NearestTemplate(cut, edge, point.Along);
                mesh.Read(templateVertex, template);
                values.CopyFrom(template);
                values.SetPosition(worldToLocal.Point(world));
                values.SetVector(VertexSlot.Normal, localNormal, 0f);
                values.SetVector(VertexSlot.Tangent, localTangent, mirrored ? -1f : 1f);
                var uv = values.Slot(VertexSlot.TexCoord0);
                uv[0] = (float)((perimeter + point.Along * length) * uvPerMetre);
                uv[1] = (float)(depth * uvPerMetre);
                return mesh.Append(values);
            }
        }
        return (triangles.Count - before) / 3;
    }

    private static List<(double Along, int Vertex)> Slice(List<(double Along, int Vertex)> points, double from, double to)
    {
        var run = new List<(double Along, int Vertex)>();
        foreach (var point in points)
            if (point.Along >= from - 1e-9 && point.Along <= to + 1e-9) run.Add(point);
        if (run.Count == 0 || run[0].Along > from + 1e-9) run.Insert(0, (from, -1));
        if (run[run.Count - 1].Along < to - 1e-9) run.Add((to, -1));
        return run;
    }

    // Faces of the mesh parallel to the wall at one depth near the hole, in wall coordinates.
    private static List<(Point2 A, Point2 B, Point2 C)> Faces(MeshData mesh, Affine localToWorld, WallFrame frame, ConvexPolygon2 hole, double depth)
    {
        const double band = 0.03;
        var (min, max) = hole.Bounds();
        var faces = new List<(Point2, Point2, Point2)>();
        foreach (var triangles in mesh.SubMeshes)
            for (var i = 0; i + 2 < triangles.Count; i += 3)
            {
                var a = localToWorld.Point(mesh.Position(triangles[i]));
                var b = localToWorld.Point(mesh.Position(triangles[i + 1]));
                var c = localToWorld.Point(mesh.Position(triangles[i + 2]));
                if (Math.Abs(frame.Depth(a) - depth) > band || Math.Abs(frame.Depth(b) - depth) > band ||
                    Math.Abs(frame.Depth(c) - depth) > band) continue;
                var pa = frame.Project(a);
                var pb = frame.Project(b);
                var pc = frame.Project(c);
                if (Math.Max(pa.U, Math.Max(pb.U, pc.U)) < min.U - 0.05 || Math.Min(pa.U, Math.Min(pb.U, pc.U)) > max.U + 0.05 ||
                    Math.Max(pa.V, Math.Max(pb.V, pc.V)) < min.V - 0.05 || Math.Min(pa.V, Math.Min(pb.V, pc.V)) > max.V + 0.05) continue;
                faces.Add((pa, pb, pc));
            }
        return faces;
    }

    private static bool Covers(List<(Point2 A, Point2 B, Point2 C)> faces, Point2 p)
    {
        foreach (var (a, b, c) in faces)
        {
            var d1 = (b.U - a.U) * (p.V - a.V) - (b.V - a.V) * (p.U - a.U);
            var d2 = (c.U - b.U) * (p.V - b.V) - (c.V - b.V) * (p.U - b.U);
            var d3 = (a.U - c.U) * (p.V - c.V) - (a.V - c.V) * (p.U - c.U);
            if ((d1 >= 0 && d2 >= 0 && d3 >= 0) || (d1 <= 0 && d2 <= 0 && d3 <= 0)) return true;
        }
        return false;
    }

    private static bool HasOwn(List<(double Along, int Vertex)> points)
    {
        foreach (var point in points)
            if (point.Vertex >= 0) return true;
        return false;
    }

    private static List<(double Along, int Vertex)> Synthetic(List<(double Along, int Vertex)> points)
    {
        var copy = new List<(double Along, int Vertex)>(points.Count);
        foreach (var point in points) copy.Add((point.Along, -1));
        return copy;
    }

    private static List<(double Along, int Vertex)> Side(CutResult cut, int edge, double depth, IReadOnlyList<double>? extra, double tolerance)
    {
        var points = new List<(double Along, int Vertex)> { (0.0, -1), (1.0, -1) };
        if (extra != null) foreach (var t in extra) points.Add((t, -1));
        foreach (var vertex in cut.Boundary)
        {
            if (vertex.Edge != edge || Math.Abs(vertex.Depth - depth) > tolerance) continue;
            points.Add((vertex.Along, vertex.Vertex));
        }
        points.Sort((x, y) => x.Along != y.Along ? x.Along.CompareTo(y.Along) : y.Vertex.CompareTo(x.Vertex));
        var merged = new List<(double Along, int Vertex)>(points.Count);
        foreach (var point in points)
        {
            // 2e-5 along the edge: a face vertex at a crossing and the computed crossing are one point.
            if (merged.Count > 0 && point.Along - merged[merged.Count - 1].Along < 2e-5)
            {
                // Prefer a real boundary vertex over the synthetic edge end.
                if (merged[merged.Count - 1].Vertex < 0 && point.Vertex >= 0) merged[merged.Count - 1] = point;
                continue;
            }
            merged.Add(point);
        }
        return merged;
    }

    private static int NearestTemplate(CutResult cut, int edge, double along)
    {
        var best = cut.TemplateVertex;
        var bestScore = double.MaxValue;
        foreach (var vertex in cut.Boundary)
        {
            var score = (vertex.Edge == edge ? 0 : 10) + Math.Abs(vertex.Along - along);
            if (score >= bestScore) continue;
            bestScore = score;
            best = vertex.Vertex;
        }
        return best;
    }

    private static void Zip(List<(double Along, int Vertex)> near, List<int> nearIndices, List<(double Along, int Vertex)> far, List<int> farIndices,
        Vec3 inward, List<int> triangles, MeshData mesh, Affine localToWorld)
    {
        var i = 0;
        var j = 0;
        while (i < near.Count - 1 || j < far.Count - 1)
        {
            var advanceNear = j == far.Count - 1 || (i < near.Count - 1 && near[i + 1].Along <= far[j + 1].Along);
            int a = nearIndices[i], b = farIndices[j], c;
            if (advanceNear) c = nearIndices[++i];
            else c = farIndices[++j];
            Emit(a, b, c, inward, triangles, mesh, localToWorld);
        }
    }

    private static void Emit(int a, int b, int c, Vec3 inward, List<int> triangles, MeshData mesh, Affine localToWorld)
    {
        var pa = localToWorld.Point(mesh.Position(a));
        var pb = localToWorld.Point(mesh.Position(b));
        var pc = localToWorld.Point(mesh.Position(c));
        var normal = (pb - pa).Cross(pc - pa);
        if (normal.Length < 1e-10) return;
        // Unity front faces: cross(b - a, c - a) points at the viewer (verified on the game meshes);
        // for a mirroring transform Unity flips culling, so the caller passes the negated direction.
        if (normal.Dot(inward) < 0)
        {
            triangles.Add(a);
            triangles.Add(c);
            triangles.Add(b);
        }
        else
        {
            triangles.Add(a);
            triangles.Add(b);
            triangles.Add(c);
        }
    }
}
