using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;
using UnityEngine;

namespace DynamicDestruction.World;

// A static primitive stays native until the first cut; the replacement lives on the original object,
// preserving layer, material and interaction metadata.
internal sealed class PrimitiveSurface
{
    public readonly Collider Source;
    public MeshCollider? Replacement { get; private set; }

    public PrimitiveSurface(Collider source) => Source = source;

    public void Show(Mesh? mesh)
    {
        if (Source == null) return;
        if (mesh != null && Replacement == null)
        {
            Replacement = Source.gameObject.AddComponent<MeshCollider>();
            Replacement.enabled = false;
            Replacement.sharedMaterial = Source.sharedMaterial;
        }
        if (Replacement != null)
        {
            Replacement.sharedMesh = mesh;
            Replacement.enabled = mesh != null;
        }
        Source.enabled = false;
    }

    public void Restore()
    {
        if (Replacement != null)
        {
            Replacement.enabled = false;
            Replacement.sharedMesh = null;
        }
        if (Source != null) Source.enabled = true;
    }

    public void Dispose()
    {
        if (Replacement != null) UnityEngine.Object.Destroy(Replacement);
        Replacement = null;
    }

    private static readonly VertexLayout Layout = new(new[]
    {
        new VertexAttribute(VertexSlot.Position, VertexFormat.Float32, 3, 0, 0)
    });

    public static MeshData Geometry(Collider source)
    {
        var triangles = new List<int>();
        var mesh = new MeshData("dd-primitive", Layout, 0, new[] { Array.Empty<byte>() }, new() { triangles });
        var values = new VertexValues();
        void Vertex(Vector3 v)
        {
            values.SetPosition(UnityMeshes.Vec(v));
            mesh.Append(values);
        }
        if (source is BoxCollider box)
        {
            var half = box.size * 0.5f;
            for (var i = 0; i < 8; i++)
                Vertex(box.center + new Vector3((i & 1) == 0 ? -half.x : half.x,
                    (i & 2) == 0 ? -half.y : half.y, (i & 4) == 0 ? -half.z : half.z));
            triangles.AddRange(new[] { 0,2,1, 1,2,3, 4,5,6, 5,7,6, 0,4,2, 2,4,6, 1,3,5, 3,7,5,
                0,1,4, 1,5,4, 2,6,3, 3,6,7 });
            return mesh;
        }

        // Unity scales a sphere by the largest axis and a capsule radius by the
        // largest transverse axis. Generate in scaled space, then undo that scale.
        var raw = source.transform.lossyScale;
        var scale = new Vector3(Mathf.Abs(raw.x), Mathf.Abs(raw.y), Mathf.Abs(raw.z));
        if (Mathf.Min(scale.x, Mathf.Min(scale.y, scale.z)) < 1e-6f) throw new ArgumentException("Degenerate primitive");
        var axis = 1;
        Vector3 center;
        float radius;
        var halfLine = 0f;
        if (source is CapsuleCollider capsule)
        {
            axis = capsule.direction;
            center = capsule.center;
            radius = capsule.radius * Mathf.Max(scale[(axis + 1) % 3], scale[(axis + 2) % 3]);
            halfLine = Mathf.Max(0, capsule.height * scale[axis] * 0.5f - radius);
        }
        else if (source is SphereCollider sphere)
        {
            center = sphere.center;
            radius = sphere.radius * Mathf.Max(scale.x, Mathf.Max(scale.y, scale.z));
        }
        else throw new ArgumentException("Unsupported primitive");
        const int sides = 20, bands = 6;
        var rings = 2 * bands + (halfLine > 0 ? 1 : 0);
        var previous = 0;
        for (var ring = 0; ring <= rings; ring++)
        {
            var start = mesh.VertexCount;
            var lower = ring <= bands;
            var angle = (lower ? ring - bands : ring - rings + bands) * Mathf.PI / (2 * bands);
            var pole = ring == 0 || ring == rings;
            var height = Mathf.Sin(angle) * radius + (lower ? -halfLine : halfLine);
            var r = pole ? 0 : Mathf.Cos(angle) * radius;
            for (var i = 0; i < (pole ? 1 : sides); i++)
            {
                var longitude = 2 * Mathf.PI * i / sides;
                var v = Vector3.zero;
                v[axis] = height;
                v[(axis + 1) % 3] = r * Mathf.Cos(longitude);
                v[(axis + 2) % 3] = r * Mathf.Sin(longitude);
                Vertex(center + new Vector3(v.x / scale.x, v.y / scale.y, v.z / scale.z));
            }
            if (ring > 0)
                for (var i = 0; i < sides; i++)
                {
                    var j = (i + 1) % sides;
                    var a = previous + (ring == 1 ? 0 : i);
                    var b = previous + (ring == 1 ? 0 : j);
                    var c = start + (pole ? 0 : i);
                    var d = start + (pole ? 0 : j);
                    if (a != b) { triangles.Add(a); triangles.Add(b); triangles.Add(c); }
                    if (c != d) { triangles.Add(b); triangles.Add(d); triangles.Add(c); }
                }
            previous = start;
        }
        return mesh;
    }
}

internal sealed class StaticMeshSwap
{
    private HashSet<MeshCollider>? _convex;

    public void Assign(MeshCollider collider, Mesh original, Mesh? mesh)
    {
        if (mesh != original && collider.convex)
        {
            (_convex ??= new HashSet<MeshCollider>()).Add(collider);
            collider.sharedMesh = null;
            collider.convex = false;
        }
        else if (mesh == original && _convex?.Remove(collider) == true)
        {
            collider.sharedMesh = null;
            collider.convex = true;
        }
        collider.sharedMesh = mesh;
    }
}
