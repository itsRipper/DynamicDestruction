using BepInEx;
using BepInEx.Unity.IL2CPP;
using SPTushonka.Reflection.Patching;

namespace DynamicDestruction.Framework;

public abstract class ModPlugin : BasePlugin
{
    protected FeatureHost Features { get; private set; } = null!;

    protected virtual string SupportedBuild => SupportedGame.VerifiedBuild;

    protected abstract void Configure();

    public sealed override void Load()
    {
        if (!SupportedGame.Check(Log, SupportedBuild)) return;
        var metadata = MetadataHelper.GetMetadata(this);
        Features = new FeatureHost(Log);
        var driver = AddComponent<ModDriver>();
        try { Configure(); }
        finally { ModulePatch.Summarise(metadata.Name); }
        // Only now: a mod whose Configure failed must not run half configured.
        driver.Plugin = this;
        Log.LogInfo(TraceLine.Format("FND_PLUGIN_READY", ("guid", metadata.GUID), ("version", metadata.Version)));
    }

    // The first frame: every plugin is loaded.
    internal virtual void Start() { }

    internal virtual void Update() => Features.Update(UnityEngine.Time.deltaTime);

    internal virtual void LateUpdate() { }

    internal virtual void Shutdown() => Features.Shutdown();
}
