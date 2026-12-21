using DynamicDestruction.Pure.Discovery;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Structure;
using DynamicDestruction.Pure.Walls;
using static DynamicDestruction.Tests.TestKit;

namespace DynamicDestruction.Tests;

internal static class StructureTests
{
    public static void Run()
    {
        var definitions = Tower();
        var all = definitions.Select(_ => true).ToList();
        var graph = StructureGraph.Build(definitions, all);
        var elements = graph.Elements;
        var groundWalls = elements.Where(e => !e.IsFloor && e.Bottom < 1).Select(e => e.Id).ToList();
        var upperWalls = elements.Where(e => !e.IsFloor && e.Bottom > 3).Select(e => e.Id).ToList();
        var floor = elements.Where(e => e.IsFloor && Math.Abs(e.Bottom - 3.0) < 0.2).Select(e => e.Id).ToList();
        var roof = elements.Where(e => e.IsFloor && Math.Abs(e.Bottom - 6.3) < 0.2).Select(e => e.Id).ToList();
        Check(groundWalls.Count == 4 && upperWalls.Count == 4 && floor.Count == 1 && roof.Count == 1,
            $"structure: test tower discovered as 4 + 4 walls, a floor and a roof ({groundWalls.Count}, {upperWalls.Count}, {floor.Count}, {roof.Count}; {elements.Count} elements)");
        if (groundWalls.Count != 4 || upperWalls.Count != 4 || floor.Count != 1 || roof.Count != 1)
        {
            foreach (var e in elements)
                Info($"  element {e.Id} {e.Definition.WallId} floor={e.IsFloor} y {e.Bottom:0.00}..{e.Top:0.00} x {e.XMin:0.00}..{e.XMax:0.00} z {e.ZMin:0.00}..{e.ZMax:0.00} t={e.Definition.Thickness:0.000}");
            return;
        }

        Check(graph.Supported(floor[0], _ => false) == 1 && groundWalls.All(id => elements[id].Dependents.Contains(floor[0])),
            "structure: the floor rests on all four ground walls");
        Check(upperWalls.All(id => groundWalls.Any(g => elements[g].Dependents.Contains(id)) && elements[floor[0]].Dependents.Contains(id)),
            "structure: upper walls stand on the floor and on the ground walls below them");
        Check(groundWalls.All(id => graph.Supported(id, _ => false) == 1 && elements[id].Samples.All(sample => sample.Anchored)),
            "structure: ground walls stand on unknown ground (anchored)");

        var none = new HashSet<int>();
        Check(graph.Evaluate(_ => 1.0, none).Count == 0, "structure: an intact building stands");

        var one = graph.Evaluate(id => id == groundWalls[0] ? 0.2 : 1.0, none);
        Check(one.Count == 1 && one[0].Element == groundWalls[0] && one[0].Wave == 0 && one[0].Reason == "integrity",
            $"structure: a wall that lost most of itself falls, nothing else ({one.Count} steps)");
        Check(graph.Evaluate(id => id == groundWalls[0] ? 0.6 : 1.0, none).Count == 0, "structure: a wall with holes but 60% standing stays");

        var three = graph.Evaluate(id => groundWalls.Take(3).Contains(id) ? 0.0 : 1.0, none);
        var standingGround = groundWalls[3];
        int Wave(int id) => three.FirstOrDefault(step => step.Element == id).Wave;
        bool Fell(int id) => three.Any(step => step.Element == id);
        Check(Fell(floor[0]) && Wave(floor[0]) == 1, "structure: the floor falls when three of its four supports are gone (wave 1)");
        var upperOnStanding = upperWalls.Where(id => elements[standingGround].Dependents.Contains(id)).ToList();
        Check(upperOnStanding.Count == 1 && !Fell(upperOnStanding[0]), "structure: the upper wall above the standing ground wall stays");
        Check(upperWalls.Except(upperOnStanding).All(id => Fell(id) && Wave(id) == 2), "structure: the other upper walls lose floor and wall below (wave 2)");
        Check(Fell(roof[0]) && Wave(roof[0]) == 3, "structure: the roof follows when three of its walls are gone (wave 3)");

        var four = graph.Evaluate(id => groundWalls.Contains(id) ? 0.0 : 1.0, none);
        Check(four.Count == elements.Count && four.Max(step => step.Wave) == 3, $"structure: complete collapse once every support is gone ({four.Count} of {elements.Count})");

        var fallen = new HashSet<int>(groundWalls.Take(3));
        var later = graph.Evaluate(_ => 1.0, fallen);
        Check(later.Any(step => step.Element == floor[0]) && later.All(step => !fallen.Contains(step.Element)), "structure: collapse continues from earlier failures");

        var anchored = StructureGraph.Build(definitions, definitions.Select((_, id) => !groundWalls.Contains(id)).ToList());
        Check(anchored.Evaluate(id => groundWalls.Contains(id) ? 0.0 : 1.0, none).Count == 0, "structure: indestructible anchors never fall and hold the building");

        Check(graph.Evaluate(id => id == floor[0] ? 0.1 : 1.0, none).Any(step => step.Element == floor[0] && step.Wave == 0), "structure: a floor blown mostly away falls");
        var again = graph.Evaluate(id => groundWalls.Take(3).Contains(id) ? 0.0 : 1.0, none);
        Check(again.Select(step => (step.Element, step.Wave)).SequenceEqual(three.Select(step => (step.Element, step.Wave))), "structure: deterministic");
    }

