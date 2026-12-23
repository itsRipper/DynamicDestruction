using System;
using System.Collections.Generic;
using BepInEx.Logging;
using DynamicDestruction.Network;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using UnityEngine;

namespace DynamicDestruction.Fika;

// Routing: never Fika's broadcast flag. The host relays a broadcast before parsing it, and a peer without these
// packet types throws in NetPacketProcessor and loses the rest of that network poll (players freeze, extracts hang).
// Clients send to the host only; the host sends to peers that said hello with this protocol.
internal sealed class FikaBridge
{
    private const float AnnounceSeconds = 2f;
    private const float RetrySeconds = 1f;
    // A late joiner gets a long raid's history over several frames.
    private const int EventsPerFrame = 64;

    private readonly ManualLogSource _log;
    private readonly List<WallEventPacket> _history = new();
    private readonly List<EventSender> _peers = new();
    private readonly Queue<StrikePacket> _strikes = new();
    private readonly Func<EventSender, int, bool> _sendEvent;
    private EventReceiver _receiver = new();
    private Handshake _handshake = new();
    private IFikaNetworkManager? _manager;
    private int _live = -1;
    private float _announceAt, _retryAt;
    private bool _versionWarned, _failing;
    private int _sent, _requests, _received, _resends, _rejected, _otherVersion, _failures;

    internal FikaBridge(ManualLogSource log)
    {
        _log = log;
        _sendEvent = SendEvent;
        FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(OnManagerCreated);
        FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerDestroyedEvent>(OnManagerDestroyed);
        FikaEventDispatcher.SubscribeEvent<FikaRaidStartedEvent>(OnRaidStarted);
        FikaEventDispatcher.SubscribeEvent<PeerDisconnectedEvent>(OnPeerDisconnected);
        DestructionNetwork.Published += OnPublished;
        DestructionNetwork.Requested += OnRequested;
        DestructionNetwork.Answered += OnAnswered;
    }

    private void OnManagerCreated(FikaNetworkManagerCreatedEvent e)
    {
        Clear();
        try
        {
            _manager = e.Manager;
            _manager.RegisterPacket<HelloPacket, NetPeer>(OnHello);
            _manager.RegisterPacket<HeadPacket, NetPeer>(OnHead);
            _manager.RegisterPacket<WallEventPacket, NetPeer>(OnWallEvent);
            _manager.RegisterPacket<StrikePacket, NetPeer>(OnStrike);
            _manager.RegisterPacket<AnswerPacket, NetPeer>(OnAnswer);
            DestructionNetwork.IsHost = FikaBackendUtils.IsServer;
            DestructionNetwork.Ready = true;
            _log.LogInfo("DD_NET_READY role=" + (DestructionNetwork.IsHost ? "host" : "client") + " protocol=" + DestructionProtocol.Version);
        }
        catch (Exception ex)
        {
            _manager = null;
            DestructionNetwork.Ready = false;
            _log.LogError("Dynamic Destruction packets could not be registered; walls stay intact in this raid: " + ex);
        }
    }

    private void OnManagerDestroyed(FikaNetworkManagerDestroyedEvent e)
    {
        if (_manager != null)
            _log.LogInfo("DD_NET_STATS sent=" + _sent + " requests=" + _requests + " received=" + _received + " history=" + _history.Count
                + " peers=" + _peers.Count + " next=" + _receiver.Next + " resends=" + _resends + " givenUp=" + _receiver.GivenUp
                + " unsentRequests=" + _strikes.Count + " rejected=" + _rejected + " otherVersion=" + _otherVersion + " failures=" + _failures);
        Clear();
    }

    private void Clear()
    {
        _manager = null;
        DestructionNetwork.Ready = false;
        DestructionNetwork.Reset();
        _history.Clear();
        _peers.Clear();
        _strikes.Clear();
        _receiver = new EventReceiver();
        _handshake = new Handshake();
        _live = -1;
        _announceAt = _retryAt = 0;
        _failing = false;
        _sent = _requests = _received = _resends = _rejected = _otherVersion = _failures = 0;
    }

