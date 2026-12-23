using System;
using DynamicDestruction.Network;
using UnityEngine;

namespace DynamicDestruction.Fika;

// Never reference BepInEx.BepInPlugin here, also not indirectly (PluginInfo.Metadata): BepInEx would then load
// this assembly itself, also without Fika. Added by FikaIntegrationLoader.
public sealed class FikaIntegration : MonoBehaviour
{
    private const int RequiredApi = 3;

    private FikaBridge? _bridge;

    private void Awake()
    {
        var log = BepInEx.Logging.Logger.CreateLogSource("Dynamic Destruction Fika");
        try
        {
            if (DestructionNetwork.ApiVersion != RequiredApi)
                throw new InvalidOperationException("DynamicDestruction.dll has network API " + DestructionNetwork.ApiVersion + ", DynamicDestruction.Fika.dll needs "
                    + RequiredApi + ". Both files must come from the same Dynamic Destruction package.");
            _bridge = new FikaBridge(log);
            log.LogInfo("Dynamic Destruction Fika integration loaded (protocol " + DestructionProtocol.Version + ").");
        }
        catch (Exception e)
        {
            log.LogError("Dynamic Destruction Fika integration not started; walls stay intact in Fika raids: " + (e is InvalidOperationException ? e.Message : e.ToString()));
        }
        enabled = _bridge != null;
    }

    private void Update() => _bridge!.Tick();
}
