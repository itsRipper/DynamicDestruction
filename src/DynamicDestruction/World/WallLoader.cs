using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using BepInEx.Logging;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure;
using DynamicDestruction.Pure.Assets;
using DynamicDestruction.Pure.Discovery;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;

namespace DynamicDestruction.World;

// The input of one preparation, taken on the main thread: the wall may be reshaped while a worker is on it.
internal sealed class WallLoad
{
    public WallLoad(LiveWall wall)
    {
        Wall = wall;
        Definition = wall.Definition;
        Slots = wall.Slots.ToArray();
        ContactSlot = wall.ContactSlot;
        Unpaired = wall.Unpaired;
    }

    public LiveWall Wall { get; }
    public WallDefinition Definition { get; }
    public MeshSlot[] Slots { get; }
    public MeshSlot? ContactSlot { get; }
    public bool Unpaired { get; }
    public bool Current => Wall.Load == this;
}

// Loads dormant walls one at a time on a worker: their meshes from the game files, checked against the live
// fingerprints, then fitted to the panel. The result is applied on the main thread.
internal sealed class WallLoader
{
    private readonly ManualLogSource _log;
    private readonly RaidWork _work;
    private readonly MeshSlotRegistry _slots;
    private readonly Func<SceneIndex> _scene;
    private readonly Action<LiveWall, int, double> _ready;
    private readonly LinkedList<WallLoad> _queue = new();
    private readonly object _lock = new();
    private bool _running;
    // Neighbouring walls ask for the same meshes seconds apart, long after the first wall dropped those it does not use.
    private const long RecentBytes = 48L << 20;
    private readonly Queue<(MeshData Mesh, long Bytes)> _recent = new();
    private long _recentBytes;

    public WallLoader(ManualLogSource log, RaidWork work, MeshSlotRegistry slots, Func<SceneIndex> scene, Action<LiveWall, int, double> ready)
    {
        _log = log;
        _work = work;
        _slots = slots;
        _scene = scene;
        _ready = ready;
    }

    // Set on the main thread once the game files are indexed; nothing loads before.
    public GameMeshLibrary? Library { get; set; }

    public int Queued
    {
        get { lock (_lock) return _queue.Count; }
    }

    public bool Busy
    {
        get { lock (_lock) return _running || _queue.Count > 0; }
    }

    public void Request(LiveWall wall)
    {
        if (wall.Status != WallStatus.Dormant || Library == null) return;
        if (!wall.CandidatesAdded || wall.Candidates != null)
        {
            try { SpreadWork.Finish(wall.Candidates ?? _slots.Candidates(wall, _scene())); }
            catch (Exception exception) { _log.LogError(TraceLine.Format("DD_WALL_FAILED", ("wall", wall.Id), ("stage", "candidates"), ("error", exception.Message))); }
        }
        wall.Candidates = null;
        wall.Status = WallStatus.Preparing;
        var load = wall.Load = new WallLoad(wall);
        lock (_lock) _queue.AddLast(load);
        Kick();
    }

    // The same for a wall nothing has hit yet, in steps. Null when it is loaded or on its way.
    public IEnumerator? Ahead(LiveWall wall)
    {
        if (wall.Status != WallStatus.Dormant || wall.Candidates != null || Library == null) return null;
        wall.Candidates = _slots.Candidates(wall, _scene());
        return Steps();

        IEnumerator Steps()
        {
            while (wall.Candidates is { } search && search.MoveNext()) yield return null;
            Request(wall);
        }
    }

    // A direct hit should not wait behind speculative nearby floors or blast scans.
    public void Prioritize(LiveWall wall)
    {
        if (wall.Status != WallStatus.Preparing || wall.Load == null) return;
        lock (_lock)
        {
            var node = _queue.Find(wall.Load);
            if (node == null || node == _queue.First) return;
            _queue.Remove(node);
            _queue.AddFirst(node);
        }
    }

    public void Clear()
    {
        lock (_lock) _queue.Clear();
    }

