// The design of the decoding tables and of the fast loop follows libdeflate 1.26 (lib/deflate_decompress.c and
// lib/decompress_template.h, MIT, https://github.com/ebiggers/libdeflate): see THIRD-PARTY-NOTICES.md.
using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Meziantou.Framework.Hashing;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// A DEFLATE decoder (RFC 1951) that accepts exactly the datastreams zlib accepts: the code length rules of zlib
/// (<c>inflate_table</c>: an incomplete code is valid only for a single code of one bit, a distance code may have no
/// code at all), at most 286 literal/length and 30 distance codes, and no distance before the start of the output.
/// </summary>
/// <remarks>
/// <para>
/// The output is a buffer that holds the bytes decoded before (the whole output, or a window of at least 32 KiB): a
/// match reads them in place. Each step (a block header, a code and its extra bits, the bytes of a stored block) is decoded
/// only when the input holds all of it; otherwise the bit position is restored and <see cref="Decode"/> returns
/// <see cref="InflateStatus.NeedMoreData"/>, so a caller that streams the input gives the unread bytes again, followed by
/// the next ones.
/// </para>
/// <para>
/// The tables are those of libdeflate: a main table of 11 bits (8 for the distances) whose entries hold the decoded value,
/// the number of bits of the code and of its extra bits, and subtables for the longer codes. The fast loop runs while
/// the input has 16 bytes and the output 290 bytes: it refills a 64-bit bit buffer without a branch, decodes up to three
/// literals per refill and copies the matches by 16 or 32 bytes (a pattern of a shorter distance is repeated with a shuffle).
/// An instance keeps its tables between blocks and is not thread-safe.
/// </para>
/// </remarks>
internal sealed class DeflateInflater
{
    private const int LiteralLengthTableBits = 11;
    private const int DistanceTableBits = 8;
    private const int PrecodeTableBits = 7;

    // The largest tables the codes accepted by zlib need (the "enough" program of zlib: enough 288 11 15, 32 8 15, 19 7 7)
    private const int LiteralLengthTableSize = 2342;
    private const int DistanceTableSize = 402;
    private const int PrecodeTableSize = 128;

    private const int MaxLiteralLengthCodes = 286;
    private const int MaxDistanceCodes = 30;

    // The fast loop reads 16 bytes of input at most. It writes 3 literals, or 2 literals and a match of 258 bytes that
    // CopyMatch writes by 32 bytes (288 bytes)
    private const int FastInputMargin = 16;
    private const int FastOutputMargin = 2 + 288;

    // An entry: bits 0-7, the number of bits to consume (code and extra bits; the main table bits for a subtable
    // pointer); bits 8-11, the length of the code (the number of bits of a subtable for a pointer); bits 16-31, the value
    // (a literal, the base of a length or a distance, a precode symbol, the start of a subtable)
    private const uint LiteralFlag = 1u << 15;
    private const uint ExceptionalFlag = 1u << 14;
    private const uint SubtableFlag = 1u << 13;
    private const uint EndOfBlockFlag = 1u << 12;
    private const uint InvalidEntry = ExceptionalFlag;

    // The entries of the codes a code without them leaves (an incomplete or empty code): zlib reports them after 1 bit
    private const uint MissingCodeEntry = InvalidEntry | (1 << 8) | 1;

    private const InflateStatus Continue = (InflateStatus)(-1);

    // An instance per thread, reused by the images decoded one after the other: its tables are not allocated again
    [ThreadStatic]
    private static DeflateInflater? s_cached;

    private static readonly uint[] FixedLiteralLengthTable = CreateFixedTable(isDistance: false);
    private static readonly uint[] FixedDistanceTable = CreateFixedTable(isDistance: true);

    private readonly uint[] _literalLengthTable = new uint[LiteralLengthTableSize];
    private readonly uint[] _distanceTable = new uint[DistanceTableSize];
    private readonly uint[] _precodeTable = new uint[PrecodeTableSize];
    private readonly byte[] _lengths = new byte[MaxLiteralLengthCodes + MaxDistanceCodes];

    private Stage _stage;
    private bool _finalBlock;
    private bool _fixedCodes;
    private int _storedRemaining;
    private ulong _bitBuffer;
    private int _bitCount;

    private enum Stage
    {
        BlockHeader,
        Stored,
        Huffman,
        End,
    }

    private enum TableKind
    {
        Precode,
        LiteralLength,
        Distance,
    }

    /// <summary>Gets the length of an RFC 3.2.5 length symbol (257-285) and its extra bits.</summary>
    private static ReadOnlySpan<ushort> LengthBase => [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];

