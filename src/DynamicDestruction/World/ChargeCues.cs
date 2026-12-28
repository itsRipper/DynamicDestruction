using System.Threading.Tasks;
using Comfort.Common;
using DynamicDestruction.Pure.Audio;
using UnityEngine;

namespace DynamicDestruction.World;

// What a placed charge does between seating and detonation: the C4 is keyed in and beeps faster
// down to a steady tone; the TNT fuse is lit and sparks at its top edge.
// Everything lives under the charge prop and is removed before the prop returns to EFT's pool.
// The clips belong to one raid and are made at its first charge: kept across raids, or made while a raid loads, they stay silent.
internal sealed class ChargeCues
{
    // Calculated on a worker when the first raid loads.
    private static Task<float[][]>? _calculated;
    private readonly Task<float[][]> _samples = _calculated ??= Task.Run(Synthesize);
    private AudioClip? _strap, _tape, _armed, _ignite, _hiss, _beep, _tone;
    private AudioClip[]? _keys;

    private GameObject? _root;
    private AudioSource? _shots, _loop;
    private Light? _glow, _flash;
    private ParticleSystem? _sparks;
    private const float SparkRate = 160;
    private float _sparksDue;
    private Transform? _sparkPoint;
    private bool _pack;
    private float _armedAt, _deadline, _nextBeep, _flashUntil;
    private int _keysPressed;
    private bool _armedChirp, _toneOn, _ignited;

    public void Seat(Transform charge, bool pack)
    {
        Stop();
        Build();
        _pack = pack;
        _root = new GameObject("DD_ChargeCues");
        _root.transform.SetParent(charge, false);
        _shots = Source(_root, false);
        _shots.PlayOneShot(pack ? _strap : _tape, 0.8f);
    }

    public void Arm(Transform charge, float deadline)
    {
        if (_root == null || _root.transform.parent != charge) Seat(charge, _pack);
        _armedAt = Time.time;
        _deadline = deadline;
        _keysPressed = 0;
        _armedChirp = _toneOn = _ignited = false;
        _nextBeep = _armedAt + 0.18f;
        if (!_pack) return;
        _glow = Lamp(charge, "display", new Color(1f, 0.62f, 0.2f), 0.3f, 0.5f);
        _flash = Lamp(charge, "keypad", new Color(1f, 0.32f, 0.1f), 0.45f, 0f);
    }

    public void Tick()
    {
        if (_root == null || _deadline == 0) return;
        var now = Time.time;
        if (_pack) TickKeypad(now);
        else TickFuse(now);
        if (_flash != null) _flash.intensity = now < _flashUntil ? 1.4f : 0f;
    }

    public void Stop()
    {
        if (_root != null) Object.Destroy(_root);
        if (_glow != null) Object.Destroy(_glow.gameObject);
        if (_flash != null) Object.Destroy(_flash.gameObject);
        _root = null;
        _shots = _loop = null;
        _glow = _flash = null;
        _sparks = null;
        _sparkPoint = null;
        _deadline = 0;
    }

    private void TickKeypad(float now)
    {
        if (now < _nextBeep || _shots == null) return;
        if (_keysPressed < 4)
        {
            _shots.PlayOneShot(_keys![_keysPressed], 0.7f);
            _keysPressed++;
            _flashUntil = now + 0.06f;
            _nextBeep = now + 0.1f + 0.04f * (_keysPressed % 2);
            return;
        }
        if (!_armedChirp)
        {
            _armedChirp = true;
            _shots.PlayOneShot(_armed, 0.8f);
            _flashUntil = now + 0.2f;
            _nextBeep = now + 0.35f;
            return;
        }
        var left = _deadline - now;
        if (left <= 0.4f)
        {
            if (_toneOn) return;
            _toneOn = true;
            _shots.PlayOneShot(_tone, 0.9f);
            _flashUntil = _deadline;
            return;
        }
        // The interval shrinks with the time left: about 0.4 s at first, 0.07 s at the end.
        _shots.PlayOneShot(_beep, 0.75f);
        _flashUntil = now + 0.05f;
        _nextBeep = now + Mathf.Clamp(left * 0.2f, 0.07f, 0.4f);
    }

    private void TickFuse(float now)
    {
        if (!_ignited)
        {
            if (now < _armedAt + 0.2f || _shots == null) return;
            _ignited = true;
            _shots.PlayOneShot(_ignite, 0.9f);
            _loop = Source(_root!, true);
            _loop.clip = _hiss;
            _loop.PlayDelayed(0.1f);
            _sparkPoint = new GameObject("DD_FuseSpark").transform;
            _sparkPoint.SetParent(_root!.transform, false);
            // The TP-200 has no fuse model: burn at its top edge.
            _sparkPoint.localPosition = new Vector3(0, 0.05f, 0.02f);
            _sparks = Sparks(_sparkPoint.gameObject);
            _flash = _sparkPoint.gameObject.AddComponent<Light>();
            _flash.type = LightType.Point;
            _flash.color = new Color(1f, 0.55f, 0.2f);
            _flash.range = 0.9f;
            _flash.shadows = LightShadows.None;
        }
        if (_sparkPoint == null) return;
        _flashUntil = now + 0.1f;
        if (_sparks != null) Spit(_sparks, _sparkPoint.position);
        if (_flash != null) _flash.range = 0.6f + 0.4f * Mathf.PerlinNoise(now * 23f, 0.5f);
    }

