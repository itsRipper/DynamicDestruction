using DynamicDestruction.Pure.Debris;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using static DynamicDestruction.Tests.TestKit;

namespace DynamicDestruction.Tests;

// Several panels on one physical slab: contact patches across each other, discovered panels side by side.
internal static class SharedSlabTests
{
    public static void Run()
    {
        DetailOfOverlappingPatches();
        ChargeAcrossABorder(floor: false, flipped: false);
        ChargeAcrossABorder(floor: false, flipped: true);
        ChargeAcrossABorder(floor: true, flipped: true);
        ChargeStaysOnItsWall();
        ChargeBesideWindowAndDoor();
        WindowPaneOwnsNoEdges();
    }

    private static WallDefinition Patch(double x, double y, double z)
    {
        var patch = ContactPatch.Create("test", new Vec3(x, y, z), new Vec3(0, -1, 0), 0.26);
        WallMaterials.Apply(patch, WallMaterials.Concrete);
        return patch;
    }

    // Two patches on one floor a metre apart and 1.5 cm off in height, as in the owner's Factory raid of 2026-12-25.
    private static void DetailOfOverlappingPatches()
    {
        var first = Patch(16.396, 8.089, 39.683);
        var second = Patch(16.106, 8.074, 40.682);
        List<ConvexPolygon2> Holes(WallDefinition wall)
        {
            var state = new WallState(wall);
            state.Apply(new WallImpact(new Point2(0, 0), 0, 1, ImpactSource.Pack, 4));
            return new List<ConvexPolygon2>(state.Holes);
        }
        var holes = Holes(first);
        var others = Holes(second);
        var other = second.Frame();
        bool Gone(Vec3 p) => SharedSlab.OpenAt(second, other, others, p);
        bool Inside(Vec3 p)
        {
            var q = other.Project(p);
            foreach (var hole in others) if (hole.Contains(q, -0.2)) return true;
            return false;
        }
        var alone = EdgeChunks.Plan(first, holes);
        var shared = EdgeChunks.Plan(first, holes, Gone);
        Check(alone.Exists(l => Inside(l.Centre)) && !shared.Exists(l => Inside(l.Centre)) && shared.Count > 20,
            $"edge lumps: none in the air of another patch's hole ({alone.Count} -> {shared.Count})");
        Check(shared.TrueForAll(l => alone.Exists(o => (o.Centre - l.Centre).Length < 1e-9)), "edge lumps: the others stay where they were");
        var blast = new Vec3(16.4, 8.3, 39.7);
        var bars = Rebar.Plan(first, holes, blast, Gone);
        Check(bars.Count > 5 && Rebar.Plan(first, holes, blast).Count > bars.Count && !bars.Exists(b => Inside(b[0]) && Inside(b[b.Length - 1])),
            "rebar: none hangs between two holes");
        var profile = DebrisProfile.For(first.Debris);
        var slabs = CellDebris.Plan(first, profile, holes, blast, 4, false, 400, 1, null, Gone);
        Check(slabs.Count > 5 && !slabs.Exists(s => Gone(s.Centre)), "debris: nothing falls out of a hole that was already there");
    }

    private static WallDefinition Panel(string id, double from, double to, bool floor, bool flipped)
    {
        var sign = flipped ? -1 : 1;
        var wall = new WallDefinition
        {
            WallId = id, Thickness = 0.3,
            Origin = floor ? new[] { 0d, flipped ? 0.3 : 0, 0 } : new[] { flipped ? 0.3 : 0d, 0, 0 },
            Normal = floor ? new[] { 0d, sign, 0 } : new[] { (double)sign, 0, 0 },
            U = new[] { 0d, 0, sign }, V = floor ? new[] { 1d, 0, 0 } : new[] { 0d, 1, 0 },
            Shells = new() { new WallShell { Path = "A/B" } }
        };
        List<double[]> Box(double reach) => flipped
            ? new() { new[] { -to - reach, 0.03 }, new[] { -from + reach, 0.03 }, new[] { -from + reach, 2.8 }, new[] { -to - reach, 2.8 } }
            : new() { new[] { from - reach, 0.03 }, new[] { to + reach, 0.03 }, new[] { to + reach, 2.8 }, new[] { from - reach, 2.8 } };
        wall.Region = Box(0.3);
        wall.CoreRegion = Box(0);
        WallMaterials.Apply(wall, WallMaterials.Concrete);
        wall.Validate();
        return wall;
    }

    private static void ChargeAcrossABorder(bool floor, bool flipped)
    {
        var name = (floor ? "floor" : "wall") + (flipped ? ", opposite axes" : "");
        var left = Panel("test.left", -4, 0, floor, false);
        var right = Panel("test.right", 0, 4, floor, flipped);
        // 0.33 m from the border, as in the owner's report.
        var hit = new WallImpact(new Point2(-0.33, 1.3), 0, 1, ImpactSource.Pack, 4);
        var one = new WallState(left);
        one.Apply(hit);
        var point = SharedSlab.Continue(left, hit.Point, hit.Source, right);
        Check(point != null, "charge: reaches the panel beside it (" + name + ")");
        if (point == null) return;
        var two = new WallState(right);
        two.Apply(new WallImpact(point.Value, 0, 5, hit.Source, hit.Strength));
        var (a, b) = (left.Frame(), right.Frame());
        var differs = 0;
        var beyond = 0;
        for (var z = -0.28; z < 1.2; z += 0.04)
            for (var y = 0.1; y < 2.7; y += 0.04)
            {
                var world = floor ? new Vec3(y, 0.1, z) : new Vec3(0.1, y, z);
                var open = two.IsOpenAt(b.Project(world));
                if (z < 0.28 && one.IsOpenAt(a.Project(world)) != open) differs++;
                if (z > 0.32 && open) beyond++;
            }
        Check(differs < 6 && beyond > 100, $"charge: one outline across both panels ({name}: {differs} differ, {beyond} beyond)");
    }

