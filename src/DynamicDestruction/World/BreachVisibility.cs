using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using DynamicDestruction.Diagnostics;
using System.Threading;
using BepInEx.Logging;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure.Culling;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using HarmonyLib;
using Koenigz.PerfectCulling;
using Koenigz.PerfectCulling.EFT;
using SPTushonka.Reflection.Patching;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace DynamicDestruction.World;

// Keeps Perfect Culling groups visible through a hole. The bake does not know the hole, so from a cell
// where the wall hid the room behind it, that room's groups (and lights) stay disabled.
// Per hole, the groups the bake sees from just beyond it become candidates; those inside the cones through
// the holes are forced on and removed from the deactivation queue by a prefix on UpdateSwitchQueues.
// The re-enable postfix is a throttled safety net.
internal sealed class BreachVisibility
{
    // Range plus the wall's own size (m).
    private const float IndexRadius = 80f;
    private const double CellReach = 2.0;
    // One pass over ~200k cells costs ~30 ms plus ~5 ms per wall: small batches bound any wait for a hole.
    private const int CellScanBatch = 8;
    private const float LogIntervalSeconds = 1f;
    private const float StatsIntervalSeconds = 10f;
    private const int SafetyNetFrames = 30;

    private static BreachVisibility? _current;
    private static int _reenabled;
    private static int _filtered;

    private readonly ManualLogSource _log;
    private readonly bool _useBake;
    private readonly List<Entry> _entries = new();
    private readonly Dictionary<PerfectCullingCrossSceneGroup, GroupForce> _groups = new();
    private readonly HashSet<PerfectCullingCrossSceneGroup> _pendingRecompute = new();
    private readonly List<PerfectCullingCrossSceneGroup> _recomputed = new();
    private readonly Dictionary<LiveWall, WallViews> _views = new();
    private readonly UpdateGate _gate = new();
    private readonly List<HalfSpace> _planes = new(16);
    private readonly List<int> _added = new();
    private readonly List<int> _removed = new();
    private readonly CullingBake.Sink _collect;
    private BreachSelector? _selector;
    private ForcedSet? _set;
    private CullingBake? _bake;
    private string _bakeState = "not-opened";
    private bool _prepared;
    private readonly Il2CppStructArray<Plane> _frustum = new(6);
    private long _holdKey;
    private int _heldOut;
    private System.Threading.Tasks.Task<List<List<(int Cell, WallBox Box)>>>? _cellScan;
    private CancellationTokenSource? _cellScanCancel;
    private List<LiveWall> _cellScanWalls = new();
    private double _cellScanMs;
    private int _forcedTotal;

    private int[] _stamp = Array.Empty<int>();
    private int _stampId;
    private List<int>? _collecting;

    private float _nextLog;
    private float _nextStats;
    private int _lastLoggedCount = -1;
    private int _updates;
    private int _tested;
    private int _toggledOn;
    private int _releasedCount;
    private double _totalMs;
    private double _maxMs;

    private struct Entry
    {
        public PerfectCullingCrossSceneGroup Group { get; set; }
        public int Index { get; set; }
    }

    private sealed class GroupForce
    {
        public GroupForce(int length)
        {
            Flags = new bool[length];
            EntryOf = new int[length];
            for (var index = 0; index < length; index++) EntryOf[index] = -1;
        }

        public bool[] Flags { get; }
        public int[] EntryOf { get; }
        public int Forced { get; set; }
        public int CheckedFrame { get; set; }
    }

    private readonly List<Point2> _outline = new();

    private sealed class WallViews
    {
        public int Revision { get; set; } = -1;
        public bool Scanned { get; set; }
        public List<(int Cell, WallBox Box)> Cells = new List<(int, WallBox)>();
        public readonly List<HoleView> Holes = new();
    }

    private sealed class HoleView
    {
        public HoleView(ConvexPolygon2 grown, Bounds world, List<int> forward, List<int> backward)
        {
            Grown = grown;
            World = world;
            Forward = forward;
            Backward = backward;
            Hold.Update(true, 0, Time.unscaledTime); // new holes count as seen until the next on-screen test
        }

