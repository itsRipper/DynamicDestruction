using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace DynamicDestruction.World;

// C4 and TNT in EFT's quick slots: bound like any other item from the rig or pockets, and the slot's key places them.
internal static class ChargeQuickSlots
{
    public static void Install()
    {
        new BindablePatch().Enable();
        new UsePatch().Enable();
        new ViewPatch().Enable();
    }

    private static bool IsCharge(Item? item) => item?.StringTemplateId is ToolIds.Brick or ToolIds.Pack;

    // EFT also asks this when an item leaves its place, to empty the quick slot: false for a charge that is gone.
    private static bool AtBindablePlace(InventoryController controller, Item item)
    {
        var place = item.CurrentAddress?.Container?.ParentItem?.CurrentAddress?.Container;
        if (place == null) return false;
        foreach (var type in Inventory.FastAccessSlots)
            if (controller.Inventory.Equipment.GetSlot(type)?.Pointer == place.Pointer) return controller.Examined(item);
        return false;
    }

    private sealed class BindablePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.DeclaredMethod(typeof(InventoryController), nameof(InventoryController.IsAtBindablePlace), new[] { typeof(Item) });

        [PatchPostfix]
        private static void Postfix(InventoryController __instance, Item __0, ref bool __result)
        {
            if (!__result && IsCharge(__0)) __result = AtBindablePlace(__instance, __0);
        }
    }

    private sealed class UsePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(Player), nameof(Player.SetQuickSlotItem),
            new[] { typeof(EBoundItem), typeof(Callback<IHandsController>) });

        // EFT has no hands animation for a charge, so it must not try to equip one. The input layer's callback does nothing.
        [PatchPrefix]
        private static bool Prefix(Player __instance, EBoundItem __0)
        {
            var item = __instance.InventoryController.Inventory.FastAccess.GetBoundItem(__0);
            if (!IsCharge(item)) return true;
            BreachingTools.PlaceFromQuickSlot(__instance, item!);
            return false;
        }
    }

    // The TP-200 is a lubricant to EFT, with a resource of 0/0 that the hotbar would show.
    private sealed class ViewPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(QuickSlotItemView), nameof(QuickSlotItemView.NewQuickSlotItemView),
            new[] { typeof(Item), typeof(EBoundItem), typeof(ItemRotation), typeof(InventoryController), typeof(ItemUiContext) });

        [PatchPostfix]
        private static void Postfix(QuickSlotItemView __instance, Item __0)
        {
            if (IsCharge(__0)) __instance._resourceValue.gameObject.SetActive(false);
        }
    }
}
