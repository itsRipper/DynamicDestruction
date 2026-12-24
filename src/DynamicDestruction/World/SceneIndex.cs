using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DynamicDestruction.World;

// Every renderer, solid collider and light of the raid in a uniform grid, so finding what touches a wall
// costs microseconds instead of three full scene scans per wall. Built by walking the loaded scenes a few
// milliseconds per frame from raid start (in one frame it cost 317 ms on Customs, 311k items). Bounds are
// taken when an object is visited; props do not move.
internal sealed class SceneIndex
{
    private const float Bucket = 6f;

    internal enum Kind
    {
        Renderer,
        Collider,
        Light,
    }

    internal readonly struct Item
    {
        public Item(GameObject target, Bounds bounds, Kind kind)
        {
            Target = target;
            Bounds = bounds;
            Kind = kind;
        }

        public GameObject Target { get; }
        public Bounds Bounds { get; }
        public Kind Kind { get; }
    }

    private readonly List<Item> _items = new();
    private readonly Dictionary<(int, int, int), List<int>> _buckets = new();
    // Objects over 40 m (whole-building shells, terrain): tested one by one, never bucketed.
    private readonly List<int> _large = new();
    private int[] _stamp = new int[0];
    private int _stampId;

    private readonly Stack<Transform> _pending = new();
    private readonly List<Renderer> _renderers = new();
    private readonly List<Collider> _colliders = new();
    private readonly List<Light> _lights = new();
    private readonly Action<Renderer>? _visit;

    public SceneIndex(Action<Renderer>? visit)
    {
        _visit = visit;
        var roots = new List<GameObject>();
        for (var i = 0; i < SceneManager.sceneCount; i++)
        {
            var scene = SceneManager.GetSceneAt(i);
            if (!scene.isLoaded) continue;
            scene.GetRootGameObjects(roots);
            foreach (var root in roots) _pending.Push(root.transform);
        }
    }

    public int Count => _items.Count;
    public bool Done => _pending.Count == 0;
    public double BuildMs { get; private set; }

    public bool Step(double budgetMs)
    {
        if (Done) return true;
        var timer = Stopwatch.StartNew();
        var visited = 0;
        while (_pending.Count > 0)
        {
            if ((++visited & 63) == 0 && timer.Elapsed.TotalMilliseconds > budgetMs) break;
            var node = _pending.Pop();
            // Inactive objects stay out, as with FindObjectsOfType.
            if (node == null || !node.gameObject.activeSelf) continue;
            for (var child = node.childCount - 1; child >= 0; child--) _pending.Push(node.GetChild(child));
            var target = node.gameObject;
            target.GetComponents(_renderers);
            foreach (var renderer in _renderers)
            {
                Add(target, renderer.bounds, Kind.Renderer);
                _visit?.Invoke(renderer);
            }
            if (_renderers.Count == 0 && SceneRenderers.Stripped && target.TryGetComponent<MeshFilter>(out var filter) &&
                SceneRenderers.TryGet(filter, out var kept))
                Add(target, kept.Bounds, Kind.Renderer);
            target.GetComponents(_colliders);
            foreach (var collider in _colliders)
                if (!collider.isTrigger) Add(target, collider.bounds, Kind.Collider);
            target.GetComponents(_lights);
            foreach (var light in _lights) Add(target, new Bounds(node.position, Vector3.zero), Kind.Light);
        }
        BuildMs += timer.Elapsed.TotalMilliseconds;
        if (!Done) return false;
        _stamp = new int[_items.Count];
        return true;
    }

    public void Query(Bounds box, List<Item> result)
    {
        result.Clear();
        _stampId++;
        foreach (var id in _large)
        {
            var item = _items[id];
            if (item.Target != null && box.Intersects(item.Bounds)) result.Add(item);
        }
        var (i0, j0, k0) = Cell(box.min);
        var (i1, j1, k1) = Cell(box.max);
        for (var i = i0; i <= i1; i++)
            for (var j = j0; j <= j1; j++)
                for (var k = k0; k <= k1; k++)
                {
                    if (!_buckets.TryGetValue((i, j, k), out var list)) continue;
                    foreach (var id in list)
                    {
                        if (_stamp[id] == _stampId) continue;
                        _stamp[id] = _stampId;
                        var item = _items[id];
                        if (item.Target == null) continue;
                        if (item.Kind == Kind.Light ? box.Contains(item.Bounds.center) : box.Intersects(item.Bounds)) result.Add(item);
                    }
                }
    }

    private void Add(GameObject target, Bounds bounds, Kind kind)
    {
        // Huge objects (terrain, whole-building shells) would be filed in thousands of buckets: they go in
        // a plain list (walls search them for their meshes; AttachedPropSet rejects anything over 8 m).
        // The sky dome and similar (over 2 km) are never anything's wall.
        if (bounds.size.x > 2000f || bounds.size.y > 2000f || bounds.size.z > 2000f) return;
        var id = _items.Count;
        _items.Add(new Item(target, bounds, kind));
        if (bounds.size.x > 40f || bounds.size.y > 40f || bounds.size.z > 40f)
        {
            _large.Add(id);
            return;
        }
        var (i0, j0, k0) = Cell(bounds.min);
        var (i1, j1, k1) = Cell(bounds.max);
        for (var i = i0; i <= i1; i++)
            for (var j = j0; j <= j1; j++)
                for (var k = k0; k <= k1; k++)
                {
                    if (!_buckets.TryGetValue((i, j, k), out var bucket)) _buckets[(i, j, k)] = bucket = new List<int>(8);
                    bucket.Add(id);
                }
    }

    private static (int, int, int) Cell(Vector3 p) =>
        (Mathf.FloorToInt(p.x / Bucket), Mathf.FloorToInt(p.y / Bucket), Mathf.FloorToInt(p.z / Bucket));
}
