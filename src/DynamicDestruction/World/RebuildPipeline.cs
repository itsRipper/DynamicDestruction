using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using BepInEx.Logging;
using DynamicDestruction.Framework;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using UnityEngine;

namespace DynamicDestruction.World;

// Changed walls are cut on a worker together with every wall sharing their meshes, colliders are cooked
// off the main thread, and the results are swapped into the game's own MeshFilters and MeshColliders.
internal sealed class RebuildPipeline
{
    private readonly ManualLogSource _log;
    private readonly RaidWork _work;
    private readonly MeshSlotRegistry _slots;
    private readonly OpeningEffects _effects;
    private readonly Action _structureChanged;
    private readonly List<PendingBake> _bakes = new();
    private bool _bakeFailed;
    private ChargePreview? _preview;

    public RebuildPipeline(ManualLogSource log, RaidWork work, MeshSlotRegistry slots, OpeningEffects effects, Action structureChanged)
    {
        _log = log;
        _work = work;
        _slots = slots;
        _effects = effects;
        _structureChanged = structureChanged;
    }

    public bool Baking => _bakes.Count != 0;

    public void PollBakes()
    {
        var timer = Stopwatch.StartNew();
        for (var i = _bakes.Count - 1; i >= 0; i--)
        {
            var bake = _bakes[i];
            if (!bake.Work.IsCompleted) continue;
            _bakes.RemoveAt(i);
            FinishBake(bake, false);
            // The other walls of the same blast open a frame later.
            if (timer.Elapsed.TotalMilliseconds > RaidWork.FrameMs) return;
        }
    }

    // True while work for the wall is in flight. A wall whose shared meshes are still being rebuilt is
    // tried again when that rebuild lands.
    public bool Schedule(LiveWall wall)
    {
        var group = RebuildGroup.Of(wall);
        if (group == null) return true;
        if (group.Jobs.Count == 0)
        {
            RestoreGroup(group);
            return false;
        }
        StartRebuild(group);
        return true;
    }

    public void Preview(LiveWall wall, WallImpact impact)
    {
        _preview = null;
        var group = RebuildGroup.Of(wall);
        if (group == null || group.Walls.Count != 1 || wall.AppliedRevision != wall.State.Revision) return;
        var predicted = WallEventLog.Replay(wall.Definition, wall.State.Impacts);
        if (!predicted.Apply(impact)) return;
        var job = group.Jobs.IndexOf(wall);
        if (job < 0)
        {
            job = group.Jobs.Count;
            group.Jobs.Add(wall);
            group.Holes.Add(new List<ConvexPolygon2>());
        }
        group.Holes[job] = new List<ConvexPolygon2>(predicted.Holes);
        group.Walls[0] = new WallSnapshot(wall, predicted, wall.State.Revision + 1, wall.State.ResetEpoch);
        var preview = new ChargePreview(wall, wall.NextImpact, group);
        _preview = preview;
        StartRebuild(group, preview);
    }

    public ChargePreview? TakePreview()
    {
        var preview = _preview;
        _preview = null;
        return preview;
    }

    // Publishes a finished preview for the impact it predicted; false when it is missing or stale.
    public bool Publish(ChargePreview? preview, LiveWall wall, int sequence)
    {
        if (wall.IsBusy || preview is not { Slots: { } slots, Outputs: { } outputs } || !preview.Matches(wall, sequence)) return false;
        preview.Group.Walls[0].BlastAt = wall.BlastAt;
        Upload(preview.Group, slots, outputs, preview.WorkerMs);
        return true;
    }

    public void End(Action<string, Action> cleanup)
    {
        _preview = null;
        // A mesh must outlive its collider cook, so every bake is waited for and its meshes discarded.
        foreach (var bake in _bakes) cleanup("bake", () => FinishBake(bake, true));
        _bakes.Clear();
    }

