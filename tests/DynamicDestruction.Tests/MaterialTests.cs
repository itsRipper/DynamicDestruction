using System;
using System.Collections.Generic;
using System.Linq;
using DynamicDestruction.Pure.Discovery;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using static DynamicDestruction.Tests.TestKit;

namespace DynamicDestruction.Tests;

internal static class MaterialTests
{
    public static void Run()
    {
        Classification();
        Hardness();
        Fit();
        Boundary();
        OneSidedFaces();
    }

    private static void Classification()
    {
        Check(WallMaterials.FromBallistic("Area_02_inside_wall_A_BALLISTIC_concrete") == WallMaterials.Concrete, "material: _BALLISTIC_concrete is concrete");
        Check(WallMaterials.FromBallistic("MetalThick") == WallMaterials.ThickMetal && WallMaterials.FromBallistic("Ferma_Metal_01_BALLISTIC_metalthick") == WallMaterials.ThickMetal,
            "material: MetalThick (enum and suffix) is thick metal");
        Check(WallMaterials.FromBallistic("MetalThin") == WallMaterials.SheetMetal && WallMaterials.FromBallistic("x_BALLISTIC_Metalthin") == WallMaterials.SheetMetal, "material: thin metal");
        Check(WallMaterials.FromBallistic("WoodThin") == WallMaterials.Wood && WallMaterials.FromBallistic("library_shelf_01_BALLISTIC_woodthin") == WallMaterials.Wood, "material: wood");
        Check(WallMaterials.FromBallistic("Plastic") == WallMaterials.Plaster && WallMaterials.FromBallistic("x_BALLISTIC_cardboard") == WallMaterials.Plaster, "material: plastic, cardboard are soft");
        Check(WallMaterials.FromBallistic("Brick") == WallMaterials.Brick, "material: brick");
        Check(WallMaterials.FromBallistic("Soil") == null && WallMaterials.FromBallistic("Body") == null, "material: soil and bodies name no wall material");
        Check(WallMaterials.FromVisual("Factory_Brick_wall_VP") == WallMaterials.Brick && WallMaterials.FromVisual("Factory_Wall_Painted_Stucco_VP") == WallMaterials.Plaster,
            "material: visual names as a second opinion");
        Check(WallMaterials.Dominant(new[] { (WallMaterials.Brick, 1.0), (WallMaterials.Concrete, 0.6), (WallMaterials.Concrete, 0.6) }) == WallMaterials.Concrete, "material: most area wins");
    }

    private static WallDefinition Wall(double thickness, WallMaterial material)
    {
        var definition = DamageTests.TestWall();
        definition.Thickness = thickness;
        WallMaterials.Apply(definition, material);
        definition.Validate();
        return definition;
    }

    private static int GrenadesToOpen(WallDefinition definition, double distance, double spacing = 0.5, int max = 12)
    {
        var state = new WallState(definition);
        for (var n = 1; n <= max; n++)
        {
            state.Apply(new WallImpact(new Point2(spacing * (n % 3 - 1), 1.2), distance, n, ImpactSource.Damage));
            if (state.HasHoles) return n;
        }
        return int.MaxValue;
    }

