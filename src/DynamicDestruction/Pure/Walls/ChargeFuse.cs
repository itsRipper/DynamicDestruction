namespace DynamicDestruction.Pure.Walls;

public enum ChargeRemoval
{
    Pending,
    Removed,
    Refused,
}

public enum FuseStep
{
    Burn,
    Blow,
    Defuse,
}

// A charge only goes off once it has left the inventory; one the game refuses to remove is defused.
public static class ChargeFuse
{
    // Without an answer for this long the host is gone, and the charge may well be too.
    public const float MaxOverrun = 5f;

    public static FuseStep Step(float now, float deadline, ChargeRemoval removal) => removal switch
    {
        ChargeRemoval.Refused => FuseStep.Defuse,
        ChargeRemoval.Pending => now < deadline + MaxOverrun ? FuseStep.Burn : FuseStep.Blow,
        _ => now < deadline ? FuseStep.Burn : FuseStep.Blow,
    };
}
