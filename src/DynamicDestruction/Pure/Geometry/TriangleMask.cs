using System;
using System.Collections.Generic;

namespace DynamicDestruction.Pure.Geometry;

// Shell meshes cover far more than one wall, so triangles outside the mask are copied as
// they are, in order; the cutter carries the mask through its output.
public sealed class TriangleMask
{
    private readonly List<List<bool>> _subMeshes;

    public TriangleMask(List<List<bool>> subMeshes) => _subMeshes = subMeshes;

    public int SubMeshCount => _subMeshes.Count;
    public List<bool> this[int subMesh] => _subMeshes[subMesh];

    public int Count
    {
        get
        {
            var count = 0;
            foreach (var subMesh in _subMeshes) foreach (var inside in subMesh) if (inside) count++;
            return count;
        }
    }

    public static TriangleMask Near(MeshData mesh, Affine localToWorld, WallFrame frame, WallBox box)
    {
        var world = new Vec3[mesh.VertexCount];
        var projected = new Point2[mesh.VertexCount];
        var depth = new double[mesh.VertexCount];
        var done = new bool[mesh.VertexCount];
        var subMeshes = new List<List<bool>>(mesh.SubMeshes.Count);
        foreach (var indices in mesh.SubMeshes)
        {
            var flags = new List<bool>(indices.Count / 3);
            for (var at = 0; at + 2 < indices.Count; at += 3)
            {
                double uMin = double.MaxValue, uMax = double.MinValue, vMin = double.MaxValue, vMax = double.MinValue, dMin = double.MaxValue, dMax = double.MinValue;
                for (var k = 0; k < 3; k++)
                {
                    var vertex = indices[at + k];
                    if (!done[vertex])
                    {
                        world[vertex] = localToWorld.Point(mesh.Position(vertex));
                        projected[vertex] = frame.Project(world[vertex]);
                        depth[vertex] = frame.Depth(world[vertex]);
                        done[vertex] = true;
                    }
                    var p = projected[vertex];
                    uMin = Math.Min(uMin, p.U);
                    uMax = Math.Max(uMax, p.U);
                    vMin = Math.Min(vMin, p.V);
                    vMax = Math.Max(vMax, p.V);
                    dMin = Math.Min(dMin, depth[vertex]);
                    dMax = Math.Max(dMax, depth[vertex]);
                }
                flags.Add(box.Overlaps(new WallBox(uMin, uMax, vMin, vMax, dMin, dMax)));
            }
            subMeshes.Add(flags);
        }
        AddNeighbours(mesh, subMeshes);
        return new TriangleMask(subMeshes);
    }

    // Adds every triangle sharing an edge (by position, across sub-meshes and seams) with a masked one: crack repair may
    // split such a neighbour where an extended hole line crosses a large clipped triangle's far edge, well outside the region.
    private static void AddNeighbours(MeshData mesh, List<List<bool>> subMeshes)
    {
        var edges = new HashSet<(double, double, double, double, double, double)>();
        for (var subMesh = 0; subMesh < subMeshes.Count; subMesh++)
        {
            var indices = mesh.SubMeshes[subMesh];
            for (var at = 0; at + 2 < indices.Count; at += 3)
                if (subMeshes[subMesh][at / 3])
                    for (var k = 0; k < 3; k++) edges.Add(Edge(mesh, indices[at + k], indices[at + (k + 1) % 3]));
        }
        for (var subMesh = 0; subMesh < subMeshes.Count; subMesh++)
        {
            var indices = mesh.SubMeshes[subMesh];
            var flags = subMeshes[subMesh];
            for (var at = 0; at + 2 < indices.Count; at += 3)
            {
                if (flags[at / 3]) continue;
                for (var k = 0; k < 3; k++)
                    if (edges.Contains(Edge(mesh, indices[at + k], indices[at + (k + 1) % 3]))) { flags[at / 3] = true; break; }
            }
        }
    }

    private static (double, double, double, double, double, double) Edge(MeshData mesh, int a, int b)
    {
        var pa = mesh.Position(a);
        var pb = mesh.Position(b);
        var less = pa.X != pb.X ? pa.X < pb.X : pa.Y != pb.Y ? pa.Y < pb.Y : pa.Z < pb.Z;
        return less ? (pa.X, pa.Y, pa.Z, pb.X, pb.Y, pb.Z) : (pb.X, pb.Y, pb.Z, pa.X, pa.Y, pa.Z);
    }

    public void Extend(MeshData mesh)
    {
        for (var subMesh = 0; subMesh < mesh.SubMeshes.Count; subMesh++)
        {
            if (subMesh >= _subMeshes.Count) _subMeshes.Add(new List<bool>());
            var flags = _subMeshes[subMesh];
            var triangles = mesh.SubMeshes[subMesh].Count / 3;
            while (flags.Count < triangles) flags.Add(true);
        }
    }

    public TriangleMask Copy()
    {
        var copy = new List<List<bool>>(_subMeshes.Count);
        foreach (var flags in _subMeshes) copy.Add(new List<bool>(flags));
        return new TriangleMask(copy);
    }

    public bool Matches(MeshData mesh)
    {
        if (mesh.SubMeshes.Count != _subMeshes.Count) return false;
        for (var subMesh = 0; subMesh < _subMeshes.Count; subMesh++)
            if (_subMeshes[subMesh].Count != mesh.SubMeshes[subMesh].Count / 3) return false;
        return true;
    }
}
