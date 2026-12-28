using System;
using System.Reflection;
using AnimationSystem;
using BepInEx.Logging;
using Comfort.Common;
using Diz.DependencyManager;
using Diz.Resources;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace DynamicDestruction.World;

// The S-9 in hands: a raised two-handed carry and an overhead slam on the S-9's own rig. The grip is the
// Dead Blow's still hold, moved through key poses; each hand turns about the round handle and the upper hand
// slides down towards the lower one. The wall is struck when the head lands.
// EFT's sledgehammers carry that hold at the waist (head 46 degrees below eye level, out of view) and swing
// on the body animator's Tagilla layers, which bend the spine until the first-person camera is inside the
// chest when looking down.
// The key poses come from a model of the Dead Blow capture's arms (shoulders, 0.30 + 0.25 m limbs, EFT's
// bend-goal elbow rule): every pose keeps both hands within 0.6 m of their shoulders and the wrists within
// about 50 degrees of the hold's. Moving the hold rigidly bent the wrists by up to 150 degrees.
internal static class HammerSlam
{
    private const string PoseBundle = "assets/content/weapons/hultafors/client_assets.bundle";
    private const string PoseClip = "Attack_Down";
    private const string Weapon = "Weapon_root/Weapon_root_anim/weapon";
    // The hit lands where the Dead Blow's lands (FiringBullet at 0.319 of its 1.3 s Attack_Down).
    private const float Lift = 0.28f, ImpactAt = 0.415f, Settle = 0.52f, Length = 0.95f, HoldIn = 0.4f, Reach = 1.9f;
    // The swing sound peaks 0.19 s after it starts.
    private const float WhooshAt = ImpactAt - 0.19f;
    private const int StrikeMask = (1 << 12) | (1 << 30) | (1 << 18);
    // Camera_animated in the Weapon_root frame of the S-9 rig (x right, -y forward, z up), from the rig capture.
    private static readonly Vector3 Eye = new(-0.091f, -0.065f, 0.090f);

    // Carry, wind-up (head back beside the left of the head), mid-swing (head high, coming over), impact
    // (head below and just left of the crosshair). From the eye: the right palm, the shaft direction, the
    // hold's roll about the shaft (degrees), each hand's turn about the handle and the upper hand's slide.
    private static readonly Vector3[] KeyPalm =
        { new(0.200f, -0.320f, -0.300f), new(-0.004f, -0.201f, -0.196f), new(-0.054f, -0.376f, -0.185f), new(0.195f, -0.305f, -0.113f) };
    private static readonly Vector3[] KeyShaft =
        { new(-0.768f, -0.384f, 0.512f), new(-0.781f, 0.079f, 0.620f), new(-0.574f, -0.237f, 0.784f), new(-0.700f, -0.670f, -0.247f) };
    private static readonly float[] KeyRoll = { 0f, -23.4f, -8.0f, 90.3f };
    private static readonly float[] KeyRightTurn = { 0f, 13.7f, 3.7f, 3.0f };
    private static readonly float[] KeyLeftTurn = { 0f, 21.5f, -17.8f, -60.0f };
    private static readonly float[] KeySlide = { 0f, 0.156f, 0.165f, 0.216f };
    // While swinging, the elbows turn towards points below and outside the shoulders. The hold's goals
    // (low behind the right hip, far left) flip the elbow plane when a raised hand passes their line.
    private static readonly Vector3 RightGoal = new(0.356f, 0.267f, -0.536f), LeftGoal = new(-0.404f, 0.238f, -0.470f);

    private static readonly string[] BodyMarkers =
        { "weapon_LCollarbone_marker", "weapon_RCollarbone_marker", "weapon_vest_IK_marker", "Bend_Goal_Left", "Bend_Goal_Right" };
    private const int LeftGoalMarker = 3, RightGoalMarker = 4;
    private static readonly string[] RightHand = { "weapon_R_IK_marker", "weapon_R_hand_marker" };
    private static readonly string[] LeftHand = { "weapon_L_IK_marker", "weapon_L_hand_marker" };

