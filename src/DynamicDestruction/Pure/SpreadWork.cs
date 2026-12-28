using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;

namespace DynamicDestruction.Pure;

// Main-thread work nobody waits for, as iterators that run in order for a few milliseconds per frame.
public sealed class SpreadWork
{
    private readonly Queue<(string Name, IEnumerator Steps)> _jobs = new();
    private const double SlowMs = 6;

    private readonly Action<string, Exception> _failed;
    private readonly Action<string, double>? _slow;

    // slow is called with the job name and duration when one step takes long enough to be seen as a stutter.
    public SpreadWork(Action<string, Exception> failed, Action<string, double>? slow = null)
    {
        _failed = failed;
        _slow = slow;
    }

    public int Count => _jobs.Count;

    // A share of the frame, so a slow PC neither stutters more nor waits much longer than a fast one.
    public static double Budget(double frameSeconds, bool loading, bool urgent) =>
        loading ? 12 : urgent ? 6 : Math.Max(0.5, Math.Min(3, frameSeconds * 1000 * 0.12));

    public static void Finish(IEnumerator steps)
    {
        while (steps.MoveNext()) { }
    }

    public void Add(string name, IEnumerator steps) => _jobs.Enqueue((name, steps));

    public void Clear() => _jobs.Clear();

    public void Step(double budgetMs)
    {
        if (_jobs.Count == 0) return;
        var timer = Stopwatch.StartNew();
        do
        {
            var (name, steps) = _jobs.Peek();
            var before = timer.Elapsed.TotalMilliseconds;
            var more = false;
            try { more = steps.MoveNext(); }
            catch (Exception exception) { _failed(name, exception); }
            var ms = timer.Elapsed.TotalMilliseconds - before;
            if (ms > SlowMs) _slow?.Invoke(name, ms);
            if (!more) _jobs.Dequeue();
        }
        while (_jobs.Count != 0 && timer.Elapsed.TotalMilliseconds < budgetMs);
    }
}
