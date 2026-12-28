using System.IO;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using DynamicDestruction.Network;
using DynamicDestruction.Pure;
using DynamicDestruction.World;

namespace DynamicDestruction;

[BepInPlugin(Guid, DisplayName, Version)]
[BepInDependency("com.sptushonka.core")]
public sealed class Plugin : ModPlugin
{
    public const string Guid = "itsripper.dynamicdestruction";
    public const string DisplayName = "Dynamic Destruction";
    public const string Version = "2.0.1";

    private WallRuntime? _walls;
    private INetworkIntegration? _fika;
    private const double PrecompileMs = 2;
    private SpreadWork? _precompile;

    internal override void Start()
    {
        if (_walls == null) return;
        _fika = FikaIntegrationLoader.TryStart(Log);
        SceneRenderers.Install();
        Task.Run(Warmup.Run);
        _precompile = new SpreadWork((_, error) => Log.LogWarning(TraceLine.Format("DD_PRECOMPILE_FAILED", ("error", error.Message))));
        _precompile.Add("precompile", Precompile.Steps());
    }

    internal override void Update()
    {
        base.Update();
        _fika?.Tick();
        if (_precompile == null) return;
        _precompile.Step(PrecompileMs);
        if (_precompile.Count != 0) return;
        _precompile = null;
        DetailLog.Source?.LogInfo(TraceLine.Format("DD_PRECOMPILED", ("seconds", UnityEngine.Time.realtimeSinceStartup)));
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
        ChargeQuickSlots.Install();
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
