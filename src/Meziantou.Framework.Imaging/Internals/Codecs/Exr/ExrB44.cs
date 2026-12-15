using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The coder of the B44 and B44A compressions (compression notes, section 7): the HALF samples of each channel in blocks
/// of 4x4 samples, each stored as 14 bytes (a base value, a shift and fifteen 6-bit differences of monotonic keys) or, for
/// a block of one value, 3 bytes; the UINT and FLOAT samples stored as they are.
/// </summary>
internal static class ExrB44
{
    private static ushort[]? s_fromPerceptual;
    private static ushort[]? s_toPerceptual;

    /// <summary>Gets the size of the B44 data of a chunk whose blocks all have 14 bytes.</summary>
    public static long GetMaxStoredLength(in ExrChunkLayout layout)
    {
        long length = 0;
        for (var c = 0; c < layout.Channels.Count; c++)
        {
            var nx = layout.GetSampleCount(c);
            var ny = layout.GetLineCount(c);
            length += layout.Channels[c].PixelType == ExrPixelType.Half ? 14L * ((nx + 3) / 4) * ((ny + 3) / 4) : 4L * nx * ny;
        }

        return length;
    }

    /// <summary>Decodes a chunk into planes: for each channel in name order, its sample lines from top to bottom.</summary>
    /// <param name="stored">The stored data of the chunk.</param>
    /// <param name="planes">Receives the planes (as many bytes as the uncompressed data of the chunk).</param>
    /// <param name="layout">The geometry of the chunk.</param>
    public static void Decode(ReadOnlySpan<byte> stored, Span<byte> planes, in ExrChunkLayout layout)
    {
        var input = 0;
        var output = 0;
        Span<ushort> block = stackalloc ushort[16];
        for (var c = 0; c < layout.Channels.Count; c++)
        {
            var channel = layout.Channels[c];
            var nx = layout.GetSampleCount(c);
            var ny = layout.GetLineCount(c);
            if (channel.PixelType != ExrPixelType.Half)
            {
                var length = 4 * nx * ny;
                if (length > stored.Length - input)
                    throw Truncated();

                stored.Slice(input, length).CopyTo(planes[output..]);
                input += length;
                output += length;
                continue;
            }

            var table = channel.PLinear ? GetFromPerceptualTable() : null;
            var plane = planes.Slice(output, 2 * nx * ny);
            var stride = 2 * nx;
            for (var by = 0; by < ny; by += 4)
            {
                for (var bx = 0; bx < nx; bx += 4)
                {
                    if (stored.Length - input < 3)
                        throw Truncated();

                    Vector128<ushort> top;
                    Vector128<ushort> bottom;
                    if (stored[input + 2] >= 52)
                    {
                        // A block of one value (13 << 2 or more is not a shift of a 14-byte block)
                        top = bottom = Vector128.Create(ToHalf(BinaryPrimitives.ReadUInt16BigEndian(stored[input..])));
                        input += 3;
                    }
                    else
                    {
                        if (stored.Length - input < 14)
                            throw Truncated();

                        DecodeBlock(stored.Slice(input, 14), out top, out bottom);
                        input += 14;
                    }

                    if (table is null && by + 4 <= ny && bx + 4 <= nx)
                    {
                        // Bounded once for the four rows: the last one ends in the plane
                        var rows = plane.Slice((by * stride) + (2 * bx), (3 * stride) + 8);
                        WriteRow(rows, top.AsUInt64().GetElement(0));
                        WriteRow(rows[stride..], top.AsUInt64().GetElement(1));
                        WriteRow(rows[(2 * stride)..], bottom.AsUInt64().GetElement(0));
                        WriteRow(rows[(3 * stride)..], bottom.AsUInt64().GetElement(1));
                        continue;
                    }

                    top.CopyTo(block);
                    bottom.CopyTo(block[8..]);
                    if (table is not null)
                    {
                        for (var i = 0; i < block.Length; i++)
                        {
                            block[i] = table[block[i]];
                        }
                    }

                    // Only the samples of the plane are written
                    for (var r = 0; r < 4 && by + r < ny; r++)
                    {
                        var row = plane.Slice(((by + r) * stride) + (2 * bx));
                        for (var x = 0; x < 4 && bx + x < nx; x++)
                        {
                            BinaryPrimitives.WriteUInt16LittleEndian(row[(2 * x)..], block[(4 * r) + x]);
                        }
                    }
                }
            }

            output += 2 * nx * ny;
        }
    }

