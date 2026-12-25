using System;

namespace UnityEngine;

public struct Vector3(float x, float y, float z)
{
    public float x = x, y = y, z = z;
}

// The rest is only named by the types under test, which hold no live objects here.
public struct Matrix4x4
{
    public Vector3 MultiplyPoint3x4(Vector3 point) => throw new NotSupportedException();
}

public class Object
{
    public static bool operator ==(Object? a, Object? b) => ReferenceEquals(a, b);
    public static bool operator !=(Object? a, Object? b) => !ReferenceEquals(a, b);
    public override bool Equals(object? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

public class Component : Object;
public class Transform : Component
{
    public Vector3 InverseTransformPoint(Vector3 position) => throw new NotSupportedException();
}
public class Renderer : Component;
