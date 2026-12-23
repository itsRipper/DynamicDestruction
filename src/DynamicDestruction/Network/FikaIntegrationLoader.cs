using System;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using UnityEngine;

namespace DynamicDestruction.Network;

// Reflection only. DynamicDestruction.Fika.dll references Fika.Core and is not a BepInEx plugin: a loaded assembly
// with unresolved Fika references breaks the game's JSON converter discovery (UnityConverterInitializer inspects
// every type) and raids hang at "Loading map", so it is loaded only once Fika is.
internal static class FikaIntegrationLoader
{
    private const string FikaGuid = "com.fika.core";
    private const string FileName = "DynamicDestruction.Fika.dll";
    private const string EntryType = "DynamicDestruction.Fika.FikaIntegration";
    private static readonly Version Supported = new(2, 4);

    // From Start: BepInEx lists a plugin in PluginInfos only once it is loaded, so Fika may be missing during Awake.
    // Fika is identified by its exact GUID only; other mods' Fika add-ons can load without it.
    internal static void TryStart(GameObject host, ManualLogSource log)
    {
        if (!Chainloader.PluginInfos.TryGetValue(FikaGuid, out PluginInfo fika) || fika.Instance == null) return;
        DestructionNetwork.FikaLoaded = true;
        var version = fika.Metadata.Version;
        if (version.Major != Supported.Major || version.Minor != Supported.Minor)
        {
            log.LogError("Fika " + version + " is installed; this Dynamic Destruction build supports Fika " + Supported + ".x. Walls stay intact in Fika raids.");
            return;
        }
        var path = Path.Combine(Path.GetDirectoryName(typeof(FikaIntegrationLoader).Assembly.Location) ?? "", FileName);
        if (!File.Exists(path))
        {
            log.LogError("Fika is installed but " + FileName + " is missing next to DynamicDestruction.dll. Walls stay intact in Fika raids; reinstall the mod.");
            return;
        }
        try
        {
            host.AddComponent(Assembly.LoadFile(path).GetType(EntryType, throwOnError: true));
        }
        catch (Exception e)
        {
            log.LogError("The Fika integration could not be loaded; walls stay intact in Fika raids: " + e);
        }
    }
}
