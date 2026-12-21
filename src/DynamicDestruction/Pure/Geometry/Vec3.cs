using System;

namespace DynamicDestruction.Pure.Geometry;

public readonly struct Vec3
{
    public Vec3(double x, double y, double z)
    {
        X = x;
        Y = y;
        Z = z;
    }

    public double X { get; }
    public double Y { get; }
    public double Z { get; }

    public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static Vec3 operator *(Vec3 a, double s) => new Vec3(a.X * s, a.Y * s, a.Z * s);
    public static Vec3 operator -(Vec3 a) => new Vec3(-a.X, -a.Y, -a.Z);

    public double Dot(Vec3 b) => X * b.X + Y * b.Y + Z * b.Z;
    public Vec3 Cross(Vec3 b) => new Vec3(Y * b.Z - Z * b.Y, Z * b.X - X * b.Z, X * b.Y - Y * b.X);
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);

    public Vec3 Normalized()
    {
        var length = Length;
        return length > 1e-12 ? this * (1.0 / length) : new Vec3(0, 0, 0);
    }

    public static Vec3 Lerp(Vec3 a, Vec3 b, double t) => new Vec3(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Z + (b.Z - a.Z) * t);

    public override string ToString() =>
        X.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + "," +
        Y.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture) + "," +
        Z.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
}

// Top three rows of a row-major 4x4 matrix (Unity localToWorldMatrix).
public sealed class Affine
{
    private readonly double[] _m;

    public Affine(double[] rowMajor12)
    {
        if (rowMajor12.Length != 12) throw new ArgumentException("Affine needs 12 values.");
        _m = (double[])rowMajor12.Clone();
    }

    public static Affine Identity { get; } = new Affine(new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 });

    public static Affine Translation(double x, double y, double z) => new Affine(new double[] { 1, 0, 0, x, 0, 1, 0, y, 0, 0, 1, z });

    public Vec3 Point(Vec3 p) => new Vec3(
        _m[0] * p.X + _m[1] * p.Y + _m[2] * p.Z + _m[3],
        _m[4] * p.X + _m[5] * p.Y + _m[6] * p.Z + _m[7],
        _m[8] * p.X + _m[9] * p.Y + _m[10] * p.Z + _m[11]);

    public Vec3 Direction(Vec3 d) => new Vec3(
        _m[0] * d.X + _m[1] * d.Y + _m[2] * d.Z,
        _m[4] * d.X + _m[5] * d.Y + _m[6] * d.Z,
        _m[8] * d.X + _m[9] * d.Y + _m[10] * d.Z);

    // Negative means a mirroring transform (winding flips).
    public double Determinant =>
        _m[0] * (_m[5] * _m[10] - _m[6] * _m[9]) - _m[1] * (_m[4] * _m[10] - _m[6] * _m[8]) + _m[2] * (_m[4] * _m[9] - _m[5] * _m[8]);

    public Affine Inverse()
    {
        var det = Determinant;
        if (Math.Abs(det) < 1e-12) throw new InvalidOperationException("Singular transform.");
        var inv = 1.0 / det;
        var a = (_m[5] * _m[10] - _m[6] * _m[9]) * inv;
        var b = (_m[2] * _m[9] - _m[1] * _m[10]) * inv;
        var c = (_m[1] * _m[6] - _m[2] * _m[5]) * inv;
        var d = (_m[6] * _m[8] - _m[4] * _m[10]) * inv;
        var e = (_m[0] * _m[10] - _m[2] * _m[8]) * inv;
        var f = (_m[2] * _m[4] - _m[0] * _m[6]) * inv;
        var g = (_m[4] * _m[9] - _m[5] * _m[8]) * inv;
        var h = (_m[1] * _m[8] - _m[0] * _m[9]) * inv;
        var i = (_m[0] * _m[5] - _m[1] * _m[4]) * inv;
        var tx = -(a * _m[3] + b * _m[7] + c * _m[11]);
        var ty = -(d * _m[3] + e * _m[7] + f * _m[11]);
        var tz = -(g * _m[3] + h * _m[7] + i * _m[11]);
        return new Affine(new[] { a, b, c, tx, d, e, f, ty, g, h, i, tz });
    }

    public Vec3 NormalToLocal(Vec3 worldNormal)
    {
        // n_local = M^T * n_world (M = linear part of localToWorld), then normalise.
        return new Vec3(
            _m[0] * worldNormal.X + _m[4] * worldNormal.Y + _m[8] * worldNormal.Z,
            _m[1] * worldNormal.X + _m[5] * worldNormal.Y + _m[9] * worldNormal.Z,
            _m[2] * worldNormal.X + _m[6] * worldNormal.Y + _m[10] * worldNormal.Z).Normalized();
    }
}
