using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;

namespace DynamicDestruction.Pure.Structure;

public sealed class StructureElement
{
    internal StructureElement(int id, WallDefinition definition, bool destructible)
    {
        Id = id;
        Definition = definition;
        Destructible = destructible;
        var frame = definition.Frame();
        IsFloor = Math.Abs(frame.Normal.Y) > 0.9;
        var region = definition.CoreRegionPolygon();
        var (min, max) = region.Bounds();
        Corners = new[]
        {
            frame.World(new Point2(min.U, min.V), 0), frame.World(new Point2(max.U, min.V), 0),
            frame.World(new Point2(max.U, max.V), 0), frame.World(new Point2(min.U, max.V), 0),
        };
        var thickness = definition.Thickness;
        if (IsFloor)
        {
            Bottom = Math.Min(Corners[0].Y, Corners[0].Y + frame.Normal.Y * thickness);
            Top = Math.Max(Corners[0].Y, Corners[0].Y + frame.Normal.Y * thickness);
            XMin = Math.Min(Math.Min(Corners[0].X, Corners[1].X), Math.Min(Corners[2].X, Corners[3].X));
            XMax = Math.Max(Math.Max(Corners[0].X, Corners[1].X), Math.Max(Corners[2].X, Corners[3].X));
            ZMin = Math.Min(Math.Min(Corners[0].Z, Corners[1].Z), Math.Min(Corners[2].Z, Corners[3].Z));
            ZMax = Math.Max(Math.Max(Corners[0].Z, Corners[1].Z), Math.Max(Corners[2].Z, Corners[3].Z));
        }
        else
        {
            Bottom = Math.Min(Corners[0].Y, Corners[2].Y);
            Top = Math.Max(Corners[0].Y, Corners[2].Y);
            // Footprint: the bottom edge at mid-thickness, in plan.
            var half = frame.Normal * (thickness / 2);
            FootA = frame.World(new Point2(min.U, min.V), 0) + half;
            FootB = frame.World(new Point2(max.U, min.V), 0) + half;
            XMin = Math.Min(FootA.X, FootB.X) - thickness;
            XMax = Math.Max(FootA.X, FootB.X) + thickness;
            ZMin = Math.Min(FootA.Z, FootB.Z) - thickness;
            ZMax = Math.Max(FootA.Z, FootB.Z) + thickness;
        }
    }

    public int Id { get; }
    public WallDefinition Definition { get; }
    // Anchors the game must keep (exterior walls, roofs) carry load but never fail.
    public bool Destructible { get; }
    public bool IsFloor { get; }
    public double Bottom { get; }
    public double Top { get; }
    public double XMin { get; }
    public double XMax { get; }
    public double ZMin { get; }
    public double ZMax { get; }
    internal Vec3[] Corners { get; }
    internal Vec3 FootA { get; }
    internal Vec3 FootB { get; }
    // Along the bottom edge (walls) or the perimeter (floors).
    public List<Sample> Samples { get; } = new List<Sample>();
    public List<int> Dependents { get; } = new List<int>();
}

public sealed class Sample
{
    public List<int> Supporters { get; } = new List<int>();
    // Nothing discovered here: unknown structure (ground, columns, undiscovered walls) holds it.
    public bool Anchored => Supporters.Count == 0;
}

public sealed class StructureOptions
{
    public double SampleSpacing { get; set; } = 0.5;
    // Vertical gap still counted as contact between a top and a bottom face (m).
    public double ContactGap { get; set; } = 0.25;
    // Horizontal reach of a wall's support around its footprint (m).
    public double ContactReach { get; set; } = 0.45;
    // Largest gap between a wall and the wall of the same plane below it (a floor slab between storeys, m).
    public double MaxStackGap { get; set; } = 1.3;
    // An element falls when fewer than this fraction of its support samples are held.
    public double MinSupported { get; set; } = 0.5;
    // A wall falls when less than this fraction of it is left standing (the rest crumbles).
    public double WallMinIntegrity { get; set; } = 0.4;
    // A floor falls when less than this fraction of it is left.
    public double FloorMinIntegrity { get; set; } = 0.3;
}

