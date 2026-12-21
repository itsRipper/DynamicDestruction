using DynamicDestruction.Pure.Discovery;
using DynamicDestruction.Pure.Geometry;
using UnityEngine;

namespace DynamicDestruction.World;

internal static class TerrainSupport
{
    public static bool Below(TerrainCollider[] terrain, Vec3 p)
    {
        var ray = new Ray(UnityMeshes.Vector(p), Vector3.down);
        foreach (var tile in terrain)
            if (tile != null && tile.enabled && !tile.isTrigger && tile.gameObject.activeInHierarchy &&
                tile.Raycast(ray, out var hit, (float)Enclosure.MaxDrop) && hit.normal.y > 0.5f) return true;
        return false;
    }
}
