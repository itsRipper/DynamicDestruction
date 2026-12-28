using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Debris;

// Vertices of debris and broken edges. Not built with Unity's vectors: on IL2CPP each of their operators is a native
// call that allocates, and these run tens of thousands of times when a wall breaks.
public sealed class ShapeMesh
{
    private const double BarRadius = 0.007;
    private const int BarSides = 5;

    public List<Vec3> Positions { get; } = new();
    public List<Vec3> Normals { get; } = new();
    public List<Point2> Uvs { get; } = new();
    // RGBA from 0 to 1 per vertex; empty: none.
    public List<(float R, float G, float B, float A)> Colours { get; } = new();
    public List<int> Triangles { get; } = new();

    private void Add(Vec3 position, Vec3 normal, Point2 uv)
    {
        Positions.Add(position);
        Normals.Add(normal);
        Uvs.Add(uv);
    }

    private void Triangle(int a, int b, int c)
    {
        Triangles.Add(a);
        Triangles.Add(b);
        Triangles.Add(c);
    }

    // The cell outline extruded through the wall, textured like the wall's surface.
    public static ShapeMesh Slab(SlabPiece piece)
    {
        var mesh = new ShapeMesh();
        var n = piece.Front.Length;
        // Faces: front (looks against the wall normal), back (along it); same ring order.
        for (var index = 0; index < n; index++) mesh.Add(piece.Front[index], -piece.Normal, Uv(piece, index));
        for (var index = 0; index < n; index++) mesh.Add(piece.Back[index], piece.Normal, Uv(piece, index));
        for (var face = 0; face < 2; face++)
            for (var index = 0; index < n; index++) mesh.Colours.Add(Colour(piece, index));
        // Texture density of the wall's surface, to continue it through the slab's sides.
        var perMetre = 1.0;
        if (piece.SkinUv != null)
        {
            double texture = 0, metres = 0;
            for (var index = 0; index < n; index++)
            {
                var next = (index + 1) % n;
                texture += (Uv(piece, next) - Uv(piece, index)).Length;
                metres += (piece.Outline[next] - piece.Outline[index]).Length;
            }
            if (metres > 1e-4 && texture > 1e-6) perMetre = texture / metres;
        }
        // The ring is counter-clockwise in (u, v); whether that faces the front depends on the frame's
        // handedness, so the winding is chosen from the geometry.
        var front = piece.Front;
        var back = piece.Back;
        var ringFacesNormal = (front[1] - front[0]).Cross(front[2] - front[0]).Dot(piece.Normal) > 0;
        for (var index = 1; index + 1 < n; index++)
        {
            if (ringFacesNormal)
            {
                mesh.Triangle(0, index + 1, index);
                mesh.Triangle(n, n + index, n + index + 1);
            }
            else
            {
                mesh.Triangle(0, index, index + 1);
                mesh.Triangle(n, n + index + 1, n + index);
            }
        }
        // Sides: one quad per edge, flat normal, texture along the edge x through the wall.
        var depth = (back[0] - front[0]).Length;
        for (var index = 0; index < n; index++)
        {
            var next = (index + 1) % n;
            var outward = (front[next] - front[index]).Cross(back[index] - front[index]).Normalized();
            if (outward.Dot(front[index] + front[next]) < 0) outward = -outward;
            var u0 = Uv(piece, index);
            var u1 = Uv(piece, next);
            var along = u1 - u0;
            var length = along.Length;
            var across = length < 1e-9 ? new Point2(0, 0) : new Point2(-along.V, along.U) * (depth * perMetre / length);
            var at = mesh.Positions.Count;
            mesh.Add(front[index], outward, u0);
            mesh.Add(front[next], outward, u1);
            mesh.Add(back[next], outward, u1 + across);
            mesh.Add(back[index], outward, u0 + across);
            mesh.Colours.Add(Colour(piece, index));
            mesh.Colours.Add(Colour(piece, next));
            mesh.Colours.Add(Colour(piece, next));
            mesh.Colours.Add(Colour(piece, index));
            if ((front[next] - front[index]).Cross(back[next] - front[index]).Dot(outward) > 0)
            {
                mesh.Triangle(at, at + 1, at + 2);
                mesh.Triangle(at, at + 2, at + 3);
            }
            else
            {
                mesh.Triangle(at, at + 2, at + 1);
                mesh.Triangle(at, at + 3, at + 2);
            }
        }
        return mesh;
    }

