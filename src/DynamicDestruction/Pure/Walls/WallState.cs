using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;
using System.Runtime.CompilerServices;

namespace DynamicDestruction.Pure.Walls;

// The sequence identifies the event: the same sequence twice is one event (replay, network duplicates).
// Strength 1 = reference grenade.
public readonly struct WallImpact
{
    public WallImpact(Point2 point, double planeDistance, int sequence, ImpactSource source, double strength = 1.0)
    {
        Point = point;
        PlaneDistance = planeDistance;
        Sequence = sequence;
        Source = source;
        Strength = strength;
    }

    public Point2 Point { get; }
    public double PlaneDistance { get; }
    public int Sequence { get; }
    public ImpactSource Source { get; }
    public double Strength { get; }
}

// Relative explosive strength from the game's blast radius (item MaxExplosionDistance).
public static class ExplosiveStrength
{
    // F-1 and RGD-5: 7 m.
    public const double ReferenceBlastRadius = 7.0;

    // Hole area scales with charge^(2/3), blast radius with charge^(1/3): strength = (r / r_ref)^2, clamped to 0.1..4.
    public static double FromBlastRadius(double maxExplosionDistance)
    {
        if (double.IsNaN(maxExplosionDistance) || maxExplosionDistance <= 0) return 1.0;
        var ratio = maxExplosionDistance / ReferenceBlastRadius;
        return Math.Max(0.1, Math.Min(4.0, ratio * ratio));
    }
}

public enum ImpactOutcome
{
    Missed,
    Duplicate,
    // Recorded; the accumulated damage is still below WallDamage.OpenEnergy.
    Weakened,
    // Recorded; the new outline lies inside an existing hole.
    AlreadyOpen,
    Opened,
    // Merged with (or absorbed) existing holes.
    Grew,
    // Too weak for the material (WallDamage.MinHitEnergy): not recorded.
    Resisted,
}

public static class DamagePolygon
{
    public static List<Point2> Points(Point2 centre, double radius, int count, double jitter, ulong seed)
    {
        var state = seed;
        var points = new List<Point2>(count);
        var phase = Next(ref state) * Math.PI * 2 / count;
        for (var index = 0; index < count; index++)
        {
            var angle = phase + index * Math.PI * 2 / count + (Next(ref state) - 0.5) * (Math.PI / count);
            var r = radius * (1 + (Next(ref state) * 2 - 1) * jitter);
            points.Add(new Point2(centre.U + Math.Cos(angle) * r, centre.V + Math.Sin(angle) * r));
        }
        return points;
    }

    // Broken chunks around a blast core, each convex: an inner edge inside the core and an uneven outer edge; their
    // union with the core gives a notched outline.
    public static List<List<Point2>> Chunks(Point2 centre, double radius, int count, ulong seed)
    {
        var state = seed ^ 0xD1B54A32D192ED03UL;
        var chunks = new List<List<Point2>>(count);
        var phase = Next(ref state) * Math.PI * 2;
        for (var index = 0; index < count; index++)
        {
            var angle = phase + (index + (Next(ref state) - 0.5) * 0.6) * Math.PI * 2 / count;
            var half = (0.16 + 0.22 * Next(ref state)) * Math.PI * 2 / count * 1.6;
            var outer = radius * (1.08 + 0.32 * Next(ref state));
            var chunk = new List<Point2>(5);
            void Add(double a, double r) => chunk.Add(new Point2(centre.U + Math.Cos(a) * r, centre.V + Math.Sin(a) * r));
            Add(angle - half, radius * 0.6);
            Add(angle + half, radius * 0.6);
            Add(angle + half * (0.35 + 0.4 * Next(ref state)), outer * (0.8 + 0.15 * Next(ref state)));
            Add(angle + (Next(ref state) - 0.5) * half * 0.5, outer);
            Add(angle - half * (0.35 + 0.4 * Next(ref state)), outer * (0.8 + 0.15 * Next(ref state)));
            chunks.Add(chunk);
        }
        return chunks;
    }

    public static ulong Seed(string wallId, int sequence)
    {
        // FNV-1a over the id, mixed with the sequence: stable across runtimes and processes.
        var hash = 14695981039346656037UL;
        foreach (var ch in wallId)
        {
            hash ^= ch;
            hash *= 1099511628211UL;
        }
        hash ^= (ulong)sequence * 0x9E3779B97F4A7C15UL;
        return hash;
    }

    private static double Next(ref ulong state)
    {
        state += 0x9E3779B97F4A7C15UL;
        var z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        z ^= z >> 31;
        return (z >> 11) * (1.0 / (1UL << 53));
    }
}

public sealed class WallState
{
    public const double MergeSlack = 0.15;
    // Hull slack accepted to remove a thin pillar between two holes.
    public const double StripSlack = 0.6;
    public const int MaxHoles = 20;
    // Each chunk is one more cut pass over the wall's region.
    public const int BlastChunks = 4;
    // Openings smaller than this (m²) are not cut: a sliver clipped at the region edge only weakens.
    public const double MinHoleArea = 0.05;
    private readonly List<Point2> _run = new();
    private readonly List<WallImpact> _impacts = new();
    private readonly HashSet<int> _sequences = new();
    private readonly List<(Point2 Centre, double Energy)> _deposits = new();
    private readonly List<ConvexPolygon2> _holes = new();
    private readonly Dictionary<long, FractureCell> _broken = new();
    private readonly List<FractureCell> _near = new();
    private List<ConvexPolygon2>? _pieces;
    private List<ConvexPolygon2>? _openings;
    private readonly ConvexPolygon2 _region;
    private readonly (Point2 Min, Point2 Max) _bounds;

    // Hole pieces overlap by this much so rims on shared cell edges fall inside the neighbour and are trimmed.
    public const double PieceOverlap = 0.015;

    public WallState(WallDefinition definition)
    {
        Definition = definition;
        _region = definition.CutRegionPolygon();
        _bounds = _region.Bounds();
        Core = definition.CoreRegionPolygon();
        Pattern = new FracturePattern(definition.RegionPolygon(), definition.Damage.CellSize, FracturePattern.Seed(definition.WallId));
    }

    public WallDefinition Definition { get; }
    public ConvexPolygon2 Core { get; }
    public FracturePattern Pattern { get; }
    // Broken fracture cells by key (debris comes from the ones not shown yet).
    public IReadOnlyDictionary<long, FractureCell> Broken => _broken;
    // Convex pieces whose union is the opening: per group of broken cells a convex core (when one fits) plus the cells
    // along its edge, each grown by PieceOverlap; then the fixed outlines.
    public IReadOnlyList<ConvexPolygon2> Holes => _pieces ??= BuildPieces();
    public bool HasHoles => _holes.Count > 0 || _broken.Count > 0;
    // One convex outline per opening (hull of each connected group of broken cells, plus the fixed
    // outlines): slightly larger than the opening, for what only needs to know where one can see
    // through (culling), not the exact edge.
    public IReadOnlyList<ConvexPolygon2> Openings => _openings ??= BuildOpenings();
    public int Revision
    {
        get => _revision;
        private set
        {
            _revision = value;
            Changed?.Invoke();
        }
    }

    private int _revision;
    public Action? Changed { get; set; }
    public IReadOnlyList<WallImpact> Impacts => _impacts;
    public ImpactOutcome LastOutcome { get; private set; }
    public double LastEnergy { get; private set; }
    public double ContactProgress { get; private set; }

