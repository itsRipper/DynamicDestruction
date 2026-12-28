using System;
using System.Collections.Generic;

namespace DynamicDestruction.Pure.Geometry;

public readonly struct Point2
{
    public Point2(double u, double v)
    {
        U = u;
        V = v;
    }

    public double U { get; }
    public double V { get; }

    public static Point2 operator +(Point2 a, Point2 b) => new Point2(a.U + b.U, a.V + b.V);
    public static Point2 operator -(Point2 a, Point2 b) => new Point2(a.U - b.U, a.V - b.V);
    public static Point2 operator *(Point2 a, double s) => new Point2(a.U * s, a.V * s);
    public double Cross(Point2 b) => U * b.V - V * b.U;
    public double Dot(Point2 b) => U * b.U + V * b.V;
    public double Length => Math.Sqrt(U * U + V * V);

    public override string ToString() =>
        U.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + ":" + V.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
}

// d is depth along Normal from Origin (0 = first face, thickness = far face); u and v run along the wall.
public sealed class WallFrame
{
    public WallFrame(Vec3 origin, Vec3 normal, Vec3 u, Vec3 v)
    {
        Origin = origin;
        Normal = normal.Normalized();
        var along = u.Normalized();
        var up = v.Normalized();
        if (Math.Abs(Normal.Dot(along)) > 1e-3 || Math.Abs(Normal.Dot(up)) > 1e-3 || Math.Abs(along.Dot(up)) > 1e-3)
            throw new ArgumentException("Wall frame axes must be orthogonal.");
        // Definitions store axes rounded to 6 decimals; on a sloped panel that alone breaks exact orthogonality.
        U = (along - Normal * Normal.Dot(along)).Normalized();
        var cross = Normal.Cross(U);
        V = cross.Dot(up) >= 0 ? cross : cross * -1;
    }

    public Vec3 Origin { get; }
    public Vec3 Normal { get; }
    public Vec3 U { get; }
    public Vec3 V { get; }

    public double Depth(Vec3 world) => (world - Origin).Dot(Normal);
    public Point2 Project(Vec3 world)
    {
        var offset = world - Origin;
        return new Point2(offset.Dot(U), offset.Dot(V));
    }

    public Vec3 World(Point2 p, double depth) => Origin + U * p.U + V * p.V + Normal * depth;
    public Vec3 WorldDirection(Point2 direction) => U * direction.U + V * direction.V;
}

// Counter-clockwise (u right, v up). Edge j runs from point j to j+1; Signed is the distance outside edge j (negative inside).
public sealed class ConvexPolygon2
{
    private readonly Point2[] _points;
    private readonly Point2[] _outward;

    public ConvexPolygon2(IReadOnlyList<Point2> points)
    {
        if (points.Count < 3) throw new ArgumentException("A polygon needs at least 3 points.");
        _points = new Point2[points.Count];
        for (var index = 0; index < points.Count; index++) _points[index] = points[index];
        if (SignedArea(_points) <= 1e-12) throw new ArgumentException("Polygon must be counter-clockwise with positive area.");
        _outward = new Point2[_points.Length];
        for (var edge = 0; edge < _points.Length; edge++)
        {
            var a = _points[edge];
            var b = _points[(edge + 1) % _points.Length];
            var direction = b - a;
            var length = direction.Length;
            if (length < 1e-9) throw new ArgumentException("Polygon has a zero-length edge.");
            _outward[edge] = new Point2(direction.V / length, -direction.U / length);
        }
        for (var edge = 0; edge < _points.Length; edge++)
            for (var index = 0; index < _points.Length; index++)
                if (Signed(edge, _points[index]) > 1e-9) throw new ArgumentException("Polygon is not convex.");
    }

    public int Count => _points.Length;
    public Point2 this[int index] => _points[index];
    public IReadOnlyList<Point2> Points => _points;
    public double Area => SignedArea(_points);

    public Point2 Outward(int edge) => _outward[edge];
    public double Signed(int edge, Point2 p) => (p - _points[edge]).Dot(_outward[edge]);

    public bool Contains(Point2 p, double tolerance = 0)
    {
        for (var edge = 0; edge < _points.Length; edge++)
            if (Signed(edge, p) > tolerance) return false;
        return true;
    }

