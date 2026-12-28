using System;
using System.Reflection;
using BepInEx.Logging;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Pure.Debris;
using DynamicDestruction.Framework;
using DynamicDestruction.Network;
using DynamicDestruction.Pure.Walls;
using EFT;
using EFT.InputSystem;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace DynamicDestruction.World;

internal sealed class BreachingTools
{
    private readonly Player _player;
    private readonly WallSession _walls;
    private readonly Settings _settings;
    private readonly ManualLogSource _log;
    private readonly ToolInventory _inventory;
    private readonly BreachEffects _effects;
    private readonly DestructionAudio? _audio;
    private Vector3 _normal;
    private readonly ToolHands _hands;
    private readonly Il2CppStructArray<RaycastHit> _targetHits = new(32);
    private LiveWall? _pending, _placed, _waiting;
    private bool _pack;
    private float _waitUntil;
    private Vector3 _waitPoint;
    private EFT.InventoryLogic.Item? _brick;

    public void Pose()
    {
        if (_failed) return;
        try { _hands.Pose(); }
        catch (Exception error) { Fail(error); }
    }

    public void End()
    {
        if (_raid == this) _raid = null;
        Stow();
        _flame.Destroy();
        _prompt.Dispose();
        _cues.Destroy();
        try { _hands.Release(); }
        catch (Exception error) { _log.LogError(TraceLine.Format("DD_TOOL_FAILED", ("error", error))); }
    }
    private Vector3 _position;
    private float _deadline, _nextCut, _nextEffect, _progress;
    private static BreachingTools? _raid, _active;
    private EFT.InventoryLogic.Item? _equipped;
    private readonly TorchFlame _flame;
    private readonly BreachPrompt _prompt;
    // Set by the interaction menu or a quick slot: 1 places a TP-200, 2 a C4 satchel, on that door.
    private int _request;
    private EFT.Interactive.Door? _door;
    // The menu opens farther away than an arm's reach, and the look ray can catch the frame, a handle or
    // a neighbour first: a charge chosen from a door's menu goes on that door's leaf.
    private const float DoorReach = 2.2f;
    private const float WaitSeconds = 2f;
    private LiveWall? _stroke;
    private Vector3 _tip;
    private bool _trigger;
    private readonly ChargeCues _cues = new();

    public static void Install() => new TranslateCommandPatch().Enable();

    // Consume the player's bound use command before EFT forwards it to the other hand.
    private sealed class TranslateCommandPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.DeclaredMethod(typeof(GamePlayerOwner), nameof(GamePlayerOwner.TranslateCommand), new[] { typeof(ECommand) });

