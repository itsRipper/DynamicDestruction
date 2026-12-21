using System;
using System.Collections.Generic;
using System.Threading;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using Koenigz.PerfectCulling.EFT;
using UnityEngine;

namespace DynamicDestruction.World;

// Read-only view of Perfect Culling's baked cells. The sampler's own query and
// decompressor share state with its worker threads, so this reads the packed cell bounds directly with a
// private decompressor (own zlib stream and buffers), main thread only.
internal sealed class CullingBake : IDisposable
{
    private readonly PackedCullingGridData _data;
    private readonly List<PerfectCullingCrossSceneGroup> _mapping;
    private PackedCullingGridData.IndexDataDecompressor? _decompressor;
    private readonly CullingCellReadCallback _callback;
    private Action<PerfectCullingCrossSceneGroup, ushort[], int>? _sink;

    private CullingBake(PackedCullingGridData data, List<PerfectCullingCrossSceneGroup> mapping)
    {
        _data = data;
        _mapping = mapping;
        _decompressor = data.AllocateDecompressor();
        _callback = OnCell;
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
        var result = new List<List<(int, WallBox)>>(walls.Count);
        var aabbs = new Bounds[walls.Count];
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
            var bounds = _data.GetCellBounds(cell);
            var radius = bounds.size.magnitude * 0.5f;
            var sphere = new Bounds(bounds.center, Vector3.one * (2 * radius));
            for (var index = 0; index < walls.Count; index++)
            {
                if (!sphere.Intersects(aabbs[index])) continue;
                Corners(bounds.center, bounds.size, bounds.rotation, corners);
                var box = WallBox.Around(walls[index].Frame, corners);
                if (box.Overlaps(walls[index].Region)) result[index].Add((cell, box));
            }
        }
        return result;
    }

    private static Bounds WorldBounds(WallFrame frame, WallBox box)
    {
        var bounds = new Bounds(UnityMeshes.Vector(frame.World(new Point2(box.UMin, box.VMin), box.DepthMin)), Vector3.zero);
        for (var index = 0; index < 8; index++)
        {
            var p = new Point2((index & 1) == 0 ? box.UMin : box.UMax, (index & 2) == 0 ? box.VMin : box.VMax);
            bounds.Encapsulate(UnityMeshes.Vector(frame.World(p, (index & 4) == 0 ? box.DepthMin : box.DepthMax)));
        }
        return bounds;
    }

    public void Visible(int cell, Action<PerfectCullingCrossSceneGroup, ushort[], int> sink)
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
        _sink(group, indices.Buffer, indices.Count);
    }

    private static void Corners(Vector3 center, Vector3 size, Quaternion rotation, Vec3[] corners)
    {
        var half = size * 0.5f;
        // Unrotated cells may be serialized with a zero quaternion.
        if (rotation.x * rotation.x + rotation.y * rotation.y + rotation.z * rotation.z + rotation.w * rotation.w < 1e-6f) rotation = Quaternion.identity;
        for (var index = 0; index < 8; index++)
        {
            var local = new Vector3((index & 1) == 0 ? -half.x : half.x, (index & 2) == 0 ? -half.y : half.y, (index & 4) == 0 ? -half.z : half.z);
            corners[index] = UnityMeshes.Vec(center + rotation * local);
        }
    }
}
