using System;
using System.Collections.Generic;
using DynamicDestruction.Framework;
using EFT;
using EFT.InventoryLogic;

namespace DynamicDestruction.World;

internal sealed class ToolInventory
{
    private static readonly MongoID Torch = ToolIds.Torch;
    private static readonly MongoID Pack = ToolIds.Pack;
    private static readonly MongoID Brick = ToolIds.Brick;

    private readonly Player _player;
    private readonly HashSet<string> _spent = new(StringComparer.Ordinal);
    private readonly Func<Item, bool> _isTorch;
    private readonly Func<Item, bool> _isAvailableCharge, _isAvailablePack;

    public ToolInventory(Player player)
    {
        _player = player;
        // Equipment searches recurse into unsearched bags too.
        _isTorch = item => item.TemplateId == Torch && _player.SearchController.IsItemKnown(item);
        _isAvailablePack = item => item.TemplateId == Pack && !_spent.Contains(item.Id) && _player.SearchController.IsItemKnown(item);
        _isAvailableCharge = item => item.TemplateId == Brick && !_spent.Contains(item.Id)
            && _player.SearchController.IsItemKnown(item);
    }

    public bool CanUse() => _player != null && _player.IsYourPlayer && !_player.IsInventoryOpened
        && _player.HealthController?.IsAlive == true && _player.InventoryController?.Inventory?.Equipment != null
        && _player.SearchController != null;

    public Item? TorchItem() => CanUse() && _player.Equipment.TryFindItem(_isTorch, out var item) ? item : null;
    public Item? ChargeItem(bool pack) => CanUse() && _player.Equipment.TryFindItem(pack ? _isAvailablePack : _isAvailableCharge, out var item) ? item : null;

    // The brick stays in EFT's inventory. Dropping and picking it up preserves its ID.
    public bool TrySpendCharge(Item item) => ReferenceEquals(item, ChargeItem(item.TemplateId == Pack)) && _spent.Add(item.Id);
}
