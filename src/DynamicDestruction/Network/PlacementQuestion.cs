namespace DynamicDestruction.Network;

internal enum PlacementState
{
    Waiting,
    Granted,
    Refused,
}

// A client's question whether the host can blow up the surface a charge is about to go on. Asked before the charge
// is used up, so a host without this mod, or one that cannot find the surface, never costs the player a charge.
internal sealed class PlacementQuestion
{
    private int _last;

    // 0: nothing asked.
    internal int Number { get; private set; }
    internal PlacementState State { get; private set; }
    // The host's wall for the granted charge; its detonation names it.
    internal string WallId { get; private set; } = "";

    internal int Ask()
    {
        State = PlacementState.Waiting;
        WallId = "";
        return Number = ++_last;
    }

    // An answer to an abandoned question is ignored.
    internal void Take(PlacementAnswer answer)
    {
        if (Number == 0 || answer.Question != Number || State != PlacementState.Waiting) return;
        WallId = answer.WallId;
        State = answer.WallId.Length == 0 ? PlacementState.Refused : PlacementState.Granted;
    }

    // A grant is good for one charge: the next one asks again. The wall's name stays for the detonation.
    internal PlacementState Collect()
    {
        if (State != PlacementState.Waiting) Forget();
        return State;
    }

    internal void Forget() => Number = 0;
}
