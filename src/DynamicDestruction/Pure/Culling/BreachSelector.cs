using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using System.Runtime.CompilerServices;

namespace DynamicDestruction.Pure.Culling;

public sealed class BreachSelector
{
    private readonly Vec3[] _min;
    private readonly Vec3[] _max;

    public BreachSelector(IReadOnlyList<Vec3> min, IReadOnlyList<Vec3> max)
    {
        _min = new Vec3[min.Count];
        _max = new Vec3[max.Count];
        for (var index = 0; index < _min.Length; index++)
        {
            _min[index] = min[index];
            _max[index] = max[index];
        }
    }

    public int Count => _min.Length;

    public Vec3 Min(int id) => _min[id];
    public Vec3 Max(int id) => _max[id];

    // 512 = AggressiveOptimization, a name older APIs lack: .NET would otherwise compile the long loop again halfway.
    [MethodImpl((MethodImplOptions)512)]
    public int Select(IReadOnlyList<HalfSpace> cone, IReadOnlyList<int>? candidates, ForcedSet into)
    {
        if (candidates == null)
        {
            for (var id = 0; id < _min.Length; id++)
                if (BreachView.Overlaps(cone, _min[id], _max[id])) into.Mark(id);
            return _min.Length;
        }
        for (var index = 0; index < candidates.Count; index++)
        {
            var id = candidates[index];
            if (BreachView.Overlaps(cone, _min[id], _max[id])) into.Mark(id);
        }
        return candidates.Count;
    }
}
