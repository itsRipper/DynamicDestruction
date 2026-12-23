using DynamicDestruction.Network;
using DynamicDestruction.Pure.Geometry;
using DynamicDestruction.Pure.Walls;
using Fika.Core.Networking.LiteNetLib.Utils;
using UnityEngine;
using static DynamicDestruction.Tests.TestKit;

namespace DynamicDestruction.Fika.Tests;

// A packet that misreads or throws takes the rest of Fika's network poll with it, so each case also checks that
// the packet after it is still read.
internal static class PacketTests
{
    private const int Marker = 0x5A17C0DE;

    private static WallEventPacket Event(bool contact = true) => new()
    {
        Index = 7,
        Event = new WallEvent
        {
            WallId = "factory4.contact.1.000", Impact = new WallImpact(new Point2(0.1, -0.2), 0.3, 4, ImpactSource.Trace, 0.075),
            Position = new Vector3(1, 2, 3), Normal = new Vector3(0, 0, 1), Cue = BreachCue.Torch, HasContact = contact,
            ContactPoint = contact ? new Vector3(1.1f, 2.2f, 3.3f) : default, ContactNormal = contact ? new Vector3(0, 0, 1) : default,
            Shape = contact ? new ContactShape { Thickness = 0.12f, Unpaired = true, Left = 1, Right = 0.5f, Down = 0.25f, Up = 1.35f } : default,
        },
    };

    private static NetDataWriter Bytes<T>(T packet) where T : INetSerializable
    {
        var writer = new NetDataWriter();
        packet.Serialize(writer);
        return writer;
    }

    // Reads packet T with a marker behind it; intact: the marker was still there.
    private static T Read<T>(byte[] data, int length, out bool intact) where T : INetSerializable, new()
    {
        var writer = new NetDataWriter();
        // Offset, as in a real message that starts with Fika's own header.
        writer.Put((byte)9);
        writer.Put(data, 0, length);
        writer.Put(Marker);
        var reader = new NetDataReader(writer);
        reader.GetByte();
        var packet = new T();
        packet.Deserialize(reader);
        intact = reader.AvailableBytes == 4 && reader.GetInt() == Marker;
        return packet;
    }

    private static WallEventPacket Changed(Func<WallEventPacket, WallEventPacket> change, out bool intact)
    {
        var writer = Bytes(change(Event()));
        return Read<WallEventPacket>(writer.Data, writer.Length, out intact);
    }

    private static byte[] Raw(byte version, ushort length, byte[] body)
    {
        var writer = new NetDataWriter();
        writer.Put(version);
        writer.Put(length);
        writer.Put(body);
        return writer.Data[..writer.Length];
    }

