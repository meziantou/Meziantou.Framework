// The design of the decoding tables and of the fast loop follows libdeflate 1.26 (lib/deflate_decompress.c and
// lib/decompress_template.h, MIT, https://github.com/ebiggers/libdeflate): see THIRD-PARTY-NOTICES.md.
using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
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
/// the input has 16 bytes and the output 294 bytes: it refills a 64-bit bit buffer without a branch, decodes up to four
/// literals per refill and copies the matches by 16 or 32 bytes (a pattern of a shorter distance is repeated with a shuffle).
/// An instance keeps its tables between blocks and is not thread-safe.
/// </para>
/// <para>
/// A long block whose short codes are mostly literals (the filtered rows of a photo) is decoded with a second main table,
/// whose entries hold two literals when the codes of both fit in its 11 bits. It is built once the block read
/// <see cref="PairTableDelay"/> bytes: a short block would not pay for it.
/// </para>
/// </remarks>
internal sealed class DeflateInflater
{
    private const int LiteralLengthTableBits = 11;
    private const int DistanceTableBits = 8;
    private const int PrecodeTableBits = 7;
    private const uint LiteralLengthTableMask = (1u << LiteralLengthTableBits) - 1;
    private const uint DistanceTableMask = (1u << DistanceTableBits) - 1;

    // The largest tables the codes accepted by zlib need (the "enough" program of zlib: enough 288 11 15, 32 8 15, 19 7 7)
    private const int LiteralLengthTableSize = 2342;
    private const int DistanceTableSize = 402;
    private const int PrecodeTableSize = 128;

    private const int MaxLiteralLengthCodes = 286;
    private const int MaxDistanceCodes = 30;

    // An iteration of the fast loop refills the bit buffer twice, which reads 16 bytes of input at most. It writes four
    // entries of literals (8 bytes), or three entries of literals (6 bytes) and a match of 258 bytes that CopyMatch writes
    // by 32 bytes (288 bytes)
    private const int FastInputMargin = 16;
    private const int FastOutputMargin = (3 * 2) + 288;

    // The number of bytes of input a block reads before its table of pairs is built, and the number of bytes the input must
    // still have then: a shorter rest would not pay for it
    private const int PairTableDelay = 1024;
    private const int PairTableMinimumInput = 3 * 1024;

    // The table of pairs is built when at least 1/16 of the codes are literals followed by a literal in the same entry, in units
    // of 2^-22 (the product of two probabilities in units of 2^-11)
    private const int PairTableMinimumProbability = 1 << 18;

    // An entry: bits 0-7, the number of bits to consume (code and extra bits; the main table bits for a subtable
    // pointer); bits 8-11, the length of the code (the number of bits of a subtable for a pointer); bits 16-31, the value
    // (a literal, the base of a length or a distance, a precode symbol, the start of a subtable)
    private const uint LiteralFlag = 1u << 15;
    private const uint ExceptionalFlag = 1u << 14;
    private const uint SubtableFlag = 1u << 13;
    private const uint EndOfBlockFlag = 1u << 12;
    private const uint InvalidEntry = ExceptionalFlag;

    // In the entries with LiteralFlag of the table of pairs: bits 16-31 hold two literals, the first one in the low byte
    private const uint PairFlag = 1u << 12;

    // The entries of the codes a code without them leaves (an incomplete or empty code): zlib reports them after 1 bit
    private const uint MissingCodeEntry = InvalidEntry | (1 << 8) | 1;

    private const InflateStatus Continue = (InflateStatus)(-1);

    // An instance per thread, reused by the images decoded one after the other: its tables are not allocated again
    [ThreadStatic]
    private static DeflateInflater? s_cached;

    // The entries of the symbols of each code, without the length of the code
    private static readonly uint[] PrecodeEntries = CreateSymbolEntries(TableKind.Precode, 19);
    private static readonly uint[] LiteralLengthEntries = CreateSymbolEntries(TableKind.LiteralLength, 288);
    private static readonly uint[] DistanceEntries = CreateSymbolEntries(TableKind.Distance, 32);

