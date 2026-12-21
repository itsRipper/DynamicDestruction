using System;
using System.Collections.Generic;

namespace DynamicDestruction.Pure.Assets;

public readonly struct ChannelInfo
{
    public ChannelInfo(byte stream, byte offset, byte format, byte dimensionRaw)
    {
        Stream = stream;
        Offset = offset;
        Format = format;
        DimensionRaw = dimensionRaw;
    }

    public byte Stream { get; }
    public byte Offset { get; }
    public byte Format { get; }
    // The low nibble is the component count; high bits are flags.
    public byte DimensionRaw { get; }
    public int Dimension => DimensionRaw & 0xF;
}

public readonly struct SubMeshInfo
{
    public SubMeshInfo(uint firstByte, uint indexCount, int topology, uint baseVertex, uint firstVertex, uint vertexCount)
    {
        FirstByte = firstByte;
        IndexCount = indexCount;
        Topology = topology;
        BaseVertex = baseVertex;
        FirstVertex = firstVertex;
        VertexCount = vertexCount;
    }

    public uint FirstByte { get; }
    public uint IndexCount { get; }
    // 0 = triangles.
    public int Topology { get; }
    public uint BaseVertex { get; }
    public uint FirstVertex { get; }
    public uint VertexCount { get; }
}

public sealed class MeshAsset
{
    public MeshAsset(string name, IReadOnlyList<SubMeshInfo> subMeshes, int indexFormat, byte[] indexBuffer,
        int vertexCount, IReadOnlyList<ChannelInfo> channels, byte[] vertexData, float[] localBoundsCenterExtent,
        string streamPath, ulong streamOffset, uint streamSize)
    {
        Name = name;
        SubMeshes = subMeshes;
        IndexFormat = indexFormat;
        IndexBuffer = indexBuffer;
        VertexCount = vertexCount;
        Channels = channels;
        VertexData = vertexData;
        LocalBoundsCenterExtent = localBoundsCenterExtent;
        StreamPath = streamPath;
        StreamOffset = streamOffset;
        StreamSize = streamSize;
    }

    public string Name { get; }
    public bool Packed { get; internal set; }
    public IReadOnlyList<SubMeshInfo> SubMeshes { get; }
    // 0 = UInt16, 1 = UInt32.
    public int IndexFormat { get; }
    public byte[] IndexBuffer { get; }
    public int VertexCount { get; }
    public IReadOnlyList<ChannelInfo> Channels { get; }
    // Streams back to back, each 16-byte aligned; empty until loaded when streamed.
    public byte[] VertexData { get; private set; }
    // Center xyz then extent xyz.
    public float[] LocalBoundsCenterExtent { get; }
    public string StreamPath { get; }
    public ulong StreamOffset { get; }
    public uint StreamSize { get; }
    public bool IsStreamed => StreamSize > 0 && StreamPath.Length > 0;

    // Interchangeable only when every input to MeshData.FromAsset agrees.
    internal bool SameGeometry(MeshAsset other)
    {
        if (VertexCount != other.VertexCount || IndexFormat != other.IndexFormat ||
            SubMeshes.Count != other.SubMeshes.Count || Channels.Count != other.Channels.Count ||
            VertexData.Length != other.VertexData.Length || IndexBuffer.Length != other.IndexBuffer.Length) return false;
        for (var i = 0; i < SubMeshes.Count; i++)
            if (!SubMeshes[i].Equals(other.SubMeshes[i])) return false;
        for (var i = 0; i < Channels.Count; i++)
            if (!Channels[i].Equals(other.Channels[i])) return false;
        for (var i = 0; i < IndexBuffer.Length; i++)
            if (IndexBuffer[i] != other.IndexBuffer[i]) return false;
        for (var i = 0; i < VertexData.Length; i++)
            if (VertexData[i] != other.VertexData[i]) return false;
        return true;
    }

    internal void AttachStreamedData(byte[] data)
    {
        if (data.Length != StreamSize) throw new FormatException("Streamed data size mismatch for " + Name + ".");
        VertexData = data;
    }

    public int Index(int position)
    {
        if (IndexFormat == 0)
        {
            var at = position * 2;
            return IndexBuffer[at] | IndexBuffer[at + 1] << 8;
        }
        var offset = position * 4;
        return IndexBuffer[offset] | IndexBuffer[offset + 1] << 8 | IndexBuffer[offset + 2] << 16 | IndexBuffer[offset + 3] << 24;
    }
}