public readonly struct CollapseStep
{
    public CollapseStep(int element, int wave, string reason)
    {
        Element = element;
        Wave = wave;
        Reason = reason;
    }

    public int Element { get; }
    public int Wave { get; }
    public string Reason { get; }
}

// Approximate structural integrity for gameplay, not engineering. Walls stand on floors, lower
// walls of the same plane or unknown ground; floors rest on the walls under their edges and on neighbouring
// floors. A support sample is held while any supporter stands; samples nothing touches count as held by unknown
// structure, so collapse only spreads through supports the graph knows. Failures propagate in waves that the
// runtime stages over time.
public sealed class StructureGraph
{
    private readonly StructureOptions _options;

    private StructureGraph(List<StructureElement> elements, StructureOptions options)
    {
        Elements = elements;
        _options = options;
    }

    public IReadOnlyList<StructureElement> Elements { get; }

    public static StructureGraph Build(IReadOnlyList<WallDefinition> definitions, IReadOnlyList<bool> destructible, StructureOptions? options = null)
    {
        options ??= new StructureOptions();
        var elements = new List<StructureElement>(definitions.Count);
        for (var index = 0; index < definitions.Count; index++) elements.Add(new StructureElement(index, definitions[index], destructible[index]));
        var index3 = new WallIndex(6.0);
        foreach (var element in elements)
            index3.Add(new Vec3(element.XMin, element.Bottom, element.ZMin), new Vec3(element.XMax, element.Top, element.ZMax));
        var near = new List<int>();
        foreach (var element in elements)
        {
            foreach (var point in SamplePoints(element, options.SampleSpacing))
            {
                var sample = new Sample();
                index3.Query(point, options.ContactReach + options.ContactGap + 0.1, near);
                foreach (var other in near)
                {
                    if (other == element.Id) continue;
                    if (Supports(elements[other], element, point, options)) sample.Supporters.Add(other);
                }
                element.Samples.Add(sample);
                foreach (var supporter in sample.Supporters)
                    if (!elements[supporter].Dependents.Contains(element.Id)) elements[supporter].Dependents.Add(element.Id);
            }
        }
        return new StructureGraph(elements, options);
    }

    private static IEnumerable<Vec3> SamplePoints(StructureElement element, double spacing)
    {
        if (!element.IsFloor)
        {
            var length = (element.FootB - element.FootA).Length;
            var count = Math.Max(2, (int)Math.Ceiling(length / spacing) + 1);
            for (var k = 0; k < count; k++)
            {
                var p = Vec3.Lerp(element.FootA, element.FootB, (k + 0.5) / count);
                yield return new Vec3(p.X, element.Bottom, p.Z);
            }
            yield break;
        }
        for (var edge = 0; edge < 4; edge++)
        {
            var a = element.Corners[edge];
            var b = element.Corners[(edge + 1) % 4];
            var length = (b - a).Length;
            var count = Math.Max(2, (int)Math.Ceiling(length / spacing));
            for (var k = 0; k < count; k++)
            {
                var p = Vec3.Lerp(a, b, (k + 0.5) / count);
                yield return new Vec3(p.X, element.Bottom, p.Z);
            }
        }
    }

