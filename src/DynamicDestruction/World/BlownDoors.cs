using System;
using System.Collections.Generic;
using EFT.Interactive;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DynamicDestruction.World;

// A blast lifts a door leaf off its hinges whole, with its grille, handles and glass. The Door object
// keeps running; only its children are deactivated (Perfect Culling owns Renderer.enabled) and restored at raid end.
internal sealed class BlownDoors
{
    private readonly List<GameObject> _hidden = new();
    private readonly List<GameObject> _leaves = new();
    private readonly List<Rigidbody> _moving = new();
    private readonly HashSet<Door> _gone = new();
    private readonly HashSet<Renderer> _lowerLods = new();
    private readonly List<(MeshFilter Filter, Mesh Original)> _emptied = new();
    private readonly List<Collider> _disabled = new();
    private Mesh? _empty;
    private readonly Il2CppReferenceArray<Collider> _overlaps = new(48);

    public bool Blow(Door door, Vector3 blast, double strength)
    {
        if (door == null || !_gone.Add(door)) return false;
        var root = door.transform;
        var leaf = new GameObject("DD_DoorLeaf") { layer = DebrisPool.Layer };
        leaf.transform.SetPositionAndRotation(root.position, root.rotation);
        _lowerLods.Clear();
        foreach (var group in root.GetComponentsInChildren<LODGroup>(false))
        {
            var lods = group.GetLODs();
            for (var level = 1; level < lods.Length; level++)
                foreach (var renderer in lods[level].renderers)
                    if (renderer != null) _lowerLods.Add(renderer);
        }
        var bounds = new Bounds();
        var any = false;
        // A headless host has no renderers (SceneRenderers); its leaf is only the body that clears the doorway.
        foreach (var filter in root.GetComponentsInChildren<MeshFilter>(false))
        {
            if (filter.sharedMesh == null) continue;
            var renderer = filter.GetComponent<MeshRenderer>();
            if (renderer == null ? !SceneRenderers.WasKept(filter) : _lowerLods.Contains(renderer)) continue;
            var copy = new GameObject(filter.name) { layer = DebrisPool.Layer };
            copy.transform.SetParent(leaf.transform, false);
            copy.transform.SetPositionAndRotation(filter.transform.position, filter.transform.rotation);
            copy.transform.localScale = filter.transform.lossyScale;
            copy.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
            if (renderer != null)
            {
                var shown = copy.AddComponent<MeshRenderer>();
                shown.sharedMaterials = renderer.sharedMaterials;
                shown.shadowCastingMode = renderer.shadowCastingMode;
                shown.receiveShadows = renderer.receiveShadows;
            }
            var local = filter.sharedMesh.bounds;
            for (var corner = 0; corner < 8; corner++)
            {
                var point = local.center + Vector3.Scale(local.extents,
                    new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1));
                var inLeaf = leaf.transform.InverseTransformPoint(copy.transform.TransformPoint(point));
                if (!any) bounds = new Bounds(inLeaf, Vector3.zero);
                else bounds.Encapsulate(inLeaf);
                any = true;
            }
        }
        if (!any)
        {
            Object.Destroy(leaf);
            return false;
        }
        var box = leaf.AddComponent<BoxCollider>();
        box.center = bounds.center;
        // A leaf is a few centimetres thick: keep the box from being thinner than PhysX resolves.
        box.size = Vector3.Max(bounds.size, Vector3.one * 0.04f);
        // The leaf starts inside its frame and the wall around it and would jam there: only what lies
        // below it (the floor) still holds it.
        var bottom = leaf.transform.TransformPoint(bounds.center).y - bounds.extents.y;
        var count = Physics.OverlapBoxNonAlloc(leaf.transform.TransformPoint(bounds.center), box.size * 0.5f + Vector3.one * 0.03f, _overlaps,
            leaf.transform.rotation, ~0, QueryTriggerInteraction.Ignore);
        for (var i = 0; i < count; i++)
            if (_overlaps[i] != box && _overlaps[i].bounds.max.y > bottom + 0.06f) Physics.IgnoreCollision(box, _overlaps[i], true);
        for (var index = 0; index < root.childCount; index++)
        {
            var child = root.GetChild(index).gameObject;
            if (!child.activeSelf) continue;
            child.SetActive(false);
            _hidden.Add(child);
        }
        // The Door object itself must keep running, and Perfect Culling owns its renderers' enabled
        // state, so a leaf mesh on the root would stay visible. Draw nothing there instead.
        foreach (var filter in root.GetComponents<MeshFilter>())
        {
            if (filter.sharedMesh == null) continue;
            _emptied.Add((filter, filter.sharedMesh));
            filter.sharedMesh = _empty ??= new Mesh { name = "DD_DoorGone" };
        }
        foreach (var collider in root.GetComponents<Collider>())
        {
            if (!collider.enabled) continue;
            collider.enabled = false;
            _disabled.Add(collider);
        }
        var body = leaf.AddComponent<Rigidbody>();
        body.mass = Mathf.Clamp(bounds.size.x * bounds.size.y * bounds.size.z * 450f, 12f, 45f);
        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        var centre = leaf.transform.TransformPoint(bounds.center);
        var away = centre - blast;
        away.y = Mathf.Max(away.y, 0.15f * away.magnitude);
        // Strength 0: cut free, it tips out of the frame instead of flying.
        var speed = strength <= 0 ? 1.2f : Mathf.Clamp(2.5f + 1.5f * (float)strength, 3f, 9f);
        body.velocity = away.normalized * speed;
        var spin = UnityEngine.Random.onUnitSphere * (1.5f + (float)strength);
        body.angularVelocity = spin;
        // EFT steps physics only for registered bodies (DebrisPool.Chunk.Simulate): unregistered, the
        // leaf never moved out of its frame. EFT's own BrokenDoor.Breach registers the same way.
        PhysicsExtensions.UpdateController.SupportRigidbody(body, 1f, null);
        _leaves.Add(leaf);
        _moving.Add(body);
        return true;
    }

    public void Tick()
    {
        for (var index = _moving.Count - 1; index >= 0; index--)
        {
            var body = _moving[index];
            if (body != null && !body.IsSleeping()) continue;
            if (body != null) PhysicsExtensions.UpdateController.UnsupportRigidbody(body);
            _moving.RemoveAt(index);
        }
    }

    public void Restore()
    {
        foreach (var leaf in _leaves)
            if (leaf != null) Object.Destroy(leaf);
        _leaves.Clear();
        _moving.Clear();
        foreach (var child in _hidden)
        {
            try { if (child != null) child.SetActive(true); }
            catch (Exception) { /* scene already unloaded */ }
        }
        _hidden.Clear();
        foreach (var (filter, original) in _emptied)
            if (filter != null) filter.sharedMesh = original;
        _emptied.Clear();
        foreach (var collider in _disabled)
            if (collider != null) collider.enabled = true;
        _disabled.Clear();
        _gone.Clear();
        if (_empty != null) Object.Destroy(_empty);
        _empty = null;
    }
}