    public (Point2 Min, Point2 Max) Bounds()
    {
        double minU = double.MaxValue, minV = double.MaxValue, maxU = double.MinValue, maxV = double.MinValue;
        foreach (var p in _points)
        {
            minU = Math.Min(minU, p.U);
            minV = Math.Min(minV, p.V);
            maxU = Math.Max(maxU, p.U);
            maxV = Math.Max(maxV, p.V);
        }
        return (new Point2(minU, minV), new Point2(maxU, maxV));
    }

    public static ConvexPolygon2 Rectangle(double uMin, double uMax, double vMin, double vMax) =>
        new ConvexPolygon2(new[] { new Point2(uMin, vMin), new Point2(uMax, vMin), new Point2(uMax, vMax), new Point2(uMin, vMax) });

    public ConvexPolygon2? Intersect(ConvexPolygon2 clip)
    {
        var polygon = new List<Point2>(_points);
        for (var edge = 0; edge < clip.Count && polygon.Count > 0; edge++)
        {
            var output = new List<Point2>(polygon.Count + 2);
            for (var index = 0; index < polygon.Count; index++)
            {
                var a = polygon[index];
                var b = polygon[(index + 1) % polygon.Count];
                var fa = clip.Signed(edge, a);
                var fb = clip.Signed(edge, b);
                if (fa <= 0) output.Add(a);
                if ((fa < 0 && fb > 0) || (fa > 0 && fb < 0)) output.Add(a + (b - a) * (fa / (fa - fb)));
            }
            polygon = output;
        }
        return FromLoose(polygon);
    }

    // The area of Intersect with a counter-clockwise triangle, without building the polygon.
    public double OverlapArea(Point2 a, Point2 b, Point2 c)
    {
        var capacity = 2 * (_points.Length + 3);
        Span<Point2> polygon = stackalloc Point2[capacity];
        Span<Point2> output = stackalloc Point2[capacity];
        polygon[0] = a;
        polygon[1] = b;
        polygon[2] = c;
        var count = 3;
        for (var edge = 0; edge < _points.Length && count > 0; edge++)
        {
            var kept = 0;
            for (var index = 0; index < count; index++)
            {
                var p = polygon[index];
                var q = polygon[index + 1 == count ? 0 : index + 1];
                var fp = Signed(edge, p);
                var fq = Signed(edge, q);
                if (fp <= 0) output[kept++] = p;
                if ((fp < 0 && fq > 0) || (fp > 0 && fq < 0)) output[kept++] = p + (q - p) * (fp / (fp - fq));
            }
            var swap = polygon;
            polygon = output;
            output = swap;
            count = kept;
        }
        var area = 0.0;
        for (var index = 0; index < count; index++) area += polygon[index].Cross(polygon[index + 1 == count ? 0 : index + 1]);
        return area / 2 <= 1e-8 ? 0 : area / 2;
    }

    public ConvexPolygon2? ClipHalfPlane(Point2 origin, Point2 outward)
    {
        var output = new List<Point2>(_points.Length + 1);
        for (var index = 0; index < _points.Length; index++)
        {
            var a = _points[index];
            var b = _points[(index + 1) % _points.Length];
            var fa = (a - origin).Dot(outward);
            var fb = (b - origin).Dot(outward);
            if (fa <= 0) output.Add(a);
            if ((fa < 0 && fb > 0) || (fa > 0 && fb < 0)) output.Add(a + (b - a) * (fa / (fa - fb)));
        }
        return FromLoose(output);
    }

    public ConvexPolygon2 Grown(double distance)
    {
        if (distance < 0)
        {
            // Shrinking: exact, every edge's half-plane moved inward (degenerates to this polygon when it vanishes).
            ConvexPolygon2? shrunk = this;
            for (var edge = 0; edge < _points.Length && shrunk != null; edge++)
                shrunk = shrunk.ClipHalfPlane(_points[edge] + _outward[edge] * distance, _outward[edge]);
            return shrunk ?? this;
        }
        var points = new Point2[_points.Length];
        for (var index = 0; index < _points.Length; index++)
        {
            var before = _outward[(index + _points.Length - 1) % _points.Length];
            var after = _outward[index];
            // The corner moves along the bisector so both edges move by the distance (capped at sharp corners).
            var scale = distance / Math.Max(0.25, 1 + before.Dot(after));
            points[index] = _points[index] + (before + after) * scale;
        }
        return Hull(points) ?? this;
    }

    public Point2 Centroid()
    {
        double cu = 0, cv = 0, area = 0;
        for (var index = 0; index < _points.Length; index++)
        {
            var a = _points[index];
            var b = _points[(index + 1) % _points.Length];
            var cross = a.Cross(b);
            area += cross;
            cu += (a.U + b.U) * cross;
            cv += (a.V + b.V) * cross;
        }
        return new Point2(cu / (3 * area), cv / (3 * area));
    }

