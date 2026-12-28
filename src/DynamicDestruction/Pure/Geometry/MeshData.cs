using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Assets;

namespace DynamicDestruction.Pure.Geometry;

public sealed class MeshData
{
    private byte[][] _streams;
    private readonly int _positionStream;
    private readonly int _positionOffset;
    private readonly int _positionStride;

    public MeshData(string name, VertexLayout layout, int vertexCount, byte[][] streams, List<List<int>> subMeshes)
    {
        if (streams.Length != layout.StreamCount) throw new ArgumentException("Stream count does not match the layout.");
        for (var stream = 0; stream < streams.Length; stream++)
            if (streams[stream].Length < vertexCount * layout.Strides[stream]) throw new ArgumentException("Stream " + stream + " is too short.");
        Name = name;
        Layout = layout;
        VertexCount = vertexCount;
        _streams = streams;
        SubMeshes = subMeshes;
        var position = layout.Find(VertexSlot.Position)!.Value;
        _positionStream = position.Stream;
        _positionOffset = position.Offset;
        _positionStride = layout.Strides[position.Stream];
        foreach (var triangles in subMeshes)
        {
            if (triangles.Count % 3 != 0) throw new ArgumentException("Sub-mesh index count is not a multiple of 3.");
            foreach (var index in triangles)
                if (index < 0 || index >= vertexCount) throw new ArgumentException("Index " + index + " out of range (" + vertexCount + " vertices).");
        }
    }

    public string Name { get; }
    public VertexLayout Layout { get; }
    public int VertexCount { get; private set; }
    public List<List<int>> SubMeshes { get; }

    public static MeshData FromAsset(MeshAsset asset)
    {
        var layout = VertexLayout.FromChannels(asset.Channels);
        var data = asset.VertexData;
        if (data.Length < layout.SerializedSize(asset.VertexCount))
            throw new FormatException("Vertex data of " + asset.Name + " is " + data.Length + " bytes; layout needs " + layout.SerializedSize(asset.VertexCount) + ".");
        var offsets = layout.StreamOffsets(asset.VertexCount);
        var streams = new byte[layout.StreamCount][];
        for (var stream = 0; stream < streams.Length; stream++)
        {
            var size = asset.VertexCount * layout.Strides[stream];
            // Source meshes are never written to, so a lone stream can stay the asset's own.
            if (size == data.Length)
            {
                streams[stream] = data;
                continue;
            }
            streams[stream] = new byte[size];
            Buffer.BlockCopy(data, offsets[stream], streams[stream], 0, size);
        }
        if (!layout.UnityOrder)
        {
            var packed = layout.Packed();
            var repacked = new byte[streams.Length][];
            for (var stream = 0; stream < streams.Length; stream++) repacked[stream] = new byte[streams[stream].Length];
            for (var index = 0; index < layout.Attributes.Count; index++)
            {
                var from = layout.Attributes[index];
                var to = packed.Attributes[index];
                var stride = layout.Strides[from.Stream];
                for (var vertex = 0; vertex < asset.VertexCount; vertex++)
                    Buffer.BlockCopy(streams[from.Stream], vertex * stride + from.Offset, repacked[to.Stream], vertex * stride + to.Offset, from.Size);
            }
            streams = repacked;
            layout = packed;
        }
        var indexSize = asset.IndexFormat == 0 ? 2 : 4;
        var subMeshes = new List<List<int>>(asset.SubMeshes.Count);
        foreach (var subMesh in asset.SubMeshes)
        {
            var first = (int)(subMesh.FirstByte / indexSize);
            var list = new List<int>((int)subMesh.IndexCount);
            for (var index = 0; index < subMesh.IndexCount; index++)
                list.Add(asset.Index(first + index) + (int)subMesh.BaseVertex);
            subMeshes.Add(list);
        }
        return new MeshData(asset.Name, layout, asset.VertexCount, streams, subMeshes);
    }

    // Unity expands packed meshes to the live vertex layout. Retain the actual
    // channel formats and streams when the player's layout differs from the decoder.
    public MeshData Repack(VertexLayout target)
    {
        if (!target.UnityOrder) throw new NotSupportedException("Unsupported live vertex order");
        foreach (var attribute in target.Attributes)
            if ((Layout.Find(attribute.Slot)?.Dimension ?? 0) < attribute.Dimension)
                throw new FormatException("Missing packed channel " + attribute.Slot);
        var streams = new byte[target.StreamCount][];
        for (var i = 0; i < streams.Length; i++) streams[i] = new byte[VertexCount * target.Strides[i]];
        var data = new MeshData(Name, target, 0, streams, new List<List<int>>());
        var values = new VertexValues();
        for (var vertex = 0; vertex < VertexCount; vertex++)
        {
            Read(vertex, values);
            data.Append(values);
        }
        foreach (var sub in SubMeshes) data.SubMeshes.Add(new List<int>(sub));
        return data;
    }

    public MeshData Clone()
    {
        var streams = new byte[_streams.Length][];
        for (var stream = 0; stream < streams.Length; stream++)
        {
            streams[stream] = new byte[VertexCount * Layout.Strides[stream]];
            Buffer.BlockCopy(_streams[stream], 0, streams[stream], 0, streams[stream].Length);
        }
        var subMeshes = new List<List<int>>(SubMeshes.Count);
        foreach (var subMesh in SubMeshes) subMeshes.Add(new List<int>(subMesh));
        return new MeshData(Name, Layout, VertexCount, streams, subMeshes);
    }

