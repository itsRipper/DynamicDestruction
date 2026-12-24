using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using BepInEx.Logging;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using EFT;
using EFT.Interactive;
using UnityEngine;

namespace DynamicDestruction.World;

// Hides objects hung on a wall (posters, lamps, signs, cables) over a hole by deactivating their
// GameObject: Perfect Culling only toggles Renderer.enabled.
internal sealed class AttachedPropSet
{
    private const float MaxExtent = 8f;

    private readonly LiveWall _wall;
    private readonly List<Candidate> _candidates = new();
    private readonly List<GameObject> _hidden = new();

    private sealed class Candidate
    {
        public Candidate(GameObject target, WallBox box)
        {
            Target = target;
            Box = box;
        }

        public GameObject Target { get; }
        public WallBox Box { get; }
    }

    private readonly VehicleFilter _vehicles;
    public AttachedPropSet(LiveWall wall, VehicleFilter vehicles)
    {
        _wall = wall;
        _vehicles = vehicles;
    }

    public int CandidateCount => _candidates.Count;

    public void Scan(SceneIndex index, ManualLogSource log)
    {
        var timer = Stopwatch.StartNew();
        var slab = SlabBounds();
        var seen = new HashSet<GameObject>();
        var items = new List<SceneIndex.Item>();
        index.Query(slab, items);
        foreach (var item in items) Consider(item.Target, seen);
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_PROPS_SCAN", ("wall", _wall.Id), ("examined", items.Count), ("candidates", _candidates.Count), ("ms", timer.Elapsed.TotalMilliseconds)));
    }

    public void Apply(IReadOnlyList<ConvexPolygon2> holes, ManualLogSource log)
    {
        var hide = new HashSet<GameObject>();
        int grounded = 0, large = 0;
        var names = new StringBuilder();
        foreach (var candidate in _candidates)
        {
            if (candidate.Target == null) continue;
            var verdict = AttachedProps.Decide(_wall.Definition, candidate.Box, holes, out var fraction);
            if (verdict == PropVerdict.KeepGrounded) grounded++;
            else if (verdict == PropVerdict.KeepLarge) large++;
            if (verdict != PropVerdict.Hide) continue;
            hide.Add(candidate.Target);
            if (names.Length < 600) names.Append(names.Length > 0 ? ";" : "").Append(candidate.Target.name).Append('@').Append(fraction.ToString("0.00"));
        }
        var shown = 0;
        for (var index = _hidden.Count - 1; index >= 0; index--)
        {
            var target = _hidden[index];
            if (target != null && hide.Contains(target)) continue;
            if (target != null) target.SetActive(true);
            _hidden.RemoveAt(index);
            shown++;
        }
        var newlyHidden = 0;
        foreach (var target in hide)
        {
            if (!target.activeSelf) continue;
            target.SetActive(false);
            _hidden.Add(target);
            newlyHidden++;
        }
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_PROPS", ("wall", _wall.Id), ("hidden", _hidden.Count), ("new", newlyHidden), ("shown", shown),
            ("keptGrounded", grounded), ("keptLarge", large), ("objects", names.Length == 0 ? "none" : names.ToString())));
    }

    public void RestoreAll()
    {
        foreach (var target in _hidden)
            if (target != null) target.SetActive(true);
        _hidden.Clear();
    }

    private void Consider(GameObject target, HashSet<GameObject> seen)
    {
        if (!seen.Add(target) || !target.activeInHierarchy) return;
        if (_vehicles.Contains(target.transform, target.GetComponent<MeshFilter>()?.sharedMesh) ||
            SurfacePolicy.LightingVolume(target.name)) return;
        foreach (var shell in _wall.PropShells)
            if (target.transform.IsChildOf(shell)) return;
        // Meshes the wall cuts (found by the spatial search, anywhere in the hierarchy) are the wall, and
        // so is anything whose deactivation would take them along.
        foreach (var slot in _wall.Slots)
            foreach (var owner in slot.Owners)
                if (owner != null && owner.transform.IsChildOf(target.transform)) return;
        // Never touch dynamic or interactive things: players, bots, loot, doors, switches, physics props.
        if (target.GetComponentInParent<Rigidbody>() != null || target.GetComponentInParent<CharacterController>() != null
            || target.GetComponentInParent<InteractableObject>() != null || target.GetComponentInParent<Player>() != null) return;
        if (!SubtreeBounds(target, out var bounds)) return;
        var size = bounds.size;
        if (size.x > MaxExtent || size.y > MaxExtent || size.z > MaxExtent) return;
        var box = WallBox.Around(_wall.Frame, Corners(bounds));
        if (!AttachedProps.NearSlab(_wall.Definition, box)) return;
        _candidates.Add(new Candidate(target, box));
    }

    // A parent holding many props gets a large box and is kept; its children are judged on their own.
    private static bool SubtreeBounds(GameObject target, out Bounds bounds)
    {
        bounds = default;
        var any = false;
        foreach (var renderer in target.GetComponentsInChildren<Renderer>())
            Add(ref bounds, ref any, renderer.bounds);
        if (SceneRenderers.Stripped)
            foreach (var filter in target.GetComponentsInChildren<MeshFilter>())
                if (!filter.TryGetComponent<Renderer>(out _) && SceneRenderers.TryGet(filter, out var kept)) Add(ref bounds, ref any, kept.Bounds);
        foreach (var collider in target.GetComponentsInChildren<Collider>())
            if (!collider.isTrigger && collider.enabled) Add(ref bounds, ref any, collider.bounds);
        foreach (var light in target.GetComponentsInChildren<Light>())
            Add(ref bounds, ref any, new Bounds(light.transform.position, Vector3.one * 0.1f));
        return any;
    }

    private static void Add(ref Bounds bounds, ref bool any, Bounds b)
    {
        if (b.size == Vector3.zero && b.center == Vector3.zero) return;
        if (any) bounds.Encapsulate(b);
        else { bounds = b; any = true; }
    }

    private Bounds SlabBounds()
    {
        var definition = _wall.Definition;
        var (min, max) = definition.RegionPolygon().Bounds();
        var bounds = new Bounds(UnityMeshes.Vector(_wall.Frame.World(min, -AttachedProps.Band)), Vector3.zero);
        foreach (var depth in new[] { -AttachedProps.Band, definition.Thickness + AttachedProps.Band })
        {
            bounds.Encapsulate(UnityMeshes.Vector(_wall.Frame.World(min, depth)));
            bounds.Encapsulate(UnityMeshes.Vector(_wall.Frame.World(max, depth)));
            bounds.Encapsulate(UnityMeshes.Vector(_wall.Frame.World(new Point2(min.U, max.V), depth)));
            bounds.Encapsulate(UnityMeshes.Vector(_wall.Frame.World(new Point2(max.U, min.V), depth)));
        }
        return bounds;
    }

    private static Vec3[] Corners(Bounds b)
    {
        var min = b.min;
        var max = b.max;
        var corners = new Vec3[8];
        for (var index = 0; index < 8; index++)
            corners[index] = new Vec3((index & 1) == 0 ? min.x : max.x, (index & 2) == 0 ? min.y : max.y, (index & 4) == 0 ? min.z : max.z);
        return corners;
    }
}
