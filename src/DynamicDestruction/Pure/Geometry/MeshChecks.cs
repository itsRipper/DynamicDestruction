using System;
using System.Collections.Generic;

namespace DynamicDestruction.Pure.Geometry;

public static class MeshChecks
{
    // Matches Physics.queriesHitBackfaces = false: with oneSided only front faces (cross(b-a, c-a) facing the ray origin) count.
    public static bool Raycast(MeshData mesh, Affine localToWorld, Vec3 origin, Vec3 direction, double maxDistance, bool oneSided, out double distance)
    {
        distance = double.MaxValue;
        var hit = false;
        // A mirroring transform flips the winding; Unity's colliders keep the visual front faces.
        var mirrored = localToWorld.Determinant < 0;
        foreach (var subMesh in mesh.SubMeshes)
        {
            for (var at = 0; at < subMesh.Count; at += 3)
            {
                var a = localToWorld.Point(mesh.Position(subMesh[at]));
                var b = localToWorld.Point(mesh.Position(subMesh[at + (mirrored ? 2 : 1)]));
                var c = localToWorld.Point(mesh.Position(subMesh[at + (mirrored ? 1 : 2)]));
                if (!RayTriangle(origin, direction, a, b, c, oneSided, out var t) || t > maxDistance || t >= distance) continue;
                distance = t;
                hit = true;
            }
        }
        return hit;
    }

    // Front face = cross(b-a, c-a) points against the ray.
    public static bool RayTriangle(Vec3 origin, Vec3 direction, Vec3 a, Vec3 b, Vec3 c, bool oneSided, out double t)
    {
        t = 0;
        var e1 = b - a;
        var e2 = c - a;
        var p = direction.Cross(e2);
        var det = e1.Dot(p);
        // det = -direction . (e1 x e2): positive when the ray meets the front face.
        if (oneSided ? det < 1e-12 : Math.Abs(det) < 1e-12) return false;
        var inv = 1 / det;
        var s = origin - a;
        var u = s.Dot(p) * inv;
        if (u < 0 || u > 1) return false;
        var q = s.Cross(e1);
        var v = direction.Dot(q) * inv;
        if (v < 0 || u + v > 1) return false;
        t = e2.Dot(q) * inv;
        return t >= 0;
    }

    public static int OpenEdges(MeshData mesh, Affine localToWorld, Func<Vec3, bool>? where = null)
    {
        var counts = new Dictionary<(long, long, long, long, long, long), int>();
        foreach (var subMesh in mesh.SubMeshes)
        {
            for (var at = 0; at < subMesh.Count; at += 3)
            {
                for (var k = 0; k < 3; k++)
                {
                    var p = localToWorld.Point(mesh.Position(subMesh[at + k]));
                    var q = localToWorld.Point(mesh.Position(subMesh[at + (k + 1) % 3]));
                    if (where != null && !(where(p) && where(q))) continue;
                    var key = Key(p, q);
                    counts.TryGetValue(key, out var count);
                    counts[key] = count + 1;
                }
            }
        }
        var open = 0;
        foreach (var count in counts.Values)
            if (count == 1) open++;
        return open;
    }

    public static double Area(MeshData mesh, Affine localToWorld, Func<Vec3, bool>? where = null)
    {
        var area = 0.0;
        foreach (var subMesh in mesh.SubMeshes)
        {
            for (var at = 0; at < subMesh.Count; at += 3)
            {
                var a = localToWorld.Point(mesh.Position(subMesh[at]));
                var b = localToWorld.Point(mesh.Position(subMesh[at + 1]));
                var c = localToWorld.Point(mesh.Position(subMesh[at + 2]));
                if (where != null && !where((a + b + c) * (1.0 / 3))) continue;
                area += (b - a).Cross(c - a).Length / 2;
            }
        }
        return area;
    }

    private static (long, long, long, long, long, long) Key(Vec3 p, Vec3 q)
    {
        var a = (Q(p.X), Q(p.Y), Q(p.Z));
        var b = (Q(q.X), Q(q.Y), Q(q.Z));
        if (a.CompareTo(b) > 0) (a, b) = (b, a);
        return (a.Item1, a.Item2, a.Item3, b.Item1, b.Item2, b.Item3);
    }

    private static long Q(double value) => (long)Math.Round(value * 1e5);
}
