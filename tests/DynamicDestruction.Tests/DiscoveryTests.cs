using DynamicDestruction.Pure.Assets;
using DynamicDestruction.Pure.Discovery;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using System.Threading;
using static DynamicDestruction.Tests.TestKit;

namespace DynamicDestruction.Tests;

internal static class DiscoveryTests
{
    public static void Run()
    {
        Rectangles();
        Building(0);
        Building(30);
        Composite();
        Inclined();
        SharedShells();
        PierBetweenWindows();
        ThinFence();
        Index();
    }

    private static void Index()
    {
        var index = new WallIndex(8.0);
        var random = new Random(3);
        var boxes = new List<(Vec3, Vec3)>();
        for (var n = 0; n < 400; n++)
        {
            var min = new Vec3(random.NextDouble() * 200 - 100, random.NextDouble() * 20, random.NextDouble() * 200 - 100);
            var max = min + new Vec3(random.NextDouble() * 12, random.NextDouble() * 4, random.NextDouble() * 0.6);
            boxes.Add((min, max));
            index.Add(min, max);
        }
        // Grown, shrunk or moved away, as a contact patch that takes the host's outline.
        for (var id = 0; id < boxes.Count; id += 7)
        {
            var min = boxes[id].Item1 + new Vec3(random.NextDouble() * 20 - 10, 0, random.NextDouble() * 20 - 10);
            boxes[id] = (min, min + new Vec3(random.NextDouble() * 12, random.NextDouble() * 4, random.NextDouble() * 0.6));
            index.Move(id, boxes[id].Item1, boxes[id].Item2);
        }
        var found = new List<int>();
        var exact = true;
        for (var q = 0; q < 300; q++)
        {
            var point = new Vec3(random.NextDouble() * 220 - 110, random.NextDouble() * 24 - 2, random.NextDouble() * 220 - 110);
            var radius = random.NextDouble() * 10;
            index.Query(point, radius, found);
            var expected = new List<int>();
            for (var id = 0; id < boxes.Count; id++)
            {
                var (min, max) = boxes[id];
                var dx = Math.Max(0, Math.Max(min.X - point.X, point.X - max.X));
                var dy = Math.Max(0, Math.Max(min.Y - point.Y, point.Y - max.Y));
                var dz = Math.Max(0, Math.Max(min.Z - point.Z, point.Z - max.Z));
                if (Math.Sqrt(dx * dx + dy * dy + dz * dz) <= radius) expected.Add(id);
            }
            exact &= expected.SequenceEqual(found);
        }
        Check(exact, "wall index: queries equal brute force over 400 boxes");
    }

    // Room A's shell bounds both the partition (with B) and the floor (with C above): a hole in each is one
    // rebuild of shared meshes and both must stay open (cutting per wall would let the second swap drop the first).
    private static void SharedShells()
    {
        Vec3 Same(double x, double y, double z) => new Vec3(x, y, z);
        var meshes = new List<SurfaceMesh>
        {
            Room("A", 0, 4, 0, 3, 0, 5, Same, null),
            Room("B", 4.2, 8, 0, 3, 0, 5, Same, null),
            Room("C", 0, 4, 3.3, 6.3, 0, 5, Same, null),
        };
        var found = SlabDiscovery.Find(meshes);
        var wall = found.Find(slab => slab.Kind == SlabKind.Wall);
        var floor = found.Find(slab => slab.Kind == SlabKind.Floor);
        if (wall == null || floor == null)
        {
            Check(false, "shared shells: partition and floor discovered");
            return;
        }
        var definitions = new[] { SlabDefinitions.ToDefinition(wall, "test"), SlabDefinitions.ToDefinition(floor, "test") };
        var parts = new List<SurgeryPart>();
        foreach (var mesh in meshes)
            parts.Add(new SurgeryPart(mesh.ShellPath + "_COLLIDER", PartRole.MovementCollider, 0, GeometryTests.FromTriangles(mesh.Triangles, mesh.ShellPath), Affine.Identity));
        Irregular(definitions[0], parts);
        var shellOf = new List<int[]>();
        foreach (var mesh in meshes)
            shellOf.Add(definitions.Select(definition => definition.Shells.FindIndex(shell => shell.Path == mesh.ShellPath)).ToArray());
        Check(shellOf[0].All(index => index >= 0), "shared shells: room A belongs to both the partition and the floor");
        var jobs = definitions.Select(definition => new SurfaceJob(definition, new[] { definition.DevOpeningPolygon() })).ToArray();
        var outputs = WallSurgery.RunShared(jobs, parts, shellOf, CancellationToken.None);
        foreach (var definition in definitions)
        {
            var frame = definition.Frame();
            var centre = WallState.Centre(definition.DevOpeningPolygon());
            var before = parts.Select(part => (part.Source, part.LocalToWorld)).ToList();
            var after = outputs.Select(output => (output.Cut.Mesh, output.Part.LocalToWorld)).ToList();
            Check(Blocked(before, frame, definition.Thickness, centre) && !Blocked(after, frame, definition.Thickness, centre),
                "shared shells: " + definition.WallId + " open after one shared rebuild");
        }
        Check(outputs[0].RimTriangles > 0 && outputs[1].RimTriangles > 0 && outputs[2].RimTriangles > 0, "shared shells: rims from both walls on room A, one each on B and C");
        var single = WallSurgery.Run(definitions[0], parts, new[] { definitions[0].DevOpeningPolygon() });
        var identical = true;
        var viaShared = WallSurgery.RunShared(new[] { jobs[0] }, parts, parts.Select(part => new[] { part.ShellIndex }).ToList(), CancellationToken.None);
        for (var index = 0; index < parts.Count; index++) identical &= single[index].Cut.Mesh.TriangleCount == viaShared[index].Cut.Mesh.TriangleCount;
        Check(identical, "shared shells: one job is the single-wall surgery");
    }

