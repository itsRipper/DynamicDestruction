using System.IO;
using BepInEx;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Network;
using DynamicDestruction.World;

namespace DynamicDestruction;

[BepInPlugin(Guid, DisplayName, Version)]
public sealed class Plugin : ModPlugin
{
    public const string Guid = "itsripper.dynamicdestruction";
    public const string DisplayName = "Dynamic Destruction";
    public const string Version = "1.1.1";

    private WallRuntime? _walls;

    private void Start()
    {
        if (_walls == null) return;
        FikaIntegrationLoader.TryStart(gameObject, Logger);
        SceneRenderers.Install();
    }

    private void LateUpdate()
    {
        _walls?.PoseTools();
    }

    protected override void Configure()
    {
        var settings = new Settings(Config);
        if (!settings.Enabled.Value)
        {
            Logger.LogInfo(TraceLine.Format("DD_DISABLED", ("reason", "config")));
            return;
        }
        DetailLog.Source = settings.DetailedLogging.Value ? Logger : null;
        Explosions.Install(Patches, Logger);
        HammerHits.Install(Patches);
        HammerSlam.Install(Patches, Logger);
        BreachingTools.Install(Patches);
        BreachPrompt.Install(Patches);
        BreachDecals.Install(Patches);
        BreachVisibility.Install(Patches);
        Features.Add(new Explosions.RaidFeature());
        Features.Add(new FrameTimeSampler(Logger, settings));
        var directory = Path.GetDirectoryName(Info.Location)!;
        ToolSkins.Install(Patches, Logger, directory);
        var walls = _walls = new WallRuntime(Logger, settings);
        Features.Add(walls);
        Features.Add(new DevTools(Logger, settings, walls));
    }

    protected override void OnDestroy()
    {
        base.OnDestroy();
        ToolSkins.Uninstall();
        SceneRenderers.Uninstall();
        Explosions.Uninstall();
    }
}