    private static readonly uint[] FixedLiteralLengthTable = CreateFixedTable(isDistance: false);
    private static readonly uint[] FixedDistanceTable = CreateFixedTable(isDistance: true);

    private readonly uint[] _literalLengthTable = new uint[LiteralLengthTableSize];
    private readonly uint[] _distanceTable = new uint[DistanceTableSize];
    private readonly uint[] _precodeTable = new uint[PrecodeTableSize];
    private readonly byte[] _lengths = new byte[MaxLiteralLengthCodes + MaxDistanceCodes];

    // The main table of the literals and lengths with two literals per entry, allocated for the first block that uses it
    private uint[]? _pairTable;
    private PairTableState _pairTableState;
    private int _pairTableDelay;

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

    /// <summary>Whether the current block uses the table of pairs.</summary>
    private enum PairTableState
    {
        Unused,

        /// <summary>The block has not read enough input yet.</summary>
        Undecided,
        Used,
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
        _pairTableState = PairTableState.Unused;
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

        // Two literals take 16 bits at least
        _pairTableState = PairTableState.Unused;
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
            if (state.Count < 3)
            {
                state.Refill(input);
            }

            precodeLengths[PrecodeOrder[i]] = (byte)(state.Buffer & 7);
            state.Consume(3);
        }

        if (state.IsTruncated)
            return InflateStatus.NeedMoreData;

        // zlib accepts a code length code without any code, then decodes every code length as 0, which leaves no end of block
        if (!BuildTable(_precodeTable, PrecodeTableBits, precodeLengths, TableKind.Precode))
            return InflateStatus.InvalidData;

        // The bit buffer is in local variables, which stay in registers
        var lengths = _lengths.AsSpan(0, literalLengthCount + distanceCount);
        var precodes = _precodeTable.AsSpan(0, PrecodeTableSize);
        var buffer = state.Buffer;
        var count = state.Count;
        var index = 0;
        while (index < lengths.Length)
        {
            // A code and its extra bits take 14 bits at most
            if (count < 14)
            {
                state.Buffer = buffer;
                state.Count = count;
                state.Refill(input);
                buffer = state.Buffer;
                count = state.Count;
            }

            var entry = precodes[(int)buffer & (PrecodeTableSize - 1)];
            buffer >>= (int)entry;
            count -= (byte)entry;
            var symbol = (int)(entry >> 16);
            if (symbol < 16)
            {
                if (count < state.Overread * 8)
                    return InflateStatus.NeedMoreData;

                lengths[index++] = (byte)symbol;
                continue;
            }

            var (baseRepeat, extraBits) = symbol switch
            {
                16 => (3, 2),
                17 => (3, 3),
                _ => (11, 7),
            };
            var repeat = baseRepeat + ((int)buffer & ((1 << extraBits) - 1));
            buffer >>= extraBits;
            count -= extraBits;
            if (count < state.Overread * 8)
                return InflateStatus.NeedMoreData;

            byte value = 0;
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

        state.Buffer = buffer;
        state.Count = count;
        if (lengths[256] == 0)
            return InflateStatus.InvalidData;

        if (!BuildTable(_literalLengthTable, LiteralLengthTableBits, lengths[..literalLengthCount], TableKind.LiteralLength) ||
            !BuildTable(_distanceTable, DistanceTableBits, lengths[literalLengthCount..], TableKind.Distance))
        {
            return InflateStatus.InvalidData;
        }

        _fixedCodes = false;
        _pairTableState = PairTableState.Undecided;
        _pairTableDelay = PairTableDelay;
        _stage = Stage.Huffman;
        return Continue;
    }

