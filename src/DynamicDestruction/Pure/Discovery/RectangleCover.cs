using System.Collections.Generic;

namespace DynamicDestruction.Pure.Discovery;

// Maximal-rectangle histogram sweep over a dense grid of the set's bounding box, largest first.
public sealed class RectangleCover
{
    private readonly bool[] _filled;
    private readonly int _width;
    private readonly int _height;
    private readonly int _iMin;
    private readonly int _jMin;
    private readonly int[] _heights;
    private readonly int[] _stack;

    public RectangleCover(IEnumerable<long> cells)
    {
        int iMin = int.MaxValue, iMax = int.MinValue, jMin = int.MaxValue, jMax = int.MinValue;
        var any = false;
        foreach (var key in cells)
        {
            any = true;
            var i = KeyI(key);
            var j = KeyJ(key);
            if (i < iMin) iMin = i;
            if (i > iMax) iMax = i;
            if (j < jMin) jMin = j;
            if (j > jMax) jMax = j;
        }
        if (!any) iMin = iMax = jMin = jMax = 0;
        _iMin = iMin;
        _jMin = jMin;
        _width = any ? iMax - iMin + 1 : 0;
        _height = any ? jMax - jMin + 1 : 0;
        _filled = new bool[_width * _height];
        foreach (var key in cells) _filled[(KeyJ(key) - jMin) * _width + KeyI(key) - iMin] = true;
        _heights = new int[_width + 1];
        _stack = new int[_width + 1];
    }

    public static long Key(int i, int j) => ((long)i << 32) ^ (uint)j;
    public static int KeyI(long key) => (int)(key >> 32);
    public static int KeyJ(long key) => (int)(uint)key;

    public static (int I0, int J0, int I1, int J1)? Largest(HashSet<long> cells, int minWidth, int minHeight) =>
        new RectangleCover(cells).Next(minWidth, minHeight, 1);

    // Every constrained optimum lies in a maximal rectangle at least as large, so checking the maximal ones the sweep
    // visits is exact. Ties go to the lowest j, then the lowest i.
    public (int I0, int J0, int I1, int J1)? Next(int minWidth, int minHeight, int minCells)
    {
        if (_width == 0) return null;
        System.Array.Clear(_heights, 0, _heights.Length);
        (int, int, int, int)? best = null;
        var bestArea = minCells - 1;
        for (var row = 0; row < _height; row++)
        {
            var offset = row * _width;
            for (var column = 0; column < _width; column++)
                _heights[column] = _filled[offset + column] ? _heights[column] + 1 : 0;
            _heights[_width] = 0;
            var top = 0;
            for (var column = 0; column <= _width; column++)
            {
                while (top > 0 && _heights[_stack[top - 1]] >= _heights[column])
                {
                    var height = _heights[_stack[--top]];
                    var left = top > 0 ? _stack[top - 1] + 1 : 0;
                    var runWidth = column - left;
                    var area = height * runWidth;
                    if (height >= minHeight && runWidth >= minWidth && area > bestArea)
                    {
                        bestArea = area;
                        best = (left, row - height + 1, column - 1, row);
                    }
                }
                _stack[top++] = column;
            }
        }
        if (best == null) return null;
        var (c0, r0, c1, r1) = best.Value;
        for (var row = r0; row <= r1; row++)
            for (var column = c0; column <= c1; column++) _filled[row * _width + column] = false;
        return (c0 + _iMin, r0 + _jMin, c1 + _iMin, r1 + _jMin);
    }
}

// long.GetHashCode is i ^ j, which collides for nearly every cell of a grid (23 s in collision chains on Factory).
public sealed class CellKeyComparer : IEqualityComparer<long>, IEqualityComparer<(long, int)>
{
    public static readonly CellKeyComparer Instance = new();

    public bool Equals(long x, long y) => x == y;
    public int GetHashCode(long key) => (int)(((ulong)key * 0x9E3779B97F4A7C15UL) >> 32);
    public bool Equals((long, int) x, (long, int) y) => x.Item1 == y.Item1 && x.Item2 == y.Item2;
    public int GetHashCode((long, int) key) => GetHashCode(key.Item1) * 31 + key.Item2;
}
