using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using BepInEx.Logging;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure;
using DynamicDestruction.Pure.Debris;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using EFT.Ballistics;
using UnityEngine;

namespace DynamicDestruction.World;

// Everything a wall shows besides its meshes: debris, rubble, decals, break detail, dust and sound.
internal sealed class OpeningEffects
{
    private static readonly string[] RebarMaterials = { "metal_garbage_d_02", "Custom_Metal_Rust", "Factory_rust_metal_01", "City_Metal_Rust_Gray" };

    private readonly ManualLogSource _log;
    private readonly Settings _settings;
    private readonly Func<SceneIndex> _scene;
    private readonly BreakDetail? _detail;
    private readonly BreachDecals _decals;
    private readonly DebrisPool? _debris;
    private readonly RubbleField? _rubble;
    private readonly List<LiveWall> _sharing = new();
    private readonly Func<Vec3, bool> _gone;

    public OpeningEffects(ManualLogSource log, Settings settings, RaidWork work, Func<SceneIndex> scene)
    {
        _log = log;
        _settings = settings;
        _scene = scene;
        _gone = Gone;
        Material? rebar = null;
        var rebarRank = int.MaxValue;
        foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
        {
            if (material.name == "Factory_Brick_broken_02" || material.name == "Factory_Brick_broken_01" && BrokenBrick == null) BrokenBrick = material;
            // The rebar in the maps' own concrete heaps first, then generic rusty steel.
            var rank = Array.IndexOf(RebarMaterials, material.name);
            if (rank >= 0 && rank < rebarRank) (rebar, rebarRank) = (material, rank);
        }
        _detail = settings.OpeningDetail.Value ? new BreakDetail(log, work, rebar) : null;
        _decals = new BreachDecals(log);
        Breach = new BreachEffects(log);
        Audio = settings.DestructionSounds.Value ? new DestructionAudio(settings.DestructionVolume, log) : null;
        // Loose pieces only fall as debris: without the pool they would just vanish.
        if (settings.DebrisEnabled.Value && settings.DebrisMaxPieces.Value > 0)
        {
            _debris = new DebrisPool(log, settings.DebrisMaxPieces.Value, settings.DebrisLifetime.Value, Audio, settings.DebrisBreakUp.Value);
            _debris.Landed += Breach.Puff;
            _rubble = new RubbleField(log);
        }
    }

    public Material? BrokenBrick { get; }
    public BreachEffects Breach { get; }
    public DestructionAudio? Audio { get; }
    public Action<Renderer>? RubbleCandidate => _rubble != null ? _rubble.Consider : null;

    public IEnumerator? Warm() => _debris?.Warm();

    public void Tick()
    {
        _debris?.Tick();
        Audio?.Tick();
        _rubble?.Tick();
    }

    public void SceneIndexed() => _rubble?.LogLibrary();

    public void Impulse(Vector3 position, double strength) => _debris?.Impulse(position, strength);

    // The wall shows its original meshes again.
    public void Cleared(LiveWall wall)
    {
        wall.ShownHoles.Clear();
        wall.ShownCells.Clear();
        wall.ShownReleased = 0;
        _decals.Restore(wall);
        _detail?.Clear(wall);
        wall.Props?.RestoreAll();
    }

    public void Published(WallSnapshot snapshot, List<ConvexPolygon2> holes, List<MeshSlot> slots, List<SurgeryOutput> outputs, bool selfCheck)
    {
        var wall = snapshot.Wall;
        var tracing = snapshot.Tracing;
        try { if (!tracing) wall.Props?.Apply(holes, _log); }
        catch (Exception exception) { _log.LogError(TraceLine.Format("DD_PROPS_FAILED", ("wall", wall.Id), ("stage", "apply"), ("error", exception.Message))); }
        // Chunks resting on what just changed (the grown hole, hidden props) must fall, not hang.
        WakeDebris(wall);
        _decals.ClearOpening(wall, holes);
        if (!tracing) Breach.Opening(wall, holes);
        if (!tracing && holes.Count > 0 && !wall.Collapsed)
        {
            var at = wall.LastBlast ?? UnityMeshes.Vector(wall.Frame.World(WallState.Centre(holes[0]), wall.Definition.Thickness / 2));
            Audio?.Break(DebrisProfile.For(wall.Definition.Debris).Material, at, Mathf.Sqrt((float)wall.State.OpenArea) / 2);
        }
        FindSharing(wall);
        SpawnDebris(snapshot, holes, slots, outputs);
        if (tracing) return;
        if (_detail != null)
        {
            _detail.Apply(wall, holes, _sharing);
            // This hole may have removed what the neighbours' lumps and bars were fixed to.
            foreach (var other in _sharing.ToArray())
            {
                if (!_detail.Shows(other)) continue;
                FindSharing(other);
                _detail.Apply(other, other.ShownHoles, _sharing);
            }
        }
        if (selfCheck)
            for (var hole = 0; hole < holes.Count && hole < 4; hole++) SelfCheck(wall, holes[hole]);
    }