    private static void ChargeStaysOnItsWall()
    {
        var left = Panel("test.left", -4, 0, false, false);
        var beside = Panel("test.right", 0, 4, false, false);
        Check(SharedSlab.Continue(left, new Point2(-2, 1.3), ImpactSource.Pack, beside) == null, "charge: far from the border it stays on its panel");
        beside.Origin = new[] { 0.8, 0, 0 };
        Check(SharedSlab.Continue(left, new Point2(-0.33, 1.3), ImpactSource.Pack, beside) == null, "charge: not onto a wall behind");
        var patch = Patch(0, 0, 0);
        Check(!ContactPatch.CutsShort(patch, new Point2(0.2, 0), ImpactSource.Pack) && ContactPatch.CutsShort(patch, new Point2(0.6, 0), ImpactSource.Pack),
            "charge: near a patch's border it gets a patch of its own");
        ContactPatch.Bound(patch, 1.35, 0.7, 1.35, 1.35);
        Check(!ContactPatch.CutsShort(patch, new Point2(0.3, 0), ImpactSource.Pack), "charge: not where the surface itself ends");
    }

    // The laboratory wall of the owner's Factory raid of 2026-12-25: a panel between a door and a window, under a ceiling.
    private static void ChargeBesideWindowAndDoor()
    {
        var wall = Panel("test.pier", 0, 1.6, false, false);
        wall.Region = new() { new[] { -0.7, 0.03 }, new[] { 1.6, 0.03 }, new[] { 1.6, 2.2 }, new[] { -0.7, 2.2 } };
        wall.CoreRegion = new() { new[] { 0, 1.3 }, new[] { 1.6, 1.3 }, new[] { 1.6, 2.1 }, new[] { 0, 2.1 } };
        wall.Ground = new[] { 0.03 };
        wall.GroundStep = 2;
        wall.Edges = new[] { PanelEdge.Plain, PanelEdge.Open, PanelEdge.Plain, PanelEdge.Rough };
        wall.OpenReach = new[] { 0, 0.07, 0, 0 };
        wall.Doors = new() { new[] { -1.2, 0, 0, 2.0 } };
        wall.Validate();
        var state = new WallState(wall);
        state.Apply(new WallImpact(new Point2(0.85, 1.32), 0, 1, ImpactSource.Pack, 4));
        var post = 0;
        for (var v = 0.2; v < 1.8; v += 0.1)
            if (state.IsOpenAt(new Point2(1.2, v)) && !state.IsOpenAt(new Point2(1.66, v))) post++;
        Check(state.IsOpenAt(new Point2(0.85, 0.1)), "charge: reaches the floor from a panel that starts above it");
        Check(post == 0, $"charge: no thin post left beside a window ({post})");
        var framed = true;
        foreach (var hole in state.Holes) if (hole.Bounds().Min.U < -1e-6 && hole.Bounds().Min.V < 2.0 - 1e-6) framed = false;
        Check(framed, "charge: the door beside it keeps its frame");
        var tops = new List<double>();
        for (var u = 0.3; u < 1.5; u += 0.05)
        {
            var v = 1.0;
            while (v < 2.3 && state.IsOpenAt(new Point2(u, v))) v += 0.01;
            tops.Add(v);
        }
        Check(tops.Max() - tops.Min() > 0.06, $"charge: torn under a ceiling, not cut along it ({tops.Min():0.00}-{tops.Max():0.00})");
    }

    private static void WindowPaneOwnsNoEdges()
    {
        var wall = TestWallWith("Wall_LOD0", "Pane_LOD0");
        var hole = new ConvexPolygon2(new[] { new Point2(-0.5, 0.5), new Point2(0.5, 0.5), new Point2(0.5, 1.5), new Point2(-0.5, 1.5) });
        var skin = GeometryTests.BoxMesh(new Vec3(0, 0, -4), new Vec3(0.3, 2.8, 4));
        var pane = GeometryTests.BoxMesh(new Vec3(0.14, 0.2, -1), new Vec3(0.15, 1.8, 1));
        var cuts = WallSurgery.Run(wall, new[]
        {
            new SurgeryPart("Wall_LOD0", PartRole.Visual, 0, skin, Affine.Identity),
            new SurgeryPart("Pane_LOD0", PartRole.Visual, 1, pane, Affine.Identity, new[] { PartRole.Visual, PartRole.BallisticCollider }),
        }, new[] { hole });
        Check(cuts[1].Changed && cuts[1].RimTriangles == 0 && cuts[0].RimTriangles > 0, "rims: a window pane takes no edges from the wall around it");
    }

    private static WallDefinition TestWallWith(params string[] shells)
    {
        var wall = DamageTests.TestWall();
        wall.FullColliderRims = true;
        wall.Shells = new();
        foreach (var shell in shells) wall.Shells.Add(new WallShell { Path = shell });
        return wall;
    }
}