    private static ManualLogSource? _log;
    private static DependencyGraph<IEasyBundle>.Token? _retained;
    private static AnimationClip? _pose;
    private static Player? _player;
    private static Player.KnifeController? _knife, _unavailable;
    private static Animator? _rig;
    private static Transform? _weapon, _head, _palm;
    private static readonly Transform?[] _markers = new Transform?[BodyMarkers.Length];
    private static readonly Transform?[] _right = new Transform?[RightHand.Length], _left = new Transform?[LeftHand.Length];
    private static readonly Vector3[] _markerPosition = new Vector3[BodyMarkers.Length];
    private static readonly Quaternion[] _markerRotation = new Quaternion[BodyMarkers.Length];
    private static Transform[] _bones = Array.Empty<Transform>();
    private static Vector3[] _position = Array.Empty<Vector3>(), _scale = Array.Empty<Vector3>();
    private static Quaternion[] _rotation = Array.Empty<Quaternion>();
    private static float _started = -1, _drawn, _quietUntil;
    private static bool _struck, _whooshed;

    public static Func<Vector3, Vector3, Collider, bool>? Hit;
    public static Action<Vector3>? Thud, Whoosh;

    public static bool Busy => _started >= 0;

    public static void Install(ManualLogSource log)
    {
        _log = log;
        new LateUpdatePatch().Enable();
        new PlayClipInternalPatch().Enable();
    }