    public double OpenArea
    {
        get
        {
            var area = 0.0;
            foreach (var cell in _broken.Values)
                if (!InsideOutline(cell)) area += cell.Area;
            for (var a = 0; a < _holes.Count; a++)
            {
                area += _holes[a].Area;
                var box = _holes[a].Bounds();
                for (var b = a + 1; b < _holes.Count; b++)
                {
                    var other = _holes[b].Bounds();
                    if (box.Max.U <= other.Min.U || box.Min.U >= other.Max.U ||
                        box.Max.V <= other.Min.V || box.Min.V >= other.Max.V) continue;
                    area -= _holes[a].Intersect(_holes[b])?.Area ?? 0;
                }
            }
            return area;
        }
    }

    public double EnergyAt(Point2 point)
    {
        var spread = Definition.Damage.HoleRadius * Definition.Damage.ImpactSpread;
        var energy = 0.0;
        foreach (var (centre, deposit) in _deposits)
        {
            var x = (point - centre).Length / spread;
            if (x < 1) energy += deposit * (1 - x * x);
        }
        return energy;
    }

    public bool InReach(WallImpact impact)
    {
        var damage = Definition.Damage;
        var strength = Math.Max(0, impact.Strength);
        var reach = damage.MaxPlaneDistance * Math.Max(0.5, Math.Min(2.0, Math.Sqrt(strength)));
        var (regionMin, regionMax) = _region.Bounds();
        // The hole radius depends on the material, unknown before the fit: the largest any material opens.
        var nominal = Math.Max(damage.HoleRadius, 1.0) * Math.Sqrt(strength);
        var point = impact.Point;
        return strength > 0 && Math.Abs(impact.PlaneDistance) < reach * damage.WeakenReach && point.U >= regionMin.U - nominal && point.U <= regionMax.U + nominal
            && point.V <= regionMax.V + nominal && point.V >= regionMin.V - nominal;
    }

    public bool Apply(WallImpact impact)
    {
        if (WallMaterials.Fortified(Definition))
        {
            LastOutcome = ImpactOutcome.Resisted;
            return false;
        }
        if (_sequences.Contains(impact.Sequence))
        {
            LastOutcome = ImpactOutcome.Duplicate;
            return false;
        }
        if (impact.Source.Contact())
            return Contact(impact);
        var damage = Definition.Damage;
        var strength = Math.Max(0, impact.Strength);
        // Bigger charges reach further (square root of strength), within 0.5..2 x the wall's limit.
        var reach = damage.MaxPlaneDistance * Math.Max(0.5, Math.Min(2.0, Math.Sqrt(strength)));
        var distance = Math.Abs(impact.PlaneDistance);
        var (regionMin, regionMax) = _region.Bounds();
        var nominal = damage.HoleRadius * Math.Sqrt(strength);
        var point = impact.Point;
        // Beyond the reach the blast still weakens the wall, fading to nothing at WeakenReach x reach.
        var weakReach = reach * damage.WeakenReach;
        if (strength <= 0 || distance >= weakReach || point.U < regionMin.U - nominal || point.U > regionMax.U + nominal
            || point.V > regionMax.V + nominal || point.V < regionMin.V - nominal)
        {
            LastOutcome = ImpactOutcome.Missed;
            return false;
        }
        var falloff = distance <= reach
            ? 1 - (1 - damage.FarRadiusFraction) * (distance / reach)
            : damage.FarRadiusFraction * (1 - (distance - reach) / (weakReach - reach));
        var deposit = strength * falloff * falloff;
        if (deposit < damage.MinHitEnergy)
        {
            LastOutcome = ImpactOutcome.Resisted;
            LastEnergy = deposit;
            return false;
        }
        _deposits.Add((point, deposit));
        _impacts.Add(impact);
        _sequences.Add(impact.Sequence);
        var energy = EnergyAt(point);
        LastEnergy = energy;
        if (energy < damage.OpenEnergy)
        {
            LastOutcome = ImpactOutcome.Weakened;
            return false;
        }
        if (impact.Source.Blast()) return BlastOpening(impact, energy);
        return Break(point);
    }

    // Breaks every cell near point whose accumulated energy (at its centroid) reaches its
    // threshold; then cells left hanging (most edge neighbours broken, or slivers at the region edge next
    // to the opening). Cells farther than WallDamage.MaxHoleRadius from this impact stay.
    private bool Break(Point2 point)
    {
        var damage = Definition.Damage;
        var spread = damage.HoleRadius * damage.ImpactSpread;
        Pattern.CellsNear(point, Math.Min(spread, damage.MaxHoleRadius), _near);
        var breaking = new List<FractureCell>();
        foreach (var cell in _near)
        {
            if (_broken.ContainsKey(cell.Key) || InsideOutline(cell)) continue;
            if ((cell.Centroid - point).Length > damage.MaxHoleRadius) continue;
            if (EnergyAt(cell.Centroid) < damage.OpenEnergy * cell.Threshold) continue;
            breaking.Add(cell);
        }
        return Fracture(point, breaking);
    }

    // A swept square tip gives a continuous kerf without filling in corners or joining
    // disconnected strokes. Only simplify if every sample stays within 3 mm of the line.
    private bool Straight(Point2 end)
    {
        var line = end - _run[0];
        var length = line.Length;
        if (length < 0.001) return false;
        double previous = 0;
        foreach (var sample in _run)
        {
            var delta = sample - _run[0];
            var t = delta.Dot(line) / length;
            if (t < previous || t > length || Math.Abs(delta.Cross(line)) > 0.003 * length) return false;
            previous = t;
        }
        return true;
    }

    private bool Covered(ConvexPolygon2 cut)
    {
        foreach (var hole in _holes)
        {
            var inside = true;
            for (var i = 0; i < cut.Count; i++)
                if (!hole.Contains(cut[i], 1e-8)) { inside = false; break; }
            if (inside) return true;
        }
        return false;
    }

    private bool Direct(WallImpact impact)
    {
        var p = impact.Point;
        var cutting = impact.Source.Cutting();
        var points = new List<Point2>();
        var replace = false;
        var start = p;
        if (cutting)
        {
            if (impact.Source == ImpactSource.Trace && _run.Count > 0 && _impacts.Count > 0 &&
                _impacts[_impacts.Count - 1].Source.Cutting() && (_run[_run.Count - 1] - p).Length <= 0.24)
            {
                replace = Straight(p);
                start = replace ? _run[0] : _run[_run.Count - 1];
            }
            const double r = 0.04;
            foreach (var tip in new[] { start, p })
            {
                points.Add(new Point2(tip.U - r, tip.V - r));
                points.Add(new Point2(tip.U + r, tip.V - r));
                points.Add(new Point2(tip.U + r, tip.V + r));
                points.Add(new Point2(tip.U - r, tip.V + r));
            }
        }
        else
        {
            const double radius = 0.68;
            for (var i = 0; i < 14; i++)
            {
                var angle = i * Math.PI / 7;
                var r = radius * (1 + 0.065 * Math.Sin(i * 2.4 + p.U * 7 + p.V));
                var y = Math.Sin(angle) * r;
                if (Definition.Damage.SnapToFloor && Math.Abs(Definition.Normal[1]) < 0.1 &&
                    p.V - Core.Bounds().Min.V < radius * 2.45 && y < -radius * 0.55)
                    y = Core.Bounds().Min.V - p.V - 0.04;
                points.Add(p + new Point2(Math.Cos(angle) * r, y));
            }
        }
        var cut = ConvexPolygon2.Hull(points)?.Intersect(_region);
        if (cut == null || !replace && Covered(cut))
        {
            LastOutcome = ImpactOutcome.AlreadyOpen;
            return false;
        }
        if (replace) _strokes.Remove(_holes[_holes.Count - 1]);
        if (replace) _holes.RemoveAt(_holes.Count - 1);
        else
        {
            _run.Clear();
            if (cutting) _run.Add(start);
        }
        if (cutting && (replace || (p - start).Length > 0)) _run.Add(p);
        if (cutting) _strokes.Add(cut);
        _holes.Add(cut);
        _impacts.Add(impact);
        _sequences.Add(impact.Sequence);
        var loose = ReleaseLoose();
        if (cutting) FoldStrokes();
        _pieces = _openings = null;
        Revision++;
        LastEnergy = impact.Strength;
        LastOutcome = replace || loose ? ImpactOutcome.Grew : ImpactOutcome.Opened;
        return true;
    }