    // Open walls that cut the same meshes next to or across this one.
    private void FindSharing(LiveWall wall)
    {
        _sharing.Clear();
        if (wall.DoorAnchor != null) return;
        foreach (var slot in wall.Slots)
            foreach (var other in slot.Walls)
                if (other != wall && other.DoorAnchor == null && other.ShownHoles.Count > 0 && Touch(wall.Box, other.Box) && !_sharing.Contains(other))
                    _sharing.Add(other);
    }

    private static bool Touch((Vec3 Min, Vec3 Max) a, (Vec3 Min, Vec3 Max) b)
    {
        const double margin = 0.1;
        return a.Min.X < b.Max.X + margin && b.Min.X < a.Max.X + margin && a.Min.Y < b.Max.Y + margin && b.Min.Y < a.Max.Y + margin &&
            a.Min.Z < b.Max.Z + margin && b.Min.Z < a.Max.Z + margin;
    }

    private bool Gone(Vec3 world)
    {
        foreach (var other in _sharing)
            if (SharedSlab.OpenAt(other.Definition, other.Frame, other.ShownHoles, world)) return true;
        return false;
    }

    public void WakeDebris(LiveWall wall)
    {
        var bounds = new Bounds(UnityMeshes.Vector((wall.Box.Min + wall.Box.Max) * 0.5), UnityMeshes.Vector(wall.Box.Max - wall.Box.Min));
        bounds.Expand(3f);
        _debris?.WakeNear(bounds);
        _rubble?.Resettle(bounds);
    }

    public void End(Action<string, Action> cleanup)
    {
        cleanup("decals", _decals.Shutdown);
        cleanup("detail", () => _detail?.ClearAll());
        cleanup("audio", () => Audio?.Destroy());
        cleanup("debris", () => _debris?.Destroy());
        cleanup("rubble", () => _rubble?.Clear());
    }

    private void SelfCheck(LiveWall wall, ConvexPolygon2 hole)
    {
        var centre = WallState.Centre(hole);
        var near = UnityMeshes.Vector(wall.Frame.World(centre, -0.6));
        var far = UnityMeshes.Vector(wall.Frame.World(centre, wall.Definition.Thickness + 0.6));
        var result = new StringBuilder();
        foreach (var (mask, name) in new[] { (BallisticsCalculatorConstants.HitMask, "bullet"), (LayersMaskController.PlayerStaticCollisionsMask, "movement") })
        {
            var forward = Physics.Linecast(near, far, out var hitForward, mask, QueryTriggerInteraction.Ignore);
            var backward = Physics.Linecast(far, near, out var hitBackward, mask, QueryTriggerInteraction.Ignore);
            result.Append(name).Append(':').Append(forward ? hitForward.collider.name : "open").Append('/').Append(backward ? hitBackward.collider.name : "open").Append(' ');
        }
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_SURGERY_CHECK", ("wall", wall.Id), ("u", centre.U), ("v", centre.V), ("result", result.ToString().Trim())));
    }