    private static void Rectangles()
    {
        var cells = new HashSet<long>();
        for (var i = 0; i < 10; i++)
            for (var j = 0; j < 4; j++)
                if (!(i >= 4 && i <= 5 && j <= 2)) cells.Add(RectangleCover.Key(i, j)); // a door 2 x 3 cells
        var largest = RectangleCover.Largest(cells, 1, 1);
        Check(largest == (0, 0, 3, 3) || largest == (6, 0, 9, 3), $"rectangles: largest beside the door ({largest})");
        Check(RectangleCover.Largest(cells, 1, 4)?.ToString() == largest?.ToString(), "rectangles: height constraint met by full-height pieces");
        Check(RectangleCover.Largest(cells, 11, 1) == null, "rectangles: none wider than the set");
        Check(RectangleCover.Largest(new HashSet<long> { RectangleCover.Key(-3, -7) }, 1, 1) == (-3, -7, -3, -7), "rectangles: negative cell coordinates");
    }

    // Room A x 0..4, room B x 4.2..8 (partition 0.2 m), z 0..5, y 0..3; room C above A from y 3.3 (floor 0.3 m).
    // Each room is its own shell of inward-looking faces; B's partition face has a door.
    private static void Building(double degrees)
    {
        var turn = degrees * Math.PI / 180;
        Vec3 R(double x, double y, double z) => new Vec3(x * Math.Cos(turn) + z * Math.Sin(turn), y, -x * Math.Sin(turn) + z * Math.Cos(turn));
        var meshes = new List<SurfaceMesh>
        {
            Room("A", 0, 4, 0, 3, 0, 5, R, null),
            Room("B", 4.2, 8, 0, 3, 0, 5, R, (2.0, 3.0)),
            Room("C", 0, 4, 3.3, 6.3, 0, 5, R, null),
        };
        var found = SlabDiscovery.Find(meshes);
        var walls = found.FindAll(slab => slab.Kind == SlabKind.Wall);
        var floors = found.FindAll(slab => slab.Kind == SlabKind.Floor);
        var tag = "discovery (" + degrees + " deg): ";
        Check(walls.Count >= 2 && walls.TrueForAll(slab => Near(slab.Thickness, 0.2, 0.005)), tag + $"the partition, split around the door ({walls.Count} panels, 0.2 m)");
        Check(floors.Count == 1 && Near(floors[0].Thickness, 0.3, 0.005) && Near(floors[0].Area, 3.8 * 4.8, 0.3), tag + $"the floor between A and C ({floors.Count}, {(floors.Count > 0 ? floors[0].Area : 0):0.0} m2)");
        var doorCentre = R(4.1, 1.0, 2.5);
        var doorFree = walls.TrueForAll(slab => !slab.Region.Contains(slab.Frame.Project(doorCentre)));
        Check(doorFree, tag + "no panel covers the doorway");
        var total = 0.0;
        foreach (var wall in walls) total += wall.Area;
        Check(total > 8 && total <= 15 - 2, tag + $"panels cover most of the partition ({total:0.0} m2 of 13)");
        Check(walls.TrueForAll(slab => slab.ShellPaths.Count == 2 && slab.FrontShells.Count == 1 && slab.BackShells.Count == 1), tag + "partition panels bounded by both rooms' shells");
        var definition = SlabDefinitions.ToDefinition(walls[0], "test");
        definition.Validate();
        var frame = definition.Frame();
        var probe = walls[0].Frame.World(WallState.Centre(walls[0].Region), 0.1);
        Check(Near(frame.Depth(probe), 0.1, 1e-4) && definition.Shells.Count == 2 && definition.Shells.TrueForAll(shell => shell.Rims.Count == 1),
            tag + "definition: same frame, rims split between the two shells");
        Check(SlabDefinitions.Id(walls[0], "test") == SlabDefinitions.Id(SlabDiscovery.Find(meshes).FindAll(s => s.Kind == SlabKind.Wall)[0], "test"), tag + "ids stable across runs");

        // An exterior skin outside room A's west wall: a slab, but its outer side is open sky.
        var withSkin = new List<SurfaceMesh>(meshes) { new SurfaceMesh("skin", Quad(new Vec3(-0.3, 0, 0), new Vec3(0, 0, 5), new Vec3(0, 3, 0), new Vec3(-1, 0, 0)).Select(p => R(p.X, p.Y, p.Z)).ToList()) };
        var all = SlabDiscovery.Find(withSkin);
        var enclosure = Enclosure.Build(withSkin);
        var exterior = all.FindAll(slab => slab.ShellPaths.Contains("skin"));
        var empty = Enclosure.Build(Array.Empty<SurfaceMesh>());
        Check(exterior.Count > 0 && exterior.TrueForAll(s => !empty.Breakable(s, _ => false)
            && empty.Breakable(s, _ => true)), tag + "terrain permits outside walls but holes in terrain do not");
        Check(exterior.Count > 0 && exterior.TrueForAll(slab => !enclosure.Interior(slab)), tag + "an exterior wall (sky on one side) is not interior");
        Check(all.FindAll(slab => !slab.ShellPaths.Contains("skin")).TrueForAll(slab => enclosure.Interior(slab)), tag + "partition and floor are interior");
    }