    // The shape module is stripped from the game, so each spark gets its place on a 3 mm sphere and its direction here.
    private void Spit(ParticleSystem sparks, Vector3 origin)
    {
        for (_sparksDue += SparkRate * Time.deltaTime; _sparksDue >= 1; _sparksDue--)
        {
            var direction = Random.onUnitSphere;
            sparks.Emit(new ParticleSystem.EmitParams
            {
                position = origin + direction * (0.003f * Mathf.Pow(Random.value, 1 / 3f)),
                velocity = direction * Random.Range(0.4f, 1.6f)
            }, 1);
        }
    }

    private static Light? Lamp(Transform charge, string point, Color colour, float range, float intensity)
    {
        var at = charge.Find(point);
        if (at == null) return null;
        var light = new GameObject("DD_ChargeLamp").AddComponent<Light>();
        light.transform.SetParent(at, false);
        light.transform.localPosition = new Vector3(0, 0, 0.015f);
        light.type = LightType.Point;
        light.color = colour;
        light.range = range;
        light.intensity = intensity;
        light.shadows = LightShadows.None;
        return light;
    }

    private static AudioSource Source(GameObject host, bool loop)
    {
        var source = host.AddComponent<AudioSource>();
        source.spatialBlend = 1;
        source.rolloffMode = AudioRolloffMode.Logarithmic;
        source.minDistance = 1.2f;
        source.maxDistance = 30;
        source.dopplerLevel = 0;
        source.loop = loop;
        source.playOnAwake = false;
        // Through EFT's master mixer, so the game's volume setting applies.
        if (Singleton<BetterAudio>.Instantiated && Singleton<BetterAudio>.Instance != null)
            source.outputAudioMixerGroup = Singleton<BetterAudio>.Instance.MasterMixerGroup;
        return source;
    }

    private static ParticleSystem? Sparks(GameObject host)
    {
        var material = TorchFlame.Additive();
        if (material == null) return null;
        var sparks = host.AddComponent<ParticleSystem>();
        sparks.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = sparks.main;
        main.loop = true;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.12f, 0.35f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.004f, 0.009f);
        main.startColor = new ParticleSystem.MinMaxGradient(new Color(1f, 0.8f, 0.4f), new Color(1f, 0.45f, 0.12f));
        main.gravityModifier = 0.6f;
        main.maxParticles = 120;
        var emission = sparks.emission;
        emission.enabled = false;
        var renderer = host.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = material;
        renderer.renderMode = ParticleSystemRenderMode.Stretch;
        renderer.velocityScale = 0.03f;
        renderer.lengthScale = 1;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;
        sparks.Play();
        return sparks;
    }

    public void Destroy()
    {
        Stop();
        foreach (var clip in new[] { _strap, _tape, _armed, _ignite, _hiss, _beep, _tone })
            if (clip != null) Object.Destroy(clip);
        if (_keys != null)
            foreach (var clip in _keys) Object.Destroy(clip);
        _strap = _tape = _armed = _ignite = _hiss = _beep = _tone = null;
        _keys = null;
    }

    private static float[][] Synthesize() => new[]
    {
        ChargeSynth.Strap(), ChargeSynth.Tape(), ChargeSynth.Armed(), ChargeSynth.Ignite(), ChargeSynth.Fuse(), ChargeSynth.Beep(0.45),
        ChargeSynth.Beep(0.055), ChargeSynth.Key(2350), ChargeSynth.Key(2500), ChargeSynth.Key(2650),
    };

    private void Build()
    {
        if (_beep != null) return;
        var samples = _samples.Result;
        _strap = Clip("dd_strap", samples[0]);
        _tape = Clip("dd_tape", samples[1]);
        _armed = Clip("dd_armed", samples[2]);
        _ignite = Clip("dd_ignite", samples[3]);
        _hiss = Clip("dd_fuse", samples[4]);
        _tone = Clip("dd_tone", samples[5]);
        _beep = Clip("dd_beep", samples[6]);
        var low = Clip("dd_key1", samples[7]);
        _keys = new[] { low, Clip("dd_key2", samples[8]), low, Clip("dd_key4", samples[9]) };
    }

    private static AudioClip Clip(string name, float[] samples)
    {
        var clip = AudioClip.Create(name, samples.Length, 1, ChargeSynth.Rate, false);
        clip.SetData(samples, 0);
        return clip;
    }
}
