namespace DynamicDestruction.Pure.Culling;

// A hole that left the screen stays active for HoldSeconds, so rooms behind it are loaded before it turns into view again.
public sealed class ViewHold
{
    public const double HoldSeconds = 1.5;
    // Within this distance (m) a hole always counts as seen.
    public const double NearDistance = 4.0;

    private double _seenUntil = double.MinValue;

    public bool Active { get; private set; }

    public bool Update(bool inView, double distance, double now)
    {
        if (inView || distance <= NearDistance) _seenUntil = now + HoldSeconds;
        var active = now < _seenUntil;
        if (active == Active) return false;
        Active = active;
        return true;
    }
}
