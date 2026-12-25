using System;
using System.IO;
using System.Reflection;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;

namespace DynamicDestruction.Network;

// Reflection only. DynamicDestruction.Fika.dll references Fika.Core and is not a BepInEx plugin, so it is loaded only
// once Fika is.
internal static class FikaIntegrationLoader
{
    private const string FikaGuid = "com.fika.core";
    private const string FileName = "DynamicDestruction.Fika.dll";
    private const string EntryType = "DynamicDestruction.Fika.FikaIntegration";
    private static readonly Version Supported = new(3, 0);

    // From the first frame: BepInEx lists a plugin only once it is loaded, so Fika may be missing during Load.
    // Fika is identified by its exact GUID only; other mods' Fika add-ons can load without it.
    internal static INetworkIntegration? TryStart(ManualLogSource log)
    {
        if (!IL2CPPChainloader.Instance.Plugins.TryGetValue(FikaGuid, out var fika) || fika.Instance == null) return null;
        DestructionNetwork.FikaLoaded = true;
        var version = fika.Metadata.Version;
        if (version.Major != Supported.Major || version.Minor != Supported.Minor)
        {
            log.LogError("Fika " + version + " is installed; this Dynamic Destruction build supports Fika " + Supported + ".x. Walls stay intact in Fika raids.");
            return null;
        }
        var path = Path.Combine(Path.GetDirectoryName(typeof(FikaIntegrationLoader).Assembly.Location) ?? "", FileName);
        if (!File.Exists(path))
        {
            log.LogError("Fika is installed but " + FileName + " is missing next to DynamicDestruction.dll. Walls stay intact in Fika raids; reinstall the mod.");
            return null;
        }
        try
        {
            // LoadFrom, like BepInEx itself: LoadFile would put it in a load context of its own.
            return (INetworkIntegration)Activator.CreateInstance(Assembly.LoadFrom(path).GetType(EntryType, throwOnError: true)!)!;
        }
        catch (Exception e)
        {
            log.LogError("The Fika integration could not be loaded; walls stay intact in Fika raids: " + e);
            return null;
        }
    }
}
