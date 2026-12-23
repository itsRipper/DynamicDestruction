using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Walls;

// Text form of a wall's impact events, exact to the bit, so a raid's holes can be rebuilt offline from its log and
// later sent to co-op clients. One event: sequence;u;v;planeDistance;strength;source
public static class WallEventLog
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    public static string Format(WallImpact impact) =>
        impact.Sequence.ToString(Invariant) + ";" + Number(impact.Point.U) + ";" + Number(impact.Point.V) + ";" + Number(impact.PlaneDistance)
        + ";" + Number(impact.Strength) + ";" + impact.Source.Token();

    public static WallImpact Parse(string line)
    {
        var parts = line.Trim().Split(';');
        if (parts.Length != 6) throw new FormatException("wall event needs 6 fields: " + line);
        return new WallImpact(
            new Point2(double.Parse(parts[1], NumberStyles.Float, Invariant), double.Parse(parts[2], NumberStyles.Float, Invariant)),
            double.Parse(parts[3], NumberStyles.Float, Invariant),
            int.Parse(parts[0], NumberStyles.Integer, Invariant),
            ImpactSources.Parse(parts[5]),
            double.Parse(parts[4], NumberStyles.Float, Invariant));
    }

    public static WallState Replay(WallDefinition definition, IEnumerable<WallImpact> impacts)
    {
        var state = new WallState(definition);
        foreach (var impact in impacts) Apply(state, impact);
        return state;
    }

    public static bool Apply(WallState state, WallImpact impact)
    {
        var definition = state.Definition;
        if (impact.Source == ImpactSource.DevOpening && definition.DevOpening.Count > 0) return state.ApplyOutline(definition.DevOpeningPolygon(), impact);
        return impact.Source == ImpactSource.Collapse ? state.ApplyOutline(definition.CoreRegionPolygon(), impact) : state.Apply(impact);
    }

    public static string Fingerprint(WallState state)
    {
        var text = new StringBuilder();
        text.Append("r").Append(state.Revision.ToString(Invariant));
        foreach (var hole in state.Holes)
        {
            text.Append('|');
            for (var index = 0; index < hole.Count; index++)
            {
                if (index > 0) text.Append(' ');
                text.Append(Number(hole[index].U)).Append(',').Append(Number(hole[index].V));
            }
        }
        return text.ToString();
    }

    private static string Number(double value) => value.ToString("G17", Invariant);

}
