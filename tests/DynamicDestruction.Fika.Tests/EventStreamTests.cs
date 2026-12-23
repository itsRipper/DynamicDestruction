using static DynamicDestruction.Tests.TestKit;

namespace DynamicDestruction.Fika.Tests;

// Both ends as FikaBridge drives them, over an ordered link that can refuse or lose any message.
internal static class EventStreamTests
{
    private sealed class Link
    {
        public readonly EventSender Host = new(0);
        public readonly EventReceiver Client = new();
        public readonly List<int> Applied = new();
        public int Count;
        public Func<int, bool> Refuse = _ => false;
        public Func<int, bool> Lose = _ => false;
        public bool LoseHello;

        public void Publish()
        {
            Count++;
            Flush();
        }

        public bool Flush(int budget = int.MaxValue) => Host.Flush(Count, budget, (_, index) =>
        {
            if (Refuse(index)) return false;
            if (Lose(index)) return true;
            if (Client.Accept(index, out var resend)) Applied.Add(index);
            else if (resend) _hello = true;
            return true;
        });

        private bool _hello;

        // One announcement period.
        public void Period()
        {
            Answer();
            Flush();
            Answer();
            if (Host.Received != Host.Sent) Hello(Client.Announced(Host.Sent));
            Flush();
        }

        private void Answer()
        {
            if (_hello) Hello(true);
            _hello = false;
        }

        private void Hello(bool resend)
        {
            if (!LoseHello) Host.OnHello(Client.Next, resend, Count);
        }

        public bool Complete => Applied.SequenceEqual(Enumerable.Range(0, Count));
    }

    public static void Run()
    {
        var link = new Link { Count = 200 };
        while (link.Host.Sent < link.Count) link.Flush(64);
        link.Period();
        Check(link.Complete && link.Host.Received == 200, "stream: a late joiner gets the history in order and confirms it");

        link = new Link { Refuse = index => index == 2 };
        for (var i = 0; i < 3; i++) link.Publish();
        Check(link.Applied.Count == 2 && link.Host.Sent == 2, "stream: a refused send is not counted as sent");
        link.Refuse = _ => false;
        link.Flush();
        Check(link.Complete, "stream: a refused last event is sent again without a later event");

        var lost = new HashSet<int> { 1 };
        link = new Link { Lose = lost.Remove };
        for (var i = 0; i < 4; i++) link.Publish();
        Check(link.Applied.SequenceEqual([0]), "stream: nothing after a gap is applied");
        link.Period();
        Check(link.Complete, "stream: a gap is filled in order, each event once");

        lost.Add(2);
        link = new Link { Lose = lost.Remove };
        for (var i = 0; i < 3; i++) link.Publish();
        Check(link.Applied.Count == 2, "stream: the lost last event is missing at first");
        link.Period();
        Check(link.Complete, "stream: the announcement recovers a lost last event");

        lost.Add(1);
        link = new Link { Lose = lost.Remove, LoseHello = true };
        for (var i = 0; i < 3; i++) link.Publish();
        link.Period();
        Check(link.Applied.Count == 1, "stream: a lost request leaves the gap open");
        link.LoseHello = false;
        link.Period();
        Check(link.Complete, "stream: a lost request is made again");

        link = new Link { Count = 3 };
        link.Flush();
        link.Host.OnHello(0, true, link.Count);
        link.Flush();
        Check(link.Complete, "stream: history sent twice is applied once");

        link = new Link { Lose = index => index is 1 or 4 };
        for (var i = 0; i < 5; i++) link.Publish();
        for (var i = 0; i < 4 * EventReceiver.MaxResends; i++) link.Period();
        Check(link.Applied.SequenceEqual([0, 2, 3]) && link.Client.GivenUp == 2 && link.Host.Received == 5,
            "stream: events that can never be read are given up, the others still arrive");

        var handshake = new Handshake();
        Check(!handshake.Due(100), "handshake: no hello before the raid starts");
        handshake.Start(0);
        var hellos = 0;
        for (var now = 0f; now < 300; now += 0.5f)
            if (handshake.Due(now)) hellos++;
        Check(hellos == Handshake.MaxAttempts && handshake is { Failed: true, Confirmed: false }, "handshake: a silent host gets a bounded number of hellos");
        handshake.Confirm();
        Check(handshake is { Confirmed: true, Failed: false }, "handshake: a late answer still counts");
        handshake.Start(400);
        Check(!handshake.Confirmed && handshake.Due(400) && !handshake.Due(401) && handshake.Due(402.5f), "handshake: a reconnect says hello again and retries");
        handshake.Confirm();
        Check(!handshake.Due(1000), "handshake: no hello once confirmed");
    }
}
