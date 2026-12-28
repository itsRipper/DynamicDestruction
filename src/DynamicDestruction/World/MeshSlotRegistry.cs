using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx.Logging;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure;
using DynamicDestruction.Pure.Discovery;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using EFT.Ballistics;
using UnityEngine;

namespace DynamicDestruction.World;

// The scene's meshes that walls are made of. A slot is shared by every wall whose shells include it, so
// one swapped mesh carries the openings of all of them.
internal sealed class MeshSlotRegistry
{
    private readonly ManualLogSource _log;
    private readonly SurfaceRules _rules;
    private readonly Dictionary<Component, MeshSlot> _byComponent = new();
    // Slots by mesh, shell and owner position (two instances of one mesh under one parent are two slots).
    private readonly Dictionary<(Mesh, Transform, Matrix4x4), MeshSlot> _slots = new();
    private readonly Dictionary<Mesh, UnityMeshes.Fingerprint> _fingerprints = new();
    private readonly Dictionary<string, Transform> _shellsByKey = new();
    private readonly Dictionary<Transform, string> _shellKeys = new();

    public MeshSlotRegistry(ManualLogSource log, SurfaceRules rules)
    {
        _log = log;
        _rules = rules;
    }

    public int Count => _slots.Count;
    public IEnumerable<MeshSlot> All => _slots.Values;

    public bool TryGet(Component component, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out MeshSlot slot) => _byComponent.TryGetValue(component, out slot);

    // A primitive collider is replaced by a mesh collider once cut; hits on the replacement find the same slot.
    public void Link(Component replacement, MeshSlot slot) => _byComponent[replacement] = slot;

    public Transform? Shell(string key) => _shellsByKey.TryGetValue(key, out var shell) ? shell : null;

    public bool Resolve(LiveWall wall, Func<string, Transform?> findShell)
    {
        for (var shellIndex = 0; shellIndex < wall.Definition.Shells.Count; shellIndex++)
        {
            var address = wall.Definition.Shells[shellIndex].Path;
            var shell = findShell(address);
            if (shell == null)
            {
                _log.LogWarning(TraceLine.Format("DD_WALL_MISMATCH", ("wall", wall.Id), ("reason", "shell-missing"), ("path", address)));
                return false;
            }
            wall.Shells.Add(shell);
            wall.PropShells.Add(shell);
            if (!_shellKeys.ContainsKey(shell))
            {
                _shellKeys[shell] = address;
                _shellsByKey[address] = shell;
            }
        }
        return wall.Shells.Count > 0;
    }

    // Main thread, before a discovered wall loads: every mesh renderer and static mesh collider whose bounds
    // meet the slab and the band around it (WallFit), wherever it sits in the hierarchy: the visible wall is
    // often not under the collider's parent. The fit on the worker keeps only those with faces in the slab.
    // Doors, physics objects and our debris are never wall.
    public void AddCandidates(LiveWall wall, SceneIndex scene, EFT.Interactive.Door? door = null) =>
        SpreadWork.Finish(Candidates(wall, scene, door));

