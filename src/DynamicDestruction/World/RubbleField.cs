using System;
using System.Collections.Generic;
using BepInEx.Logging;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DynamicDestruction.World;

// Rubble left under an opening: copies of the map's own rubble meshes (broken bricks, concrete
// debris, planks, dirt) matching the wall's material, settled on the floor below the hole a moment
// after the blast. Renderers only: no colliders, no game scripts, nothing for AI or ballistics.
internal sealed class RubbleField
{
    private enum Kind { Pile, Piece, Dust }

    // Rubble meshes found by name across all maps; "=" marks an exact
    // name. Generic words like "debris" or "broken" also match glass, doors and whole ruins.
    private static readonly (string Material, Kind Kind, string Name, float MaxSize)[] Patterns =
    {
        ("brick", Kind.Pile, "Bricks_Rubble", 3.5f), ("brick", Kind.Piece, "Brick_broken_0", 0.4f),
        ("brick", Kind.Piece, "Brick_broken_set", 1.0f), ("brick", Kind.Piece, "bricks_disassembled", 1.7f),
        ("brick", Kind.Piece, "porebrick", 1.3f), ("brick", Kind.Dust, "Ground_decal_2_debris", 2.5f), ("brick", Kind.Dust, "Sand_decal", 4f),
        ("plaster", Kind.Pile, "plaster_debris_group_", 2.5f), ("plaster", Kind.Piece, "plaster_debris_0", 1.0f),
        ("plaster", Kind.Piece, "Brick_broken_0", 0.4f), ("plaster", Kind.Dust, "Ground_decal_2_debris", 2.5f),
        ("plaster", Kind.Dust, "Dust_decal_", 3.5f),
        ("concrete", Kind.Pile, "debris_concrete_0", 3.0f), ("concrete", Kind.Pile, "debris_rubble_pile_01", 5f),
        ("concrete", Kind.Piece, "New_fragment_concrete_", 1.5f), ("concrete", Kind.Piece, "fragment_concrete_", 2.0f),
        ("concrete", Kind.Piece, "Concrete_Plate_Chunk_", 3.1f), ("concrete", Kind.Piece, "=debris_1", 0.4f),
        ("concrete", Kind.Piece, "=debris_2", 0.4f), ("concrete", Kind.Piece, "=debris_3", 0.4f), ("concrete", Kind.Piece, "=debris_4", 0.4f),
        ("concrete", Kind.Piece, "=debris_5", 0.4f), ("concrete", Kind.Piece, "=debris_6", 0.4f), ("concrete", Kind.Piece, "=debris_7", 0.4f),
        ("concrete", Kind.Piece, "=debris_8", 0.4f), ("concrete", Kind.Dust, "Sand_decal", 4f), ("concrete", Kind.Dust, "Dust_decal_", 3.5f),
        ("concrete", Kind.Dust, "decal_dirt", 3f),
        ("wood", Kind.Piece, "Wooden_plank_broken_", 3.5f), ("wood", Kind.Piece, "wood_fence_01_broken_", 3.5f),
        ("wood", Kind.Piece, "=plank", 1.0f), ("wood", Kind.Pile, "garbage_wood", 3.3f), ("wood", Kind.Pile, "Firewood_pile_", 3.0f),
        ("wood", Kind.Dust, "Ground_decal_2_debris", 2.5f),
        ("metal", Kind.Pile, "Heap_scrap_08", 3.8f), ("metal", Kind.Pile, "heap_scrap_07", 2.2f), ("metal", Kind.Pile, "Heap_scrap_small", 2.2f),
        ("metal", Kind.Pile, "garbage_metal_mix_wall", 3.6f), ("metal", Kind.Piece, "scrap_d_", 1.7f), ("metal", Kind.Dust, "decal_dirt", 3f),
    };
    private const int MaxSpawned = 160;
    // Walkable geometry: HighPolyCollider, LowPolyCollider and terrain.
    private const int GroundMask = (1 << 12) | (1 << 18) | (1 << 11);

    private readonly ManualLogSource _log;
    private readonly Dictionary<(string, Kind), List<(Transform Template, float Scale)>> _library = new();
    private readonly HashSet<(Transform, (string, Kind))> _seen = new();
    private readonly List<(float At, string Material, Kind Kind, Vector3 Point, float Size, int Seed)> _pending = new();
    private readonly Queue<GameObject> _spawned = new();
    private readonly Il2CppStructArray<RaycastHit> _hits = new(8);
    private int _placed, _noTemplate, _noGround, _noCopy, _detailed;

