using System.Collections.Generic;
using DynamicDestruction.Pure.Walls;
using UnityEngine;

namespace DynamicDestruction.Network;

internal enum NetRole
{
    Local,
    Host,
    Client,
}

public enum BreachCue : byte
{
    None,
    Blow,
    Torch,
    Charge,
}

// The patch the host measured. A peer builds it from these values instead of probing itself: players, debris
// and local settings change what its own probes would find.
public struct ContactShape
{
    public float Thickness;
    public bool Unpaired;
    public float Left;
    public float Right;
    public float Down;
    public float Up;

    internal bool Same(in ContactShape other) =>
        Thickness == other.Thickness && Unpaired == other.Unpaired &&
        Left == other.Left && Right == other.Right && Down == other.Down && Up == other.Up;
}

// One impact as the host applied it. Contact patches are created on demand from a hit, so a peer that does not
// know the wall rebuilds it from the host's hit and shape, which gives the same id and outline.
public struct WallEvent
{
    public string WallId;
    public WallImpact Impact;
    public Vector3 Position;
    public Vector3 Normal;
    public bool HasContact;
    public Vector3 ContactPoint;
    public Vector3 ContactNormal;
    public ContactShape Shape;
    public BreachCue Cue;
    // The client whose tool caused it, as numbered by the integration on the host; 0 for the host itself.
    public int Origin;
}

// A client's tool hit or detonation; the host resolves the wall and applies it with its own strength.
public struct StrikeRequest
{
    // Not 0: only asks whether a charge can go here; the host replies with a PlacementAnswer.
    public int Question;
    // The wall as the client knows it, for a surface EFT has switched off around the host.
    public string WallId;
    public ImpactSource Source;
    public Vector3 Position;
    public Vector3 Normal;
    // Set by the integration on the host from the connection, never sent.
    public int Origin;
}

public struct PlacementAnswer
{
    public int Question;
    // Empty: refused.
    public string WallId;
    // The client that asked, as in StrikeRequest; never sent.
    public int Origin;
}

// The plugin's side of co-op, free of Fika types (see FikaIntegrationLoader). In a Fika raid the host is the only
// authority over wall state: it resolves explosions, tool hits and collapse, and clients replay its events in
// order. Packets arrive on the main thread during Fika's poll; the session drains them in its tick.
public static class DestructionNetwork
{
    public static int ApiVersion => 3;

    // Fika.Core is loaded, whether or not the integration works: walls stay intact in a Fika raid without it.
    public static bool FikaLoaded { get; internal set; }
    // Set by the integration once its packets are registered for the current raid.
    public static bool Ready { get; set; }
    public static bool IsHost { get; set; }

    public static event System.Action<WallEvent>? Published;
    public static event System.Action<StrikeRequest>? Requested;
    public static event System.Action<PlacementAnswer>? Answered;

    internal static readonly List<WallEvent> Events = new();
    internal static readonly List<StrikeRequest> Requests = new();
    internal static readonly List<PlacementAnswer> Answers = new();

    internal static NetRole? SessionRole() => !FikaLoaded ? NetRole.Local : !Ready ? null : IsHost ? NetRole.Host : NetRole.Client;

    public static void Receive(WallEvent wallEvent) => Events.Add(wallEvent);

    public static void Receive(StrikeRequest request) => Requests.Add(request);

    public static void Receive(PlacementAnswer answer) => Answers.Add(answer);

    public static void Reset()
    {
        Events.Clear();
        Requests.Clear();
        Answers.Clear();
    }

    internal static void Publish(WallEvent wallEvent) => Published?.Invoke(wallEvent);

    internal static void Request(StrikeRequest request) => Requested?.Invoke(request);

    internal static void Answer(PlacementAnswer answer) => Answered?.Invoke(answer);
}
