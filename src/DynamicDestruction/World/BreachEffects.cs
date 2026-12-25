using System;
using System.Collections.Generic;
using BepInEx.Logging;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure.Debris;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using Comfort.Common;
using EFT.Ballistics;
using UnityEngine;
using Effects = Il2CppSystems.Effects.Effects;

namespace DynamicDestruction.World;

internal enum BreachEffectKind { Opening, Collapse, Torch, Charge }

internal sealed class BreachEffects
{
    private int _frame;
    private int _queued;

    private readonly ManualLogSource _log;
    private bool _disabled;
    private readonly List<(LiveWall Wall, int Revision, Vector3 Point, Vector3 Normal, float At)> _dust = new(24);
    private Effects.Effect.ParticleSys? _dustGrey, _dustWhite;

    public BreachEffects(ManualLogSource log) => _log = log;

    public void Opening(LiveWall wall, List<ConvexPolygon2> holes)
    {
        if (wall.LastBlast is not Vector3 blast || holes.Count == 0) return;
        var world = UnityMeshes.Vec(blast);
        var back = wall.Frame.Depth(world) > wall.Definition.Thickness * 0.5;
        var normal = UnityMeshes.Vector(wall.Frame.Normal) * (back ? 1 : -1);
        var point = wall.Frame.Project(world);
        var closest = double.MaxValue;
        var centre = point;
        var piece = holes[0];
        foreach (var hole in holes)
        {
            var candidate = WallState.Centre(hole);
            var distance = (candidate - point).Length;
            if (distance >= closest) continue;
            closest = distance;
            centre = candidate;
            piece = hole;
        }
        if (_disabled) return;
        var face = wall.Frame.World(centre, back ? wall.Definition.Thickness : 0);
        Emit(wall, UnityMeshes.Vector(face), normal, wall.Collapsed ? BreachEffectKind.Collapse : BreachEffectKind.Opening);
        if (wall.Definition.Material is "metal_thick" or "metal_thin" || _dust.Count > 20) return;

        var (low, high) = piece.Bounds();
        for (var n = 0; n < 6 && _dust.Count < 20; n++)
        {
            var along = new Point2(low.U + (high.U - low.U) * (0.15 + 0.7 * (n * 0.37 % 1)), high.V - 0.03);
            var at = wall.Frame.World(along, wall.Definition.Thickness * 0.5);
            _dust.Add((wall, wall.AppliedRevision, UnityMeshes.Vector(at), Vector3.down, Time.time + 0.6f + n * 0.55f));
        }

        // Follow the exposed outline. Skip internal edges between overlapping fracture pieces.
        var added = 0;
        for (var i = 0; i < piece.Count && added < 4; i++)
        {
            var edge = (piece[i] + piece[(i + 1) % piece.Count]) * 0.5;
            var inside = false;
            foreach (var other in holes)
                if (other != piece && other.Contains(edge)) { inside = true; break; }
            if (inside) continue;
            var far = (added & 1) == 0;
            var position = wall.Frame.World(edge, far != back ? wall.Definition.Thickness : 0);
            var axis = far ? -normal : normal;
            _dust.Add((wall, wall.AppliedRevision, UnityMeshes.Vector(position), axis, Time.time + 0.08f + added * added * 0.15f));
            added++;
        }
    }

    public void Puff(Vector3 point, DebrisMaterial material)
    {
        if (_disabled || material == DebrisMaterial.Metal) return;
        try
        {
            var camera = Camera.main;
            if (camera == null) return;
            var distance = Vector3.Distance(camera.transform.position, point);
            if (distance > 35) return;
            var particle = material == DebrisMaterial.Plaster ? _dustWhite : _dustGrey;
            if (particle?.Particle != null) particle.Emit(point, Vector3.up, distance);
        }
        catch (Exception error) { Disable(error); }
    }

