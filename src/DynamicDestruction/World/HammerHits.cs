using System;
using DynamicDestruction.Framework;
using EFT;
using EFT.Ballistics;
using UnityEngine;

namespace DynamicDestruction.World;

internal static class HammerHits
{
    public static Func<Vector3, Vector3, Collider, bool>? Hit;

    private delegate bool Kick(Player.KnifeController __instance, ref bool __result);
    private delegate bool Strike(Player.BaseKnifeController __instance, Player.KnifeRaycastHit __0, BallisticCollider __1, ref PlayerHitInfo? __result);

    public static void Install(PatchSet patches)
    {
        patches.Prefix(PatchSet.Method(typeof(Player.BaseKnifeController), nameof(Player.BaseKnifeController.ProcessHit),
                typeof(Player.KnifeRaycastHit), typeof(BallisticCollider)), new Strike(NoKnifeImpact));
        patches.Postfix(PatchSet.Method(typeof(Player.KnifeController), nameof(Player.KnifeController.OnComboPlanning)),
            new Action<Player.KnifeController>(OneSwing));
        patches.Prefix(PatchSet.Method(typeof(Player.KnifeController), nameof(Player.KnifeController.MakeKnifeKick)), new Kick(NoSwing));
        patches.Postfix(PatchSet.Method(typeof(Player.KnifeController), nameof(Player.KnifeController.MakeKnifeKick)),
            new Action<Player.KnifeController, bool>(SlamOnKick));
        patches.Prefix(PatchSet.Method(typeof(Player.KnifeController), nameof(Player.KnifeController.MakeAlternativeKick)), new Kick(AlternativeSwing));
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
