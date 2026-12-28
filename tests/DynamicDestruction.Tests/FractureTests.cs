using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Debris;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using static DynamicDestruction.Tests.TestKit;

namespace DynamicDestruction.Tests;

internal static class FractureTests
{
    public static void Run()
    {
        Pattern();
        Openings();
        Slabs();
        Cost();
    }

    private static void Cost()
    {
        var definition = DamageTests.TestWall();
        definition.WallId = "test.hall";
        definition.Region = new List<double[]> { new double[] { -15, 0.03 }, new double[] { 15, 0.03 }, new double[] { 15, 10 }, new double[] { -15, 10 } };
        WallMaterials.Apply(definition, WallMaterials.Plaster);
        var state = new WallState(definition);
        var random = new Random(3);
        var worst = 0.0;
        var worstApply = 0.0;
        var worstPieces = 0.0;
        var timer = new System.Diagnostics.Stopwatch();
        for (var sequence = 1; sequence <= 25; sequence++)
        {
            timer.Restart();
            state.Apply(new WallImpact(new Point2(-12 + random.NextDouble() * 24, 0.5 + random.NextDouble() * 8), random.NextDouble() * 1.5, sequence, ImpactSource.Damage));
            var applyMs = timer.Elapsed.TotalMilliseconds;
            var pieces = state.Holes.Count;
            var piecesMs = timer.Elapsed.TotalMilliseconds - applyMs;
            var openings = state.Openings.Count;
            worst = Math.Max(worst, timer.Elapsed.TotalMilliseconds);
            worstApply = Math.Max(worstApply, applyMs);
            worstPieces = Math.Max(worstPieces, piecesMs);
        }
        Info($"cells: hall wall, 25 grenades: {state.Broken.Count} cells, {state.Holes.Count} cut pieces, {state.Openings.Count} openings, worst impact {worst:0.0} ms (apply {worstApply:0.0}, pieces {worstPieces:0.0})");
        Check(worst < 25, $"cells: one impact plus its cut pieces costs little on the main thread ({worst:0.0} ms)");
    }

    private static void Pattern()
    {
        var region = ConvexPolygon2.Rectangle(-4, 4, 0.03, 2.8);
        var pattern = new FracturePattern(region, 0.42, FracturePattern.Seed("test.cells"));
        var cells = new List<FractureCell>();
        pattern.CellsNear(new Point2(0, 1.4), 10, cells);
        var area = 0.0;
        foreach (var cell in cells) area += cell.Area;
        Check(Near(area, region.Area, 1e-6), $"cells: the pattern tiles the region exactly ({area:0.0000} of {region.Area:0.0000} m2, {cells.Count} cells)");
        var overlaps = 0;
        for (var a = 0; a < cells.Count; a++)
            for (var b = a + 1; b < cells.Count; b++)
            {
                var overlap = cells[a].Polygon.Intersect(cells[b].Polygon);
                if (overlap != null && overlap.Area > 1e-9) overlaps++;
            }
        Check(overlaps == 0, "cells: no two cells overlap");
        var ownSite = true;
        foreach (var cell in cells)
        {
            var site = pattern.Site(cell.I, cell.J);
            if (region.Contains(site)) ownSite &= cell.Polygon.Contains(site, 1e-9);
        }
        Check(ownSite, "cells: every cell holds its own site (Voronoi)");
        var again = new FracturePattern(region, 0.42, FracturePattern.Seed("test.cells"));
        var same = true;
        foreach (var cell in cells)
        {
            var twin = again.Cell(cell.I, cell.J);
            same &= twin != null && Near(twin.Area, cell.Area, 1e-12) && twin.Threshold == cell.Threshold;
        }
        Check(same, "cells: the pattern is deterministic per wall");
        var neighbours = 0;
        foreach (var _ in pattern.Neighbours(cells[cells.Count / 2])) neighbours++;
        Check(neighbours >= 3 && neighbours <= 10, $"cells: a cell has a handful of edge neighbours ({neighbours})");
    }