    public double DistanceTo(ConvexPolygon2 other)
    {
        if (Intersect(other) != null) return 0;
        var best = double.MaxValue;
        for (var index = 0; index < _points.Length; index++) best = Math.Min(best, other.DistanceToOutline(_points[index]));
        for (var index = 0; index < other.Count; index++) best = Math.Min(best, DistanceToOutline(other[index]));
        return best;
    }

    public double DistanceToOutline(Point2 p)
    {
        var best = double.MaxValue;
        for (var edge = 0; edge < _points.Length; edge++)
        {
            var a = _points[edge];
            var ab = _points[(edge + 1) % _points.Length] - a;
            var t = Math.Max(0, Math.Min(1, (p - a).Dot(ab) / ab.Dot(ab)));
            best = Math.Min(best, (p - (a + ab * t)).Length);
        }
        return best;
    }

    public ConvexPolygon2 Simplified(double minEdge)
    {
        var kept = new List<Point2>(_points.Length);
        foreach (var p in _points)
            if (kept.Count == 0 || (p - kept[kept.Count - 1]).Length >= minEdge) kept.Add(p);
        while (kept.Count > 3 && (kept[0] - kept[kept.Count - 1]).Length < minEdge) kept.RemoveAt(kept.Count - 1);
        return kept.Count >= 3 ? FromLoose(kept) ?? this : this;
    }

    public static ConvexPolygon2? Hull(IEnumerable<Point2> points)
    {
        var sorted = new List<Point2>(points);
        sorted.Sort((a, b) => a.U != b.U ? a.U.CompareTo(b.U) : a.V.CompareTo(b.V));
        if (sorted.Count < 3) return null;
        var hull = new List<Point2>(sorted.Count * 2);
        for (var pass = 0; pass < 2; pass++)
        {
            var start = hull.Count;
            for (var index = 0; index < sorted.Count; index++)
            {
                var p = pass == 0 ? sorted[index] : sorted[sorted.Count - 1 - index];
                while (hull.Count >= start + 2 && (hull[hull.Count - 1] - hull[hull.Count - 2]).Cross(p - hull[hull.Count - 2]) <= 1e-12)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }
            hull.RemoveAt(hull.Count - 1);
        }
        return FromLoose(hull, true);
    }

    // Clipping can leave a vertex a hair outside an edge (rounding): such outlines are rebuilt as their hull.
    private static bool Convex(List<Point2> points)
    {
        for (var edge = 0; edge < points.Count; edge++)
        {
            var a = points[edge];
            var direction = points[(edge + 1) % points.Count] - a;
            var length = direction.Length;
            if (length < 1e-9) return false;
            var outward = new Point2(direction.V / length, -direction.U / length);
            foreach (var p in points)
                if ((p - a).Dot(outward) > 1e-9) return false;
        }
        return true;
    }

    private static ConvexPolygon2? FromLoose(List<Point2> polygon, bool hull = false)
    {
        var cleaned = new List<Point2>(polygon.Count);
        foreach (var p in polygon)
            if (cleaned.Count == 0 || (p - cleaned[cleaned.Count - 1]).Length > 1e-7) cleaned.Add(p);
        while (cleaned.Count > 1 && (cleaned[0] - cleaned[cleaned.Count - 1]).Length <= 1e-7) cleaned.RemoveAt(cleaned.Count - 1);
        // Drop collinear points so every edge is a real edge.
        for (var index = 0; cleaned.Count >= 3 && index < cleaned.Count;)
        {
            var prev = cleaned[(index + cleaned.Count - 1) % cleaned.Count];
            var next = cleaned[(index + 1) % cleaned.Count];
            if (Math.Abs((cleaned[index] - prev).Cross(next - prev)) <= 1e-10) cleaned.RemoveAt(index);
            else index++;
        }
        if (cleaned.Count < 3 || SignedArea(cleaned) <= 1e-8) return null;
        if (!Convex(cleaned)) return hull ? null : Hull(cleaned);
        return new ConvexPolygon2(cleaned);
    }

    private static double SignedArea(IReadOnlyList<Point2> points)
    {
        var area = 0.0;
        for (var index = 0; index < points.Count; index++) area += points[index].Cross(points[(index + 1) % points.Count]);
        return area / 2;
    }
}