    /// <summary>Encodes the planes of a chunk (section 7.1): the blocks of the half channels, the other channels as they are.</summary>
    /// <param name="planes">For each channel in name order, its sample lines from top to bottom.</param>
    /// <param name="destination">Receives the stored data.</param>
    /// <param name="layout">The geometry of the chunk.</param>
    /// <param name="flatBlocks">Whether blocks of a single value are stored in 3 bytes (B44A).</param>
    /// <returns>The length of the stored data, or -1 when it does not fit <paramref name="destination"/>.</returns>
    public static int Encode(ReadOnlySpan<byte> planes, Span<byte> destination, in ExrChunkLayout layout, bool flatBlocks)
    {
        var input = 0;
        var output = 0;
        Span<ushort> block = stackalloc ushort[16];
        for (var c = 0; c < layout.Channels.Count; c++)
        {
            var channel = layout.Channels[c];
            var nx = layout.GetSampleCount(c);
            var ny = layout.GetLineCount(c);
            if (channel.PixelType != ExrPixelType.Half)
            {
                var length = 4 * nx * ny;
                if (length > destination.Length - output)
                    return -1;

                planes.Slice(input, length).CopyTo(destination[output..]);
                input += length;
                output += length;
                continue;
            }

            var table = channel.PLinear ? GetToPerceptualTable() : null;
            for (var by = 0; by < ny; by += 4)
            {
                for (var bx = 0; bx < nx; bx += 4)
                {
                    // The samples past the edge repeat the last column and the last row of the plane
                    for (var r = 0; r < 4; r++)
                    {
                        var row = input + (2 * (Math.Min(by + r, ny - 1) * nx));
                        for (var x = 0; x < 4; x++)
                        {
                            var value = BinaryPrimitives.ReadUInt16LittleEndian(planes[(row + (2 * Math.Min(bx + x, nx - 1)))..]);
                            block[(4 * r) + x] = table is null ? value : table[value];
                        }
                    }

                    if (destination.Length - output < 14)
                        return -1;

                    output += EncodeBlock(block, destination[output..], flatBlocks, adjustBase: table is null);
                }
            }

            input += 2 * nx * ny;
        }

        return output;
    }