    public RubbleField(ManualLogSource log) => _log = log;

    public void Drop(LiveWall wall, IReadOnlyList<ConvexPolygon2> removed, Vector3 blast, bool collapse)
    {
        if (removed.Count == 0) return;
        var material = wall.Definition.Material switch
        {
            "metal_thick" or "metal_thin" => "metal",
            null => "concrete",
            var known => known
        };
        var frame = wall.Frame;
        var thickness = wall.Definition.Thickness;
        var area = 0.0;
        foreach (var outline in removed) area += outline.Area;
        var volume = area * Math.Max(0.05, thickness);
        var floor = AttachedProps.IsFloor(wall.Definition);
        var blastInFront = frame.Depth(UnityMeshes.Vec(blast)) < thickness * 0.5;
        var random = new System.Random(wall.NextImpact * 7919 ^ wall.Id.GetHashCode());
        var now = Time.time;
        var pieces = Mathf.Clamp((int)(volume / 0.02), 2, collapse ? 24 : 12);
        var piles = Mathf.Clamp((int)(area / 0.7), area > 0.25 ? 1 : 0, collapse ? 6 : 3);
        var dust = Mathf.Clamp(removed.Count / 3, 1, 3);
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_RUBBLE_DROP", ("wall", wall.Id), ("material", material), ("floor", floor), ("area", area),
            ("pieces", pieces), ("piles", piles), ("dust", dust), ("collapse", collapse)));
        for (var n = 0; n < pieces + piles + dust; n++)
        {
            var kind = n < piles ? Kind.Pile : n < piles + dust ? Kind.Dust : Kind.Piece;
            var outline = removed[random.Next(removed.Count)];
            var (min, max) = outline.Bounds();
            Vector3 start;
            if (floor)
            {
                // Through a floor: it falls below the slab, under the hole. A point of the outline's
                // box outside the hole put heaps on the floor around the rim, hanging over the hole.
                var point = new Point2(min.U + random.NextDouble() * (max.U - min.U), min.V + random.NextDouble() * (max.V - min.V));
                for (var attempt = 0; attempt < 8 && !outline.Contains(point); attempt++)
                    point = new Point2(min.U + random.NextDouble() * (max.U - min.U), min.V + random.NextDouble() * (max.V - min.V));
                if (!outline.Contains(point)) point = WallState.Centre(outline);
                // Place() looks down from 0.3 m above the start: start that far under the slab.
                var below = frame.Normal.Y > 0 ? -0.35 : thickness + 0.35;
                start = UnityMeshes.Vector(frame.World(point, below));
            }
            else
            {
                // Most lands on the far side of the blast, spread out from the foot of the wall.
                var away = (random.NextDouble() < 0.7) == blastInFront;
                var spread = 0.1 + random.NextDouble() * (kind == Kind.Piece ? 1.2 : 0.6);
                var depth = away ? thickness + spread : -spread;
                var point = new Point2(min.U + random.NextDouble() * (max.U - min.U), min.V + 0.2);
                start = UnityMeshes.Vector(frame.World(point, depth));
            }
            // World size in metres: low crumb heaps and hand-sized pieces, never wall-sized lumps.
            var size = (float)(kind == Kind.Pile ? Math.Min(0.7, 0.35 + Math.Sqrt(area) * 0.25) : kind == Kind.Dust ? 0.6 + random.NextDouble() * 0.5 : 0.06 + random.NextDouble() * 0.12);
            _pending.Add((now + 0.45f + (float)random.NextDouble() * 0.5f, material, kind, start, size, random.Next()));
        }
    }

    public void Tick()
    {
        if (_pending.Count == 0) return;
        var now = Time.time;
        var placed = 0;
        for (var i = _pending.Count - 1; i >= 0 && placed < 4; i--)
        {
            var item = _pending[i];
            if (item.At > now) continue;
            _pending.RemoveAt(i);
            if (Place(item.Material, item.Kind, item.Point, item.Size, item.Seed)) placed++;
        }
        if (_pending.Count > 0) return;
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_RUBBLE", ("placed", _placed), ("noTemplate", _noTemplate), ("noGround", _noGround), ("noCopy", _noCopy),
            ("live", _spawned.Count)));
        _placed = _noTemplate = _noGround = _noCopy = _detailed = 0;
    }

    // After a rebuild: copies whose floor was just cut away drop to the next surface below.
    public void Resettle(Bounds box)
    {
        foreach (var copy in _spawned)
        {
            if (copy == null) continue;
            var position = copy.transform.position;
            if (!box.Contains(position) || Physics.Raycast(position + Vector3.up * 0.1f, Vector3.down, 0.25f, GroundMask, QueryTriggerInteraction.Ignore))
                continue;
            if (Physics.Raycast(position, Vector3.down, out var hit, 8f, GroundMask, QueryTriggerInteraction.Ignore) && hit.normal.y >= 0.6f)
                copy.transform.position = hit.point + hit.normal * 0.005f;
            else
                copy.SetActive(false);
        }
    }

    public void Clear()
    {
        _pending.Clear();
        while (_spawned.Count > 0)
        {
            var go = _spawned.Dequeue();
            if (go != null) Object.Destroy(go);
        }
    }

    private bool Place(string material, Kind kind, Vector3 start, float size, int seed)
    {
        var templates = Templates(material, kind);
        if (templates == null)
        {
            _noTemplate++;
            Detail("noTemplate", material, kind, start, null);
            return false;
        }
        var count = Physics.RaycastNonAlloc(start + Vector3.up * 0.3f, Vector3.down, _hits, 8f, GroundMask, QueryTriggerInteraction.Ignore);
        var best = -1;
        // The floor itself, not a table, lamp or box standing on it.
        for (var i = 0; i < count; i++)
            if (!Small(_hits[i].collider) && (best < 0 || _hits[i].distance < _hits[best].distance)) best = i;
        if (best < 0 || _hits[best].normal.y < 0.6f)
        {
            _noGround++;
            Detail(best < 0 ? "noHit" : "steep", material, kind, start, best < 0 ? (RaycastHit?)null : _hits[best]);
            return false;
        }
        var random = new System.Random(seed);
        var (template, scale) = templates[random.Next(templates.Count)];
        var copy = Copy(template);
        if (copy == null)
        {
            _noCopy++;
            Detail("noCopy:" + template.name, material, kind, start, _hits[best]);
            return false;
        }
        var up = _hits[best].normal;
        var yaw = Quaternion.AngleAxis((float)random.NextDouble() * 360, up);
        copy.transform.SetPositionAndRotation(_hits[best].point + up * 0.005f, yaw * Quaternion.FromToRotation(Vector3.up, up));
        // Never larger than the template itself; heaps are flattened so nothing stands up out of the floor.
        var factor = Mathf.Clamp(size * scale, 0.05f, 1f);
        copy.transform.localScale = new Vector3(factor, kind == Kind.Pile ? factor * 0.5f : factor, factor);
        _spawned.Enqueue(copy);
        if (_placed++ == 0) Placed(copy, template, _hits[best]);
        while (_spawned.Count > MaxSpawned)
        {
            var oldest = _spawned.Dequeue();
            if (oldest != null) Object.Destroy(oldest);
        }
        return true;
    }

    private static bool Small(Collider collider)
    {
        var size = collider.bounds.size;
        return Mathf.Max(size.x, size.z) < 2f;
    }

    // First failures of a batch, enough to tell a missing floor from a missing template or copy.
    private void Detail(string reason, string material, Kind kind, Vector3 start, RaycastHit? hit)
    {
        if (_detailed++ >= 3) return;
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_RUBBLE_FAIL", ("reason", reason), ("material", material), ("kind", kind), ("start", start),
            ("hit", hit?.collider != null ? hit.Value.collider.name + "@" + hit.Value.collider.gameObject.layer : "none"),
            ("normal", hit?.normal ?? Vector3.zero), ("distance", hit?.distance ?? -1f)));
    }

    // First success of a batch: is the copy where it should be and drawn at all?
    private void Placed(GameObject copy, Transform template, RaycastHit hit)
    {
        var renderer = copy.GetComponentInChildren<MeshRenderer>();
        var camera = Camera.main;
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_RUBBLE_PLACED", ("template", template.name), ("at", copy.transform.position), ("scale", copy.transform.localScale.x),
            ("ground", hit.collider.name), ("layer", copy.layer), ("bounds", renderer != null ? renderer.bounds.size : Vector3.zero),
            ("enabled", renderer != null && renderer.enabled), ("material", renderer != null && renderer.sharedMaterial != null ? renderer.sharedMaterial.name : "none"),
            ("cameraSees", camera != null && (camera.cullingMask & (1 << copy.layer)) != 0),
            ("cameraDistance", camera != null ? Vector3.Distance(camera.transform.position, copy.transform.position) : -1f)));
    }

    // Renderer-only copy of a scene object: the main LOD and its shadow caster.
    private GameObject? Copy(Transform template)
    {
        if (template == null) return null;
        // The map's own layer: cameras and culling treat the copy like the prop it came from.
        var root = new GameObject("DD_Rubble") { layer = template.gameObject.layer };
        // Relative to the template's heading only: its parts keep the tilt they lie on the map's ground
        // with. Decal and debris roots are often turned 90 degrees and stood upright when copied as is.
        var inverse = Matrix4x4.TRS(template.position, Quaternion.Euler(0, template.eulerAngles.y, 0), template.lossyScale).inverse;
        var any = false;
        foreach (var part in template.GetComponentsInChildren<Renderer>(true))
        {
            // A statically batched part draws the whole combined batch mesh.
            if (part is not MeshRenderer renderer || !Main(renderer.name) || renderer.isPartOfStaticBatch) continue;
            var filter = renderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null) continue;
            var go = new GameObject(renderer.name) { layer = renderer.gameObject.layer };
            go.transform.SetParent(root.transform, false);
            var local = inverse * renderer.transform.localToWorldMatrix;
            go.transform.localPosition = local.GetColumn(3);
            go.transform.localRotation = local.rotation;
            go.transform.localScale = local.lossyScale;
            go.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            var copy = go.AddComponent<MeshRenderer>();
            copy.sharedMaterials = renderer.sharedMaterials;
            copy.shadowCastingMode = renderer.shadowCastingMode;
            copy.receiveShadows = renderer.receiveShadows;
            any = true;
        }
        if (any) return root;
        Object.Destroy(root);
        return null;
    }

    private static bool Main(string name) =>
        name.IndexOf("_LOD1", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf("_LOD2", StringComparison.OrdinalIgnoreCase) < 0 &&
        name.IndexOf("_LOD3", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf("COLLIDER", StringComparison.OrdinalIgnoreCase) < 0 &&
        name.IndexOf("BALLISTIC", StringComparison.OrdinalIgnoreCase) < 0;

    private List<(Transform, float)>? Templates(string material, Kind kind)
    {
        if (_library.TryGetValue((material, kind), out var own)) return own;
        if (kind != Kind.Piece && _library.TryGetValue((material, Kind.Piece), out var pieces)) return pieces;
        return _library.TryGetValue(("concrete", kind), out var fallback) ? fallback : null;
    }

    public void Consider(Renderer part)
    {
        if (part is not MeshRenderer renderer) return;
        var name = renderer.name;
        if (!Main(name) || name.IndexOf("SHADOW", StringComparison.OrdinalIgnoreCase) >= 0 || renderer.isPartOfStaticBatch) return;
        foreach (var (material, kind, pattern, maxSize) in Patterns)
        {
            if (pattern[0] == '=' ? !name.Equals(pattern.Substring(1), StringComparison.OrdinalIgnoreCase)
                : name.IndexOf(pattern, StringComparison.OrdinalIgnoreCase) < 0) continue;
            var extent = renderer.bounds.size;
            var size = Mathf.Max(extent.x, Mathf.Max(extent.y, extent.z));
            if (size < 0.03f || size > maxSize) continue;
            // Decals and heaps hung on a wall in the map stood upright when copied onto the floor.
            if (kind != Kind.Piece && extent.y > 0.5f * Mathf.Max(extent.x, extent.z)) continue;
            var key = (material, kind);
            if (!_library.TryGetValue(key, out var list)) _library[key] = list = new List<(Transform, float)>();
            if (list.Count >= 6) continue;
            // The object with the LODGroup is the whole prop, unless the match is only a detail of it: Shoreline's
            // billboard has a dirt decal at its foot, and copying the group put billboards under fence holes.
            var group = renderer.GetComponentInParent<LODGroup>();
            var template = group != null && Vector3.Distance(group.transform.position, renderer.transform.position) < 2 &&
                !HasLarger(group.transform, size * 1.5f) ? group.transform : renderer.transform;
            if (_seen.Add((template, key))) list.Add((template, 1f / size));
        }
    }

    private static bool HasLarger(Transform prop, float size)
    {
        foreach (var part in prop.GetComponentsInChildren<Renderer>(true))
        {
            if (!Main(part.name)) continue;
            var extent = part.bounds.size;
            if (Mathf.Max(extent.x, Mathf.Max(extent.y, extent.z)) > size) return true;
        }
        return false;
    }

    public void LogLibrary()
    {
        var summary = new System.Text.StringBuilder();
        foreach (var pair in _library) summary.Append(pair.Key.Item1).Append('/').Append(pair.Key.Item2).Append('=').Append(pair.Value.Count).Append(' ');
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_RUBBLE_LIBRARY", ("sets", summary.ToString().Trim())));
    }
}
