using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using static DynamicDestruction.Tests.TestKit;

namespace DynamicDestruction.Tests;

// The rule RebuildPipeline applies to every finished cut before it is uploaded and again before it is shown.
internal static class LifecycleTests
{
    private static bool Publishable(WallState state, int built, int builtEpoch, ImpactSource builtSource, bool ready = true)
    {
        var last = state.Impacts[state.Impacts.Count - 1].Source;
        var continued = builtSource.Cutting() && last.Cutting() || builtSource.Blast() && last.Blast();
        return RebuildPolicy.Publishable(ready, built, state.Revision, builtEpoch, state.ResetEpoch, continued);
    }

    public static void Run()
    {
        var definition = DamageTests.TestWall();

        var blasts = new WallState(definition);
        blasts.Apply(new WallImpact(new Point2(0, 1.2), 0.5, 1, ImpactSource.Explosion, 1.5));
        var built = blasts.Revision;
        var epoch = blasts.ResetEpoch;
        Check(Publishable(blasts, built, epoch, ImpactSource.Explosion), "lifecycle: a cut of the latest revision is shown");
        blasts.Apply(new WallImpact(new Point2(1.5, 1.2), 0.5, 2, ImpactSource.Rocket, 1.5));
        Check(built < blasts.Revision && Publishable(blasts, built, epoch, ImpactSource.Explosion),
            "lifecycle: during a series of blasts an older cut is shown as an intermediate step");
        Check(!Publishable(blasts, built, epoch, ImpactSource.Explosion, ready: false), "lifecycle: a failed wall shows no cut");

        var mixed = new WallState(definition);
        mixed.Apply(new WallImpact(new Point2(0, 1.2), 0.5, 1, ImpactSource.Explosion, 1.5));
        built = mixed.Revision;
        mixed.Apply(new WallImpact(new Point2(-2.4, 1.4), 0.3, 2, ImpactSource.Damage));
        Check(built < mixed.Revision && !Publishable(mixed, built, mixed.ResetEpoch, ImpactSource.Explosion),
            "lifecycle: a blast cut superseded by another kind of impact is dropped");

        var reset = new WallState(definition);
        reset.Apply(new WallImpact(new Point2(0, 1.2), 0.5, 1, ImpactSource.Explosion, 1.5));
        built = reset.Revision;
        epoch = reset.ResetEpoch;
        reset.Reset();
        reset.Apply(new WallImpact(new Point2(0, 1.2), 0.5, 1, ImpactSource.Explosion, 1.5));
        Check(!Publishable(reset, built, epoch, ImpactSource.Explosion), "lifecycle: a cut from before a reset is dropped");
    }
}