    // One object per step.
    public IEnumerator Candidates(LiveWall wall, SceneIndex scene, EFT.Interactive.Door? door = null)
    {
        wall.CandidatesAdded = true;
        var floor = Math.Abs(wall.Frame.Normal.Y) >= 0.7;
        var band = WallFit.NearBand + (floor ? WallFit.FloorFarBand : WallFit.WallFarBand);
        var definition = wall.Definition;
        var (min, max) = definition.RegionPolygon().Bounds();
        var box = new Bounds(UnityMeshes.Vector(wall.Frame.World(min, -band)), Vector3.zero);
        foreach (var depth in new[] { -band, definition.Thickness + band })
            foreach (var corner in new[] { min, max, new Point2(min.U, max.V), new Point2(max.U, min.V) })
                box.Encapsulate(UnityMeshes.Vector(wall.Frame.World(corner, depth)));
        var items = new List<SceneIndex.Item>();
        if (door == null) scene.Query(box, items);
        else
        {
            // Doors can swing after scene indexing. Sample just this leaf's current hierarchy.
            foreach (var filter in door.GetComponentsInChildren<MeshFilter>())
                if (filter.GetComponent<MeshRenderer>() is { } renderer && renderer != null)
                    items.Add(new SceneIndex.Item(filter.gameObject, renderer.bounds, SceneIndex.Kind.Renderer));
                else if (SceneRenderers.WasKept(filter) && filter.sharedMesh != null)
                    items.Add(new SceneIndex.Item(filter.gameObject, SceneRenderers.CurrentBounds(filter), SceneIndex.Kind.Renderer));
            foreach (var shape in door.GetComponentsInChildren<Collider>())
                if (SurfaceRules.DoorOwner(shape) == door)
                    items.Add(new SceneIndex.Item(shape.gameObject, shape.bounds, SceneIndex.Kind.Collider));
        }
        var vehicles = _rules.Vehicles;
        var seen = new HashSet<Component>();
        foreach (var item in items)
        {
            yield return null;
            var go = item.Target;
            if (go == null || !go.activeInHierarchy || go.layer == DebrisPool.Layer) continue;
            var interactive = go.GetComponentInParent<EFT.Interactive.InteractableObject>();
            if (interactive != door || door == null && go.GetComponentInParent<Rigidbody>() != null) continue;
            var shell = go.transform.parent != null ? go.transform.parent : go.transform;
            if (item.Kind == SceneIndex.Kind.Renderer)
            {
                var filter = go.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null || !SceneRenderers.TryGet(filter, out var facts) || !seen.Add(filter)) continue;
                // Vehicles remain occluders even when the blast hits an adjacent panel.
                if (vehicles.Contains(filter, filter.sharedMesh) || SurfacePolicy.LightingVolume(filter.sharedMesh.name) ||
                    SurfacePolicy.LightingVolume(go.name)) continue;
                // Environment and audio volumes have disabled Cube renderers
                // exactly on the visible wall. They must not vote in the fit.
                // Keep temporarily culled renderers and ordinary box props.
                if (filter.sharedMesh.name == "Cube" && (!facts.Enabled ||
                    go.GetComponent<Collider>() is { isTrigger: true })) continue;
                var role = PartRoles.FromName(go.name);
                if (facts.ShadowsOnly) role = PartRole.Shadow;
                else if (role == PartRole.Other || role == PartRole.MovementCollider || role == PartRole.BallisticCollider) role = PartRole.Visual;
                var slot = Slot(wall, filter.sharedMesh, role, shell, filter);
                slot.Filters.AddUnique(filter);
                slot.VisualMaterial ??= facts.Material;
            }
            else if (item.Kind == SceneIndex.Kind.Collider)
                foreach (var collider in go.GetComponents<Collider>())
                {
                    if (collider == null || collider.isTrigger || !seen.Add(collider)) continue;
                    if (door != null && SurfaceRules.DoorOwner(collider) != door) continue;
                    if (vehicles.Contains(collider, (collider as MeshCollider)?.sharedMesh)) continue;
                    if (_byComponent.TryGetValue(collider, out var linked) && linked.Primitive != null)
                    {
                        linked.Walls.AddUnique(wall);
                        wall.Slots.AddUnique(linked);
                        continue;
                    }
                    if (!collider.enabled || !SurfaceRules.SupportedShape(collider) ||
                        collider is MeshCollider { convex: true } && door == null && !_rules.StaticTarget(collider)) continue;
                    var ballistic = go.GetComponent<BallisticCollider>();
                    PartRole role;
                    if (ballistic != null || go.layer == 12 || go.layer == 30) role = PartRole.BallisticCollider;
                    else if (door != null || go.layer == 18 || go.layer == 11 || go.layer == 0) role = PartRole.MovementCollider;
                    else continue;
                    MeshSlot slot;
                    if (collider is MeshCollider meshCollider)
                    {
                        slot = Slot(wall, meshCollider.sharedMesh, role, shell, meshCollider);
                        slot.Colliders.AddUnique(meshCollider);
                    }
                    else
                    {
                        if (door == null && !_rules.StaticTarget(collider)) continue;
                        var source = PrimitiveSurface.Geometry(collider);
                        var original = UnityMeshes.Build(source, source.Name);
                        slot = Slot(wall, original, role, shell, collider);
                        slot.Primitive = new PrimitiveSurface(collider);
                        slot.Part = new SurgeryPart(source.Name, role, -1, source, slot.LocalToWorld);
                    }
                    if (slot.Ballistic == null) slot.Ballistic = ballistic != null ? ballistic.TypeOfMaterial.ToString() : role == PartRole.BallisticCollider ? go.name : null;
                }
        }
    }

    private MeshSlot Slot(LiveWall wall, Mesh mesh, PartRole role, Transform shell, Component component)
    {
        // A neighbouring panel can load after the component already shows a cut mesh.
        // Always link back to the same original and rebuild the union of all openings.
        if (_byComponent.TryGetValue(component, out var existing))
        {
            existing.Walls.AddUnique(wall);
            wall.Slots.AddUnique(existing);
            return existing;
        }
        var owner = component.transform;
        // Mirrored or rotated siblings can share the same pivot and source mesh.
        var key = (mesh, shell, owner.localToWorldMatrix);
        if (!_slots.TryGetValue(key, out var slot))
        {
            if (!_fingerprints.TryGetValue(mesh, out var fingerprint)) _fingerprints[mesh] = fingerprint = new UnityMeshes.Fingerprint(mesh);
            slot = new MeshSlot(mesh, fingerprint, role, shell, UnityMeshes.Affine(owner.localToWorldMatrix)) { ShellKey = ShellKey(shell), Address = UnityMeshes.Address(component) };
            _slots[key] = slot;
        }
        else if (!PartRoles.GetsRims(slot.Role) && PartRoles.GetsRims(role)) slot.Role = role;
        _byComponent.Add(component, slot);
        if (!slot.Uses.Contains(role)) slot.Uses.Add(role);
        if (!slot.Objects.Contains(owner.name)) slot.Objects.Add(owner.name);
        if (!slot.Owners.Contains(owner.gameObject)) slot.Owners.Add(owner.gameObject);
        if (!slot.Walls.Contains(wall)) slot.Walls.Add(wall);
        if (!wall.Slots.Contains(slot)) wall.Slots.Add(slot);
        return slot;
    }

    private string ShellKey(Transform shell)
    {
        if (_shellKeys.TryGetValue(shell, out var key)) return key;
        key = "dd:t:" + EntityId.ToULong(shell.GetEntityId()).ToString(System.Globalization.CultureInfo.InvariantCulture);
        _shellKeys[shell] = key;
        _shellsByKey[key] = shell;
        return key;
    }
}