    private bool Contact(WallImpact impact)
    {
        var point = impact.Point;
        LastEnergy = 0;
        ContactProgress = 0;
        // A charge on the panel beside this one lies outside it (SharedSlab.Continue).
        if (!impact.Source.Placed() && !_region.Contains(point) || Math.Abs(impact.PlaneDistance) > 0.15)
        {
            LastOutcome = ImpactOutcome.Missed;
            return false;
        }
        var material = Definition.Material;
        var charge = impact.Source.Placed();
        if (impact.Strength <= 0 || charge && impact.Strength < Definition.Damage.MinHitEnergy ||
            impact.Source.Cutting() && material == "concrete" && Definition.Thickness > 0.16 && !Definition.VolumeCut ||
            impact.Source == ImpactSource.Hammer && material != WallMaterials.Plaster.Key && material != WallMaterials.Wood.Key)
        {
            LastOutcome = ImpactOutcome.Resisted;
            return false;
        }
        if (impact.Source == ImpactSource.Hammer) return Smash(impact);
        if (!charge) return Direct(impact);
        _impacts.Add(impact);
        _sequences.Add(impact.Sequence);
        _deposits.Add((point, impact.Strength));
        LastEnergy = EnergyAt(point);
        ContactProgress = Math.Min(1, LastEnergy / Definition.Damage.OpenEnergy);
        if (ContactProgress < 1)
        {
            LastOutcome = ImpactOutcome.Weakened;
            return false;
        }
        return BlastOpening(impact, LastEnergy);
    }

    // A sledge swing knocks a ragged hole of about a metre out of a soft wall, down to
    // the floor when it lands low enough to step through.
    private bool Smash(WallImpact impact)
    {
        var point = impact.Point;
        var radius = Definition.Material == WallMaterials.Wood.Key ? 0.45 : 0.5;
        var seed = DamagePolygon.Seed(Definition.WallId, impact.Sequence);
        var points = DamagePolygon.Points(point, radius, 16, 0.18, seed);
        var floor = Core.Bounds().Min.V;
        if (Definition.Damage.SnapToFloor && Math.Abs(Definition.Normal[1]) < 0.1 && point.V - floor < radius * 2.45)
            for (var i = 0; i < points.Count; i++)
                if (points[i].V - point.V < -radius * 0.55) points[i] = new Point2(points[i].U, floor - 0.04);
        var cut = ConvexPolygon2.Hull(points)?.Intersect(_region);
        if (cut == null || Covered(cut))
        {
            LastOutcome = ImpactOutcome.AlreadyOpen;
            return false;
        }
        var grew = false;
        foreach (var hole in _holes) grew |= hole.Intersect(cut) != null;
        _holes.Add(cut);
        foreach (var chunk in DamagePolygon.Chunks(point, radius, BlastChunks, seed))
        {
            var piece = ConvexPolygon2.Hull(chunk)?.Intersect(_region);
            if (piece != null && piece.Area >= 0.004 && !Covered(piece)) _holes.Add(piece);
        }
        ReleaseLoose();
        while (_holes.Count > MaxHoles) MergeClosest();
        _impacts.Add(impact);
        _sequences.Add(impact.Sequence);
        _run.Clear();
        _pieces = _openings = null;
        Revision++;
        LastEnergy = impact.Strength;
        LastOutcome = grew ? ImpactOutcome.Grew : ImpactOutcome.Opened;
        return true;
    }

    public static (double Width, double Height) PlacedSize(WallDefinition wall, ImpactSource source)
    {
        var width = source == ImpactSource.Pack ? 1.02 : 0.60;
        return (width, Vertical(wall) ? 1.18 : width);
    }

    // A charge set low on a wall opens it down to the floor. On a panel that only continues the hole the centre is final.
    public static Point2 PlacedCentre(WallDefinition wall, ConvexPolygon2 core, Point2 point)
    {
        var floor = wall.GroundAt(point.U);
        return Vertical(wall) && wall.Damage.SnapToFloor && point.V - floor <= 1.8 && core.Contains(point) ? new Point2(point.U, floor + 1.04) : point;
    }

    private static bool Vertical(WallDefinition wall) => Math.Abs(wall.Normal[1]) < 0.1;

    // Panels sharing a charge's hole must draw the same outline, whatever their ids and the directions of their axes.
    private (ulong Seed, double FlipU, double FlipV) PlacedShape(Point2 centre)
    {
        var frame = Definition.Frame();
        var at = frame.World(centre, 0);
        at -= frame.Normal * at.Dot(frame.Normal);
        static long Step(double x) => (long)Math.Round(x * 20);
        static double Sign(Vec3 axis)
        {
            var main = Math.Abs(axis.X) >= Math.Abs(axis.Y) && Math.Abs(axis.X) >= Math.Abs(axis.Z) ? axis.X : Math.Abs(axis.Y) >= Math.Abs(axis.Z) ? axis.Y : axis.Z;
            return main < 0 ? -1 : 1;
        }
        return (DamagePolygon.Seed(Step(at.X) + "/" + Step(at.Y) + "/" + Step(at.Z), 0), Sign(frame.U), Sign(frame.V));
    }