    private void Kick()
    {
        lock (_lock)
        {
            if (_running || _queue.Count == 0) return;
            _running = true;
        }
        var work = _work;
        work.Wake = true;
        var library = Library!;
        var cancel = work.Cancellation;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            while (true)
            {
                WallLoad load;
                lock (_lock)
                {
                    if (_queue.Count == 0 || cancel.IsCancellationRequested)
                    {
                        _running = false;
                        return;
                    }
                    load = _queue.First!.Value;
                    _queue.RemoveFirst();
                }
                if (!load.Current) continue;
                try { PrepareOnWorker(library, load); }
                catch (Exception exception)
                {
                    work.Post(() =>
                    {
                        if (!load.Current) return;
                        load.Wall.Status = WallStatus.Failed;
                        _log.LogError(TraceLine.Format("DD_WALL_FAILED", ("wall", load.Wall.Id), ("stage", "prepare"), ("error", exception.ToString())));
                    });
                }
            }
        });
    }

    private void PrepareOnWorker(GameMeshLibrary library, WallLoad load)
    {
        var timer = Stopwatch.StartNew();
        string? failure = null;
        var loaded = 0;
        var unloadable = 0;
        var slots = load.Slots;
        foreach (var slot in slots)
        {
            if (slot.Part != null || slot.Unloadable) continue;
            try
            {
                var fingerprint = slot.Fingerprint;
                if (fingerprint.Source == null || !fingerprint.Source.TryGetTarget(out var data))
                {
                    var asset = library.Load(fingerprint.Name, fingerprint.VertexCount, fingerprint.SubMeshCount, out _,
                        (fingerprint.Center, fingerprint.Extents), slot.Address);
                    data = asset != null ? MeshData.FromAsset(asset) : null;
                    if (data != null && asset!.Packed && fingerprint.Layout != null && !fingerprint.Layout.SameAs(data.Layout))
                        data = data.Repack(fingerprint.Layout);
                    if (data == null || fingerprint.Mismatch(data) != null)
                    {
                        // Spatial candidates include props and meshes outside the scene files: they are left out
                        // and the fit decides whether what is left is enough.
                        slot.Unloadable = true;
                        unloadable++;
                        continue;
                    }
                    fingerprint.Source = new WeakReference<MeshData>(data);
                    Keep(data);
                }
                slot.Part = new SurgeryPart(fingerprint.Name, slot.Role, -1, data, slot.LocalToWorld, slot.Uses.ToArray());
                loaded++;
            }
            catch (Exception)
            {
                slot.Unloadable = true;
                unloadable++;
            }
        }
        string? fitText = null;
        WallDefinition? fitted = null;
        HashSet<MeshSlot>? selected = null;
        try
        {
            var used = new List<MeshSlot>(slots.Length);
            var parts = new List<SurgeryPart>(slots.Length);
            var shells = new List<string>(slots.Length);
            var ballistic = new List<string?>(slots.Length);
            var visual = new List<string?>(slots.Length);
            foreach (var slot in slots)
            {
                if (slot.Part is not { } part) continue;
                used.Add(slot);
                parts.Add(part);
                shells.Add(slot.ShellKey);
                ballistic.Add(slot.Ballistic);
                visual.Add(slot.VisualMaterial);
            }
            var fit = load.ContactSlot == null
                ? WallFit.Run(load.Definition, parts, shells, ballistic, visual)
                : ContactPatch.Fit(load.Definition, parts, shells, ballistic, visual, used.IndexOf(load.ContactSlot), load.Unpaired);
            fitText = fit + " unloadable=" + unloadable;
            if (!fit.Ok) failure = "fit: " + fit.Problem;
            else
            {
                fitted = fit.Definition;
                selected = new HashSet<MeshSlot>();
                for (var index = 0; index < used.Count; index++)
                    if (fit.Selected[index]) selected.Add(used[index]);
            }
            if (fitted != null && WallMaterials.Fortified(fitted)) failure = "fortified " + fitted.Material;
        }
        catch (Exception exception) { failure = "fit: " + exception.Message; }
        var ms = timer.Elapsed.TotalMilliseconds;
        _work.Post(() => Prepared(load, failure, loaded, ms, fitted, selected, fitText));
    }

    private void Keep(MeshData mesh)
    {
        var bytes = mesh.Bytes;
        _recent.Enqueue((mesh, bytes));
        _recentBytes += bytes;
        while (_recentBytes > RecentBytes) _recentBytes -= _recent.Dequeue().Bytes;
    }

    private void Prepared(WallLoad load, string? failure, int loaded, double ms, WallDefinition? fitted, HashSet<MeshSlot>? selected, string? fit)
    {
        if (!load.Current) return;
        var wall = load.Wall;
        if (failure != null)
        {
            // Panels that do not fit their meshes are expected (trusses, invisible blockers): they stay intact.
            wall.Protected = fitted != null && WallMaterials.Fortified(fitted);
            wall.Status = WallStatus.Failed;
            foreach (var slot in load.Slots) slot.Release();
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_WALL_SKIPPED", ("wall", wall.Id), ("reason", failure.Length > 200 ? failure.Substring(0, 200) : failure)));
            return;
        }
        if (fitted != null)
        {
            if (selected != null)
                foreach (var slot in wall.Slots.ToArray())
                    if (!selected.Contains(slot))
                    {
                        wall.Slots.Remove(slot);
                        slot.Walls.Remove(wall);
                        slot.Release();
                    }
            wall.Refit(fitted);
            wall.Shells.Clear();
            foreach (var shell in fitted.Shells) wall.Shells.Add(_slots.Shell(shell.Path));
            foreach (var slot in wall.Slots)
                foreach (var filter in slot.Filters)
                {
                    var renderer = filter != null ? filter.GetComponent<UnityEngine.Renderer>() : null;
                    if (renderer != null) wall.Renderers.AddUnique(renderer);
                }
        }
        wall.Fit = fit;
        var pending = wall.Pending.Count;
        var opened = wall.ApplyPending();
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_WALL_FIT", ("wall", wall.Id), ("material", wall.Definition.Material), ("openEnergy", wall.Definition.Damage.OpenEnergy),
            ("pending", pending), ("changed", opened), ("result", fit)));
        wall.Status = WallStatus.Ready;
        _ready(wall, loaded, ms);
    }
}