    private static void Openings()
    {
        var definition = DamageTests.TestWall();
        WallMaterials.Apply(definition, WallMaterials.Plaster);
        var state = new WallState(definition);
        Check(state.Apply(new WallImpact(new Point2(0, 1.4), 0.3, 1, ImpactSource.Damage)), "opening: one grenade breaks a plaster wall");
        var covered = true;
        foreach (var cell in state.Broken.Values)
        {
            var hit = false;
            foreach (var piece in state.Holes) hit |= piece.Contains(cell.Centroid);
            covered &= hit;
        }
        Check(covered, $"opening: the cut pieces cover every broken cell ({state.Broken.Count} cells, {state.Holes.Count} pieces)");
        var intactCovered = 0;
        var near = new List<FractureCell>();
        state.Pattern.CellsNear(new Point2(0, 1.4), 3, near);
        foreach (var cell in near)
        {
            if (state.Broken.ContainsKey(cell.Key)) continue;
            foreach (var piece in state.Holes)
                if (piece.Contains(cell.Centroid)) intactCovered++;
        }
        Check(intactCovered == 0, "opening: no cut piece reaches into an intact cell");
        Check(state.Holes.Count < state.Broken.Count, $"opening: cells are merged into fewer convex pieces ({state.Holes.Count} for {state.Broken.Count})");
        var radii = new List<double>();
        foreach (var cell in state.Broken.Values) radii.Add((cell.Centroid - new Point2(0, 1.4)).Length);
        radii.Sort();
        Check(radii.Count > 4, "opening: several cells break");

        var hard = DamageTests.TestWall();
        WallMaterials.Apply(hard, WallMaterials.Concrete);
        var concrete = new WallState(hard);
        concrete.Apply(new WallImpact(new Point2(0, 1.4), 0.3, 1, ImpactSource.Damage));
        Check(!concrete.HasHoles && concrete.LastOutcome == ImpactOutcome.Weakened, "opening: one grenade only weakens 0.3 m concrete");
        concrete.Apply(new WallImpact(new Point2(0.1, 1.4), 0.3, 2, ImpactSource.Damage));
        Check(concrete.HasHoles, $"opening: a second grenade on the spot breaks it ({concrete.OpenArea:0.00} m2)");
        var replay = WallState.Replay(hard, concrete);
        Check(replay.Broken.Count == concrete.Broken.Count && Near(replay.OpenArea, concrete.OpenArea, 1e-12), "opening: replaying the impacts breaks the same cells");

        var edge = new WallState(definition);
        edge.Apply(new WallImpact(new Point2(4.6, 1.4), 0.3, 1, ImpactSource.Damage));
        var outcome = edge.LastOutcome;
        Check(outcome != ImpactOutcome.Missed || edge.Impacts.Count == 0, "opening: a recorded impact is never reported as missed (its sequence would be reused)");
    }

    private static void Slabs()
    {
        var definition = DamageTests.TestWall();
        WallMaterials.Apply(definition, WallMaterials.Brick);
        var state = new WallState(definition);
        state.Apply(new WallImpact(new Point2(0, 1.4), 0.2, 1, ImpactSource.Damage));
        state.Apply(new WallImpact(new Point2(0, 1.4), 0.2, 2, ImpactSource.Damage));
        var cells = new List<FractureCell>(state.Broken.Values);
        Check(cells.Count > 0, "slabs: the brick wall broke");
        var blast = definition.Frame().World(new Point2(0, 1.4), -0.2);
        var profile = DebrisProfile.For(DebrisMaterial.Brick);
        var outlines = cells.ConvertAll(cell => cell.Polygon);
        var slabs = CellDebris.Plan(definition, profile, outlines, blast, 1, false, 8, 99);
        var small = slabs.Count == 8;
        foreach (var slab in slabs) small &= slab.Radius < CellDebris.MaxFragment * 0.75 + definition.Thickness;
        Check(small, $"slabs: broken cells leave as small fragments up to the budget ({slabs.Count})");
        var frame = definition.Frame();
        var ok = true;
        foreach (var slab in slabs)
        {
            foreach (var p in slab.Front) ok &= Near(frame.Depth(slab.Centre + p), 0.01, 1e-6);
            foreach (var p in slab.Back) ok &= Near(frame.Depth(slab.Centre + p), definition.Thickness - 0.01, 1e-6);
            ok &= slab.Velocity.Dot(frame.Normal) > 0;
        }
        Check(ok, "slabs: each slab spans the wall's thickness and flies away from the blast side");
        var clear = true;
        foreach (var slab in slabs)
            foreach (var p in slab.Outline)
            {
                var inCell = false;
                foreach (var cell in cells) inCell |= cell.Polygon.Contains(p, -CellDebris.Inset * 0.5);
                clear &= inCell;
            }
        Check(clear, "slabs: slabs start inset inside their cells (clear of the remaining wall)");
        var again = CellDebris.Plan(definition, profile, outlines, blast, 1, false, 8, 99);
        var wound = true;
        foreach (var slab in slabs)
        {
            var mesh = ShapeMesh.Slab(slab);
            for (var at = 0; at < mesh.Triangles.Count; at += 3)
            {
                var a = mesh.Positions[mesh.Triangles[at]];
                var face = (mesh.Positions[mesh.Triangles[at + 1]] - a).Cross(mesh.Positions[mesh.Triangles[at + 2]] - a);
                wound &= face.Dot(mesh.Normals[mesh.Triangles[at]]) > 0 && face.Dot(a + mesh.Positions[mesh.Triangles[at + 1]] + mesh.Positions[mesh.Triangles[at + 2]]) > 0;
            }
        }
        Check(wound, "slab mesh: every face and normal points outwards");
        var turned = ShapeMesh.Turn(new Vec3(30, 50, 70)).Direction(new Vec3(1, 2, 3));
        var step = ShapeMesh.Turn(new Vec3(0, 50, 0)).Direction(ShapeMesh.Turn(new Vec3(30, 0, 0)).Direction(ShapeMesh.Turn(new Vec3(0, 0, 70)).Direction(new Vec3(1, 2, 3))));
        Check((turned - step).Length < 1e-9 && (ShapeMesh.Turn(new Vec3(90, 0, 0)).Direction(new Vec3(0, 0, 1)) - new Vec3(0, -1, 0)).Length < 1e-9,
            "shape mesh: turns like Quaternion.Euler");
        Check(again.Count == slabs.Count && again[0].Velocity.X == slabs[0].Velocity.X, "slabs: planning is deterministic");
    }
}
