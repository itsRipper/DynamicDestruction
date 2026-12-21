using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Logging;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Structure;
using DynamicDestruction.Pure.Walls;
using EFT.Interactive;
using UnityEngine;

namespace DynamicDestruction.World;

// Structural collapse: each falling panel gets its whole core region opened through
// the hole machinery. Panels touching interactive objects (doors, containers, switches) never collapse:
// those are never hidden and would be left floating.
internal sealed class CollapseDirector
{
    public const float WaveSeconds = 0.55f;

    private readonly ManualLogSource _log;
    private readonly StructureGraph _graph;
    private readonly LiveWall?[] _walls;
    private readonly double[] _regionArea;
    private readonly HashSet<int> _fallen = new();
    private readonly HashSet<int> _protected = new();
    private readonly HashSet<int> _checked = new();
    private readonly List<(float Time, int Element, int Wave, string Reason)> _pending = new();
    private readonly List<SceneIndex.Item> _items = new();
    private bool _dirty;

    public CollapseDirector(ManualLogSource log, StructureGraph graph, LiveWall?[] walls)
    {
        _log = log;
        _graph = graph;
        _walls = walls;
        _regionArea = new double[walls.Length];
        for (var index = 0; index < walls.Length; index++)
            _regionArea[index] = Math.Max(0.01, graph.Elements[index].Definition.RegionPolygon().Area);
    }

    public int Collapsed => _fallen.Count;

    public void MarkDirty() => _dirty = true;

    public bool Tick(Func<SceneIndex> scene, Action<LiveWall> collapse)
    {
        if (_dirty)
        {
            _dirty = false;
            Evaluate(scene);
        }
        if (_pending.Count == 0) return false;
        var now = Time.time;
        for (var index = _pending.Count - 1; index >= 0; index--)
        {
            var (time, element, wave, reason) = _pending[index];
            if (time > now) continue;
            _pending.RemoveAt(index);
            var wall = _walls[element];
            if (wall == null || wall.Status == WallStatus.Failed) continue;
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_COLLAPSE", ("wall", wall.Id), ("wave", wave), ("reason", reason), ("openArea", wall.State.OpenArea),
                ("status", wall.Status), ("frame", Time.frameCount)));
            collapse(wall);
        }
        return true;
    }

    private void Evaluate(Func<SceneIndex> scene)
    {
        var timer = Stopwatch.StartNew();
        List<CollapseStep> steps;
        // Protection is looked up lazily for elements about to fall; a newly protected element changes
        // the outcome, so evaluate again (bounded: each pass protects at least one more element).
        var passes = 0;
        while (true)
        {
            passes++;
            steps = _graph.Evaluate(Integrity, _fallen, CanFall);
            var changed = false;
            foreach (var step in steps)
            {
                if (!_checked.Add(step.Element)) continue;
                if (!Protected(step.Element, scene())) continue;
                _protected.Add(step.Element);
                changed = true;
            }
            if (!changed || passes >= 8) break;
        }
        if (steps.Count == 0) return;
        var now = Time.time;
        foreach (var step in steps)
        {
            if (_protected.Contains(step.Element) || _fallen.Contains(step.Element)) continue;
            _fallen.Add(step.Element);
            // A little stagger inside a wave so a row of panels does not drop in the same frame.
            var jitter = (step.Element % 5) * 0.06f;
            _pending.Add((now + step.Wave * WaveSeconds + jitter, step.Element, step.Wave, step.Reason));
        }
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_STRUCTURE_EVAL", ("steps", steps.Count), ("waves", MaxWave(steps) + 1), ("fallen", _fallen.Count),
            ("protected", _protected.Count), ("passes", passes), ("ms", timer.Elapsed.TotalMilliseconds)));
    }

    private static int MaxWave(List<CollapseStep> steps)
    {
        var max = 0;
        foreach (var step in steps) max = Math.Max(max, step.Wave);
        return max;
    }

    private double Integrity(int element)
    {
        var wall = _walls[element];
        if (wall == null || !wall.State.HasHoles) return 1;
        return Math.Max(0, 1 - wall.State.OpenArea / _regionArea[element]);
    }

    // Panels larger than this (mÂ²) never come down whole: hall walls and roofs of that size hang on
    // structure discovery does not see (trusses, columns); they still take holes.
    public const double MaxCollapseArea = 80;

    // Only loaded panels fall: a dormant one's state is rebuilt from its impacts when it loads, which would
    // drop the collapse. The director re-evaluates whenever a wall becomes ready.
    private bool CanFall(int element)
    {
        var wall = _walls[element];
        return wall != null && wall.Status == WallStatus.Ready && _regionArea[element] <= MaxCollapseArea && !_protected.Contains(element);
    }

    private bool Protected(int element, SceneIndex scene)
    {
        var wall = _walls[element];
        if (wall == null) return true;
        var (min, max) = wall.Box;
        var floor = Math.Abs(wall.Frame.Normal.Y) > 0.9;
        var box = new Bounds();
        box.SetMinMax(UnityMeshes.Vector(min) - Vector3.one * 0.4f, UnityMeshes.Vector(max) + Vector3.one * 0.4f + (floor ? Vector3.up * 2f : Vector3.zero));
        scene.Query(box, _items);
        foreach (var item in _items)
        {
            if (item.Target == null) continue;
            var interactive = item.Target.GetComponentInParent<InteractableObject>();
            if (interactive == null) continue;
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_COLLAPSE_PROTECTED", ("wall", wall.Id), ("object", interactive.name)));
            return true;
        }
        return false;
    }
}