    private static bool Supports(StructureElement support, StructureElement element, Vec3 point, StructureOptions options)
    {
        var reach = options.ContactReach;
        if (!element.IsFloor)
        {
            // A wall stands on a floor whose top meets its bottom, or on a lower wall of the same plane
            // (also across a floor slab between storeys: walls are stacked through the floor).
            if (support.IsFloor)
                return Math.Abs(support.Top - element.Bottom) <= options.ContactGap && InPlan(support, point, reach);
            var gap = element.Bottom - support.Top;
            if (gap < -options.ContactGap || gap > options.MaxStackGap) return false;
            return DistanceToFoot(support, point) <= Math.Max(0.1, element.Definition.Thickness / 2 + 0.05)
                && Math.Abs(support.Definition.Frame().Normal.Dot(element.Definition.Frame().Normal)) > 0.99;
        }
        if (!support.IsFloor)
        {
            // A floor rests on walls whose top meets its bottom near the sample.
            return Math.Abs(support.Top - element.Bottom) <= options.ContactGap && DistanceToFoot(support, point) <= reach;
        }
        // Neighbouring floor at the same level that continues past this edge.
        return Math.Abs(support.Top - element.Top) <= 0.05 && Math.Abs(support.Bottom - element.Bottom) <= 0.05 && InPlan(support, point, 0.15);
    }

    private static bool InPlan(StructureElement floor, Vec3 p, double margin) =>
        p.X >= floor.XMin - margin && p.X <= floor.XMax + margin && p.Z >= floor.ZMin - margin && p.Z <= floor.ZMax + margin;

    private static double DistanceToFoot(StructureElement wall, Vec3 p)
    {
        var a = new Vec3(wall.FootA.X, 0, wall.FootA.Z);
        var b = new Vec3(wall.FootB.X, 0, wall.FootB.Z);
        var q = new Vec3(p.X, 0, p.Z);
        var ab = b - a;
        var t = ab.Dot(ab) < 1e-12 ? 0 : Math.Max(0, Math.Min(1, (q - a).Dot(ab) / ab.Dot(ab)));
        return (a + ab * t - q).Length;
    }

    public double Supported(int element, Func<int, bool> fallen)
    {
        var samples = Elements[element].Samples;
        if (samples.Count == 0) return 1;
        var held = 0;
        foreach (var sample in samples)
        {
            if (sample.Anchored) { held++; continue; }
            foreach (var supporter in sample.Supporters)
                if (!fallen(supporter)) { held++; break; }
        }
        return (double)held / samples.Count;
    }

    // Wave 0 is elements whose own integrity fell below the limit, then everything that loses support, wave by wave.
    // Anchors never fall.
    public List<CollapseStep> Evaluate(Func<int, double> integrity, ISet<int> fallen) => Evaluate(integrity, fallen, _ => true);

    // Elements for which canFall is false hold like anchors (protected objects, failed walls).
    public List<CollapseStep> Evaluate(Func<int, double> integrity, ISet<int> fallen, Func<int, bool> canFall)
    {
        var steps = new List<CollapseStep>();
        var down = new HashSet<int>(fallen);
        var wave = new List<int>();
        foreach (var element in Elements)
        {
            if (!element.Destructible || down.Contains(element.Id) || !canFall(element.Id)) continue;
            var limit = element.IsFloor ? _options.FloorMinIntegrity : _options.WallMinIntegrity;
            if (integrity(element.Id) < limit)
            {
                wave.Add(element.Id);
                steps.Add(new CollapseStep(element.Id, 0, "integrity"));
            }
        }
        foreach (var id in wave) down.Add(id);
        // Elements already down (earlier collapses) may leave dependents unsupported too.
        var check = new List<int>(wave);
        check.AddRange(fallen);
        var number = 0;
        while (check.Count > 0)
        {
            number++;
            var candidates = new SortedSet<int>();
            foreach (var id in check)
                foreach (var dependent in Elements[id].Dependents)
                    if (!down.Contains(dependent) && Elements[dependent].Destructible && canFall(dependent)) candidates.Add(dependent);
            var next = new List<int>();
            foreach (var id in candidates)
                if (Supported(id, down.Contains) < _options.MinSupported) next.Add(id);
            foreach (var id in next)
            {
                down.Add(id);
                steps.Add(new CollapseStep(id, number, "support"));
            }
            check = next;
        }
        return steps;
    }
}