    /// <summary>
    /// Encodes the 16 half values of a block (sections 7.2 to 7.4): 3 bytes for a block of one value when
    /// <paramref name="flatBlocks"/>, 14 bytes otherwise.
    /// </summary>
    internal static int EncodeBlock(ReadOnlySpan<ushort> block, Span<byte> destination, bool flatBlocks, bool adjustBase)
    {
        Span<int> t = stackalloc int[16];
        var max = 0;
        for (var i = 0; i < 16; i++)
        {
            t[i] = ToKey(block[i]);
            max = Math.Max(max, t[i]);
        }

        Span<int> d = stackalloc int[16];
        Span<int> r = stackalloc int[15];
        var shift = -1;
        while (true)
        {
            shift++;
            var a = (1 << shift) - 1;
            for (var i = 0; i < 16; i++)
            {
                var x = max - t[i];
                d[i] = shift == 0 ? x : ((2 * x) + a + ((x >> shift) & 1)) >> (shift + 1);
            }

            r[0] = d[0] - d[4] + 32;
            r[1] = d[4] - d[8] + 32;
            r[2] = d[8] - d[12] + 32;
            r[3] = d[0] - d[1] + 32;
            r[4] = d[4] - d[5] + 32;
            r[5] = d[8] - d[9] + 32;
            r[6] = d[12] - d[13] + 32;
            r[7] = d[1] - d[2] + 32;
            r[8] = d[5] - d[6] + 32;
            r[9] = d[9] - d[10] + 32;
            r[10] = d[13] - d[14] + 32;
            r[11] = d[2] - d[3] + 32;
            r[12] = d[6] - d[7] + 32;
            r[13] = d[10] - d[11] + 32;
            r[14] = d[14] - d[15] + 32;
            var valid = true;
            foreach (var value in r)
            {
                if (value is < 0 or > 63)
                {
                    valid = false;
                    break;
                }
            }

            if (valid)
                break;
        }

        if (flatBlocks && r.IndexOfAnyExcept(32) < 0)
        {
            destination[0] = (byte)(t[0] >> 8);
            destination[1] = (byte)t[0];
            destination[2] = 0xFC;
            return 3;
        }

        var t0 = adjustBase ? (max - (d[0] << shift)) & 0xFFFF : t[0];
        destination[0] = (byte)(t0 >> 8);
        destination[1] = (byte)t0;

        // 96 bits: the shift, then r0 to r14, 6 bits each, most significant first
        UInt128 bits = (uint)shift;
        foreach (var value in r)
        {
            bits = (bits << 6) | (uint)value;
        }

        BinaryPrimitives.WriteUInt64BigEndian(destination[2..], (ulong)(bits >> 32));
        BinaryPrimitives.WriteUInt32BigEndian(destination[10..], (uint)bits);
        return 14;
    }

    /// <summary>Gets the table that converts the values of a pLinear channel before they are packed (section 7.6, table E).</summary>
    internal static ushort[] GetToPerceptualTable()
    {
        var table = Volatile.Read(ref s_toPerceptual);
        if (table is not null)
            return table;

        table = new ushort[65536];
        for (var x = 0; x < table.Length; x++)
        {
            if ((x & 0x7C00) == 0x7C00)
            {
                table[x] = 0;
                continue;
            }

            if (x is >= 0x558C and < 0x8000)
            {
                table[x] = 0x7BFF;
                continue;
            }

            // In single precision: the quotient by 8 rounded to a float, then the exponential, then the nearest half
            var value = (float)BitConverter.UInt16BitsToHalf((ushort)x);
            var exponential = (float)Math.Exp(value / 8f);
            table[x] = BitConverter.HalfToUInt16Bits((Half)exponential);
        }

        Interlocked.CompareExchange(ref s_toPerceptual, table, null);
        return s_toPerceptual;
    }

    /// <summary>Gets the table that converts the decoded values of a pLinear channel back (section 7.6, table L).</summary>
    internal static ushort[] GetFromPerceptualTable()
    {
        var table = Volatile.Read(ref s_fromPerceptual);
        if (table is not null)
            return table;

        table = new ushort[65536];
        for (var x = 0; x < table.Length; x++)
        {
            if ((x & 0x7C00) == 0x7C00 || x > 0x8000)
            {
                table[x] = 0;
                continue;
            }

            // In single precision: the logarithm rounded to a float, then the product by 8, then the nearest half
            var value = (float)BitConverter.UInt16BitsToHalf((ushort)x);
            var logarithm = (float)Math.Log(value);
            table[x] = BitConverter.HalfToUInt16Bits((Half)(8f * logarithm));
        }

        Interlocked.CompareExchange(ref s_fromPerceptual, table, null);
        return s_fromPerceptual;
    }

