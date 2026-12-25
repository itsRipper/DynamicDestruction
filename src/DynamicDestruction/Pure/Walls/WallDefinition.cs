using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Walls;

// One destructible slab: its frame, region, thickness, shells and damage settings. Settable properties so tests
// can read the measured fixtures with System.Text.Json.
public sealed class WallDefinition
{
    public string WallId { get; set; } = "";
    // World-space frame: origin on the first face, normal through the wall, u along, v up.
    public double[] Origin { get; set; } = Array.Empty<double>();
    public double[] Normal { get; set; } = Array.Empty<double>();
    public double[] U { get; set; } = Array.Empty<double>();
    public double[] V { get; set; } = Array.Empty<double>();
    public double Thickness { get; set; }
    public double DepthTolerance { get; set; } = 0.02;
    // Where holes may be (u,v corners, counter-clockwise): inside the wall's material only.
    public List<double[]> Region { get; set; } = new List<double[]>();
    // The panel itself when Region reaches into neighbouring panels (discovered walls): what a collapse removes and
    // the support graph measures. Empty = the region.
    public List<double[]> CoreRegion { get; set; } = new List<double[]>();
    // What lies beyond the region's -u, +u, -v, +v side; empty = plain.
    public PanelEdge[] Edges { get; set; } = Array.Empty<PanelEdge>();
    // From an open side to the wall's real end, measured by the fit: a hole stopping at the region leaves a sliver there.
    public double[] OpenReach { get; set; } = Array.Empty<double>();
    // Closed doors in the region with their frames (minU, minV, maxU, maxV): blasts leave them standing whole.
    public List<double[]> Doors { get; set; } = new List<double[]>();
    // Discovered walls: per GroundStep along u from GroundFrom, where the slab's material under the panel ends. The
    // panel's own lower edge may lie in the middle of the wall.
    public double[] Ground { get; set; } = Array.Empty<double>();
    public double GroundFrom { get; set; }
    public double GroundStep { get; set; }
    public List<double[]> DevOpening { get; set; } = new List<double[]>();
    public List<WallShell> Shells { get; set; } = new List<WallShell>();
    public double RimUvPerMetre { get; set; } = 1.0;
    // Cut this far in front of the front face and behind the back face too (m): thin layers that are not part of the
    // collider solid (plaster skins, suspended ceilings under a floor) open with the slab. Rims still cover only [0, thickness].
    public double CutBefore { get; set; }
    public double CutAfter { get; set; }
    // Collider parts and the dominant visual and shadow skins span the full measured thickness (fitted walls).
    public bool FullColliderRims { get; set; }
    public bool VolumeCut { get; set; }
    // Material key (WallMaterials), empty = not classified; set by the fit.
    public string Material { get; set; } = "";
    public WallDamage Damage { get; set; } = new WallDamage();
    public WallDebris Debris { get; set; } = new WallDebris();

    public WallDefinition Clone()
    {
        static List<double[]> Copy(List<double[]> list)
        {
            var copy = new List<double[]>(list.Count);
            foreach (var item in list) copy.Add((double[])item.Clone());
            return copy;
        }
        var shells = new List<WallShell>(Shells.Count);
        foreach (var shell in Shells) shells.Add(new WallShell { Path = shell.Path, Rims = Copy(shell.Rims) });
        return new WallDefinition
        {
            WallId = WallId,
            Origin = (double[])Origin.Clone(),
            Normal = (double[])Normal.Clone(),
            U = (double[])U.Clone(),
            V = (double[])V.Clone(),
            Thickness = Thickness,
            DepthTolerance = DepthTolerance,
            Region = Copy(Region),
            CoreRegion = Copy(CoreRegion),
            Edges = (PanelEdge[])Edges.Clone(),
            OpenReach = (double[])OpenReach.Clone(),
            Doors = Copy(Doors),
            Ground = (double[])Ground.Clone(),
            GroundFrom = GroundFrom,
            GroundStep = GroundStep,
            DevOpening = Copy(DevOpening),
            Shells = shells,
            RimUvPerMetre = RimUvPerMetre,
            CutBefore = CutBefore,
            CutAfter = CutAfter,
            FullColliderRims = FullColliderRims,
            VolumeCut = VolumeCut,
            Material = Material,
            Damage = Damage.Copy(),
            Debris = new WallDebris { Material = Debris.Material, Amount = Debris.Amount },
        };
    }