    public void Tick()
    {
        if (_dust.Count == 0) return;
        try
        {
            var now = Time.time;
            for (var i = _dust.Count - 1; i >= 0; i--)
            {
                var puff = _dust[i];
                if (now < puff.At) continue;
                _dust.RemoveAt(i);
                if (now - puff.At > 0.4f || puff.Wall.Status != WallStatus.Ready || puff.Wall.State.Revision != puff.Revision) continue;
                var camera = Camera.main;
                if (camera == null) continue;
                var distance = Vector3.Distance(camera.transform.position, puff.Point);
                if (distance > 35) continue;
                var particle = puff.Wall.Definition.Material == "plaster" ? _dustWhite : _dustGrey;
                if (particle?.Particle != null) particle.Emit(puff.Point, puff.Normal, distance);
                break;
            }
        }
        catch (Exception error) { Disable(error); }
    }

    public void Emit(LiveWall wall, Vector3 point, Vector3 normal, BreachEffectKind kind)
    {
        if (_disabled) return;
        try
        {
            if (TryEmit(point, normal, wall.Definition.Material, kind) && kind != BreachEffectKind.Torch)
                DetailLog.Source?.LogInfo(TraceLine.Format("DD_EFFECT", ("wall", wall.Id), ("queued", kind), ("material", wall.Definition.Material)));
        }
        catch (Exception error) { Disable(error); }
    }

    private void Disable(Exception error)
    {
        _disabled = true;
        _dust.Clear();
        _log.LogError(TraceLine.Format("DD_EFFECT_FAILED", ("error", error)));
    }

    private bool TryEmit(Vector3 position, Vector3 normal, string material, BreachEffectKind kind)
    {
        // EFT drains only the first ten requests per frame and discards the rest.
        if (_frame != Time.frameCount)
        {
            _frame = Time.frameCount;
            _queued = 0;
        }
        if (_queued >= 4 || !Singleton<Effects>.Instantiated) return false;
        var effects = Singleton<Effects>.Instance;
        if (effects == null || !effects.isActiveAndEnabled) return false;

        var type = kind == BreachEffectKind.Torch ? MaterialType.MetalThin : material switch
        {
            "wood" => MaterialType.WoodThick,
            "plaster" => MaterialType.GenericSoft,
            "metal" or "metal_thin" => MaterialType.MetalThin,
            "metal_thick" => MaterialType.MetalThick,
            "brick" => MaterialType.Stone,
            _ => MaterialType.Concrete
        };

        // Match InitDictionaryAndNames' first entry per material. Emit(material, ...) forces decals.
        foreach (var effect in effects.EffectsArray)
        {
            if (kind == BreachEffectKind.Charge && effect.Name == "Grenade")
            {
                effects.AddEffectEmit(effect, position, normal, -normal, null, withDecal: false, isGrenade: true);
                _queued++;
                return true;
            }
            if (kind == BreachEffectKind.Charge || effect.MaterialTypes == null) continue;
            foreach (var candidate in effect.MaterialTypes)
            {
                if (candidate != type) continue;
                if (kind != BreachEffectKind.Torch && (material == "plaster" ? _dustWhite : _dustGrey) == null)
                {
                    foreach (var particle in effect.Particles)
                    {
                        if (particle.Particle == null) continue;
                        var name = particle.Particle.gameObject.name;
                        if (name == "Effect Dust Splash") _dustGrey = particle;
                        if (name == "Effect Dust Splash white") _dustWhite = particle;
                    }
                }
                var volume = kind switch
                {
                    BreachEffectKind.Opening => 0.75f,
                    // The torch has its own burner and sizzle (TorchFlame); EFT's thin-metal impact read as hitting.
                    BreachEffectKind.Torch => 0f,
                    _ => 1f
                };
                effects.AddEffectEmit(effect, position, normal, -normal, null, withDecal: false, volume: volume);
                _queued++;
                return true;
            }
        }
        return false;
    }
}
