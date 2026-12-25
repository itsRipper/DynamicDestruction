using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP.Configuration;
using UnityEngine;

namespace DynamicDestruction;

public sealed class Settings
{
    public Settings(ConfigFile config)
    {
        Enabled = config.Bind("General", "Enabled", true,
            "Master switch. Read at startup; restart the game after changing it.");
        DestructionEnabled = config.Bind("Destruction", "Enabled", true,
            "Destructible walls and floors on every map. Read at raid start. Geometry is read from your own game files; nothing is downloaded or shipped.");
        ExplosionsBreakWalls = config.Bind("Destruction", "ExplosionsBreakWalls", true,
            "Grenades, launcher grenades, mines and rockets open holes in supported walls and floors.");
        C4Key = config.Bind("Keys", "PlaceC4", new KeyboardShortcut(KeyCode.Keypad9),
            "Place a C4 pack on the wall or floor you look at (wide opening). Uses one C4 from your inventory.");
        TntKey = config.Bind("Keys", "PlaceTNT", new KeyboardShortcut(KeyCode.Keypad8),
            "Place a TNT charge on the wall or floor you look at. Uses one TP-200 from your inventory.");
        TorchKey = config.Bind("Keys", "Blowtorch", new KeyboardShortcut(KeyCode.Keypad7),
            "Draw or put away the BT-43 blowtorch. Hold the fire control to trace a cut.");
        ExplosionStrength = config.Bind("Destruction", "ExplosionStrength", 1f,
            new ConfigDescription("Multiplier for how much every explosion breaks: grenades, mines, rockets and placed charges.",
                new AcceptableValueRange<float>(0.25f, 2f)));
        ChargeFuseSeconds = config.Bind("Destruction", "ChargeFuseSeconds", 3f,
            new ConfigDescription("Seconds between placing C4 or TNT and the blast.", new AcceptableValueRange<float>(1f, 15f)));
        DestructionSounds = config.Bind("Effects", "DestructionSounds", true,
            "Sounds of walls breaking, debris landing and collapses. Read at raid start.");
        DestructionVolume = config.Bind("Effects", "DestructionVolume", 1f,
            new ConfigDescription("Volume of the destruction sounds.", new AcceptableValueRange<float>(0f, 1f)));
        OpeningDetail = config.Bind("Effects", "OpeningDetail", true,
            "Exposed rebar and broken lumps along the edges of openings. Read at raid start.");
        DebrisBreakUp = config.Bind("Debris", "BreakUp", true,
            "Big chunks that land hard break into smaller ones. Read at raid start.");
        RocketStrength = config.Bind("Destruction", "RocketStrength", 3.0f,
            new BepInEx.Configuration.ConfigDescription("Damage of a rocket relative to an F-1 grenade (rockets report no blast radius).",
                new BepInEx.Configuration.AcceptableValueRange<float>(0.5f, 4f)));
        DiscoverFloors = config.Bind("Destruction", "DiscoverFloors", true,
            "Floors between storeys can be blown through too. Read at raid start.");
        StructuralCollapse = config.Bind("Destruction", "StructuralCollapse", false,
            "Walls blown mostly away crumble, and floors, walls and roofs that lose their support come down in stages. Panels with doors or containers never collapse. Read at raid start.");
        PrewarmRadius = config.Bind("Destruction", "PrewarmRadius", 12f,
            new ConfigDescription("Discovered walls within this distance of the player are loaded in the background, so the first explosion on them is not delayed (0 = load on first impact only).",
                new AcceptableValueRange<float>(0f, 40f)));
        BreachVisibility = config.Bind("Destruction", "BreachVisibility", true,
            "Keep rooms and lights visible through holes (the game's baked occlusion culling does not know about them). Read at raid start.");
        BreachVisibilityBake = config.Bind("Destruction", "BreachVisibilityBake", true,
            "Use the game's own culling data to limit what is kept visible through a hole (cheaper; off = test every nearby group). Read at raid start.");
        HideAttachedProps = config.Bind("Destruction", "HideAttachedProps", true,
            "Posters, lamps, signs and cables hung on a wall disappear when the wall behind them is blown out. Read at raid start.");
        DebrisEnabled = config.Bind("Debris", "Enabled", true,
            "Chunks of the wall fly out when it breaks (cosmetic: they never block players or bullets). Read at raid start.");
        DebrisMaxPieces = config.Bind("Debris", "MaxPieces", 160,
            new BepInEx.Configuration.ConfigDescription("Chunks kept at once, flying or at rest (the oldest is recycled). Read at raid start.",
                new BepInEx.Configuration.AcceptableValueRange<int>(0, 256)));
        DebrisPerEvent = config.Bind("Debris", "PerBreak", 28,
            new BepInEx.Configuration.ConfigDescription("Most chunks thrown by one wall change.",
                new BepInEx.Configuration.AcceptableValueRange<int>(0, 128)));
        DebrisLifetime = config.Bind("Debris", "LifetimeSeconds", 14f,
            new BepInEx.Configuration.ConfigDescription("How long a chunk may fly or tumble before it fades; chunks at rest stay until MaxPieces recycles them. Read at raid start.",
                new BepInEx.Configuration.AcceptableValueRange<float>(2f, 120f)));
        DetailedLogging = config.Bind("Diagnostics", "DetailedLogging", false,
            "Log every wall change, cut and effect (DD_ lines). For troubleshooting only; off keeps the log to startup, raid summary, warnings and errors. Read at game start.");
        FrameTimeSampling = config.Bind("Diagnostics", "FrameTimeSampling", false,
            "Log DD_FRAME_TIME summaries (mean, p99, max frame time) while in a raid.");
        FrameTimeWindowSeconds = config.Bind("Diagnostics", "FrameTimeWindowSeconds", 10f,
            new ConfigDescription("Seconds per DD_FRAME_TIME summary.", new AcceptableValueRange<float>(1f, 120f)));
        DevMode = config.Bind("Diagnostics", "DevMode", false,
            "Developer keys (crosshair impact, wall dump, position). Read at raid start. Changes the map: test installs only.");
        ImpactKey = config.Bind("Diagnostics", "ImpactKey", new KeyboardShortcut(KeyCode.Keypad5),
            "DevMode: single cut on the nearest supported surface under the crosshair.");
        DumpKey = config.Bind("Diagnostics", "DumpKey", new KeyboardShortcut(KeyCode.Keypad6),
            "DevMode: log wall state and the culling state of every wall renderer (DD_WALL_STATE, DD_CULL).");
        LogPositionKey = config.Bind("Diagnostics", "LogPositionKey", new KeyboardShortcut(KeyCode.Keypad2),
            "DevMode: log DD_POS (player position, eye, look direction).");
    }