    // Torch kerfs throw nothing of their own.
    private void SpawnDebris(WallSnapshot snapshot, List<ConvexPolygon2> holes, List<MeshSlot> slots, List<SurgeryOutput> outputs)
    {
        var wall = snapshot.Wall;
        var revision = snapshot.Revision;
        var tracing = snapshot.Tracing;
        var previous = new List<ConvexPolygon2>(wall.ShownHoles);
        wall.ShownHoles.Clear();
        wall.ShownHoles.AddRange(holes);
        var outlines = new List<ConvexPolygon2>();
        foreach (var pair in snapshot.Broken)
            if (wall.ShownCells.Add(pair.Key)) outlines.Add(pair.Value.Polygon);
        var released = new List<ConvexPolygon2>();
        var loose = wall.State.Released;
        for (var index = wall.ShownReleased; index < snapshot.Released && index < loose.Count; index++) released.Add(loose[index]);
        wall.ShownReleased = Math.Max(wall.ShownReleased, Math.Min(snapshot.Released, loose.Count));
        if (_debris == null || wall.Definition.Debris.Amount <= 0 || wall.Blown) return;
        try
        {
            var profile = DebrisProfile.For(wall.Definition.Debris);
            var budget = _settings.DebrisPerEvent.Value;
            var slabBudget = Math.Min(40, budget + 12);
            if (wall.Collapsed)
            {
                // A collapsing panel breaks into bigger pieces that mostly drop instead of flying.
                profile.MinSize *= 2;
                profile.MaxSize *= 2.2;
                profile.MaxSpeed *= 0.35;
                budget = budget * 3 / 2;
                if (!wall.CollapseSlabsShown)
                {
                    // The panel comes down as about 30 blocks of itself (a coarse pattern over its core).
                    wall.CollapseSlabsShown = true;
                    var core = wall.Definition.CoreRegionPolygon();
                    var spacing = Math.Max(0.6, Math.Min(1.6, Math.Sqrt(core.Area / 30)));
                    var blocks = new FracturePattern(core, spacing, FracturePattern.Seed(wall.Id) ^ 0xC011A95EUL);
                    var (min, max) = core.Bounds();
                    var found = new List<FractureCell>();
                    blocks.CellsNear((min + max) * 0.5, (max - min).Length / 2, found);
                    // Not where the wall was open already (those pieces flew earlier).
                    foreach (var block in found)
                        if (!CellDebris.Inside(previous, block.Centroid)) outlines.Add(block.Polygon);
                    slabBudget = 56;
                }
            }
            else if (!tracing) CellDebris.BlownOut(wall.Definition, wall.State, wall.Id, revision, previous, holes, released, outlines);
            if (outlines.Count == 0 && released.Count == 0) return;
            var (material, skin) = Skin(wall, slots, outputs, outlines, released);
            if (material != null) wall.DebrisMaterial = material;
            // What a neighbouring panel opened before has already come down.
            bool Fell(ConvexPolygon2 outline) => Gone(wall.Frame.World(outline.Centroid(), wall.Definition.Thickness / 2));
            outlines.RemoveAll(Fell);
            released.RemoveAll(Fell);
            if (outlines.Count == 0 && released.Count == 0) return;
            var blast = wall.LastBlast.HasValue
                ? UnityMeshes.Vec(wall.LastBlast.Value)
                : wall.Frame.World(WallState.Centre(holes[holes.Count - 1]), -1.0);
            var timer = Stopwatch.StartNew();
            var seed = DamagePolygon.Seed(wall.Id, revision);
            var slabs = CellDebris.Plan(wall.Definition, profile, outlines, blast, wall.LastStrength, wall.Collapsed, slabBudget, seed ^ 0x51ABUL, skin, _gone);
            slabs.AddRange(CellDebris.Plan(wall.Definition, profile, released, blast, wall.LastStrength, true, 8, seed ^ 0x100CEUL, skin, _gone));
            Predicate<Collider> own = wall.Owns;
            _debris.SpawnSlabs(slabs, profile, wall.DebrisMaterial, own);
            var slabMs = timer.Elapsed.TotalMilliseconds;
            // Crumbs between the slabs of a blast (the slabs are the bulk).
            var pieces = outlines.Count == 0 ? new List<DebrisPiece>() :
                DebrisPlanner.Plan(wall.Definition, profile, previous, holes, blast, wall.LastStrength, Math.Max(4, budget / 3), seed);
            pieces.RemoveAll(piece => Gone(piece.Position));
            if (pieces.Count > 0) _debris.Spawn(pieces, profile, wall.DebrisMaterial, 0, own);
            if (_rubble != null && !tracing)
            {
                _scene();
                var removed = new List<ConvexPolygon2>(outlines);
                removed.AddRange(released);
                _rubble.Drop(wall, removed, UnityMeshes.Vector(blast), wall.Collapsed);
            }
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_DEBRIS", ("wall", wall.Id), ("revision", revision), ("slabs", slabs.Count), ("blown", outlines.Count),
                ("loose", released.Count), ("slabMs", slabMs), ("pieces", pieces.Count), ("material", profile.Material),
                ("look", wall.DebrisMaterial != null ? wall.DebrisMaterial.name : "none"), ("skin", skin != null), ("pool", _debris.Stats())));
        }
        catch (Exception exception)
        {
            _log.LogError(TraceLine.Format("DD_DEBRIS_FAILED", ("wall", wall.Id), ("error", exception.Message)));
        }
    }

    // The visual sub-mesh that lost the most area (the face where it broke; on painted walls the VP layer,
    // not the LOD mesh underneath).
    private static (Material?, DebrisSkin?) Skin(LiveWall wall, List<MeshSlot> slots, List<SurgeryOutput> outputs,
        List<ConvexPolygon2> outlines, List<ConvexPolygon2> released)
    {
        var best = -1;
        Material? material = null;
        var bestArea = 0.0;
        for (var index = 0; index < outputs.Count && index < slots.Count; index++)
        {
            var slot = slots[index];
            if (slot.Role != PartRole.Visual || !outputs[index].Changed || slot.Filters.Count == 0 || !wall.Slots.Contains(slot)) continue;
            var renderer = slot.Filters[0] != null ? slot.Filters[0].GetComponent<Renderer>() : null;
            if (renderer == null) continue;
            var materials = renderer.sharedMaterials;
            var sub = outputs[index].Cut.DominantSubMesh;
            var area = outputs[index].Cut.RemovedAreaPerSubMesh[sub];
            if (sub < materials.Length && materials[sub] != null && area > bestArea)
            {
                best = index;
                material = materials[sub];
                bestArea = area;
            }
        }
        if (best < 0) return (null, null);
        Point2 min = new(double.MaxValue, double.MaxValue), max = new(double.MinValue, double.MinValue);
        foreach (var list in new[] { outlines, released })
            foreach (var outline in list)
            {
                var (a, b) = outline.Bounds();
                min = new Point2(Math.Min(min.U, a.U), Math.Min(min.V, a.V));
                max = new Point2(Math.Max(max.U, b.U), Math.Max(max.V, b.V));
            }
        var part = outputs[best].Part;
        var skin = new DebrisSkin(part.Source, part.LocalToWorld, wall.Frame, wall.Definition.Thickness, outputs[best].Cut.DominantSubMesh, min, max);
        return (material, skin.Empty ? null : skin);
    }
}
