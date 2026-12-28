using System.Collections;
using System.Collections.Generic;
using System.Text;
using BepInEx.Logging;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using UnityEngine;

namespace DynamicDestruction.World;

// Hides objects hung on a wall (posters, lamps, signs, cables) over a hole by deactivating their
// GameObject: Perfect Culling only toggles Renderer.enabled.
internal sealed class AttachedPropSet
{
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

    private readonly PropCatalog _props;
    private IEnumerator? _scan;

    public AttachedPropSet(LiveWall wall, PropCatalog props)
    {
        _wall = wall;
        _props = props;
    }

    // One object per step; an opening finishes what is left.
    public IEnumerator Scan(SceneIndex index) => _scan = Steps(index);

    private IEnumerator Steps(SceneIndex index)
    {
        var items = new List<SceneIndex.Item>();
        index.Query(SlabBounds(), items);
        var seen = new HashSet<int>();
        HashSet<Transform>? parents = null;
        foreach (var item in items)
        {
            if (!seen.Add(item.Owner)) continue;
            yield return null;
            if (item.Target == null || _props.Describe(item) is not { } corners) continue;
            var box = WallBox.Around(_wall.Frame, corners);
            if (AttachedProps.NearSlab(_wall.Definition, box) && Hangs(item.Target, parents ??= WallParents())) _candidates.Add(new Candidate(item.Target, box));
        }
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_PROPS_SCAN", ("wall", _wall.Id), ("examined", seen.Count), ("candidates", _candidates.Count)));
    }

    // Meshes the wall cuts (found by the spatial search, anywhere in the hierarchy) are the wall, and
    // so is anything whose deactivation would take them along.
    private HashSet<Transform> WallParents()
    {
        var parents = new HashSet<Transform>();
        foreach (var slot in _wall.Slots)
            foreach (var owner in slot.Owners)
                for (var node = owner != null ? owner.transform : null; node != null && parents.Add(node); node = node.parent) { }
        return parents;
    }

    private bool Hangs(GameObject target, HashSet<Transform> wallParents)
    {
        var node = target.transform;
        if (!target.activeInHierarchy || wallParents.Contains(node)) return false;
        foreach (var shell in _wall.PropShells)
            if (node.IsChildOf(shell)) return false;
        return true;
    }

    public void Apply(IReadOnlyList<ConvexPolygon2> holes, ManualLogSource log)
    {
        if (_scan != null) SpreadWork.Finish(_scan);
        _scan = null;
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
}
