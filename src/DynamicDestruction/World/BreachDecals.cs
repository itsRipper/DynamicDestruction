using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using DeferredDecals;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure.Geometry;
using HarmonyLib;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using Batch = DeferredDecals.DeferredDecalRenderer.ManagedMesh;

namespace DynamicDestruction.World;

internal sealed class BreachDecals
{
    private const int Cube = 24;
    private static BreachDecals? _active;
    private readonly HashSet<Batch> _batches = new();
    private readonly Dictionary<(Batch, int), (LiveWall Wall, Vector3[] Vertices)> _hidden = new();
    private readonly ManualLogSource _log;

    public BreachDecals(ManualLogSource log)
    {
        _log = log;
        _active = this;
    }

    public static void Install() => new AddCubePatch().Enable();

    private sealed class AddCubePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(DeferredDecalRenderer),
            nameof(DeferredDecalRenderer.AddCubeToMesh),
            new[] { typeof(Vector3), typeof(Vector3), typeof(Batch), typeof(DeferredDecalRenderer.SingleDecal), typeof(float) });

        [PatchPostfix]
        private static void Postfix(Batch __2) => _active?._batches.Add(__2);
    }

    public void ClearOpening(LiveWall wall, List<ConvexPolygon2> holes)
    {
        try
        {
            var removed = 0;
            foreach (var batch in _batches)
            {
                if (batch.Mesh == null) continue;
                var vertices = batch.Vertices.AsSpan();
                var uvs0 = batch.Uvs0;
                var uvs1 = batch.Uvs1;
                var uvs2 = batch.Uvs2;
                var dirty = false;
                for (var i = 0; i + Cube <= vertices.Length; i += Cube)
                {
                    // EFT packs the projector centre in UV.w and its projection axis in UV1.xyz.
                    if (Cleared(vertices[i])) continue;
                    var up = uvs1[i];
                    var axis = new Vec3(up.x, up.y, up.z);
                    var centre = new Vec3(uvs0[i].w, up.w, uvs2[i].w);
                    if (!OnOpening(wall.Frame, wall.Definition.Thickness, holes, centre, axis)) continue;
                    var cube = vertices.Slice(i, Cube);
                    _hidden[(batch, i)] = (wall, cube.ToArray());
                    cube.Clear();
                    removed++;
                    dirty = true;
                }
                if (dirty) batch.UpdateInnerMesh();
            }
            if (removed > 0) DetailLog.Source?.LogInfo(TraceLine.Format("DD_DECALS", ("wall", wall.Id), ("removed", removed)));
        }
        catch (Exception error) { _log.LogError(TraceLine.Format("DD_DECALS_FAILED", ("error", error))); }
    }

    private static bool Cleared(Vector3 vertex) => vertex.x == 0 && vertex.y == 0 && vertex.z == 0;

    private static bool OnOpening(WallFrame frame, double thickness, List<ConvexPolygon2> holes, Vec3 centre, Vec3 axis)
    {
        if (Math.Abs(axis.Dot(frame.Normal)) < 0.9) return false;
        var depth = frame.Depth(centre);
        if (depth < -0.04 || depth > thickness + 0.04) return false;
        var point = frame.Project(centre);
        foreach (var hole in holes)
            if (hole.Contains(point)) return true;
        return false;
    }

    public void Restore(LiveWall? wall)
    {
        if (_hidden.Count == 0) return;
        var cleared = new List<(Batch, int)>();
        var dirty = new HashSet<Batch>();
        foreach (var pair in _hidden)
        {
            if (wall != null && pair.Value.Wall != wall) continue;
            cleared.Add(pair.Key);
            var (batch, offset) = pair.Key;
            // Slots cycle. Never overwrite a newer projector.
            if (batch.Mesh == null) continue;
            var cube = batch.Vertices.AsSpan().Slice(offset, Cube);
            if (!Cleared(cube[0])) continue;
            pair.Value.Vertices.CopyTo(cube);
            dirty.Add(batch);
        }
        foreach (var key in cleared) _hidden.Remove(key);
        foreach (var batch in dirty)
        {
            try { batch.UpdateInnerMesh(); }
            catch (Exception error) { _log.LogError(TraceLine.Format("DD_DECALS_FAILED", ("error", error))); }
        }
    }

    public void Shutdown()
    {
        _active = null;
        Restore(null);
    }
}
