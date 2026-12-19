using System.Buffers.Binary;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.Internals;

/// <summary>
/// The NAL units of AVC and HEVC: the two formats of the chunks of WebCodecs (https://w3c.github.io/webcodecs/avc_codec_registration.html):
/// length-prefixed (the "avc" / "hevc" format, with a description) or Annex B (start codes, without a description).
/// </summary>
internal static class NalUnits
{
    /// <summary>Splits the units of an Annex B stream (separated by the start codes 00 00 01 or 00 00 00 01).</summary>
    public static List<ReadOnlyMemory<byte>> SplitAnnexB(ReadOnlyMemory<byte> data)
    {
        var result = new List<ReadOnlyMemory<byte>>();
        var span = data.Span;
        var start = -1;
        var index = 0;
        while (index + 2 < span.Length)
        {
            if (span[index] == 0 && span[index + 1] == 0 && span[index + 2] == 1)
            {
                if (start >= 0)
                {
                    AddUnit(result, data, start, index);
                }

                index += 3;
                start = index;
                continue;
            }

            index++;
        }

        if (start >= 0)
        {
            AddUnit(result, data, start, span.Length);
        }

        return result;

        static void AddUnit(List<ReadOnlyMemory<byte>> result, ReadOnlyMemory<byte> data, int start, int end)
        {
            // The zero byte of a 4-byte start code (and the trailing zero bytes) belong to no unit
            var span = data.Span;
            while (end > start && span[end - 1] == 0)
            {
                end--;
            }

            if (end > start)
            {
                result.Add(data[start..end]);
            }
        }
    }

    /// <summary>Splits the units of a length-prefixed stream.</summary>
    /// <exception cref="InvalidDataException">A length is past the end of the data.</exception>
    public static List<ReadOnlyMemory<byte>> SplitLengthPrefixed(ReadOnlyMemory<byte> data, int lengthSize)
    {
        var result = new List<ReadOnlyMemory<byte>>();
        var span = data.Span;
        var index = 0;
        while (index < span.Length)
        {
            if (index + lengthSize > span.Length)
                throw new InvalidDataException("The length of a NAL unit is truncated");

            var length = lengthSize switch
            {
                1 => span[index],
                2 => BinaryPrimitives.ReadUInt16BigEndian(span[index..]),
                3 => (span[index] << 16) | (span[index + 1] << 8) | span[index + 2],
                _ => (long)BinaryPrimitives.ReadUInt32BigEndian(span[index..]),
            };
            index += lengthSize;
            if (length > span.Length - index)
                throw new InvalidDataException("A NAL unit is past the end of the chunk");

            result.Add(data.Slice(index, (int)length));
            index += (int)length;
        }

        return result;
    }

    /// <summary>Writes units with a 4-byte length before each one.</summary>
    public static byte[] ToLengthPrefixed(List<ReadOnlyMemory<byte>> units)
    {
        var length = 0;
        foreach (var unit in units)
        {
            length += 4 + unit.Length;
        }

        var result = new byte[length];
        var index = 0;
        foreach (var unit in units)
        {
            BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(index), unit.Length);
            unit.Span.CopyTo(result.AsSpan(index + 4));
            index += 4 + unit.Length;
        }

        return result;
    }

    /// <summary>Writes units with a 4-byte start code before each one.</summary>
    public static byte[] ToAnnexB(List<ReadOnlyMemory<byte>> units)
    {
        var length = 0;
        foreach (var unit in units)
        {
            length += 4 + unit.Length;
        }

        var result = new byte[length];
        var index = 0;
        foreach (var unit in units)
        {
            result[index + 3] = 1;
            unit.Span.CopyTo(result.AsSpan(index + 4));
            index += 4 + unit.Length;
        }

        return result;
    }

    /// <summary>Gets the type of an AVC unit (<c>nal_unit_type</c>).</summary>
    public static int GetAvcType(ReadOnlySpan<byte> unit) => unit.IsEmpty ? -1 : unit[0] & 0x1F;

    /// <summary>Gets the type of an HEVC unit (<c>nal_unit_type</c>).</summary>
    public static int GetHevcType(ReadOnlySpan<byte> unit) => unit.IsEmpty ? -1 : (unit[0] >> 1) & 0x3F;
}
