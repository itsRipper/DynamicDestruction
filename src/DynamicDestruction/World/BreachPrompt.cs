using System;
using DynamicDestruction.Framework;
using EFT;
using EFT.Interactive;
using EFT.UI;

namespace DynamicDestruction.World;

// "Place C4" / "Place TNT" in EFT's own interaction menu of a closed door, next to Open and Breach.
// Walls keep the placement keys: a menu on every wall was intrusive.
internal sealed class BreachPrompt
{
    private delegate void After(IInteractive __1, ref AvailableInteractionState __result);
    private static BreachPrompt? _active;

    private readonly ToolInventory _inventory;
    private readonly Action _placePack, _placeCharge;
    // The door whose menu was built last: the one the player is looking at when choosing an action.
    private EFT.Interactive.Door? _door;

    public static void Install(PatchSet patches) =>
        patches.Postfix(PatchSet.Method(typeof(InteractionContextHelper), nameof(InteractionContextHelper.GetAvailableActions),
            typeof(GamePlayerOwner), typeof(IInteractive)), new After(Door));

    public BreachPrompt(ToolInventory inventory, Action<bool, EFT.Interactive.Door?> place)
    {
        _inventory = inventory;
        _placePack = () => place(true, _door);
        _placeCharge = () => place(false, _door);
        _active = this;
    }

    private static void Door(IInteractive __1, ref AvailableInteractionState __result)
    {
        if (__1 is EFT.Interactive.Door { DoorState: EDoorState.Shut or EDoorState.Locked } door && __result?.Actions != null)
            _active?.Add(__result, door);
    }

    private void Add(AvailableInteractionState state, EFT.Interactive.Door door)
    {
        _door = door;
        var before = state.Actions.Count;
        if (_inventory.ChargeItem(true) != null) state.Actions.Add(new InteractionAction { Name = "Place C4", Action = _placePack });
        if (_inventory.ChargeItem(false) != null) state.Actions.Add(new InteractionAction { Name = "Place TNT", Action = _placeCharge });
        // A locked door without its key reports "Locked" instead of a menu; a charge does not need the key.
        if (before == 0 && state.Actions.Count > 0) state.Error = null;
    }

    public void Dispose()
    {
        if (_active == this) _active = null;
    }
}
