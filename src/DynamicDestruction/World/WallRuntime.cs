using BepInEx.Logging;
using DynamicDestruction.Framework;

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
        var session = new WallSession(_log, _settings, raid.World.LocationId ?? "");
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
