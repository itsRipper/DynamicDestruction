using System;
using System.Collections.Generic;
using BepInEx.Logging;
using DynamicDestruction.Framework;
using DynamicDestruction.Pure.Walls;
using EFT;
using EFT.InventoryLogic;

namespace DynamicDestruction.World;

internal sealed class ToolInventory
{
    private static readonly MongoID Torch = ToolIds.Torch;
    private static readonly MongoID Pack = ToolIds.Pack;
    private static readonly MongoID Brick = ToolIds.Brick;

    private readonly ManualLogSource _log;
    private readonly Player _player;
    private readonly HashSet<string> _spent = new(StringComparer.Ordinal);
    private readonly Func<Item, bool> _isTorch;
    private readonly Func<Item, bool> _isAvailableCharge, _isAvailablePack, _isPreferred;
    private string? _preferred;

    public ToolInventory(Player player, ManualLogSource log)
    {
        _log = log;
        _player = player;
        // Equipment searches recurse into unsearched bags too.
        _isTorch = item => item.TemplateId == Torch && _player.SearchController.IsItemKnown(item);
        _isAvailablePack = item => item.TemplateId == Pack && !_spent.Contains(item.Id) && _player.SearchController.IsItemKnown(item);
        _isAvailableCharge = item => item.TemplateId == Brick && !_spent.Contains(item.Id)
            && _player.SearchController.IsItemKnown(item);
        _isPreferred = item => item.Id == _preferred;
    }

    public bool CanUse() => _player != null && _player.IsYourPlayer && !_player.IsInventoryOpened
        && _player.HealthController?.IsAlive == true && _player.InventoryController?.Inventory?.Equipment != null
        && _player.SearchController != null;

    public Item? TorchItem() => CanUse() && _player.Equipment.TryFindItem(_isTorch, out var item) ? item : null;

    // The charge in the quick slot just used, so that this one is spent and not another in the same rig.
    public void Prefer(Item charge) => _preferred = charge.Id;

    public Item? ChargeItem(bool pack)
    {
        if (!CanUse()) return null;
        var available = pack ? _isAvailablePack : _isAvailableCharge;
        if (_preferred != null && _player.Equipment.TryFindItem(_isPreferred, out var preferred) && available(preferred)) return preferred;
        return _player.Equipment.TryFindItem(available, out var item) ? item : null;
    }

    // Of the charge spent last.
    public ChargeRemoval Removal { get; private set; }

    // The transaction can finish later (a Fika client asks the host), so a spent charge is blocked at once.
    public bool TrySpendCharge(Item item)
    {
        if (!ReferenceEquals(item, ChargeItem(item.TemplateId == Pack))) return false;
        var controller = _player.InventoryController;
        var removal = ItemManipulator.Discard(item, controller, simulate: true);
        if (removal.Failed)
        {
            _log.LogWarning(TraceLine.Format("DD_CHARGE_KEPT", ("item", item.Id), ("error", removal.Error)));
            return false;
        }
        _spent.Add(item.Id);
        Removal = ChargeRemoval.Pending;
        controller.TryRunNetworkTransaction(removal, result =>
        {
            Removal = result.Failed ? ChargeRemoval.Refused : ChargeRemoval.Removed;
            if (!result.Failed) return;
            _spent.Remove(item.Id);
            _log.LogWarning(TraceLine.Format("DD_CHARGE_KEPT", ("item", item.Id), ("error", result.Error)));
        });
        return Removal != ChargeRemoval.Refused;
    }
}
