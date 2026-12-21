using System;

namespace DynamicDestruction.Pure.Walls;

public static class ToolMotion
{
    // Normalised travel from the animated palm to the original contact.
    public static double Press(double elapsed)
    {
        var t = Math.Min(1, Math.Max(0, (elapsed - 0.12) / 0.30));
        return t * t * (3 - 2 * t);
    }

    public static bool CanSeat(double elapsed, double driftSquared, bool samePanel, bool playing) =>
        playing && samePanel && elapsed <= 1.0 && driftSquared <= 0.18 * 0.18;
}