    private InflateStatus DecodeHuffman(ReadOnlySpan<byte> input, ref BitState state, Span<byte> output, ref int outputPosition, bool partialMatches)
    {
        var literalLengthTable = _fixedCodes ? FixedLiteralLengthTable : _literalLengthTable;
        var distanceTable = _fixedCodes ? FixedDistanceTable : _distanceTable;

        // The fast loop: the input holds the 16 bytes that two refills read, the output the 294 bytes an iteration writes
        var outputEnd = output.Length - FastOutputMargin;
        while (state.Overread == 0 && state.Position <= input.Length - FastInputMargin && outputPosition <= outputEnd)
        {
            var inputEnd = input.Length - FastInputMargin;
            if (_pairTableState == PairTableState.Undecided)
            {
                if (_pairTableDelay > 0)
                {
                    inputEnd = Math.Min(inputEnd, state.Position + _pairTableDelay);
                }
                else if (inputEnd - state.Position >= PairTableMinimumInput)
                {
                    _pairTableState = TryBuildPairTable() ? PairTableState.Used : PairTableState.Unused;
                }
            }

            var start = state.Position;
            var fastStatus = _pairTableState == PairTableState.Used
                ? DecodeFast<PairEntries>(input, ref state, output, ref outputPosition, inputEnd, outputEnd, _pairTable!, literalLengthTable, distanceTable)
                : DecodeFast<SingleEntries>(input, ref state, output, ref outputPosition, inputEnd, outputEnd, literalLengthTable, literalLengthTable, distanceTable);
            _pairTableDelay -= state.Position - start;
            if (fastStatus == InflateStatus.Done)
            {
                _stage = _finalBlock ? Stage.End : Stage.BlockHeader;
                return Continue;
            }

            if (fastStatus != Continue)
                return fastStatus;
        }

        // The slow loop: each code is decoded only when the input holds it (bytes after the end read as zeros), and
        // written only when the output has room
        ref var literalLengths = ref unsafe(MemoryMarshal.GetArrayDataReference(literalLengthTable));
        ref var distances = ref unsafe(MemoryMarshal.GetArrayDataReference(distanceTable));
        var bits = state;
        var written = outputPosition;
        var status = Continue;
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
    }