    private static void Irregular(WallDefinition source, List<SurgeryPart> movement)
    {
        var frame = source.Frame();
        var (min, max) = source.CoreRegionPolygon().Bounds();
        var mid = WallState.Centre(source.CoreRegionPolygon());
        WallFitResult Survey(double depth)
        {
            var corner = frame.World(new Point2(mid.U - 0.55, min.V), depth);
            var skin = Quad(corner, frame.U * 1.1 + frame.Normal * 0.16, frame.V * (max.V - min.V), frame.Normal);
            var parts = new List<SurgeryPart>(movement)
            {
                new SurgeryPart("inclined", PartRole.Visual, 0, GeometryTests.FromTriangles(skin, "skin"), Affine.Identity)
            };
            return WallFit.Run(source, parts, parts.Select(part => part.Id).ToList());
        }
        var slant = Survey(0);
        Check(slant.Ok && slant.Definition.VolumeCut && slant.Selected[slant.Selected.Length - 1],
            "irregular: slanted visual matches a solid movement proxy");
        Check(!Survey(1.5).Ok, "irregular: unrelated skin beyond the proxy does not make a blocker breakable");
    }

    private static void Inclined()
    {
        foreach (var degrees in new[] { 5, 30, 65 })
        {
            var radians = degrees * Math.PI / 180;
            var n = new Vec3(0, Math.Cos(radians), Math.Sin(radians));
            var u = new Vec3(4, 0, 0);
            var v = n.Cross(u);
            var surface = new SurfaceMesh("ramp", Join(Quad(default, u, v, -n), Quad(n * 0.15, u, v, n)));
            var found = SlabDiscovery.Find(new[] { surface }, DiscoveryOptions.Raid());
            Check(found.Count == 1 && found[0].Frame.Normal.Dot(n) > 0.99999 &&
                Near(found[0].Thickness, 0.15, 0.001), "inclined paired faces " + degrees);
            if (found.Count == 1) SlabDefinitions.ToDefinition(found[0], "ramp").Validate();
        }
    }