    /// <summary>Decodes the 16 keys of a 14-byte block and maps them back to half values (sections 7.5 and 7.2).</summary>
    /// <param name="data">The 14 bytes of the block.</param>
    /// <param name="top">Receives the first two rows of the block.</param>
    /// <param name="bottom">Receives the last two rows of the block.</param>
    /// <remarks>
    /// The differences r1 to r3 give the first key of each row from the one above; r4 to r7, r8 to r11 and r12 to r15 give
    /// the second, third and fourth keys of the four rows from the key on their left. A vector thus holds a column.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DecodeBlock(ReadOnlySpan<byte> data, out Vector128<ushort> top, out Vector128<ushort> bottom)
    {
        // 96 bits after the first key: the shift, then r1 to r15, 6 bits each, most significant first
        var fields = BinaryPrimitives.ReadUInt64BigEndian(data[2..]);
        var lastFields = BinaryPrimitives.ReadUInt32BigEndian(data[10..]);
        int shift = data[2] >> 2;
        uint key = BinaryPrimitives.ReadUInt16BigEndian(data);

        // Every lane is computed modulo 2^32, of which the 16 low bits are the key: a lane of the sums starts from the first
        // key of the block, and adds the differences of the rows above. The first difference, the shift, is not one.
        var first = GetDifferences((uint)(fields >> 40), shift) & Vector128.Create(0, uint.MaxValue, uint.MaxValue, uint.MaxValue);
        first += Vector128.Shuffle(first, Vector128.Create(0u, 0, 1, 2));
        first += Vector128.Shuffle(first, Vector128.Create(0u, 0, 0, 1));
        first += Vector128.Create(key);
        var second = first + GetDifferences((uint)(fields >> 16), shift);
        var third = second + GetDifferences(((uint)fields << 8) | (lastFields >> 24), shift);
        var fourth = third + GetDifferences(lastFields, shift);

        // The columns to rows: the pairs of columns, then the pairs of pairs
        var low = Vector128.ConditionalSelect(Vector128.Create(0xFFFFu), first, second << 16);
        var high = Vector128.ConditionalSelect(Vector128.Create(0xFFFFu), third, fourth << 16);
        top = ToHalves((Vector128.WidenLower(low) | (Vector128.WidenLower(high) << 32)).AsUInt16());
        bottom = ToHalves((Vector128.WidenUpper(low) | (Vector128.WidenUpper(high) << 32)).AsUInt16());
    }

    /// <summary>Gets the four differences stored in the 24 low bits of an integer, most significant first.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<uint> GetDifferences(uint fields, int shift)
    {
        // Each lane moves its field to the bits 18 to 23
        var values = ((Vector128.Create(fields) * Vector128.Create(1u, 1 << 6, 1 << 12, 1 << 18)) >>> 18) & Vector128.Create(0x3Fu);
        return (values - Vector128.Create(32u)) << shift;
    }

    /// <summary>Maps monotonic keys back to half bit patterns (section 7.2).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> ToHalves(Vector128<ushort> keys)
    {
        // The complement of a key without its high bit; the other keys only lose that bit
        var positive = (keys.AsInt16() >> 15).AsUInt16();
        return ~keys ^ (positive >>> 1);
    }

    /// <summary>Maps a half bit pattern to a key that is monotonic in its value (section 7.2): infinities and values that are not numbers become the key of +0.</summary>
    private static int ToKey(ushort value)
    {
        if ((value & 0x7C00) == 0x7C00)
            return 0x8000;

        return (value & 0x8000) != 0 ? (ushort)~value : value | 0x8000;
    }

    /// <summary>Maps a monotonic key back to a half bit pattern (section 7.2).</summary>
    private static ushort ToHalf(ushort key) => (key & 0x8000) != 0 ? (ushort)(key & 0x7FFF) : (ushort)~key;

    /// <summary>Writes four samples, the first one in the low bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteRow(Span<byte> row, ulong samples)
    {
        unsafe { MemoryMarshal.Write(row, samples); }
    }

    private static InvalidImageContentException Truncated() => ExrFormat.Invalid("the B44 data of a chunk are truncated.");
}