    public static ShapeMesh Lumps(List<EdgeChunk> lumps, IReadOnlyList<(Vec3[] Positions, Vec3[] Normals, Point2[] Uvs)> shapes, Vec3 origin)
    {
        var mesh = new ShapeMesh();
        foreach (var lump in lumps)
        {
            var (positions, normals, uvs) = shapes[lump.Shape];
            var turn = Turn(lump.Euler);
            var centre = lump.Centre - origin;
            for (var index = 0; index < positions.Length; index++)
            {
                mesh.Triangles.Add(mesh.Positions.Count);
                // Same texel density as the wall (1 unit = 1 m), offset per lump.
                mesh.Add(centre + turn.Direction(positions[index] * lump.Size), turn.Direction(normals[index]),
                    new Point2(uvs[index].U * lump.Size + centre.X, uvs[index].V * lump.Size + centre.Y));
            }
        }
        return mesh;
    }

    public static ShapeMesh Bars(List<Vec3[]> bars, Vec3 origin)
    {
        var mesh = new ShapeMesh();
        foreach (var bar in bars)
        {
            var along = 0.0;
            for (var index = 0; index < bar.Length; index++)
            {
                var tangent = (bar[Math.Min(index + 1, bar.Length - 1)] - bar[Math.Max(index - 1, 0)]).Normalized();
                var side = tangent.Cross(Math.Abs(tangent.Y) < 0.9 ? new Vec3(0, 1, 0) : new Vec3(1, 0, 0)).Normalized();
                var up = side.Cross(tangent);
                if (index > 0) along += (bar[index] - bar[index - 1]).Length;
                var ring = mesh.Positions.Count;
                for (var s = 0; s <= BarSides; s++)
                {
                    var angle = s * Math.PI * 2 / BarSides;
                    var normal = side * Math.Cos(angle) + up * Math.Sin(angle);
                    mesh.Add(bar[index] - origin + normal * BarRadius, normal, new Point2(along * 4, s / (double)BarSides));
                }
                if (index == 0) continue;
                var previous = ring - (BarSides + 1);
                for (var s = 0; s < BarSides; s++)
                {
                    mesh.Triangle(previous + s, ring + s, previous + s + 1);
                    mesh.Triangle(previous + s + 1, ring + s, ring + s + 1);
                }
            }
        }
        return mesh;
    }

    // Quaternion.Euler: about z, then x, then y.
    public static Affine Turn(Vec3 euler)
    {
        const double radians = Math.PI / 180;
        double sx = Math.Sin(euler.X * radians), cx = Math.Cos(euler.X * radians);
        double sy = Math.Sin(euler.Y * radians), cy = Math.Cos(euler.Y * radians);
        double sz = Math.Sin(euler.Z * radians), cz = Math.Cos(euler.Z * radians);
        return new Affine(new[]
        {
            cy * cz + sy * sx * sz, sy * sx * cz - cy * sz, sy * cx, 0,
            cx * sz, cx * cz, -sx, 0,
            cy * sx * sz - sy * cz, sy * sz + cy * sx * cz, cy * cx, 0,
        });
    }

    private static Point2 Uv(SlabPiece piece, int index) => piece.SkinUv != null
        ? new Point2(piece.SkinUv[index * 2], piece.SkinUv[index * 2 + 1])
        : piece.Outline[index];

    private static (float, float, float, float) Colour(SlabPiece piece, int index)
    {
        if (piece.SkinColour is not { } c) return (1, 1, 1, 1);
        return (c[index * 4], c[index * 4 + 1], c[index * 4 + 2], c[index * 4 + 3]);
    }
}