    /// <summary>
    /// The fast loop: decodes codes until the block ends, or the input is read after <paramref name="inputEnd"/>, or the output
    /// is written after <paramref name="outputEnd"/>.
    /// </summary>
    /// <param name="input">The input.</param>
    /// <param name="state">The bit buffer and the input position, which is <paramref name="inputEnd"/> at most.</param>
    /// <param name="output">The output.</param>
    /// <param name="outputPosition">The position of the next byte to write, which is <paramref name="outputEnd"/> at most; updated.</param>
    /// <param name="inputEnd">The last position an iteration starts at: <see cref="FastInputMargin"/> bytes before the end of the input at most.</param>
    /// <param name="outputEnd">The last position an iteration starts at: <see cref="FastOutputMargin"/> bytes before the end of the output at most.</param>
    /// <param name="mainTable">The main table of the literals and lengths, with the entries of <typeparamref name="TEntries"/>.</param>
    /// <param name="literalLengthTable">The table of the literals and lengths, which holds the subtables.</param>
    /// <param name="distanceTable">The table of the distances.</param>
    /// <typeparam name="TEntries"><see cref="SingleEntries"/> or <see cref="PairEntries"/>.</typeparam>
    /// <returns><see cref="InflateStatus.Done"/> at the end of the block, <see cref="InflateStatus.InvalidData"/>, or <see cref="Continue"/>.</returns>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static InflateStatus DecodeFast<TEntries>(ReadOnlySpan<byte> input, ref BitState state, Span<byte> output, ref int outputPosition, int inputEnd, int outputEnd, uint[] mainTable, uint[] literalLengthTable, uint[] distanceTable)
        where TEntries : struct
    {
        Debug.Assert(inputEnd <= input.Length - FastInputMargin && outputEnd <= output.Length - FastOutputMargin);
        Debug.Assert(state.Position <= inputEnd && outputPosition <= outputEnd && state.Overread == 0);
        ref var entries = ref unsafe(MemoryMarshal.GetArrayDataReference(mainTable));
        ref var literalLengths = ref unsafe(MemoryMarshal.GetArrayDataReference(literalLengthTable));
        ref var distances = ref unsafe(MemoryMarshal.GetArrayDataReference(distanceTable));
        ref var source = ref unsafe(MemoryMarshal.GetReference(input));
        ref var target = ref unsafe(MemoryMarshal.GetReference(output));
        var buffer = state.Buffer;
        var count = state.Count;
        var position = state.Position;
        var written = outputPosition;
        var status = Continue;
        RefillFast(ref source, ref buffer, ref count, ref position);
        var entry = GetEntry(ref entries, buffer, LiteralLengthTableMask);
        while (true)
        {
            // The buffer holds 56 bits at least. The entry of the next code is read before the buffer is refilled, so the codes
            // do not wait for the refill. The literals of an entry of the main table take 11 bits at most
            if ((entry & LiteralFlag) != 0)
            {
                buffer >>= (int)entry;
                count -= (byte)entry;
                WriteLiterals<TEntries>(ref target, ref written, entry);
                entry = GetEntry(ref entries, buffer, LiteralLengthTableMask);
                if ((entry & LiteralFlag) != 0)
                {
                    buffer >>= (int)entry;
                    count -= (byte)entry;
                    WriteLiterals<TEntries>(ref target, ref written, entry);
                    entry = GetEntry(ref entries, buffer, LiteralLengthTableMask);
                    if ((entry & LiteralFlag) != 0)
                    {
                        buffer >>= (int)entry;
                        count -= (byte)entry;
                        WriteLiterals<TEntries>(ref target, ref written, entry);
                        entry = GetEntry(ref entries, buffer, LiteralLengthTableMask);
                        if ((entry & LiteralFlag) != 0)
                        {
                            // 12 bits are left at least: they hold the index of the next entry
                            buffer >>= (int)entry;
                            count -= (byte)entry;
                            WriteLiterals<TEntries>(ref target, ref written, entry);
                            entry = GetEntry(ref entries, buffer, LiteralLengthTableMask);
                            goto Next;
                        }
                    }
                }
            }

            // 23 bits are left at least: a length code and its extra bits take 20 bits at most
            if ((entry & ExceptionalFlag) != 0)
            {
                if ((entry & SubtableFlag) != 0)
                {
                    buffer >>= LiteralLengthTableBits;
                    count -= LiteralLengthTableBits;
                    entry = GetSubtableEntry(ref literalLengths, buffer, entry);
                    if ((entry & LiteralFlag) != 0)
                    {
                        // The index of the next entry may need the refill
                        buffer >>= (int)entry;
                        count -= (byte)entry;
                        WriteLiterals<SingleEntries>(ref target, ref written, entry);
                        if (position > inputEnd || written > outputEnd)
                            break;

                        RefillFast(ref source, ref buffer, ref count, ref position);
                        entry = GetEntry(ref entries, buffer, LiteralLengthTableMask);
                        continue;
                    }
                }

                if ((entry & ExceptionalFlag) != 0)
                {
                    if ((entry & EndOfBlockFlag) != 0)
                    {
                        buffer >>= (int)entry;
                        count -= (byte)entry;
                        status = InflateStatus.Done;
                    }
                    else
                    {
                        status = InflateStatus.InvalidData;
                    }

                    break;
                }
            }

            var saved = buffer;
            buffer >>= (int)entry;
            count -= (byte)entry;
            var length = (int)(entry >> 16) + (int)(GetLowBits(saved, entry) >> (int)((entry >> 8) & 0xF));

            // A distance code and its extra bits take 28 bits at most, and the index of the entry after them 11 bits
            if (count < 28 + LiteralLengthTableBits)
            {
                RefillFast(ref source, ref buffer, ref count, ref position);
            }

            entry = GetEntry(ref distances, buffer, DistanceTableMask);
            if ((entry & ExceptionalFlag) != 0)
            {
                if ((entry & SubtableFlag) != 0)
                {
                    buffer >>= DistanceTableBits;
                    count -= DistanceTableBits;
                    entry = GetSubtableEntry(ref distances, buffer, entry);
                }

                if ((entry & ExceptionalFlag) != 0)
                {
                    status = InflateStatus.InvalidData;
                    break;
                }
            }

            saved = buffer;
            buffer >>= (int)entry;
            count -= (byte)entry;
            var distance = (int)(entry >> 16) + (int)(GetLowBits(saved, entry) >> (int)((entry >> 8) & 0xF));
            if (distance > written)
            {
                status = InflateStatus.InvalidData;
                break;
            }

            entry = GetEntry(ref entries, buffer, LiteralLengthTableMask);
            unsafe
            {
                CopyMatch(ref Unsafe.Add(ref target, written), distance, length);
            }

            written += length;

        Next:
            if (position > inputEnd || written > outputEnd)
                break;

            RefillFast(ref source, ref buffer, ref count, ref position);
        }

        state = new BitState { Buffer = buffer, Count = count, Position = position };
        outputPosition = written;
        return status;
    }

