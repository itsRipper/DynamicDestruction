using DynamicDestruction.Network;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using DynamicDestruction.World;
using UnityEngine;
using static DynamicDestruction.Tests.TestKit;

namespace DynamicDestruction.Fika.Tests;

// What a client's wall does with host events while it loads.
internal static class RemoteWallTests
{
    private static WallDefinition Patch(double thickness, double right)
    {
        var definition = ContactPatch.Create("test", new Vec3(1, 1, 1), new Vec3(0, 0, 1), thickness);
        ContactPatch.Bound(definition, 1, right, 1, 1);
        WallMaterials.Apply(definition, WallMaterials.Plaster);
        return definition;
    }

    public static void Run()
    {
        var own = Patch(0.12, 0.5);
        var wall = new LiveWall(own) { ContactShape = new ContactShape { Thickness = 0.12f, Right = 0.5f } };
        var stale = wall.Load = new WallLoad(wall);
        Check(stale.Current, "load: the requested preparation is current");

        var host = Patch(0.2, 1.3);
        var shape = new ContactShape { Thickness = 0.2f, Unpaired = true, Right = 1.3f };
        wall.Reshape(host, shape);
        Check(!stale.Current && ReferenceEquals(stale.Definition, own) && !stale.Unpaired,
            "load: reshaping outdates a running preparation without changing its input");
        Check(wall.Status == WallStatus.Dormant && wall.ContactShape.Same(shape) && wall.Unpaired && wall.Id == own.WallId &&
            Near(wall.Box.Max.X - wall.Box.Min.X, 2.3, 1e-6), "reshape: the wall takes the host's outline under the same id");
        wall.Load = new WallLoad(wall);
        Check(wall.Load.Current && !stale.Current && ReferenceEquals(wall.Load.Definition, host), "load: the next preparation uses the host's outline");

        // Loading replaces the state, so the events wait, a collapse among them.
        wall.Pending.Add(new WallImpact(new Point2(0, 0), 0, 1, ImpactSource.Hammer, 0.085));
        wall.Pending.Add(new WallImpact(new Point2(0, 0), 0, 2, ImpactSource.Collapse, 0.6));
        var fitted = Patch(0.2, 1.1);
        wall.Refit(fitted);
        wall.ApplyPending();
        Check(Near(wall.State.OpenArea, fitted.CoreRegionPolygon().Area, 0.02) && wall.Pending.Count == 0,
            "pending: a collapse that arrived while the wall loaded opens the fitted wall");
        Check(WallEventLog.Fingerprint(WallEventLog.Replay(fitted, wall.State.Impacts)) == WallEventLog.Fingerprint(wall.State),
            "pending: events held while loading give the host's state");
        TorchTicks();
        ReportedHits();
        Questions();
    }

    // The host's colliders may be off where the client is, so it goes by the wall the client names.
    private static void ReportedHits()
    {
        var wall = new LiveWall(Patch(0.12, 1)) { Status = WallStatus.Ready };
        Vector3 At(double u, double v, double depth) => UnityMeshes.Vector(wall.Frame.World(new Point2(u, v), depth));
        Check(wall.Takes(At(0, 0, 0)) && wall.Takes(At(0.3, 0.2, 0.12)), "reported hit: both faces of the named wall count");
        Check(!wall.Takes(At(0, 0, 0.4)) && !wall.Takes(At(0, 0, -0.3)) && !wall.Takes(At(3, 0, 0)), "reported hit: a point off the wall does not");
        for (var i = 1; i <= 40 && !wall.State.IsOpenAt(new Point2(0, 0)); i++)
            wall.State.Apply(new WallImpact(new Point2(0, 0), 0, i, ImpactSource.Hammer, ImpactSource.Hammer.ToolStrength()));
        Check(wall.State.IsOpenAt(new Point2(0, 0)) && !wall.Takes(At(0, 0, 0)), "reported hit: nothing is left to hit in a hole");
        wall.Collapsed = true;
        Check(!wall.Takes(At(0.9, 0.9, 0)), "reported hit: a collapsed wall is gone");
    }

    private static void Questions()
    {
        var question = new PlacementQuestion();
        question.Take(new PlacementAnswer { Question = 1, WallId = "a" });
        var first = question.Ask();
        Check(question.State == PlacementState.Waiting, "question: no charge goes on before the host answers");
        question.Forget();
        question.Take(new PlacementAnswer { Question = first, WallId = "a" });
        var second = question.Ask();
        question.Take(new PlacementAnswer { Question = first, WallId = "a" });
        Check(question.State == PlacementState.Waiting && second != first, "question: a late answer does not settle the next question");
        question.Take(new PlacementAnswer { Question = second, WallId = "b" });
        Check(question.State == PlacementState.Granted && question.WallId == "b", "question: the grant names the host's wall");
        Check(question.Collect() == PlacementState.Granted && question.Number == 0 && question.WallId == "b", "question: a grant serves one charge and keeps its wall for the blast");
        question.Take(new PlacementAnswer { Question = question.Ask(), WallId = "" });
        Check(question.State == PlacementState.Refused, "question: no wall means refused");
    }

    // The host started a second patch in the first one's fresh cut, which clients could not place.
    private static void TorchTicks()
    {
        var sheet = Patch(0.058, 1);
        WallMaterials.Apply(sheet, WallMaterials.SheetMetal);
        var wall = new LiveWall(sheet) { Status = WallStatus.Ready };
        wall.AppliedRevision = wall.State.Revision;
        var next = new Point2(0.011, 0);
        Check(!wall.OpenSoon(next), "torch: an intact fence takes a contact");
        for (var i = 1; i <= 6 && !wall.State.HasHoles; i++)
            wall.State.Apply(new WallImpact(new Point2(0, 0), 0, i, i == 1 ? ImpactSource.Torch : ImpactSource.Trace, ImpactSource.Torch.ToolStrength()));
        Check(wall.OpenSoon(next) && !wall.OpenSoon(new Point2(0.3, 0)),
            "torch: the next tick lands in the fresh cut while the collider is still whole");
        wall.AppliedRevision = wall.State.Revision;
        Check(!wall.OpenSoon(next), "torch: once the collider shows the cut, what is hit there is a surface again");
    }
}