        [PatchPrefix]
        private static bool Prefix(GamePlayerOwner __instance, ECommand __0, ref InputNode.ETranslateResult __result) =>
            Translate(__instance, __0, ref __result);
    }

    private static bool Translate(GamePlayerOwner __instance, ECommand __0, ref InputNode.ETranslateResult __result)
    {
        var tools = _active;
        if (tools == null || tools._equipped == null || !ReferenceEquals(__instance.Player, tools._player)) return true;
        if (__0 == ECommand.Escape || __0 == ECommand.ToggleInventory)
        {
            tools._trigger = false;
            tools._stow = true;
            return true;
        }
        if (__0 == ECommand.EndShooting)
        {
            tools._trigger = false;
            tools._stroke = null;
            return true;
        }
        // The torch is a knife only to be held natively: no stab either.
        if (__0 == ECommand.ToggleAlternativeShooting)
        {
            __result = InputNode.ETranslateResult.BlockAll;
            return false;
        }
        if (__0 != ECommand.ToggleShooting) return true;
        tools._trigger = true;
        __result = InputNode.ETranslateResult.BlockAll;
        return false;
    }

    public static void PlaceFromQuickSlot(Player player, EFT.InventoryLogic.Item charge)
    {
        var tools = _raid;
        if (tools == null || tools._player != player || tools._placed != null || tools._pending != null || tools._waiting != null) return;
        tools._inventory.Prefer(charge);
        tools._request = charge.StringTemplateId == ToolIds.Pack ? 2 : 1;
    }

    private bool _stow;
    private void Stow()
    {
        if (_active == this) _active = null;
        _equipped = null;
        _stroke = null;
        _trigger = _stow = false;
        _flame.Set(false);
        if (_aimed != null) _aimed.localRotation = _aimRest;
        _aimed = null;
    }

    private Transform? _aimed;
    private Quaternion _aimRest;

    // The burner (+Z of the torch mesh, in line with the flame) turns from the held pose toward what the
    // crosshair is on, about the grip, so the flame lands where the cut is traced. The hold animation does
    // not key the mesh object, so the turn persists until it is set again.
    private void Aim(Transform mesh)
    {
        if (_aimed != mesh)
        {
            _aimed = mesh;
            _aimRest = mesh.localRotation;
        }
        var camera = _player.CameraPosition;
        if (camera == null || mesh.parent == null) return;
        var look = _player.LookDirection;
        var target = ToolPose.Target(camera.position, look, 1.5f, SurfaceRules.ProbeLayers, _player.PlayerBones?.RightPalm, _targetHits, out var hit)
            ? hit.point : camera.position + look * 1.2f;
        var rest = mesh.parent.rotation * _aimRest;
        var turn = Quaternion.RotateTowards(Quaternion.identity, Quaternion.FromToRotation(rest * Vector3.forward, target - mesh.position), 55f);
        mesh.rotation = Quaternion.Slerp(mesh.rotation, turn * rest, 1 - Mathf.Exp(-12f * Time.deltaTime));
    }

    private bool _failed;

    public BreachingTools(Player player, WallSession walls, Settings settings, ManualLogSource log, BreachEffects effects, DestructionAudio? audio)
    {
        _audio = audio;
        _flame = new TorchFlame(settings.DestructionVolume);
        _player = player;
        _walls = walls;
        _settings = settings;
        _log = log;
        _effects = effects;
        _inventory = new ToolInventory(player, log);
        _hands = new ToolHands(player);
        _raid = this;
        _prompt = new BreachPrompt(_inventory, (pack, door) =>
        {
            _request = pack ? 2 : 1;
            _door = door;
        });
    }

    public bool Hammer(Vector3 position, Vector3 normal, Collider collider)
    {
        if (_failed) return false;
        try
        {
            if (!_inventory.CanUse()) return false;
            var wall = _walls.Contact(position, normal, collider, allowDoor: true);
            if (wall == null) return false;
            // Every blow shows and sounds, also where the material holds (concrete, brick, metal).
            Cue(wall, BreachCue.Blow, position, normal);
            _walls.Strike(wall, position, normal, ImpactSource.Hammer, BreachCue.Blow);
            return true;
        }
        catch (Exception error)
        {
            Fail(error);
            return false;
        }
    }

    // Also for another co-op player's tool, whose hit reaches this machine as the host's wall event.
    public void Cue(LiveWall wall, BreachCue cue, Vector3 position, Vector3 normal)
    {
        switch (cue)
        {
            case BreachCue.Blow:
                _effects.Emit(wall, position, normal, BreachEffectKind.Opening);
                _audio?.Blow(DebrisProfile.For(wall.Definition.Debris).Material, position);
                break;
            case BreachCue.Torch:
                _effects.Emit(wall, position, normal, BreachEffectKind.Torch);
                break;
            case BreachCue.Charge:
                _effects.Emit(wall, position, normal, BreachEffectKind.Charge);
                break;
        }
    }

    public void Thud(Vector3 position) => _audio?.Blow(DebrisMaterial.Concrete, position);

    public void Swing(Vector3 position) => _audio?.Swing(position);

    public void Tick()
    {
        if (_failed) return;
        try
        {
            if (_placed != null)
            {
                _cues.Tick();
                var step = ChargeFuse.Step(Time.time, _deadline, _inventory.Removal);
                if (step == FuseStep.Burn) return;
                var panel = _placed;
                _placed = null;
                _cues.Stop();
                _hands.Release();
                if (step == FuseStep.Defuse) return;
                if (panel.DoorAnchor != null)
                {
                    // A charge on a door leaf rides along when the door swings during the fuse.
                    _position = panel.DoorAnchor.TransformPoint(_position);
                    _normal = panel.DoorAnchor.TransformDirection(_normal);
                }
                // Preparing: the host's outline arrived during the fuse (Reshape).
                if (panel.Status is WallStatus.Ready or WallStatus.Preparing && !panel.Collapsed)
                {
                    Cue(panel, BreachCue.Charge, _position, _normal);
                    _walls.Detonate(panel, _position, _normal, _pack);
                }
                return;
            }
            var charge = _pending != null || _waiting != null;
            if (!charge)
            {
                if (_request == 0) _door = null;
                _pack = _request == 2 || _settings.C4Key.Value.IsDown();
                charge = _pack || _request == 1 || _settings.TntKey.Value.IsDown();
                _request = 0;
            }
            var held = HeldTorch();
            if (!charge && _settings.TorchKey.Value.IsDown())
            {
                Toggle(held);
                return;
            }
            if (!charge)
            {
                if (held == null || _stow)
                {
                    if (_equipped != null) Stow();
                    return;
                }
                _equipped = held.Item;
                _active = this;
                var mesh = ToolSkins.Torch(held.ControllerGameObject);
                if (mesh != null)
                {
                    _flame.Attach(mesh);
                    Aim(mesh);
                }
                var cutting = _trigger && Time.timeScale > 0 && _inventory.CanUse() && _player.CameraPosition != null && !_player.IsSprintEnabled;
                _flame.Set(cutting);
                _flame.Tick();
                if (!cutting || Time.time < _nextCut) return;
                _nextCut = Time.time + 0.025f;
            }
            else
            {
                if (_equipped != null) Stow();
                if (Time.timeScale == 0 || !_inventory.CanUse() || _player.CameraPosition == null || _player.IsSprintEnabled)
                {
                    Cancel();
                    return;
                }
            }
            const int mask = SurfaceRules.ProbeLayers;
            var camera = _player.CameraPosition;
            if (camera == null) return;
            RaycastHit hit;
            if (charge && _door != null ? !DoorTarget(_door, camera.position, out hit) : !ToolPose.Target(camera.position, _player.LookDirection,
                charge ? 1.45f : 1.15f, mask, charge ? _player.PlayerBones?.LeftPalm : _player.PlayerBones?.RightPalm, _targetHits, out hit))
            {
                if (charge) Cancel();
                return;
            }
            if (!charge)
            {
                if (_stroke != null)
                {
                    // The first hole exposes a second object: do not start cutting it until a new stroke begins.
                    if (!_stroke.Owns(hit.collider) || (hit.point - _tip).sqrMagnitude < 0.0001f) return;
                }
            }
            var wall = _walls.Contact(hit.point, hit.normal, hit.collider, true,
                !charge ? null : _pack ? ImpactSource.Pack : ImpactSource.Charge);
            if (wall == null || !charge && _stroke != null && wall != _stroke) { if (charge) Cancel(); return; }
            if (_waiting != null && (Time.time > _waitUntil || _waiting != wall || (hit.point - _waitPoint).sqrMagnitude > 0.0324f))
            {
                Cancel();
                return;
            }
            var placement = !charge || _pending != null ? PlacementState.Granted :
                wall.Status == WallStatus.Ready ? _walls.Placement(wall, hit.point, hit.normal, _pack) : PlacementState.Waiting;
            if (placement == PlacementState.Refused)
            {
                Cancel();
                return;
            }
            if (wall.Status != WallStatus.Ready || placement == PlacementState.Waiting)
            {
                _walls.Prioritize(wall);
                if (charge && _waiting == null && _pending == null)
                {
                    _waiting = wall;
                    _waitPoint = hit.point;
                    _waitUntil = Time.time + WaitSeconds;
                }
                return;
            }
            _waiting = null;
            if (charge)
            {
                if (_pending == null)
                {
                    _brick = _inventory.ChargeItem(_pack);
                    if (_brick == null) { return; }
                    if (!_hands.Reach(_brick)) { Cancel(); return; }
                    _cues.Seat(_hands.Charge!, _pack);
                    _pending = wall;
                    _position = hit.point;
                    _normal = hit.normal;

                }
                if (!_hands.Press(_position, _normal, (hit.point - _position).sqrMagnitude,
                    wall == _pending && Vector3.Dot(_normal, hit.normal) > 0.9f, out _progress))
                {
                    Cancel();
                    return;
                }
                if (_progress < 1) return;
                if (_brick == null || !_walls.CanPlace(wall, _position, _pack) || !_inventory.TrySpendCharge(_brick))
                {
                    DetailLog.Source?.LogInfo(TraceLine.Format("DD_CHARGE", ("wall", wall.Id), ("state", "refused"), ("material", wall.Definition.Material),
                        ("fortified", WallMaterials.Fortified(wall.Definition))));
                    Cancel();
                    return;
                }
                _brick = null;
                _pending = null;
                _placed = wall;
                _deadline = Time.time + _settings.ChargeFuseSeconds.Value;
                _cues.Arm(_hands.Charge!, _deadline);
                _walls.PreviewCharge(wall, _position, _pack);
                if (wall.DoorAnchor != null)
                {
                    _hands.Attach(wall.DoorAnchor);
                    _position = wall.DoorAnchor.InverseTransformPoint(_position);
                    _normal = wall.DoorAnchor.InverseTransformDirection(_normal);
                }
                DetailLog.Source?.LogInfo(TraceLine.Format("DD_CHARGE", ("wall", wall.Id), ("state", "placed"), ("pack", _pack), ("frame", Time.frameCount)));
                return;
            }
            if (Time.time >= _nextEffect)
            {
                _effects.Emit(wall, hit.point, hit.normal, BreachEffectKind.Torch);
                _nextEffect = Time.time + 0.15f;
            }
            _flame.Bite();
            _walls.Strike(wall, hit.point, hit.normal, wall == _stroke ? ImpactSource.Trace : ImpactSource.Torch, BreachCue.Torch);
            _stroke = wall;
            _tip = hit.point;
        }
        catch (Exception error) { Fail(error); }
    }

    private Player.KnifeController? HeldTorch() =>
        _player.HandsController is Player.KnifeController knife && knife.Item?.StringTemplateId == ToolIds.Torch ? knife : null;

    // The torch is drawn and put away by EFT like any melee item; the key only asks for it.
    private void Toggle(Player.KnifeController? held)
    {
        if (!_inventory.CanUse() || _placed != null) return;
        if (held != null)
        {
            _player.TrySetLastEquippedWeapon();
            return;
        }
        var torch = _inventory.TorchItem();
        if (torch != null) _player.TryProceed(torch, _ => { }, true);
    }

    private bool DoorTarget(EFT.Interactive.Door door, Vector3 eye, out RaycastHit hit)
    {
        if (OnDoor(door, eye, _player.LookDirection, out hit)) return true;
        // Looking past the leaf: aim at its largest mesh collider.
        Collider? leaf = null;
        foreach (var shape in door.GetComponentsInChildren<MeshCollider>())
            if (shape.enabled && (leaf == null || shape.bounds.size.sqrMagnitude > leaf.bounds.size.sqrMagnitude)) leaf = shape;
        return leaf != null && OnDoor(door, eye, (leaf.bounds.center - eye).normalized, out hit);
    }

    private bool OnDoor(EFT.Interactive.Door door, Vector3 eye, Vector3 direction, out RaycastHit hit)
    {
        hit = default;
        var count = Physics.RaycastNonAlloc(eye, direction, _targetHits, DoorReach, SurfaceRules.ProbeLayers, QueryTriggerInteraction.Ignore);
        var best = float.PositiveInfinity;
        for (var i = 0; i < count; i++)
        {
            var candidate = _targetHits[i];
            if (candidate.distance >= best || candidate.collider is not MeshCollider ||
                candidate.collider.GetComponentInParent<EFT.Interactive.Door>() != door) continue;
            hit = candidate;
            best = candidate.distance;
        }
        return best < float.PositiveInfinity;
    }

    private void Cancel()
    {
        _door = null;
        _waiting = null;
        _pending = null;
        _brick = null;
        _walls.ForgetPlacement();
        Stow();
        _cues.Stop();
        _hands.Release();
    }

    private void Fail(Exception error)
    {
        _failed = true;
        End();
        _placed = null;
        _log.LogError(TraceLine.Format("DD_TOOL_FAILED", ("error", error)));
    }
}