    private static void Composite()
    {
        var meshes = new List<SurfaceMesh>
        {
            new SurfaceMesh("front", Quad(new Vec3(0, 0, 0), new Vec3(0, 0, 4), new Vec3(0, 3, 0), new Vec3(-1, 0, 0))),
            new SurfaceMesh("middle", Quad(new Vec3(0.301, 0, 0), new Vec3(0, 0, 4), new Vec3(0, 3, 0), new Vec3(1, 0, 0))),
            new SurfaceMesh("back", Join(Quad(new Vec3(0.300, 0, 0), new Vec3(0, 0, 4), new Vec3(0, 3, 0), new Vec3(-1, 0, 0)),
                Quad(new Vec3(0.538, 0, 0), new Vec3(0, 0, 4), new Vec3(0, 3, 0), new Vec3(1, 0, 0)))),
        };
        var found = SlabDiscovery.Find(meshes);
        Check(found.Count == 1 && Near(found[0].Thickness, 0.538, 0.002) && found[0].Split.HasValue && Near(found[0].Split!.Value, 0.3005, 0.002),
            $"discovery: shells with internal faces join into one slab ({found.Count}, {(found.Count > 0 ? found[0].Thickness : 0):0.000} m)");
        var definition = SlabDefinitions.ToDefinition(found[0], "test");
        var rims = string.Join(" ", definition.Shells.Select(shell => shell.Path + ":" + string.Join(",", shell.Rims.Select(r => r[0].ToString("0.00") + "-" + r[1].ToString("0.00")))));
        Check(rims == "back:0.30-0.54 front:0.00-0.30 middle:", $"discovery: rims per shell like the measured hall wall ({rims})");
        var single = SlabDiscovery.Find(new List<SurfaceMesh> { new SurfaceMesh("one", Quad(new Vec3(0, 0, 0), new Vec3(0, 0, 4), new Vec3(0, 3, 0), new Vec3(-1, 0, 0))) });
        Check(single.Count == 0, "discovery: a lone face (exterior wall, nothing behind) is no slab");
    }

    // Fence panels in the owner's Factory raid of 2026-12-25 counted as their own door leaf: the frame protection held the
    // piece cut out by the torch and kept charges from opening them.
    private static void ThinFence()
    {
        var up = new Vec3(0, 2.2, 0);
        var along = new Vec3(0, 0, 2.2);
        var fence = new SurfaceMesh("fence", Join(Quad(new Vec3(0, 0, 0), along, up, new Vec3(-1, 0, 0)), Quad(new Vec3(0.054, 0, 0), along, up, new Vec3(1, 0, 0))));
        var panel = SlabDefinitions.ToDefinition(SlabDiscovery.Find(new[] { fence }, DiscoveryOptions.Raid()).Single(), "test");
        WallMaterials.Apply(panel, WallMaterials.Plaster);
        var middle = panel.Frame().Project(new Vec3(0, 1.1, 1.1));
        var torch = new WallState(panel);
        for (var i = 0; i <= 40; i++)
            torch.Apply(new WallImpact(middle + new Point2(Math.Sin(i * Math.PI / 20) * 0.4, Math.Cos(i * Math.PI / 20) * 0.4), 0, i + 1,
                i == 0 ? ImpactSource.Torch : ImpactSource.Trace, 0.075));
        var charge = new WallState(panel);
        charge.Apply(new WallImpact(middle, 0, 1, ImpactSource.Charge, 2.4));
        Check(torch.IsOpenAt(middle) && torch.Released.Count > 0, "discovery: a piece cut out of a fence falls out");
        Check(charge.IsOpenAt(middle), "discovery: a charge opens a fence");
    }