    /// <summary>Fills the bit buffer with 56 bits at least, from the 8 bytes of the input at the position.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void RefillFast(ref byte source, ref ulong buffer, ref int count, ref int position)
    {
        unsafe
        {
            buffer |= Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref source, position)) << count;
        }

        position += 7 - ((count >> 3) & 7);
        count |= 56;
    }

    /// <summary>Gets the entry of the next code in a main table, which has more than <paramref name="mask"/> entries.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetEntry(ref uint table, ulong buffer, uint mask) => unsafe(Unsafe.Add(ref table, (nuint)((uint)buffer & mask)));

    /// <summary>Gets the entry of a long code in the subtable of an entry of the main table.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetSubtableEntry(ref uint table, ulong buffer, uint pointer) => unsafe(Unsafe.Add(ref table, (int)(pointer >> 16) + ((int)buffer & ((1 << (int)((pointer >> 8) & 0xF)) - 1))));

    /// <summary>Gets the bits an entry consumes: those of the code, then its extra bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetLowBits(ulong buffer, uint entry) => Bmi2.IsSupported ? Bmi2.ZeroHighBits((uint)buffer, entry) : (uint)buffer & ((1u << (byte)entry) - 1);

    /// <summary>Writes the literals of an entry; for <see cref="PairEntries"/>, two bytes are written for a single literal too.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteLiterals<TEntries>(ref byte target, ref int written, uint entry)
        where TEntries : struct
    {
        unsafe
        {
            if (typeof(TEntries) == typeof(PairEntries))
            {
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref target, written), BitConverter.IsLittleEndian ? (ushort)(entry >> 16) : BinaryPrimitives.ReverseEndianness((ushort)(entry >> 16)));
                written += 1 + (int)((entry >> 12) & 1);
            }
            else
            {
                Unsafe.Add(ref target, written) = (byte)(entry >> 16);
                written++;
            }
        }
    }

    /// <summary>Builds the table of pairs of the current block, when enough of its codes are short literals.</summary>
    private bool TryBuildPairTable()
    {
        // A code of n bits is read with a probability of 2^-n: the sum, for the literals of each length, of the probability
        // that a literal follows whose code fits in the bits left
        Span<int> counts = stackalloc int[16];
        counts.Clear();
        foreach (var length in _lengths.AsSpan(0, 256))
        {
            counts[length]++;
        }

        var probability = 0;
        var nextProbability = 0;
        for (var length = LiteralLengthTableBits - 1; length > 0; length--)
        {
            var nextLength = LiteralLengthTableBits - length;
            nextProbability += counts[nextLength] << (LiteralLengthTableBits - nextLength);
            probability += (counts[length] << (LiteralLengthTableBits - length)) * nextProbability;
        }

        if (probability < PairTableMinimumProbability)
            return false;

        var singles = _literalLengthTable.AsSpan(0, 1 << LiteralLengthTableBits);
        var pairs = (_pairTable ??= new uint[1 << LiteralLengthTableBits]).AsSpan(0, 1 << LiteralLengthTableBits);
        for (var i = 0; i < pairs.Length; i++)
        {
            // The bits after the first code are the index of the second one, when it takes only those
            var entry = singles[i];
            var next = singles[i >> (int)(entry & 0xF)];
            var bitCount = (entry & 0xFF) + (next & 0xFF);
            var pair = ((next & 0xFF0000) << 8) | (entry & 0xFF0000) | LiteralFlag | PairFlag | bitCount;

            // Without a branch for each condition: the processor would not predict them
            pairs[i] = (entry & next & LiteralFlag) != 0 & bitCount <= LiteralLengthTableBits ? pair : entry;
        }

        return true;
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
        for (var start = 0; start < lengths.Length; start += 8)
        {
            // Most symbols of a short block have no code: they are skipped by groups of 8
            var group = lengths.Slice(start, Math.Min(8, lengths.Length - start));
            if (IsUnused(group))
                continue;

            foreach (var length in group)
            {
                counts[length]++;
            }
        }

        var unusedSymbols = counts[0];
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

        // The symbols sorted by code length, then by value: the order of the canonical codes, after the
        // symbols without a code that are not skipped
        Span<int> offsets = stackalloc int[16];
        offsets[0] = 0;
        offsets[1] = unusedSymbols;
        for (var length = 1; length < 15; length++)
        {
            offsets[length + 1] = offsets[length] + counts[length];
        }

        Span<ushort> sorted = stackalloc ushort[lengths.Length];
        for (var symbol = 0; symbol < lengths.Length; symbol++)
        {
            if ((symbol & 7) == 0 && IsUnused(lengths.Slice(symbol, Math.Min(8, lengths.Length - symbol))))
            {
                symbol += 7;
                continue;
            }

            sorted[offsets[lengths[symbol]]++] = (ushort)symbol;
        }

        ReadOnlySpan<ushort> symbols = sorted[unusedSymbols..];
        ReadOnlySpan<uint> symbolEntries = kind switch
        {
            TableKind.Precode => PrecodeEntries,
            TableKind.LiteralLength => LiteralLengthEntries,
            _ => DistanceEntries,
        };

        if (left > 0)
        {
            // An incomplete code: zlib accepts a single code of one bit (the other one is missing)
            if (kind == TableKind.Precode || maxLength != 1)
                return false;

            table[..mainSize].Fill(MissingCodeEntry);
            var single = CreateEntry(symbolEntries, symbols[0], 1);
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
                table[codeword] = CreateEntry(symbolEntries, symbols[index++], codeLength);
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
            var entry = CreateEntry(symbolEntries, symbols[index++], subLength);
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

    /// <summary>Gets a value indicating whether 8 symbols have no code (<see langword="false"/> for fewer symbols).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsUnused(ReadOnlySpan<byte> lengths) => lengths.Length == 8 && BinaryPrimitives.ReadUInt64LittleEndian(lengths) == 0;

    private static uint CreateEntry(ReadOnlySpan<uint> symbolEntries, int symbol, int codeLength) => symbolEntries[symbol] + ((uint)codeLength * 0x101);

    private static uint[] CreateSymbolEntries(TableKind kind, int count)
    {
        var entries = new uint[count];
        for (var symbol = 0; symbol < count; symbol++)
        {
            entries[symbol] = CreateSymbolEntry(kind, symbol);
        }

        return entries;
    }

    private static uint CreateSymbolEntry(TableKind kind, int symbol) => kind switch
    {
        TableKind.Precode => (uint)symbol << 16,
        TableKind.LiteralLength => symbol switch
        {
            < 256 => ((uint)symbol << 16) | LiteralFlag,
            256 => ExceptionalFlag | EndOfBlockFlag,
            < 286 => ((uint)LengthBase[symbol - 257] << 16) | LengthExtraBits[symbol - 257],
            _ => InvalidEntry,
        },
        _ => symbol < 30 ? ((uint)DistanceBase[symbol] << 16) | DistanceExtraBits[symbol] : InvalidEntry,
    };

    /// <summary>The entries of a main table that hold one literal at most.</summary>
    private readonly struct SingleEntries;

    /// <summary>The entries of the table of pairs, which hold one or two literals.</summary>
    private readonly struct PairEntries;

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
