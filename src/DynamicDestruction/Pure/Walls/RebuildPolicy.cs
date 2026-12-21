namespace DynamicDestruction.Pure.Walls;

public static class RebuildPolicy
{
    // A finished cut is published while it still matches the wall. While one torch stroke or one series of
    // blasts keeps changing the wall, an older revision is still shown as a step towards the latest; a reset,
    // a failed wall or a change to another kind of source discards it.
    public static bool Publishable(bool ready, int built, int current, int builtEpoch, int currentEpoch, bool continued)
    {
        if (!ready || builtEpoch != currentEpoch) return false;
        return built == current || built < current && continued;
    }
}
