using System;
using System.Collections.Generic;
using System.Diagnostics;
using DynamicDestruction.Pure.Geometry;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DynamicDestruction.World;

// Every renderer, solid collider and light of the raid in a uniform grid, so finding what touches a wall
// costs microseconds instead of three full scene scans per wall. Built by walking the loaded scenes a few
// milliseconds per frame from raid start (in one frame it cost 317 ms on Customs, 311k items). Bounds are
// taken when an object is visited; props do not move.
internal sealed class SceneIndex
{
    private const double Bucket = 6;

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
            (Min, Max) = InteropBox.Of(bounds);
            Kind = kind;
            Owner = -1;
        }

        public Item(GameObject target, in Entry entry)
        {
            Target = target;
            Min = entry.Min;
            Max = entry.Max;
            Kind = entry.Kind;
            Owner = entry.Owner;
        }

        public GameObject Target { get; }
        public Vec3 Min { get; }
        public Vec3 Max { get; }
        public Kind Kind { get; }
        // The first item of the same object: its key without asking Unity for one.
        public int Owner { get; }
    }

    // Holds the id only: half a million wrapped objects kept for the raid slow down every garbage collection.
    internal readonly struct Entry
    {
        public Entry(EntityId target, Bounds bounds, Kind kind, int owner)
        {
            Target = target;
            (Min, Max) = InteropBox.Of(bounds);
            Kind = kind;
            Owner = owner;
        }

        public EntityId Target { get; }
        public Vec3 Min { get; }
        public Vec3 Max { get; }
        public Kind Kind { get; }
        public int Owner { get; }

        public bool Touches(Vec3 min, Vec3 max) =>
            Min.X <= max.X && Max.X >= min.X && Min.Y <= max.Y && Max.Y >= min.Y && Min.Z <= max.Z && Max.Z >= min.Z;
    }

    private readonly List<Entry> _items = new();
    private readonly Dictionary<(int, int, int), List<int>> _buckets = new();
    // Objects over 40 m (whole-building shells, terrain): tested one by one, never bucketed.
    private readonly List<int> _large = new();
    private int[] _stamp = new int[0];
    private int _stampId;
    private int _owner;

    private readonly Stack<Transform> _pending = new();
    private readonly Action<Renderer>? _visit;

    public SceneIndex(Action<Renderer>? visit)
    {
        _visit = visit;
        for (var i = 0; i < SceneManager.sceneCount; i++)
        {
            var scene = SceneManager.GetSceneAt(i);
            if (!scene.isLoaded) continue;
            foreach (var root in scene.GetRootGameObjects()) _pending.Push(root.transform);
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
            if ((++visited & 15) == 0 && timer.Elapsed.TotalMilliseconds > budgetMs) break;
            var node = _pending.Pop();
            // Inactive objects stay out, as with FindObjectsOfType.
            if (node == null || !node.gameObject.activeSelf) continue;
            for (var child = node.childCount - 1; child >= 0; child--) _pending.Push(node.GetChild(child));
            var target = node.gameObject;
            var id = target.GetEntityId();
            _owner = _items.Count;
            var renderers = target.GetComponents<Renderer>();
            foreach (var renderer in renderers)
            {
                Add(id, renderer.bounds, Kind.Renderer);
                _visit?.Invoke(renderer);
            }
            if (renderers.Length == 0 && SceneRenderers.Stripped && target.GetComponent<MeshFilter>() is { } filter && filter != null &&
                SceneRenderers.TryGet(filter, out var kept))
                Add(id, kept.Bounds, Kind.Renderer);
            foreach (var collider in target.GetComponents<Collider>())
                if (!collider.isTrigger) Add(id, collider.bounds, Kind.Collider);
            foreach (var light in target.GetComponents<Light>()) Add(id, new Bounds { m_Center = node.position }, Kind.Light);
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
        var (min, max) = InteropBox.Of(box);
        foreach (var id in _large)
        {
            Take(id);
        }
        var (i0, j0, k0) = Cell(min);
        var (i1, j1, k1) = Cell(max);
        for (var i = i0; i <= i1; i++)
            for (var j = j0; j <= j1; j++)
                for (var k = k0; k <= k1; k++)
                {
                    if (!_buckets.TryGetValue((i, j, k), out var list)) continue;
                    foreach (var id in list)
                    {
                        if (_stamp[id] == _stampId) continue;
                        _stamp[id] = _stampId;
                        Take(id);
                    }
                }

        void Take(int id)
        {
            var entry = _items[id];
            if (entry.Touches(min, max) && Resources.EntityIdToObject(entry.Target) as GameObject is { } target && target != null)
                result.Add(new Item(target, entry));
        }
    }

    private void Add(EntityId target, Bounds bounds, Kind kind)
    {
        // Huge objects (terrain, whole-building shells) would be filed in thousands of buckets: they go in
        // a plain list (walls search them for their meshes; AttachedPropSet rejects anything over 8 m).
        // The sky dome and similar (over 2 km) are never anything's wall.
        var item = new Entry(target, bounds, kind, _owner);
        var size = item.Max - item.Min;
        if (size.X > 2000 || size.Y > 2000 || size.Z > 2000) return;
        var id = _items.Count;
        _items.Add(item);
        if (size.X > 40 || size.Y > 40 || size.Z > 40)
        {
            _large.Add(id);
            return;
        }
        var (i0, j0, k0) = Cell(item.Min);
        var (i1, j1, k1) = Cell(item.Max);
        for (var i = i0; i <= i1; i++)
            for (var j = j0; j <= j1; j++)
                for (var k = k0; k <= k1; k++)
                {
                    if (!_buckets.TryGetValue((i, j, k), out var bucket)) _buckets[(i, j, k)] = bucket = new List<int>(8);
                    bucket.Add(id);
                }
    }

    private static (int, int, int) Cell(Vec3 p) =>
        ((int)Math.Floor(p.X / Bucket), (int)Math.Floor(p.Y / Bucket), (int)Math.Floor(p.Z / Bucket));
}
