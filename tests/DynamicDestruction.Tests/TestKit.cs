using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Tests;

internal static class TestKit
{
    public static int Failures { get; private set; }
    public static int Checks { get; private set; }

    public static void Check(bool condition, string what)
    {
        Checks++;
        if (condition) return;
        Failures++;
        Console.WriteLine("FAIL " + what);
    }

    public static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return true; }
        return false;
    }

    public static bool Near(double a, double b, double tolerance) => Math.Abs(a - b) <= tolerance;

    public static string? Argument(string[] args, string name)
    {
        for (var index = 0; index + 1 < args.Length; index++)
            if (args[index] == name) return args[index + 1];
        return null;
    }

    // Closed from both faces at the point, within the wall's thickness.
    public static bool Blocked(List<(MeshData Mesh, Affine World)> meshes, WallFrame frame, double thickness, Point2 at)
    {
        var mid = frame.World(at, thickness / 2);
        var reach = thickness / 2 + 0.4;
        var hits = 0;
        foreach (var direction in new[] { frame.Normal, -frame.Normal })
            foreach (var (mesh, world) in meshes)
                if (MeshChecks.Raycast(mesh, world, mid - direction * reach, direction, reach * 2, true, out _)) { hits++; break; }
        return hits == 2;
    }

    public static void Info(string line) => Console.WriteLine("  " + line);
}
