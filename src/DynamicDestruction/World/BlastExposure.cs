using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Walls;
using UnityEngine;

namespace DynamicDestruction.World;

internal static class BlastExposure
{
    // Freeze visibility before the first hole opens. Never raycast through a
    // blocker just because it is ineligible for mesh replacement.
    public static void Sample(Vector3 origin, float reach, int mask, Func<Collider, bool> eligible, List<RaycastHit> hits)
    {
        hits.Clear();
        for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
                for (var z = -1; z <= 1; z++)
                {
                    if (x == 0 && y == 0 && z == 0) continue;
                    var axis = new Vector3(x, y, z).normalized;
                    if (!Physics.Raycast(origin, axis, out var hit, reach, mask, QueryTriggerInteraction.Ignore)) continue;
                    if (Vector3.Dot(axis, hit.normal) > -0.999f &&
                        Physics.Raycast(origin, -hit.normal, out var direct, hit.distance, mask, QueryTriggerInteraction.Ignore) &&
                        direct.collider == hit.collider && Vector3.Dot(direct.normal, hit.normal) > 0.99f)
                        hit = direct;
                    hits.Add(hit);
                }
        hits.Sort(Nearest);
        var count = 0;
        for (var i = 0; i < hits.Count && count < 3; i++)
        {
            var hit = hits[i];
            var duplicate = false;
            for (var j = 0; j < count; j++)
            {
                var prior = hits[j];
                var dot = Vector3.Dot(hit.normal, prior.normal);
                if (dot > 0.82f || hit.collider == prior.collider && dot > 0.35f ||
                    (hit.point - prior.point).sqrMagnitude < 0.0144f)
                {
                    duplicate = true;
                    break;
                }
            }
            if (duplicate || !eligible(hit.collider)) continue;
            hits[count++] = hit;
        }
        hits.RemoveRange(count, hits.Count - count);
    }

    private static int Nearest(RaycastHit a, RaycastHit b) => a.distance.CompareTo(b.distance);
}

// Cache the static hierarchy per raid. An unnamed child collider or wheel
// inherits protection from the vehicle, including after a mesh replacement.
internal sealed class VehicleFilter
{
    private readonly Dictionary<Transform, bool> _nodes = new();
    private readonly Dictionary<Mesh, bool> _meshes = new();

    public bool Contains(Component component, Mesh? mesh)
    {
        if (mesh != null)
        {
            if (!_meshes.TryGetValue(mesh, out var vehicle))
                _meshes[mesh] = vehicle = SurfacePolicy.Vehicle(mesh.name);
            if (vehicle) return true;
        }
        return Protected(component.transform);
    }

    private bool Protected(Transform node)
    {
        if (_nodes.TryGetValue(node, out var result)) return result;
        return _nodes[node] = SurfacePolicy.Vehicle(node.name) || node.parent != null && Protected(node.parent);
    }

    public void Clear()
    {
        _nodes.Clear();
        _meshes.Clear();
    }
}
