using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using BepInEx.Logging;
using DynamicDestruction.Diagnostics;
using DynamicDestruction.Framework;
using EFT;
using EFT.AssetsManager;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace DynamicDestruction.World;

internal static class ToolSkins
{
    // Raise when a tool or charge model changes: EFT caches rendered item icons on disk under their
    // hash (IconsHash.GetItemHash) and would keep showing the old models.
    private const int ModelRevision = 4;
    private static ToolSkin? _sledge, _torch;
    private static ManualLogSource? _log;
    private static string _directory = "";

    public static void Install(ManualLogSource log, string directory)
    {
        _log = log;
        _directory = directory;
        new CreateItemPatch().Enable();
        new ReturnToPoolPatch().Enable();
        new ItemHashPatch().Enable();
    }

    private sealed class CreateItemPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(ObjectsFactory), nameof(ObjectsFactory.CreateItemAsync));

        [PatchPostfix]
        private static void Postfix(Item __0, ref Il2CppSystem.Threading.Tasks.Task<GameObject>? __result) => After(__0, ref __result);
    }

    private sealed class ReturnToPoolPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.DeclaredMethod(typeof(AssetPoolObject), nameof(AssetPoolObject.ReturnToPool), Type.EmptyTypes);

        [PatchPrefix]
        private static void Prefix(AssetPoolObject __instance) => Return(__instance);
    }

    private sealed class ItemHashPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.DeclaredMethod(typeof(IconsHash), nameof(IconsHash.GetItemHash), new[] { typeof(Item) });

        [PatchPostfix]
        private static void Postfix(Item __0, ref int __result) => IconOfModel(__0, ref __result);
    }

    // The torch's render mesh under a held or dropped BT-43 (mesh space of the ER Bayonet).
    public static Transform? Torch(GameObject root) => _torch?.Dressed(root);

    private static void After(Item __0, ref Il2CppSystem.Threading.Tasks.Task<GameObject>? __result)
    {
        if (__result == null) return;
        if (__0?.StringTemplateId == ToolIds.Hammer) __result = Dress(__result.AsManaged(), "sledge.ddmesh", "weapon_utility_axe_LOD").ToIl2Cpp();
        else if (__0?.StringTemplateId == ToolIds.Torch) __result = Dress(__result.AsManaged(), "torch.ddmesh", "weapon_extrema_ratio_fulcrum_LOD").ToIl2Cpp();
    }

    private static void IconOfModel(Item __0, ref int __result)
    {
        switch (__0?.StringTemplateId)
        {
            case ToolIds.Hammer:
            case ToolIds.Torch:
            case ToolIds.Pack:
                __result ^= 0x44440000 + ModelRevision;
                break;
        }
    }

    private static async Task<GameObject> Dress(Task<GameObject> creation, string file, string meshPrefix)
    {
        var root = await creation;
        if (root == null || _log == null) return root!;
        var torch = file == "torch.ddmesh";
        ToolSkin? skin = null;
        try
        {
            skin = torch ? _torch ??= new ToolSkin(Path.Combine(_directory, file), meshPrefix)
                : _sledge ??= new ToolSkin(Path.Combine(_directory, file), meshPrefix);
            var renderers = skin.Apply(root);
            DetailLog.Source?.LogInfo(TraceLine.Format("DD_TOOL_SKIN", ("file", file), ("renderers", renderers)));
        }
        catch (Exception error)
        {
            skin?.Restore(root);
            _log.LogWarning(TraceLine.Format("DD_TOOL_SKIN_FAILED", ("file", file), ("reason", error.Message)));
        }
        return root;
    }

    private static void Return(AssetPoolObject __instance)
    {
        if (__instance == null) return;
        _sledge?.Restore(__instance.gameObject);
        _torch?.Restore(__instance.gameObject);
    }

    public static void Uninstall()
    {
        _log = null;
        _sledge?.Dispose();
        _torch?.Dispose();
        _sledge = _torch = null;
    }
}