    private static void Hardness()
    {
        Check(GrenadesToOpen(Wall(0.15, WallMaterials.Plaster), 2.0) == 1, "hardness: plaster opens to one grenade 2 m away");
        Check(GrenadesToOpen(Wall(0.1, WallMaterials.Wood), 1.0) == 1, "hardness: a wooden wall opens to one grenade");
        Check(GrenadesToOpen(Wall(0.15, WallMaterials.Concrete), 1.0) == 1, "hardness: a 0.15 m concrete partition opens to one grenade 1 m away");
        var thick = GrenadesToOpen(Wall(0.3, WallMaterials.Concrete), 0.3);
        Check(thick == 2, $"hardness: a 0.3 m concrete wall needs two grenades on one spot ({thick})");
        var thicker = GrenadesToOpen(Wall(0.54, WallMaterials.Concrete), 0.3);
        Check(thicker >= 3 && thicker <= 4, $"hardness: a 0.54 m concrete wall needs three or four ({thicker})");
        var metal = GrenadesToOpen(Wall(0.3, WallMaterials.ThickMetal), 0.2);
        Check(metal >= 4 && metal <= 6, $"hardness: thick metal needs four or more close grenades ({metal})");
        Check(GrenadesToOpen(Wall(0.25, WallMaterials.Brick), 0.5) <= 2, "hardness: brick opens to one or two close grenades");
        Check(GrenadesToOpen(Wall(0.3, WallMaterials.Concrete), 0.3, 1.0) <= 3, "hardness: damage adds up between grenades a metre apart");

        var state = new WallState(Wall(0.3, WallMaterials.ThickMetal));
        for (var n = 1; n <= 20; n++) state.Apply(new WallImpact(new Point2(0, 1.2), 3.5, n, ImpactSource.Damage));
        Check(!state.HasHoles && state.LastOutcome == ImpactOutcome.Resisted && state.Impacts.Count == 0, "hardness: distant blasts never wear down thick metal (resisted, not recorded)");

        var soft = new WallState(Wall(0.15, WallMaterials.Plaster));
        var hard = new WallState(Wall(0.15, WallMaterials.Concrete));
        soft.Apply(new WallImpact(new Point2(0, 1.2), 0.2, 1, ImpactSource.Damage));
        hard.Apply(new WallImpact(new Point2(0, 1.2), 0.2, 1, ImpactSource.Damage));
        Check(soft.HasHoles && hard.HasHoles && soft.OpenArea > hard.OpenArea * 1.5, $"hardness: plaster holes are larger than concrete holes ({soft.OpenArea:0.00} vs {hard.OpenArea:0.00} m2)");

        var edge = new WallState(Wall(0.15, WallMaterials.Concrete));
        edge.Apply(new WallImpact(new Point2(4.9, 1.2), 0.0, 1, ImpactSource.Damage));
        Check(!edge.HasHoles || edge.OpenArea >= WallState.MinHoleArea, "hardness: no sliver openings at the region edge");

        var chipWall = Wall(0.3, WallMaterials.Concrete);
        var profile = DynamicDestruction.Pure.Debris.DebrisProfile.For(chipWall.Debris);
        var blast = chipWall.Frame().World(new Point2(0, 1.2), -0.5);
        var few = DynamicDestruction.Pure.Debris.DebrisPlanner.Chips(chipWall, profile, new Point2(0, 1.2), blast, 0.1, 20, 7);
        var many = DynamicDestruction.Pure.Debris.DebrisPlanner.Chips(chipWall, profile, new Point2(0, 1.2), blast, 0.9, 20, 7);
        Check(few.Count >= 2 && many.Count > few.Count, $"chips: a weakening hit knocks off chips, more when the wall is nearly open ({few.Count}, {many.Count})");
        Check(many.TrueForAll(chip => chipWall.Frame().Depth(chip.Position) < -chip.Size * DynamicDestruction.Pure.Debris.DebrisPlanner.Reach && chip.Velocity.Dot(chipWall.Frame().Normal) < 0),
            "chips: start outside the wall on the blast side and fly towards the blast");

        var reach = new WallState(Wall(0.3, WallMaterials.Concrete));
        Check(reach.InReach(new WallImpact(new Point2(0, 1.2), 1.0, 1, ImpactSource.Damage)) && !reach.InReach(new WallImpact(new Point2(0, 1.2), 9.0, 1, ImpactSource.Damage))
            && !reach.InReach(new WallImpact(new Point2(30, 1.2), 0.2, 1, ImpactSource.Damage)), "pending: reach test matches the damage model");
    }

    private static MeshData Plane(double depth, bool facesFront, double u0 = -4, double u1 = 4, double v0 = 0, double v1 = 3)
    {
        // Wall frame of TestWall: normal +X, u = +Z, v = +Y; depth along X.
        var a = new Vec3(depth, v0, u0);
        var b = new Vec3(depth, v0, u1);
        var c = new Vec3(depth, v1, u1);
        var d = new Vec3(depth, v1, u0);
        var points = facesFront ? new[] { a, b, c, a, c, d } : new[] { a, c, b, a, d, c };
        return GeometryTests.FromTriangles(points);
    }