    internal static List<WallDefinition> Tower()
    {
        var meshes = new List<SurfaceMesh>
        {
            new SurfaceMesh("ground", Box(0, 6, 0, 3, 0, 6, true, true)),
            new SurfaceMesh("groundSkin", Box(-0.3, 6.3, 0, 3, -0.3, 6.3, false, false)),
            new SurfaceMesh("upper", Box(0, 6, 3.3, 6.3, 0, 6, true, true)),
            new SurfaceMesh("upperSkin", Box(-0.3, 6.3, 3.3, 6.3, -0.3, 6.3, false, false)),
            new SurfaceMesh("roof", DiscoveryTests.Quad(new Vec3(-0.3, 6.6, -0.3), new Vec3(0, 0, 6.6), new Vec3(6.6, 0, 0), new Vec3(0, 1, 0))),
        };
        return SlabDiscovery.Find(meshes).Select(slab => SlabDefinitions.ToDefinition(slab, "tower")).ToList();
    }

    private static List<Vec3> Box(double x0, double x1, double y0, double y1, double z0, double z1, bool inward, bool caps)
    {
        var s = inward ? 1 : -1;
        var dx = x1 - x0;
        var dy = y1 - y0;
        var dz = z1 - z0;
        var faces = new List<Vec3>();
        faces.AddRange(DiscoveryTests.Quad(new Vec3(x0, y0, z0), new Vec3(0, 0, dz), new Vec3(0, dy, 0), new Vec3(s, 0, 0)));
        faces.AddRange(DiscoveryTests.Quad(new Vec3(x1, y0, z0), new Vec3(0, 0, dz), new Vec3(0, dy, 0), new Vec3(-s, 0, 0)));
        faces.AddRange(DiscoveryTests.Quad(new Vec3(x0, y0, z0), new Vec3(dx, 0, 0), new Vec3(0, dy, 0), new Vec3(0, 0, s)));
        faces.AddRange(DiscoveryTests.Quad(new Vec3(x0, y0, z1), new Vec3(dx, 0, 0), new Vec3(0, dy, 0), new Vec3(0, 0, -s)));
        if (caps)
        {
            faces.AddRange(DiscoveryTests.Quad(new Vec3(x0, y0, z0), new Vec3(0, 0, dz), new Vec3(dx, 0, 0), new Vec3(0, s, 0)));
            faces.AddRange(DiscoveryTests.Quad(new Vec3(x0, y1, z0), new Vec3(0, 0, dz), new Vec3(dx, 0, 0), new Vec3(0, -s, 0)));
        }
        return faces;
    }
}
