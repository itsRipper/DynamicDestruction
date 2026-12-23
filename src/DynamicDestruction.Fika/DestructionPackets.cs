using System;
using DynamicDestruction.Network;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using Fika.Core.Networking.LiteNetLib.Utils;
using UnityEngine;

namespace DynamicDestruction.Fika;

internal enum PacketStatus : byte
{
    Ok,
    OtherVersion,
    Invalid,
}

// Every packet is a version byte and a length-prefixed body. NetPacketProcessor reads the packets of one message
// back to back and an exception aborts the whole network poll, so a body is read through its own bounded reader:
// whatever it holds, exactly its declared length is consumed and nothing is thrown.
internal static class DestructionProtocol
{
    internal const byte Version = 4;
    private const int HeaderBytes = 3;

    private static readonly NetDataWriter Outgoing = new();
    private static readonly NetDataReader Incoming = new();

    internal static void Write(NetDataWriter writer, Action<NetDataWriter> body)
    {
        Outgoing.Reset();
        body(Outgoing);
        writer.Put(Version);
        writer.Put(checked((ushort)Outgoing.Length));
        writer.Put(Outgoing.Data, 0, Outgoing.Length);
    }

    // read returns false for values no peer of this version sends.
    internal static PacketStatus Read<T>(NetDataReader reader, out byte version, out T value, Func<NetDataReader, (bool Valid, T Value)> read)
    {
        value = default!;
        version = 0;
        if (reader.AvailableBytes < HeaderBytes)
        {
            reader.SkipBytes(reader.AvailableBytes);
            return PacketStatus.Invalid;
        }
        version = reader.GetByte();
        var length = reader.GetUShort();
        if (length > reader.AvailableBytes)
        {
            reader.SkipBytes(reader.AvailableBytes);
            return PacketStatus.Invalid;
        }
        var start = reader.Position;
        reader.SkipBytes(length);
        if (version != Version) return PacketStatus.OtherVersion;
        Incoming.SetSource(reader.RawData, start, start + length);
        try
        {
            var result = read(Incoming);
            if (!result.Valid || !Incoming.EndOfData) return PacketStatus.Invalid;
            value = result.Value;
            return PacketStatus.Ok;
        }
        // The reader's "not enough data" and the text decoder's invalid bytes.
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            return PacketStatus.Invalid;
        }
    }

    internal static void Put(NetDataWriter writer, Vector3 v)
    {
        writer.Put(v.x);
        writer.Put(v.y);
        writer.Put(v.z);
    }

    internal static Vector3 GetVector(NetDataReader reader) => new(reader.GetFloat(), reader.GetFloat(), reader.GetFloat());

    internal static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    internal static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);
}

// Client -> host. At raid start it asks for every event of the raid so far (Next 0, Resend); later it answers the
// host's HeadPacket with what arrived, or asks again from the first missing event.
internal struct HelloPacket : INetSerializable
{
    public PacketStatus Status;
    public byte Version;
    public int Next;
    public bool Resend;

    public void Serialize(NetDataWriter writer)
    {
        var (next, resend) = (Next, Resend);
        DestructionProtocol.Write(writer, body =>
        {
            body.Put(next);
            body.Put(resend);
        });
    }

    public void Deserialize(NetDataReader reader)
    {
        Status = DestructionProtocol.Read(reader, out Version, out (int Next, bool Resend) hello, body =>
        {
            var next = body.GetInt();
            return (next >= 0, (next, body.GetBool()));
        });
        (Next, Resend) = hello;
    }
}

// Host -> client: every event before Sent was sent to this client.
internal struct HeadPacket : INetSerializable
{
    public PacketStatus Status;
    public byte Version;
    public int Sent;

    public void Serialize(NetDataWriter writer)
    {
        var sent = Sent;
        DestructionProtocol.Write(writer, body => body.Put(sent));
    }

    public void Deserialize(NetDataReader reader) =>
        Status = DestructionProtocol.Read(reader, out Version, out Sent, body =>
        {
            var sent = body.GetInt();
            return (sent >= 0, sent);
        });
}

// Host -> client.
internal struct WallEventPacket : INetSerializable
{
    public PacketStatus Status;
    public byte Version;
    // Position in the host's event history of this raid.
    public int Index;
    public WallEvent Event;