        public ConvexPolygon2 Grown { get; }
        public Bounds World { get; }
        public ViewHold Hold { get; } = new ViewHold();
        public List<int> Forward { get; }
        public List<int> Backward { get; }
    }

    public BreachVisibility(ManualLogSource log, bool useBake)
    {
        _log = log;
        _useBake = useBake;
        _collect = Collect;
    }

    public int ForcedCount => _set?.Count ?? 0;

    public static void Install() => new UpdateSwitchQueuesPatch().Enable();

    private sealed class UpdateSwitchQueuesPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.DeclaredMethod(typeof(PerfectCullingCrossSceneGroup), nameof(PerfectCullingCrossSceneGroup.UpdateSwitchQueues));

        [PatchPrefix]
        private static void Prefix(PerfectCullingCrossSceneGroup __instance) => FilterDeactivations(__instance);

        [PatchPostfix]
        private static void Postfix(PerfectCullingCrossSceneGroup __instance) => Reenable(__instance);
    }

    public void Activate() => _current = this;

    // The wall's outline changes: Prepare scans it again.
    public void Forget(LiveWall wall) => _views.Remove(wall);

    // Runs when the set of ready walls changes, so the one-off indexing cost lands at raid start.
    public void Prepare(IReadOnlyList<LiveWall> walls)
    {
        var timer = Stopwatch.StartNew();
        var crossGroups = 0;
        var first = !_prepared;
        if (first)
        {
            // Every group once per raid (discovered walls become ready one by one; re-indexing per wall
            // would cost ~50 ms each time). Selection stays cheap: bake candidates per hole.
            _prepared = true;
            crossGroups = IndexGroups();
            if (_useBake && _bake == null) _bake = CullingBake.Open(out _bakeState);
            else if (!_useBake) _bakeState = "disabled";
        }
        var indexMs = timer.Elapsed.TotalMilliseconds;
        var added = 0;
        foreach (var wall in walls)
        {
            if (_views.ContainsKey(wall)) continue;
            _views[wall] = new WallViews();
            added++;
        }
        if (added == 0) return;
        _gate.Reset();
        StartCellScan();
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_BREACH_VIS_INDEX", ("walls", _views.Count), ("added", added), ("crossGroups", crossGroups), ("indexed", _entries.Count),
            ("bake", _bakeState), ("bakeCells", _bake?.CellCount ?? 0), ("cellScan", _cellScan != null ? "worker" : "none"), ("indexMs", indexMs),
            ("ms", timer.Elapsed.TotalMilliseconds)));
    }

    // Scans on a worker; the main thread only collects the result.
    private void StartCellScan()
    {
        if (_cellScan != null || _bake == null) return;
        var bake = _bake;
        var walls = new List<LiveWall>();
        foreach (var pair in _views)
        {
            if (pair.Value.Scanned) continue;
            pair.Value.Scanned = true;
            walls.Add(pair.Key);
            if (walls.Count == CellScanBatch) break;
        }
        if (walls.Count == 0) return;
        var regions = new List<(WallFrame, WallBox)>(walls.Count);
        foreach (var wall in walls) regions.Add((wall.Frame, CellRegion(wall)));
        var cancel = new CancellationTokenSource();
        _cellScanCancel = cancel;
        _cellScanWalls = walls;
        _cellScan = System.Threading.Tasks.Task.Run(() =>
        {
            var timer = Stopwatch.StartNew();
            var cells = bake.CellsNear(regions, cancel.Token);
            _cellScanMs = timer.Elapsed.TotalMilliseconds;
            return cells;
        });
    }

    public void Poll() => CollectCellScan(false);

    private void CollectCellScan(bool wait)
    {
        var scan = _cellScan;
        if (scan == null) return;
        if (!scan.IsCompleted && !wait) return;
        _cellScan = null;
        try
        {
            var result = scan.Result;
            var total = 0;
            for (var index = 0; index < _cellScanWalls.Count && index < result.Count; index++)
            {
                if (_views.TryGetValue(_cellScanWalls[index], out var views)) views.Cells = result[index];
                total += result[index].Count;
            }
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_BREACH_VIS_CELLS", ("walls", result.Count), ("wallCells", total), ("workerMs", _cellScanMs), ("waited", wait)));
        }
        catch (Exception exception)
        {
            _log.LogError(TraceLine.Format("DD_BREACH_VIS_FAILED", ("stage", "cell-scan"), ("error", exception.GetBaseException().Message)));
        }
        StartCellScan();
    }

    // The grid's memory must not be read after raid end, so wait for the worker without a timeout: it checks
    // the cancellation every 1024 cells (well under a millisecond).
    private void StopCellScan()
    {
        var scan = _cellScan;
        _cellScan = null;
        _cellScanCancel?.Cancel();
        _cellScanCancel = null;
        if (scan == null) return;
        try { scan.Wait(); }
        catch (AggregateException) { /* cancelled */ }
    }

    private static WallBox CellRegion(LiveWall wall)
    {
        var (min, max) = wall.Definition.RegionPolygon().Bounds();
        return new WallBox(min.U, max.U, min.V, max.V, 0, wall.Definition.Thickness).Grown(CellReach);
    }

    public void Update(IReadOnlyList<LiveWall> walls, Camera camera)
    {
        if (!_prepared) Prepare(walls);
        RetryRecompute();
        var eye = camera.transform.position;
        var eyeVec = UnityMeshes.Vec(eye);
        var key = RevisionKey(walls);
        if (UpdateHolds(walls, camera, eye)) _holdKey++;
        key = key * 31 + _holdKey;
        if (!_gate.ShouldUpdate(eyeVec, key, Time.unscaledTime))
        {
            LogStats();
            return;
        }
        var timer = Stopwatch.StartNew();
        var set = _set!;
        set.Begin();
        var tested = 0;
        var views = 0;
        foreach (var wall in walls)
        {
            if (!IsOpen(wall) || !_views.TryGetValue(wall, out var wallViews)) continue;
            Refresh(wall, wallViews);
            var thickness = wall.Definition.Thickness;
            var depth = wall.Frame.Depth(eyeVec);
            foreach (var hole in wallViews.Holes)
            {
                if (!hole.Hold.Active)
                {
                    _heldOut++;
                    continue;
                }
                for (var side = 0; side < 2; side++)
                {
                    var forward = side == 0;
                    if (forward ? !BreachView.LooksForward(depth, thickness) : !BreachView.LooksBackward(depth)) continue;
                    if (!BreachView.ConeInto(wall.Frame, hole.Grown, eyeVec, BreachView.FaceFor(depth, thickness, forward), forward, _planes)) continue;
                    tested += _selector!.Select(_planes, forward ? hole.Forward : hole.Backward, set);
                    views++;
                }
            }
        }
        set.Commit(_added, _removed);
        if (_added.Count >= 200) Diagnostics.HitchNotes.Note("breach-vis+" + _added.Count);
        foreach (var id in _added) Force(id);
        foreach (var id in _removed) Release(id);
        RetryRecompute();

        var ms = timer.Elapsed.TotalMilliseconds;
        _updates++;
        _tested += tested;
        _totalMs += ms;
        if (ms > _maxMs) _maxMs = ms;
        if (ms > 20) HitchNotes.Note("breach-visibility");
        if (set.Count != _lastLoggedCount && Time.unscaledTime >= _nextLog)
        {
            _nextLog = Time.unscaledTime + LogIntervalSeconds;
            _lastLoggedCount = set.Count;
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_BREACH_VIS", ("forced", set.Count), ("added", _added.Count), ("released", _removed.Count), ("views", views),
                ("tested", tested), ("indexed", _entries.Count), ("ms", ms), ("frame", Time.frameCount)));
        }
        LogStats();
    }

    public void ReleaseAll()
    {
        if (_set != null && _set.Count > 0)
        {
            _set.Clear(_removed);
            foreach (var id in _removed) Release(id);
        }
        RetryRecompute();
        _lastLoggedCount = -1;
        _gate.Reset();
    }

    public void Shutdown()
    {
        StopCellScan();
        try { ReleaseAll(); }
        catch (Exception) { /* scenes already unloaded */ }
        if (_current == this) _current = null;
        try { _bake?.Dispose(); }
        catch (Exception) { /* grid already torn down */ }
        _bake = null;
        _entries.Clear();
        _groups.Clear();
        _views.Clear();
        _pendingRecompute.Clear();
        _set = null;
        _selector = null;
        _prepared = false;
        _forcedTotal = 0;
    }

    private int IndexGroups()
    {
        var mins = new List<Vec3>();
        var maxs = new List<Vec3>();
        var crossGroups = 0;
        foreach (var group in PerfectCullingCrossSceneGroup.AllCrossGroups)
        {
            if (group == null || group.bakeGroups == null) continue;
            crossGroups++;
            GroupForce? force = null;
            for (var index = 0; index < group.bakeGroups.Length; index++)
            {
                var bake = group.bakeGroups[index];
                if (bake == null || !TryBounds(bake, out var bounds)) continue;
                if (force == null)
                {
                    force = new GroupForce(group.bakeGroups.Length);
                    _groups[group] = force;
                }
                force.EntryOf[index] = _entries.Count;
                _entries.Add(new Entry { Group = group, Index = index });
                mins.Add(UnityMeshes.Vec(bounds.min));
                maxs.Add(UnityMeshes.Vec(bounds.max));
            }
        }
        _selector = new BreachSelector(mins, maxs);
        _set = new ForcedSet(_entries.Count);
        _stamp = new int[_entries.Count];
        _stampId = 0;
        _forcedTotal = 0;
        return crossGroups;
    }

    private static bool TryBounds(PerfectCullingBakeGroup bake, out Bounds bounds)
    {
        bounds = default;
        var any = false;
        if (bake.renderers != null)
            foreach (var renderer in bake.renderers)
            {
                if (renderer == null) continue;
                var b = renderer.bounds;
                if (b.size == Vector3.zero) continue;
                if (any) bounds.Encapsulate(b);
                else { bounds = b; any = true; }
            }
        if (bake.cullingLightObjects != null)
        {
            var radius = Mathf.Max(bake.lightBakeSize, 2f);
            foreach (var light in bake.cullingLightObjects)
            {
                if (light == null) continue;
                var b = new Bounds(light.transform.position, Vector3.one * (2 * radius));
                if (any) bounds.Encapsulate(b);
                else { bounds = b; any = true; }
            }
        }
        return any;
    }

    private static bool IsOpen(LiveWall wall) =>
        wall.IsOpen;

    // On-screen test with a wide margin (1 m + 60% of the distance, about 30 degrees beyond the view).
    private bool UpdateHolds(IReadOnlyList<LiveWall> walls, Camera camera, Vector3 eye)
    {
        GeometryUtility.CalculateFrustumPlanes(camera, _frustum);
        var now = Time.unscaledTime;
        var changed = false;
        for (var index = 0; index < walls.Count; index++)
        {
            var wall = walls[index];
            if (!IsOpen(wall) || !_views.TryGetValue(wall, out var views)) continue;
            foreach (var hole in views.Holes)
            {
                var bounds = hole.World;
                var distance = Mathf.Sqrt(bounds.SqrDistance(eye));
                bounds.Expand(2f * (1f + 0.6f * distance));
                changed |= hole.Hold.Update(GeometryUtility.TestPlanesAABB(_frustum, bounds), distance, now);
            }
        }
        return changed;
    }

    private static Bounds HoleBounds(LiveWall wall, ConvexPolygon2 grown)
    {
        var thickness = wall.Definition.Thickness;
        var first = true;
        var bounds = default(Bounds);
        foreach (var point in grown.Points)
            for (var depth = 0; depth < 2; depth++)
            {
                var world = UnityMeshes.Vector(wall.Frame.World(point, depth * thickness));
                if (first) bounds = new Bounds(world, Vector3.zero);
                else bounds.Encapsulate(world);
                first = false;
            }
        return bounds;
    }

    private static long RevisionKey(IReadOnlyList<LiveWall> walls)
    {
        long key = 17;
        for (var index = 0; index < walls.Count; index++)
            key = key * 1_000_003 + (IsOpen(walls[index]) ? walls[index].AppliedRevision + 1 : 0);
        return key;
    }

    private void Refresh(LiveWall wall, WallViews views)
    {
        if (views.Revision == wall.AppliedRevision) return;
        var timer = Stopwatch.StartNew();
        if (_cellScan != null && _cellScanWalls.Contains(wall)) CollectCellScan(true);
        else if (!views.Scanned && _bake != null)
        {
            views.Scanned = true;
            views.Cells = _bake.CellsNear(wall.Frame, CellRegion(wall));
        }
        // The grid may load after the walls were ready: try again once a hole needs it.
        if (_useBake && _bake == null && views.Cells.Count == 0)
        {
            _bake = CullingBake.Open(out _bakeState);
            if (_bake != null)
                foreach (var pair in _views) pair.Value.Cells = _bake.CellsNear(pair.Key.Frame, CellRegion(pair.Key));
        }
        views.Revision = wall.AppliedRevision;
        views.Holes.Clear();
        var probedCells = 0;
        var candidates = 0;
        var fallbacks = 0;
        // One view through the hull of all openings: a torch trace leaves dozens of kerf pieces, and a
        // view each cost 32 cone tests over 114k Customs groups per update (180 ms).
        _outline.Clear();
        foreach (var hole in wall.ShownOpenings) _outline.AddRange(hole.Points);
        var hull = ConvexPolygon2.Hull(_outline);
        if (hull != null)
        {
            var grown = BreachView.Grown(hull, BreachView.Margin);
            var bounds = HoleBounds(wall, grown);
            var forward = Candidates(views, BreachView.Probe(wall.Definition.Thickness, grown, true), ref probedCells);
            var backward = Candidates(views, BreachView.Probe(wall.Definition.Thickness, grown, false), ref probedCells);
            List<int>? nearby = null;
            var view = new HoleView(grown, bounds, forward ?? (nearby ??= Nearby(bounds.center)), backward ?? (nearby ??= Nearby(bounds.center)));
            candidates += view.Forward.Count + view.Backward.Count;
            fallbacks += (forward == null ? 1 : 0) + (backward == null ? 1 : 0);
            views.Holes.Add(view);
        }
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_BREACH_VIS_PROBE", ("wall", wall.Id), ("revision", views.Revision), ("holes", views.Holes.Count),
            ("cells", probedCells), ("candidates", candidates), ("coneOnlySides", fallbacks), ("bake", _bakeState), ("ms", timer.Elapsed.TotalMilliseconds)));
    }

    // Without bake cells the cone tests groups within this range of the hole, not the whole map.
    private const float FallbackRange = 150f;

    private List<int> Nearby(Vector3 centre)
    {
        var result = new List<int>();
        var selector = _selector!;
        var point = UnityMeshes.Vec(centre);
        for (var id = 0; id < selector.Count; id++)
        {
            var min = selector.Min(id);
            var max = selector.Max(id);
            var dx = Math.Max(0, Math.Max(min.X - point.X, point.X - max.X));
            var dy = Math.Max(0, Math.Max(min.Y - point.Y, point.Y - max.Y));
            var dz = Math.Max(0, Math.Max(min.Z - point.Z, point.Z - max.Z));
            if (dx * dx + dy * dy + dz * dz <= FallbackRange * FallbackRange) result.Add(id);
        }
        return result;
    }

    private List<int>? Candidates(WallViews views, WallBox probe, ref int probedCells)
    {
        if (_bake == null) return null;
        var result = new List<int>();
        _stampId++;
        _collecting = result;
        var cells = 0;
        try
        {
            foreach (var (cell, box) in views.Cells)
            {
                if (!box.Overlaps(probe)) continue;
                cells++;
                _bake.Visible(cell, _collect);
            }
        }
        finally { _collecting = null; }
        probedCells += cells;
        return cells == 0 ? null : result;
    }

    private void Collect(PerfectCullingCrossSceneGroup group, ReadOnlySpan<ushort> indices)
    {
        if (_collecting == null || !_groups.TryGetValue(group, out var force)) return;
        foreach (var bakeIndex in indices)
        {
            if (bakeIndex >= force.EntryOf.Length) continue;
            var id = force.EntryOf[bakeIndex];
            if (id < 0 || _stamp[id] == _stampId) continue;
            _stamp[id] = _stampId;
            _collecting.Add(id);
        }
    }

    private void Force(int id)
    {
        var entry = _entries[id];
        var force = _groups[entry.Group];
        if (!force.Flags[entry.Index])
        {
            force.Flags[entry.Index] = true;
            force.Forced++;
            _forcedTotal++;
        }
        var bake = entry.Group.bakeGroups[entry.Index];
        if (bake.isGroupEnabled) return;
        bake.IsEnabled = true;
        _toggledOn++;
    }

    private void Release(int id)
    {
        var entry = _entries[id];
        if (_groups.TryGetValue(entry.Group, out var force) && force.Flags[entry.Index])
        {
            force.Flags[entry.Index] = false;
            force.Forced--;
            _forcedTotal--;
        }
        _releasedCount++;
        _pendingRecompute.Add(entry.Group);
    }

    private void RetryRecompute()
    {
        if (_pendingRecompute.Count == 0) return;
        _recomputed.Clear();
        foreach (var group in _pendingRecompute)
        {
            if (group == null) { _recomputed.Add(group!); continue; }
            // The culling worker holds the game's own monitor; .NET's Monitor would only lock the wrapper object, and a
            // recompute during the worker's pass queues visible groups for deactivation.
            var gate = group.lockUpdateVisibilityQueues;
            if (!Il2CppSystem.Threading.Monitor.TryEnter(gate)) continue;
            try { group.RecomputeSwitchQueuesMT(); }
            finally { Il2CppSystem.Threading.Monitor.Exit(gate); }
            _recomputed.Add(group);
        }
        foreach (var group in _recomputed) _pendingRecompute.Remove(group);
    }

    private void LogStats()
    {
        if (Time.unscaledTime < _nextStats) return;
        _nextStats = Time.unscaledTime + StatsIntervalSeconds;
        if (_updates == 0 && _gate.Skipped == 0) return;
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_BREACH_VIS_STATS", ("updates", _updates), ("skipped", _gate.Skipped), ("meanMs", _updates == 0 ? 0 : _totalMs / _updates),
            ("maxMs", _maxMs), ("tested", _tested), ("forced", ForcedCount), ("toggledOn", _toggledOn), ("released", _releasedCount),
            ("filtered", Interlocked.Exchange(ref _filtered, 0)), ("reenabled", Interlocked.Exchange(ref _reenabled, 0)), ("offScreenSkips", _heldOut), ("bake", _bakeState)));
        _updates = 0;
        _tested = 0;
        _heldOut = 0;
        _toggledOn = 0;
        _releasedCount = 0;
        _totalMs = 0;
        _maxMs = 0;
    }

    // Patches run on the main thread inside UpdateSwitchQueuesMT's lock.

    // Forced groups leave the deactivation queue (a stack, compacted in place).
    private static void FilterDeactivations(PerfectCullingCrossSceneGroup group)
    {
        var current = _current;
        if (current == null || current._forcedTotal == 0) return;
        try
        {
            if (!current._groups.TryGetValue(group, out var force) || force.Forced == 0) return;
            var queue = group._queueDeactivate;
            if (queue == null || queue.Count == 0) return;
            var buffer = queue.Buffer;
            var count = queue.Count;
            var kept = 0;
            var flags = force.Flags;
            for (var index = 0; index < count; index++)
            {
                var bakeIndex = buffer[index];
                if (bakeIndex < flags.Length && flags[bakeIndex])
                {
                    _filtered++;
                    continue;
                }
                buffer[kept++] = bakeIndex;
            }
            queue.Count = kept;
        }
        catch (Exception)
        {
            // Never throw into the culling system.
        }
    }

    // Safety net; the re-enable counter should stay at 0.
    private static void Reenable(PerfectCullingCrossSceneGroup group)
    {
        var current = _current;
        if (current == null || current._forcedTotal == 0) return;
        try
        {
            if (!current._groups.TryGetValue(group, out var force) || force.Forced == 0) return;
            var frame = Time.frameCount;
            if (frame - force.CheckedFrame < SafetyNetFrames) return;
            force.CheckedFrame = frame;
            var groups = group.bakeGroups;
            var flags = force.Flags;
            for (var index = 0; index < flags.Length; index++)
            {
                if (!flags[index] || groups[index].isGroupEnabled) continue;
                groups[index].IsEnabled = true;
                _reenabled++;
            }
        }
        catch (Exception)
        {
            // Never throw into the culling system.
        }
    }
}