    public ConfigEntry<bool> Enabled { get; }
    public ConfigEntry<bool> DestructionEnabled { get; }
    public ConfigEntry<bool> ExplosionsBreakWalls { get; }
    public ConfigEntry<float> RocketStrength { get; }
    public ConfigEntry<bool> DebrisEnabled { get; }
    public ConfigEntry<int> DebrisMaxPieces { get; }
    public ConfigEntry<int> DebrisPerEvent { get; }
    public ConfigEntry<float> DebrisLifetime { get; }
    public ConfigEntry<bool> DiscoverFloors { get; }
    public ConfigEntry<float> PrewarmRadius { get; }
    public ConfigEntry<bool> StructuralCollapse { get; }
    public ConfigEntry<bool> BreachVisibility { get; }
    public ConfigEntry<bool> BreachVisibilityBake { get; }
    public ConfigEntry<bool> HideAttachedProps { get; }
    public ConfigEntry<bool> DetailedLogging { get; }
    public ConfigEntry<bool> FrameTimeSampling { get; }
    public ConfigEntry<float> FrameTimeWindowSeconds { get; }
    public ConfigEntry<bool> DevMode { get; }
    public ConfigEntry<KeyboardShortcut> TorchKey { get; }
    public ConfigEntry<KeyboardShortcut> C4Key { get; }
    public ConfigEntry<KeyboardShortcut> TntKey { get; }
    public ConfigEntry<float> ExplosionStrength { get; }
    public ConfigEntry<float> ChargeFuseSeconds { get; }
    public ConfigEntry<bool> DestructionSounds { get; }
    public ConfigEntry<float> DestructionVolume { get; }
    public ConfigEntry<bool> OpeningDetail { get; }
    public ConfigEntry<bool> DebrisBreakUp { get; }
    public ConfigEntry<KeyboardShortcut> ImpactKey { get; }
    public ConfigEntry<KeyboardShortcut> DumpKey { get; }
    public ConfigEntry<KeyboardShortcut> LogPositionKey { get; }
}