    // Also raised after a reconnect: the host answers with the whole raid so far.
    private void OnRaidStarted(FikaRaidStartedEvent e)
    {
        if (_manager != null && !FikaBackendUtils.IsServer) _handshake.Start(Time.unscaledTime);
    }

    private void OnPeerDisconnected(PeerDisconnectedEvent e)
    {
        if (e.Peer != null && Find(e.Peer) is { } peer) _peers.Remove(peer);
    }

    internal void Tick()
    {
        if (_manager == null) return;
        var now = Time.unscaledTime;
        if (FikaBackendUtils.IsServer)
        {
            Flush();
            if (now < _announceAt) return;
            _announceAt = now + AnnounceSeconds;
            foreach (var peer in _peers)
                if (peer.Received != peer.Sent) Announce(peer);
            return;
        }
        if (_handshake.Failed) return;
        if (_handshake.Due(now)) Hello(resend: true);
        else if (_handshake.Failed)
        {
            _strikes.Clear();
            _log.LogWarning("The host does not answer: it runs another Dynamic Destruction version or none. Walls stay intact on this machine.");
        }
        if (_strikes.Count != 0 && _handshake.Confirmed && now >= _retryAt) SendStrikes();
    }

    // Host side.

    private void OnPublished(WallEvent wallEvent)
    {
        if (_manager == null || !FikaBackendUtils.IsServer) return;
        _history.Add(new WallEventPacket { Index = _history.Count, Event = wallEvent });
        _live = _history.Count - 1;
        Flush();
        _live = -1;
    }

    private void Flush()
    {
        for (var i = _peers.Count - 1; i >= 0; i--)
        {
            var peer = _peers[i];
            if (peer.Sent == _history.Count || Time.unscaledTime < peer.RetryAt) continue;
            if (_manager!.GetPeerById(peer.PeerId) == null) _peers.RemoveAt(i);
            else if (!peer.Flush(_history.Count, EventsPerFrame, _sendEvent)) peer.RetryAt = Time.unscaledTime + RetrySeconds;
        }
    }

    private bool SendEvent(EventSender to, int index)
    {
        var packet = _history[index];
        // Only a blast happening now is seen and heard; history shows the result. The player whose tool did it
        // already played it.
        if (index != _live || packet.Event.Origin == Origin(to.PeerId)) packet.Event.Cue = BreachCue.None;
        if (!SendTo(to.PeerId, ref packet)) return false;
        _sent++;
        return true;
    }

    private void Announce(EventSender peer)
    {
        var head = new HeadPacket { Sent = peer.Sent };
        SendTo(peer.PeerId, ref head);
    }

    private void OnHello(HelloPacket packet, NetPeer peer)
    {
        if (!Readable(packet.Status, packet.Version) || _manager == null || !FikaBackendUtils.IsServer || peer == null) return;
        var sender = Find(peer);
        if (sender == null)
        {
            _peers.Add(sender = new EventSender(peer.Id));
            _log.LogInfo("DD_NET_PEER peer=" + peer.Id + " history=" + _history.Count + " peers=" + _peers.Count);
        }
        sender.OnHello(packet.Next, packet.Resend, _history.Count);
        if (!packet.Resend) return;
        if (packet.Next != 0) _resends++;
        Announce(sender);
    }

    private void OnStrike(StrikePacket packet, NetPeer peer)
    {
        if (!Readable(packet.Status, packet.Version) || !FikaBackendUtils.IsServer) return;
        if (peer == null || Find(peer) == null)
        {
            _rejected++;
            return;
        }
        _received++;
        packet.Request.Origin = Origin(peer.Id);
        DestructionNetwork.Receive(packet.Request);
    }

    // A lost answer costs nothing: the client gives up waiting and keeps its charge.
    private void OnAnswered(PlacementAnswer answer)
    {
        if (_manager == null || !FikaBackendUtils.IsServer) return;
        var packet = new AnswerPacket { Answer = answer };
        SendTo(PeerOf(answer.Origin), ref packet);
    }

