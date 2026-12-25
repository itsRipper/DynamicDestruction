using BepInEx.Configuration;
using Comfort.Common;
using DynamicDestruction.Pure.Audio;
using DynamicDestruction.Pure.Debris;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using Effects = Il2CppSystems.Effects.Effects;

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
    // Additive: overlapping particles add up to white, so few, small and dim ones.
    private readonly FlameJet _flame = new();
    private readonly Il2CppStructArray<ParticleSystem.Particle> _particles = new(FlameJet.Capacity);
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
        main.maxParticles = FlameJet.Capacity;
        // FlameJet decides every particle; the system only draws them.
        var emission = _jet.emission;
        emission.enabled = false;
        _jet.Play(true);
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
        if (_roar == null || _sizzle == null || _jet == null) return;
        Draw(_jet);
        var step = Time.deltaTime * 8;
        Fade(_roar, _lit ? RoarVolume * _volume.Value : 0, step);
        Fade(_sizzle, _lit && Time.time < _biteUntil ? SizzleVolume * _volume.Value : 0, step);
    }

    private void Draw(ParticleSystem jet)
    {
        var before = _flame.Count;
        _flame.Step(Time.deltaTime, _lit);
        if (before == 0 && _flame.Count == 0) return;
        for (var index = 0; index < _flame.Count; index++)
        {
            ref readonly var spark = ref _flame[index];
            var colour = spark.Colour;
            _particles[index] = new ParticleSystem.Particle
            {
                m_Position = UnityMeshes.Vector(spark.Position),
                m_StartSize = new Vector3((float)spark.Size, (float)spark.Size, (float)spark.Size),
                m_StartColor = new Color32((byte)(colour.X * 255), (byte)(colour.Y * 255), (byte)(colour.Z * 255), (byte)(spark.Alpha * 255)),
                // Longer than any frame: FlameJet ends a particle, not the system.
                m_Lifetime = 1,
                m_StartLifetime = 1,
            };
        }
        jet.SetParticles(_particles, _flame.Count);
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