    private static ReadOnlySpan<byte> LengthExtraBits => [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];

    private static ReadOnlySpan<ushort> DistanceBase => [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577];

    private static ReadOnlySpan<byte> DistanceExtraBits => [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];

    /// <summary>Gets the order of the code lengths of the code length alphabet (RFC 1951, section 3.2.7).</summary>
    private static ReadOnlySpan<byte> PrecodeOrder => [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    /// <summary>Gets, for a distance of 1 to 15, the indices that repeat its pattern over 16 bytes.</summary>
    private static ReadOnlySpan<byte> PatternIndices =>
    [
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1, 0, 1,
        0, 1, 2, 0, 1, 2, 0, 1, 2, 0, 1, 2, 0, 1, 2, 0,
        0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3,
        0, 1, 2, 3, 4, 0, 1, 2, 3, 4, 0, 1, 2, 3, 4, 0,
        0, 1, 2, 3, 4, 5, 0, 1, 2, 3, 4, 5, 0, 1, 2, 3,
        0, 1, 2, 3, 4, 5, 6, 0, 1, 2, 3, 4, 5, 6, 0, 1,
        0, 1, 2, 3, 4, 5, 6, 7, 0, 1, 2, 3, 4, 5, 6, 7,
        0, 1, 2, 3, 4, 5, 6, 7, 8, 0, 1, 2, 3, 4, 5, 6,
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 0, 1, 2, 3, 4, 5,
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 0, 1, 2, 3, 4,
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 0, 1, 2, 3,
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 0, 1, 2,
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 0, 1,
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 0,
    ];

    /// <summary>Gets, for a distance of 1 to 15, the largest multiple of the distance up to 16: the step of the stores of its pattern.</summary>
    private static ReadOnlySpan<byte> PatternSteps => [16, 16, 16, 15, 16, 15, 12, 14, 16, 9, 10, 11, 12, 13, 14, 15];

    /// <summary>Gets a value indicating whether the final block ended.</summary>
    public bool IsDone => _stage == Stage.End;


    /// <summary>Gets a decoder: the one the thread returned last, or a new one.</summary>
    public static DeflateInflater Rent()
    {
        var inflater = s_cached ?? new DeflateInflater();
        s_cached = null;
        return inflater;
    }

    /// <summary>Gives back a decoder of <see cref="Rent"/>, which is not used after.</summary>
    public static void Return(DeflateInflater inflater) => s_cached = inflater;

    /// <summary>Starts a new datastream.</summary>
    public void Reset()
    {
        _stage = Stage.BlockHeader;
        _finalBlock = false;
        _fixedCodes = false;
        _storedRemaining = 0;
        _bitBuffer = 0;
        _bitCount = 0;
    }

    /// <summary>Decompresses a whole zlib datastream (RFC 1950) whose deflate data has no preset dictionary.</summary>
    /// <param name="input">The datastream; the bytes after its Adler-32 checksum are ignored.</param>
    /// <param name="output">Receives the decompressed bytes.</param>
    /// <param name="consumed">The length of the datastream, checksum included, when the result is <see cref="InflateStatus.Done"/>.</param>
    /// <param name="written">The number of bytes written to <paramref name="output"/>.</param>
    /// <returns>
    /// <see cref="InflateStatus.Done"/> when the datastream ended and its checksum matches,
    /// <see cref="InflateStatus.NeedMoreData"/> when it is truncated, <see cref="InflateStatus.DestinationTooSmall"/>
    /// when it produces more bytes than <paramref name="output"/> holds (which is then full), or
    /// <see cref="InflateStatus.InvalidData"/>.
    /// </returns>
    public InflateStatus DecompressZlib(ReadOnlySpan<byte> input, Span<byte> output, out int consumed, out int written)
    {
        consumed = 0;
        written = 0;
        if (input.Length < 2)
            return InflateStatus.NeedMoreData;

        if (!IsValidZlibHeader(BinaryPrimitives.ReadUInt16BigEndian(input)))
            return InflateStatus.InvalidData;

        Reset();
        var position = 2;
        var status = Decode(input, ref position, output, ref written, partialMatches: true);
        if (status != InflateStatus.Done)
            return status;

        if (input.Length - position < 4)
            return InflateStatus.NeedMoreData;

        if (BinaryPrimitives.ReadUInt32BigEndian(input[position..]) != Adler32.Compute(output[..written]))
            return InflateStatus.InvalidData;

        consumed = position + 4;
        return InflateStatus.Done;
    }

    /// <summary>
    /// Validates a zlib header (RFC 1950, section 2.2) as zlib does for a 32 KiB window: compression method 8, a window of
    /// at most 32 KiB, check bits, and no preset dictionary.
    /// </summary>
    public static bool IsValidZlibHeader(ushort header)
    {
        var method = header >> 8;
        return (method & 0x0F) == 8 && (method >> 4) <= 7 && header % 31 == 0 && (header & 0x20) == 0;
    }

    /// <summary>Decodes the deflate data until the final block ends, the input ends or the output is full.</summary>
    /// <param name="input">The input: the bytes from <paramref name="inputPosition"/> on are not read yet (the bits of the byte before it that are not consumed yet are kept between calls).</param>
    /// <param name="inputPosition">The position of the next byte to read; updated.</param>
    /// <param name="output">The output: the bytes before <paramref name="outputPosition"/> are those decoded before, which a match may copy.</param>
    /// <param name="outputPosition">The position of the next byte to write; updated.</param>
    /// <param name="partialMatches">
    /// Whether a match that does not fit the output is copied in part (the datastream cannot be resumed after a
    /// <see cref="InflateStatus.DestinationTooSmall"/> result); otherwise the decoding stops before a code once the
    /// output has less than 258 bytes left, and resumes there in a larger output.
    /// </param>
    /// <returns>The status: after <see cref="InflateStatus.Done"/>, the deflate data ends at <paramref name="inputPosition"/>.</returns>
    public InflateStatus Decode(ReadOnlySpan<byte> input, ref int inputPosition, Span<byte> output, ref int outputPosition, bool partialMatches)
    {
        var state = new BitState { Buffer = _bitBuffer, Count = _bitCount, Position = inputPosition };
        var status = Continue;
        while (status == Continue)
        {
            status = _stage switch
            {
                Stage.BlockHeader => ReadBlockHeader(input, ref state),
                Stage.Stored => CopyStored(input, ref state, output, ref outputPosition),
                Stage.Huffman => DecodeHuffman(input, ref state, output, ref outputPosition, partialMatches),
                _ => InflateStatus.Done,
            };
        }

        // The whole bytes of the bit buffer go back to the input: a caller that streams the input keeps the bytes from the
        // position on, and the deflate data ends at the position
        state.Unread();
        _bitBuffer = state.Buffer;
        _bitCount = state.Count;
        inputPosition = state.Position;
        return status;
    }

    private InflateStatus ReadBlockHeader(ReadOnlySpan<byte> input, ref BitState state)
    {
        var checkpoint = state;
        state.Refill(input);
        var header = (int)state.Buffer & 7;
        state.Consume(3);
        var status = (header >> 1) switch
        {
            0 => ReadStoredHeader(ref state),
            1 => UseFixedCodes(),
            2 => ReadDynamicHeader(input, ref state),
            _ => InflateStatus.InvalidData,
        };

        if (state.IsTruncated || status == InflateStatus.NeedMoreData)
        {
            state = checkpoint;
            _stage = Stage.BlockHeader;
            return InflateStatus.NeedMoreData;
        }

        if (status == Continue)
        {
            _finalBlock = (header & 1) != 0;
        }

        return status;
    }

    private InflateStatus UseFixedCodes()
    {
        _fixedCodes = true;
        _stage = Stage.Huffman;
        return Continue;
    }

    private InflateStatus ReadStoredHeader(ref BitState state)
    {
        state.Consume(state.Count & 7);
        var lengths = (uint)state.Buffer;
        state.Consume(32);
        if (state.IsTruncated)
            return InflateStatus.NeedMoreData;

        if ((ushort)lengths != (ushort)~(lengths >> 16))
            return InflateStatus.InvalidData;

        // The bytes of the block are read from the input, not from the bit buffer
        state.Position -= state.Count / 8;
        state.Overread = 0;
        state.Buffer = 0;
        state.Count = 0;
        _storedRemaining = (ushort)lengths;
        _stage = Stage.Stored;
        return Continue;
    }

    private InflateStatus CopyStored(ReadOnlySpan<byte> input, ref BitState state, Span<byte> output, ref int outputPosition)
    {
        var available = input.Length - state.Position;
        var room = output.Length - outputPosition;
        var count = Math.Min(_storedRemaining, Math.Min(available, room));
        input.Slice(state.Position, count).CopyTo(output[outputPosition..]);
        state.Position += count;
        outputPosition += count;
        _storedRemaining -= count;
        if (_storedRemaining == 0)
        {
            _stage = _finalBlock ? Stage.End : Stage.BlockHeader;
            return Continue;
        }

        return count == room ? InflateStatus.DestinationTooSmall : InflateStatus.NeedMoreData;
    }

    private InflateStatus ReadDynamicHeader(ReadOnlySpan<byte> input, ref BitState state)
    {
        var counts = (uint)state.Buffer;
        state.Consume(14);
        var literalLengthCount = (int)(counts & 0x1F) + 257;
        var distanceCount = (int)((counts >> 5) & 0x1F) + 1;
        var precodeCount = (int)((counts >> 10) & 0xF) + 4;
        if (state.IsTruncated)
            return InflateStatus.NeedMoreData;

        if (literalLengthCount > MaxLiteralLengthCodes || distanceCount > MaxDistanceCodes)
            return InflateStatus.InvalidData;

        Span<byte> precodeLengths = stackalloc byte[19];
        precodeLengths.Clear();
        for (var i = 0; i < precodeCount; i++)
        {
            state.Refill(input);
            precodeLengths[PrecodeOrder[i]] = (byte)(state.Buffer & 7);
            state.Consume(3);
        }

        if (state.IsTruncated)
            return InflateStatus.NeedMoreData;

        // zlib accepts a code length code without any code, then decodes every code length as 0, which leaves no end of block
        if (!BuildTable(_precodeTable, PrecodeTableBits, precodeLengths, TableKind.Precode))
            return InflateStatus.InvalidData;

        var lengths = _lengths.AsSpan(0, literalLengthCount + distanceCount);
        var index = 0;
        while (index < lengths.Length)
        {
            state.Refill(input);
            var entry = _precodeTable[(int)(state.Buffer & ((1u << PrecodeTableBits) - 1))];
            state.Consume((int)(entry & 0xFF));
            var symbol = (int)(entry >> 16);
            if (symbol < 16)
            {
                if (state.IsTruncated)
                    return InflateStatus.NeedMoreData;

                lengths[index++] = (byte)symbol;
                continue;
            }

            int repeat;
            byte value = 0;
            if (symbol == 16)
            {
                repeat = 3 + (int)(state.Buffer & 3);
                state.Consume(2);
            }
            else if (symbol == 17)
            {
                repeat = 3 + (int)(state.Buffer & 7);
                state.Consume(3);
            }
            else
            {
                repeat = 11 + (int)(state.Buffer & 0x7F);
                state.Consume(7);
            }

            if (state.IsTruncated)
                return InflateStatus.NeedMoreData;

            if (symbol == 16)
            {
                if (index == 0)
                    return InflateStatus.InvalidData;

                value = lengths[index - 1];
            }

            if (repeat > lengths.Length - index)
                return InflateStatus.InvalidData;

            lengths.Slice(index, repeat).Fill(value);
            index += repeat;
        }

        if (lengths[256] == 0)
            return InflateStatus.InvalidData;

        if (!BuildTable(_literalLengthTable, LiteralLengthTableBits, lengths[..literalLengthCount], TableKind.LiteralLength) ||
            !BuildTable(_distanceTable, DistanceTableBits, lengths[literalLengthCount..], TableKind.Distance))
        {
            return InflateStatus.InvalidData;
        }

        _fixedCodes = false;
        _stage = Stage.Huffman;
        return Continue;
    }

    private InflateStatus DecodeHuffman(ReadOnlySpan<byte> input, ref BitState state, Span<byte> output, ref int outputPosition, bool partialMatches)
    {
        var literalLengthTable = _fixedCodes ? FixedLiteralLengthTable : _literalLengthTable;
        var distanceTable = _fixedCodes ? FixedDistanceTable : _distanceTable;
        ref var literalLengths = ref unsafe(MemoryMarshal.GetArrayDataReference(literalLengthTable));
        ref var distances = ref unsafe(MemoryMarshal.GetArrayDataReference(distanceTable));
        ref var source = ref unsafe(MemoryMarshal.GetReference(input));
        ref var target = ref unsafe(MemoryMarshal.GetReference(output));
        var buffer = state.Buffer;
        var count = state.Count;
        var position = state.Position;
        var written = outputPosition;
        var status = Continue;

        // The fast loop: the input holds the 16 bytes that two refills read, the output 2 literals and the
        // 288 bytes CopyMatch writes for a match
        if (state.Overread == 0)
        {
            var inputEnd = input.Length - FastInputMargin;
            var outputEnd = output.Length - FastOutputMargin;
            while (position <= inputEnd && written <= outputEnd)
            {
                unsafe
                {
                    buffer |= Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref source, position)) << count;
                }

                position += 7 - ((count >> 3) & 7);
                count |= 56;

                uint entry;
                unsafe
                {
                    entry = Unsafe.Add(ref literalLengths, (int)buffer & ((1 << LiteralLengthTableBits) - 1));
                }

                if ((entry & LiteralFlag) != 0)
                {
                    // Three literals take 45 bits at most; after two, 26 bits are left for a length code and its extra bits
                    buffer >>= (int)entry;
                    count -= (byte)entry;
                    unsafe
                    {
                        Unsafe.Add(ref target, written++) = (byte)(entry >> 16);
                        entry = Unsafe.Add(ref literalLengths, (int)buffer & ((1 << LiteralLengthTableBits) - 1));
                    }

                    if ((entry & LiteralFlag) != 0)
                    {
                        buffer >>= (int)entry;
                        count -= (byte)entry;
                        unsafe
                        {
                            Unsafe.Add(ref target, written++) = (byte)(entry >> 16);
                            entry = Unsafe.Add(ref literalLengths, (int)buffer & ((1 << LiteralLengthTableBits) - 1));
                        }

                        if ((entry & LiteralFlag) != 0)
                        {
                            buffer >>= (int)entry;
                            count -= (byte)entry;
                            unsafe
                            {
                                Unsafe.Add(ref target, written++) = (byte)(entry >> 16);
                            }

                            continue;
                        }
                    }
                }

                if ((entry & ExceptionalFlag) != 0)
                {
                    if ((entry & SubtableFlag) != 0)
                    {
                        buffer >>= LiteralLengthTableBits;
                        count -= LiteralLengthTableBits;
                        unsafe
                        {
                            entry = Unsafe.Add(ref literalLengths, (int)(entry >> 16) + ((int)buffer & ((1 << (int)((entry >> 8) & 0xF)) - 1)));
                        }

                        if ((entry & LiteralFlag) != 0)
                        {
                            buffer >>= (int)entry;
                            count -= (byte)entry;
                            unsafe
                            {
                                Unsafe.Add(ref target, written++) = (byte)(entry >> 16);
                            }

                            continue;
                        }
                    }

                    if ((entry & ExceptionalFlag) != 0)
                    {
                        if ((entry & EndOfBlockFlag) != 0)
                        {
                            buffer >>= (int)entry;
                            count -= (byte)entry;
                            _stage = _finalBlock ? Stage.End : Stage.BlockHeader;
                        }
                        else
                        {
                            status = InflateStatus.InvalidData;
                        }

                        goto Exit;
                    }
                }

                var saved = buffer;
                buffer >>= (int)entry;
                count -= (byte)entry;
                var length = (int)(entry >> 16) + (int)(((uint)saved & ((1u << (byte)entry) - 1)) >> (int)((entry >> 8) & 0xF));

                // A distance code and its extra bits take 28 bits at most
                if (count < 28)
                {
                    unsafe
                    {
                        buffer |= Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref source, position)) << count;
                    }

                    position += 7 - ((count >> 3) & 7);
                    count |= 56;
                }

