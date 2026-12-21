using System;
using BepInEx.Logging;
using DynamicDestruction.Framework;
using UnityEngine;

namespace DynamicDestruction.Diagnostics;

internal sealed class FrameTimeSampler : IRaidFeature, IRaidTick
{
    private const int Capacity = 16384;
    private const float HitchSeconds = 0.1f;

    private readonly ManualLogSource _log;
    private readonly Settings _settings;
    private readonly float[] _samples = new float[Capacity];
    private int _count;
    private float _windowElapsed;
    private bool _active;
    private int _gen0;
    private int _gen1;
    private int _gen2;
    private float _lastHitchLog;

    public FrameTimeSampler(ManualLogSource log, Settings settings)
    {
        _log = log;
        _settings = settings;
    }

    public void OnRaidStart(RaidScope raid)
    {
        _active = !raid.IsHideout;
        _count = 0;
        _windowElapsed = 0f;
        raid.OnEnd(() => _active = false);
    }

    public void Tick(float deltaTime)
    {
        if (!_active || !_settings.FrameTimeSampling.Value) return;
        var frame = Time.unscaledDeltaTime;
        if (_count < Capacity) _samples[_count++] = frame;
        Hitch(frame);
        _windowElapsed += frame;
        if (_windowElapsed < _settings.FrameTimeWindowSeconds.Value) return;
        Flush();
    }

    // A full GC on EFT's heap takes ~200 ms; the line separates our hitches from the game's and other mods'.
    private void Hitch(float frame)
    {
        var gen0 = System.GC.CollectionCount(0);
        var gen1 = System.GC.CollectionCount(1);
        var gen2 = System.GC.CollectionCount(2);
        if (frame >= HitchSeconds && Time.unscaledTime - _lastHitchLog > 1f)
        {
            _lastHitchLog = Time.unscaledTime;
            _log.LogInfo(TraceLine.Format("DD_HITCH", ("ms", frame * 1000f), ("frame", Time.frameCount),
                ("gc0", gen0 - _gen0), ("gc1", gen1 - _gen1), ("gc2", gen2 - _gen2), ("ours", HitchNotes.Recent())));
        }
        _gen0 = gen0;
        _gen1 = gen1;
        _gen2 = gen2;
    }

    private void Flush()
    {
        if (_count > 0)
        {
            var sum = 0f;
            for (var index = 0; index < _count; index++) sum += _samples[index];
            Array.Sort(_samples, 0, _count);
            _log.LogInfo(TraceLine.Format("DD_FRAME_TIME",
                ("frames", _count),
                ("meanMs", sum / _count * 1000f),
                ("p50Ms", _samples[_count / 2] * 1000f),
                ("p99Ms", _samples[Math.Min(_count - 1, (int)(_count * 0.99f))] * 1000f),
                ("maxMs", _samples[_count - 1] * 1000f)));
        }
        _count = 0;
        _windowElapsed = 0f;
    }
}