    public void Serialize(NetDataWriter writer)
    {
        var index = Index;
        var e = Event;
        DestructionProtocol.Write(writer, body =>
        {
            body.Put(index);
            body.Put(e.WallId);
            body.Put(e.Impact.Sequence);
            body.Put(e.Impact.Point.U);
            body.Put(e.Impact.Point.V);
            body.Put(e.Impact.PlaneDistance);
            body.Put(e.Impact.Strength);
            body.Put((byte)e.Impact.Source);
            DestructionProtocol.Put(body, e.Position);
            DestructionProtocol.Put(body, e.Normal);
            body.Put((byte)e.Cue);
            body.Put(e.HasContact);
            if (!e.HasContact) return;
            DestructionProtocol.Put(body, e.ContactPoint);
            DestructionProtocol.Put(body, e.ContactNormal);
            body.Put(e.Shape.Thickness);
            body.Put(e.Shape.Unpaired);
            body.Put(e.Shape.Left);
            body.Put(e.Shape.Right);
            body.Put(e.Shape.Down);
            body.Put(e.Shape.Up);
        });
    }

    public void Deserialize(NetDataReader reader)
    {
        Status = DestructionProtocol.Read(reader, out Version, out (int Index, WallEvent Event) packet, body =>
        {
            var index = body.GetInt();
            var e = new WallEvent { WallId = body.GetString() };
            var sequence = body.GetInt();
            var point = new Point2(body.GetDouble(), body.GetDouble());
            var distance = body.GetDouble();
            var strength = body.GetDouble();
            e.Impact = new WallImpact(point, distance, sequence, (ImpactSource)body.GetByte(), strength);
            e.Position = DestructionProtocol.GetVector(body);
            e.Normal = DestructionProtocol.GetVector(body);
            e.Cue = (BreachCue)body.GetByte();
            e.HasContact = body.GetBool();
            if (e.HasContact)
            {
                e.ContactPoint = DestructionProtocol.GetVector(body);
                e.ContactNormal = DestructionProtocol.GetVector(body);
                e.Shape = new ContactShape
                {
                    Thickness = body.GetFloat(), Unpaired = body.GetBool(),
                    Left = body.GetFloat(), Right = body.GetFloat(), Down = body.GetFloat(), Up = body.GetFloat(),
                };
            }
            return (index >= 0 && Valid(e), (index, e));
        });
        (Index, Event) = packet;
    }

    private static bool Valid(in WallEvent e) =>
        e.WallId.Length > 0 && e.Impact.Sequence > 0 && e.Impact.Source <= ImpactSource.Collapse && e.Cue <= BreachCue.Charge &&
        DestructionProtocol.Finite(e.Impact.Point.U) && DestructionProtocol.Finite(e.Impact.Point.V) &&
        DestructionProtocol.Finite(e.Impact.PlaneDistance) && DestructionProtocol.Finite(e.Impact.Strength) &&
        DestructionProtocol.Finite(e.Position) && DestructionProtocol.Finite(e.Normal) &&
        DestructionProtocol.Finite(e.ContactPoint) && DestructionProtocol.Finite(e.ContactNormal) &&
        DestructionProtocol.Finite(e.Shape.Thickness) && DestructionProtocol.Finite(e.Shape.Left) &&
        DestructionProtocol.Finite(e.Shape.Right) && DestructionProtocol.Finite(e.Shape.Down) && DestructionProtocol.Finite(e.Shape.Up);
}

// Client -> host. No strength and no sender: the host knows both itself.
internal struct StrikePacket : INetSerializable
{
    public PacketStatus Status;
    public byte Version;
    public StrikeRequest Request;

    public void Serialize(NetDataWriter writer)
    {
        var r = Request;
        DestructionProtocol.Write(writer, body =>
        {
            body.Put((byte)r.Source);
            body.Put(r.Question);
            body.Put(r.WallId);
            DestructionProtocol.Put(body, r.Position);
            DestructionProtocol.Put(body, r.Normal);
        });
    }

    public void Deserialize(NetDataReader reader) =>
        Status = DestructionProtocol.Read(reader, out Version, out Request, body =>
        {
            var r = new StrikeRequest
            {
                Source = (ImpactSource)body.GetByte(), Question = body.GetInt(), WallId = body.GetString(),
                Position = DestructionProtocol.GetVector(body), Normal = DestructionProtocol.GetVector(body),
            };
            return (r.Source.Tool() && (r.Question == 0 || r.Question > 0 && r.Source.Placed()) && DestructionProtocol.Finite(r.Position) && DestructionProtocol.Finite(r.Normal), r);
        });
}

// Host -> client: whether the charge the client asked about can go there.
internal struct AnswerPacket : INetSerializable
{
    public PacketStatus Status;
    public byte Version;
    public PlacementAnswer Answer;

    public void Serialize(NetDataWriter writer)
    {
        var answer = Answer;
        DestructionProtocol.Write(writer, body =>
        {
            body.Put(answer.Question);
            body.Put(answer.WallId);
        });
    }

    public void Deserialize(NetDataReader reader) =>
        Status = DestructionProtocol.Read(reader, out Version, out Answer, body =>
        {
            var answer = new PlacementAnswer { Question = body.GetInt(), WallId = body.GetString() };
            return (answer.Question > 0, answer);
        });
}
