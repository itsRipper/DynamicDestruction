using DynamicDestruction.Fika.Tests;
using DynamicDestruction.Tests;

PacketTests.Run();
EventStreamTests.Run();
RemoteWallTests.Run();

Console.WriteLine(TestKit.Failures == 0 ? "All " + TestKit.Checks + " checks passed." : TestKit.Failures + " of " + TestKit.Checks + " check(s) failed.");
return TestKit.Failures;
