using System;
using System.Reflection;
using BepInEx.Logging;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure.Walls;
using EFT;
using EFT.Ballistics;
using EFT.RocketLauncher;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace DynamicDestruction.World;

internal static class Explosions
{
    private static ManualLogSource? _log;
    private static bool _subscribed;

    // Blast radius is maxExplosionDistance; 0 for rockets, which have no such value.
    public static event Action<Vector3, ImpactSource, float>? Exploded;

    public static void Install(ManualLogSource log)
    {
        _log = log;
        // Rockets use their own volumetric model and never reach ExplosionSharedMethods.
        new RocketExplosionPatch().Enable();
    }

    public static void Uninstall() => Unsubscribe();

    private static void Subscribe()
    {
        if (_subscribed) return;
        ExplosionSharedMethods.OnExplosion += OnSharedExplosion;
        _subscribed = true;
    }

    private static void Unsubscribe()
    {
        if (!_subscribed) return;
        ExplosionSharedMethods.OnExplosion -= OnSharedExplosion;
        _subscribed = false;
    }

    private static void OnSharedExplosion(Vector3 position, float maxExplosionDistance, int thrower)
    {
        Raise(position, ImpactSource.Explosion, maxExplosionDistance);
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_EXPLOSION",
            ("pos", Format(position)), ("maxDist", maxExplosionDistance), ("frame", Time.frameCount)));
    }

    private sealed class RocketExplosionPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.DeclaredMethod(typeof(RocketProjectile), nameof(RocketProjectile.RocketTick));

        [PatchPrefix]
        private static void Prefix(RocketProjectile __instance, out bool __state) => __state = __instance._isLaunched;

        // Explosion() is inlined into RocketTick. The tick that detonates sets the coroutine and ends the flight.
        [PatchPostfix]
        private static void Postfix(RocketProjectile __instance, bool __state)
        {
            if (__state && !__instance._isLaunched && __instance._explosionCoroutine != null) OnRocketExplosion(__instance);
        }
    }

    private static void OnRocketExplosion(RocketProjectile rocket)
    {
        var shot = rocket._rocketShot;
        var point = shot?.HitPoint ?? Vector3.zero;
        if (point == Vector3.zero || !(point.sqrMagnitude < float.PositiveInfinity)) point = rocket.transform.position;
        else if (shot != null && shot.HitNormal.sqrMagnitude > 0.5f)
            point += shot.HitNormal.normalized * 0.06f;
        if (_subscribed && point.sqrMagnitude < float.PositiveInfinity) Raise(point, ImpactSource.Rocket, 0f);
        var collider = shot?.HittedBallisticCollider;
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_ROCKET_EXPLOSION",
            ("pos", Format(point)), ("hit", shot == null ? "none" : Format(shot.HitPoint)),
            ("normal", shot == null ? "none" : Format(shot.HitNormal)),
            ("collider", collider == null ? "none" : collider.name),
            ("material", collider == null ? "none" : collider.TypeOfMaterial.ToString()),
            ("frame", Time.frameCount)));
    }

    private static void Raise(Vector3 position, ImpactSource source, float blastRadius)
    {
        // Never throw into EFT's explosion code.
        try { Exploded?.Invoke(position, source, blastRadius); }
        catch (Exception exception) { _log?.LogError(TraceLine.Format("DD_IMPACT_FAILED", ("source", source), ("error", exception.Message))); }
    }

    private static string Format(Vector3 v) =>
        TraceLine.Value(v.x) + "," + TraceLine.Value(v.y) + "," + TraceLine.Value(v.z);

    // The static event outlives raids; subscribe only while a raid scope exists.
    internal sealed class RaidFeature : IRaidFeature
    {
        public void OnRaidStart(RaidScope raid)
        {
            if (raid.IsHideout) return;
            Subscribe();
            raid.OnEnd(Unsubscribe);
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_RAID", ("location", raid.World.LocationId)));
        }
    }
}