    private EventSender? Find(NetPeer peer)
    {
        foreach (var known in _peers)
            if (known.PeerId == peer.Id) return known;
        return null;
    }

    // LiteNetLib numbers peers from 0, which here means the host itself.
    private static int Origin(int peerId) => peerId + 1;
    private static int PeerOf(int origin) => origin - 1;

    // Client side.

    private void OnRequested(StrikeRequest request)
    {
        if (_manager == null || FikaBackendUtils.IsServer || _handshake.Failed) return;
        // A question is answered now or not at all.
        if (request.Question != 0 && !_handshake.Confirmed) return;
        _strikes.Enqueue(new StrikePacket { Request = request });
        if (_handshake.Confirmed && Time.unscaledTime >= _retryAt) SendStrikes();
    }

    private void SendStrikes()
    {
        while (_strikes.Count != 0)
        {
            var packet = _strikes.Peek();
            if (!SendToHost(ref packet))
            {
                _retryAt = Time.unscaledTime + RetrySeconds;
                return;
            }
            _strikes.Dequeue();
            _requests++;
        }
    }

    private void Hello(bool resend)
    {
        var hello = new HelloPacket { Next = _receiver.Next, Resend = resend };
        SendToHost(ref hello);
        if (_handshake.Confirmed && resend) _resends++;
    }

    private void OnHead(HeadPacket packet, NetPeer peer)
    {
        if (!Readable(packet.Status, packet.Version) || FikaBackendUtils.IsServer) return;
        _handshake.Confirm();
        Hello(_receiver.Announced(packet.Sent));
    }

    private void OnWallEvent(WallEventPacket packet, NetPeer peer)
    {
        if (!Readable(packet.Status, packet.Version) || FikaBackendUtils.IsServer) return;
        if (_receiver.Accept(packet.Index, out var resend))
        {
            _received++;
            DestructionNetwork.Receive(packet.Event);
        }
        else if (resend) Hello(resend: true);
    }

    private void OnAnswer(AnswerPacket packet, NetPeer peer)
    {
        if (Readable(packet.Status, packet.Version) && !FikaBackendUtils.IsServer) DestructionNetwork.Receive(packet.Answer);
    }

    private bool SendTo<T>(int peerId, ref T packet) where T : global::Fika.Core.Networking.LiteNetLib.Utils.INetSerializable
    {
        var peer = _manager!.GetPeerById(peerId);
        if (peer == null) return false;
        try
        {
            _manager.SendDataToPeer(ref packet, DeliveryMethod.ReliableOrdered, peer);
            _failing = false;
            return true;
        }
        catch (Exception ex)
        {
            SendFailed(ex);
            return false;
        }
    }

    private bool SendToHost<T>(ref T packet) where T : global::Fika.Core.Networking.LiteNetLib.Utils.INetSerializable
    {
        try
        {
            _manager!.SendData(ref packet, DeliveryMethod.ReliableOrdered, broadcast: false);
            _failing = false;
            return true;
        }
        catch (Exception ex)
        {
            SendFailed(ex);
            return false;
        }
    }

    // Retried every second: one line per series.
    private void SendFailed(Exception error)
    {
        _failures++;
        if (!_failing) _log.LogWarning("DD_NET_SEND_FAILED " + error.Message);
        _failing = true;
    }

    private bool Readable(PacketStatus status, byte version)
    {
        if (status == PacketStatus.Ok) return true;
        if (status == PacketStatus.Invalid)
        {
            if (_rejected++ == 0) _log.LogWarning("DD_NET_INVALID a malformed Dynamic Destruction packet was ignored.");
            return false;
        }
        _otherVersion++;
        if (!_versionWarned)
        {
            _versionWarned = true;
            _log.LogWarning("A co-op peer runs Dynamic Destruction network protocol " + version + " (this machine: " + DestructionProtocol.Version
                + "); its walls are not synchronised. Every player needs the same Dynamic Destruction version.");
        }
        return false;
    }
}
