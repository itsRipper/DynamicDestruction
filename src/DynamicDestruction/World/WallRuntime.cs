using BepInEx.Logging;
using DynamicDestruction.Framework;
using DynamicDestruction.Network;

namespace DynamicDestruction.World;

internal sealed class WallRuntime : IRaidFeature, IRaidTick
{
    private readonly ManualLogSource _log;
    private readonly Settings _settings;

    public WallRuntime(ManualLogSource log, Settings settings)
    {
        _log = log;
        _settings = settings;
    }

    public WallSession? Session { get; private set; }

    public void OnRaidStart(RaidScope raid)
    {
        if (!_settings.DestructionEnabled.Value || raid.IsHideout) return;
        // Walls only one machine opened would stop bullets and players differently on every peer.
        if (DestructionNetwork.SessionRole() is not { } role)
        {
            _log.LogError(TraceLine.Format("DD_NET_REFUSED", ("reason", "Fika raid without a working Fika integration (see the errors above); walls stay intact")));
            return;
        }
        if (SceneRenderers.Stripped) _log.LogInfo(TraceLine.Format("DD_HEADLESS_HOST", ("keptRenderers", SceneRenderers.Count)));
        var session = new WallSession(_log, _settings, raid.World.LocationId ?? "", role, () => raid.Started);
        Session = session;
        raid.OnEnd(() =>
        {
            if (Session == session) Session = null;
            session.End();
        });
        session.Start(raid.MainPlayer);
    }

    public void Tick(float deltaTime) => Session?.Tick();

    public void PoseTools() => Session?.PoseTools();
}
