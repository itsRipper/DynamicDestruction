using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Debris;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using static DynamicDestruction.Tests.TestKit;

namespace DynamicDestruction.Tests;

internal static class DebrisTests
{
    public static void Run()
    {
        TorchJet();
        var wall = DamageTests.TestWall();
        var frame = wall.Frame();
        var profile = DebrisProfile.For(DebrisMaterial.Concrete);
        var hole = ConvexPolygon2.Rectangle(-0.5, 0.5, 0.03, 2.0);
        var blast = frame.World(new Point2(0, 1.0), -1.0); // 1 m in front of the wall
        var none = new ConvexPolygon2[0];

        var pieces = DebrisPlanner.Plan(wall, profile, none, new[] { hole }, blast, 1.0, 100, 42);
        var area = DebrisPlanner.OpenedArea(none, new[] { hole }, 42, out _, out _);
        Check(Near(area, hole.Area, hole.Area * 0.03), $"debris: opened area measured ({area:0.00} of {hole.Area:0.00} m2)");
        Check(pieces.Count == (int)System.Math.Round(area * profile.PerSquareMetre), $"debris: count follows area x material ({pieces.Count})");
        var inside = true;
        var forward = 0;
        var sizes = true;
        foreach (var piece in pieces)
        {
            var depth = frame.Depth(piece.Position);
            inside &= hole.Contains(frame.Project(piece.Position), 1e-9) && depth >= -1e-9 && depth <= wall.Thickness + 1e-9;
            if (piece.Velocity.Dot(frame.Normal) > 0) forward++;
            sizes &= piece.Size >= profile.MinSize - 1e-12 && piece.Size <= profile.MaxSize + 1e-12 && piece.Mass > 0 && piece.Shape >= 0 && piece.Shape < DebrisPlanner.ShapeVariants;
        }
        Check(inside, "debris: chunks start inside the opened hole, within the slab");
        var fit = true;
        foreach (var piece in pieces) fit &= DebrisPlanner.Fits(new[] { hole }, frame.Project(piece.Position), piece.Size * DebrisPlanner.Reach);
        Check(fit, "debris: every chunk starts clear of the floor and the remaining wall (no solver push-out)");

        // A grenade touching the wall throws plaster flakes at ~25 m/s.
        var plasterProfile = DebrisProfile.For(DebrisMaterial.Plaster);
        var touching = DebrisPlanner.Plan(wall, plasterProfile, none, new[] { hole }, frame.World(new Point2(0, 0.3), -0.05), 1.0, 100, 7);
        var fastest = 0.0;
        foreach (var piece in touching) fastest = System.Math.Max(fastest, piece.Velocity.Length);
        Check(touching.Count > 0 && fastest <= plasterProfile.MaxSpeed + 1e-9, $"debris: launch speed capped per material (plaster max {fastest:0.0} m/s)");
        var narrow = ConvexPolygon2.Rectangle(-0.05, 0.05, 0.03, 2.0);
        Check(DebrisPlanner.Plan(wall, profile, none, new[] { narrow }, blast, 1.0, 100, 9).TrueForAll(piece => piece.Size * DebrisPlanner.Reach <= 0.05 + 1e-9),
            "debris: a slit only throws chunks that fit through it");
        Check(forward > pieces.Count * 0.7, $"debris: most chunks fly away from the blast side ({forward}/{pieces.Count})");
        Check(sizes, "debris: sizes, masses and shapes within the profile");
        var again = DebrisPlanner.Plan(wall, profile, none, new[] { hole }, blast, 1.0, 100, 42);
        var same = again.Count == pieces.Count;
        for (var index = 0; same && index < pieces.Count; index++) same = again[index].Position.X == pieces[index].Position.X && again[index].Velocity.Z == pieces[index].Velocity.Z;
        Check(same, "debris: deterministic per event seed");

        var behind = DebrisPlanner.Plan(wall, profile, none, new[] { hole }, frame.World(new Point2(0, 1.0), wall.Thickness + 1.0), 1.0, 100, 42);
        var backward = 0;
        foreach (var piece in behind) if (piece.Velocity.Dot(frame.Normal) < 0) backward++;
        Check(backward > behind.Count * 0.7, "debris: a blast behind the wall throws chunks the other way");

        var capped = DebrisPlanner.Plan(wall, profile, none, new[] { hole }, blast, 1.0, 10, 42);
        Check(capped.Count == 10, "debris: per-event budget caps the count");
        Check(DebrisPlanner.Plan(wall, profile, none, new[] { hole }, blast, 1.0, 0, 42).Count == 0, "debris: zero budget spawns nothing");

        var bigger = ConvexPolygon2.Rectangle(-0.8, 0.8, 0.03, 2.3);
        var growth = DebrisPlanner.Plan(wall, profile, new[] { hole }, new[] { bigger }, blast, 1.0, 100, 43);
        var ring = true;
        foreach (var piece in growth) ring &= !hole.Contains(frame.Project(piece.Position), -1e-9) && bigger.Contains(frame.Project(piece.Position), 1e-9);
        var ringArea = DebrisPlanner.OpenedArea(new[] { hole }, new[] { bigger }, 43, out _, out _);
        Check(ring && growth.Count < pieces.Count && Near(ringArea, bigger.Area - hole.Area, 0.1), $"debris: a grown hole throws only its new ring ({growth.Count} chunks, {ringArea:0.00} m2)");
        Check(DebrisPlanner.Plan(wall, profile, new[] { hole }, new[] { hole }, blast, 1.0, 100, 44).Count == 0, "debris: an unchanged hole throws nothing");

        var strong = DebrisPlanner.Plan(wall, profile, none, new[] { hole }, blast, 3.0, 100, 42);
        double Speed(List<DebrisPiece> list)
        {
            var total = 0.0;
            foreach (var piece in list) total += piece.Velocity.Length;
            return total / System.Math.Max(1, list.Count);
        }
        Check(Speed(strong) > Speed(pieces) * 1.5, "debris: a stronger blast throws faster");

        var plaster = DebrisProfile.For(new WallDebris { Material = "plaster", Amount = 1 });
        var metal = DebrisProfile.For(new WallDebris { Material = "metal", Amount = 1 });
        Check(plaster.Material == DebrisMaterial.Plaster && plaster.Flatness < profile.Flatness && metal.Density > profile.Density && metal.PerSquareMetre < profile.PerSquareMetre,
            "debris: materials differ (plaster flakes, few heavy metal pieces)");
        Check(DebrisProfile.For(new WallDebris { Material = "brick", Amount = 0.5 }).PerSquareMetre == DebrisProfile.For(DebrisMaterial.Brick).PerSquareMetre * 0.5, "debris: amount scales the count");
        Check(Throws<System.FormatException>(() => new WallDebris { Material = "glass" }.Validate("w")), "debris: unknown material rejected");

        var slots = new DebrisSlots(3);
        var a = slots.Acquire(0, 10);
        var b = slots.Acquire(1, 10);
        var c = slots.Acquire(2, 10);
        Check(a != b && b != c && slots.LiveCount == 3, "slots: free slots first");
        var d = slots.Acquire(3, 10);
        Check(d == a && slots.Recycled == 1 && slots.LiveCount == 3, "slots: full pool recycles the oldest");
        var expired = new List<int>();
        slots.Expired(11.5, expired);
        Check(expired.Count == 1 && expired[0] == b, "slots: expiry by lifetime");
        slots.Release(b);
        Check(slots.LiveCount == 2 && slots.Acquire(12, 10) == b, "slots: released slots are reused");
        Check(new DebrisSlots(0).Acquire(0, 1) == -1, "slots: zero capacity never spawns");
        var resting = new DebrisSlots(2);
        var settled = resting.Acquire(0, 10);
        var flying = resting.Acquire(1, 10);
        resting.Extend(settled, 1800);
        var ended = new List<int>();
        resting.Expired(60, ended);
        Check(ended.Count == 1 && ended[0] == flying, "slots: a settled chunk outlives the flight lifetime");
        Check(resting.Acquire(61, 10) == settled, "slots: the budget still recycles the oldest, settled or not");

        var (positions, normals, uvs) = ChunkShape.Generate(3, 0.6);
        var shapesOk = true;
        for (var variant = 0; variant < 12; variant++)
            foreach (var flatness in new[] { 0.05, 0.2, 0.6, 1.0 })
            {
                var (p, n, u) = ChunkShape.Generate(variant, flatness);
                var ok = p.Length >= 12 && p.Length % 3 == 0 && n.Length == p.Length && u.Length == p.Length;
                for (var t = 0; ok && t < p.Length; t += 3)
                {
                    var normal = (p[t + 1] - p[t]).Cross(p[t + 2] - p[t]);
                    ok = normal.Normalized().Dot(n[t]) > 0.999;
                    for (var other = 0; ok && other < p.Length; other++) ok = normal.Normalized().Dot(p[other] - p[t]) <= 1e-6;
                }
                shapesOk &= ok;
            }
        Check(shapesOk, "chunk: every variant is a closed convex hull, faces and normals point outwards (Unity winding)");
        var (flat, _, _) = ChunkShape.Generate(3, 0.2);
        double Height(Vec3[] list)
        {
            double min = double.MaxValue, max = double.MinValue;
            foreach (var p in list) { min = System.Math.Min(min, p.Y); max = System.Math.Max(max, p.Y); }
            return max - min;
        }
        Check(Height(flat) < Height(positions) * 0.5, "chunk: flatness makes slabs");
        RebarStaysInItsHole();
        EdgeLumpsLineTheOpening();
    }

