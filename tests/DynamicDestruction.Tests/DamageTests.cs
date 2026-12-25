using System;
using System.Collections.Generic;
using System.Linq;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using static DynamicDestruction.Tests.TestKit;

namespace DynamicDestruction.Tests;

internal static class DamageTests
{
    public static WallDefinition TestWall()
    {
        var definition = new WallDefinition
        {
            WallId = "test.damage",
            Origin = new double[] { 0, 0, 0 },
            Normal = new double[] { 1, 0, 0 },
            U = new double[] { 0, 0, 1 },
            V = new double[] { 0, 1, 0 },
            Thickness = 0.3,
            Region = new List<double[]> { new double[] { -4, 0.03 }, new double[] { 4, 0.03 }, new double[] { 4, 2.8 }, new double[] { -4, 2.8 } },
            Shells = new List<WallShell> { new WallShell { Path = "A/B" } },
        };
        definition.Validate();
        return definition;
    }

    public static void Run()
    {
        Check(ChargeFuse.Step(9, 10, ChargeRemoval.Removed) == FuseStep.Burn && ChargeFuse.Step(10, 10, ChargeRemoval.Removed) == FuseStep.Blow,
            "fuse: a used-up charge goes off at its time");
        Check(ChargeFuse.Step(10, 10, ChargeRemoval.Pending) == FuseStep.Burn, "fuse: no blast while the charge is still in the inventory");
        Check(ChargeFuse.Step(1, 10, ChargeRemoval.Refused) == FuseStep.Defuse && ChargeFuse.Step(11, 10, ChargeRemoval.Refused) == FuseStep.Defuse,
            "fuse: a charge the game keeps never goes off");
        Check(ChargeFuse.Step(10 + ChargeFuse.MaxOverrun, 10, ChargeRemoval.Pending) == FuseStep.Blow, "fuse: a missing answer does not block the tools for good");
        Strength();
        foreach (var blast in new[] { (ImpactSource.Explosion, 7d), (ImpactSource.Explosion, 4.5), (ImpactSource.Rocket, 0d) })
        {
            var panel = TestWall();
            panel.Thickness = 0.12;
            WallMaterials.Apply(panel, WallMaterials.Plaster);
            var state = new WallState(panel);
            var point = new Point2(0, 1.1);
            var energy = blast.Item1 == ImpactSource.Rocket ? 3 : ExplosiveStrength.FromBlastRadius(blast.Item2);
            Check(state.Apply(new WallImpact(point, 0, 1, blast.Item1, energy)) && state.IsOpenAt(point),
                "direct blast opens plaster " + blast);
        }
        var partition = TestWall();
        WallMaterials.Apply(partition, WallMaterials.Concrete);
        var tnt = new WallState(partition);
        var pack = new WallState(partition);
        var target = new Point2(0, 1.4);
        tnt.Apply(new WallImpact(target, 0, 1, ImpactSource.Charge, 2.4));
        pack.Apply(new WallImpact(target, 0, 1, ImpactSource.Pack, 4));
        Check(tnt.Holes.Count <= WallState.MaxHoles && pack.Holes.Count <= WallState.MaxHoles &&
            tnt.Openings.Count >= 1 && pack.OpenArea > tnt.OpenArea * 1.4, "one ragged opening per charge and a wider pack");
        var floor = TestWall();
        floor.Normal = new[] { 0d, 1d, 0d };
        floor.V = new[] { 1d, 0d, 0d };
        WallMaterials.Apply(floor, WallMaterials.Concrete);
        var hatch = new WallState(floor);
        hatch.Apply(new WallImpact(target, 0, 1, ImpactSource.Charge, 2.4));
        Check(hatch.IsOpenAt(target) && !hatch.IsOpenAt(new Point2(0, 0.45)), "floor aperture stays at placement");
        Tools();
        Accumulation();
        NearMisses();
        RepeatedImpacts();
        Boundaries();
        Pillars();
        EventLog();
        Stress();
    }

