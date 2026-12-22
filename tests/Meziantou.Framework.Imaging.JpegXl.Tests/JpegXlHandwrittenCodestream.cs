namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// Codestreams written field by field, for structures that no encoder writes: large trees, long splines, many transforms,
/// frames or coefficient orders in a few bytes. Every value is coded with one prefix code of 256 symbols of 8 bits, whose
/// last symbols are the LZ77 copies that repeat the values already written.
/// </summary>
internal sealed class JpegXlHandwrittenCodestream
{
    private const uint FirstCopySymbol = 224;
    private const uint MinCopyLength = 3;

    private readonly List<byte> _bytes = [];
    private int _bitPosition;

    /// <summary>An image of 8-bit sRGB samples.</summary>
    public static JpegXlHandwrittenCodestream CreateImage(int width, int height, int extraChannelCount = 0)
    {
        var result = new JpegXlHandwrittenCodestream();
        result.WriteBits(0x0AFF, 16);
        result.WriteBits(0, 1);
        result.WriteU32(3, (uint)height - 1, 30);
        result.WriteBits(0, 3);
        result.WriteU32(3, (uint)width - 1, 30);

        // Not the default header: no extra field, 8-bit integers, 16-bit buffers, extra channels of the default type
        result.WriteBits(0b1_00_0_0_0, 6);
        if (extraChannelCount < 2)
        {
            result.WriteBits((uint)extraChannelCount, 2);
        }
        else
        {
            result.WriteU32(3, (uint)extraChannelCount - 1, 12);
        }

        result.WriteOnes(extraChannelCount);

        // Not XYB, sRGB, no extension, the default transform
        result.WriteBits(0b1_00_1_0, 5);
        result.Align();
        return result;
    }

    public byte[] ToArray() => [.. _bytes];

    public void WriteBits(uint value, int count)
    {
        for (var i = 0; i < count; i++)
        {
            if (_bitPosition == 0)
            {
                _bytes.Add(0);
            }

            _bytes[^1] |= (byte)(((value >> i) & 1) << _bitPosition);
            _bitPosition = (_bitPosition + 1) & 7;
        }
    }

    public void WriteU32(uint selector, uint value, int bits)
    {
        WriteBits(selector, 2);
        WriteBits(value, bits);
    }

    /// <summary>Writes the header of an entropy-coded stream.</summary>
    public void WriteCode()
    {
        // LZ77 with the smallest first symbol and length, whose lengths have no token of their own; one cluster of contexts
        // (the distances of the copies are a context); prefix codes; values below 128 are their symbol
        WriteBits(1, 1);
        WriteBits(0, 8);
        WriteBits(0b001, 3);
        WriteBits(1, 1);
        WriteBits(7, 4 + 3 + 3);

        // 256 symbols, whose code lengths are all 8
        WriteBits(1, 1);
        WriteBits(7, 4);
        WriteBits(127, 7);
        WriteBits(0, 2);
        for (var i = 0; i < 18; i++)
        {
            WriteBits(i == 10 ? 1u : 0u, 2);
        }
    }

    public void WriteValue(uint value)
    {
        if (value < 128)
        {
            WriteSymbol(value);
            return;
        }

        var bits = System.Numerics.BitOperations.Log2(value);
        WriteSymbol(128 + (uint)bits - 7);
        WriteBits(value - (1u << bits), bits);
    }

    public void WriteValues(params ReadOnlySpan<uint> values)
    {
        foreach (var value in values)
        {
            WriteValue(value);
        }
    }

    /// <summary>Repeats the values already written.</summary>
    /// <param name="length">The number of values: at least 3.</param>
    /// <param name="distance">The value of the distance: one less than the distance, or, for samples, the index of a special distance (1 for the previous sample).</param>
    public void WriteCopy(uint length, uint distance)
    {
        length -= MinCopyLength;
        if (length == 0)
        {
            WriteSymbol(FirstCopySymbol);
        }
        else
        {
            var bits = System.Numerics.BitOperations.Log2(length);
            WriteSymbol(FirstCopySymbol + (uint)bits + 1);
            WriteBits(length - (1u << bits), bits);
        }

        WriteValue(distance);
    }

    /// <summary>
    /// Writes a complete tree whose decisions compare a property with 0, a property per level from <paramref name="firstProperty"/>,
    /// and whose leaves do not predict the samples, then the header of the stream of the samples.
    /// </summary>
    public void WriteTree(int depth, uint firstProperty = 2)
    {
        WriteCode();
        for (var level = 0; level < depth; level++)
        {
            var property = firstProperty + (uint)level + 1;
            WriteValues(property, 0);
            var rest = 2 * ((1u << level) - 1);
            if (rest == 2)
            {
                WriteValues(property, 0);
            }
            else if (rest != 0)
            {
                WriteCopy(rest, distance: 1);
            }
        }

        WriteValue(0);
        WriteCopy((5 * (1u << depth)) - 1, distance: 0);
        WriteCode();
    }

