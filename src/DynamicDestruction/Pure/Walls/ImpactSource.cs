using System;

namespace DynamicDestruction.Pure.Walls;

public enum ImpactSource
{
    // Accumulated damage without a blast cut of its own.
    Damage,
    // Grenades, launcher grenades, mines and artillery (EFT's shared explosion path).
    Explosion,
    Rocket,
    Charge,
    Pack,
    Hammer,
    Torch,
    // A torch impact that continues the current stroke.
    Trace,
    Aimed,
    DevOpening,
    Collapse,
}

public static class ImpactSources
{
    public static bool Cutting(this ImpactSource source) => source is ImpactSource.Torch or ImpactSource.Trace;
    public static bool Placed(this ImpactSource source) => source is ImpactSource.Charge or ImpactSource.Pack;
    public static bool Blast(this ImpactSource source) => source is ImpactSource.Explosion or ImpactSource.Rocket || source.Placed();
    // Opens a patch at the point of contact instead of spreading damage.
    public static bool Contact(this ImpactSource source) => source is ImpactSource.Hammer or ImpactSource.Aimed || source.Cutting() || source.Placed();

    // What a player's breaching tool can cause: all a co-op client may ask the host for.
    public static bool Tool(this ImpactSource source) => source == ImpactSource.Hammer || source.Cutting() || source.Placed();

    // Per blow or cut; a charge's strength also depends on the host's settings.
    public static double ToolStrength(this ImpactSource source) => source == ImpactSource.Hammer ? 0.085 : source.Cutting() ? 0.075 : 0;

    // The event log tokens; they are shared with co-op clients, so they never change.
    public static string Token(this ImpactSource source) => source switch
    {
        ImpactSource.Damage => "damage",
        ImpactSource.Explosion => "shared",
        ImpactSource.Rocket => "rocket",
        ImpactSource.Charge => "charge",
        ImpactSource.Pack => "c4",
        ImpactSource.Hammer => "hammer",
        ImpactSource.Torch => "torch",
        ImpactSource.Trace => "torch-trace",
        ImpactSource.Aimed => "dev-crosshair",
        ImpactSource.DevOpening => "dev-opening",
        ImpactSource.Collapse => "collapse",
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, null),
    };

    public static ImpactSource Parse(string token)
    {
        foreach (ImpactSource source in Enum.GetValues(typeof(ImpactSource)))
            if (source.Token() == token) return source;
        throw new FormatException("unknown impact source: " + token);
    }
}