    public static void Run()
    {
        var sent = Event();
        var bytes = Bytes(sent);
        var got = Read<WallEventPacket>(bytes.Data, bytes.Length, out var intact);
        Check(got.Status == PacketStatus.Ok && intact && got.Index == sent.Index && got.Event.Equals(sent.Event), "packet: a contact event survives the wire bit for bit");
        bytes = Bytes(Event(contact: false));
        got = Read<WallEventPacket>(bytes.Data, bytes.Length, out intact);
        Check(got.Status == PacketStatus.Ok && intact && got.Event.Equals(Event(contact: false).Event), "packet: a wall event without a contact patch survives the wire");

        var strike = new StrikePacket { Request = new StrikeRequest { Source = ImpactSource.Pack, Question = 3, WallId = "factory4.auto.w1", Position = new Vector3(4, 5, 6), Normal = new Vector3(0, 1, 0) } };
        bytes = Bytes(strike);
        var gotStrike = Read<StrikePacket>(bytes.Data, bytes.Length, out intact);
        Check(gotStrike.Status == PacketStatus.Ok && intact && gotStrike.Request.Equals(strike.Request), "packet: a strike survives the wire");
        bytes = Bytes(new HelloPacket { Next = 12, Resend = true });
        var hello = Read<HelloPacket>(bytes.Data, bytes.Length, out intact);
        Check(hello is { Status: PacketStatus.Ok, Next: 12, Resend: true } && intact, "packet: a hello survives the wire");
        bytes = Bytes(new HeadPacket { Sent = 33 });
        var head = Read<HeadPacket>(bytes.Data, bytes.Length, out intact);
        Check(head is { Status: PacketStatus.Ok, Sent: 33 } && intact, "packet: a head survives the wire");

        // A body cut short but declared as such must not borrow bytes from the packet behind it.
        bytes = Bytes(Event());
        var body = bytes.Data[3..bytes.Length];
        var safe = true;
        for (var length = 0; length < body.Length; length++)
        {
            var raw = Raw(DestructionProtocol.Version, (ushort)length, body[..length]);
            safe &= Read<WallEventPacket>(raw, raw.Length, out intact).Status == PacketStatus.Invalid && intact;
        }
        Check(safe, "packet: a short body is refused at every length and the next packet is read");

        var longer = Raw(DestructionProtocol.Version, (ushort)(body.Length + 1), [.. body, 1]);
        Check(Read<WallEventPacket>(longer, longer.Length, out intact).Status == PacketStatus.Invalid && intact, "packet: a body with bytes left over is refused");

        var other = Raw(DestructionProtocol.Version + 1, 5, [1, 2, 3, 4, 5]);
        Check(Read<WallEventPacket>(other, other.Length, out intact).Status == PacketStatus.OtherVersion && intact, "packet: another version is skipped whole");

        // The message itself ends early: the rest is unreadable, but nothing throws.
        safe = true;
        for (var length = 0; length < bytes.Length; length++)
        {
            var reader = new NetDataReader(bytes.Data, 0, length);
            var packet = new WallEventPacket();
            packet.Deserialize(reader);
            safe &= packet.Status == PacketStatus.Invalid && reader.AvailableBytes == 0;
        }
        Check(safe, "packet: a truncated message is refused at every length and used up");

        got = Changed(p => { p.Event.Position.y = float.NaN; return p; }, out intact);
        Check(got.Status == PacketStatus.Invalid && intact && got.Event.WallId == null, "packet: a NaN position is refused");
        got = Changed(p => { p.Event.Impact = new WallImpact(new Point2(double.PositiveInfinity, 0), 0, 1, ImpactSource.Hammer); return p; }, out intact);
        Check(got.Status == PacketStatus.Invalid && intact, "packet: an infinite impact point is refused");
        got = Changed(p => { p.Event.Impact = new WallImpact(new Point2(0, 0), 0, 1, (ImpactSource)200); return p; }, out intact);
        Check(got.Status == PacketStatus.Invalid && intact, "packet: an unknown impact source is refused");
        got = Changed(p => { p.Event.Cue = (BreachCue)9; return p; }, out intact);
        Check(got.Status == PacketStatus.Invalid && intact, "packet: an unknown cue is refused");

        foreach (var wallId in new[] { "factory4.auto.w1", "" })
        {
            var answer = new AnswerPacket { Answer = new PlacementAnswer { Question = 3, WallId = wallId } };
            bytes = Bytes(answer);
            var gotAnswer = Read<AnswerPacket>(bytes.Data, bytes.Length, out intact);
            Check(gotAnswer.Status == PacketStatus.Ok && intact && gotAnswer.Answer.Equals(answer.Answer), "packet: a " + (wallId == "" ? "refusal" : "grant") + " survives the wire");
        }

        strike.Request.Source = ImpactSource.Hammer;
        bytes = Bytes(strike);
        Check(Read<StrikePacket>(bytes.Data, bytes.Length, out intact).Status == PacketStatus.Invalid && intact, "packet: only a charge is asked about");
        strike.Request.Question = 0;
        strike.Request.Source = ImpactSource.Rocket;
        bytes = Bytes(strike);
        Check(Read<StrikePacket>(bytes.Data, bytes.Length, out intact).Status == PacketStatus.Invalid && intact, "packet: a client cannot ask for anything but a tool hit");
    }
}
