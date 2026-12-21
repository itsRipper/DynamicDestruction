using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Discovery;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Walls;

// Whole tokens only, so e.g. "structural", "carpet" and "busstop" remain ordinary surfaces.
public static class SurfacePolicy
{
    private static readonly string[] Vehicles =
    {
        "vehicle", "vehicles", "truck", "trucks", "lorry", "car", "cars", "automobile",
        "sedan", "suv", "van", "minivan", "minibus", "bus", "buses", "trolleybus",
        "ambulance", "forklift", "tractor", "bulldozer", "excavator", "pickup",
        "ural", "kamaz", "kraz", "maz", "zil", "gaz", "gazel", "gazelle", "uaz",
        "vaz", "lada", "paz", "liaz", "kavz", "btr", "bmp", "brdm", "t72", "t80",
        "hummer", "humvee", "jeep", "landcruiser", "toyota", "mercedes", "bmw",
        "volga", "moskvich", "niva", "hatchback", "apc", "tankertruck"
    };

    public static bool Vehicle(string name)
    {
        // Factory workshop fluid bottles and parking structures are props.
        if (name.IndexOf("car_liquid_", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("car_park", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("bus_stop", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            name = name.ToLowerInvariant().Replace("car_liquid_", "liquid_")
                .Replace("car_park", "parking").Replace("bus_stop", "stop");
        }
        for (var i = 0; i < name.Length;)
        {
            if (!char.IsLetter(name[i])) { i++; continue; }
            var start = i++;
            while (i < name.Length && char.IsLetterOrDigit(name[i])) i++;
            foreach (var token in Vehicles)
            {
                if (i - start < token.Length || i - start > token.Length && !char.IsDigit(name[start + token.Length])) continue;
                if (string.Compare(name, start, token, 0, token.Length, StringComparison.OrdinalIgnoreCase) == 0) return true;
            }
        }
        return false;
    }

    // Only building parts break: shells spanning a building, or flat panels such as walls,
    // fences, boards and door leaves. Compact objects (crates, racks, cabinets, cisterns,
    // containers) stay whole. Geometric because scene groups mix floors and fences with props.
    public const double BuildingSize = 8;

    public static Dictionary<string, List<Vec3>> CompactShells(IReadOnlyList<SurfaceMesh> meshes)
    {
        var bounds = new Dictionary<string, (Vec3 Min, Vec3 Max)>();
        foreach (var mesh in meshes)
        {
            if (mesh.Triangles.Count == 0) continue;
            var (min, max) = bounds.TryGetValue(mesh.ShellPath, out var known) ? known : (mesh.Triangles[0], mesh.Triangles[0]);
            foreach (var p in mesh.Triangles)
            {
                min = new Vec3(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y), Math.Min(min.Z, p.Z));
                max = new Vec3(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y), Math.Max(max.Z, p.Z));
            }
            bounds[mesh.ShellPath] = (min, max);
        }
        var compact = new Dictionary<string, List<Vec3>>();
        foreach (var mesh in meshes)
        {
            if (!bounds.TryGetValue(mesh.ShellPath, out var box) || !Compact(box.Max - box.Min)) continue;
            if (!compact.TryGetValue(mesh.ShellPath, out var points)) compact[mesh.ShellPath] = points = new List<Vec3>();
            points.AddRange(mesh.Triangles);
        }
        return compact;
    }

    public static bool Compact(Vec3 size) => Math.Max(size.X, Math.Max(size.Y, size.Z)) < BuildingSize;

    // A compact object breaks only where it is a flat panel: at most 35 cm deep over the footprint, with three
    // quarters of its surface inside the slab. Racks, cabinets, crates and containers fail this; fences, boards,
    // ceiling panels and door leaves pass.
    public static bool FlatPanel(IReadOnlyList<Vec3> triangles, WallFrame frame, double thickness, ConvexPolygon2 footprint)
    {
        double inside = 0, over = 0, nearest = double.MaxValue, farthest = double.MinValue;
        for (var i = 0; i + 2 < triangles.Count; i += 3)
        {
            var a = triangles[i];
            var b = triangles[i + 1];
            var c = triangles[i + 2];
            var centre = (a + b + c) * (1.0 / 3);
            if (!footprint.Contains(frame.Project(centre), 0.25)) continue;
            var area = (b - a).Cross(c - a).Length;
            var depth = frame.Depth(centre);
            over += area;
            if (depth > -0.1 && depth < thickness + 0.1) inside += area;
            double da = frame.Depth(a), db = frame.Depth(b), dc = frame.Depth(c);
            nearest = Math.Min(nearest, Math.Min(da, Math.Min(db, dc)));
            farthest = Math.Max(farthest, Math.Max(da, Math.Max(db, dc)));
        }
        return over > 0 && Math.Min(thickness, farthest - nearest) <= 0.35 && inside >= 0.75 * over;
    }

    // Compact concrete and brick are building modules (shafts, basement rooms); compact metal,
    // wood and fabric objects are furniture (containers, racks, crates, tents).
    public static bool Masonry(WallMaterial material) => material == WallMaterials.Concrete || material == WallMaterials.Brick;

    // A face of the panel comes only from compact objects that are neither masonry nor flat there: furniture.
    public static bool FurniturePanel(SlabCandidate slab, Dictionary<string, List<Vec3>> compact, HashSet<string> masonry) =>
        Furniture(slab, slab.FrontShells, compact, masonry) || Furniture(slab, slab.BackShells, compact, masonry);

    private static bool Furniture(SlabCandidate slab, List<string> shells, Dictionary<string, List<Vec3>> compact, HashSet<string> masonry)
    {
        if (shells.Count == 0) return false;
        foreach (var shell in shells)
            if (masonry.Contains(shell) || !compact.TryGetValue(shell, out var points) ||
                FlatPanel(points, slab.Frame, slab.Thickness, slab.Region)) return false;
        return true;
    }

    public static bool VehiclePanel(SlabCandidate slab, HashSet<string> protectedShells) =>
        slab.FrontShells.Count > 0 && slab.BackShells.Count > 0 &&
        slab.FrontShells.TrueForAll(protectedShells.Contains) && slab.BackShells.TrueForAll(protectedShells.Contains);

    // These closed room volumes are drawn by the lighting system. Cutting
    // a silhouette into them changes shading outside the physical breach.
    public static bool LightingVolume(string name) =>
        name.IndexOf("_stencil_", StringComparison.OrdinalIgnoreCase) >= 0 ||
        name.EndsWith("_stencil", StringComparison.OrdinalIgnoreCase);
}
