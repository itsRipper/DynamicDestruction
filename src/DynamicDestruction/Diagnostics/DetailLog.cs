using BepInEx.Logging;

namespace DynamicDestruction.Diagnostics;

// Per-event lines (walls, cuts, effects) for troubleshooting. Null unless Diagnostics/DetailedLogging is on, so callers
// write DetailLog.Source?.LogInfo(...) and the line is not even formatted for end users.
internal static class DetailLog
{
    public static ManualLogSource? Source { get; set; }
}
