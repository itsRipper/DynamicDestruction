using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using DynamicDestruction.Pure;
using DynamicDestruction.Pure.Culling;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using static DynamicDestruction.Tests.TestKit;

namespace DynamicDestruction.Tests;

internal static class CullingTests
{
    public static void Run()
    {
        ViewHolds();
        ForcedSetDiffs();
        GateSkipsStandingStill();
        WallBoxes();
        CellGridFindsWhatAScanFinds();
        SpreadWorkKeepsOrder();
    }

    private static void CellGridFindsWhatAScanFinds()
    {
        var random = new Random(3);
        double Next(double from, double to) => from + random.NextDouble() * (to - from);
        var grid = new CellGrid();
        var cells = new List<(Vec3 Centre, double Radius)>();
        for (var id = 0; id < 5000; id++)
        {
            var cell = (new Vec3(Next(-90, 90), Next(-10, 20), Next(-90, 90)), id % 100 == 0 ? Next(8, 40) : Next(0.2, 5));
            cells.Add(cell);
            grid.Add(id, cell.Item1, cell.Item2);
        }
        var found = new List<int>();
        var missed = 0;
        var twice = 0;
        var most = 0;
        for (var query = 0; query < 50; query++)
        {
            var min = new Vec3(Next(-90, 80), Next(-10, 10), Next(-90, 80));
            var max = min + new Vec3(Next(0.5, 9), Next(0.5, 4), Next(0.5, 9));
            grid.Query(min, max, found);
            var set = new HashSet<int>(found);
            twice += found.Count - set.Count;
            most = Math.Max(most, found.Count);
            for (var id = 0; id < cells.Count; id++)
            {
                var (c, r) = cells[id];
                if (c.X + r >= min.X && c.X - r <= max.X && c.Y + r >= min.Y && c.Y - r <= max.Y && c.Z + r >= min.Z && c.Z - r <= max.Z && !set.Contains(id)) missed++;
            }
        }
        Check(missed == 0, "cell grid: finds every cell a full scan finds, big ones included");
        Check(twice == 0, "cell grid: reports a cell once");
        Check(most < cells.Count / 5, "cell grid: looks at a fraction of the cells");
    }

    private static void SpreadWorkKeepsOrder()
    {
        var log = new List<string>();
        IEnumerator Job(string name, int steps, bool fails = false)
        {
            for (var step = 0; step < steps; step++)
            {
                log.Add(name + step);
                yield return null;
            }
            if (fails) throw new InvalidOperationException();
        }
        var failed = new List<string>();
        var work = new SpreadWork((name, _) => failed.Add(name));
        work.Add("a", Job("a", 2, fails: true));
        work.Add("b", Job("b", 1));
        work.Step(0);
        Check(log.Count == 1 && work.Count == 2, "spread work: one step when the budget is spent");
        for (var frame = 0; frame < 10; frame++) work.Step(0);
        Check(string.Join(" ", log) == "a0 a1 b0" && failed.Count == 1 && failed[0] == "a" && work.Count == 0,
            "spread work: jobs run in order and a failing one does not stop the next");
        Check(SpreadWork.Budget(1 / 240.0, false, false) <= 0.51 && SpreadWork.Budget(1 / 30.0, false, false) <= 3 && SpreadWork.Budget(1 / 240.0, true, false) > 10,
            "spread work: small share while playing, large while loading");
    }

    private static void ForcedSetDiffs()
    {
        var set = new ForcedSet(10);
        var added = new List<int>();
        var removed = new List<int>();
        set.Begin();
        set.Mark(1); set.Mark(3); set.Mark(3);
        set.Commit(added, removed);
        Check(set.Count == 2 && added.Count == 2 && removed.Count == 0 && set.Contains(1) && set.Contains(3), "forced: first commit adds the marked ids once");
        set.Begin();
        set.Mark(3); set.Mark(4);
        set.Commit(added, removed);
        Check(added.Count == 1 && added[0] == 4 && removed.Count == 1 && removed[0] == 1 && set.Count == 2 && !set.Contains(1),
            "forced: second commit reports only the differences");
        set.Begin();
        set.Mark(3); set.Mark(4);
        set.Commit(added, removed);
        Check(added.Count == 0 && removed.Count == 0, "forced: an unchanged set reports nothing");
        set.Clear(removed);
        Check(set.Count == 0 && removed.Count == 2 && !set.Contains(3), "forced: clear releases everything");
        set.Begin();
        set.Mark(4);
        set.Commit(added, removed);
        Check(added.Count == 1 && added[0] == 4 && set.Count == 1, "forced: usable again after clear");
    }