    public WallFrame Frame() => new WallFrame(Vector(Origin, "origin"), Vector(Normal, "normal"), Vector(U, "u"), Vector(V, "v"));
    public ConvexPolygon2 RegionPolygon() => Polygon(Region, "region");
    public PanelEdge Edge(int side) => side < Edges.Length ? Edges[side] : PanelEdge.Plain;

    // Where holes are cut: the region, moved out at open sides and in by `ragged` at rough ones.
    public ConvexPolygon2 CutRegionPolygon(double ragged = 0)
    {
        var region = RegionPolygon();
        if (Edges.Length == 0) return region;
        var (min, max) = region.Bounds();
        double Move(int side) => Edge(side) == PanelEdge.Open ? side < OpenReach.Length ? OpenReach[side] : 0 : Edge(side) == PanelEdge.Rough ? -ragged : 0;
        return ConvexPolygon2.Rectangle(min.U - Move(0), max.U + Move(1), min.V - Move(2), max.V + Move(3));
    }

    public double GroundAt(double u)
    {
        if (Ground.Length == 0) return CoreRegionPolygon().Bounds().Min.V;
        return Ground[Math.Max(0, Math.Min(Ground.Length - 1, (int)Math.Floor((u - GroundFrom) / GroundStep)))];
    }

    public ConvexPolygon2 DevOpeningPolygon() => Polygon(DevOpening, "devOpening");
    public ConvexPolygon2 CoreRegionPolygon() => CoreRegion.Count > 0 ? Polygon(CoreRegion, "coreRegion") : RegionPolygon();

    public void Validate()
    {
        if (WallId.Length == 0) throw new FormatException("wallId is required.");
        Frame();
        RegionPolygon();
        if (CoreRegion.Count > 0) CoreRegionPolygon();
        if (DevOpening.Count > 0) DevOpeningPolygon();
        if (Thickness <= 0) throw new FormatException(WallId + ": thickness must be positive.");
        if (Shells.Count == 0) throw new FormatException(WallId + ": no shells.");
        if (CutBefore < 0 || CutAfter < 0 || CutBefore > 1 || CutAfter > 1) throw new FormatException(WallId + ": cutBefore/cutAfter must be 0..1 m.");
        foreach (var shell in Shells)
        {
            if (shell.Path.Length == 0) throw new FormatException(WallId + ": shell without path.");
            foreach (var rim in shell.Rims)
            {
                if (rim.Length != 2 || rim[1] <= rim[0] || rim[0] < -DepthTolerance || rim[1] > Thickness + DepthTolerance)
                    throw new FormatException(WallId + ": bad rim range for " + shell.Path + ".");
            }
        }
        Damage.Validate(WallId);
        Debris.Validate(WallId);
    }

    private Vec3 Vector(double[] values, string name)
    {
        if (values.Length != 3) throw new FormatException(WallId + ": " + name + " needs 3 numbers.");
        return new Vec3(values[0], values[1], values[2]);
    }

    private ConvexPolygon2 Polygon(List<double[]> corners, string name)
    {
        var points = new List<Point2>(corners.Count);
        foreach (var corner in corners)
        {
            if (corner.Length != 2) throw new FormatException(WallId + ": " + name + " corners need 2 numbers.");
            points.Add(new Point2(corner[0], corner[1]));
        }
        try { return new ConvexPolygon2(points); }
        catch (ArgumentException exception) { throw new FormatException(WallId + ": " + name + ": " + exception.Message); }
    }
}

public enum PanelEdge
{
    // The region's border is the wall's own, or another panel goes on behind it.
    Plain,
    // Other structure begins (a ceiling, a cross wall): a hole breaks off unevenly before it.
    Rough,
    // A window or doorway.
    Open,
}

public sealed class WallShell
{
    // Searched in all loaded scenes.
    public string Path { get; set; } = "";
    // Depth ranges [from, to] whose rims this shell's meshes carry.
    public List<double[]> Rims { get; set; } = new List<double[]>();

    public List<RimRange> RimRanges()
    {
        var ranges = new List<RimRange>(Rims.Count);
        foreach (var rim in Rims) ranges.Add(new RimRange(rim[0], rim[1]));
        return ranges;
    }
}

public sealed class WallDebris
{
    public static readonly string[] Materials = { "concrete", "brick", "plaster", "metal", "wood" };

