using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using BepInEx.Logging;
using DynamicDestruction.Framework;

namespace DynamicDestruction.World;

// Work of one raid: results posted from workers run on the main thread only while this raid lasts, so a
// worker finishing after the raid ended (or during the next one) cannot touch the new scene.
internal sealed class RaidWork
{
    private readonly ConcurrentQueue<Action> _mainThread = new();
    private readonly CancellationTokenSource _cancel = new();
    private readonly ManualLogSource _log;

    public const double FrameMs = 3;

    public RaidWork(ManualLogSource log) => _log = log;

    public CancellationToken Cancellation => _cancel.Token;
    public bool Active { get; private set; } = true;

    // Set whenever something changed that the next tick must look at; the tick clears it once idle.
    public bool Wake { get; set; } = true;

    public bool HasPosted => !_mainThread.IsEmpty;

    public void Post(Action action) => _mainThread.Enqueue(action);

    // Stops after a few milliseconds and goes on next frame: several walls often finish together.
    public void RunPosted()
    {
        var timer = Stopwatch.StartNew();
        while (_mainThread.TryDequeue(out var action))
        {
            if (!Active) return;
            try { action(); }
            catch (Exception exception) { _log.LogError(TraceLine.Format("DD_WALL_FAILED", ("stage", "apply"), ("error", exception.ToString()))); }
            if (timer.Elapsed.TotalMilliseconds > FrameMs) return;
        }
    }

    public void End()
    {
        Active = false;
        Wake = false;
        _cancel.Cancel();
        while (_mainThread.TryDequeue(out _)) { }
    }
}