    // One cohesive aperture per exposed panel. Keep the footprint inside the physical
    // core. The wider discovery region is only for locating mesh users and overlap.
    private bool BlastOpening(WallImpact impact, double energy)
    {
        var centre = impact.Point;
        var damage = Definition.Damage;
        var ratio = energy / damage.OpenEnergy;
        var radius = Math.Min(damage.MaxHoleRadius, damage.HoleRadius * Math.Sqrt(ratio) * 0.78);
        radius = Math.Min(radius, Definition.VolumeCut ? 0.72 : impact.Source == ImpactSource.Rocket ? 1.55 : 1.05);
        var vertical = Vertical(Definition);
        var planted = impact.Source.Placed();
        var (width, height) = planted ? PlacedSize(Definition, impact.Source) : (radius, radius);
        var floor = Core.Bounds().Min.V;
        if (planted) centre = PlacedCentre(Definition, Core, centre);
        else if (vertical && damage.SnapToFloor && centre.V < floor) centre = new Point2(centre.U, floor);
        // A smaller uneven core plus broken chunks: a blast tears the edge, it does not trace a circle.
        var (seed, flipU, flipV) = planted ? PlacedShape(centre) : (DamagePolygon.Seed(Definition.WallId, impact.Sequence), 1, 1);
        var points = DamagePolygon.Points(centre, width * 0.82, 16, 0.16, seed);
        var chunks = DamagePolygon.Chunks(centre, width * 0.82, BlastChunks, seed);
        if (vertical && planted)
        {
            void Stretch(List<Point2> list)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    var delta = list[i] - centre;
                    list[i] = centre + new Point2(delta.U, delta.V * height / width);
                }
            }
            Stretch(points);
            foreach (var chunk in chunks) Stretch(chunk);
            // Down to the floor: guarantee a walkable centre, then tear the jambs and lintel. Without the bites the hull's sides
            // are straight and the breach reads as a clean door.
            var standing = damage.SnapToFloor ? centre.V - Definition.GroundAt(centre.U) < 1.1 : centre.V - _bounds.Min.V < 1.3;
            var state = seed ^ 0x5DEECE66DUL;
            foreach (var side in new[] { -1, 1 })
            {
                if (standing)
                {
                    points.Add(centre + new Point2(width * side * 0.78, -1.12));
                    points.Add(centre + new Point2(width * side * 0.74, 1.0 + 0.14 * Unit(ref state)));
                }
                foreach (var level in new[] { -0.72, -0.05, 0.62 })
                {
                    var bite = centre + new Point2(width * side * (0.76 + 0.12 * Unit(ref state)), level + 0.25 * (Unit(ref state) - 0.5));
                    chunks.Add(DamagePolygon.Points(bite, 0.15 + 0.13 * Unit(ref state), 6, 0.35, state));
                }
            }
            if (standing) points.Add(centre + new Point2(width * (Unit(ref state) - 0.5), 1.2 + 0.14 * Unit(ref state)));
            chunks.Add(DamagePolygon.Points(centre + new Point2(0.3 * (Unit(ref state) - 0.5), 1.02), 0.24 + 0.1 * Unit(ref state), 7, 0.3, state));
        }
        if (flipU < 0 || flipV < 0)
        {
            void Flip(List<Point2> list)
            {
                for (var i = 0; i < list.Count; i++)
                    list[i] = centre + new Point2((list[i].U - centre.U) * flipU, (list[i].V - centre.V) * flipV);
            }
            Flip(points);
            foreach (var chunk in chunks) Flip(chunk);
        }
        var cut = ReachOpenings(ConvexPolygon2.Hull(points))?.Intersect(_region);
        if (cut == null || cut.Area < 0.002 || Covered(cut))
        {
            LastOutcome = ImpactOutcome.AlreadyOpen;
            return false;
        }
        var teeth = Teeth(ref cut, seed);
        if (Definition.Doors.Count > 0)
        {
            var parts = AroundDoors(cut);
            if (parts.Count == 0)
            {
                LastOutcome = ImpactOutcome.AlreadyOpen;
                return false;
            }
            parts.Sort((a, b) => b.Area.CompareTo(a.Area));
            cut = parts[0];
            parts.RemoveAt(0);
            foreach (var tooth in teeth) parts.AddRange(AroundDoors(tooth));
            teeth = parts;
        }
        var grew = false;
        // Only coalesce genuinely overlapping blasts if the hull would add very
        // little missing material. Never join remote holes or bridge torch strokes.
        for (var i = _holes.Count - 1; i >= 0; i--)
        {
            var old = _holes[i];
            var overlap = old.Intersect(cut);
            if (overlap == null) continue;
            grew = true;
            if (overlap.Area >= old.Area - 1e-7) { _holes.RemoveAt(i); continue; }
            if (!_blastCuts.Contains(old) || overlap.Area < 0.3 * Math.Min(cut.Area, old.Area)) continue;
            var hull = Hull(old, cut);
            if (hull == null || hull.Area > 1.045 * (old.Area + cut.Area - overlap.Area)) continue;
            cut = hull;
            _holes.RemoveAt(i);
        }
        _blastCuts.RemoveWhere(h => !_holes.Contains(h));
        _blastCuts.Add(cut);
        _holes.Add(cut);
        var rough = seed ^ 0x3C6EF372UL;
        foreach (var chunk in chunks)
        {
            var piece = ConvexPolygon2.Hull(chunk)?.Intersect(Definition.CutRegionPolygon(Ragged * (0.2 + 0.7 * Unit(ref rough))));
            if (piece == null) continue;
            var ragged = Teeth(ref piece, rough + (ulong)_holes.Count);
            ragged.Add(piece);
            foreach (var tooth in ragged)
                foreach (var part in AroundDoors(tooth))
                    if (part.Area >= 0.004 && !Covered(part)) _holes.Add(part);
        }
        foreach (var tooth in teeth)
            if (!Covered(tooth)) _holes.Add(tooth);
        _run.Clear();
        ReleaseLoose();
        while (_holes.Count > MaxHoles) MergeClosest();
        _pieces = _openings = null;
        Revision++;
        LastOutcome = grew ? ImpactOutcome.Grew : ImpactOutcome.Opened;
        return true;
    }

    private readonly HashSet<ConvexPolygon2> _blastCuts = new();

    // How far before other structure a blast stops, on average half of it.
    private const double Ragged = 0.24;
    // Wall thinner than this between a blast and a window or doorway goes with it.
    private const double MinPost = 0.25;

    private ConvexPolygon2? ReachOpenings(ConvexPolygon2? outline)
    {
        if (outline == null) return null;
        var points = new List<Point2>(outline.Points);
        for (var side = 0; side < 4; side++)
        {
            if (Definition.Edge(side) != PanelEdge.Open) continue;
            foreach (var p in outline.Points)
            {
                var gap = side switch { 0 => p.U - _bounds.Min.U, 1 => _bounds.Max.U - p.U, 2 => p.V - _bounds.Min.V, _ => _bounds.Max.V - p.V };
                if (gap <= 0 || gap >= MinPost) continue;
                points.Add(side switch { 0 => new Point2(_bounds.Min.U, p.V), 1 => new Point2(_bounds.Max.U, p.V),
                    2 => new Point2(p.U, _bounds.Min.V), _ => new Point2(p.U, _bounds.Max.V) });
            }
        }
        return ConvexPolygon2.Hull(points);
    }

    private List<ConvexPolygon2> AroundDoors(ConvexPolygon2 piece)
    {
        var parts = new List<ConvexPolygon2> { piece };
        foreach (var door in Definition.Doors)
        {
            var (left, bottom, right, top) = (door[0], door[1], door[2], door[3]);
            var next = new List<ConvexPolygon2>();
            foreach (var part in parts)
            {
                var (min, max) = part.Bounds();
                if (min.U >= right || max.U <= left || min.V >= top || max.V <= bottom) { next.Add(part); continue; }
                void Keep(double u0, double u1, double v0, double v1)
                {
                    if (u1 - u0 > 1e-6 && v1 - v0 > 1e-6 && part.Intersect(ConvexPolygon2.Rectangle(u0, u1, v0, v1)) is { } rest) next.Add(rest);
                }
                Keep(min.U - 1, left, min.V - 1, max.V + 1);
                Keep(right, max.U + 1, min.V - 1, max.V + 1);
                Keep(Math.Max(left, min.U - 1), Math.Min(right, max.U + 1), top, max.V + 1);
                Keep(Math.Max(left, min.U - 1), Math.Min(right, max.U + 1), min.V - 1, bottom);
            }
            parts = next;
        }
        return parts;
    }

    // Where the outline runs into other structure it is pulled back and notched: clipped at the panel's border it would
    // leave a sawn edge.
    private List<ConvexPolygon2> Teeth(ref ConvexPolygon2 cut, ulong seed)
    {
        var teeth = new List<ConvexPolygon2>();
        var back = Definition.CutRegionPolygon(Ragged);
        var (min, max) = back.Bounds();
        var core = cut.Intersect(back);
        if (core == null || core.Area < 0.3 * cut.Area) return teeth;
        var state = seed ^ 0x9B05688CUL;
        for (var side = 0; side < 4; side++)
        {
            if (Definition.Edge(side) != PanelEdge.Rough) continue;
            var beyond = ConvexPolygon2.Rectangle(side == 1 ? max.U : _bounds.Min.U, side == 0 ? min.U : _bounds.Max.U,
                side == 3 ? max.V : _bounds.Min.V, side == 2 ? min.V : _bounds.Max.V).Intersect(cut);
            if (beyond == null) continue;
            var (lo, hi) = beyond.Bounds();
            var along = side < 2;
            var (from, to) = along ? (lo.V, hi.V) : (lo.U, hi.U);
            var line = side switch { 0 => min.U, 1 => max.U, 2 => min.V, _ => max.V };
            var outward = side % 2 == 0 ? -1 : 1;
            for (var at = from; at < to;)
            {
                var wide = 0.2 + 0.3 * Unit(ref state);
                var peak = at + wide * (0.25 + 0.5 * Unit(ref state));
                var high = Ragged * (0.25 + 0.7 * Unit(ref state));
                Point2 P(double s, double h) => along ? new Point2(line + outward * h, s) : new Point2(s, line + outward * h);
                var tooth = ConvexPolygon2.Hull(new[] { P(at, -0.06), P(at + wide, -0.06), P(at + wide, high * 0.3 * Unit(ref state)), P(peak, high),
                    P(at, high * 0.3 * Unit(ref state)) })?.Intersect(cut);
                if (tooth != null && tooth.Area >= 0.004) teeth.Add(tooth);
                at += wide * 0.95;
            }
        }
        if (teeth.Count > 0) cut = core;
        return teeth;
    }

    private bool Fracture(Point2 point, List<FractureCell> breaking)
    {
        if (breaking.Count == 0)
        {
            LastOutcome = IsOpenAt(point) ? ImpactOutcome.AlreadyOpen : ImpactOutcome.Weakened;
            return false;
        }
        var grew = false;
        foreach (var cell in breaking) _broken[cell.Key] = cell;
        foreach (var cell in breaking)
            foreach (var neighbour in Pattern.Neighbours(cell))
                if (_broken.ContainsKey(neighbour.Key) && !breaking.Contains(neighbour)) grew = true;
        // Hanging remains: two passes over the cells around the new ones.
        var small = Pattern.Spacing * Pattern.Spacing * 0.3;
        var frontier = new List<FractureCell>(breaking);
        for (var pass = 0; pass < 2 && frontier.Count > 0; pass++)
        {
            var added = new List<FractureCell>();
            foreach (var cell in frontier)
                foreach (var neighbour in Pattern.Neighbours(cell))
                {
                    if (_broken.ContainsKey(neighbour.Key) || added.Contains(neighbour) || InsideOutline(neighbour)) continue;
                    var total = 0;
                    var broken = 0;
                    foreach (var around in Pattern.Neighbours(neighbour))
                    {
                        total++;
                        if (_broken.ContainsKey(around.Key)) broken++;
                    }
                    if (neighbour.Area < small || (total >= 3 && broken >= total * 0.75)) added.Add(neighbour);
                }
            foreach (var cell in added) _broken[cell.Key] = cell;
            frontier = added;
        }
        ReleaseLoose();
        _pieces = null;
        _openings = null;
        Revision++;
        LastOutcome = grew || (_holes.Count > 0 && Touches(breaking)) ? ImpactOutcome.Grew : ImpactOutcome.Opened;
        return true;
    }

    private bool InsideOutline(FractureCell cell)
    {
        foreach (var hole in _holes)
            if (hole.Contains(cell.Centroid)) return true;
        return false;
    }

    private bool Touches(List<FractureCell> cells)
    {
        foreach (var cell in cells)
            foreach (var hole in _holes)
                if (hole.DistanceTo(cell.Polygon) < 0.05) return true;
        return false;
    }

    public bool IsOpenAt(Point2 point)
    {
        foreach (var hole in _holes)
            if (hole.Contains(point)) return true;
        foreach (var cell in _broken.Values)
            if (cell.Polygon.Contains(point, 1e-9)) return true;
        return false;
    }

    // Covers the broken cells with few convex pieces (each cut costs a pass over the wall's triangles):
    // clusters grow from the middle of each opening by adding neighbouring broken cells while their hull
    // overlaps no intact cell, so every piece lies inside the opening and its edge follows the cells.
    private List<ConvexPolygon2> BuildOpenings()
    {
        var openings = new List<ConvexPolygon2>();
        var seen = new HashSet<long>();
        foreach (var start in _broken.Values)
        {
            if (!seen.Add(start.Key)) continue;
            var group = new List<FractureCell> { start };
            var points = new List<Point2>();
            for (var index = 0; index < group.Count; index++)
            {
                points.AddRange(group[index].Polygon.Points);
                foreach (var neighbour in Pattern.Neighbours(group[index]))
                    if (_broken.ContainsKey(neighbour.Key) && seen.Add(neighbour.Key)) group.Add(neighbour);
            }
            var hull = ConvexPolygon2.Hull(points);
            if (hull != null) openings.Add(hull);
        }
        openings.AddRange(_holes);
        return openings;
    }

    private List<ConvexPolygon2> BuildPieces()
    {
        var pieces = new List<ConvexPolygon2>();
        var cache = new Dictionary<(long, int), List<ConvexPolygon2>>();
        var seen = new HashSet<long>();
        foreach (var start in _broken.Values)
        {
            if (!seen.Add(start.Key)) continue;
            var group = new List<FractureCell> { start };
            long signature = 0;
            for (var index = 0; index < group.Count; index++)
            {
                signature += unchecked(group[index].Key * 0x1F3779B97F4A7C15L) ^ (group[index].Key >> 7);
                foreach (var neighbour in Pattern.Neighbours(group[index]))
                    if (_broken.ContainsKey(neighbour.Key) && seen.Add(neighbour.Key)) group.Add(neighbour);
            }
            // One impact changes one opening: the others keep their pieces (re-clustering the whole wall cost 20 ms on the main thread).
            var key = (signature, group.Count);
            if (!_groupPieces.TryGetValue(key, out var groupPieces)) groupPieces = Cluster(group);
            cache[key] = groupPieces;
            pieces.AddRange(groupPieces);
        }
        _groupPieces = cache;
        pieces.AddRange(_holes);
        return pieces;
    }

    private Dictionary<(long, int), List<ConvexPolygon2>> _groupPieces = new();

    private List<ConvexPolygon2> Cluster(List<FractureCell> group)
    {
        var pieces = new List<ConvexPolygon2>();
        var rim = new List<FractureCell>();
        var rimKeys = new HashSet<long>();
        var members = new HashSet<long>();
        foreach (var cell in group) members.Add(cell.Key);
        foreach (var cell in group)
            foreach (var neighbour in Pattern.Neighbours(cell))
                if (!_broken.ContainsKey(neighbour.Key) && rimKeys.Add(neighbour.Key)) rim.Add(neighbour);
        var centre = new Point2(0, 0);
        foreach (var cell in group) centre = centre + cell.Centroid * (1.0 / group.Count);
        var cells = new List<FractureCell>(group);
        cells.Sort((a, b) =>
        {
            var order = (a.Centroid - centre).Length.CompareTo((b.Centroid - centre).Length);
            return order != 0 ? order : a.Key.CompareTo(b.Key);
        });
        var assigned = new HashSet<long>();
        foreach (var seed in cells)
        {
            if (assigned.Contains(seed.Key) || InsideOutline(seed)) continue;
            assigned.Add(seed.Key);
            var hull = seed.Polygon;
            var frontier = new List<FractureCell>(Pattern.Neighbours(seed));
            var tried = new HashSet<long> { seed.Key };
            var origin = seed.Centroid;
            while (frontier.Count > 0)
            {
                // Compact growth: the candidate nearest the seed first.
                var best = 0;
                for (var index = 1; index < frontier.Count; index++)
                    if ((frontier[index].Centroid - origin).Length < (frontier[best].Centroid - origin).Length) best = index;
                var candidate = frontier[best];
                frontier.RemoveAt(best);
                if (!tried.Add(candidate.Key) || !members.Contains(candidate.Key)) continue;
                // The hull's corners stand for everything already in the cluster.
                var grown = new List<Point2>(hull.Points);
                grown.AddRange(candidate.Polygon.Points);
                var next = ConvexPolygon2.Hull(grown);
                if (next == null || Overlaps(next, rim)) continue;
                hull = next;
                assigned.Add(candidate.Key);
                foreach (var neighbour in Pattern.Neighbours(candidate))
                    if (!tried.Contains(neighbour.Key)) frontier.Add(neighbour);
            }
            pieces.Add(Grow(hull));
        }
        return pieces;
    }

    private static bool Overlaps(ConvexPolygon2 hull, List<FractureCell> intact)
    {
        var (min, max) = hull.Bounds();
        foreach (var cell in intact)
        {
            var (cMin, cMax) = cell.Polygon.Bounds();
            if (cMax.U <= min.U || cMin.U >= max.U || cMax.V <= min.V || cMin.V >= max.V) continue;
            var overlap = hull.Intersect(cell.Polygon);
            if (overlap != null && overlap.Area > 1e-4) return true;
        }
        return false;
    }

    private static bool Within(ConvexPolygon2 inner, ConvexPolygon2 outer)
    {
        foreach (var p in inner.Points)
            if (!outer.Contains(p, 1e-7)) return false;
        return true;
    }

    private ConvexPolygon2 Grow(ConvexPolygon2 polygon) => polygon.Grown(PieceOverlap).Intersect(_region) ?? polygon;

    public bool ApplyOutline(ConvexPolygon2 outline, WallImpact impact) => !WallMaterials.Fortified(Definition) && Add(outline, impact, true);

    // The state of definition after the explosion impacts of previous
    // (a wall refitted at preparation: material and slab measured; outlines are not replayed).
    public static WallState Replay(WallDefinition definition, WallState previous)
    {
        var state = new WallState(definition);
        foreach (var impact in previous.Impacts) state.Apply(impact);
        return state;
    }

    public int ResetEpoch { get; private set; }

    public void Reset()
    {
        ResetEpoch++;
        _impacts.Clear();
        _sequences.Clear();
        _deposits.Clear();
        _holes.Clear();
        _released.Clear();
        _strokes.Clear();
        _blastCuts.Clear();
        _run.Clear();
        _broken.Clear();
        _groupPieces.Clear();
        _pieces = null;
        _openings = null;
        Revision++;
    }

    private bool Add(ConvexPolygon2? outline, WallImpact impact, bool record)
    {
        if (record)
        {
            if (!_sequences.Add(impact.Sequence))
            {
                LastOutcome = ImpactOutcome.Duplicate;
                return false;
            }
            _impacts.Add(impact);
        }
        // Short outline edges only make thin rim strips and sliver triangles.
        var candidate = Clip(outline);
        if (candidate == null)
        {
            // An explosion impact is already recorded (Apply). Reported as missed, the runtime would reuse its sequence
            // and every later impact would be a duplicate.
            LastOutcome = record ? ImpactOutcome.Missed : ImpactOutcome.Weakened;
            return false;
        }
        if (!record && candidate.Area < MinHoleArea)
        {
            LastOutcome = ImpactOutcome.Weakened;
            return false;
        }
        foreach (var hole in _holes)
        {
            var inside = hole.Intersect(candidate);
            if (inside != null && inside.Area >= candidate.Area - 1e-4)
            {
                LastOutcome = ImpactOutcome.AlreadyOpen;
                return false;
            }
        }
        var grew = false;
        for (var merged = true; merged;)
        {
            merged = false;
            for (var index = 0; index < _holes.Count; index++)
            {
                var hole = _holes[index];
                var overlap = hole.Intersect(candidate);
                var slack = MergeSlack;
                if (overlap == null)
                {
                    if (hole.DistanceTo(candidate) >= Definition.Damage.MinStrip) continue;
                    slack = StripSlack;
                }
                var hull = Clip(Hull(hole, candidate));
                if (hull == null) continue;
                var union = hole.Area + candidate.Area - (overlap?.Area ?? 0);
                if (hull.Area > union * (1 + slack)) continue;
                candidate = hull;
                _holes.RemoveAt(index);
                merged = true;
                grew = true;
                break;
            }
        }
        _run.Clear();
        _holes.Add(candidate);
        ReleaseLoose();
        while (_holes.Count > MaxHoles) MergeClosest();
        _pieces = null;
        _openings = null;
        Revision++;
        LastOutcome = grew ? ImpactOutcome.Grew : ImpactOutcome.Opened;
        return true;
    }

    private readonly List<ConvexPolygon2> _released = new();
    private readonly HashSet<ConvexPolygon2> _strokes = new();
    public IReadOnlyList<ConvexPolygon2> Released => _released;
    public double ReleasedArea { get; private set; }
    public bool IsStroke(ConvexPolygon2 hole) => _strokes.Contains(hole);

    private double _step;
    private int _nu, _nv;
    private byte[]? _regionCells, _cells;
    private int[]? _queue, _labels, _distance;
    private readonly int[] _around = new int[4];

    private Point2 CellCentre(int i, int j)
    {
        var (min, _) = _region.Bounds();
        return new Point2(min.U + (i - 0.5) * _step, min.V + (j - 0.5) * _step);
    }

    private const byte Outside = 0, Open = 1, Solid = 2, Held = 3, HeldEdge = 4, Air = 5, Beyond = 6;

    // Material no longer joined to the panel's edge, or held only by a sliver of a cell or two, falls out: a ring traced
    // by the torch drops its centre, an island left between blast chunks drops.
    // 512 = AggressiveOptimization, a name older APIs lack: .NET would otherwise compile the long loop again halfway.
    [MethodImpl((MethodImplOptions)512)]
    private bool ReleaseLoose()
    {
        if (_holes.Count == 0 && _broken.Count == 0) return false;
        if (_regionCells == null)
        {
            var (min, max) = _region.Bounds();
            _step = Math.Max(0.02, Math.Min(0.05, Math.Sqrt(_region.Area) / 100));
            // One outside ring around the region.
            _nu = (int)Math.Ceiling((max.U - min.U) / _step) + 2;
            _nv = (int)Math.Ceiling((max.V - min.V) / _step) + 2;
            _regionCells = new byte[_nu * _nv];
            for (var j = 0; j < _nv; j++)
                for (var i = 0; i < _nu; i++)
                {
                    var p = CellCentre(i, j);
                    // A door frame stays and holds what rests on it.
                    var door = Definition.Doors.Exists(d => p.U > d[0] && p.U < d[2] && p.V > d[1] && p.V < d[3]);
                    _regionCells[j * _nu + i] = _region.Contains(p) ? door ? Outside : Solid :
                        Definition.Edge(p.U < min.U ? 0 : p.U > max.U ? 1 : p.V < min.V ? 2 : 3) switch
                        {
                            PanelEdge.Open => Air,
                            PanelEdge.Rough => Beyond,
                            _ => Outside,
                        };
                }
            _cells = new byte[_regionCells.Length];
            _queue = new int[_regionCells.Length];
            _labels = new int[_regionCells.Length];
            _distance = new int[_regionCells.Length];
            _around[0] = -1;
            _around[1] = 1;
            _around[2] = -_nu;
            _around[3] = _nu;
        }
        var cells = _cells!;
        var queue = _queue!;
        Array.Copy(_regionCells, cells, cells.Length);
        int lowI = _nu, highI = 0, lowJ = _nv, highJ = 0;
        foreach (var hole in _holes) Mark(hole);
        foreach (var cell in _broken.Values) Mark(cell.Polygon);
        // A loose piece is enclosed by openings, so it lies inside their box; everything outside the
        // box is joined to the edge and counts as support (a torch tick stays local on a long wall).
        var rigid = Definition.Material is "concrete" or "metal_thick" or "metal_thin";
        var neck = Math.Max(1, (int)Math.Round((rigid ? 0.06 : 0.12) / _step));
        lowI = Math.Max(1, lowI - neck - 2);
        lowJ = Math.Max(1, lowJ - neck - 2);
        highI = Math.Min(_nu - 2, highI + neck + 2);
        highJ = Math.Min(_nv - 2, highJ + neck + 2);
        if (lowI > highI || lowJ > highJ) return false;

        // Supported: reachable from a bearing edge through material at least a neck wide (cells at
        // least `neck` cells from any opening), then grown back by `neck` so ragged rims stay on.
        var upright = Math.Abs(Definition.Normal[1]) < 0.3 && Definition.V[1] > 0.7;
        var distance = _distance!;
        var tail = 0;
        for (var j = lowJ - 1; j <= highJ + 1; j++)
            for (var i = lowI - 1; i <= highI + 1; i++)
            {
                var c = j * _nu + i;
                var empty = cells[c] == Open || cells[c] == Air;
                distance[c] = empty ? 0 : int.MaxValue;
                if (empty) queue[tail++] = c;
            }
        for (var head = 0; head < tail; head++)
        {
            var c = queue[head];
            for (var k = 0; k < 4; k++)
            {
                var n = c + _around[k];
                if (!InBox(n) || distance[n] <= distance[c] + 1) continue;
                distance[n] = distance[c] + 1;
                queue[tail++] = n;
            }
        }
        tail = 0;
        for (var j = lowJ; j <= highJ; j++)
            for (var i = lowI; i <= highI; i++)
            {
                var c = j * _nu + i;
                if (cells[c] != Solid) continue;
                // The wall goes on past this side: the teeth between a hole and it stay on, however short.
                if (cells[c - 1] == Beyond || cells[c + 1] == Beyond || cells[c - _nu] == Beyond || cells[c + _nu] == Beyond)
                {
                    cells[c] = Held;
                    queue[tail++] = c;
                    continue;
                }
                if (distance[c] < neck || distance[c] == 1 && (cells[c - 1] == Air || cells[c + 1] == Air || cells[c - _nu] == Air || cells[c + _nu] == Air)) continue;
                // Past the box the wall is whole and joined to the region edge. Masonry, plaster
                // and wood bear on the floor and the walls beside them, not on the ceiling.
                var bearing = i == lowI || i == highI || j == lowJ || (j == highJ && (rigid || !upright)) ||
                    cells[c - 1] == Outside || cells[c + 1] == Outside || cells[c - _nu] == Outside ||
                    (cells[c + _nu] == Outside && (rigid || !upright));
                if (!bearing) continue;
                cells[c] = Held;
                queue[tail++] = c;
            }
        for (var head = 0; head < tail; head++)
        {
            var c = queue[head];
            for (var k = 0; k < 4; k++)
            {
                var n = c + _around[k];
                if (cells[n] == Solid && InBox(n) && distance[n] >= neck) { cells[n] = Held; queue[tail++] = n; }
            }
        }
        var grown = tail;
        for (var head = 0; head < grown; head++) distance[queue[head]] = 0;
        for (var head = 0; head < grown; head++)
        {
            var c = queue[head];
            if (distance[c] >= neck) continue;
            for (var k = 0; k < 4; k++)
            {
                var n = c + _around[k];
                if (cells[n] != Solid || !InBox(n)) continue;
                cells[n] = HeldEdge;
                distance[n] = distance[c] + 1;
                queue[grown++] = n;
            }
        }

        var labels = _labels!;
        for (var c = 0; c < labels.Length; c++) labels[c] = -1;
        var pieces = new List<ConvexPolygon2>();
        for (var j = lowJ; j <= highJ; j++)
        for (var i = lowI; i <= highI; i++)
        {
            var start = j * _nu + i;
            if (cells[start] != Solid || labels[start] >= 0) continue;
            tail = 0;
            labels[start] = start;
            queue[tail++] = start;
            for (var head = 0; head < tail; head++)
                for (var k = 0; k < 4; k++)
                {
                    var n = queue[head] + _around[k];
                    if (cells[n] == Solid && labels[n] < 0) { labels[n] = start; queue[tail++] = n; }
                }
            // A cell or two are raster noise where outlines meet.
            if (tail >= 3) Decompose(start, tail, pieces);
        }
        if (pieces.Count == 0) return false;
        foreach (var piece in pieces)
        {
            // Torch strokes and small chunks along the freed edge are redundant cuts (a ring of 40 strokes cost 650 ms per
            // rebuild). A stroke reaches a kerf width past the freed edge; reclosing that outer half of the kerf is invisible.
            // A scrap smaller than the stroke freed between two passes does not own it: absorbing it erased the cut.
            var kerf = piece.Grown(0.12);
            var reach = piece.Grown(0.05);
            for (var index = _holes.Count - 1; index >= 0; index--)
                if (Within(_holes[index], _strokes.Contains(_holes[index]) && piece.Area >= _holes[index].Area ? kerf : reach))
                {
                    _strokes.Remove(_holes[index]);
                    _holes.RemoveAt(index);
                }
        }
        _holes.AddRange(pieces);
        _released.AddRange(pieces);
        foreach (var piece in pieces) ReleasedArea += piece.Area;
        _run.Clear();
        return true;

        void Mark(ConvexPolygon2 polygon)
        {
            var (pMin, pMax) = polygon.Bounds();
            var (min, _) = _region.Bounds();
            var i0 = Math.Max(0, (int)Math.Floor((pMin.U - min.U) / _step + 0.5));
            var i1 = Math.Min(_nu - 1, (int)Math.Ceiling((pMax.U - min.U) / _step + 0.5));
            var j0 = Math.Max(0, (int)Math.Floor((pMin.V - min.V) / _step + 0.5));
            var j1 = Math.Min(_nv - 1, (int)Math.Ceiling((pMax.V - min.V) / _step + 0.5));
            for (var j = j0; j <= j1; j++)
                for (var i = i0; i <= i1; i++)
                    if (cells[j * _nu + i] is not (Outside or Air or Beyond) && polygon.Contains(CellCentre(i, j)))
                    {
                        cells[j * _nu + i] = Open;
                        lowI = Math.Min(lowI, i);
                        highI = Math.Max(highI, i);
                        lowJ = Math.Min(lowJ, j);
                        highJ = Math.Max(highJ, j);
                    }
        }

        bool InBox(int c)
        {
            var i = c % _nu;
            var j = c / _nu;
            return i >= lowI && i <= highI && j >= lowJ && j <= highJ;
        }
    }

    // Region cells never lie on the grid's outer ring, so their four neighbours exist.
    private bool Touches(int c, byte kind)
    {
        for (var k = 0; k < 4; k++)
            if (_cells![c + _around[k]] == kind) return true;
        return false;
    }

    private void Decompose(int label, int count, List<ConvexPolygon2> pieces)
    {
        var queue = _queue!;
        var members = new List<int>(count);
        for (var k = 0; k < count; k++) members.Add(queue[k]);
        var assigned = new HashSet<int>();
        foreach (var seed in members)
        {
            if (!assigned.Add(seed)) continue;
            var hull = Square(seed);
            var frontier = new Queue<int>();
            for (var k = 0; k < 4; k++) frontier.Enqueue(seed + _around[k]);
            var tried = new HashSet<int> { seed };
            while (frontier.Count > 0)
            {
                var candidate = frontier.Dequeue();
                if (!tried.Add(candidate) || _labels![candidate] != label || assigned.Contains(candidate)) continue;
                var points = new List<Point2>(hull.Points);
                points.AddRange(Square(candidate).Points);
                var next = ConvexPolygon2.Hull(points);
                if (next == null || CoversOther(next, label)) continue;
                hull = next;
                assigned.Add(candidate);
                for (var k = 0; k < 4; k++) frontier.Enqueue(candidate + _around[k]);
            }
            var piece = hull.Intersect(_region);
            if (piece != null) pieces.Add(piece);
        }
    }

    private ConvexPolygon2 Square(int c)
    {
        var centre = CellCentre(c % _nu, c / _nu);
        var half = _step * 0.5;
        return ConvexPolygon2.Rectangle(centre.U - half, centre.U + half, centre.V - half, centre.V + half);
    }

    private bool CoversOther(ConvexPolygon2 hull, int label)
    {
        var (pMin, pMax) = hull.Bounds();
        var (min, _) = _region.Bounds();
        var i0 = Math.Max(0, (int)Math.Floor((pMin.U - min.U) / _step + 0.5));
        var i1 = Math.Min(_nu - 1, (int)Math.Ceiling((pMax.U - min.U) / _step + 0.5));
        var j0 = Math.Max(0, (int)Math.Floor((pMin.V - min.V) / _step + 0.5));
        var j1 = Math.Min(_nv - 1, (int)Math.Ceiling((pMax.V - min.V) / _step + 0.5));
        for (var j = j0; j <= j1; j++)
            for (var i = i0; i <= i1; i++)
            {
                var c = j * _nu + i;
                if (_cells![c] is Solid or Held or HeldEdge && _labels![c] != label && hull.Contains(CellCentre(i, j), -1e-9)) return true;
            }
        return false;
    }

    private static double Unit(ref ulong state)
    {
        state += 0x9E3779B97F4A7C15UL;
        var z = state;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return ((z ^ (z >> 31)) >> 11) * (1.0 / (1UL << 53));
    }

    // Every kerf stroke is a hole the cutter clips each part against: a long curved cut of 40+ strokes grew a 316-triangle
    // gate to 5k triangles and a 400 ms swap. Neighbouring strokes become one hole while their hull stays within a few
    // millimetres of the two kerfs. A limit relative to the strokes' area compounded fold after fold into blobs several
    // kerfs wide that ate fence cloth and left braces hanging.
    private void FoldStrokes()
    {
        while (true)
        {
            var best = -1;
            var bestOverreach = _strokes.Count > 16 ? 0.03 : 0.016;
            ConvexPolygon2? bestHull = null;
            // The newest stroke stays: the next tick may still extend it in place (Straight).
            for (var a = 0; a + 2 < _holes.Count; a++)
            {
                if (!_strokes.Contains(_holes[a]) || !_strokes.Contains(_holes[a + 1])) continue;
                var hull = Hull(_holes[a], _holes[a + 1])?.Intersect(_region);
                if (hull == null) continue;
                var overreach = Overreach(hull, _holes[a], _holes[a + 1]);
                if (overreach >= bestOverreach) continue;
                best = a;
                bestOverreach = overreach;
                bestHull = hull;
            }
            if (bestHull == null) return;
            _strokes.Remove(_holes[best]);
            _strokes.Remove(_holes[best + 1]);
            _holes[best] = bestHull;
            _holes.RemoveAt(best + 1);
            _strokes.Add(bestHull);
        }
    }

    // How far the hull reaches past both strokes, sampled along its outline: the fill is widest on a bridging edge.
    private static double Overreach(ConvexPolygon2 hull, ConvexPolygon2 a, ConvexPolygon2 b)
    {
        const int samples = 8;
        var worst = 0.0;
        for (var edge = 0; edge < hull.Count; edge++)
        {
            var from = hull[edge];
            var along = hull[(edge + 1) % hull.Count] - from;
            for (var step = 1; step < samples; step++)
            {
                var p = from + along * (step / (double)samples);
                var distance = Math.Min(a.Contains(p) ? 0 : a.DistanceToOutline(p), b.Contains(p) ? 0 : b.DistanceToOutline(p));
                worst = Math.Max(worst, distance);
            }
        }
        return worst;
    }

    // The two pieces whose common hull takes the least wall with it.
    private void MergeClosest()
    {
        int bestA = 0, bestB = 1;
        var best = double.MaxValue;
        for (var a = 0; a < _holes.Count; a++)
            for (var b = a + 1; b < _holes.Count; b++)
            {
                if (Hull(_holes[a], _holes[b]) is not { } joined) continue;
                var added = joined.Area - _holes[a].Area - _holes[b].Area + (_holes[a].Intersect(_holes[b])?.Area ?? 0);
                foreach (var door in Definition.Doors)
                    if (joined.Intersect(ConvexPolygon2.Rectangle(door[0], door[2], door[1], door[3])) is { Area: > 1e-4 }) added += 100;
                if (added >= best) continue;
                best = added;
                bestA = a;
                bestB = b;
            }
        var hull = Clip(Hull(_holes[bestA], _holes[bestB])) ?? _holes[bestA];
        _holes.RemoveAt(bestB);
        _holes[bestA] = hull;
    }

    private ConvexPolygon2? Clip(ConvexPolygon2? outline)
    {
        var clipped = outline?.Intersect(_region);
        if (clipped == null) return null;
        return (AbsorbEdgeStrips(clipped) ?? clipped).Simplified(0.03);
    }

    // Extends the outline to a floor or ceiling edge of the region (edges whose outward normal is mostly
    // along v) when the wall left between them is thinner than WallDamage.MinStrip.
    private ConvexPolygon2? AbsorbEdgeStrips(ConvexPolygon2 outline)
    {
        var strip = Definition.Damage.MinStrip;
        if (strip <= 0) return outline;
        List<Point2>? points = null;
        for (var edge = 0; edge < _region.Count; edge++)
        {
            var outward = _region.Outward(edge);
            if (Math.Abs(outward.V) < 0.7 || Definition.Edge(outward.V < 0 ? 2 : 3) == PanelEdge.Rough) continue;
            var gap = double.MaxValue;
            for (var index = 0; index < outline.Count; index++) gap = Math.Min(gap, -_region.Signed(edge, outline[index]));
            if (gap <= 1e-6 || gap >= strip) continue;
            points ??= new List<Point2>(outline.Points);
            for (var index = 0; index < outline.Count; index++)
            {
                var inside = -_region.Signed(edge, outline[index]);
                if (inside < strip) points.Add(outline[index] + outward * inside);
            }
        }
        if (points == null) return outline;
        return ConvexPolygon2.Hull(points)?.Intersect(_region);
    }

    private static ConvexPolygon2? Hull(ConvexPolygon2 a, ConvexPolygon2 b)
    {
        var points = new List<Point2>(a.Points);
        points.AddRange(b.Points);
        return ConvexPolygon2.Hull(points);
    }

    public static Point2 Centre(ConvexPolygon2 polygon)
    {
        var centre = new Point2(0, 0);
        for (var index = 0; index < polygon.Count; index++) centre = centre + polygon[index] * (1.0 / polygon.Count);
        return centre;
    }
}