    /// <summary>
    /// Writes a tree that compares properties with decreasing values one after the other, each decision having a leaf for the
    /// larger values, then the header of the stream of the samples.
    /// </summary>
    public void WriteChain(int length, params ReadOnlySpan<uint> properties)
    {
        WriteCode();
        for (var i = 0; i < length; i++)
        {
            if (i > 0)
            {
                WriteLeaf();
            }

            // The value -20 (i + 1), as a packed signed integer
            WriteValues(properties[i % properties.Length] + 1, (40 * ((uint)i + 1)) - 1);
        }

        WriteLeaf();
        WriteLeaf();
        WriteCode();

        void WriteLeaf()
        {
            WriteValue(0);
            WriteCopy(4, distance: 0);
        }
    }

    /// <summary>Writes the start of a Modular frame of one section: the default LF dequantization, and no global tree.</summary>
    public void BeginModularSection()
    {
        WriteBits(1, 1);
        WriteBits(0, 1);
        WriteBits(0, 1);
        WriteBits(1, 1);
    }

    /// <summary>Writes a stream of samples of the same value.</summary>
    public void WriteSamples(uint packedValue, long count)
    {
        WriteValue(packedValue);
        if (count > MinCopyLength)
        {
            WriteCopy((uint)count - 1, distance: 1);
            return;
        }

        for (var i = 1; i < count; i++)
        {
            WriteValue(packedValue);
        }
    }

    /// <summary>Writes a Modular frame of groups of 1024 samples a side, of one section, that replaces the image or is added to a part of it.</summary>
    /// <param name="section">The section.</param>
    /// <param name="isLast">Whether the frame is the last one: the others are not shown.</param>
    /// <param name="extraChannelCount">The number of extra channels of the image.</param>
    /// <param name="flags">The flags of the frame.</param>
    /// <param name="sampleAdded">The position, below 128, of the only sample of a frame that is added to the image; <see langword="null"/> for a frame that replaces it.</param>
    public void WriteFrame(JpegXlHandwrittenCodestream section, bool isLast, int extraChannelCount = 0, ulong flags = 0, (uint X, uint Y)? sampleAdded = null)
    {
        Align();
        WriteBits(0b1_00_0, 4);
        if (flags == 0)
        {
            WriteBits(0, 2);
        }
        else
        {
            WriteU32(1, (uint)flags - 1, 4);
        }

        // Not YCbCr, no upsampling, groups of 1024 samples, one pass
        WriteBits(0, 1);
        WriteBits(0, 2);
        WriteZeros(2 * extraChannelCount);
        WriteBits(3, 2);
        WriteBits(0, 2);
        if (sampleAdded is { } position)
        {
            WriteBits(1, 1);
            WriteU32(0, 2 * position.X, 8);
            WriteU32(0, 2 * position.Y, 8);
            WriteU32(0, 1, 8);
            WriteU32(0, 1, 8);
            WriteBits(1, 2);
            WriteBits(0, 2);
        }
        else
        {
            WriteBits(0, 1);
            WriteBits(0, 2);
        }

        WriteZeros(2 * extraChannelCount);
        WriteBits(isLast ? 1u : 0u, 1);
        if (!isLast)
        {
            // Saved in the slot 0, after its color transform
            WriteBits(0, 2);
            if (sampleAdded is null)
            {
                WriteBits(0, 1);
            }
        }

        // No name, no restoration filter, no extension, then the table of contents
        WriteBits(0, 2);
        WriteBits(0, 1 + 1 + 2 + 2);
        WriteBits(0, 2);
        WriteBits(0, 1);
        Align();
        WriteSize(section);
        Align();
        Append(section);
    }

    public void WriteSize(JpegXlHandwrittenCodestream section)
    {
        var size = (uint)section._bytes.Count;
        if (size < 1024)
        {
            WriteU32(0, size, 10);
        }
        else
        {
            WriteU32(1, size - 1024, 14);
        }
    }

    public void Append(JpegXlHandwrittenCodestream section)
    {
        Align();
        _bytes.AddRange(section._bytes);
    }

    public void Align() => _bitPosition = 0;

    private void WriteSymbol(uint symbol)
    {
        // The codes of a prefix code are stored from their most significant bit
        for (var i = 7; i >= 0; i--)
        {
            WriteBits((symbol >> i) & 1, 1);
        }
    }

    private void WriteOnes(int count)
    {
        for (var i = 0; i < count; i++)
        {
            WriteBits(1, 1);
        }
    }

    private void WriteZeros(int count)
    {
        for (var i = 0; i < count; i++)
        {
            WriteBits(0, 1);
        }
    }
}
