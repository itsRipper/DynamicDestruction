using System;
using System.Collections.Generic;

namespace DynamicDestruction.Pure.Geometry;

public readonly struct WallBox
{
    public WallBox(double uMin, double uMax, double vMin, double vMax, double depthMin, double depthMax)
    {
        UMin = uMin;
        UMax = uMax;
        VMin = vMin;
        VMax = vMax;
        DepthMin = depthMin;
        DepthMax = depthMax;
    }

    public double UMin { get; }
    public double UMax { get; }
    public double VMin { get; }
    public double VMax { get; }
    public double DepthMin { get; }
    public double DepthMax { get; }

    public bool Overlaps(WallBox other) =>
        UMin <= other.UMax && other.UMin <= UMax && VMin <= other.VMax && other.VMin <= VMax
        && DepthMin <= other.DepthMax && other.DepthMin <= DepthMax;

    public WallBox Grown(double margin) =>
        new WallBox(UMin - margin, UMax + margin, VMin - margin, VMax + margin, DepthMin - margin, DepthMax + margin);

    public static WallBox Around(WallFrame frame, IReadOnlyList<Vec3> corners)
    {
        double uMin = double.MaxValue, uMax = double.MinValue, vMin = double.MaxValue, vMax = double.MinValue;
        double dMin = double.MaxValue, dMax = double.MinValue;
        for (var index = 0; index < corners.Count; index++)
        {
            var corner = corners[index];
            var p = frame.Project(corner);
            var d = frame.Depth(corner);
            uMin = Math.Min(uMin, p.U);
            uMax = Math.Max(uMax, p.U);
            vMin = Math.Min(vMin, p.V);
            vMax = Math.Max(vMax, p.V);
            dMin = Math.Min(dMin, d);
            dMax = Math.Max(dMax, d);
        }
        return new WallBox(uMin, uMax, vMin, vMax, dMin, dMax);
    }

    public override string ToString() => $"u {UMin:0.###}..{UMax:0.###} v {VMin:0.###}..{VMax:0.###} d {DepthMin:0.###}..{DepthMax:0.###}";
}
