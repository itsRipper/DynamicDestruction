using DynamicDestruction.Framework;
using DynamicDestruction.Tests;
using static DynamicDestruction.Tests.TestKit;

// Unity-free behavioural tests. Exit code = number of failed checks.
Check(TraceLine.Format("DD_X", ("name", "a b"), ("v", 1.5f)) == "DD_X name=a_b v=1.5", "trace: spaces escaped, invariant floats");

GeometryTests.Run();
CullingTests.Run();
DamageTests.Run();
DebrisTests.Run();
LifecycleTests.Run();
DiscoveryTests.Run();
StructureTests.Run();
MaterialTests.Run();
FractureTests.Run();
AudioTests.Run();

Console.WriteLine(Failures == 0 ? "All " + Checks + " checks passed." : Failures + " of " + Checks + " check(s) failed.");
return Failures;
