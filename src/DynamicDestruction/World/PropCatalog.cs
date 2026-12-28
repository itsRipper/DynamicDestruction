using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using EFT;
using EFT.Interactive;
using UnityEngine;

namespace DynamicDestruction.World;

// What a scene object is to any wall, looked up once per raid: neighbouring panels all ask about the same objects, and
// one parent of many props took up to 130 ms.
internal sealed class PropCatalog
{
    private const float MaxExtent = 8f;

    private readonly VehicleFilter _vehicles;
    private readonly Dictionary<int, Vec3[]?> _known = new();

    public PropCatalog(VehicleFilter vehicles) => _vehicles = vehicles;

    // The corners of the object with everything below it, or null when it can never go with a wall.
    public Vec3[]? Describe(SceneIndex.Item item)
    {
        if (_known.TryGetValue(item.Owner, out var corners)) return corners;
        // Alone too large, so the subtree need not be measured.
        var large = item.Kind == SceneIndex.Kind.Renderer && Large(item.Min, item.Max);
        return _known[item.Owner] = large || !Movable(item.Target) || !Measure(item.Target, out var min, out var max) ? null : Corners(min, max);
    }

    private static bool Large(Vec3 min, Vec3 max) => max.X - min.X > MaxExtent || max.Y - min.Y > MaxExtent || max.Z - min.Z > MaxExtent;

    // Never touch dynamic or interactive things: players, bots, loot, doors, switches, physics props.
    private bool Movable(GameObject target) =>
        !_vehicles.Contains(target.transform, target.GetComponent<MeshFilter>()?.sharedMesh) && !SurfacePolicy.LightingVolume(target.name) &&
        target.GetComponentInParent<Rigidbody>() == null && target.GetComponentInParent<CharacterController>() == null &&
        target.GetComponentInParent<InteractableObject>() == null && target.GetComponentInParent<Player>() == null;

    // A parent holding many props is too large and kept; its children are judged on their own. Stops as soon as that is clear.
    private static bool Measure(GameObject target, out Vec3 min, out Vec3 max)
    {
        var box = new InteropBox();
        foreach (var renderer in target.GetComponentsInChildren<Renderer>())
        {
            box.Add(renderer.bounds);
            if (Large(box.Min, box.Max)) break;
        }
        if (SceneRenderers.Stripped)
            foreach (var filter in target.GetComponentsInChildren<MeshFilter>())
                if (filter.GetComponent<Renderer>() == null && SceneRenderers.TryGet(filter, out var kept)) box.Add(kept.Bounds);
        foreach (var collider in target.GetComponentsInChildren<Collider>())
        {
            if (Large(box.Min, box.Max)) break;
            if (!collider.isTrigger && collider.enabled) box.Add(collider.bounds);
        }
        foreach (var light in target.GetComponentsInChildren<Light>()) box.Add(UnityMeshes.Vec(light.transform.position), 0.05);
        min = box.Min;
        max = box.Max;
        return box.Any && !Large(min, max);
    }

    private static Vec3[] Corners(Vec3 min, Vec3 max)
    {
        var corners = new Vec3[8];
        for (var index = 0; index < 8; index++)
            corners[index] = new Vec3((index & 1) == 0 ? min.X : max.X, (index & 2) == 0 ? min.Y : max.Y, (index & 4) == 0 ? min.Z : max.Z);
        return corners;
    }
}