    private static void RebarStaysInItsHole()
    {
        var wall = DamageTests.TestWall();
        WallMaterials.Apply(wall, WallMaterials.Concrete);
        var frame = wall.Frame();
        var holes = new[] { ConvexPolygon2.Rectangle(-0.5, 0.3, 0.6, 1.5), ConvexPolygon2.Rectangle(0.1, 0.9, 0.9, 1.8) };
        var blast = frame.World(new Point2(0, 1.2), -1.0);
        var bars = Rebar.Plan(wall, holes, blast);
        var inside = true;
        var away = true;
        foreach (var bar in bars)
            foreach (var point in bar)
            {
                var p = frame.Project(point);
                var depth = frame.Depth(point);
                var near = false;
                foreach (var hole in holes)
                    near |= hole.Contains(p, 0.065);
                inside &= near;
                away &= depth >= Rebar.Cover - 1e-9;
            }
        Check(bars.Count > 10 && inside, $"rebar: bars cross the holes and end inside them ({bars.Count})");
        Check(away, "rebar: bars bend away from the blast, never towards it");
        Check(Rebar.Plan(wall, holes, blast).Count == bars.Count, "rebar: same wall and holes, same bars");
        WallMaterials.Apply(wall, WallMaterials.Brick);
        Check(Rebar.Plan(wall, holes, blast).Count == 0, "rebar: only in concrete");

        var spans = new List<(double A, double B)>();
        Rebar.Spans(holes, new Point2(0, 1.2), new Point2(1, 0), spans);
        Check(spans.Count == 1 && Near(spans[0].A, -0.5, 1e-9) && Near(spans[0].B, 0.9, 1e-9), "rebar: overlapping holes make one gap");
    }

