using System;
using System.Collections.Generic;
using System.Text;
using DynamicDestruction.Pure.Debris;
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
            var bounds = mesh.bounds;
            Center = Vec(bounds.center);
            Extents = Vec(bounds.extents);
        }

        // The file's geometry, shared by every slot of this mesh while one of them holds it. Loading worker only.
        public WeakReference<MeshData>? Source { get; set; }

        public string Name { get; }
        public int VertexCount { get; }
        public int SubMeshCount { get; }
        public int[] IndexCounts { get; }
        public VertexLayout? Layout { get; }
        // Managed copies: workers compare fingerprints and must not call into the game.
        public Vec3 Center { get; }
        public Vec3 Extents { get; }

        public string? Mismatch(MeshData data)
        {
            if (data.VertexCount != VertexCount) return "vertices " + data.VertexCount + " vs live " + VertexCount;
            if (data.SubMeshes.Count != SubMeshCount) return "subMeshes " + data.SubMeshes.Count + " vs live " + SubMeshCount;
            for (var index = 0; index < SubMeshCount; index++)
                if (data.SubMeshes[index].Count != IndexCounts[index]) return "subMesh " + index + " indices " + data.SubMeshes[index].Count + " vs live " + IndexCounts[index];
            if (Layout == null || !Layout.SameAs(data.Layout)) return "layout " + data.Layout + " vs live " + (Layout?.ToString() ?? "none");
            // Positions: the live bounds must contain the file's positions (cheap sanity check, 1 cm).
            var margin = new Vec3(0.01, 0.01, 0.01);
            var min = Center - Extents - margin;
            var max = Center + Extents + margin;
            for (var vertex = 0; vertex < data.VertexCount; vertex += Math.Max(1, data.VertexCount / 64))
            {
                var p = data.Position(vertex);
                if (p.X < min.X || p.Y < min.Y || p.Z < min.Z || p.X > max.X || p.Y > max.Y || p.Z > max.Z)
                    return "position " + vertex + " (" + p + ") outside live bounds " + Center + " +- " + Extents;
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

    // Mesh.Set*BufferData<T>(T[]) is not compiled into the game; the pointer overloads behind it are.
    public static unsafe Mesh Build(MeshData data, string name)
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
            fixed (byte* first = bytes) mesh.InternalSetVertexBufferData(stream, (IntPtr)first, 0, 0, bytes.Length, sizeof(byte), QuietFlags);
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
            fixed (int* first = indices) mesh.InternalSetIndexBufferData((IntPtr)first, 0, 0, total, sizeof(int), QuietFlags);
        }
        else
        {
            var indices = new ushort[total];
            var at = 0;
            foreach (var subMesh in data.SubMeshes) foreach (var index in subMesh) indices[at++] = (ushort)index;
            fixed (ushort* first = indices) mesh.InternalSetIndexBufferData((IntPtr)first, 0, 0, total, sizeof(ushort), QuietFlags);
        }
        mesh.subMeshCount = data.SubMeshes.Count;
        var start = 0;
        // Without DontRecalculateBounds Unity also fills in the vertex range. With an empty range dynamic batching, which
        // SPT 5.0 has on, draws nothing.
        const MeshUpdateFlags rangeFlags = QuietFlags & ~MeshUpdateFlags.DontRecalculateBounds;
        for (var index = 0; index < data.SubMeshes.Count; index++)
        {
            mesh.SetSubMesh(index, new SubMeshDescriptor(start, data.SubMeshes[index].Count, MeshTopology.Triangles), rangeFlags);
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
    // Not the constructor: on IL2CPP that is a native call, and vertices come by the thousand.
    public static Vector3 Vector(Vec3 v) => new Vector3 { x = (float)v.X, y = (float)v.Y, z = (float)v.Z };
    public static Vector3 Uniform(float size) => new Vector3 { x = size, y = size, z = size };

    public static void Fill(Mesh mesh, ShapeMesh shape)
    {
        var count = shape.Positions.Count;
        var vertices = new Vector3[count];
        var normals = new Vector3[count];
        var uvs = new Vector2[count];
        for (var index = 0; index < count; index++)
        {
            vertices[index] = Vector(shape.Positions[index]);
            normals[index] = Vector(shape.Normals[index]);
            uvs[index] = new Vector2 { x = (float)shape.Uvs[index].U, y = (float)shape.Uvs[index].V };
        }
        mesh.Clear();
        mesh.vertices = vertices;
        mesh.normals = normals;
        mesh.uv = uvs;
        if (shape.Colours.Count != 0)
        {
            var colours = new Color32[count];
            for (var index = 0; index < count; index++)
            {
                var (r, g, b, a) = shape.Colours[index];
                colours[index] = new Color32 { r = Channel(r), g = Channel(g), b = Channel(b), a = Channel(a) };
            }
            mesh.colors32 = colours;
        }
        mesh.triangles = shape.Triangles.ToArray();
        mesh.RecalculateTangents();
        mesh.RecalculateBounds();
    }

    private static byte Channel(float value) => (byte)Math.Round(Math.Max(0, Math.Min(1, value)) * 255);
}
