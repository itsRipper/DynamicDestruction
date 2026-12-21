using BepInEx.Logging;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure.Walls;
using DynamicDestruction.World;
using EFT;
using UnityEngine;

namespace DynamicDestruction.Diagnostics;

internal sealed class DevTools : IRaidFeature, IRaidTick
{
    private readonly ManualLogSource _log;
    private readonly Settings _settings;
    private readonly WallRuntime _walls;
    private Player? _player;

    public DevTools(ManualLogSource log, Settings settings, WallRuntime walls)
    {
        _log = log;
        _settings = settings;
        _walls = walls;
    }

    public void OnRaidStart(RaidScope raid)
    {
        if (!_settings.DevMode.Value || raid.IsHideout) return;
        _player = raid.MainPlayer;
        raid.OnEnd(() => _player = null);
        _log.LogInfo(TraceLine.Format("DD_DEV_READY", ("impact", _settings.ImpactKey.Value), ("dump", _settings.DumpKey.Value),
            ("position", _settings.LogPositionKey.Value)));
    }

    public void Tick(float deltaTime)
    {
        if (_player == null) return;
        if (_settings.ImpactKey.Value.IsDown()) ImpactAtCrosshair(_player);
        if (_settings.DumpKey.Value.IsDown()) _walls.Session?.Dump();
        if (_settings.LogPositionKey.Value.IsDown()) LogPosition(_player);
    }

    private void ImpactAtCrosshair(Player player)
    {
        if (player.CameraPosition == null) return;
        var eye = player.CameraPosition.position;
        if (!Physics.Raycast(eye, player.LookDirection, out var hit, 40f, SurfaceRules.ProbeLayers, QueryTriggerInteraction.Ignore)) return;
        var session = _walls.Session;
        var wall = session?.Contact(hit.point, hit.normal, hit.collider);
        if (wall == null) return;
        var point = wall.Frame.Project(UnityMeshes.Vec(hit.point));
        session!.ApplyImpact(wall, new WallImpact(point, 0, wall.NextImpact, ImpactSource.Aimed, 1), hit.point);
    }

    private void LogPosition(Player player)
    {
        var eye = player.CameraPosition != null ? player.CameraPosition.position : player.Position;
        _log.LogInfo(TraceLine.Format("DD_POS", ("pos", Vector(player.Position)), ("eye", Vector(eye)), ("look", Vector(player.LookDirection))));
    }

    private static string Vector(Vector3 v) => TraceLine.Value(v.x) + "," + TraceLine.Value(v.y) + "," + TraceLine.Value(v.z);
}
