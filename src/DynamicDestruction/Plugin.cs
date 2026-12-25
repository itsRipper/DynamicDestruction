using System.IO;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Network;
using DynamicDestruction.World;

namespace DynamicDestruction;

[BepInPlugin(Guid, DisplayName, Version)]
[BepInDependency("com.sptushonka.core")]
public sealed class Plugin : ModPlugin
{
    public const string Guid = "itsripper.dynamicdestruction";
    public const string DisplayName = "Dynamic Destruction";
    public const string Version = "2.0.0";

    private WallRuntime? _walls;
    private INetworkIntegration? _fika;

    internal override void Start()
    {
        if (_walls == null) return;
        _fika = FikaIntegrationLoader.TryStart(Log);
        SceneRenderers.Install();
    }

    internal override void Update()
    {
        base.Update();
        _fika?.Tick();
    }

    internal override void LateUpdate() => _walls?.PoseTools();

    protected override void Configure()
    {
        var settings = new Settings(Config);
        if (!settings.Enabled.Value)
        {
            Log.LogInfo(TraceLine.Format("DD_DISABLED", ("reason", "config")));
            return;
        }
        DetailLog.Source = settings.DetailedLogging.Value ? Log : null;
        Explosions.Install(Log);
        HammerHits.Install();
        HammerSlam.Install(Log);
        BreachingTools.Install();
        BreachPrompt.Install();
        BreachDecals.Install();
        BreachVisibility.Install();
        Features.Add(new Explosions.RaidFeature());
        Features.Add(new FrameTimeSampler(Log, settings));
        var directory = Path.GetDirectoryName(typeof(Plugin).Assembly.Location)!;
        ToolSkins.Install(Log, directory);
        var walls = _walls = new WallRuntime(Log, settings);
        Features.Add(walls);
        Features.Add(new DevTools(Log, settings, walls));
    }

    internal override void Shutdown()
    {
        base.Shutdown();
        ToolSkins.Uninstall();
        SceneRenderers.Uninstall();
        Explosions.Uninstall();
    }
}
