using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;

namespace DynamicDestruction.World;

internal static class ToolPose
{
    // A held item keeps its loot box collider. Do not let that collider become
    // the target of its own interaction ray. Keep other blockers in depth order.
    public static bool Target(Vector3 origin, Vector3 direction, float reach, int mask, Transform? palm,
        Il2CppStructArray<RaycastHit> scratch, out RaycastHit hit)
    {
        if (!Physics.Raycast(origin, direction, out hit, reach, mask, QueryTriggerInteraction.Ignore)) return false;
        if (palm == null || !hit.collider.transform.IsChildOf(palm)) return true;
        var count = Physics.RaycastNonAlloc(origin, direction, scratch, reach, mask, QueryTriggerInteraction.Ignore);
        if (count == scratch.Length) return false;
        var best = float.PositiveInfinity;
        for (var i = 0; i < count; i++)
        {
            if (scratch[i].distance >= best || scratch[i].collider.transform.IsChildOf(palm)) continue;
            hit = scratch[i];
            best = hit.distance;
        }
        return !float.IsPositiveInfinity(best);
    }

    public static void Press(Transform prop, Transform palm, Vector3 point, Vector3 normal, float travel)
    {
        var up = Mathf.Abs(normal.y) < 0.95f ? Vector3.up : Vector3.forward;
        // TP-200 and the C4 case both seat at local Z = -9 mm.
        // Swing out from the palm, square up before contact, then press the last
        // few centimetres along the face normal. No lateral slide at the end.
        var seat = point + normal * 0.01f;
        var approach = seat + normal * 0.06f;
        var reach = Mathf.Clamp01(travel / 0.8f);
        var path = Vector3.Lerp(palm.position, approach, reach)
            + up * (0.035f * 4 * reach * (1 - reach));
        var press = Mathf.SmoothStep(0, 1, (travel - 0.8f) * 5);
        prop.SetPositionAndRotation(Vector3.Lerp(path, seat, press),
            Quaternion.Slerp(palm.rotation, Quaternion.LookRotation(normal, up), reach));
    }
}
