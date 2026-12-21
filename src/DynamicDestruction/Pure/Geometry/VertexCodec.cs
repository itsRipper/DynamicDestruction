using System;

namespace DynamicDestruction.Pure.Geometry;

public static class VertexCodec
{
    public static float Read(byte[] data, int at, VertexFormat format)
    {
        switch (format)
        {
            case VertexFormat.Float32: return BitConverter.ToSingle(data, at);
            case VertexFormat.Float16: return HalfToFloat((ushort)(data[at] | data[at + 1] << 8));
            case VertexFormat.UNorm8: return data[at] / 255f;
            case VertexFormat.SNorm8: return Math.Max((sbyte)data[at] / 127f, -1f);
            case VertexFormat.UNorm16: return (ushort)(data[at] | data[at + 1] << 8) / 65535f;
            case VertexFormat.SNorm16: return Math.Max((short)(data[at] | data[at + 1] << 8) / 32767f, -1f);
            case VertexFormat.UInt8: return data[at];
            case VertexFormat.SInt8: return (sbyte)data[at];
            case VertexFormat.UInt16: return (ushort)(data[at] | data[at + 1] << 8);
            case VertexFormat.SInt16: return (short)(data[at] | data[at + 1] << 8);
            case VertexFormat.UInt32: return BitConverter.ToUInt32(data, at);
            case VertexFormat.SInt32: return BitConverter.ToInt32(data, at);
            default: throw new NotSupportedException("Vertex format " + format + ".");
        }
    }

    public static void Write(byte[] data, int at, VertexFormat format, float value)
    {
        switch (format)
        {
            case VertexFormat.Float32:
                WriteU32(data, at, BitConverter.ToUInt32(BitConverter.GetBytes(value), 0));
                return;
            case VertexFormat.Float16:
                WriteU16(data, at, FloatToHalf(value));
                return;
            case VertexFormat.UNorm8:
                data[at] = (byte)Round(Clamp(value, 0f, 1f) * 255f);
                return;
            case VertexFormat.SNorm8:
                data[at] = unchecked((byte)(sbyte)Round(Clamp(value, -1f, 1f) * 127f));
                return;
            case VertexFormat.UNorm16:
                WriteU16(data, at, (ushort)Round(Clamp(value, 0f, 1f) * 65535f));
                return;
            case VertexFormat.SNorm16:
                WriteU16(data, at, unchecked((ushort)(short)Round(Clamp(value, -1f, 1f) * 32767f)));
                return;
            case VertexFormat.UInt8:
                data[at] = (byte)Round(Clamp(value, 0f, 255f));
                return;
            case VertexFormat.SInt8:
                data[at] = unchecked((byte)(sbyte)Round(Clamp(value, -128f, 127f)));
                return;
            case VertexFormat.UInt16:
                WriteU16(data, at, (ushort)Round(Clamp(value, 0f, 65535f)));
                return;
            case VertexFormat.SInt16:
                WriteU16(data, at, unchecked((ushort)(short)Round(Clamp(value, -32768f, 32767f))));
                return;
            case VertexFormat.UInt32:
                WriteU32(data, at, (uint)Math.Max(0.0, Math.Round((double)value)));
                return;
            case VertexFormat.SInt32:
                WriteU32(data, at, unchecked((uint)(int)Math.Round((double)value)));
                return;
            default:
                throw new NotSupportedException("Vertex format " + format + ".");
        }
    }

    public static float HalfToFloat(ushort half)
    {
        var sign = (half >> 15) & 1;
        var exponent = (half >> 10) & 0x1F;
        var mantissa = half & 0x3FF;
        float value;
        if (exponent == 0) value = (float)(mantissa * Math.Pow(2, -24));
        else if (exponent == 31) value = mantissa == 0 ? float.PositiveInfinity : float.NaN;
        else value = (float)((1 + mantissa / 1024.0) * Math.Pow(2, exponent - 15));
        return sign == 1 ? -value : value;
    }

    // IEEE 754 binary16, round to nearest even; overflow saturates to infinity.
    public static ushort FloatToHalf(float value)
    {
        var bits = BitConverter.ToUInt32(BitConverter.GetBytes(value), 0);
        var sign = (bits >> 16) & 0x8000;
        var exponent = (int)((bits >> 23) & 0xFF);
        var mantissa = bits & 0x7FFFFF;
        if (exponent == 0xFF) return (ushort)(sign | 0x7C00 | (mantissa != 0 ? 0x200u : 0u));
        var halfExponent = exponent - 127 + 15;
        if (halfExponent >= 31) return (ushort)(sign | 0x7C00);
        if (halfExponent <= 0)
        {
            if (halfExponent < -10) return (ushort)sign;
            mantissa |= 0x800000;
            var shift = 14 - halfExponent;
            var halfMantissa = mantissa >> shift;
            var remainder = mantissa & ((1u << shift) - 1);
            var halfway = 1u << (shift - 1);
            if (remainder > halfway || (remainder == halfway && (halfMantissa & 1) != 0)) halfMantissa++;
            return (ushort)(sign | halfMantissa);
        }
        var result = (uint)(halfExponent << 10) | (mantissa >> 13);
        var rest = mantissa & 0x1FFF;
        if (rest > 0x1000 || (rest == 0x1000 && (result & 1) != 0)) result++;
        return (ushort)(sign | result);
    }

    private static float Clamp(float value, float min, float max) => value < min ? min : value > max ? max : value;
    private static double Round(float value) => Math.Round((double)value, MidpointRounding.AwayFromZero);

    private static void WriteU16(byte[] data, int at, ushort value)
    {
        data[at] = (byte)value;
        data[at + 1] = (byte)(value >> 8);
    }

    private static void WriteU32(byte[] data, int at, uint value)
    {
        data[at] = (byte)value;
        data[at + 1] = (byte)(value >> 8);
        data[at + 2] = (byte)(value >> 16);
        data[at + 3] = (byte)(value >> 24);
    }
}