    private void RestoreGroup(RebuildGroup group)
    {
        var timer = Stopwatch.StartNew();
        foreach (var slot in group.Slots) slot.Restore();
        var assignMs = timer.Elapsed.TotalMilliseconds;
        foreach (var snapshot in group.Walls)
        {
            var wall = snapshot.Wall;
            _effects.Cleared(wall);
            _effects.WakeDebris(wall);
            wall.AppliedRevision = snapshot.Revision;
            wall.PublishedPlan = null;
            wall.ShownOpenings = snapshot.Openings;
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_REBUILD", ("wall", wall.Id), ("revision", wall.AppliedRevision), ("state", "restored"),
                ("assignMs", assignMs), ("ms", timer.Elapsed.TotalMilliseconds), ("frame", Time.frameCount)));
        }
    }

    private void StartRebuild(RebuildGroup group, ChargePreview? preview = null)
    {
        var parts = new List<SurgeryPart>(group.Slots.Count);
        var slots = new List<MeshSlot>(group.Slots.Count);
        var shellOf = new List<int[]>(group.Slots.Count);
        foreach (var slot in group.Slots)
        {
            if (slot.Part == null) continue;
            var shells = new int[group.Jobs.Count];
            for (var job = 0; job < group.Jobs.Count; job++) shells[job] = group.Jobs[job].ShellOf(slot);
            parts.Add(slot.Part);
            slots.Add(slot);
            shellOf.Add(shells);
            if (preview == null) slot.Busy = true;
        }
        var jobs = group.Surfaces;
        for (var job = 0; job < group.Jobs.Count; job++)
        {
            var wall = group.Jobs[job];
            var reuse = !group.Contains(wall) && wall.State.Revision == wall.AppliedRevision;
            jobs.Add(new SurfaceJob(wall.Definition, group.Holes[job], reuse ? wall.PublishedPlan : null));
        }
        var work = _work;
        var cancel = work.Cancellation;
        work.Wake = true;
        var brick = _effects.BrokenBrick != null;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var timer = Stopwatch.StartNew();
            List<SurgeryOutput>? outputs = null;
            Exception? error = null;
            try { outputs = WallSurgery.RunShared(jobs, parts, shellOf, cancel, separateVisualRims: brick); }
            catch (OperationCanceledException) { return; } // raid over: Post would drop the result anyway
            catch (Exception exception) { error = exception; }
            var workerMs = timer.Elapsed.TotalMilliseconds;
            work.Post(() =>
            {
                if (preview != null)
                {
                    if (_preview != preview) return;
                    preview.Slots = slots;
                    preview.Outputs = outputs;
                    preview.WorkerMs = workerMs;
                    if (error != null) _log.LogWarning(TraceLine.Format("DD_PREVIEW_FAILED", ("error", error.Message)));
                    return;
                }
                foreach (var slot in slots) slot.Busy = false;
                work.Wake = true;
                if (error != null || outputs == null)
                {
                    FailGroup(group, slots, "cut", error?.ToString() ?? "no output");
                    return;
                }
                if (Current(group)) Upload(group, slots, outputs, workerMs);
            });
        });
    }

    private bool Current(RebuildGroup group)
    {
        foreach (var snapshot in group.Walls)
        {
            var wall = snapshot.Wall;
            var events = wall.State.Impacts;
            var continued = events.Count > 0 &&
                (snapshot.Tracing && events[events.Count - 1].Source.Cutting() || snapshot.Explosive && events[events.Count - 1].Source.Blast());
            if (RebuildPolicy.Publishable(wall.Status == WallStatus.Ready, snapshot.Revision, wall.State.Revision,
                    snapshot.Epoch, wall.State.ResetEpoch, continued)) continue;
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_REBUILD", ("wall", wall.Id), ("state", "dropped"), ("reason", "superseded")));
            return false;
        }
        return true;
    }

    private void Upload(RebuildGroup group, List<MeshSlot> slots, List<SurgeryOutput> outputs, double workerMs)
    {
        if (outputs.Count != slots.Count)
        {
            FailGroup(group, slots, "upload", "output count " + outputs.Count + " != slots " + slots.Count);
            return;
        }
        var built = new Mesh?[slots.Count];
        var cook = new ColliderBake();
        var timer = Stopwatch.StartNew();
        Task work;
        try
        {
            for (var i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                if (!outputs[i].Changed || outputs[i].Cut.Mesh.TriangleCount == 0 || slot.Colliders.Count == 0 || slot.Filters.Count != 0) continue;
                var mesh = UnityMeshes.Build(outputs[i].Cut.Mesh, slot.Original.name);
                built[i] = mesh;
                if (!_bakeFailed)
                    foreach (var collider in slot.Colliders)
                        if (collider != null) cook.Add(mesh, collider);
            }
            work = cook.Start();
        }
        catch (Exception error)
        {
            Discard(built);
            FailGroup(group, slots, "upload", error.ToString());
            return;
        }
        foreach (var slot in slots) slot.Busy = true;
        _bakes.Add(new PendingBake(group, slots, outputs, built, work, workerMs, timer.Elapsed.TotalMilliseconds));
    }

    private static void Discard(Mesh?[] built)
    {
        foreach (var mesh in built)
            if (mesh != null) UnityEngine.Object.Destroy(mesh);
    }

    private void FinishBake(PendingBake bake, bool ending)
    {
        // A mesh must outlive its cook even if a raid ends or a newer revision wins.
        try { bake.Work.GetAwaiter().GetResult(); }
        catch (Exception error)
        {
            _bakeFailed = true;
            _log.LogWarning(TraceLine.Format("DD_BAKE_FALLBACK", ("error", error.Message)));
        }
        bake.Wait.Stop();
        foreach (var slot in bake.Slots) slot.Busy = false;
        if (ending || !Current(bake.Group))
        {
            Discard(bake.Built);
            return;
        }
        var slots = bake.Slots;
        var outputs = bake.Outputs;
        var group = bake.Group;
        var built = bake.Built;
        var build = new Stopwatch();
        var assign = new Stopwatch();
        var changed = 0;
        var triangles = 0;
        var rims = 0;
        try
        {
            build.Start();
            for (var index = 0; index < outputs.Count; index++)
            {
                if (!outputs[index].Changed || outputs[index].Cut.Mesh.TriangleCount == 0 || built[index] != null) continue;
                slots[index].SetRim(outputs[index].Cut, _effects.BrokenBrick);
                built[index] = UnityMeshes.Build(outputs[index].Cut.Mesh, slots[index].Original.name);
            }
            build.Stop();
            assign.Start();
            for (var index = 0; index < outputs.Count; index++)
            {
                var slot = slots[index];
                var output = outputs[index];
                var mesh = built[index];
                built[index] = null;
                if (mesh == null && !output.Changed)
                {
                    slot.Restore();
                    continue;
                }
                slot.Show(mesh);
                if (slot.Primitive?.Replacement != null) _slots.Link(slot.Primitive.Replacement, slot);
                changed++;
                triangles += output.Cut.Mesh.TriangleCount;
                rims += output.RimTriangles;
                if (changed <= 24)
                    DetailLog.Source?.LogInfo(TraceLine.Format("DD_REBUILD_PART", ("mesh", slot.Original.name), ("role", slot.Role), ("users", slot.Filters.Count + slot.Colliders.Count),
                        ("walls", slot.Walls.Count), ("stats", output.Cut.Stats.ToString()), ("rims", output.RimTriangles), ("cutMs", output.Milliseconds)));
            }
            assign.Stop();
        }
        catch (Exception exception)
        {
            Discard(built);
            FailGroup(group, slots, build.IsRunning ? "build" : "assign", exception.ToString());
            return;
        }
        HitchNotes.Note("swap:" + group.Walls[0].Wall.Id);
        foreach (var snapshot in group.Walls)
        {
            var wall = snapshot.Wall;
            var revision = snapshot.Revision;
            var revised = revision != wall.AppliedRevision;
            wall.AppliedRevision = revision;
            wall.PublishedPlan = null;
            wall.ShownOpenings = snapshot.Openings;
            var job = group.Jobs.IndexOf(wall);
            if (job < 0)
            {
                _effects.Cleared(wall);
                continue;
            }
            var plan = group.Surfaces[job].Plan;
            wall.PublishedPlan = plan;
            var holes = new List<ConvexPolygon2>(plan.Holes);
            if (snapshot.Explosive && holes.Count == snapshot.Openings.Count)
                wall.ShownOpenings = holes;
            if (!revised) continue;
            _structureChanged();
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_REBUILD", ("wall", wall.Id), ("revision", revision), ("holes", holes.Count), ("openArea", wall.State.OpenArea),
                ("groupWalls", group.Walls.Count), ("parts", changed), ("tris", triangles), ("rimTris", rims), ("workerMs", bake.WorkerMs),
                ("impactToSwapMs", snapshot.BlastAt <= 0 ? -1 : (Time.realtimeSinceStartupAsDouble - snapshot.BlastAt) * 1000),
                ("bakeWaitMs", bake.Wait.Elapsed.TotalMilliseconds), ("buildMs", bake.UploadMs + build.Elapsed.TotalMilliseconds), ("assignMs", assign.Elapsed.TotalMilliseconds), ("frame", Time.frameCount)));
            _effects.Published(snapshot, holes, slots, outputs, selfCheck: group.Walls[0] == snapshot);
        }
    }

    private void FailGroup(RebuildGroup group, List<MeshSlot> slots, string stage, string error)
    {
        foreach (var snapshot in group.Walls)
        {
            var wall = snapshot.Wall;
            wall.Status = WallStatus.Failed;
            try { _effects.Cleared(wall); }
            catch (Exception) { /* best effort: the group is failing already */ }
        }
        foreach (var slot in slots)
        {
            foreach (var neighbour in slot.Walls)
                if (neighbour.Status == WallStatus.Ready && neighbour.State.HasHoles) neighbour.AppliedRevision = -1;
            try { slot.Restore(); }
            catch (Exception exception) { _log.LogError(TraceLine.Format("DD_WALL_RESTORE_FAILED", ("mesh", slot.Original.name), ("error", exception.Message))); }
        }
        _log.LogError(TraceLine.Format("DD_WALL_FAILED", ("wall", group.Walls[0].Wall.Id), ("groupWalls", group.Walls.Count), ("stage", stage), ("error", error)));
    }
}
