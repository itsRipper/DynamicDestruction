using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Culling;

// Cones depend only on the eye position and the holes: recompute at most once per Interval, and only when either changed.
public sealed class UpdateGate
{
    public const double Interval = 0.1;
    // Eye movement below this keeps the previous result (m).
    public const double MinMove = 0.05;

    private Vec3 _eye;
    private long _key = long.MinValue;
    private double _next = double.MinValue;

    public int Skipped { get; private set; }

    public bool ShouldUpdate(Vec3 eye, long key, double now)
    {
        if (now < _next) return false;
        if (key == _key && (eye - _eye).Length < MinMove)
        {
            Skipped++;
            return false;
        }
        _next = now + Interval;
        _eye = eye;
        _key = key;
        return true;
    }

    public void Reset()
    {
        _key = long.MinValue;
        _next = double.MinValue;
    }
}
