using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Assets;

namespace DynamicDestruction.Pure.Geometry;

public enum VertexSlot
{
    Position = 0,
    Normal = 1,
    Tangent = 2,
    Color = 3,
    TexCoord0 = 4,
    TexCoord1 = 5,
    TexCoord2 = 6,
    TexCoord3 = 7,
    TexCoord4 = 8,
    TexCoord5 = 9,
    TexCoord6 = 10,
    TexCoord7 = 11,
    BlendWeight = 12,
    BlendIndices = 13,
}

public enum VertexFormat
{
    Float32 = 0,
    Float16 = 1,
    UNorm8 = 2,
    SNorm8 = 3,
    UNorm16 = 4,
    SNorm16 = 5,
    UInt8 = 6,
    SInt8 = 7,
    UInt16 = 8,
    SInt16 = 9,
    UInt32 = 10,
    SInt32 = 11,
}

public readonly struct VertexAttribute
{
    public VertexAttribute(VertexSlot slot, VertexFormat format, int dimension, int stream, int offset)
    {
        Slot = slot;
        Format = format;
        Dimension = dimension;
        Stream = stream;
        Offset = offset;
    }

    public VertexSlot Slot { get; }
    public VertexFormat Format { get; }
    public int Dimension { get; }
    public int Stream { get; }
    public int Offset { get; }
    public int Size => Dimension * VertexLayout.ComponentSize(Format);

    public override string ToString() => Slot + ":" + Format + "x" + Dimension + "@s" + Stream + "+" + Offset;
}

// Unity packs the attributes of a stream in slot order without gaps and starts each stream 16-byte aligned; a layout
// that breaks that rule cannot be recreated with Mesh.SetVertexBufferParams and is rejected.
public sealed class VertexLayout
{
    private readonly VertexAttribute?[] _bySlot = new VertexAttribute?[14];

    public VertexLayout(IReadOnlyList<VertexAttribute> attributes)
    {
        var list = new List<VertexAttribute>(attributes);
        list.Sort((a, b) => a.Slot.CompareTo(b.Slot));
        Attributes = list;
        var streamCount = 0;
        foreach (var attribute in list)
        {
            if (_bySlot[(int)attribute.Slot] != null) throw new ArgumentException("Duplicate vertex slot " + attribute.Slot + ".");
            if (attribute.Dimension < 1 || attribute.Dimension > 4) throw new ArgumentException("Bad dimension for " + attribute + ".");
            _bySlot[(int)attribute.Slot] = attribute;
            streamCount = Math.Max(streamCount, attribute.Stream + 1);
        }
        if (_bySlot[(int)VertexSlot.Position] == null) throw new ArgumentException("Layout has no position.");
        var position = _bySlot[(int)VertexSlot.Position]!.Value;
        if (position.Format != VertexFormat.Float32 || position.Dimension != 3) throw new NotSupportedException("Position must be Float32x3, is " + position + ".");
        Strides = new int[streamCount];
        UnityOrder = true;
        foreach (var attribute in list)
        {
            if (attribute.Offset != Strides[attribute.Stream]) UnityOrder = false;
            Strides[attribute.Stream] += attribute.Size;
        }
        if (UnityOrder) return;
        // A few game meshes (half-float normals with format flags) store a stream's attributes in another
        // order (UV0 before the tangent). Accepted when they tile the stream without gaps or overlaps;
        // MeshData repacks them into slot order (Packed) before anything is rebuilt from them.
        foreach (var attribute in list)
            foreach (var other in list)
            {
                if (other.Slot == attribute.Slot || other.Stream != attribute.Stream) continue;
                if (attribute.Offset < other.Offset + other.Size && other.Offset < attribute.Offset + attribute.Size)
                    throw new NotSupportedException("Vertex attributes " + attribute + " and " + other + " overlap.");
            }
        foreach (var attribute in list)
            if (attribute.Offset + attribute.Size > Strides[attribute.Stream])
                throw new NotSupportedException("Vertex attribute " + attribute + " leaves a gap in stream " + attribute.Stream + ".");
    }

    public bool UnityOrder { get; }

    public VertexLayout Packed()
    {
        if (UnityOrder) return this;
        var offsets = new int[StreamCount];
        var packed = new List<VertexAttribute>(Attributes.Count);
        foreach (var attribute in Attributes)
        {
            packed.Add(new VertexAttribute(attribute.Slot, attribute.Format, attribute.Dimension, attribute.Stream, offsets[attribute.Stream]));
            offsets[attribute.Stream] += attribute.Size;
        }
        return new VertexLayout(packed);
    }

    public IReadOnlyList<VertexAttribute> Attributes { get; }
    public int[] Strides { get; }
    public int StreamCount => Strides.Length;

    public VertexAttribute? Find(VertexSlot slot) => _bySlot[(int)slot];

    public static VertexLayout FromChannels(IReadOnlyList<ChannelInfo> channels)
    {
        var attributes = new List<VertexAttribute>();
        for (var slot = 0; slot < channels.Count; slot++)
        {
            var channel = channels[slot];
            if (channel.Dimension == 0) continue;
            attributes.Add(new VertexAttribute((VertexSlot)slot, (VertexFormat)channel.Format, channel.Dimension, channel.Stream, channel.Offset));
        }
        return new VertexLayout(attributes);
    }

    public int[] StreamOffsets(int vertexCount)
    {
        var offsets = new int[StreamCount];
        var offset = 0;
        for (var stream = 0; stream < StreamCount; stream++)
        {
            offsets[stream] = offset;
            offset += vertexCount * Strides[stream];
            offset = (offset + 15) & ~15;
        }
        return offsets;
    }

    public int SerializedSize(int vertexCount)
    {
        var size = 0;
        for (var stream = 0; stream < StreamCount; stream++)
        {
            size += vertexCount * Strides[stream];
            if (stream < StreamCount - 1) size = (size + 15) & ~15;
        }
        return size;
    }

    public bool SameAs(VertexLayout other)
    {
        if (other.Attributes.Count != Attributes.Count) return false;
        for (var index = 0; index < Attributes.Count; index++)
        {
            var a = Attributes[index];
            var b = other.Attributes[index];
            if (a.Slot != b.Slot || a.Format != b.Format || a.Dimension != b.Dimension || a.Stream != b.Stream) return false;
        }
        return true;
    }

    public override string ToString() => string.Join(",", Attributes);

    public static int ComponentSize(VertexFormat format)
    {
        switch (format)
        {
            case VertexFormat.Float32:
            case VertexFormat.UInt32:
            case VertexFormat.SInt32:
                return 4;
            case VertexFormat.Float16:
            case VertexFormat.UNorm16:
            case VertexFormat.SNorm16:
            case VertexFormat.UInt16:
            case VertexFormat.SInt16:
                return 2;
            case VertexFormat.UNorm8:
            case VertexFormat.SNorm8:
            case VertexFormat.UInt8:
            case VertexFormat.SInt8:
                return 1;
            default:
                throw new NotSupportedException("Vertex format " + format + ".");
        }
    }

    public static bool IsInteger(VertexFormat format) =>
        format == VertexFormat.UInt8 || format == VertexFormat.SInt8 || format == VertexFormat.UInt16 ||
        format == VertexFormat.SInt16 || format == VertexFormat.UInt32 || format == VertexFormat.SInt32;
}