    private sealed class LateUpdatePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(Player), nameof(Player.LateUpdate));

        [PatchPrefix]
        private static void Prefix(Player __instance) => AfterAnimators(__instance);
    }

    private sealed class PlayClipInternalPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(BaseSoundPlayer), nameof(BaseSoundPlayer.PlayClipInternal));

        [PatchPrefix]
        private static bool Prefix(BaseSoundPlayer __instance) => NoKnifeSound(__instance);
    }

    public static void Begin(Player player)
    {
        _player = player;
        _retained ??= Singleton<ObjectsFactory>.Instance.EasyAssets.System.Retain(PoseBundle);
    }

    public static void End()
    {
        Release();
        _player = null;
        _unavailable = null;
        _rig = null;
        _weapon = _head = _palm = null;
        Array.Clear(_markers, 0, _markers.Length);
        Array.Clear(_right, 0, _right.Length);
        Array.Clear(_left, 0, _left.Length);
        _bones = Array.Empty<Transform>();
        _retained?.Release();
        _retained = null;
        _pose = null;
    }

    public static bool Start(Player.KnifeController knife)
    {
        if (_player == null || knife != _knife || Busy) return false;
        _started = Time.time;
        // The axe's kick states run past the slam and keep firing their swing sounds.
        _quietUntil = _started + Length + 0.5f;
        _struck = _whooshed = false;
        return true;
    }

    // Skipping the original is intended: the S-9 is an axe to EFT, and the axe's swing sounds play from
    // the kick states under the slam. The slam has its own swing and blow sounds.
    private static bool NoKnifeSound(BaseSoundPlayer __instance)
    {
        if (_rig == null || Time.time >= _quietUntil) return true;
        var own = _rig.transform;
        var player = __instance.transform;
        return !(player == own || player.IsChildOf(own) || own.IsChildOf(player));
    }

    private static string? Prepare(Player.KnifeController knife)
    {
        _pose ??= FindPose();
        if (_pose == null) return "pose_clip_not_loaded";
        if ((_player!.ArmsAnimatorCommon as UnityAnimatorWrapper)?.Animator is not { } rig) return "no_rig_animator";
        if (rig != _rig)
        {
            var weapon = rig.transform.Find(Weapon);
            if (weapon == null) return "no_weapon_node";
            var head = weapon.Find("bone_mele");
            var palm = weapon.Find(RightHand[0]);
            var left = weapon.Find(LeftHand[0]);
            if (head == null || palm == null || left == null) return "no_grip_nodes";
            for (var i = 0; i < BodyMarkers.Length; i++) _markers[i] = weapon.Find(BodyMarkers[i]);
            for (var i = 0; i < RightHand.Length; i++) _right[i] = weapon.Find(RightHand[i]);
            for (var i = 0; i < LeftHand.Length; i++) _left[i] = weapon.Find(LeftHand[i]);
            _weapon = weapon;
            _head = head;
            _palm = palm;
            _bones = rig.GetComponentsInChildren<Transform>(true);
            _position = new Vector3[_bones.Length];
            _scale = new Vector3[_bones.Length];
            _rotation = new Quaternion[_bones.Length];
            _rig = rig;
        }
        _knife = knife;
        return null;
    }

    private static AnimationClip? FindPose()
    {
        if (!Singleton<ObjectsFactory>.Instance.EasyAssets.System.Nodes.TryGetValue(PoseBundle, out var node)) return null;
        var bundle = node.Data;
        if (bundle.LoadState.Value != ELoadState.Loaded) return null;
        foreach (var asset in bundle.Assets)
            if (asset is AnimationClip clip && clip.name == PoseClip) return clip;
        return null;
    }

    // Player.LateUpdate is the first point after Unity's animator pass and before EFT's IK, fingers and
    // procedural animation (VisualPass), so the pose is read like the rig's own animation.
    private static void AfterAnimators(Player player)
    {
        // Runs for every bot too; comparing pointers spares them Unity's native comparison.
        if (_player is null || player.Pointer != _player.Pointer || _player == null) return;
        if (_player.HandsController is not Player.KnifeController knife || knife.Item?.StringTemplateId != ToolIds.Hammer)
        {
            if (_knife != null) Release();
            return;
        }
        if (knife != _knife)
        {
            Release();
            if (knife == _unavailable) return;
            var reason = Prepare(knife);
            if (reason != null)
            {
                // The pose bundle loads in the background after raid start; try again next frame.
                if (reason == "pose_clip_not_loaded") return;
                _unavailable = knife;
                _log?.LogWarning(TraceLine.Format("DD_SLAM_UNAVAILABLE", ("reason", reason)));
                return;
            }
            _drawn = Time.time;
        }
        var time = Busy ? Time.time - _started : 0f;
        if (time >= Length)
        {
            _started = -1;
            time = 0f;
        }
        Hold(Mathf.Clamp01((Time.time - _drawn) / HoldIn), time);
        if (!Busy) return;
        if (!_whooshed && time >= WhooshAt)
        {
            _whooshed = true;
            Whoosh?.Invoke(_player.CameraPosition.position + _player.LookDirection * 0.5f);
        }
        if (!_struck && time >= ImpactAt)
        {
            _struck = true;
            Strike();
        }
    }

    private static void Hold(float weight, float time)
    {
        if (weight < 1f)
            for (var i = 0; i < _bones.Length; i++)
            {
                _position[i] = _bones[i].localPosition;
                _rotation[i] = _bones[i].localRotation;
                _scale[i] = _bones[i].localScale;
            }
        _pose!.SampleAnimation(_rig!.gameObject, 0f);
        Place(time);
        if (weight >= 1f) return;
        for (var i = 0; i < _bones.Length; i++)
        {
            var bone = _bones[i];
            bone.localPosition = Vector3.LerpUnclamped(_position[i], bone.localPosition, weight);
            bone.localRotation = Quaternion.Slerp(_rotation[i], bone.localRotation, weight);
            bone.localScale = Vector3.LerpUnclamped(_scale[i], bone.localScale, weight);
        }
    }

    // Key poses either side of the time and the way between them: the lift slows into the wind-up, the
    // blow accelerates through mid-swing into the impact, the recovery eases back to the carry.
    private static void Phase(float time, out int from, out int to, out float u, out float swing)
    {
        if (time < Lift)
        {
            var x = time / Lift;
            (from, to, u, swing) = (0, 1, 1 - (1 - x) * (1 - x), x);
            return;
        }
        if (time < ImpactAt)
        {
            var x = (time - Lift) / (ImpactAt - Lift);
            var s = x * x;
            (from, to, u, swing) = s < 0.5f ? (1, 2, 2 * s, 1f) : (2, 3, 2 * s - 1, 1f);
            return;
        }
        if (time < Settle)
        {
            (from, to, u, swing) = (3, 3, 0f, 1f);
            return;
        }
        var y = Mathf.Clamp01((time - Settle) / (Length - Settle));
        (from, to, u, swing) = (3, 0, y * y * (3 - 2 * y), 1 - y);
    }

    private static Quaternion Turn(int key, Quaternion from)
    {
        var shaft = KeyShaft[key];
        // The head's faces swing in the plane of the shaft and the camera's right axis, then roll.
        return Quaternion.AngleAxis(KeyRoll[key], shaft) *
               Quaternion.LookRotation(shaft, Vector3.Cross(shaft, Vector3.right)) * Quaternion.Inverse(from);
    }

    private static void Place(float time)
    {
        Phase(time, out var a, out var b, out var u, out var swing);
        var weapon = _weapon!;
        for (var i = 0; i < _markers.Length; i++)
        {
            if (_markers[i] == null) continue;
            _markerPosition[i] = _markers[i]!.position;
            _markerRotation[i] = _markers[i]!.rotation;
        }
        var rotation = weapon.localRotation;
        var head = rotation * _head!.localRotation;
        var from = Quaternion.LookRotation(head * Vector3.forward, head * Vector3.up);
        var turn = Quaternion.Slerp(Turn(a, from), Turn(b, from), u);
        var palm = Eye + Vector3.Lerp(KeyPalm[a], KeyPalm[b], u);
        weapon.localRotation = turn * rotation;
        weapon.localPosition = palm - turn * (rotation * _palm!.localPosition);

        // Hands turn about the handle's axis (bone_mele's z) and the upper hand slides down it, in the
        // weapon's own frame: the hands hierarchy above it can carry EFT's FOV depth scale.
        var axis = _head.localRotation * Vector3.forward;
        var centre = _head.localPosition;
        Grip(_right, axis, centre, Mathf.Lerp(KeyRightTurn[a], KeyRightTurn[b], u), 0f);
        Grip(_left, axis, centre, Mathf.Lerp(KeyLeftTurn[a], KeyLeftTurn[b], u), Mathf.Lerp(KeySlide[a], KeySlide[b], u));

        for (var i = 0; i < _markers.Length; i++)
            _markers[i]?.SetPositionAndRotation(_markerPosition[i], _markerRotation[i]);
        if (swing <= 0f) return;
        var frame = weapon.parent;
        Goal(LeftGoalMarker, frame.TransformPoint(Eye + LeftGoal), swing);
        Goal(RightGoalMarker, frame.TransformPoint(Eye + RightGoal), swing);
    }

    private static void Grip(Transform?[] hand, Vector3 axis, Vector3 centre, float degrees, float slide)
    {
        var spin = Quaternion.AngleAxis(degrees, axis);
        foreach (var marker in hand)
        {
            if (marker == null) continue;
            marker.localPosition = centre + spin * (marker.localPosition - axis * slide - centre);
            marker.localRotation = spin * marker.localRotation;
        }
    }

    private static void Goal(int index, Vector3 target, float weight)
    {
        var goal = _markers[index];
        if (goal != null) goal.position = Vector3.Lerp(goal.position, target, weight);
    }

    private static void Strike()
    {
        var origin = _player!.CameraPosition.position;
        var look = _player.LookDirection;
        var handled = false;
        var surface = false;
        if (Physics.Raycast(origin, look, out var hit, Reach, StrikeMask, QueryTriggerInteraction.Ignore))
        {
            surface = true;
            handled = Hit?.Invoke(hit.point, hit.normal, hit.collider) ?? false;
            if (!handled) Thud?.Invoke(hit.point);
        }
        var frame = _weapon!.parent;
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_SLAM", ("surface", surface), ("breakable", handled),
            ("headFromEye", frame.InverseTransformPoint(_head!.position) - Eye),
            ("rightFromEye", frame.InverseTransformPoint(_right[0]!.position) - Eye),
            ("leftFromEye", frame.InverseTransformPoint(_left[0]!.position) - Eye)));
    }

    private static void Release()
    {
        _started = -1;
        _quietUntil = 0;
        _knife = null;
    }
}
