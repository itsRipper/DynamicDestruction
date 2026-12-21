using System;
using System.Threading;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using DynamicDestruction.Pure.Audio;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure.Debris;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DynamicDestruction.World;

// Synthesized clips (DestructionSynth) played from a small pool of 3D voices through EFT's master mixer.
internal sealed class DestructionAudio
{
    private const int Voices = 16;
    private const int Variants = 3;
    private const int StartsPerFrame = 3;
    private static readonly int Materials = Enum.GetValues(typeof(DebrisMaterial)).Length;

    private readonly GameObject _root;
    private readonly AudioSource[] _voices = new AudioSource[Voices];
    private readonly float[] _started = new float[Voices];
    private float[][]? _impactSamples, _breakSamples, _blowSamples, _collapseSamples, _swingSamples;
    private AudioClip[]? _impacts, _breaks, _blows, _collapses, _swings;
    private volatile bool _synthesized;
    private int _frame, _starts, _next;

    private readonly ConfigEntry<float> _volume;

    public DestructionAudio(ConfigEntry<float> volume, ManualLogSource log)
    {
        _volume = volume;
        _root = new GameObject("DD_DestructionAudio");
        for (var i = 0; i < Voices; i++)
        {
            var voice = new GameObject("Voice");
            voice.transform.SetParent(_root.transform, false);
            var source = voice.AddComponent<AudioSource>();
            source.spatialBlend = 1;
            source.rolloffMode = AudioRolloffMode.Logarithmic;
            source.minDistance = 2;
            source.dopplerLevel = 0;
            source.playOnAwake = false;
            if (Singleton<BetterAudio>.Instantiated && Singleton<BetterAudio>.Instance != null)
                source.outputAudioMixerGroup = Singleton<BetterAudio>.Instance.MasterMixerGroup;
            _voices[i] = source;
        }
        // An exception escaping a thread pool callback ends the process; without clips the mod stays silent.
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                var impacts = new float[Materials * 2 * Variants][];
                var breaks = new float[Materials * 2][];
                var blows = new float[Materials * 2][];
                for (var m = 0; m < Materials; m++)
                {
                    for (var v = 0; v < Variants; v++)
                    {
                        impacts[(m * 2) * Variants + v] = DestructionSynth.Impact((DebrisMaterial)m, false, 100 + m * 10 + v);
                        impacts[(m * 2 + 1) * Variants + v] = DestructionSynth.Impact((DebrisMaterial)m, true, 200 + m * 10 + v);
                    }
                    breaks[m * 2] = DestructionSynth.Break((DebrisMaterial)m, 300 + m);
                    breaks[m * 2 + 1] = DestructionSynth.Break((DebrisMaterial)m, 400 + m);
                    blows[m * 2] = DestructionSynth.Blow((DebrisMaterial)m, 600 + m);
                    blows[m * 2 + 1] = DestructionSynth.Blow((DebrisMaterial)m, 700 + m);
                }
                _impactSamples = impacts;
                _breakSamples = breaks;
                _blowSamples = blows;
                _collapseSamples = new[] { DestructionSynth.Collapse(500), DestructionSynth.Collapse(501) };
                _swingSamples = new[] { DestructionSynth.Swing(800), DestructionSynth.Swing(801) };
                _synthesized = true;
            }
            catch (Exception exception)
            {
                log.LogError(TraceLine.Format("DD_AUDIO_FAILED", ("error", exception.Message)));
            }
        });
    }

    public void Tick()
    {
        if (_impacts == null && _synthesized) Ready();
    }

    public void Impact(DebrisMaterial material, bool large, Vector3 position, float strength)
    {
        if (!Ready()) return;
        var variant = UnityEngine.Random.Range(0, Variants);
        Play(_impacts![((int)material * 2 + (large ? 1 : 0)) * Variants + variant], position,
            Mathf.Clamp01(strength) * (large ? 0.9f : 0.55f), UnityEngine.Random.Range(0.9f, 1.1f), large ? 45 : 25, false);
    }

    public void Break(DebrisMaterial material, Vector3 position, float size)
    {
        if (!Ready()) return;
        Play(_breaks![(int)material * 2 + UnityEngine.Random.Range(0, 2)], position, 0.5f + 0.5f * Mathf.Clamp01(size),
            UnityEngine.Random.Range(0.92f, 1.05f) - 0.08f * Mathf.Clamp01(size), 90, true);
    }

    public void Blow(DebrisMaterial material, Vector3 position)
    {
        if (!Ready()) return;
        Play(_blows![(int)material * 2 + UnityEngine.Random.Range(0, 2)], position, 1, UnityEngine.Random.Range(0.94f, 1.04f), 60, true);
    }

    public void Collapse(Vector3 position)
    {
        if (!Ready()) return;
        Play(_collapses![UnityEngine.Random.Range(0, 2)], position, 1, UnityEngine.Random.Range(0.9f, 1f), 140, true);
    }

    // Its peak lands 0.19 s after the start.
    public void Swing(Vector3 position)
    {
        if (!Ready()) return;
        Play(_swings![UnityEngine.Random.Range(0, 2)], position, 0.8f, UnityEngine.Random.Range(0.93f, 1.05f), 20, true);
    }

    public void Destroy()
    {
        Object.Destroy(_root);
        foreach (var set in new[] { _impacts, _breaks, _blows, _collapses, _swings })
            if (set != null)
                foreach (var clip in set) Object.Destroy(clip);
    }

    private bool Ready()
    {
        if (_impacts != null) return true;
        if (!_synthesized) return false;
        _impacts = Clips("dd_impact", _impactSamples!);
        _breaks = Clips("dd_break", _breakSamples!);
        _blows = Clips("dd_blow", _blowSamples!);
        _collapses = Clips("dd_collapse", _collapseSamples!);
        _swings = Clips("dd_swing", _swingSamples!);
        _impactSamples = _breakSamples = _blowSamples = _collapseSamples = _swingSamples = null;
        return true;
    }

    private void Play(AudioClip clip, Vector3 position, float volume, float pitch, float range, bool important)
    {
        if (_frame != Time.frameCount)
        {
            _frame = Time.frameCount;
            _starts = 0;
        }
        if (!important && _starts >= StartsPerFrame) return;
        // A free voice, else the one started longest ago.
        var voice = -1;
        for (var n = 0; n < Voices; n++)
        {
            var index = (_next + n) % Voices;
            if (!_voices[index].isPlaying) { voice = index; break; }
            if (voice < 0 || _started[index] < _started[voice]) voice = index;
        }
        _next = (voice + 1) % Voices;
        var source = _voices[voice];
        source.transform.position = position;
        source.maxDistance = range;
        source.pitch = pitch;
        source.volume = volume * _volume.Value;
        source.clip = clip;
        source.Play();
        _started[voice] = Time.time;
        _starts++;
    }

    private static AudioClip[] Clips(string name, float[][] samples)
    {
        var clips = new AudioClip[samples.Length];
        for (var i = 0; i < samples.Length; i++)
        {
            clips[i] = AudioClip.Create(name + i, samples[i].Length, 1, DestructionSynth.Rate, false);
            clips[i].SetData(samples[i], 0);
        }
        return clips;
    }
}
