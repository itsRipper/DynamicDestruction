using System;
using System.Collections.Generic;
using DynamicDestruction.Pure.Geometry;

namespace DynamicDestruction.Pure.Assets;

// Zero-bit streams represent a constant, including signs and colours. Little-endian bit order.
internal sealed class PackedMesh
{
    private sealed class Vector
    {
        private readonly byte[] _bytes;
        private readonly int _bits;
        private readonly float _start;
        private readonly double _step;
        public readonly int Count;

        public Vector(ByteReader reader, bool ranged)
        {
            Count = reader.I32();
            if (Count < 0 || Count > 64000000) throw new FormatException("Bad packed count");
            var range = ranged ? reader.F32() : 0;
            _start = ranged ? reader.F32() : 0;
            _bytes = reader.AlignedBytes();
            _bits = reader.U8();
            reader.Align4();
            if (_bits > 32 || (long)_bits * Count > _bytes.Length * 8L) throw new FormatException("Bad packed bit stream");
            _step = _bits == 0 ? 0 : (double)range / ((1UL << _bits) - 1);
        }

        public uint UInt(int index)
        {
            if ((uint)index >= (uint)Count) throw new FormatException("Packed attribute index out of range");
            var bit = index * _bits;
            ulong window = 0;
            for (var i = bit / 8; i < (bit + _bits + 7) / 8; i++)
                window |= (ulong)_bytes[i] << ((i - bit / 8) * 8);
            return (uint)((window >> (bit & 7)) & ((1UL << _bits) - 1));
        }

        public float Float(int index) => (float)(_start + UInt(index) * _step);

        public void Direction(float[] dst, Vector signs, int vertex, bool tangent)
        {
            var x = Float(vertex * 2);
            var y = Float(vertex * 2 + 1);
            var length = (double)x * x + (double)y * y;
            var scale = length > 1 ? 1 / Math.Sqrt(length) : 1;
            dst[0] = (float)(x * scale);
            dst[1] = (float)(y * scale);
            dst[2] = (float)Math.Sqrt(Math.Max(0, 1 - length)) * (signs.UInt(tangent ? vertex * 2 : vertex) == 0 ? -1 : 1);
            if (tangent) dst[3] = signs.UInt(vertex * 2 + 1) == 0 ? -1 : 1;
        }
    }

    private readonly Vector _position, _uv, _normal, _tangent, _normalSigns, _tangentSigns, _color, _indices;
    private readonly uint _uvInfo;

    public PackedMesh(ByteReader reader)
    {
        _position = new Vector(reader, true);
        _uv = new Vector(reader, true);
        _normal = new Vector(reader, true);
        _tangent = new Vector(reader, true);
        var weights = new Vector(reader, false);
        _normalSigns = new Vector(reader, false);
        _tangentSigns = new Vector(reader, false);
        _color = new Vector(reader, true);
        var bones = new Vector(reader, false);
        _indices = new Vector(reader, false);
        _uvInfo = reader.U32();
        if (bones.Count != 0 || weights.Count != 0) throw new NotSupportedException("Skinned compressed mesh");
    }

    public MeshAsset Decode(string name, List<SubMeshInfo> subMeshes, int indexFormat, float[] bounds)
    {
        var count = _position.Count / 3;
        if (count == 0 || count > 4000000 || count * 3 != _position.Count) throw new FormatException("Bad compressed positions");
        var channels = new ChannelInfo[14];
        var stride = 0;
        void Add(int slot, int dimension, VertexFormat format = VertexFormat.Float32)
        {
            channels[slot] = new ChannelInfo(0, (byte)stride, (byte)format, (byte)dimension);
            stride += dimension * VertexLayout.ComponentSize(format);
        }
        Add(0, 3);
        if (_normal.Count != 0) Add(1, 3);
        if (_tangent.Count != 0) Add(2, 4);
        if (_color.Count != 0) Add(3, 4, VertexFormat.UNorm8);
        var offsets = new int[8];
        var components = 0;
        for (var i = 0; i < 8; i++)
        {
            var uv = (int)(_uvInfo >> (4 * i)) & 15;
            if ((uv & 4) == 0) continue;
            var dimension = 1 + (uv & 3);
            offsets[i] = components * count;
            components += dimension;
            Add(4 + i, dimension);
        }
        if (_uv.Count != components * count) throw new FormatException("Bad compressed texture coordinates");
        var bytes = new byte[checked(stride * count)];
        var values = new float[4];
        for (var vertex = 0; vertex < count; vertex++)
            for (var slot = 0; slot < channels.Length; slot++)
            {
                var channel = channels[slot];
                var dim = channel.Dimension;
                if (dim == 0) continue;
                if (slot == 1) _normal.Direction(values, _normalSigns, vertex, false);
                else if (slot == 2) _tangent.Direction(values, _tangentSigns, vertex, true);
                else
                {
                    var source = slot == 0 ? _position : slot == 3 ? _color : _uv;
                    var at = vertex * dim + (slot >= 4 ? offsets[slot - 4] : 0);
                    for (var k = 0; k < dim; k++) values[k] = source.Float(at + k);
                }
                var format = (VertexFormat)channel.Format;
                for (var k = 0; k < dim; k++)
                    VertexCodec.Write(bytes, vertex * stride + channel.Offset + k * VertexLayout.ComponentSize(format), format, values[k]);
            }
        var width = indexFormat == 0 ? 2 : 4;
        var buffer = new byte[checked(width * _indices.Count)];
        for (var i = 0; i < _indices.Count; i++)
        {
            var value = _indices.UInt(i);
            if (width == 2 && value > ushort.MaxValue) throw new FormatException("Compressed index exceeds 16 bits");
            for (var b = 0; b < width; b++) buffer[i * width + b] = (byte)(value >> (8 * b));
        }
        return new MeshAsset(name, subMeshes, indexFormat, buffer, count, channels, bytes, bounds, "", 0, 0) { Packed = true };
    }
}