    private static void Fit()
    {
        var definition = DamageTests.TestWall();
        var identity = Affine.Identity;
        // Collider solid 0..0.3; visible plaster skin 4 cm in front, a decoration panel 10 cm behind (cut, no rims),
        // a neighbouring prop far away (dropped).
        var parts = new List<SurgeryPart>
        {
            new SurgeryPart("wall_COLLIDER", PartRole.MovementCollider, 0, Merge(Plane(0, true), Plane(0.3, false)), identity),
            new SurgeryPart("wall_BALLISTIC_concrete", PartRole.BallisticCollider, 0, Merge(Plane(0, true), Plane(0.3, false)), identity),
            new SurgeryPart("skin_LOD0", PartRole.Visual, 0, Plane(-0.04, true), identity),
            new SurgeryPart("back_LOD0", PartRole.Visual, 0, Plane(0.3, false), identity),
            new SurgeryPart("panel_LOD0", PartRole.Visual, 0, Plane(0.44, false, -1, 1, 0.5, 2.5), identity),
            new SurgeryPart("cabinet_LOD0", PartRole.Visual, 0, Plane(1.5, false), identity),
        };
        var shells = new List<string> { "room", "room", "skin", "room", "deco", "props" };
        var ballistic = new List<string?> { null, "wall_BALLISTIC_concrete", null, null, null, null };
        var fit = WallFit.Run(definition, parts, shells, ballistic);
        Check(fit.Ok, "fit: a wall with its visible skin elsewhere fits (" + fit + ")");
        Check(Near(fit.FrontShift, -0.04, 0.003) && Near(fit.Definition.Thickness, 0.34, 0.003), "fit: the front face moves out to the plaster skin (thickness 0.34)");
        Check(fit.Selected[0] && fit.Selected[1] && fit.Selected[2] && fit.Selected[3] && !fit.Selected[5], "fit: parts in the slab kept, the far prop dropped");
        Check(fit.Material == WallMaterials.Concrete && fit.MaterialSource == "ballistic", "fit: material from the ballistic collider");
        var rims = fit.Definition.Shells.ToDictionary(s => s.Path, s => s.Rims);
        Check(rims["skin"].Count == 1 && rims["skin"][0][0] == 0 && rims["room"].Count == 1 && Near(rims["room"][0][1], fit.Definition.Thickness, 1e-9),
            "fit: the skin carries the front rims, the room shell the back ones");
        Check(fit.Definition.FullColliderRims && fit.Definition.CutBefore == 0, "fit: colliders rim the whole slab");
        Check(Near(fit.Definition.CutAfter, 0.14, 0.01) && fit.Selected[4], "fit: a layer 0.14 m behind the slab is cut without rims (" + fit.Definition.CutAfter + ")");
        Check(fit.Definition.Damage.OpenEnergy > 1 && fit.Definition.Debris.Material == "concrete", "fit: concrete damage and debris set");
        // A key cabinet on the inner face goes whole or not at all; the lining of a window goes with the wall.
        var cabinet = GeometryTests.BoxMesh(new Vec3(0.29, 1.0, 0), new Vec3(0.7, 1.7, 0.8));
        var sides = GeometryTests.FromTriangles(DiscoveryTests.Quad(new Vec3(0.02, 1.0, -2), new Vec3(0.26, 0, 0), new Vec3(0, 0, 1.5), new Vec3(0, 1, 0)).ToArray());
        var dressed = WallFit.Run(definition, new List<SurgeryPart>
        {
            parts[0], parts[1], parts[2], parts[3], new("keys_LOD0", PartRole.Visual, 0, cabinet, identity),
            new("keys_COLLIDER", PartRole.MovementCollider, 0, cabinet, identity), new("lining_LOD0", PartRole.Visual, 0, sides, identity),
        }, new List<string> { "room", "room", "skin", "room", "keys", "keys", "trim" });
        Check(dressed.Ok && !dressed.Selected[4] && !dressed.Selected[5], "fit: a cabinet on the wall is not cut in half");
        Check(dressed.Selected[6], "fit: the lining of a window is cut with the wall");
        var bare = WallFit.Run(definition, new List<SurgeryPart> { parts[0], parts[5] }, new List<string> { "room", "props" });
        Check(!bare.Ok && bare.Problem!.Contains("nothing visible"), "fit: a collider without anything visible is not a wall (trusses, blockers)");
        var floor = DamageTests.TestWall();
        floor.Normal = new double[] { 0, 1, 0 };
        floor.U = new double[] { 1, 0, 0 };
        floor.V = new double[] { 0, 0, -1 };
        floor.Region = new List<double[]> { new double[] { -2, -2 }, new double[] { 2, -2 }, new double[] { 2, 2 }, new double[] { -2, 2 } };
        floor.Validate();
        MeshData Slab(double y, bool up)
        {
            var a = new Vec3(-3, y, -3);
            var b = new Vec3(3, y, -3);
            var c = new Vec3(3, y, 3);
            var d = new Vec3(-3, y, 3);
            // Front face (depth 0) looks along -normal (down), the back face up.
            return GeometryTests.FromTriangles(up ? new[] { a, c, b, a, d, c } : new[] { a, b, c, a, c, d });
        }
        var floorParts = new List<SurgeryPart>
        {
            new SurgeryPart("floor_COLLIDER", PartRole.MovementCollider, 0, Merge(Slab(0, false), Slab(0.3, true)), identity),
            new SurgeryPart("floor_LOD0", PartRole.Visual, 0, Merge(Slab(0, false), Slab(0.3, true)), identity),
            new SurgeryPart("ceiling_tiles_LOD0", PartRole.Visual, 0, Slab(-0.3, false), identity),
        };
        var floorFit = WallFit.Run(floor, floorParts, new List<string> { "floor", "floor", "ceiling" });
        Check(floorFit.Ok && Near(floorFit.Definition.CutBefore, 0.3, 0.01) && floorFit.Selected[2], "fit: a suspended ceiling under a floor is cut with it (" + floorFit + ")");
    }

