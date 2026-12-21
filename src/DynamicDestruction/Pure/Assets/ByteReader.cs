using System;
using System.Text;

namespace DynamicDestruction.Pure.Assets;

// Unity aligns many fields to 4 bytes relative to the start of the object or metadata block being read; Align4 is relative to Origin.
public sealed class ByteReader
{
    private readonly byte[] _data;

    public ByteReader(byte[] data, int origin = 0, bool bigEndian = false)
    {
        _data = data;
        Origin = origin;
        Position = origin;
        BigEndian = bigEndian;
    }

    public int Origin { get; }
    public int Position { get; set; }
    public bool BigEndian { get; set; }
    public int Length => _data.Length;

    public byte U8() => _data[Need(1)];
    public bool Bool() => U8() != 0;

    public short I16()
    {
        var at = Need(2);
        return BigEndian ? (short)(_data[at] << 8 | _data[at + 1]) : (short)(_data[at] | _data[at + 1] << 8);
    }

    public uint U32()
    {
        var at = Need(4);
        return BigEndian
            ? (uint)(_data[at] << 24 | _data[at + 1] << 16 | _data[at + 2] << 8 | _data[at + 3])
            : (uint)(_data[at] | _data[at + 1] << 8 | _data[at + 2] << 16 | _data[at + 3] << 24);
    }

    public int I32() => unchecked((int)U32());

    public ulong U64()
    {
        ulong first = U32();
        ulong second = U32();
        return BigEndian ? first << 32 | second : second << 32 | first;
    }

    public long I64() => unchecked((long)U64());

    public float F32()
    {
        var bits = U32();
        return BitConverter.ToSingle(BitConverter.GetBytes(bits), 0);
    }

    public byte[] Bytes(int count)
    {
        if (count < 0) throw new FormatException("Negative byte count " + count + " at " + Position + ".");
        var at = Need(count);
        var result = new byte[count];
        Buffer.BlockCopy(_data, at, result, 0, count);
        return result;
    }

    public void Skip(int count)
    {
        if (count < 0) throw new FormatException("Negative skip " + count + " at " + Position + ".");
        Need(count);
    }

    public string CString()
    {
        var start = Position;
        while (Position < _data.Length && _data[Position] != 0) Position++;
        if (Position >= _data.Length) throw new FormatException("Unterminated string at " + start + ".");
        var text = Encoding.UTF8.GetString(_data, start, Position - start);
        Position++;
        return text;
    }

    public string AlignedString()
    {
        var length = I32();
        if (length < 0 || length > _data.Length - Position) throw new FormatException("Bad string length " + length + " at " + Position + ".");
        var text = Encoding.UTF8.GetString(_data, Position, length);
        Position += length;
        Align4();
        return text;
    }

    public byte[] AlignedBytes()
    {
        var bytes = Bytes(Count(1));
        Align4();
        return bytes;
    }

    public int Count(int elementSize)
    {
        var count = I32();
        if (count < 0 || (long)count * elementSize > _data.Length - Position)
            throw new FormatException("Bad element count " + count + " (size " + elementSize + ") at " + Position + ".");
        return count;
    }

    public void Align4()
    {
        var relative = Position - Origin;
        var padding = (4 - relative % 4) % 4;
        Position += padding;
    }

    private int Need(int count)
    {
        if (Position + count > _data.Length) throw new FormatException("Read of " + count + " bytes past the end at " + Position + ".");
        var at = Position;
        Position += count;
        return at;
    }
}
