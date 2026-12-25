using Comfort.Common;
using DynamicDestruction.Pure.Walls;
using EFT;
using EFT.AssetsManager;
using EFT.InventoryLogic;
using UnityEngine;

namespace DynamicDestruction.World;

// EFT owns the hand skeleton and the interaction animation. Only the travelling charge
// belongs to this class. Never stop another interaction or remove a held item.
internal sealed class ToolHands
{
    private readonly Player _player;
    private Transform? _brick;
    private Collider?[]? _colliders;
    private float _start;
    private Vector3 _point, _normal;
    private float _travel;

    // Follow the animated palm after the normal update. Never move the character skeleton.
    public void Pose()
    {
        if (_brick != null && _travel < 1 && _player != null && _player.PlayerBones?.LeftPalm != null)
            ToolPose.Press(_brick, _player.PlayerBones.LeftPalm, _point, _normal, _travel);
    }

    public ToolHands(Player player) => _player = player;

    private bool Free()
    {
        var animator = _player.MovementContext?.PlayerAnimator?.AnimatedInteractions;
        return _player.HandsController != null && animator != null && animator.CanInteract && !animator.IsInteractionPlaying
            && _player.LeftHandController?.IsUsing == false && !_player.IsSprintEnabled;
    }

    // Native OnTakeItem calls CreateFromPool asynchronously. Do not request the animation
    // unless its raid pool is already available.
    private static bool Ready(Item item)
    {
        var factory = Singleton<ObjectsFactory>.Instance;
        if (factory == null || item.Prefab == null) return false;
        var pools = factory.GetPools(ObjectsFactory.PoolsCategory.Raid);
        return pools != null && pools.PoolsDictionary.TryGetValue(item.Prefab, out var data)
            && data.Source?.Task.Status == Il2CppSystem.Threading.Tasks.TaskStatus.RanToCompletion;
    }

    public bool Reach(Item item)
    {
        if (!Free() || !Ready(item) || _player.PlayerBones.LeftPalm == null) return false;
        _player.SetInteractInHands(EInteraction.ContainerClosePush);
        if (!_player.MovementContext.PlayerAnimator.AnimatedInteractions.IsInteractionPlaying) return false;
        _brick = Singleton<ObjectsFactory>.Instance.CreateFromPool<Transform>(item.Prefab);
        if (_brick == null) return false;
        _brick.SetParent(null, false);
        var colliders = _brick.GetComponentsInChildren<Collider>(true);
        _colliders = new Collider?[colliders.Length];
        for (var i = 0; i < colliders.Length; i++)
        {
            if (!colliders[i].enabled) continue;
            colliders[i].enabled = false;
            _colliders[i] = colliders[i];
        }
        _brick.gameObject.SetActive(true);
        _start = Time.time;
        return true;
    }

    public bool Press(Vector3 point, Vector3 normal, float driftSquared, bool samePanel, out float travel)
    {
        var elapsed = Time.time - _start;
        travel = (float)ToolMotion.Press(elapsed);
        var palm = _player.PlayerBones.LeftPalm;
        if (_brick == null || palm == null || !ToolMotion.CanSeat(elapsed, driftSquared, samePanel,
            _player.MovementContext.PlayerAnimator.AnimatedInteractions.IsInteractionPlaying)) return false;
        _point = point;
        _normal = normal;
        _travel = travel;
        ToolPose.Press(_brick, palm, point, normal, travel);
        return true;
    }

    public void Attach(Transform anchor) => _brick?.SetParent(anchor, true);

    public Transform? Charge => _brick;

    public void Release()
    {
        var brick = _brick;
        _brick = null;
        if (brick == null) return;
        if (_colliders != null)
            foreach (var collider in _colliders)
                if (collider != null) collider.enabled = true;
        _colliders = null;
        AssetPoolObject.ReturnToPool(brick.gameObject, true);
    }
}