    private static MeshData Merge(MeshData a, MeshData b)
    {
        var points = new List<Vec3>();
        foreach (var mesh in new[] { a, b })
            foreach (var sub in mesh.SubMeshes)
                foreach (var index in sub) points.Add(mesh.Position(index));
        return GeometryTests.FromTriangles(points.ToArray());
    }

    private static void Boundary()
    {
        // A building on ground: ground at y=0 (up-facing) everywhere, roof at 6 m; an exterior wall at x=10
        // (ground on both sides), a basement wall at x=-10 whose outer side is underground (soil above).
        var up = new Vec3(0, 1, 0);
        var meshes = new List<SurfaceMesh>
        {
            new SurfaceMesh("ground", DiscoveryTests.Quad(new Vec3(-30, 0, -10), new Vec3(60, 0, 0), new Vec3(0, 0, 20), up)),
            new SurfaceMesh("cellar", DiscoveryTests.Quad(new Vec3(-20, -4, -10), new Vec3(10, 0, 0), new Vec3(0, 0, 20), up)),
        };
        var enclosure = Enclosure.Build(meshes);
        SlabCandidate Wall(double x, double y0, double y1)
        {
            var frame = new WallFrame(new Vec3(x, 0, 0), new Vec3(1, 0, 0), new Vec3(0, 0, -1), new Vec3(0, 1, 0));
            return new SlabCandidate(SlabKind.Wall, frame, 0.3, ConvexPolygon2.Rectangle(-5, 5, y0, y1), new List<string> { "w" }, new List<string> { "w" }, new List<string>(), null, 1);
        }
        Check(enclosure.Breakable(Wall(10, 0.1, 3)), "boundary: an exterior wall with ground outside is breakable");
        Check(!enclosure.Breakable(Wall(-9.3, -3.9, -0.1)), "boundary: a cellar wall against soil (nothing under its outer side) stays");
        var floorFrame = new WallFrame(new Vec3(0, -0.3, 0), new Vec3(0, 1, 0), new Vec3(1, 0, 0), new Vec3(0, 0, -1));
        var groundSlab = new SlabCandidate(SlabKind.Floor, floorFrame, 0.3, ConvexPolygon2.Rectangle(-5, 5, -5, 5), new List<string> { "g" }, new List<string> { "g" }, new List<string>(), null, 2);
        Check(!enclosure.Breakable(groundSlab), "boundary: a ground slab with nothing below stays");
        var cellarFrame = new WallFrame(new Vec3(0, -0.3, 0), new Vec3(0, 1, 0), new Vec3(1, 0, 0), new Vec3(0, 0, -1));
        var overCellar = new SlabCandidate(SlabKind.Floor, new WallFrame(new Vec3(-15, -0.3, 0), new Vec3(0, 1, 0), new Vec3(1, 0, 0), new Vec3(0, 0, -1)), 0.3,
            ConvexPolygon2.Rectangle(-4, 4, -5, 5), new List<string> { "g" }, new List<string> { "g" }, new List<string>(), null, 3);
        Check(enclosure.Breakable(overCellar) && cellarFrame.Normal.Y > 0, "boundary: a floor over a cellar is breakable");
    }

    private static void OneSidedFaces()
    {
        // A one-sided face (exterior skin, no back) 30 m in front of a 0.3 m wall on the same line. Elsewhere
        // a real slab shares the skin's depth, so the skin survives the global pairing prefilter (as in Factory).
        var minusX = new Vec3(-1, 0, 0);
        var plusX = new Vec3(1, 0, 0);
        var along = new Vec3(0, 0, 6);
        var height = new Vec3(0, 3, 0);
        var meshes = new List<SurfaceMesh>
        {
            new SurfaceMesh("skin", DiscoveryTests.Quad(new Vec3(-30, 0, -3), along, height, minusX)),
            new SurfaceMesh("other", DiscoveryTests.Quad(new Vec3(-30, 0, 20), along, height, minusX)),
            new SurfaceMesh("other", DiscoveryTests.Quad(new Vec3(-29.7, 0, 20), along, height, plusX)),
            new SurfaceMesh("wall", DiscoveryTests.Quad(new Vec3(0, 0, -3), along, height, minusX)),
            new SurfaceMesh("wall", DiscoveryTests.Quad(new Vec3(0.3, 0, -3), along, height, plusX)),
        };
        var found = SlabDiscovery.Find(meshes);
        Check(found.Any(slab => slab.ShellPaths.Contains("wall") && Near(slab.Thickness, 0.3, 1e-6)), "discovery: a one-sided face far in front does not hide the wall behind it (" + found.Count + " slabs)");
    }
}