    // The brick pillar between two windows that no rocket opened in the owner's Factory raid of 2026-12-25: 0.8 m of wall
    // between the windows, its two faces in different colliders.
    private static void PierBetweenWindows()
    {
        List<Vec3> Side(double x, double facing)
        {
            var face = new List<Vec3>();
            void Add(double z0, double z1, double y0, double y1) => face.AddRange(Quad(new Vec3(x, y0, z0), new Vec3(0, 0, z1 - z0), new Vec3(0, y1 - y0, 0), new Vec3(facing, 0, 0)));
            Add(0, 8, 0, 1.6);
            Add(0, 8, 2.6, 4.2);
            Add(0, 2, 1.6, 2.6);
            Add(3.6, 4.4, 1.6, 2.6);
            Add(6, 8, 1.6, 2.6);
            return face;
        }
        var found = SlabDiscovery.Find(new List<SurfaceMesh> { new("outside", Side(0, -1)), new("inside", Side(0.28, 1)) }, DiscoveryOptions.Raid());
        var pier = found.FindAll(s => s.Core.Contains(s.Frame.Project(new Vec3(0, 2.1, 4))));
        Check(pier.Count == 1 && pier[0].Edges[0] == PanelEdge.Open && pier[0].Edges[1] == PanelEdge.Open, $"discovery: a pier between two windows breaks ({pier.Count} of {found.Count})");
    }

    private static SurfaceMesh Room(string name, double x0, double x1, double y0, double y1, double z0, double z1, Func<double, double, double, Vec3> place, (double Z0, double Z1)? doorOnWest)
    {
        var triangles = new List<Vec3>();
        void Face(Vec3 corner, Vec3 a, Vec3 b, Vec3 inward) => triangles.AddRange(Quad(corner, a, b, inward));
        var dx = x1 - x0;
        var dy = y1 - y0;
        var dz = z1 - z0;
        Face(new Vec3(x0, y0, z0), new Vec3(0, 0, dz), new Vec3(dx, 0, 0), new Vec3(0, 1, 0)); // floor, looks up
        Face(new Vec3(x0, y1, z0), new Vec3(0, 0, dz), new Vec3(dx, 0, 0), new Vec3(0, -1, 0)); // ceiling
        Face(new Vec3(x1, y0, z0), new Vec3(0, 0, dz), new Vec3(0, dy, 0), new Vec3(-1, 0, 0)); // east wall
        Face(new Vec3(x0, y0, z0), new Vec3(dx, 0, 0), new Vec3(0, dy, 0), new Vec3(0, 0, 1)); // south
        Face(new Vec3(x0, y0, z1), new Vec3(dx, 0, 0), new Vec3(0, dy, 0), new Vec3(0, 0, -1)); // north
        if (doorOnWest is { } door)
        {
            Face(new Vec3(x0, y0, z0), new Vec3(0, 0, door.Z0 - z0), new Vec3(0, dy, 0), new Vec3(1, 0, 0));
            Face(new Vec3(x0, y0, door.Z1), new Vec3(0, 0, z1 - door.Z1), new Vec3(0, dy, 0), new Vec3(1, 0, 0));
            Face(new Vec3(x0, y0 + 2.1, door.Z0), new Vec3(0, 0, door.Z1 - door.Z0), new Vec3(0, dy - 2.1, 0), new Vec3(1, 0, 0));
        }
        else Face(new Vec3(x0, y0, z0), new Vec3(0, 0, dz), new Vec3(0, dy, 0), new Vec3(1, 0, 0));
        var placed = new List<Vec3>(triangles.Count);
        foreach (var p in triangles) placed.Add(place(p.X, p.Y, p.Z));
        return new SurfaceMesh(name, placed);
    }

    // Two triangles over corner + a, b with the front face (Unity: (b-a)x(c-a)) looking along facing.
    public static List<Vec3> Quad(Vec3 corner, Vec3 a, Vec3 b, Vec3 facing)
    {
        var p0 = corner;
        var p1 = corner + a;
        var p2 = corner + a + b;
        var p3 = corner + b;
        return a.Cross(b).Dot(facing) > 0
            ? new List<Vec3> { p0, p1, p2, p0, p2, p3 }
            : new List<Vec3> { p0, p2, p1, p0, p3, p2 };
    }

    private static List<Vec3> Join(List<Vec3> a, List<Vec3> b)
    {
        var result = new List<Vec3>(a);
        result.AddRange(b);
        return result;
    }
}