    private static void Tools()
    {
        Check(ToolMotion.Press(0.1) == 0 && Math.Abs(ToolMotion.Press(0.27) - 0.5) < 1e-6 && ToolMotion.Press(0.45) == 1,
            "placement reaches the surface after the palm starts moving");
        Check(ToolMotion.CanSeat(0.45, 0.01, true, true) && !ToolMotion.CanSeat(0.45, 0.04, true, true)
            && !ToolMotion.CanSeat(0.45, 0, false, true) && !ToolMotion.CanSeat(0.45, 0, true, false)
            && !ToolMotion.CanSeat(1.2, 0, true, true), "drift, retarget, interrupt and timeout cancel placement");
        foreach (var material in new[] { WallMaterials.Concrete, WallMaterials.ThickMetal })
        {
            var bunker = TestWall();
            bunker.Thickness = material == WallMaterials.Concrete ? 0.75 : 0.4;
            WallMaterials.Apply(bunker, material);
            var fortified = new WallState(bunker);
            foreach (var source in new[] { ImpactSource.Charge, ImpactSource.Pack, ImpactSource.Torch, ImpactSource.Hammer, ImpactSource.Aimed, ImpactSource.Trace, ImpactSource.Rocket, ImpactSource.Explosion })
                Check(!fortified.Apply(new WallImpact(new Point2(0, 1), 0, 1, source, 10))
                    && fortified.LastOutcome == ImpactOutcome.Resisted && fortified.Impacts.Count == 0, material.Key + " fortified " + source);
            bunker.Thickness -= 0.01;
            Check(!WallMaterials.Fortified(bunker), material.Key + " regular panel below threshold");
        }
        var definition = TestWall();
        definition.Thickness = 0.15;
        WallMaterials.Apply(definition, WallMaterials.Plaster);
        var wall = new WallState(definition);
        var point = new Point2(0, 1.1);
        var first = new WallImpact(point, 0, 1, ImpactSource.Hammer, 0.085);
        Check(wall.Apply(first) && wall.LastOutcome == ImpactOutcome.Opened && wall.IsOpenAt(new Point2(0, 0.05)), "hammer immediately clears the sill");
        Check(!wall.Apply(first) && wall.LastOutcome == ImpactOutcome.Duplicate, "a duplicate does not deepen the fracture");
        Check(wall.IsOpenAt(new Point2(-0.3, 1.1)) && wall.IsOpenAt(new Point2(0.3, 1.1)) && wall.IsOpenAt(new Point2(0, 1.45)),
            "one sledge swing knocks a hole of about a metre out of plaster");
        for (var i = 2; i <= 3; i++) wall.Apply(new WallImpact(point, 0, i, ImpactSource.Hammer, 0.085));
        Check(wall.IsOpenAt(point) && !wall.IsOpenAt(new Point2(1, 1.1)), "repeated hammer hits open only the contact area");
        wall.Reset();
        Check(!wall.HasHoles && wall.Apply(first), "reset clears tool work");

        foreach (var material in new[] { WallMaterials.SheetMetal, WallMaterials.Wood })
        {
            WallMaterials.Apply(definition, material);
            wall = new WallState(definition);
            for (var i = 0; i <= 50; i++)
                wall.Apply(new WallImpact(new Point2(i * 0.02, 1), 0, i, i == 0 ? ImpactSource.Torch : ImpactSource.Trace, 0.075));
            Check(wall.Holes.Count == 1 && wall.IsOpenAt(new Point2(0.51, 1.03)) && !wall.IsOpenAt(new Point2(0.51, 1.06)), "thin continuous straight stroke");
            wall.Apply(new WallImpact(new Point2(1, 1.2), 0, 51, ImpactSource.Trace, 0.075));
            wall.Apply(new WallImpact(new Point2(0, 1.2), 0, 52, ImpactSource.Trace, 0.075));
            Check(wall.IsOpenAt(new Point2(1, 1.1)) && !wall.IsOpenAt(new Point2(0.55, 1.1)) &&
                !wall.IsOpenAt(new Point2(0.6, 1.2)), "corner and gap stay solid");
            Check(WallEventLog.Fingerprint(WallEventLog.Replay(definition, wall.Impacts)) == WallEventLog.Fingerprint(wall), "continuous cut replay");
        }

        foreach (var closed in new[] { true, false })
        {
            definition = TestWall();
            WallMaterials.Apply(definition, WallMaterials.SheetMetal);
            wall = new WallState(definition);
            var centre = new Point2(0, 1.1);
            var steps = closed ? 41 : 28;
            for (var i = 0; i < steps; i++)
            {
                var angle = i * Math.PI * 2 / 40 - Math.PI / 2;
                wall.Apply(new WallImpact(centre + new Point2(Math.Cos(angle) * 0.35, Math.Sin(angle) * 0.35), 0, i + 1,
                    i == 0 ? ImpactSource.Torch : ImpactSource.Trace, 0.075));
            }
            if (closed)
                Check(wall.IsOpenAt(centre) && wall.IsOpenAt(centre + new Point2(0.25, 0.1)) && wall.Released.Count > 0 &&
                    !wall.IsOpenAt(centre + new Point2(0.5, 0)) && wall.Holes.Count < 20,
                    "a closed torch ring drops its centre and folds its strokes into the opening");
            else
                Check(!wall.IsOpenAt(centre) && wall.Released.Count == 0, "an open torch cut leaves the tab hanging on the panel");
            Check(WallEventLog.Fingerprint(WallEventLog.Replay(definition, wall.Impacts)) == WallEventLog.Fingerprint(wall), "released pieces replay");
        }

        // The release check runs on every torch tick (40 Hz, main thread): keep it cheap on a long hall wall.
        definition = TestWall();
        definition.Region = new List<double[]> { new double[] { -15, 0.03 }, new double[] { 15, 0.03 }, new double[] { 15, 6 }, new double[] { -15, 6 } };
        definition.Validate();
        WallMaterials.Apply(definition, WallMaterials.SheetMetal);
        wall = new WallState(definition);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 60; i++)
            wall.Apply(new WallImpact(new Point2(i * 0.05, 1.5), 0, i + 1, i == 0 ? ImpactSource.Torch : ImpactSource.Trace, 0.075));
        var perTick = clock.Elapsed.TotalMilliseconds / 60;
        Info($"torch tick on a 30 x 6 m wall: {perTick:0.00} ms");
        Check(perTick < 3, "torch ticks stay cheap on a long wall");
        var curved = new WallState(definition);
        for (var i = 0; i < 50; i++)
        {
            var angle = i * 0.06;
            curved.Apply(new WallImpact(new Point2(Math.Sin(angle) * 0.9, 1.5 + Math.Cos(angle) * 0.9), 0, i + 1, i == 0 ? ImpactSource.Torch : ImpactSource.Trace, 0.075));
        }
        Check(curved.Holes.Count <= 10 && curved.IsOpenAt(new Point2(Math.Sin(1.5) * 0.9, 1.5 + Math.Cos(1.5) * 0.9)) &&
              !curved.IsOpenAt(new Point2(Math.Sin(1.5) * 0.75, 1.5 + Math.Cos(1.5) * 0.75)),
            "a long curved torch cut folds into few holes and keeps its kerf (" + curved.Holes.Count + ")");
        // A gate cut on Customs, traced in game (T starts a stroke): folding merged retraced passes into a band several
        // kerfs wide, and a scrap freed between two passes erased the bottom stroke.
        const string gateCut =
            "T-0.3467,-0.0142;-0.4044,-0.0123;-0.2794,-0.0003;-0.2284,0.0033;-0.4534,-0.0047;-0.5043,-0.0056;-0.546,-0.0044;" +
            "-0.5794,-0.0614;-0.5893,-0.1108;-0.6056,-0.1509;-0.6232,-0.1933;-0.6504,-0.2429;-0.666,-0.295;-0.6747,-0.3705;" +
            "-0.6758,-0.4469;-0.6754,-0.4928;-0.674,-0.5342;-0.6711,-0.5749;-0.6692,-0.6206;-0.7171,-0.6338;-0.7433,-0.684;" +
            "-0.7547,-0.7369;-0.758,-0.7813;-0.672,-0.6993;-0.6092,-0.755;-0.58,-0.8007;-0.5548,-0.8665;-0.5496,-0.9133;" +
            "-0.5213,-0.9969;-0.4866,-1.0696;-0.4672,-1.1384;-0.4129,-1.1709;-0.3462,-1.1556;-0.3343,-1.0926;-0.3275,-1.0198;" +
            "-0.2629,-0.9846;-0.2128,-0.9907;T0.4878,-0.6801;0.44,-0.6769;0.3876,-0.6603;0.3585,-0.6132;0.4178,-0.574;" +
            "0.4579,-0.5826;0.528,-0.6155;0.5233,-0.5517;0.4806,-0.4983;0.4565,-0.4579;0.4326,-0.4056;0.4097,-0.3608;" +
            "0.3832,-0.3126;0.3656,-0.2722;0.3394,-0.2258;T0.198,-0.1459;0.1572,-0.1375;0.1127,-0.1314;0.0704,-0.1207;" +
            "0.0204,-0.1043;-0.031,-0.093;-0.0984,-0.0948;-0.1683,-0.1034;-0.2078,-0.109;-0.2541,-0.1157;-0.3131,-0.1223;" +
            "-0.3601,-0.1247;-0.3971,-0.1285;-0.419,-0.1383;-0.4324,-0.1454;-0.4431,-0.1507;-0.5074,-0.1659;T-0.2295,-0.0529;" +
            "-0.3231,-0.1026;-0.3153,-0.1442;-0.2333,-0.1408;-0.1354,-0.0512;-0.0881,-0.0304;-0.1863,-0.118;-0.509,-0.1031;" +
            "-0.1887,-0.1793;-0.1278,-0.1995;-0.0506,-0.2099;0.0119,-0.2129;0.0726,-0.2107;0.1267,-0.2062;0.1884,-0.1939;" +
            "0.2974,-0.2097;0.3978,-0.2066;0.4291,-0.1609;0.3578,-0.156;0.295,-0.2637;0.2463,-0.2945;T-0.1321,-0.9351;-0.107,-0.8929";
        var gate = TestWall();
        gate.Thickness = 0.06;
        gate.Region = new List<double[]> { new double[] { -1, -1.5 }, new double[] { 0.75, -1.5 }, new double[] { 0.75, 0.8 }, new double[] { -1, 0.8 } };
        gate.Validate();
        WallMaterials.Apply(gate, WallMaterials.SheetMetal);
        var traced = new WallState(gate);
        var tick = 0;
        foreach (var step in gateCut.Split(';'))
        {
            var xy = step.TrimStart('T').Split(',');
            traced.Apply(new WallImpact(new Point2(double.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture),
                double.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture)), 0, ++tick,
                step[0] == 'T' ? ImpactSource.Torch : ImpactSource.Trace, 0.075));
        }
        Check(!traced.IsOpenAt(new Point2(0.1, -0.3)) && !traced.IsOpenAt(new Point2(0.2, -0.3)) &&
              traced.IsOpenAt(new Point2(-0.334, -1.09)) && traced.IsOpenAt(new Point2(-0.24, -0.99)) && !traced.IsOpenAt(new Point2(0, -0.6)),
            "a traced gate cut keeps its kerf and every stroke");

        foreach (var (material, neck, falls) in new[] { (WallMaterials.Plaster, 0.15, true), (WallMaterials.Plaster, 0.4, false),
                     (WallMaterials.SheetMetal, 0.08, true), (WallMaterials.SheetMetal, 0.2, false) })
        {
            var panel = TestWall();
            WallMaterials.Apply(panel, material);
            var cut = new WallState(panel);
            var sequence = 0;
            foreach (var (u0, u1, v0, v1) in new[] { (-0.36, -0.3, 0.74, 1.46), (-0.36, 0.36, 1.4, 1.46), (-0.36, 0.36, 0.74, 0.8),
                         (0.3, 0.36, 1.1 + neck / 2, 1.46), (0.3, 0.36, 0.74, 1.1 - neck / 2) })
                cut.ApplyOutline(ConvexPolygon2.Rectangle(u0, u1, v0, v1), new WallImpact(new Point2(0, 0), 0, ++sequence, ImpactSource.DevOpening));
            Check(cut.IsOpenAt(new Point2(0, 1.1)) == falls && !cut.IsOpenAt(new Point2(0.9, 1.1)),
                $"a block on a {neck:0.00} m {material.Key} neck " + (falls ? "falls" : "stays"));
        }

        definition = TestWall();
        WallMaterials.Apply(definition, WallMaterials.SheetMetal);
        wall = new WallState(definition);
        for (var i = 1; i <= 6; i++) wall.Apply(new WallImpact(point, 0, i, ImpactSource.Torch, 0.075));
        Check(wall.IsOpenAt(point) && !wall.IsOpenAt(new Point2(0, 2.1)), "torch cuts a single sheet cell");
        var next = new Point2(0, 2.1);
        for (var i = 7; i <= 12; i++) wall.Apply(new WallImpact(next, 0, i, ImpactSource.Torch, 0.075));
        Check(wall.IsOpenAt(next), "torch follows a moved contact");
        Check(WallEventLog.Fingerprint(WallEventLog.Replay(definition, wall.Impacts)) == WallEventLog.Fingerprint(wall), "tool path replays exactly");

        definition = TestWall();
        WallMaterials.Apply(definition, WallMaterials.Concrete);
        wall = new WallState(definition);
        Check(!wall.Apply(new WallImpact(point, 0, 1, ImpactSource.Torch, 0.085)), "thick concrete resists torch");
        foreach (var hard in new[] { WallMaterials.Concrete, WallMaterials.Brick, WallMaterials.SheetMetal, WallMaterials.ThickMetal })
        {
            var solid = TestWall();
            solid.Thickness = 0.15;
            WallMaterials.Apply(solid, hard);
            var state = new WallState(solid);
            Check(!state.Apply(new WallImpact(point, 0, 2, ImpactSource.Hammer, 0.085)) && state.LastOutcome == ImpactOutcome.Resisted,
                "the sledge does not break " + hard.Key);
        }
        var plank = TestWall();
        plank.Thickness = 0.05;
        WallMaterials.Apply(plank, WallMaterials.Wood);
        var planks = new WallState(plank);
        Check(planks.Apply(new WallImpact(new Point2(0, 1.5), 0, 1, ImpactSource.Hammer, 0.085)) && planks.IsOpenAt(new Point2(0.3, 1.5)),
            "the sledge breaks wood");
        wall.Reset();
        Check(wall.Apply(new WallImpact(new Point2(0, 1.65), 0, 20, ImpactSource.Charge, 2.4)), "charge opens concrete");
        var edges = new List<double>();
        for (var y = 0.3; y < 1.9; y += 0.05)
        {
            var u = 0.3;
            while (wall.IsOpenAt(new Point2(u + 0.01, y))) u += 0.01;
            edges.Add(u);
        }
        Check(edges.Max() - edges.Min() > 0.08, "charge jambs are torn, not straight");
        for (var y = 0.06; y < 2.1; y += 0.1)
            Check(wall.IsOpenAt(new Point2(-0.4, y)) && wall.IsOpenAt(new Point2(0.4, y)), "charge has door clearance");
        Check(!wall.IsOpenAt(new Point2(1.5, 1.1)), "charge keeps side walls");
    }

    private static void Strength()
    {
        Check(Near(ExplosiveStrength.FromBlastRadius(7), 1, 1e-12), "strength: F-1 / RGD-5 (7 m) is the reference");
        Check(Near(ExplosiveStrength.FromBlastRadius(4.5), (4.5 / 7) * (4.5 / 7), 1e-12), "strength: VOG-25 (4.5 m) is weaker");
        Check(ExplosiveStrength.FromBlastRadius(10) > 2 && ExplosiveStrength.FromBlastRadius(100) == 4, "strength: big charges stronger, clamped");
        Check(ExplosiveStrength.FromBlastRadius(0) == 1 && ExplosiveStrength.FromBlastRadius(double.NaN) == 1, "strength: unknown radius = reference");

        var weak = new WallState(TestWall());
        var strong = new WallState(TestWall());
        weak.Apply(new WallImpact(new Point2(0, 1.4), 0.2, 1, ImpactSource.Damage, ExplosiveStrength.FromBlastRadius(4.5)));
        strong.Apply(new WallImpact(new Point2(0, 1.4), 0.2, 1, ImpactSource.Damage, 3.0));
        Check(weak.HasHoles && strong.HasHoles && strong.OpenArea > weak.OpenArea * 2, $"strength: a rocket opens a much larger hole than a VOG ({strong.OpenArea:0.00} vs {weak.OpenArea:0.00} m2)");
        var far = new WallState(TestWall());
        Check(far.Apply(new WallImpact(new Point2(0, 1.4), 4.0, 1, ImpactSource.Damage, 3.0)) && !new WallState(TestWall()).Apply(new WallImpact(new Point2(0, 1.4), 4.0, 1, ImpactSource.Damage, 1.0)),
            "strength: a big charge reaches farther than the wall's base limit");
    }

    private static void Accumulation()
    {
        var tough = TestWall();
        tough.Damage.OpenEnergy = 0.3;
        var state = new WallState(tough);
        var vog = ExplosiveStrength.FromBlastRadius(4.5);
        Check(!state.Apply(new WallImpact(new Point2(1, 1.5), 1.6, 1, ImpactSource.Damage, vog)) && state.LastOutcome == ImpactOutcome.Weakened && !state.HasHoles,
            "accumulate: a weak distant blast only weakens the wall");
        Check(state.Impacts.Count == 1 && state.Revision == 0, "accumulate: weakening is recorded without a revision");
        var first = state.LastEnergy;
        Check(!state.Apply(new WallImpact(new Point2(1.1, 1.5), 1.6, 2, ImpactSource.Damage, vog)) && state.LastEnergy > first * 1.8, "accumulate: a second one nearby adds up");
        Check(state.Apply(new WallImpact(new Point2(1.0, 1.45), 1.6, 3, ImpactSource.Damage, vog)) && state.LastOutcome == ImpactOutcome.Opened,
            "accumulate: the third weak blast breaks through");
        var elsewhere = new WallState(tough);
        elsewhere.Apply(new WallImpact(new Point2(1, 1.5), 1.6, 1, ImpactSource.Damage, vog));
        elsewhere.Apply(new WallImpact(new Point2(-2.5, 1.5), 1.6, 2, ImpactSource.Damage, vog));
        elsewhere.Apply(new WallImpact(new Point2(3.5, 1.5), 1.6, 3, ImpactSource.Damage, vog));
        Check(!elsewhere.HasHoles, "accumulate: weak blasts far apart do not add up");
        Check(Near(state.EnergyAt(new Point2(-3.9, 2.7)), 0, 1e-12), "accumulate: damage stays local");
    }

    private static void NearMisses()
    {
        // Two F-1 landed 3.3 m and 3.0 m from the wall (reach 2.5 m).
        var state = new WallState(TestWall());
        Check(!state.Apply(new WallImpact(new Point2(0, 1.0), 3.3, 1, ImpactSource.Damage)) && state.LastOutcome == ImpactOutcome.Weakened, "near miss: 3.3 m weakens the wall");
        Check(!state.Apply(new WallImpact(new Point2(0.4, 1.0), 3.0, 2, ImpactSource.Damage)) && state.LastOutcome == ImpactOutcome.Weakened, "near miss: 3.0 m adds to it");
        Check(state.Apply(new WallImpact(new Point2(0.2, 1.0), 3.1, 3, ImpactSource.Damage)) && state.LastOutcome == ImpactOutcome.Opened, "near miss: the third near miss breaks through");
        Check(!new WallState(TestWall()).Apply(new WallImpact(new Point2(0, 1.0), 4.0, 1, ImpactSource.Damage)) , "near miss: 4 m (1.6 x reach) does nothing");
        var fresh = new WallState(TestWall());
        fresh.Apply(new WallImpact(new Point2(0, 1.0), 4.1, 1, ImpactSource.Damage));
        Check(fresh.LastOutcome == ImpactOutcome.Missed && fresh.Impacts.Count == 0, "near miss: beyond the weakening reach nothing is recorded");
        var edge = new WallState(TestWall());
        edge.Apply(new WallImpact(new Point2(0, 1.0), 2.5, 1, ImpactSource.Damage));
        var atReach = edge.LastEnergy;
        var past = new WallState(TestWall());
        past.Apply(new WallImpact(new Point2(0, 1.0), 2.51, 1, ImpactSource.Damage));
        Check(Near(atReach, past.LastEnergy, 0.01), "near miss: energy is continuous at the reach");
    }

    private static void RepeatedImpacts()
    {
        var state = new WallState(TestWall());
        var areas = new List<double>();
        for (var sequence = 1; sequence <= 8; sequence++)
        {
            state.Apply(new WallImpact(new Point2(0, 1.4), 0.3, sequence, ImpactSource.Damage));
            areas.Add(state.OpenArea);
        }
        Check(areas[0] > 0 && areas[1] > areas[0] * 1.1, $"repeat: a second grenade on the same spot widens the hole ({areas[0]:0.00} -> {areas[1]:0.00} m2)");
        var growing = true;
        for (var index = 1; index < areas.Count; index++) growing &= areas[index] >= areas[index - 1] - 1e-9;
        Check(growing, "repeat: the hole never shrinks");
        var cap = TestWall().Damage.MaxHoleRadius + TestWall().Damage.CellSize;
        var reach = 0.0;
        foreach (var cell in state.Broken.Values)
            foreach (var p in cell.Polygon.Points) reach = Math.Max(reach, (p - new Point2(0, 1.4)).Length);
        Check(reach <= cap + 0.3 && areas[7] - areas[6] < 0.5, $"repeat: growth stops at the maximum radius ({reach:0.00} m)");
        Check(!state.Apply(new WallImpact(new Point2(0, 1.4), 0.3, 3, ImpactSource.Damage)) && state.LastOutcome == ImpactOutcome.Duplicate, "repeat: a duplicate event is ignored");
    }

    private static void Boundaries()
    {
        var definition = TestWall();
        definition.Damage.SnapToFloor = false;
        var state = new WallState(definition);
        // Top at 2.7: 0.1 m below the ceiling (2.8) -> absorbed.
        state.ApplyOutline(ConvexPolygon2.Rectangle(-1, 0, 1.2, 2.7), new WallImpact(new Point2(0, 0), 0, 1, ImpactSource.DevOpening));
        Check(Near(state.Holes[0].Bounds().Max.V, 2.8, 1e-9), "boundary: a 10 cm lintel under the ceiling is absorbed");
        var keep = new WallState(definition);
        keep.ApplyOutline(ConvexPolygon2.Rectangle(-1, 0, 1.2, 2.4), new WallImpact(new Point2(0, 0), 0, 1, ImpactSource.DevOpening));
        Check(Near(keep.Holes[0].Bounds().Max.V, 2.4, 1e-9), "boundary: a 40 cm lintel stays");
        var sill = new WallState(definition);
        sill.ApplyOutline(ConvexPolygon2.Rectangle(-1, 0, 0.12, 1.8), new WallImpact(new Point2(0, 0), 0, 1, ImpactSource.DevOpening));
        Check(Near(sill.Holes[0].Bounds().Min.V, 0.03, 1e-9), "boundary: a 9 cm sill above the floor is absorbed");
        var side = new WallState(definition);
        side.ApplyOutline(ConvexPolygon2.Rectangle(3.9 - 1, 3.9, 1.0, 2.0), new WallImpact(new Point2(0, 0), 0, 1, ImpactSource.DevOpening));
        Check(Near(side.Holes[0].Bounds().Max.U, 3.9, 1e-9), "boundary: region sides are not snapped (the wall goes on there)");
        var inside = true;
        foreach (var s in new[] { state, keep, sill, side })
            foreach (var p in s.Holes[0].Points) inside &= definition.RegionPolygon().Contains(p, 1e-9);
        Check(inside, "boundary: absorbed outlines stay in the region");
    }

    private static void Pillars()
    {
        var a = ConvexPolygon2.Rectangle(-1, 0, 0.5, 2);
        Check(Near(a.DistanceTo(ConvexPolygon2.Rectangle(0.1, 1, 0.5, 2)), 0.1, 1e-12), "distance: parallel edges");
        Check(a.DistanceTo(ConvexPolygon2.Rectangle(-0.5, 1, 0.5, 2)) == 0, "distance: overlapping polygons");
        Check(Near(a.DistanceTo(ConvexPolygon2.Rectangle(0.3, 1, 2.4, 3)), 0.5, 1e-12), "distance: corner to corner");

        var definition = TestWall();
        var state = new WallState(definition);
        state.ApplyOutline(ConvexPolygon2.Rectangle(-1.5, -0.5, 0.5, 2), new WallImpact(new Point2(0, 0), 0, 1, ImpactSource.Damage));
        state.ApplyOutline(ConvexPolygon2.Rectangle(-0.4, 0.6, 0.5, 2), new WallImpact(new Point2(0, 0), 0, 2, ImpactSource.Damage));
        Check(state.Holes.Count == 1 && state.LastOutcome == ImpactOutcome.Grew, "pillar: a 10 cm pillar between two holes is absorbed");
        var apart = new WallState(definition);
        apart.ApplyOutline(ConvexPolygon2.Rectangle(-1.5, -0.5, 0.5, 2), new WallImpact(new Point2(0, 0), 0, 1, ImpactSource.Damage));
        apart.ApplyOutline(ConvexPolygon2.Rectangle(0.0, 1.0, 0.5, 2), new WallImpact(new Point2(0, 0), 0, 2, ImpactSource.Damage));
        Check(apart.Holes.Count == 2, "pillar: a 50 cm pillar stays");
    }

    private static void EventLog()
    {
        var odd = new WallImpact(new Point2(-0.1 / 3, Math.PI), 1e-17 + 0.7, 42, ImpactSource.Rocket, 2.0000000000000004);
        var parsed = WallEventLog.Parse(WallEventLog.Format(odd));
        Check(parsed.Point.U == odd.Point.U && parsed.Point.V == odd.Point.V && parsed.PlaneDistance == odd.PlaneDistance && parsed.Strength == odd.Strength
              && parsed.Sequence == 42 && parsed.Source == ImpactSource.Rocket, "events: format/parse is bit-exact");
        Check(Throws<FormatException>(() => WallEventLog.Parse("1;0;0;0;1;laser")), "events: unknown sources rejected");
        Check(Throws<FormatException>(() => WallEventLog.Parse("1;2;3")), "events: short lines rejected");

        var definition = TestWall();
        definition.DevOpening = new List<double[]> { new double[] { -0.5, 0.03 }, new double[] { 0.5, 0.03 }, new double[] { 0.5, 2.0 }, new double[] { -0.5, 2.0 } };
        var live = new WallState(definition);
        var lines = new List<string>();
        var random = new Random(7);
        var dev = new WallImpact(new Point2(0, 0), 0, 0, ImpactSource.DevOpening);
        live.ApplyOutline(definition.DevOpeningPolygon(), dev);
        lines.Add(WallEventLog.Format(dev));
        for (var sequence = 1; sequence <= 60; sequence++)
        {
            var impact = new WallImpact(new Point2(-3.8 + random.NextDouble() * 7.6, random.NextDouble() * 2.8), random.NextDouble() * 3, sequence,
                sequence % 5 == 0 ? ImpactSource.Rocket : ImpactSource.Explosion, sequence % 5 == 0 ? 3.0 : ExplosiveStrength.FromBlastRadius(4 + random.NextDouble() * 6));
            live.Apply(impact);
            var outcome = live.LastOutcome;
            if (outcome != ImpactOutcome.Missed && outcome != ImpactOutcome.Duplicate) lines.Add(WallEventLog.Format(impact));
        }
        var events = new List<WallImpact>();
        foreach (var line in lines) events.Add(WallEventLog.Parse(line));
        var replay = WallEventLog.Replay(definition, events);
        Check(WallEventLog.Fingerprint(replay) == WallEventLog.Fingerprint(live) && replay.Impacts.Count == live.Impacts.Count,
            $"events: replaying the logged events rebuilds the holes exactly ({live.Holes.Count} holes, {lines.Count} events)");
    }

    private static void Stress()
    {
        var definition = TestWall();
        var state = new WallState(definition);
        var random = new Random(11);
        var region = definition.RegionPolygon();
        var ok = true;
        var maxPieces = 0;
        for (var sequence = 1; sequence <= 400; sequence++)
        {
            state.Apply(new WallImpact(new Point2(-5 + random.NextDouble() * 10, -0.5 + random.NextDouble() * 4), random.NextDouble() * 4, sequence, ImpactSource.Damage,
                0.2 + random.NextDouble() * 3));
            maxPieces = Math.Max(maxPieces, state.Holes.Count);
            foreach (var hole in state.Holes)
                foreach (var p in hole.Points) ok &= region.Contains(p, 1e-9);
        }
        Check(ok && state.HasHoles && maxPieces <= 40, $"stress: 400 random impacts keep the cut pieces bounded and inside the region (at most {maxPieces} pieces, now {state.Holes.Count}, {state.OpenArea:0.0} m2 open)");
    }
}
