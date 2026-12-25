using System;
using DynamicDestruction.Network;

namespace DynamicDestruction.Fika;

// Created by FikaIntegrationLoader, which logs whatever the constructor throws. Never put a [BepInPlugin] class in this
// assembly: BepInEx would then load it itself, also without Fika.
public sealed class FikaIntegration : INetworkIntegration
{
    private const int RequiredApi = 3;

    private readonly FikaBridge _bridge;

    public FikaIntegration()
    {
        if (DestructionNetwork.ApiVersion != RequiredApi)
            throw new InvalidOperationException("DynamicDestruction.dll has network API " + DestructionNetwork.ApiVersion + ", DynamicDestruction.Fika.dll needs "
                + RequiredApi + ". Both files must come from the same Dynamic Destruction package.");
        var log = BepInEx.Logging.Logger.CreateLogSource("Dynamic Destruction Fika");
        _bridge = new FikaBridge(log);
        log.LogInfo("Dynamic Destruction Fika integration loaded (protocol " + DestructionProtocol.Version + ").");
    }

    public void Tick() => _bridge.Tick();
}
