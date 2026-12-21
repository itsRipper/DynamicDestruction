using BepInEx.Configuration;
using Comfort.Common;
using DynamicDestruction.Pure.Audio;
using UnityEngine;
using Effects = Systems.Effects.Effects;

namespace DynamicDestruction.World;

// The BT-43 flame: a short blue jet from the nozzle while the trigger is held. EFT has no torch
// effect, so the jet is a local particle system drawn with an additive material borrowed from
// EFT's own impact effects, plus a small light for the glow on the wall, the burner's roar and,
// while it bites into something, a sizzle.
internal sealed class TorchFlame
{
    private const float RoarVolume = 0.45f, SizzleVolume = 0.55f;
    private static Material? _material;
    // Per raid, like ChargeCues' clips.
    private AudioClip? _roarClip, _sizzleClip;
    private readonly ConfigEntry<float> _volume;
    private AudioSource? _roar, _sizzle;
    private float _biteUntil;

    public TorchFlame(ConfigEntry<float> volume) => _volume = volume;
    private Transform? _prop;
    private GameObject? _root;
    private ParticleSystem? _jet;
    private Light? _light;
    private bool _lit;

    // Nozzle tip of torch.ddmesh in the ER Bayonet's mesh space:
    // the burner runs along +Z, in line with the knife blade.
    private static readonly Vector3 Tip = new(0, -0.002f, 0.275f);

    public void Attach(Transform prop)
    {
        if (_prop == prop && _root != null) return;
        Detach();
        var material = Additive();
        if (material == null) return;
        _prop = prop;
        _root = new GameObject("DD_TorchFlame");
        _root.transform.SetParent(prop, false);
        _root.transform.localPosition = Tip;
        _root.transform.localRotation = Quaternion.identity;
        _root.transform.localScale = new Vector3(1 / prop.lossyScale.x, 1 / prop.lossyScale.y, 1 / prop.lossyScale.z);

        _jet = _root.AddComponent<ParticleSystem>();
        _jet.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = _jet.main;
        main.playOnAwake = false;
        main.loop = true;
        main.simulationSpace = ParticleSystemSimulationSpace.Local;
        // Additive: overlapping particles add up to white, so few, small and dim ones.
        main.startLifetime = new ParticleSystem.MinMaxCurve(0.04f, 0.06f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(1.2f, 1.6f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.006f, 0.012f);
        main.startColor = new Color(0.25f, 0.4f, 1f, 0.35f);
        main.maxParticles = 24;
        var emission = _jet.emission;
        emission.rateOverTime = 220;
        var shape = _jet.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 3;
        shape.radius = 0.003f;
        var colour = _jet.colorOverLifetime;
        colour.enabled = true;
        var gradient = new Gradient();
        gradient.SetKeys(
            new[] { new GradientColorKey(new Color(0.85f, 0.95f, 1f), 0), new GradientColorKey(new Color(0.25f, 0.45f, 1f), 0.45f), new GradientColorKey(new Color(1f, 0.55f, 0.2f), 1) },
            new[] { new GradientAlphaKey(0.95f, 0), new GradientAlphaKey(0.7f, 0.5f), new GradientAlphaKey(0, 1) });
        colour.color = gradient;
        var size = _jet.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1, AnimationCurve.Linear(0, 0.6f, 1, 1.4f));
        var renderer = _root.GetComponent<ParticleSystemRenderer>();
        renderer.sharedMaterial = material;
        renderer.renderMode = ParticleSystemRenderMode.Billboard;
        renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        renderer.receiveShadows = false;

        _light = _root.AddComponent<Light>();
        _light.type = LightType.Point;
        _light.color = new Color(0.55f, 0.7f, 1f);
        _light.range = 0.7f;
        _light.intensity = 0.3f;
        _light.shadows = LightShadows.None;
        _light.enabled = false;
        if (_roarClip == null) _roarClip = Clip("dd_torch_roar", ChargeSynth.Burner());
        if (_sizzleClip == null) _sizzleClip = Clip("dd_torch_sizzle", ChargeSynth.Sizzle());
        _roar = Voice(_roarClip);
        _sizzle = Voice(_sizzleClip);
        _lit = false;
    }

    private AudioSource Voice(AudioClip clip)
    {
        var source = _root!.AddComponent<AudioSource>();
        source.clip = clip;
        source.loop = true;
        source.playOnAwake = false;
        source.spatialBlend = 1;
        source.minDistance = 1.5f;
        source.maxDistance = 25;
        source.rolloffMode = AudioRolloffMode.Logarithmic;
        source.dopplerLevel = 0;
        if (Singleton<BetterAudio>.Instantiated && Singleton<BetterAudio>.Instance != null)
            source.outputAudioMixerGroup = Singleton<BetterAudio>.Instance.MasterMixerGroup;
        return source;
    }

    private static AudioClip Clip(string name, float[] samples)
    {
        var clip = AudioClip.Create(name, samples.Length, 1, ChargeSynth.Rate, false);
        clip.SetData(samples, 0);
        return clip;
    }

    public void Bite() => _biteUntil = Time.time + 0.12f;

    public void Tick()
    {
        if (_roar == null || _sizzle == null) return;
        var step = Time.deltaTime * 8;
        Fade(_roar, _lit ? RoarVolume * _volume.Value : 0, step);
        Fade(_sizzle, _lit && Time.time < _biteUntil ? SizzleVolume * _volume.Value : 0, step);
    }

    private static void Fade(AudioSource source, float target, float step)
    {
        source.volume = Mathf.MoveTowards(source.volume, target, step);
        if (source.volume > 0 && !source.isPlaying) source.Play();
        else if (source.volume <= 0 && source.isPlaying) source.Stop();
    }

    public void Set(bool lit)
    {
        if (_jet == null || _light == null || lit == _lit) return;
        _lit = lit;
        _light.enabled = lit;
        if (lit) _jet.Play(true);
        else _jet.Stop(true, ParticleSystemStopBehavior.StopEmitting);
    }

    public void Detach()
    {
        if (_root != null) Object.Destroy(_root);
        _root = null;
        _jet = null;
        _light = null;
        _roar = _sizzle = null;
        _prop = null;
        _lit = false;
    }

    public void Destroy()
    {
        Detach();
        if (_roarClip != null) Object.Destroy(_roarClip);
        if (_sizzleClip != null) Object.Destroy(_sizzleClip);
        _roarClip = _sizzleClip = null;
    }

    // An additive particle material from EFT's impact effects (sparks): blends like a flame. It is unloaded
    // with the raid's effects, so a cached one from an earlier raid reads as null and is looked up again.
    internal static Material? Additive()
    {
        if (_material != null) return _material;
        if (!Singleton<Effects>.Instantiated || Singleton<Effects>.Instance == null) return null;
        foreach (var effect in Singleton<Effects>.Instance.EffectsArray)
        {
            if (effect.Particles == null) continue;
            foreach (var particle in effect.Particles)
            {
                var renderer = particle.Particle != null ? particle.Particle.GetComponent<ParticleSystemRenderer>() : null;
                var material = renderer != null ? renderer.sharedMaterial : null;
                if (material == null || material.shader == null) continue;
                var shader = material.shader.name;
                if (shader.IndexOf("Add", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                return _material = material;
            }
        }
        return null;
    }
}
