using System;
using DynamicDestruction.Pure.Geometry;
using UnityEngine;

namespace DynamicDestruction.World;

// Bounds without Unity's properties and operators: on IL2CPP each is a native call that allocates its result.
internal struct InteropBox
{
    public Vec3 Min { get; private set; }
    public Vec3 Max { get; private set; }
    public bool Any { get; private set; }

    public static (Vec3 Min, Vec3 Max) Of(Bounds bounds)
    {
        var centre = UnityMeshes.Vec(bounds.m_Center);
        var extents = UnityMeshes.Vec(bounds.m_Extents);
        return (centre - extents, centre + extents);
    }

    // Nothing for the empty bounds of a renderer without a mesh.
    public void Add(Bounds bounds)
    {
        var size = bounds.m_Extents;
        if (size.x == 0 && size.y == 0 && size.z == 0) return;
        var (min, max) = Of(bounds);
        Add(min, max);
    }

    public void Add(Vec3 centre, double radius)
    {
        var half = new Vec3(radius, radius, radius);
        Add(centre - half, centre + half);
    }

    private void Add(Vec3 min, Vec3 max)
    {
        Min = Any ? new Vec3(Math.Min(Min.X, min.X), Math.Min(Min.Y, min.Y), Math.Min(Min.Z, min.Z)) : min;
        Max = Any ? new Vec3(Math.Max(Max.X, max.X), Math.Max(Max.Y, max.Y), Math.Max(Max.Z, max.Z)) : max;
        Any = true;
    }
}