    // As stored (Float32), so geometry sees exactly what the GPU will.
    public Vec3 Position(int vertex)
    {
        if ((uint)vertex >= (uint)VertexCount) throw new ArgumentOutOfRangeException(nameof(vertex));
        var data = _streams[_positionStream];
        var at = vertex * _positionStride + _positionOffset;
        return new Vec3(BitConverter.ToSingle(data, at), BitConverter.ToSingle(data, at + 4), BitConverter.ToSingle(data, at + 8));
    }

    public long Bytes
    {
        get
        {
            var bytes = TriangleCount * 12L;
            foreach (var stream in _streams) bytes += stream.Length;
            return bytes;
        }
    }

    public int TriangleCount
    {
        get
        {
            var count = 0;
            foreach (var subMesh in SubMeshes) count += subMesh.Count / 3;
            return count;
        }
    }

    public void Read(int vertex, VertexValues values)
    {
        foreach (var attribute in Layout.Attributes)
        {
            var data = _streams[attribute.Stream];
            var at = vertex * Layout.Strides[attribute.Stream] + attribute.Offset;
            var size = VertexLayout.ComponentSize(attribute.Format);
            var target = values.Slot(attribute.Slot);
            for (var component = 0; component < attribute.Dimension; component++)
                target[component] = VertexCodec.Read(data, at + component * size, attribute.Format);
        }
    }

    public int Append(VertexValues values)
    {
        var vertex = VertexCount;
        for (var stream = 0; stream < _streams.Length; stream++)
        {
            var needed = (vertex + 1) * Layout.Strides[stream];
            if (_streams[stream].Length < needed)
            {
                var grown = new byte[Math.Max(needed, _streams[stream].Length * 3 / 2 + Layout.Strides[stream] * 64)];
                Buffer.BlockCopy(_streams[stream], 0, grown, 0, vertex * Layout.Strides[stream]);
                _streams[stream] = grown;
            }
        }
        foreach (var attribute in Layout.Attributes)
        {
            var data = _streams[attribute.Stream];
            var at = vertex * Layout.Strides[attribute.Stream] + attribute.Offset;
            var size = VertexLayout.ComponentSize(attribute.Format);
            var source = values.Slot(attribute.Slot);
            for (var component = 0; component < attribute.Dimension; component++)
                VertexCodec.Write(data, at + component * size, attribute.Format, source[component]);
        }
        VertexCount++;
        return vertex;
    }

    public byte[] StreamBytes(int stream)
    {
        var size = VertexCount * Layout.Strides[stream];
        if (_streams[stream].Length == size) return _streams[stream];
        var exact = new byte[size];
        Buffer.BlockCopy(_streams[stream], 0, exact, 0, size);
        return exact;
    }

    public bool VertexBytesEqual(int vertex, MeshData other, int otherVertex)
    {
        for (var stream = 0; stream < _streams.Length; stream++)
        {
            var stride = Layout.Strides[stream];
            for (var offset = 0; offset < stride; offset++)
                if (_streams[stream][vertex * stride + offset] != other._streams[stream][otherVertex * stride + offset]) return false;
        }
        return true;
    }
}

public sealed class VertexValues
{
    private readonly float[][] _slots = new float[14][];

    public VertexValues()
    {
        for (var slot = 0; slot < _slots.Length; slot++) _slots[slot] = new float[4];
    }

    public float[] Slot(VertexSlot slot) => _slots[(int)slot];

    public void Clear()
    {
        foreach (var slot in _slots) Array.Clear(slot, 0, slot.Length);
    }

    public void CopyFrom(VertexValues other)
    {
        for (var slot = 0; slot < _slots.Length; slot++) Array.Copy(other._slots[slot], _slots[slot], 4);
    }

    public void Blend(VertexValues a, double wa, VertexValues b, double wb, VertexValues c, double wc)
    {
        for (var slot = 0; slot < _slots.Length; slot++)
            for (var component = 0; component < 4; component++)
                _slots[slot][component] = (float)(a._slots[slot][component] * wa + b._slots[slot][component] * wb + c._slots[slot][component] * wc);
    }

    public void SetPosition(Vec3 p)
    {
        var slot = _slots[(int)VertexSlot.Position];
        slot[0] = (float)p.X;
        slot[1] = (float)p.Y;
        slot[2] = (float)p.Z;
    }

    public void SetVector(VertexSlot slot, Vec3 v, float w)
    {
        var target = _slots[(int)slot];
        target[0] = (float)v.X;
        target[1] = (float)v.Y;
        target[2] = (float)v.Z;
        target[3] = w;
    }

    public void Renormalize()
    {
        Normalize3(_slots[(int)VertexSlot.Normal]);
        Normalize3(_slots[(int)VertexSlot.Tangent]);
        var tangent = _slots[(int)VertexSlot.Tangent];
        if (tangent[3] != 0f) tangent[3] = tangent[3] < 0f ? -1f : 1f;
    }

    private static void Normalize3(float[] v)
    {
        var length = Math.Sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]);
        if (length < 1e-9) return;
        v[0] = (float)(v[0] / length);
        v[1] = (float)(v[1] / length);
        v[2] = (float)(v[2] / length);
    }
}
