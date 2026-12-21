using System;
using System.Collections.Generic;
using System.Text;
using DynamicDestruction.Pure.Geometry;
using UnityEngine;
using UnityEngine.Rendering;
using VertexAttribute = UnityEngine.Rendering.VertexAttribute;

namespace DynamicDestruction.World;

internal static class UnityMeshes
{
    public static (int, string, bool) Address(Component component)
    {
        var transform = component.transform;
        var path = transform.name;
        while ((transform = transform.parent) != null) path = transform.name + "/" + path;
        return (component.gameObject.scene.buildIndex, path, component is MeshCollider);
    }

    private const MeshUpdateFlags QuietFlags =
        MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontNotifyMeshUsers;

    // What the live (non-readable) mesh reveals about itself; compared with the file copy before anything is replaced.
    internal sealed class Fingerprint
    {
        public Fingerprint(Mesh mesh)
        {
            Name = mesh.name;
            VertexCount = mesh.vertexCount;
            SubMeshCount = mesh.subMeshCount;
            IndexCounts = new int[SubMeshCount];
            for (var index = 0; index < SubMeshCount; index++) IndexCounts[index] = mesh.GetSubMesh(index).indexCount;
            var attributes = new List<Pure.Geometry.VertexAttribute>();
            foreach (var descriptor in mesh.GetVertexAttributes())
                attributes.Add(new Pure.Geometry.VertexAttribute((VertexSlot)(int)descriptor.attribute, (VertexFormat)(int)descriptor.format,
                    descriptor.dimension, descriptor.stream, mesh.GetVertexAttributeOffset(descriptor.attribute)));
            Layout = attributes.Count > 0 ? new VertexLayout(attributes) : null;
            Bounds = mesh.bounds;
        }

        public string Name { get; }
        public int VertexCount { get; }
        public int SubMeshCount { get; }
        public int[] IndexCounts { get; }
        public VertexLayout? Layout { get; }
        public Bounds Bounds { get; }

        public string? Mismatch(MeshData data)
        {
            if (data.VertexCount != VertexCount) return "vertices " + data.VertexCount + " vs live " + VertexCount;
            if (data.SubMeshes.Count != SubMeshCount) return "subMeshes " + data.SubMeshes.Count + " vs live " + SubMeshCount;
            for (var index = 0; index < SubMeshCount; index++)
                if (data.SubMeshes[index].Count != IndexCounts[index]) return "subMesh " + index + " indices " + data.SubMeshes[index].Count + " vs live " + IndexCounts[index];
            if (Layout == null || !Layout.SameAs(data.Layout)) return "layout " + data.Layout + " vs live " + (Layout?.ToString() ?? "none");
            // Positions: the live bounds must contain the file's positions (cheap sanity check, 1 cm).
            var min = Bounds.min - Vector3.one * 0.01f;
            var max = Bounds.max + Vector3.one * 0.01f;
            for (var vertex = 0; vertex < data.VertexCount; vertex += Math.Max(1, data.VertexCount / 64))
            {
                var p = data.Position(vertex);
                if (p.X < min.x || p.Y < min.y || p.Z < min.z || p.X > max.x || p.Y > max.y || p.Z > max.z)
                    return "position " + vertex + " (" + p + ") outside live bounds " + Bounds;
            }
            return null;
        }

        public override string ToString()
        {
            var text = new StringBuilder();
            text.Append(Name).Append(" v").Append(VertexCount).Append(" sm").Append(SubMeshCount);
            return text.ToString();
        }
    }

    public static Mesh Build(MeshData data, string name)
    {
        var mesh = new Mesh { name = name };
        var descriptors = new VertexAttributeDescriptor[data.Layout.Attributes.Count];
        for (var index = 0; index < descriptors.Length; index++)
        {
            var attribute = data.Layout.Attributes[index];
            descriptors[index] = new VertexAttributeDescriptor((VertexAttribute)(int)attribute.Slot, (VertexAttributeFormat)(int)attribute.Format,
                attribute.Dimension, attribute.Stream);
        }
        mesh.SetVertexBufferParams(data.VertexCount, descriptors);
        for (var stream = 0; stream < data.Layout.StreamCount; stream++)
        {
            var bytes = data.StreamBytes(stream);
            mesh.SetVertexBufferData(bytes, 0, 0, bytes.Length, stream, QuietFlags);
        }

        var total = 0;
        foreach (var subMesh in data.SubMeshes) total += subMesh.Count;
        var wide = data.VertexCount > ushort.MaxValue;
        mesh.SetIndexBufferParams(total, wide ? IndexFormat.UInt32 : IndexFormat.UInt16);
        if (wide)
        {
            var indices = new int[total];
            var at = 0;
            foreach (var subMesh in data.SubMeshes) foreach (var index in subMesh) indices[at++] = index;
            mesh.SetIndexBufferData(indices, 0, 0, total, QuietFlags);
        }
        else
        {
            var indices = new ushort[total];
            var at = 0;
            foreach (var subMesh in data.SubMeshes) foreach (var index in subMesh) indices[at++] = (ushort)index;
            mesh.SetIndexBufferData(indices, 0, 0, total, QuietFlags);
        }
        mesh.subMeshCount = data.SubMeshes.Count;
        var start = 0;
        for (var index = 0; index < data.SubMeshes.Count; index++)
        {
            mesh.SetSubMesh(index, new SubMeshDescriptor(start, data.SubMeshes[index].Count, MeshTopology.Triangles), QuietFlags);
            start += data.SubMeshes[index].Count;
        }
        mesh.RecalculateBounds();
        return mesh;
    }

    public static Affine Affine(Matrix4x4 m) => new Affine(new double[]
    {
        m.m00, m.m01, m.m02, m.m03,
        m.m10, m.m11, m.m12, m.m13,
        m.m20, m.m21, m.m22, m.m23,
    });

    public static Vec3 Vec(Vector3 v) => new Vec3(v.x, v.y, v.z);
    public static Vector3 Vector(Vec3 v) => new Vector3((float)v.X, (float)v.Y, (float)v.Z);
}
