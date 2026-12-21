using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Debris;

// Slabs with white vertex colour and metre UVs render as white polygons under Factory's vertex-painted shaders,
// so debris takes the wall's own UV0 and colour.
public sealed class DebrisSkin
{
    private readonly MeshData _mesh;
    private readonly List<(Point2 A, Point2 B, Point2 C, int Ia, int Ib, int Ic)> _faces = new();
    private readonly VertexValues _a = new(), _b = new(), _c = new(), _blend = new();
    private readonly bool _colour;

    public DebrisSkin(MeshData mesh, Affine localToWorld, WallFrame frame, double thickness, int subMesh, Point2 areaMin, Point2 areaMax)
    {
        _mesh = mesh;
        foreach (var attribute in mesh.Layout.Attributes) _colour |= attribute.Slot == VertexSlot.Color;
        if (subMesh < 0 || subMesh >= mesh.SubMeshes.Count) return;
        var triangles = mesh.SubMeshes[subMesh];
        for (var i = 0; i + 2 < triangles.Count; i += 3)
        {
            var wa = localToWorld.Point(mesh.Position(triangles[i]));
            var wb = localToWorld.Point(mesh.Position(triangles[i + 1]));
            var wc = localToWorld.Point(mesh.Position(triangles[i + 2]));
            var normal = (wb - wa).Cross(wc - wa);
            var length = normal.Length;
            if (length < 1e-9 || Math.Abs(normal.Dot(frame.Normal)) < 0.7 * length) continue;
            var depth = frame.Depth((wa + wb + wc) * (1.0 / 3));
            if (depth < -0.1 || depth > thickness + 0.1) continue;
            Point2 a = frame.Project(wa), b = frame.Project(wb), c = frame.Project(wc);
            if (Math.Max(a.U, Math.Max(b.U, c.U)) < areaMin.U || Math.Min(a.U, Math.Min(b.U, c.U)) > areaMax.U ||
                Math.Max(a.V, Math.Max(b.V, c.V)) < areaMin.V || Math.Min(a.V, Math.Min(b.V, c.V)) > areaMax.V) continue;
            _faces.Add((a, b, c, triangles[i], triangles[i + 1], triangles[i + 2]));
        }
    }

    public bool Empty => _faces.Count == 0;

    public void Sample(Point2 point, out float u, out float v, float[] colour)
    {
        var best = -1;
        var bestError = double.MaxValue;
        double wa = 1, wb = 0, wc = 0;
        for (var index = 0; index < _faces.Count; index++)
        {
            var face = _faces[index];
            if (!Barycentric(face.A, face.B, face.C, point, out var x, out var y, out var z)) continue;
            // How far outside the face the point is, in barycentric terms (0 inside).
            var error = Math.Max(0, -x) + Math.Max(0, -y) + Math.Max(0, -z);
            if (error >= bestError) continue;
            best = index;
            bestError = error;
            wa = x; wb = y; wc = z;
            if (error == 0) break;
        }
        if (best < 0)
        {
            u = v = 0;
            colour[0] = colour[1] = colour[2] = colour[3] = 1;
            return;
        }
        // Clamp to the face so a point beside it does not extrapolate.
        wa = Math.Max(0, wa); wb = Math.Max(0, wb); wc = Math.Max(0, wc);
        var sum = wa + wb + wc;
        var chosen = _faces[best];
        _mesh.Read(chosen.Ia, _a);
        _mesh.Read(chosen.Ib, _b);
        _mesh.Read(chosen.Ic, _c);
        _blend.Blend(_a, wa / sum, _b, wb / sum, _c, wc / sum);
        var uv = _blend.Slot(VertexSlot.TexCoord0);
        u = uv[0];
        v = uv[1];
        if (_colour)
            Array.Copy(_blend.Slot(VertexSlot.Color), colour, 4);
        else
            colour[0] = colour[1] = colour[2] = colour[3] = 1;
    }

    private static bool Barycentric(Point2 a, Point2 b, Point2 c, Point2 p, out double x, out double y, out double z)
    {
        var v0 = b - a;
        var v1 = c - a;
        var v2 = p - a;
        var d = v0.Cross(v1);
        if (Math.Abs(d) < 1e-12)
        {
            x = y = z = 0;
            return false;
        }
        y = v2.Cross(v1) / d;
        z = v0.Cross(v2) / d;
        x = 1 - y - z;
        return true;
    }
}
