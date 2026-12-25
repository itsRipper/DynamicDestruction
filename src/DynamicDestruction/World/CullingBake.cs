using System;
using System.Collections.Generic;
using System.Threading;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Koenigz.PerfectCulling.EFT;
using SPTushonka.Reflection.Il2Cpp;
using UnityEngine;

namespace DynamicDestruction.World;

// Read-only view of Perfect Culling's baked cells. The sampler's own query and
// decompressor share state with its worker threads, so this reads the packed cell bounds directly with a
// private decompressor (own zlib stream and buffers), main thread only.
internal sealed class CullingBake : IDisposable
{
    private readonly PackedCullingGridData _data;
    private readonly Il2CppSystem.Collections.Generic.List<PerfectCullingCrossSceneGroup> _mapping;
    private PackedCullingGridData.IndexDataDecompressor? _decompressor;
    private readonly CullingCellReadCallback _callback;
    private Sink? _sink;

    public delegate void Sink(PerfectCullingCrossSceneGroup group, ReadOnlySpan<ushort> indices);

    private CullingBake(PackedCullingGridData data, Il2CppSystem.Collections.Generic.List<PerfectCullingCrossSceneGroup> mapping)
    {
        _data = data;
        _mapping = mapping;
        _decompressor = data.AllocateDecompressor();
        _callback = (Action<TemporaryCullingCellData>)OnCell;
    }

    public int CellCount => _data.NumCells;

    // Null when the map has no adaptive grid loaded (then the cone runs over every group).
    public static CullingBake? Open(out string reason)
    {
        var grid = PerfectCullingAdaptiveGrid.Instance;
        if (grid == null) { reason = "no-grid"; return null; }
        var data = grid.PackedData;
        if (data == null || !data.IsValid || data.NumCells == 0) { reason = "no-packed-data"; return null; }
        var mapping = grid.RuntimeGroupMapping;
        if (mapping == null || mapping.Count == 0) { reason = "no-group-mapping"; return null; }
        reason = "ok";
        return new CullingBake(data, mapping);
    }

    public List<(int Cell, WallBox Box)> CellsNear(WallFrame frame, WallBox region) =>
        CellsNear(new[] { (frame, region) }, CancellationToken.None)[0];

    // One pass over all cells for several walls (~200k cells, ~200 ms; run on a worker). Reads pinned memory
    // owned by the grid: callers must stop it before teardown, so cancel is checked every 1024 cells.
    public List<List<(int Cell, WallBox Box)>> CellsNear(IReadOnlyList<(WallFrame Frame, WallBox Region)> walls, CancellationToken cancel)
    {
        using var scope = MainThread.AttachToIl2Cpp();
        var result = new List<List<(int, WallBox)>>(walls.Count);
        var aabbs = new (Vec3 Min, Vec3 Max)[walls.Count];
        for (var index = 0; index < walls.Count; index++)
        {
            result.Add(new List<(int, WallBox)>());
            aabbs[index] = WorldBounds(walls[index].Frame, walls[index].Region);
        }
        var corners = new Vec3[8];
        var count = _data.NumCells;
        for (var cell = 0; cell < count; cell++)
        {
            if ((cell & 1023) == 0) cancel.ThrowIfCancellationRequested();
            // Only fields and managed maths: Unity's Bounds and Vector3 members are native calls, 200k times over.
            var bounds = _data.GetCellBounds(cell);
            var center = UnityMeshes.Vec(bounds.center);
            var half = UnityMeshes.Vec(bounds.size) * 0.5;
            var radius = half.Length;
            for (var index = 0; index < walls.Count; index++)
            {
                if (!Near(center, radius, aabbs[index])) continue;
                Corners(center, half, bounds.rotation, corners);
                var box = WallBox.Around(walls[index].Frame, corners);
                if (box.Overlaps(walls[index].Region)) result[index].Add((cell, box));
            }
        }
        return result;
    }

    private static bool Near(Vec3 center, double radius, (Vec3 Min, Vec3 Max) box) =>
        center.X - radius <= box.Max.X && center.X + radius >= box.Min.X &&
        center.Y - radius <= box.Max.Y && center.Y + radius >= box.Min.Y &&
        center.Z - radius <= box.Max.Z && center.Z + radius >= box.Min.Z;

    private static (Vec3 Min, Vec3 Max) WorldBounds(WallFrame frame, WallBox box)
    {
        var min = frame.World(new Point2(box.UMin, box.VMin), box.DepthMin);
        var max = min;
        for (var index = 0; index < 8; index++)
        {
            var p = new Point2((index & 1) == 0 ? box.UMin : box.UMax, (index & 2) == 0 ? box.VMin : box.VMax);
            var corner = frame.World(p, (index & 4) == 0 ? box.DepthMin : box.DepthMax);
            min = new Vec3(Math.Min(min.X, corner.X), Math.Min(min.Y, corner.Y), Math.Min(min.Z, corner.Z));
            max = new Vec3(Math.Max(max.X, corner.X), Math.Max(max.Y, corner.Y), Math.Max(max.Z, corner.Z));
        }
        return (min, max);
    }

    public void Visible(int cell, Sink sink)
    {
        if (_decompressor == null) return;
        _sink = sink;
        try { _decompressor.DecompressCullingCell(cell, _callback); }
        finally { _sink = null; }
    }

    public void Dispose()
    {
        var decompressor = _decompressor;
        _decompressor = null;
        decompressor?.Dispose();
    }

    private void OnCell(TemporaryCullingCellData data)
    {
        var indices = data.Indices;
        if (indices == null || indices.Count == 0 || _sink == null) return;
        if (data.CullingGroupId < 0 || data.CullingGroupId >= _mapping.Count) return;
        var group = _mapping[data.CullingGroupId];
        if (group == null) return;
        _sink(group, indices.Buffer.Cast<Il2CppStructArray<ushort>>().AsSpan()[..indices.Count]);
    }

    private static void Corners(Vec3 center, Vec3 half, Quaternion rotation, Vec3[] corners)
    {
        var axis = new Vec3(rotation.x, rotation.y, rotation.z);
        double w = rotation.w;
        // Unrotated cells may be serialized with a zero quaternion.
        if (axis.Dot(axis) + w * w < 1e-6) w = 1;
        for (var index = 0; index < 8; index++)
        {
            var local = new Vec3((index & 1) == 0 ? -half.X : half.X, (index & 2) == 0 ? -half.Y : half.Y, (index & 4) == 0 ? -half.Z : half.Z);
            var turn = axis.Cross(local) * 2;
            corners[index] = center + local + turn * w + axis.Cross(turn);
        }
    }
}
