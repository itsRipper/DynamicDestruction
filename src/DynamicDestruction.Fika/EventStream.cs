using System;

namespace DynamicDestruction.Fika;

// The host numbers its wall events from 0 in the order it applied them. A client takes them only in that order and
// asks again from the first one it misses, so an event lost on either side (a failed send, or another mod's
// exception that aborts a network poll) can never leave a hole in its walls. The host regularly announces how far
// it has sent, which also reveals the loss of the last event.

// Client end.
internal sealed class EventReceiver
{
    // The same event is asked for this often before it is given up, so one that can never be read does not stop
    // every later one.
    internal const int MaxResends = 5;

    private int _resends;
    private bool _asked;

    internal int Next { get; private set; }
    internal int GivenUp { get; private set; }

    // resend: ask the host to send again from Next.
    internal bool Accept(int index, out bool resend)
    {
        resend = false;
        if (index < Next) return false;
        if (index > Next && _resends < MaxResends)
        {
            // Everything still in flight after a gap arrives too; one request covers it.
            resend = !_asked;
            if (resend) Ask();
            return false;
        }
        Advance(index);
        Next++;
        return true;
    }

    // sent: every event before it was sent, on the same ordered channel. True: some of them are missing.
    internal bool Announced(int sent)
    {
        if (sent <= Next) return false;
        if (_resends < MaxResends)
        {
            Ask();
            return true;
        }
        Advance(sent);
        return false;
    }

    private void Ask()
    {
        _asked = true;
        _resends++;
    }

    private void Advance(int index)
    {
        GivenUp += index - Next;
        Next = index;
        _resends = 0;
        _asked = false;
    }
}

// Host end, one per client that said hello.
internal sealed class EventSender
{
    internal EventSender(int peerId) => PeerId = peerId;

    internal int PeerId { get; }
    internal int Sent { get; private set; }
    internal int Received { get; private set; }
    // Not before this time after a failed send.
    internal float RetryAt { get; set; }

    internal void OnHello(int next, bool resend, int count)
    {
        Received = Math.Min(next, count);
        if (resend) Sent = Received;
    }

    // Sends in order until send fails (false: tried again later, from the same event) or the budget is used up.
    internal bool Flush(int count, int budget, Func<EventSender, int, bool> send)
    {
        for (; Sent < count && budget > 0; budget--)
        {
            if (!send(this, Sent)) return false;
            Sent++;
        }
        return true;
    }
}

// How often a client says hello before it concludes that the host does not take part. A host without this mod
// throws on the unknown packet and loses the rest of that network poll, so the attempts are few and spread out.
internal sealed class Handshake
{
    internal const int MaxAttempts = 5;
    private const float FirstDelay = 2f;

    private bool _started;
    private int _attempts;
    private float _nextAt;

    internal bool Confirmed { get; private set; }
    internal bool Failed { get; private set; }

    internal void Start(float now)
    {
        _started = true;
        _attempts = 0;
        _nextAt = now;
        Confirmed = Failed = false;
    }

    internal void Confirm()
    {
        if (!_started) return;
        Confirmed = true;
        Failed = false;
    }

    // True: send a hello now.
    internal bool Due(float now)
    {
        if (!_started || Confirmed || Failed || now < _nextAt) return false;
        if (_attempts == MaxAttempts)
        {
            Failed = true;
            return false;
        }
        _nextAt = now + FirstDelay * (1 << _attempts);
        _attempts++;
        return true;
    }
}