    public string Material { get; set; } = "concrete";
    // Multiplier on the material's chunk count (0 = no debris from this wall).
    public double Amount { get; set; } = 1.0;

    public void Validate(string wallId)
    {
        if (Array.IndexOf(Materials, Material) < 0 || Amount < 0 || Amount > 4)
            throw new FormatException(wallId + ": bad debris settings (material one of " + string.Join(", ", Materials) + ", amount 0..4).");
    }
}

public sealed class WallDamage
{
    // Explosions farther than this from the wall plane (either side) do nothing.
    public double MaxPlaneDistance { get; set; } = 2.5;
    public double HoleRadius { get; set; } = 0.9;
    // Radius shrinks linearly with plane distance down to this fraction at MaxPlaneDistance.
    public double FarRadiusFraction { get; set; } = 0.5;
    public double RadiusJitter { get; set; } = 0.18;
    public int Points { get; set; } = 14;
    // Holes from low explosions are lifted so their bottom reaches the region floor (walkable openings).
    public bool SnapToFloor { get; set; } = true;

    // Damage energy (accumulated at the impact point) needed before the wall opens. Energy 1 = a reference
    // grenade (F-1/RGD-5, 7 m blast radius) at the wall face; it opens a hole of HoleRadius.
    // Below this the impact only weakens the wall for later ones.
    public double OpenEnergy { get; set; } = 0.2;
    // Blasts up to this multiple of MaxPlaneDistance still deposit (fading) damage that
    // later impacts add to; only beyond it they are ignored.
    public double WeakenReach { get; set; } = 1.6;
    // Repeated impacts grow a hole (radius ∝ √energy) up to this radius (m).
    public double MaxHoleRadius { get; set; } = 1.6;
    // How far an impact's damage reaches along the wall for later impacts, in hole radii.
    public double ImpactSpread { get; set; } = 1.25;
    // Strips of wall thinner than this are absorbed: between a hole and the floor or ceiling, and between
    // two holes (m). Thin lintels, sills and pillars of a blown-out wall would not stay up.
    public double MinStrip { get; set; } = 0.15;
    // An impact depositing less than this (at its own point) does nothing to the material, however often
    // it is repeated: hand tools do not chip reinforced concrete (WallMaterials).
    public double MinHitEnergy { get; set; }
    // Mean size of the fracture cells (m): the wall breaks along a fixed irregular cell pattern
    // (FracturePattern), each broken cell becomes a debris slab. Set per material.
    public double CellSize { get; set; } = 0.42;

    public WallDamage Copy() => (WallDamage)MemberwiseClone();

    public void Validate(string wallId)
    {
        if (MinHitEnergy < 0) throw new FormatException(wallId + ": bad damage settings (minHitEnergy).");
        if (MaxPlaneDistance <= 0 || HoleRadius <= 0 || FarRadiusFraction <= 0 || FarRadiusFraction > 1 || RadiusJitter < 0 || RadiusJitter >= 0.5 || Points < 6 || Points > 48
            || OpenEnergy <= 0 || WeakenReach <= 1 || MaxHoleRadius < HoleRadius || ImpactSpread <= 0 || MinStrip < 0 || MinStrip > 1 || CellSize < 0.15 || CellSize > 2)
            throw new FormatException(wallId + ": bad damage settings.");
    }
}

// From EFT's naming convention.
public enum PartRole
{
    Visual,
    Decal,
    Shadow,
    MovementCollider,
    BallisticCollider,
    Other,
}

public static class PartRoles
{
    public static PartRole FromName(string objectName)
    {
        if (objectName.IndexOf("_decal_", StringComparison.OrdinalIgnoreCase) >= 0) return PartRole.Decal;
        if (objectName.IndexOf("_SHADOW_", StringComparison.OrdinalIgnoreCase) >= 0) return PartRole.Shadow;
        if (objectName.IndexOf("_BALLISTIC", StringComparison.OrdinalIgnoreCase) >= 0) return PartRole.BallisticCollider;
        if (objectName.EndsWith("_COLLIDER", StringComparison.OrdinalIgnoreCase)) return PartRole.MovementCollider;
        if (objectName.IndexOf("_LOD", StringComparison.OrdinalIgnoreCase) >= 0) return PartRole.Visual;
        return PartRole.Other;
    }

    // Decals are overlays: they lose the hole area but get no rims.
    public static bool GetsRims(PartRole role) => role != PartRole.Decal;
}
