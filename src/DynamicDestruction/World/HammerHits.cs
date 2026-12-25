using System;
using System.Reflection;
using EFT;
using EFT.Ballistics;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace DynamicDestruction.World;

internal static class HammerHits
{
    public static Func<Vector3, Vector3, Collider, bool>? Hit;

    public static void Install()
    {
        new ProcessHitPatch().Enable();
        new ComboPlanningPatch().Enable();
        new KnifeKickPatch().Enable();
        new AlternativeKickPatch().Enable();
    }

    private sealed class ProcessHitPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.DeclaredMethod(typeof(Player.BaseKnifeController),
            nameof(Player.BaseKnifeController.ProcessHit), new[] { typeof(Player.KnifeRaycastHit), typeof(BallisticCollider) });

        [PatchPrefix]
        private static bool Prefix(Player.BaseKnifeController __instance, Player.KnifeRaycastHit __0, BallisticCollider __1, ref PlayerHitInfo? __result) =>
            NoKnifeImpact(__instance, __0, __1, ref __result);
    }

    private sealed class ComboPlanningPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.DeclaredMethod(typeof(Player.KnifeController), nameof(Player.KnifeController.OnComboPlanning));

        [PatchPostfix]
        private static void Postfix(Player.KnifeController __instance) => OneSwing(__instance);
    }

    private sealed class KnifeKickPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.DeclaredMethod(typeof(Player.KnifeController), nameof(Player.KnifeController.MakeKnifeKick));

        [PatchPrefix]
        private static bool Prefix(Player.KnifeController __instance, ref bool __result) => NoSwing(__instance, ref __result);

        [PatchPostfix]
        private static void Postfix(Player.KnifeController __instance, bool __result) => SlamOnKick(__instance, __result);
    }

    private sealed class AlternativeKickPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            AccessTools.DeclaredMethod(typeof(Player.KnifeController), nameof(Player.KnifeController.MakeAlternativeKick));

        [PatchPrefix]
        private static bool Prefix(Player.KnifeController __instance, ref bool __result) => AlternativeSwing(__instance, ref __result);
    }

    private static void SlamOnKick(Player.KnifeController __instance, bool __result)
    {
        if (__result && __instance.Item?.StringTemplateId == ToolIds.Hammer) HammerSlam.Start(__instance);
    }

    // Holding the attack chains EFT's three-swing combo; the S-9 lands one blow per press. The
    // combo-planning event is where the animator decides, and BrakeCombo is the game's own release.
    private static void OneSwing(Player.KnifeController __instance)
    {
        if (__instance.Item?.StringTemplateId == ToolIds.Hammer) __instance.BrakeCombo();
    }

    // Skipping the original is intended: the torch is a knife only to borrow the native one-hand
    // hold and never swings; the S-9 does not start another blow while its slam runs.
    private static bool NoSwing(Player.KnifeController __instance, ref bool __result)
    {
        var template = __instance.Item?.StringTemplateId;
        if (template != ToolIds.Torch && !(template == ToolIds.Hammer && HammerSlam.Busy)) return true;
        __result = false;
        return false;
    }

    // Skipping the original is intended: the S-9's alternative attack (the axe's jab) is the same slam.
    private static bool AlternativeSwing(Player.KnifeController __instance, ref bool __result)
    {
        if (__instance.Item?.StringTemplateId != ToolIds.Hammer) return NoSwing(__instance, ref __result);
        __result = __instance.MakeKnifeKick();
        return false;
    }

    // Skipping the original is intended for a breakable surface: there ProcessHit only produces EFT's
    // knife impact (a blade's sound and mark) through HackShot, and the S-9's own blow is shown by
    // BreachingTools.Hammer. Players and everything else take the native hit (ProcessOverlap ignores
    // the result).
    private static bool NoKnifeImpact(Player.BaseKnifeController __instance, Player.KnifeRaycastHit __0, BallisticCollider __1, ref PlayerHitInfo? __result)
    {
        var collider = __0.collider;
        if (Hit == null || __instance.Item?.StringTemplateId != ToolIds.Hammer || !__instance._player.IsYourPlayer || __1 is BodyPartCollider ||
            collider == null || collider.gameObject.layer is not (12 or 30)) return true;
        // ProcessOverlap puts the collider origin in for a missing contact point; a shell origin can be
        // several rooms away.
        if (__0.point == collider.transform.position || __0.normal == Vector3.zero) return true;
        // During a slam the blow lands at the slam's own hit event (HammerSlam), not at the axe's.
        if (!HammerSlam.Busy && !Hit(__0.point, __0.normal, collider)) return true;
        __result = null;
        return false;
    }
}