    private static void GateSkipsStandingStill()
    {
        var gate = new UpdateGate();
        var eye = new Vec3(30, 1.6, -7);
        Check(gate.ShouldUpdate(eye, 1, 0.0), "gate: first call updates");
        Check(!gate.ShouldUpdate(eye, 1, 0.05), "gate: never twice within the interval");
        Check(!gate.ShouldUpdate(eye, 1, 0.5), "gate: standing still with unchanged holes skips");
        Check(!gate.Due(0.51) && gate.Due(0.55), "gate: a skipped look is not repeated every frame");
        Check(!gate.ShouldUpdate(eye + new Vec3(0.03, 0, 0), 1, 0.6), "gate: a 3 cm sway skips");
        Check(gate.ShouldUpdate(eye + new Vec3(0.1, 0, 0), 1, 0.7), "gate: moving 10 cm updates");
        Check(gate.ShouldUpdate(eye + new Vec3(0.1, 0, 0), 2, 0.85), "gate: a hole change updates without movement");
        Check(gate.Skipped == 2, "gate: skipped updates are counted");
        gate.Reset();
        Check(gate.ShouldUpdate(eye + new Vec3(0.1, 0, 0), 2, 0.86), "gate: reset forces the next update");
    }

    private static void WallBoxes()
    {
        var a = new WallBox(0, 1, 0, 1, 0, 1);
        Check(a.Overlaps(new WallBox(1, 2, 0.5, 2, -1, 0)), "wallbox: touching boxes overlap");
        Check(!a.Overlaps(new WallBox(1.01, 2, 0, 1, 0, 1)), "wallbox: separated in u");
        Check(!a.Overlaps(new WallBox(0, 1, 0, 1, 1.5, 2)), "wallbox: separated in depth");
        Check(a.Grown(0.5).Overlaps(new WallBox(1.4, 2, 0, 1, 0, 1)), "wallbox: grown reaches the neighbour");
        var hole = ConvexPolygon2.Rectangle(-8, -7.25, 0.03, 2.05);
        var grown = BreachView.Grown(hole, BreachView.Margin);
        var forward = BreachView.Probe(0.538, grown, true);
        var backward = BreachView.Probe(0.538, grown, false);
        Check(Near(forward.DepthMin, 0.538, 1e-12) && Near(forward.DepthMax, 1.538, 1e-12) && Near(forward.UMin, -8.25, 1e-9) && Near(forward.VMax, 2.3, 1e-9),
            "probe: forward slab starts at the far face and spans the grown outline");
        Check(Near(backward.DepthMin, -1, 1e-12) && Near(backward.DepthMax, 0, 1e-12), "probe: backward slab ends at the near face");
    }

    // Boxes on a grid on both sides of the hall wall (x 25..50, z -20..5, y 0..3).
    private static void ViewHolds()
    {
        var hold = new ViewHold();
        Check(hold.Update(true, 20, 0) && hold.Active, "view hold: an on-screen hole is active");
        Check(!hold.Update(false, 20, 1.0) && hold.Active, "view hold: stays active while turning away (hold)");
        Check(hold.Update(false, 20, 1.6) && !hold.Active, "view hold: off screen past the hold, it stops forcing");
        Check(hold.Update(false, 3, 1.7) && hold.Active, "view hold: standing next to a hole always counts as seen");
        Check(!hold.Update(false, 30, 3.1) && hold.Active && hold.Update(false, 30, 3.3) && !hold.Active, "view hold: near-eye hold also expires");
    }
}