    private static void EdgeLumpsLineTheOpening()
    {
        var wall = DamageTests.TestWall();
        WallMaterials.Apply(wall, WallMaterials.Concrete);
        var frame = wall.Frame();
        var holes = new[] { ConvexPolygon2.Rectangle(-0.5, 0.3, 0.6, 1.5), ConvexPolygon2.Rectangle(0.1, 0.9, 0.9, 1.8) };
        var lumps = EdgeChunks.Plan(wall, holes);
        var onEdge = true;
        var notInside = true;
        var inWall = true;
        foreach (var lump in lumps)
        {
            var p = frame.Project(lump.Centre);
            var near = false;
            foreach (var hole in holes) near |= hole.Contains(p, lump.Size) && !hole.Contains(p, -lump.Size);
            onEdge &= near;
            // Never deep inside the merged opening, where the two pieces overlap.
            notInside &= !(holes[0].Contains(p, -0.08) && holes[1].Contains(p, -0.08));
            var depth = frame.Depth(lump.Centre);
            inWall &= depth >= 0 && depth <= wall.Thickness;
        }
        Check(lumps.Count > 20 && onEdge && inWall, $"edge lumps: along the opening's edges, within the wall ({lumps.Count})");
        Check(notInside, "edge lumps: none on the internal edges between overlapping pieces");
        Check(EdgeChunks.Plan(wall, holes).Count == lumps.Count, "edge lumps: same wall and holes, same lumps");

        // Fracture cells of one blast abut: no lumps along their shared edges in the middle of the opening.
        var cells = new[] { ConvexPolygon2.Rectangle(-0.5, 0.3, 0.1, 1.5), ConvexPolygon2.Rectangle(0.1, 0.3, 0.7, 1.5) };
        var shared = 0;
        foreach (var lump in EdgeChunks.Plan(wall, cells))
            if (Math.Abs(frame.Project(lump.Centre).U - 0.1) < 0.05 && frame.Project(lump.Centre).V > 0.4 && frame.Project(lump.Centre).V < 1.4) shared++;
        Check(shared == 0, $"edge lumps: none on the edge two abutting pieces share ({shared})");
        var floating = 0;
        foreach (var bar in Rebar.Plan(wall, cells, frame.World(new Point2(0.1, 0.9), -1.0)))
            if (Open(cells, frame.Project(bar[0]))) floating++;
        Check(floating == 0, $"rebar: every bar is anchored in remaining concrete ({floating})");
        WallMaterials.Apply(wall, WallMaterials.ThickMetal);
        Check(EdgeChunks.Plan(wall, holes).Count == 0, "edge lumps: metal tears, it does not crumble");
    }