                unsafe
                {
                    entry = Unsafe.Add(ref distances, (int)buffer & ((1 << DistanceTableBits) - 1));
                }

                if ((entry & ExceptionalFlag) != 0)
                {
                    if ((entry & SubtableFlag) != 0)
                    {
                        buffer >>= DistanceTableBits;
                        count -= DistanceTableBits;
                        unsafe
                        {
                            entry = Unsafe.Add(ref distances, (int)(entry >> 16) + ((int)buffer & ((1 << (int)((entry >> 8) & 0xF)) - 1)));
                        }
                    }

                    if ((entry & ExceptionalFlag) != 0)
                    {
                        status = InflateStatus.InvalidData;
                        goto Exit;
                    }
                }

                saved = buffer;
                buffer >>= (int)entry;
                count -= (byte)entry;
                var distance = (int)(entry >> 16) + (int)(((uint)saved & ((1u << (byte)entry) - 1)) >> (int)((entry >> 8) & 0xF));
                if (distance > written)
                {
                    status = InflateStatus.InvalidData;
                    goto Exit;
                }

                unsafe
                {
                    CopyMatch(ref Unsafe.Add(ref target, written), distance, length);
                }

                written += length;
            }
        }

        // The slow loop: each code is decoded only when the input holds it (bytes after the end read as zeros), and
        // written only when the output has room
        var bits = new BitState { Buffer = buffer, Count = count, Position = position, Overread = state.Overread };
        while (true)
        {
            var checkpoint = bits;
            if (!partialMatches && output.Length - written < 258)
            {
                status = InflateStatus.DestinationTooSmall;
                break;
            }

            bits.Refill(input);
            uint entry;
            unsafe
            {
                entry = Unsafe.Add(ref literalLengths, (int)bits.Buffer & ((1 << LiteralLengthTableBits) - 1));
                if ((entry & SubtableFlag) != 0)
                {
                    bits.Consume(LiteralLengthTableBits);
                    entry = Unsafe.Add(ref literalLengths, (int)(entry >> 16) + ((int)bits.Buffer & ((1 << (int)((entry >> 8) & 0xF)) - 1)));
                }
            }

            if ((entry & ExceptionalFlag) != 0 && (entry & EndOfBlockFlag) == 0)
            {
                // An invalid code is reported once the input holds its bits, as zlib does
                status = bits.RealBits < (int)(entry & 0xFF) ? InflateStatus.NeedMoreData : InflateStatus.InvalidData;
                bits = checkpoint;
                break;
            }

            var saved = bits.Buffer;
            bits.Consume((int)(entry & 0xFF));
            if (bits.IsTruncated)
            {
                bits = checkpoint;
                status = InflateStatus.NeedMoreData;
                break;
            }

            if ((entry & LiteralFlag) != 0)
            {
                if (written == output.Length)
                {
                    bits = checkpoint;
                    status = InflateStatus.DestinationTooSmall;
                    break;
                }

                output[written++] = (byte)(entry >> 16);
                continue;
            }

            if ((entry & EndOfBlockFlag) != 0)
            {
                _stage = _finalBlock ? Stage.End : Stage.BlockHeader;
                break;
            }

            var length = (int)(entry >> 16) + (int)(((uint)saved & ((1u << (byte)entry) - 1)) >> (int)((entry >> 8) & 0xF));
            bits.Refill(input);
            unsafe
            {
                entry = Unsafe.Add(ref distances, (int)bits.Buffer & ((1 << DistanceTableBits) - 1));
                if ((entry & SubtableFlag) != 0)
                {
                    bits.Consume(DistanceTableBits);
                    entry = Unsafe.Add(ref distances, (int)(entry >> 16) + ((int)bits.Buffer & ((1 << (int)((entry >> 8) & 0xF)) - 1)));
                }
            }

            if ((entry & ExceptionalFlag) != 0)
            {
                status = bits.RealBits < (int)(entry & 0xFF) ? InflateStatus.NeedMoreData : InflateStatus.InvalidData;
                bits = checkpoint;
                break;
            }

            saved = bits.Buffer;
            bits.Consume((int)(entry & 0xFF));
            if (bits.IsTruncated)
            {
                bits = checkpoint;
                status = InflateStatus.NeedMoreData;
                break;
            }

            var distance = (int)(entry >> 16) + (int)(((uint)saved & ((1u << (byte)entry) - 1)) >> (int)((entry >> 8) & 0xF));
            if (distance > written)
            {
                status = InflateStatus.InvalidData;
                break;
            }

            var copied = Math.Min(length, output.Length - written);
            if (distance >= copied)
            {
                output.Slice(written - distance, copied).CopyTo(output[written..]);
            }
            else
            {
                for (var i = 0; i < copied; i++)
                {
                    output[written + i] = output[written + i - distance];
                }
            }

            written += copied;
            if (copied < length)
            {
                status = InflateStatus.DestinationTooSmall;
                break;
            }
        }

        state = bits;
        outputPosition = written;
        return status;

    Exit:
        state = new BitState { Buffer = buffer, Count = count, Position = position };
        outputPosition = written;
        return status;
    }

    /// <summary>Copies a match of the fast loop, which may write 31 bytes after it (288 bytes at most for a match of 258 bytes).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopyMatch(ref byte destination, int distance, int length)
    {
        unsafe
        {
            ref var source = ref Unsafe.Subtract(ref destination, distance);
            if (distance >= 32 && Vector256.IsHardwareAccelerated)
            {
                // Most matches are short: the first 32 bytes are copied without a branch
                Vector256.LoadUnsafe(ref source).StoreUnsafe(ref destination);
                for (nuint offset = 32; offset < (nuint)length; offset += 32)
                {
                    Vector256.LoadUnsafe(ref source, offset).StoreUnsafe(ref destination, offset);
                }
            }
            else if (distance >= 16)
            {
                Vector128.LoadUnsafe(ref source).StoreUnsafe(ref destination);
                Vector128.LoadUnsafe(ref source, 16).StoreUnsafe(ref destination, 16);
                for (nuint offset = 32; offset < (nuint)length; offset += 16)
                {
                    Vector128.LoadUnsafe(ref source, offset).StoreUnsafe(ref destination, offset);
                }
            }
            else
            {
                // The pattern of the distance (the bytes after it, not written yet, are not used), stored by multiples of the
                // distance. The indices are below 16: the shuffle of the processor gives the same bytes
                var indices = Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(PatternIndices), (nuint)distance * 16);
                var pattern = Vector128.ShuffleNative(Vector128.LoadUnsafe(ref source), indices);
                var step = (nuint)Unsafe.Add(ref MemoryMarshal.GetReference(PatternSteps), distance);
                pattern.StoreUnsafe(ref destination);
                pattern.StoreUnsafe(ref destination, step);
                for (var offset = step * 2; offset < (nuint)length; offset += step)
                {
                    pattern.StoreUnsafe(ref destination, offset);
                }
            }
        }
    }

    private static uint[] CreateFixedTable(bool isDistance)
    {
        // RFC 1951, section 3.2.6
        Span<byte> lengths = stackalloc byte[isDistance ? 32 : 288];
        if (isDistance)
        {
            lengths.Fill(5);
        }
        else
        {
            lengths[..144].Fill(8);
            lengths[144..256].Fill(9);
            lengths[256..280].Fill(7);
            lengths[280..].Fill(8);
        }

        var table = new uint[isDistance ? DistanceTableSize : LiteralLengthTableSize];
        var built = BuildTable(table, isDistance ? DistanceTableBits : LiteralLengthTableBits, lengths, isDistance ? TableKind.Distance : TableKind.LiteralLength);
        Debug.Assert(built);
        return table;
    }

    /// <summary>Builds a decoding table with the rules of zlib's <c>inflate_table</c>.</summary>
    /// <returns><see langword="false"/> when the code is over-subscribed or incomplete (except a single code of one bit, or no code for a distance code).</returns>
    private static bool BuildTable(Span<uint> table, int tableBits, ReadOnlySpan<byte> lengths, TableKind kind)
    {
        Span<int> counts = stackalloc int[16];
        counts.Clear();
        foreach (var length in lengths)
        {
            counts[length]++;
        }

        counts[0] = 0;
        var maxLength = 15;
        while (maxLength > 0 && counts[maxLength] == 0)
        {
            maxLength--;
        }

        var mainSize = 1 << tableBits;
        if (maxLength == 0)
        {
            table[..mainSize].Fill(MissingCodeEntry);
            return kind != TableKind.Precode;
        }

        var left = 1;
        for (var length = 1; length <= 15; length++)
        {
            left = (left << 1) - counts[length];
            if (left < 0)
                return false;
        }

        // The symbols sorted by code length, then by value: the order of the canonical codes
        Span<int> offsets = stackalloc int[16];
        offsets[1] = 0;
        for (var length = 1; length < 15; length++)
        {
            offsets[length + 1] = offsets[length] + counts[length];
        }

        Span<ushort> sorted = stackalloc ushort[lengths.Length];
        for (var symbol = 0; symbol < lengths.Length; symbol++)
        {
            var length = lengths[symbol];
            if (length != 0)
            {
                sorted[offsets[length]++] = (ushort)symbol;
            }
        }

        if (left > 0)
        {
            // An incomplete code: zlib accepts a single code of one bit (the other one is missing)
            if (kind == TableKind.Precode || maxLength != 1)
                return false;

            table[..mainSize].Fill(MissingCodeEntry);
            var single = CreateEntry(kind, sorted[0], 1);
            for (var slot = 0; slot < mainSize; slot += 2)
            {
                table[slot] = single;
            }

            return true;
        }

        // The codewords are bit-reversed (the first bit read is the lowest), incremented in that form. The main table
        // holds 2^length entries for the current length: it is doubled (copied after itself) when the length grows, so that
        // a shorter codeword fills every entry whose low bits it is
        var codeLength = 1;
        while (counts[codeLength] == 0)
        {
            codeLength++;
        }

        var count = counts[codeLength];
        var codeword = 0;
        var tableEnd = 1 << codeLength;
        var index = 0;
        while (codeLength <= tableBits)
        {
            do
            {
                table[codeword] = CreateEntry(kind, sorted[index++], codeLength);
                if (codeword == tableEnd - 1)
                {
                    // The last codeword (all ones): the code has no longer one
                    for (; codeLength < tableBits; codeLength++)
                    {
                        table[..tableEnd].CopyTo(table[tableEnd..]);
                        tableEnd <<= 1;
                    }

                    return true;
                }

                var bit = 1 << BitOperations.Log2((uint)(codeword ^ (tableEnd - 1)));
                codeword = (codeword & (bit - 1)) | bit;
            }
            while (--count != 0);

            do
            {
                if (++codeLength <= tableBits)
                {
                    table[..tableEnd].CopyTo(table[tableEnd..]);
                    tableEnd <<= 1;
                }
            }
            while ((count = counts[codeLength]) == 0);
        }

        // The longer codewords: a subtable for each prefix of the main table bits, sized as zlib does (its codewords and
        // those of the longer lengths fill it)
        tableEnd = mainSize;
        var prefix = -1;
        var subtableStart = 0;
        while (true)
        {
            if ((codeword & (mainSize - 1)) != prefix)
            {
                prefix = codeword & (mainSize - 1);
                subtableStart = tableEnd;
                var subtableBits = codeLength - tableBits;
                var used = count;
                while (used < 1 << subtableBits)
                {
                    subtableBits++;
                    used = (used << 1) + counts[tableBits + subtableBits];
                }

                tableEnd = subtableStart + (1 << subtableBits);
                table[prefix] = ((uint)subtableStart << 16) | ExceptionalFlag | SubtableFlag | ((uint)subtableBits << 8) | (uint)tableBits;
            }

            var subLength = codeLength - tableBits;
            var entry = CreateEntry(kind, sorted[index++], subLength);
            for (var slot = subtableStart + (codeword >> tableBits); slot < tableEnd; slot += 1 << subLength)
            {
                table[slot] = entry;
            }

            if (codeword == (1 << codeLength) - 1)
                return true;

            var bit = 1 << BitOperations.Log2((uint)(codeword ^ ((1 << codeLength) - 1)));
            codeword = (codeword & (bit - 1)) | bit;
            count--;
            while (count == 0)
            {
                count = counts[++codeLength];
            }
        }
    }

    private static uint CreateEntry(TableKind kind, int symbol, int codeLength)
    {
        var bits = ((uint)codeLength << 8) | (uint)codeLength;
        switch (kind)
        {
            case TableKind.Precode:
                return ((uint)symbol << 16) | bits;

            case TableKind.LiteralLength:
                if (symbol < 256)
                    return ((uint)symbol << 16) | LiteralFlag | bits;

                if (symbol == 256)
                    return ExceptionalFlag | EndOfBlockFlag | bits;

                if (symbol < 286)
                    return ((uint)LengthBase[symbol - 257] << 16) | bits + LengthExtraBits[symbol - 257];

                return InvalidEntry | bits;

            default:
                if (symbol < 30)
                    return ((uint)DistanceBase[symbol] << 16) | bits + DistanceExtraBits[symbol];

                return InvalidEntry | bits;
        }
    }

    /// <summary>The bit buffer and the input position; past the end of the input, zero bytes are read and counted.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct BitState
    {
        public ulong Buffer;
        public int Count;
        public int Position;
        public int Overread;

        /// <summary>Gets the number of bits of the buffer that come from the input.</summary>
        public readonly int RealBits => Count - (Overread * 8);

        /// <summary>Gets a value indicating whether bits read after the end of the input were consumed.</summary>
        public readonly bool IsTruncated => Count < Overread * 8;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Refill(ReadOnlySpan<byte> input)
        {
            // Without a branch while the input has 8 bytes, as the fast loop does
            if (Position <= input.Length - 8)
            {
                unsafe
                {
                    Buffer |= Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref MemoryMarshal.GetReference(input), Position)) << Count;
                }

                Position += 7 - ((Count >> 3) & 7);
                Count |= 56;
                return;
            }

            RefillAtEnd(input);
        }

        private void RefillAtEnd(ReadOnlySpan<byte> input)
        {
            while (Count < 56)
            {
                ulong value = 0;
                if ((uint)Position < (uint)input.Length)
                {
                    value = input[Position];
                }
                else
                {
                    Overread++;
                }

                Position++;
                Buffer |= value << Count;
                Count += 8;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Consume(int count)
        {
            Buffer >>= count;
            Count -= count;
        }

        /// <summary>
        /// Gives back to the input the zero bytes read after its end and the whole bytes of the buffer: the bits left
        /// (fewer than 8) are those of the byte before the position.
        /// </summary>
        public void Unread()
        {
            // The zero bytes read after the end are the last whole bytes of the buffer
            Position -= Count / 8;
            Count &= 7;
            Overread = 0;
            Buffer &= (1UL << Count) - 1;
        }
    }
}
