using System;
using System.Collections.Generic;

namespace DynamicDestruction.Pure.Walls;

// How hard a material is to break (energy 1 = an F-1/RGD-5 grenade at the face, see WallDamage).
public sealed class WallMaterial
{
    public WallMaterial(string key, string debris, double openEnergy, double holeRadius, double maxHoleRadius, double impactSpread, double minHitEnergy, double referenceThickness, double cellSize)
    {
        CellSize = cellSize;
        Key = key;
        Debris = debris;
        OpenEnergy = openEnergy;
        HoleRadius = holeRadius;
        MaxHoleRadius = maxHoleRadius;
        ImpactSpread = impactSpread;
        MinHitEnergy = minHitEnergy;
        ReferenceThickness = referenceThickness;
    }

    public string Key { get; }
    public string Debris { get; }
    public double OpenEnergy { get; }
    public double HoleRadius { get; }
    public double MaxHoleRadius { get; }
    public double ImpactSpread { get; }
    public double MinHitEnergy { get; }
    // Thickness the energies are for; 0 = thickness does not matter (sheet metal).
    public double ReferenceThickness { get; }
    // Mean fracture cell size (m) before the thickness scale: brick breaks small, plaster in big sheets.
    public double CellSize { get; }
}

// Material classes and their resistance. A panel is classified by the ballistic material covering
// most of it (BallisticCollider.TypeOfMaterial, also the _BALLISTIC_<material> suffix of the collider object). The
// numbers are gameplay tuning, in grenades at the face:
// - plaster, drywall, plastic, tiles: one grenade, big ragged holes; wood: one grenade;
// - brick: one close grenade opens a small hole, more widen it;
// - concrete (0.3 m): two grenades on one spot; thicker walls need more (scaled by thickness);
// - sheet metal: one close grenade; thick metal: four or more close grenades, distant blasts do nothing.
// MinHitEnergy keeps weak impacts from wearing down hard materials.
public static class WallMaterials
{
    public static readonly WallMaterial Plaster = new("plaster", "plaster", 0.15, 1.0, 2.2, 1.25, 0.02, 0.15, 0.55);
    public static readonly WallMaterial Wood = new("wood", "wood", 0.2, 0.9, 2.0, 1.25, 0.03, 0.1, 0.5);
    public static readonly WallMaterial Brick = new("brick", "brick", 0.45, 0.8, 1.8, 1.4, 0.08, 0.25, 0.32);
    public static readonly WallMaterial Concrete = new("concrete", "concrete", 1.2, 0.65, 1.6, 1.7, 0.15, 0.3, 0.42);
    public static readonly WallMaterial SheetMetal = new("metal_thin", "metal", 0.35, 0.8, 1.8, 1.3, 0.05, 0, 0.6);
    public static readonly WallMaterial ThickMetal = new("metal_thick", "metal", 3.0, 0.5, 1.2, 1.8, 0.35, 0.3, 0.45);

    public static readonly IReadOnlyList<WallMaterial> All = new[] { Plaster, Wood, Brick, Concrete, SheetMetal, ThickMetal };

    // Gameplay cutoffs on the fitted solid, never on a location or a building name.
    public static bool Fortified(WallDefinition wall) =>
        (wall.Material == Concrete.Key && wall.Thickness >= 0.75) ||
        (wall.Material == ThickMetal.Key && wall.Thickness >= 0.4);

    public static WallMaterial? ByKey(string key)
    {
        foreach (var material in All)
            if (string.Equals(material.Key, key, StringComparison.OrdinalIgnoreCase)) return material;
        return null;
    }

    // The material named by a ballistic material (enum name such as MetalThick) or a collider
    // object name (..._BALLISTIC_concrete), or null when it names none (soil, water, bodies).
    public static WallMaterial? FromBallistic(string name)
    {
        var at = name.IndexOf("_BALLISTIC", StringComparison.OrdinalIgnoreCase);
        var text = (at >= 0 ? name.Substring(at + 10) : name).ToLowerInvariant();
        if (text.Contains("metalthick") || text.Contains("bulletproof")) return ThickMetal;
        if (text.Contains("metalthin") || text.Contains("chainfence") || text.Contains("metal")) return SheetMetal;
        if (text.Contains("concrete") || text.Contains("generichard") || text.Contains("asphalt")) return Concrete;
        if (text.Contains("brick") || text.Contains("stone") || text.Contains("gravel")) return Brick;
        if (text.Contains("wood")) return Wood;
        if (text.Contains("plaster") || text.Contains("plastic") || text.Contains("cardboard") || text.Contains("tile") || text.Contains("genericsoft")
            || text.Contains("fabric") || text.Contains("glass") || text.Contains("rubber")) return Plaster;
        return null;
    }

    // Second opinion from a visual material name (when no ballistic collider names one).
    public static WallMaterial? FromVisual(string name)
    {
        var text = name.ToLowerInvariant();
        if (text.Contains("brick")) return Brick;
        if (text.Contains("plaster") || text.Contains("stucco") || text.Contains("drywall") || text.Contains("tile") || text.Contains("gypsum")) return Plaster;
        if (text.Contains("wood") || text.Contains("plank")) return Wood;
        if (text.Contains("metal") || text.Contains("steel") || text.Contains("iron")) return SheetMetal;
        if (text.Contains("concrete") || text.Contains("beton") || text.Contains("cement")) return Concrete;
        return null;
    }

    // Thicker walls need proportionally more energy (0.4..2.5 x: a 0.15 m concrete partition opens with one grenade, a
    // 0.3 m wall with two, a 0.54 m wall with three or four) and open smaller holes. Keeps the wall's geometry settings.
    public static void Apply(WallDefinition definition, WallMaterial material)
    {
        var damage = definition.Damage;
        var factor = material.ReferenceThickness > 0 ? Math.Max(0.4, Math.Min(2.5, definition.Thickness / material.ReferenceThickness)) : 1.0;
        damage.OpenEnergy = material.OpenEnergy * factor;
        var radius = Math.Max(0.7, Math.Min(1.2, 1 / Math.Sqrt(factor)));
        damage.HoleRadius = material.HoleRadius * radius;
        damage.MaxHoleRadius = Math.Max(damage.HoleRadius, material.MaxHoleRadius * radius);
        // Damage must accumulate between grenades that land a metre or so apart, also on hard walls whose
        // holes are small: the spread radius is at least 1.3 m.
        damage.ImpactSpread = Math.Max(material.ImpactSpread, 1.3 / damage.HoleRadius);
        damage.MinHitEnergy = material.MinHitEnergy * Math.Min(1.5, factor);
        // Thick walls break into bigger blocks.
        damage.CellSize = material.CellSize * Math.Max(0.9, Math.Min(1.4, 0.8 + definition.Thickness));
        definition.Debris.Material = material.Debris;
        definition.Material = material.Key;
    }

    public static WallMaterial? Dominant(IEnumerable<(WallMaterial Material, double Area)> votes)
    {
        var totals = new Dictionary<WallMaterial, double>();
        foreach (var (material, area) in votes) totals[material] = (totals.TryGetValue(material, out var sum) ? sum : 0) + area;
        WallMaterial? best = null;
        var bestArea = 0.0;
        foreach (var pair in totals)
            if (pair.Value > bestArea)
            {
                best = pair.Key;
                bestArea = pair.Value;
            }
        return best;
    }
}