    // No material within 6 cm: the point lies well inside the opening.
    private static bool Open(ConvexPolygon2[] holes, Point2 p)
    {
        foreach (var offset in new[] { new Point2(0.06, 0), new Point2(-0.06, 0), new Point2(0, 0.06), new Point2(0, -0.06) })
        {
            var open = false;
            foreach (var hole in holes) open |= hole.Contains(p + offset);
            if (!open) return false;
        }
        return true;
    }

    private static void TorchJet()
    {
        var jet = new FlameJet();
        var (reach, wide, most) = (0.0, 0.0, 0);
        for (var frame = 0; frame < 600; frame++)
        {
            jet.Step(1 / 60.0, burning: true);
            most = System.Math.Max(most, jet.Count);
            for (var index = 0; index < jet.Count; index++)
            {
                var at = jet[index].Position;
                reach = System.Math.Max(reach, at.Z);
                wide = System.Math.Max(wide, System.Math.Sqrt(at.X * at.X + at.Y * at.Y));
            }
        }
        Check(most is > 5 and <= FlameJet.Capacity && reach is > 0.05 and < 0.097 && wide < 0.009,
            $"torch: a short narrow jet along +Z ({most} particles, {reach:0.000} m long, {wide:0.0000} m wide)");
        for (var frame = 0; frame < 4; frame++) jet.Step(1 / 60.0, burning: false);
        Check(jet.Count == 0, "torch: the jet dies out when the trigger is released");
    }
}
