using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

// Compiled into Meziantou.Framework.Imaging, Meziantou.Framework.Geo.GeoParquet, Meziantou.Framework.WebPlatform and
// Meziantou.Framework.Compression, internal to each, in the namespace of each library.
#if MEZIANTOU_FRAMEWORK_IMAGING
namespace Meziantou.Framework.Imaging.Internals;
#elif MEZIANTOU_FRAMEWORK_WEBPLATFORM
namespace Meziantou.Framework.WebPlatform.Compression;
#elif MEZIANTOU_FRAMEWORK_COMPRESSION
namespace Meziantou.Framework.Compression.Internals;
#else
namespace Meziantou.Framework.Geo.Internals;
#endif

/// <summary>
/// A decoder of Zstandard frames (RFC 8878) into a buffer that holds the whole output, so that a match reads the bytes
/// decoded before it in place. The dictionaries are not supported, except the raw content dictionaries of
/// <see cref="DecompressWithRawDictionary"/>. An instance keeps its decoding tables between calls and is not thread-safe.
/// A stream decodes a frame block by block, into a buffer that holds the window only, with <see cref="ReadFrameHeader"/>,
/// <see cref="BeginFrame"/>, <see cref="GetBlockContentLength"/> and <see cref="DecodeBlock"/>.
/// </summary>
/// <remarks>The sections cited are those of RFC 8878.</remarks>
internal sealed class ZstdDecoder
{
    /// <summary>The magic number of a frame, little-endian (section 3.1.1).</summary>
    internal const uint FrameMagic = 0xFD2FB528;

    /// <summary>The largest number of bytes that a block produces, or that it takes without its header (section 3.1.1.2).</summary>
    internal const int MaxBlockSize = 128 * 1024;

    /// <summary>The length of the header of a block (section 3.1.1.2).</summary>
    internal const int BlockHeaderLength = 3;

    /// <summary>The room after the content of a block that lets <see cref="DecodeBlock"/> copy all the sequences by vectors.</summary>
    internal const int OutputSlack = WildcopyOverlength;

    private const int MaxLiteralsLengthSymbol = 35;
    private const int MaxMatchLengthSymbol = 52;
    private const int MaxOffsetSymbol = 31;
    private const int MaxHuffmanBits = 11;

    // The bytes that the vector copies of a sequence may write after its match, and read after its literals
    private const int WildcopyOverlength = 32;

    // A sequence produces at least 3 bytes (its match)
    private const int MaxSequenceCount = (MaxBlockSize / 3) + 1;

    // The bits that a sequence decoded by ExecuteSequences may read: two 64-bit words, each holding at least 57 bits
    private const int MinFastSequenceBits = 114;

    // The largest numbers of bits of the states of the literals lengths, the offsets and the match lengths (section 4.1)
    private const int MaxStateBits = 9 + 8 + 9;

    // Section 3.1.1.3.2.1.1: the baselines and the extra bits of the literals length codes and the match length codes
    private static ReadOnlySpan<int> LiteralsLengthBaselines => [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 18, 20, 22, 24, 28, 32, 40, 48, 64, 128, 256, 512, 1024, 2048, 4096, 8192, 16384, 32768, 65536];

    private static ReadOnlySpan<byte> LiteralsLengthBits => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 3, 3, 4, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];

    private static ReadOnlySpan<int> MatchLengthBaselines => [3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 37, 39, 41, 43, 47, 51, 59, 67, 83, 99, 131, 259, 515, 1027, 2051, 4099, 8195, 16387, 32771, 65539];

    private static ReadOnlySpan<byte> MatchLengthBits => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 3, 3, 4, 4, 5, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];

    // Section 3.1.1.3.2.2: the default distributions
    private static ReadOnlySpan<short> DefaultLiteralsLengthDistribution => [4, 3, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 3, 2, 1, 1, 1, 1, 1, -1, -1, -1, -1];

    private static ReadOnlySpan<short> DefaultMatchLengthDistribution => [1, 4, 3, 2, 2, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, -1, -1, -1, -1, -1, -1, -1];

    private static ReadOnlySpan<short> DefaultOffsetDistribution => [1, 1, 1, 1, 1, 1, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, -1, -1, -1, -1, -1];

    // Section 3.1.1.5: the vector copies of the overlapping matches. For an offset of 1 to 15, the indices of the bytes of
    // the match that repeat its first offset bytes over 16 bytes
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

    // For an offset of 1 to 15, the largest multiple of the offset up to 16: the step of the stores of its pattern
    private static ReadOnlySpan<byte> PatternSteps => [16, 16, 16, 15, 16, 15, 12, 14, 16, 9, 10, 11, 12, 13, 14, 15];

    // Section 3.1.1.3.2.2: the tables of the predefined distributions, which do not change
    private static readonly FseTable PredefinedLiteralsLengths = FseTable.CreatePredefined(DefaultLiteralsLengthDistribution, 6, LiteralsLengthBaselines, LiteralsLengthBits);
    private static readonly FseTable PredefinedOffsets = FseTable.CreatePredefined(DefaultOffsetDistribution, 5, [], []);
    private static readonly FseTable PredefinedMatchLengths = FseTable.CreatePredefined(DefaultMatchLengthDistribution, 6, MatchLengthBaselines, MatchLengthBits);

    // The tables that the RLE modes and the table descriptions of the sequences set up
    private readonly FseTable _describedLiteralsLengths = new(9, hasSequenceSymbols: true);
    private readonly FseTable _describedOffsets = new(8, hasSequenceSymbols: true);
    private readonly FseTable _describedMatchLengths = new(9, hasSequenceSymbols: true);
    private readonly FseTable _weights = new(6, hasSequenceSymbols: false);
    private readonly short[] _distribution = new short[256];

    // The Huffman decoding table: the symbol in the high byte, the number of bits in the low byte
    private readonly ushort[] _huffmanTable = new ushort[1 << MaxHuffmanBits];
    private readonly byte[] _huffmanWeights = new byte[256];
    private readonly byte[] _literals = new byte[MaxBlockSize + WildcopyOverlength];
    private int _huffmanMaxBits = -1;

    // The repeated offsets of the frame (section 3.1.1.5)
    private readonly int[] _repeatedOffsets = new int[3];

    // The tables of the sequences of the previous block of the frame, which the Repeat_Mode uses: predefined or described
    private FseTable? _literalsLengths;
    private FseTable? _offsets;
    private FseTable? _matchLengths;

    // The length of the raw content dictionary that precedes the content of the frame in the output (DecompressWithRawDictionary)
    private int _prefixLength;

    // Whether the last error is an output that is too short for the decoded data (DecompressWithRawDictionary)
    private bool _outputOverflowed;

    /// <summary>
    /// Decodes the frames of <paramref name="source"/> (skippable frames are skipped) into <paramref name="destination"/>,
    /// which they must fill exactly.
    /// </summary>
    /// <param name="source">One or more frames, and nothing else.</param>
    /// <param name="destination">Receives the decoded bytes.</param>
    /// <exception cref="InvalidDataException">The data are not valid Zstandard frames, use a dictionary, or do not produce exactly the length of <paramref name="destination"/>.</exception>
    public void Decompress(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var position = 0;
        var written = 0;
        var frames = 0;
        while (position < source.Length)
        {
            if (source.Length - position < 4)
                throw Corrupt("the data end inside a frame magic number.");

            var magic = BinaryPrimitives.ReadUInt32LittleEndian(source[position..]);
            if (IsSkippableFrameMagic(magic))
            {
                // Section 3.1.2: a skippable frame
                if (source.Length - position < 8)
                    throw Corrupt("a skippable frame is truncated.");

                var size = BinaryPrimitives.ReadUInt32LittleEndian(source[(position + 4)..]);
                if (size > (uint)(source.Length - position - 8))
                    throw Corrupt("a skippable frame is truncated.");

                position += 8 + (int)size;
                continue;
            }

            if (magic != FrameMagic)
                throw Corrupt("a frame does not start with the Zstandard magic number.");

            position += 4;
            position += DecodeFrame(source[position..], destination, ref written);
            frames++;
        }

        if (frames == 0)
            throw Corrupt("the data have no frame.");

        if (written != destination.Length)
            throw Corrupt(string.Create(CultureInfo.InvariantCulture, $"the frames produce {written} bytes; {destination.Length} are expected."));
    }

    /// <summary>
    /// Decodes the frames of <paramref name="source"/> (skippable frames are skipped), compressed with a raw content dictionary
    /// (section 5: the content of the dictionary precedes the content of each frame, and the repeated offsets and the
    /// entropy tables have their initial values). The decoded length does not have to be known.
    /// </summary>
    /// <param name="source">One or more frames, and nothing else.</param>
    /// <param name="dictionary">The content of the dictionary.</param>
    /// <param name="maxLength">The maximum length of the decoded data.</param>
    /// <returns>The decoded data.</returns>
    /// <exception cref="InvalidDataException">The data are not valid Zstandard frames, use a dictionary that is not a raw content dictionary, or decode to more than <paramref name="maxLength"/> bytes.</exception>
    public byte[] DecompressWithRawDictionary(ReadOnlySpan<byte> source, ReadOnlySpan<byte> dictionary, int maxLength)
    {
        var result = new List<byte[]>();
        var total = 0;
        var position = 0;
        var frames = 0;
        var capacity = (long)Math.Max(64 * 1024, source.Length * 4L);
        byte[]? buffer = null;
        try
        {
            _prefixLength = dictionary.Length;
            while (position < source.Length)
            {
                if (source.Length - position < 4)
                    throw Corrupt("the data end inside a frame magic number.");

                var magic = BinaryPrimitives.ReadUInt32LittleEndian(source[position..]);
                if (IsSkippableFrameMagic(magic))
                {
                    if (source.Length - position < 8)
                        throw Corrupt("a skippable frame is truncated.");

                    var size = BinaryPrimitives.ReadUInt32LittleEndian(source[(position + 4)..]);
                    if (size > (uint)(source.Length - position - 8))
                        throw Corrupt("a skippable frame is truncated.");

                    position += 8 + (int)size;
                    continue;
                }

                if (magic != FrameMagic)
                    throw Corrupt("a frame does not start with the Zstandard magic number.");

                position += 4;

                // The output of a frame is [dictionary][content]. One buffer serves every frame (the content of a frame
                // never overwrites the dictionary), and it grows until the content of a frame fits.
                var frame = source[position..];
                while (true)
                {
                    if (buffer is null)
                    {
                        var bufferLength = dictionary.Length + Math.Min(capacity, maxLength - total);
                        if (bufferLength > Array.MaxLength)
                            throw Corrupt("the decoded data are too long.");

                        buffer = new byte[bufferLength];
                        dictionary.CopyTo(buffer);
                    }

                    var written = dictionary.Length;
                    try
                    {
                        _outputOverflowed = false;
                        position += DecodeFrame(frame, buffer.AsSpan(0, dictionary.Length + (int)Math.Min(capacity, maxLength - total)), ref written);
                    }
                    catch (InvalidDataException) when (_outputOverflowed && capacity < maxLength - total)
                    {
                        capacity *= 2;
                        if (dictionary.Length + Math.Min(capacity, maxLength - total) > buffer.Length)
                        {
                            buffer = null;
                        }

                        continue;
                    }
                    catch (InvalidDataException) when (_outputOverflowed)
                    {
                        throw Corrupt("the decoded data are too long.");
                    }

                    result.Add(buffer[dictionary.Length..written]);
                    total += written - dictionary.Length;
                    break;
                }

                frames++;
            }
        }
        finally
        {
            _prefixLength = 0;
        }

        if (frames == 0)
            throw Corrupt("the data have no frame.");

        var output = new byte[total];
        var offset = 0;
        foreach (var part in result)
        {
            part.CopyTo(output, offset);
            offset += part.Length;
        }

        return output;
    }

    internal static InvalidDataException Corrupt(string message) => new("The Zstandard data are invalid: " + message);

    private InvalidDataException Overflow()
    {
        _outputOverflowed = true;
        return new("The Zstandard data are invalid: the frames produce more bytes than expected.");
    }

    /// <summary>Gets a value indicating whether a magic number is the one of a skippable frame (section 3.1.2).</summary>
    internal static bool IsSkippableFrameMagic(uint magic) => (magic & 0xFFFFFFF0) == 0x184D2A50;

    /// <summary>Gets the length of the header of a frame, without its magic number, from its first byte (section 3.1.1.1).</summary>
    internal static int GetFrameHeaderLength(byte descriptor)
    {
        var singleSegment = (descriptor & 0x20) != 0;
        return 1 + (singleSegment ? 0 : 1) + GetDictionaryIdSize(descriptor) + GetContentSizeSize(descriptor);
    }

    private static int GetDictionaryIdSize(byte descriptor) => (descriptor & 3) switch { 0 => 0, 1 => 1, 2 => 2, _ => 4 };

    private static int GetContentSizeSize(byte descriptor) => (descriptor >> 6) switch { 0 => (descriptor & 0x20) != 0 ? 1 : 0, 1 => 2, 2 => 4, _ => 8 };

    /// <summary>Reads the header of a frame (section 3.1.1.1), after its magic number.</summary>
    internal static FrameHeader ReadFrameHeader(ReadOnlySpan<byte> frame)
    {
        if (frame.IsEmpty)
            throw Corrupt("a frame header is truncated.");

        // Section 3.1.1.1.1: Frame_Header_Descriptor
        var descriptor = frame[0];
        var singleSegment = (descriptor & 0x20) != 0;
        if ((descriptor & 0x08) != 0)
            throw Corrupt("the reserved bit of a frame header is set.");

        var hasChecksum = (descriptor & 0x04) != 0;
        var headerLength = GetFrameHeaderLength(descriptor);
        if (frame.Length < headerLength)
            throw Corrupt("a frame header is truncated.");

        var position = 1;
        ulong windowSize = 0;
        if (!singleSegment)
        {
            // Section 3.1.1.1.2: Window_Descriptor
            var exponent = frame[position] >> 3;
            var mantissa = frame[position] & 7;
            var windowBase = 1UL << (10 + exponent);
            windowSize = windowBase + ((windowBase / 8) * (ulong)mantissa);
            position++;
        }

        ulong dictionaryId = 0;
        var dictionaryIdSize = GetDictionaryIdSize(descriptor);
        for (var i = 0; i < dictionaryIdSize; i++)
        {
            dictionaryId |= (ulong)frame[position + i] << (8 * i);
        }

        position += dictionaryIdSize;
        if (dictionaryId != 0)
            throw Corrupt("a frame needs a dictionary.");

        ulong? contentSize = null;
        var contentSizeSize = GetContentSizeSize(descriptor);
        if (contentSizeSize > 0)
        {
            ulong value = 0;
            for (var i = 0; i < contentSizeSize; i++)
            {
                value |= (ulong)frame[position + i] << (8 * i);
            }

            contentSize = contentSizeSize == 2 ? value + 256 : value;
        }

        if (singleSegment)
        {
            windowSize = contentSize!.Value;
        }

        return new FrameHeader(headerLength, windowSize, contentSize, hasChecksum);
    }

    /// <summary>
    /// Starts to decode the blocks of a frame: the Huffman table, the FSE tables and the offsets are repeated from earlier
    /// blocks of the frame only.
    /// </summary>
    internal void BeginFrame()
    {
        _huffmanMaxBits = -1;
        _literalsLengths = null;
        _offsets = null;
        _matchLengths = null;
        _repeatedOffsets[0] = 1;
        _repeatedOffsets[1] = 4;
        _repeatedOffsets[2] = 8;
    }

    /// <summary>Reads the 3 bytes of the header of a block (section 3.1.1.2).</summary>
    internal static int ReadBlockHeader(ReadOnlySpan<byte> data) => data[0] | (data[1] << 8) | (data[2] << 16);

    /// <summary>Gets a value indicating whether a block is the last one of its frame.</summary>
    internal static bool IsLastBlock(int blockHeader) => (blockHeader & 1) != 0;

    /// <summary>Checks the header of a block and gets the length of the content that follows it.</summary>
    internal static int GetBlockContentLength(int blockHeader, int blockMaximumSize)
    {
        var blockSize = blockHeader >> 3;
        if (blockSize > blockMaximumSize)
            throw Corrupt("a block is larger than the maximum block size of its frame.");

        return ((blockHeader >> 1) & 3) switch
        {
            0 or 2 => blockSize,
            1 => 1,
            _ => throw Corrupt("a block has the reserved type."),
        };
    }

    /// <summary>
    /// Decodes a block (section 3.1.1.2). The output ends with the content of the frame decoded before the block, at least the
    /// last <see cref="FrameHeader.WindowSize"/> bytes of it.
    /// </summary>
    /// <param name="blockHeader">The header of the block, checked by <see cref="GetBlockContentLength"/>.</param>
    /// <param name="content">The content of the block.</param>
    /// <param name="output">The output.</param>
    /// <param name="written">The position of the output, advanced past the block.</param>
    /// <param name="frameStart">The position, in the output, of the first byte of the frame that is still there.</param>
    /// <param name="header">The header of the frame.</param>
    internal void DecodeBlock(int blockHeader, ReadOnlySpan<byte> content, Span<byte> output, ref int written, int frameStart, in FrameHeader header)
    {
        var blockSize = blockHeader >> 3;
        switch ((blockHeader >> 1) & 3)
        {
            case 0:
                if (output.Length - written < blockSize)
                    throw Overflow();

                content.CopyTo(output[written..]);
                written += blockSize;
                break;

            case 1:
                if (output.Length - written < blockSize)
                    throw Overflow();

                output.Slice(written, blockSize).Fill(content[0]);
                written += blockSize;
                break;

            default:
                var start = written;
                DecodeCompressedBlock(content, output, ref written, frameStart, (long)Math.Min(header.WindowSize, int.MaxValue), _repeatedOffsets);
                if (written - start > header.BlockMaximumSize)
                    throw Corrupt("a block produces more bytes than the maximum block size of its frame.");

                break;
        }
    }

    /// <summary>Decodes one frame (section 3.1.1) after its magic number.</summary>
    /// <returns>The number of bytes of the frame.</returns>
    private int DecodeFrame(ReadOnlySpan<byte> frame, Span<byte> output, ref int written)
    {
        var header = ReadFrameHeader(frame);
        var position = header.Length;
        var frameStart = written;
        BeginFrame();
        while (true)
        {
            if (frame.Length - position < BlockHeaderLength)
                throw Corrupt("a block header is truncated.");

            var blockHeader = ReadBlockHeader(frame[position..]);
            position += BlockHeaderLength;
            var contentLength = GetBlockContentLength(blockHeader, header.BlockMaximumSize);
            if (frame.Length - position < contentLength)
                throw Corrupt("a block is truncated.");

            DecodeBlock(blockHeader, frame.Slice(position, contentLength), output, ref written, frameStart, header);
            position += contentLength;
            if (IsLastBlock(blockHeader))
                break;
        }

        if (header.ContentSize is { } expected && (ulong)(written - frameStart) != expected)
            throw Corrupt("a frame does not produce the content size of its header.");

        if (header.HasChecksum)
        {
            if (frame.Length - position < 4)
                throw Corrupt("the checksum of a frame is truncated.");

            var checksum = BinaryPrimitives.ReadUInt32LittleEndian(frame[position..]);
            if ((uint)XxHash64.Compute(output[frameStart..written]) != checksum)
                throw Corrupt("the content of a frame does not match its checksum.");

            position += 4;
        }

        return position;
    }

    /// <summary>Decodes a compressed block (section 3.1.1.3).</summary>
    private void DecodeCompressedBlock(ReadOnlySpan<byte> block, Span<byte> output, ref int written, int frameStart, long window, Span<int> repeatedOffsets)
    {
        var literalsSectionLength = DecodeLiterals(block, out var literalCount);
        var position = written;
        var literalPosition = DecodeSequences(block[literalsSectionLength..], literalCount, output, ref position, frameStart, window, repeatedOffsets);

        // Section 3.1.1.4: the literals after the last sequence
        var rest = literalCount - literalPosition;
        if (rest > output.Length - position)
            throw Overflow();

        _literals.AsSpan(literalPosition, rest).CopyTo(output[position..]);
        written = position + rest;
    }

    /// <summary>Copies the literals of a sequence by vectors of 16 bytes, which may read 16 bytes after them and write 16 bytes after them.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopyLiterals(ref byte destination, ref byte source, int length)
    {
        unsafe
        {
            // Most literal runs are short: the first 16 bytes are copied without a branch
            Vector128.LoadUnsafe(ref source).StoreUnsafe(ref destination);
            for (nuint offset = 16; offset < (nuint)length; offset += 16)
            {
                Vector128.LoadUnsafe(ref source, offset).StoreUnsafe(ref destination, offset);
            }
        }
    }

    /// <summary>
    /// Copies a match by vectors, which may write 31 bytes after it. The same as
    /// <c>DeflateInflater.CopyMatch</c> of Meziantou.Framework.Imaging.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopyMatch(ref byte destination, int offset, int length)
    {
        unsafe
        {
            ref var source = ref Unsafe.Subtract(ref destination, offset);
            if (offset >= 32 && Vector256.IsHardwareAccelerated)
            {
                // Most matches are short: the first 32 bytes are copied without a branch
                Vector256.LoadUnsafe(ref source).StoreUnsafe(ref destination);
                for (nuint position = 32; position < (nuint)length; position += 32)
                {
                    Vector256.LoadUnsafe(ref source, position).StoreUnsafe(ref destination, position);
                }
            }
            else if (offset >= 32)
            {
                // The 32 bytes of an iteration are read before the destination of its stores
                Vector128.LoadUnsafe(ref source).StoreUnsafe(ref destination);
                Vector128.LoadUnsafe(ref source, 16).StoreUnsafe(ref destination, 16);
                for (nuint position = 32; position < (nuint)length; position += 32)
                {
                    var low = Vector128.LoadUnsafe(ref source, position);
                    var high = Vector128.LoadUnsafe(ref source, position + 16);
                    low.StoreUnsafe(ref destination, position);
                    high.StoreUnsafe(ref destination, position + 16);
                }
            }
            else if (offset >= 16)
            {
                // Each vector reads the bytes before the destination of its store (the previous stores wrote them)
                Vector128.LoadUnsafe(ref source).StoreUnsafe(ref destination);
                Vector128.LoadUnsafe(ref source, 16).StoreUnsafe(ref destination, 16);
                for (nuint position = 32; position < (nuint)length; position += 16)
                {
                    Vector128.LoadUnsafe(ref source, position).StoreUnsafe(ref destination, position);
                }
            }
            else
            {
                // The pattern of the offset (the bytes after it, not written yet, are not used), stored by multiples of the
                // offset, two stores an iteration. The indices are below 16: the shuffle of the processor gives the same bytes
                var indices = Vector128.LoadUnsafe(ref MemoryMarshal.GetReference(PatternIndices), (nuint)offset * 16);
                var pattern = Vector128.ShuffleNative(Vector128.LoadUnsafe(ref source), indices);
                var step = (nuint)Unsafe.Add(ref MemoryMarshal.GetReference(PatternSteps), offset);
                pattern.StoreUnsafe(ref destination);
                pattern.StoreUnsafe(ref destination, step);
                for (var position = step * 2; position < (nuint)length; position += step * 2)
                {
                    pattern.StoreUnsafe(ref destination, position);
                    pattern.StoreUnsafe(ref destination, position + step);
                }
            }
        }
    }

    /// <summary>Copies a match without writing after it (the end of the output).</summary>
    private static void CopyMatchExactly(Span<byte> output, int position, int offset, int matchLength)
    {
        var source = position - offset;
        if (offset >= matchLength)
        {
            output.Slice(source, matchLength).CopyTo(output[position..]);
            return;
        }

        // The match overlaps the bytes it produces: the bytes copied so far repeat the pattern, so each copy can take
        // twice as many bytes as the previous one
        var copied = 0;
        while (copied < matchLength)
        {
            var length = Math.Min(offset + copied, matchLength - copied);
            output.Slice(source, length).CopyTo(output.Slice(position + copied, length));
            copied += length;
        }
    }

    /// <summary>Decodes the literals section (section 3.1.1.3.1) into <see cref="_literals"/>.</summary>
    /// <returns>The length of the section.</returns>
    private int DecodeLiterals(ReadOnlySpan<byte> block, out int literalCount)
    {
        if (block.IsEmpty)
            throw Corrupt("a literals section is truncated.");

        var type = block[0] & 3;
        var sizeFormat = (block[0] >> 2) & 3;
        if (type is 0 or 1)
        {
            int headerLength;
            switch (sizeFormat)
            {
                case 0 or 2:
                    headerLength = 1;
                    literalCount = block[0] >> 3;
                    break;
                case 1:
                    if (block.Length < 2)
                        throw Corrupt("a literals section header is truncated.");

                    headerLength = 2;
                    literalCount = (block[0] >> 4) + (block[1] << 4);
                    break;
                default:
                    if (block.Length < 3)
                        throw Corrupt("a literals section header is truncated.");

                    headerLength = 3;
                    literalCount = (block[0] >> 4) + (block[1] << 4) + (block[2] << 12);
                    break;
            }

            if (literalCount > MaxBlockSize)
                throw Corrupt("a block has more literals than the maximum block size.");

            if (type == 0)
            {
                if (block.Length - headerLength < literalCount)
                    throw Corrupt("raw literals are truncated.");

                block.Slice(headerLength, literalCount).CopyTo(_literals);
                return headerLength + literalCount;
            }

            if (block.Length - headerLength < 1)
                throw Corrupt("RLE literals are truncated.");

            _literals.AsSpan(0, literalCount).Fill(block[headerLength]);
            return headerLength + 1;
        }

        // Compressed_Literals_Block and Treeless_Literals_Block
        int length;
        int compressedSize;
        var streamCount = sizeFormat == 0 ? 1 : 4;
        switch (sizeFormat)
        {
            case 0 or 1:
            {
                if (block.Length < 3)
                    throw Corrupt("a literals section header is truncated.");

                var header = block[0] | (block[1] << 8) | (block[2] << 16);
                literalCount = (header >> 4) & 0x3FF;
                compressedSize = (header >> 14) & 0x3FF;
                length = 3;
                break;
            }

            case 2:
            {
                if (block.Length < 4)
                    throw Corrupt("a literals section header is truncated.");

                var header = BinaryPrimitives.ReadUInt32LittleEndian(block);
                literalCount = (int)((header >> 4) & 0x3FFF);
                compressedSize = (int)((header >> 18) & 0x3FFF);
                length = 4;
                break;
            }

            default:
            {
                if (block.Length < 5)
                    throw Corrupt("a literals section header is truncated.");

                var header = BinaryPrimitives.ReadUInt32LittleEndian(block) | ((ulong)block[4] << 32);
                literalCount = (int)((header >> 4) & 0x3FFFF);
                compressedSize = (int)((header >> 22) & 0x3FFFF);
                length = 5;
                break;
            }
        }

        if (literalCount > MaxBlockSize)
            throw Corrupt("a block has more literals than the maximum block size.");

        if (block.Length - length < compressedSize)
            throw Corrupt("compressed literals are truncated.");

        var content = block.Slice(length, compressedSize);
        if (type == 2)
        {
            content = content[ReadHuffmanTable(content)..];
        }
        else if (_huffmanMaxBits < 0)
        {
            throw Corrupt("treeless literals have no Huffman table to repeat.");
        }

        var literals = _literals.AsSpan(0, literalCount);
        if (streamCount == 1)
        {
            DecodeHuffmanStream(content, literals);
        }
        else
        {
            // Section 3.1.1.3.1.6: Jump_Table
            if (content.Length < 6)
                throw Corrupt("the jump table of the literals is truncated.");

            var size1 = BinaryPrimitives.ReadUInt16LittleEndian(content);
            var size2 = BinaryPrimitives.ReadUInt16LittleEndian(content[2..]);
            var size3 = BinaryPrimitives.ReadUInt16LittleEndian(content[4..]);
            var streams = content[6..];
            if (size1 + size2 + size3 > streams.Length)
                throw Corrupt("the jump table of the literals gives streams larger than the literals.");

            var segment = (literalCount + 3) / 4;
            if (3 * segment > literalCount)
                throw Corrupt("the literals are too few for four streams.");

            DecodeFourHuffmanStreams(streams[..size1], streams.Slice(size1, size2), streams.Slice(size1 + size2, size3), streams[(size1 + size2 + size3)..], literals, segment);
        }

        return length + compressedSize;
    }

    /// <summary>
    /// Decodes the four Huffman-coded streams of the literals (section 3.1.1.3.1.6), each into its segment of
    /// <paramref name="literals"/>.
    /// </summary>
    private void DecodeFourHuffmanStreams(ReadOnlySpan<byte> stream1, ReadOnlySpan<byte> stream2, ReadOnlySpan<byte> stream3, ReadOnlySpan<byte> stream4, Span<byte> literals, int segment)
    {
        // The streams are independent: while each one has at least 57 bits left and the shortest segment (the last) 5
        // literals left, they are decoded together, so that the processor overlaps their decoding. The rest of each stream
        // is then decoded on its own, in their order, with the checks (the loop below cannot fail).
        var decoded = 0;
        if (TryGetBitCount(stream1, out var position1) && TryGetBitCount(stream2, out var position2) && TryGetBitCount(stream3, out var position3) && TryGetBitCount(stream4, out var position4))
        {
            var shift = 64 - _huffmanMaxBits;
            var lastLength = literals.Length - (3 * segment);
            var table = _huffmanTable;
            while (decoded <= lastLength - 5 && Math.Min(Math.Min(position1, position2), Math.Min(position3, position4)) >= 57)
            {
                unsafe
                {
                    ref var entries = ref MemoryMarshal.GetArrayDataReference(table);
                    ref var target = ref Unsafe.Add(ref MemoryMarshal.GetReference(literals), decoded);
                    position1 = DecodeFiveLiterals(ref MemoryMarshal.GetReference(stream1), position1, ref target, ref entries, shift);
                    position2 = DecodeFiveLiterals(ref MemoryMarshal.GetReference(stream2), position2, ref Unsafe.Add(ref target, segment), ref entries, shift);
                    position3 = DecodeFiveLiterals(ref MemoryMarshal.GetReference(stream3), position3, ref Unsafe.Add(ref target, 2 * segment), ref entries, shift);
                    position4 = DecodeFiveLiterals(ref MemoryMarshal.GetReference(stream4), position4, ref Unsafe.Add(ref target, 3 * segment), ref entries, shift);
                }

                decoded += 5;
            }

            DecodeHuffmanStream(stream1, literals[..segment], decoded, position1);
            DecodeHuffmanStream(stream2, literals.Slice(segment, segment), decoded, position2);
            DecodeHuffmanStream(stream3, literals.Slice(2 * segment, segment), decoded, position3);
            DecodeHuffmanStream(stream4, literals[(3 * segment)..], decoded, position4);
            return;
        }

        DecodeHuffmanStream(stream1, literals[..segment]);
        DecodeHuffmanStream(stream2, literals.Slice(segment, segment));
        DecodeHuffmanStream(stream3, literals.Slice(2 * segment, segment));
        DecodeHuffmanStream(stream4, literals[(3 * segment)..]);
    }

    /// <summary>Gets the number of bits of a backward bitstream (sections 4.1 and 4.2.2) below its final 1 bit.</summary>
    /// <returns><see langword="false"/> when the stream does not end with its final bit (<see cref="BackwardBitReader"/> throws).</returns>
    private static bool TryGetBitCount(ReadOnlySpan<byte> stream, out int bitCount)
    {
        if (stream.IsEmpty || stream[^1] == 0)
        {
            bitCount = 0;
            return false;
        }

        bitCount = (8 * (stream.Length - 1)) + BitOperations.Log2(stream[^1]);
        return true;
    }

    /// <summary>
    /// Decodes five literals of a Huffman-coded stream that has at least 57 bits left (below <paramref name="position"/>):
    /// they take at most 55 bits, in the 64-bit word read at a byte boundary that holds the 57 bits.
    /// </summary>
    /// <returns>The number of bits left.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int DecodeFiveLiterals(ref byte stream, int position, ref byte destination, ref ushort table, int shift)
    {
        unsafe
        {
            // The bits left at the top of the word. A shift of a ulong uses the low 6 bits of its count: the number of bits
            // of the table entry (at most 11, below its symbol byte)
            var wordIndex = (position - 57) >> 3;
            var bits = ReadUInt64LittleEndian(ref Unsafe.Add(ref stream, wordIndex)) << (7 - ((position - 57) & 7));
            var entry = Unsafe.Add(ref table, (nint)(bits >> shift));
            destination = (byte)(entry >> 8);
            bits <<= entry;
            position -= entry & 0xFF;
            entry = Unsafe.Add(ref table, (nint)(bits >> shift));
            Unsafe.Add(ref destination, 1) = (byte)(entry >> 8);
            bits <<= entry;
            position -= entry & 0xFF;
            entry = Unsafe.Add(ref table, (nint)(bits >> shift));
            Unsafe.Add(ref destination, 2) = (byte)(entry >> 8);
            bits <<= entry;
            position -= entry & 0xFF;
            entry = Unsafe.Add(ref table, (nint)(bits >> shift));
            Unsafe.Add(ref destination, 3) = (byte)(entry >> 8);
            bits <<= entry;
            position -= entry & 0xFF;
            entry = Unsafe.Add(ref table, (nint)(bits >> shift));
            Unsafe.Add(ref destination, 4) = (byte)(entry >> 8);
            return position - (entry & 0xFF);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong ReadUInt64LittleEndian(ref byte source)
    {
        unsafe
        {
            var value = Unsafe.ReadUnaligned<ulong>(ref source);
            return BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value);
        }
    }

    /// <summary>Reads a Huffman tree description (section 4.2.1) and builds the decoding table.</summary>
    /// <returns>The length of the description.</returns>
    private int ReadHuffmanTable(ReadOnlySpan<byte> content)
    {
        if (content.IsEmpty)
            throw Corrupt("a Huffman tree description is truncated.");

        var weights = _huffmanWeights.AsSpan();
        var headerByte = content[0];
        int weightCount;
        int length;
        if (headerByte >= 128)
        {
            // Direct representation: 4 bits per weight
            weightCount = headerByte - 127;
            length = 1 + ((weightCount + 1) / 2);
            if (content.Length < length)
                throw Corrupt("a Huffman tree description is truncated.");

            for (var i = 0; i < weightCount; i++)
            {
                var value = content[1 + (i / 2)];
                weights[i] = (byte)((i & 1) == 0 ? value >> 4 : value & 0xF);
            }
        }
        else
        {
            // Section 4.2.1.2: FSE compression of the weights, two interleaved states
            length = 1 + headerByte;
            if (content.Length < length || headerByte == 0)
                throw Corrupt("a Huffman tree description is truncated.");

            var data = content.Slice(1, headerByte);
            var tableLength = ReadFseTable(data, _weights, maxSymbol: 255, maxAccuracyLog: 6);
            var reader = new BackwardBitReader(data[tableLength..]);
            var state1 = (int)reader.ReadBits(_weights.AccuracyLog);
            var state2 = (int)reader.ReadBits(_weights.AccuracyLog);
            weightCount = 0;
            while (true)
            {
                if (weightCount > 253)
                    throw Corrupt("a Huffman tree description has too many weights.");

                weights[weightCount++] = _weights.Symbols[state1];
                state1 = _weights.Baselines[state1] + (int)reader.ReadBits(_weights.Bits[state1]);
                if (reader.IsOverflowed)
                {
                    weights[weightCount++] = _weights.Symbols[state2];
                    break;
                }

                weights[weightCount++] = _weights.Symbols[state2];
                state2 = _weights.Baselines[state2] + (int)reader.ReadBits(_weights.Bits[state2]);
                if (reader.IsOverflowed)
                {
                    weights[weightCount++] = _weights.Symbols[state1];
                    break;
                }
            }
        }

        if (weightCount > 255)
            throw Corrupt("a Huffman tree description has too many weights.");

        // The weight of the last symbol completes the sum of 2^(weight - 1) to a power of two
        var total = 0;
        for (var i = 0; i < weightCount; i++)
        {
            if (weights[i] > MaxHuffmanBits)
                throw Corrupt("a Huffman weight is larger than the maximum code length.");

            if (weights[i] > 0)
            {
                total += 1 << (weights[i] - 1);
            }
        }

        if (total == 0)
            throw Corrupt("a Huffman tree has no symbol.");

        var maxBits = BitOperations.Log2((uint)total) + 1;
        if (maxBits > MaxHuffmanBits)
            throw Corrupt("a Huffman tree is deeper than the maximum code length.");

        var rest = (1 << maxBits) - total;
        if (!BitOperations.IsPow2(rest))
            throw Corrupt("the Huffman weights do not complete to a power of two.");

        weights[weightCount] = (byte)(BitOperations.Log2((uint)rest) + 1);
        var symbolCount = weightCount + 1;

        // Section 4.2.1.3: from the lowest weight, each symbol in its order takes 2^(weight - 1) entries of the table
        var position = 0;
        for (var weight = 1; weight <= maxBits; weight++)
        {
            var entries = 1 << (weight - 1);
            var bits = maxBits + 1 - weight;
            for (var symbol = 0; symbol < symbolCount; symbol++)
            {
                if (weights[symbol] != weight)
                    continue;

                _huffmanTable.AsSpan(position, entries).Fill((ushort)((symbol << 8) | bits));
                position += entries;
            }
        }

        _huffmanMaxBits = maxBits;
        return length;
    }

    /// <summary>
    /// Decodes a Huffman-coded stream (section 4.2.2) that must produce exactly <paramref name="destination"/>, from its
    /// first literal, or from the literal <paramref name="start"/> with <paramref name="bitsLeft"/> bits left.
    /// </summary>
    private void DecodeHuffmanStream(ReadOnlySpan<byte> stream, Span<byte> destination, int start = 0, int bitsLeft = 0)
    {
        var reader = new BackwardBitReader(stream);
        if (start > 0)
        {
            reader.Position = bitsLeft;
        }

        var maxBits = _huffmanMaxBits;
        var table = _huffmanTable;

        // While at least 57 bits are left, five literals (at most 11 bits each) are read from one 64-bit word
        var i = start;
        var position = (int)reader.Position;
        if (i <= destination.Length - 5 && position >= 57)
        {
            var shift = 64 - maxBits;
            do
            {
                unsafe
                {
                    position = DecodeFiveLiterals(ref MemoryMarshal.GetReference(stream), position, ref Unsafe.Add(ref MemoryMarshal.GetReference(destination), i), ref MemoryMarshal.GetArrayDataReference(table), shift);
                }

                i += 5;
            }
            while (i <= destination.Length - 5 && position >= 57);
        }

        reader.Position = position;
        for (; i < destination.Length; i++)
        {
            var entry = table[(int)reader.PeekBits(maxBits)];
            destination[i] = (byte)(entry >> 8);
            reader.Skip(entry & 0xFF);
            if (reader.IsOverflowed)
                throw Corrupt("a Huffman-coded stream is truncated.");
        }

        if (!reader.IsEmpty)
            throw Corrupt("a Huffman-coded stream has bits left after its literals.");
    }

    /// <summary>
    /// Decodes the sequences section (section 3.1.1.3.2), and executes each sequence once decoded (section 3.1.1.4): its
    /// literals, then its match.
    /// </summary>
    /// <param name="section">The sequences section.</param>
    /// <param name="literalCount">The number of literals of the block, in <see cref="_literals"/>.</param>
    /// <param name="output">The output.</param>
    /// <param name="written">The position of the output, advanced past the sequences.</param>
    /// <param name="frameStart">The position of the content of the frame in the output.</param>
    /// <param name="window">The window size of the frame.</param>
    /// <param name="repeatedOffsets">The repeated offsets of the frame, updated.</param>
    /// <returns>The number of literals that the sequences copy.</returns>
    private int DecodeSequences(ReadOnlySpan<byte> section, int literalCount, Span<byte> output, ref int written, int frameStart, long window, Span<int> repeatedOffsets)
    {
        if (section.IsEmpty)
            throw Corrupt("a sequences section is truncated.");

        int count;
        int sectionPosition;
        var byte0 = section[0];
        if (byte0 == 0)
        {
            if (section.Length != 1)
                throw Corrupt("a block has data after a sequences section without sequences.");

            return 0;
        }

        if (byte0 < 128)
        {
            count = byte0;
            sectionPosition = 1;
        }
        else if (byte0 < 255)
        {
            if (section.Length < 2)
                throw Corrupt("a sequences section header is truncated.");

            count = ((byte0 - 128) << 8) + section[1];
            sectionPosition = 2;
        }
        else
        {
            if (section.Length < 3)
                throw Corrupt("a sequences section header is truncated.");

            count = section[1] + (section[2] << 8) + 0x7F00;
            sectionPosition = 3;
        }

        if (section.Length <= sectionPosition)
            throw Corrupt("a sequences section header is truncated.");

        if (count > MaxSequenceCount)
            throw Corrupt("a block has more sequences than its maximum size allows.");

        var modes = section[sectionPosition++];
        if ((modes & 3) != 0)
            throw Corrupt("the reserved bits of the symbol compression modes are set.");

        var literalsLengthsTable = SetUpTable(section[sectionPosition..], (modes >> 6) & 3, _literalsLengths, PredefinedLiteralsLengths, _describedLiteralsLengths, MaxLiteralsLengthSymbol, LiteralsLengthBaselines, LiteralsLengthBits, ref sectionPosition);
        var offsetsTable = SetUpTable(section[sectionPosition..], (modes >> 4) & 3, _offsets, PredefinedOffsets, _describedOffsets, MaxOffsetSymbol, [], [], ref sectionPosition);
        var matchLengthsTable = SetUpTable(section[sectionPosition..], (modes >> 2) & 3, _matchLengths, PredefinedMatchLengths, _describedMatchLengths, MaxMatchLengthSymbol, MatchLengthBaselines, MatchLengthBits, ref sectionPosition);
        _literalsLengths = literalsLengthsTable;
        _offsets = offsetsTable;
        _matchLengths = matchLengthsTable;

        // Section 3.1.1.3.2.1.2: Decoding Sequences. The offset codes are at most 31 (MaxOffsetSymbol): the tables of the
        // offsets do not have larger symbols. The states are below the sizes of their tables (section 4.1)
        var bitstream = section[sectionPosition..];
        var reader = new BackwardBitReader(bitstream);
        var literalsLengthState = (int)reader.ReadBits(literalsLengthsTable.AccuracyLog);
        var offsetState = (int)reader.ReadBits(offsetsTable.AccuracyLog);
        var matchLengthState = (int)reader.ReadBits(matchLengthsTable.AccuracyLog);
        var literalsLengthSymbols = literalsLengthsTable.SequenceSymbols;
        var offsetSymbols = offsetsTable.SequenceSymbols;
        var matchLengthSymbols = matchLengthsTable.SequenceSymbols;

        // Section 3.1.1.4: Sequence Execution. While the output has room for the literals and the match of a sequence and
        // WildcopyOverlength more bytes, they are copied by vectors that may write after the match (the next copies write
        // these bytes again) and read after the literals (the literals buffer has WildcopyOverlength more bytes).
        // The errors are those of decoding every sequence before executing them: once a sequence cannot be executed, the
        // next ones are only decoded, and the error of the execution is thrown if they decode.
        var position = written;
        var literalPosition = 0;
        var offset1 = repeatedOffsets[0];
        var offset2 = repeatedOffsets[1];
        var offset3 = repeatedOffsets[2];
        var prefixLength = _prefixLength;
        var executionError = ExecutionError.None;
        var bitPosition = (int)reader.Position;
        var i = 0;
        for (; i < count; i++)
        {
            if (Vector128.IsHardwareAccelerated && i < count - 1 && bitPosition >= MinFastSequenceBits)
            {
                var execution = new SequenceExecution
                {
                    Remaining = count - i,
                    BitPosition = bitPosition,
                    LiteralsLengthState = literalsLengthState,
                    OffsetState = offsetState,
                    MatchLengthState = matchLengthState,
                    Position = position - frameStart,
                    LiteralPosition = literalPosition,
                    Offset1 = offset1,
                    Offset2 = offset2,
                    Offset3 = offset3,
                };

                unsafe
                {
                    ExecuteSequences(
                        ref execution,
                        ref MemoryMarshal.GetReference(bitstream),
                        ref MemoryMarshal.GetArrayDataReference(literalsLengthSymbols),
                        ref MemoryMarshal.GetArrayDataReference(offsetSymbols),
                        ref MemoryMarshal.GetArrayDataReference(matchLengthSymbols),
                        ref Unsafe.Add(ref MemoryMarshal.GetReference(output), frameStart),
                        output.Length - frameStart - WildcopyOverlength,
                        ref MemoryMarshal.GetArrayDataReference(_literals),
                        literalCount,
                        (int)Math.Min(window, int.MaxValue));
                }

                i = count - execution.Remaining;
                bitPosition = execution.BitPosition;
                literalsLengthState = execution.LiteralsLengthState;
                offsetState = execution.OffsetState;
                matchLengthState = execution.MatchLengthState;
                position = execution.Position + frameStart;
                literalPosition = execution.LiteralPosition;
                offset1 = execution.Offset1;
                offset2 = execution.Offset2;
                offset3 = execution.Offset3;
            }

            reader.Position = bitPosition;
            var sequence = DecodeSequence(ref reader, literalsLengthSymbols[literalsLengthState], offsetSymbols[offsetState], matchLengthSymbols[matchLengthState], isLast: i == count - 1);
            var literalLength = sequence.LiteralsLength;
            var offsetValue = sequence.OffsetValue;
            var matchLength = sequence.MatchLength;
            literalsLengthState = sequence.LiteralsLengthState;
            offsetState = sequence.OffsetState;
            matchLengthState = sequence.MatchLengthState;
            bitPosition = (int)reader.Position;

            if (literalLength > literalCount - literalPosition)
            {
                executionError = ExecutionError.TooManyLiterals;
                break;
            }

            var hasRoom = Vector128.IsHardwareAccelerated && output.Length - position - WildcopyOverlength >= literalLength + matchLength;
            if (hasRoom)
            {
                unsafe
                {
                    CopyLiterals(ref Unsafe.Add(ref MemoryMarshal.GetReference(output), position), ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_literals), literalPosition), literalLength);
                }
            }
            else
            {
                if (literalLength > output.Length - position)
                {
                    executionError = ExecutionError.OutputOverflow;
                    break;
                }

                _literals.AsSpan(literalPosition, literalLength).CopyTo(output[position..]);
            }

            literalPosition += literalLength;
            position += literalLength;

            // Section 3.1.1.5: Repeat Offsets
            int offset;
            if (offsetValue > 3)
            {
                offset = offsetValue - 3;
                offset3 = offset2;
                offset2 = offset1;
                offset1 = offset;
            }
            else
            {
                switch (offsetValue - 1 + (literalLength == 0 ? 1 : 0))
                {
                    case 0:
                        offset = offset1;
                        break;
                    case 1:
                        offset = offset2;
                        offset2 = offset1;
                        offset1 = offset;
                        break;
                    case 2:
                        offset = offset3;
                        offset3 = offset2;
                        offset2 = offset1;
                        offset1 = offset;
                        break;
                    default:
                        offset = offset1 - 1;
                        offset3 = offset2;
                        offset2 = offset1;
                        offset1 = offset;
                        break;
                }
            }

            // A match may copy the bytes of a raw content dictionary, which precede the content of the frame (section 5)
            var frameContentLength = position - frameStart;
            if (offset <= 0 || offset > frameContentLength + prefixLength || (offset <= frameContentLength && offset > window))
            {
                executionError = ExecutionError.InvalidOffset;
                break;
            }

            if (hasRoom)
            {
                unsafe
                {
                    CopyMatch(ref Unsafe.Add(ref MemoryMarshal.GetReference(output), position), offset, matchLength);
                }
            }
            else
            {
                if (matchLength > output.Length - position)
                {
                    executionError = ExecutionError.OutputOverflow;
                    break;
                }

                CopyMatchExactly(output, position, offset, matchLength);
            }

            position += matchLength;
        }

        reader.Position = bitPosition;
        if (executionError != ExecutionError.None)
        {
            for (i++; i < count; i++)
            {
                var sequence = DecodeSequence(ref reader, literalsLengthSymbols[literalsLengthState], offsetSymbols[offsetState], matchLengthSymbols[matchLengthState], isLast: i == count - 1);
                literalsLengthState = sequence.LiteralsLengthState;
                offsetState = sequence.OffsetState;
                matchLengthState = sequence.MatchLengthState;
            }
        }

        if (!reader.IsEmpty)
            throw Corrupt("a sequences bitstream has bits left after its sequences.");

        if (executionError != ExecutionError.None)
        {
            throw executionError switch
            {
                ExecutionError.TooManyLiterals => Corrupt("a sequence copies more literals than the block has."),
                ExecutionError.InvalidOffset => Corrupt("a match copies bytes from before the start of the frame or the window."),
                _ => Overflow(),
            };
        }

        repeatedOffsets[0] = offset1;
        repeatedOffsets[1] = offset2;
        repeatedOffsets[2] = offset3;
        written = position;
        return literalPosition;
    }

    /// <summary>
    /// Decodes and executes the sequences that are not the last one while their bits are at least
    /// <see cref="MinFastSequenceBits"/> from the start of the bitstream and they can be executed by vectors (section
    /// 3.1.1.4): the output has room for their literals, their match and <see cref="WildcopyOverlength"/> more bytes, and
    /// their offset is in the content of the frame and in the window. This method makes no call, so that its values stay
    /// in registers. It stops before the first other sequence, which <see cref="DecodeSequences"/> decodes and executes.
    /// The output starts at the content of the frame, and the limit is its length less <see cref="WildcopyOverlength"/>.
    /// </summary>
    private static void ExecuteSequences(ref SequenceExecution execution, ref byte bitstream, ref SequenceSymbol literalsLengthTable, ref SequenceSymbol offsetTable, ref SequenceSymbol matchLengthTable, ref byte output, int outputLimit, ref byte literals, int literalCount, int window)
    {
        var remaining = execution.Remaining;
        var bitPosition = execution.BitPosition;
        var literalsLengthState = execution.LiteralsLengthState;
        var offsetState = execution.OffsetState;
        var matchLengthState = execution.MatchLengthState;
        var position = execution.Position;
        var literalPosition = execution.LiteralPosition;
        var offset1 = execution.Offset1;
        var offset2 = execution.Offset2;
        var offset3 = execution.Offset3;
        while (remaining > 1 && bitPosition >= MinFastSequenceBits)
        {
            // A sequence reads its bits from at most two 64-bit words, each read at a byte boundary so that it holds at
            // least 57 bits below the position: the offset (at most 31 bits) and the match length (at most 16 bits), then
            // the literals length (at most 16 bits) and the three states (at most 9 bits each)
            int literalLength;
            int offsetValue;
            int matchLength;
            int nextLiteralsLengthState;
            int nextOffsetState;
            int nextMatchLengthState;
            int nextBitPosition;
            unsafe
            {
                var offsetSymbol = Unsafe.Add(ref offsetTable, offsetState);
                var matchLengthSymbol = Unsafe.Add(ref matchLengthTable, matchLengthState);
                var literalsLengthSymbol = Unsafe.Add(ref literalsLengthTable, literalsLengthState);
                var wordIndex = (bitPosition - 57) >> 3;
                var word = ReadUInt64LittleEndian(ref Unsafe.Add(ref bitstream, wordIndex));
                var top = bitPosition - (wordIndex * 8);
                int bits = offsetSymbol.AdditionalBits;
                top -= bits;
                offsetValue = (int)(offsetSymbol.BaseValue + ExtractBits(word, top, bits));
                bits = matchLengthSymbol.AdditionalBits;
                top -= bits;
                matchLength = (int)(matchLengthSymbol.BaseValue + ExtractBits(word, top, bits));

                // The states take at most 26 bits (the largest accuracy logs): the second word is read only for the
                // sequences whose values take more than 31 bits
                if (offsetSymbol.AdditionalBits + matchLengthSymbol.AdditionalBits + literalsLengthSymbol.AdditionalBits > 57 - MaxStateBits)
                {
                    var position2 = (wordIndex * 8) + top;
                    wordIndex = (position2 - 57) >> 3;
                    word = ReadUInt64LittleEndian(ref Unsafe.Add(ref bitstream, wordIndex));
                    top = position2 - (wordIndex * 8);
                }

                bits = literalsLengthSymbol.AdditionalBits;
                top -= bits;
                literalLength = (int)(literalsLengthSymbol.BaseValue + ExtractBits(word, top, bits));
                if (offsetValue <= 0)
                    throw Corrupt("an offset is too large.");

                bits = literalsLengthSymbol.StateBits;
                top -= bits;
                nextLiteralsLengthState = literalsLengthSymbol.NextStateBaseline + (int)ExtractBits(word, top, bits);
                bits = matchLengthSymbol.StateBits;
                top -= bits;
                nextMatchLengthState = matchLengthSymbol.NextStateBaseline + (int)ExtractBits(word, top, bits);
                bits = offsetSymbol.StateBits;
                top -= bits;
                nextOffsetState = offsetSymbol.NextStateBaseline + (int)ExtractBits(word, top, bits);
                nextBitPosition = (wordIndex * 8) + top;
            }

            // Section 3.1.1.5: Repeat Offsets
            var repeat = offsetValue - 1 + (literalLength == 0 ? 1 : 0);
            var offset = offsetValue > 3 ? offsetValue - 3
                : repeat == 0 ? offset1
                : repeat == 1 ? offset2
                : repeat == 2 ? offset3
                : offset1 - 1;

            // The offset of a match that copies bytes of the content of the frame in the window: the others (a raw content
            // dictionary, invalid offsets) are left to DecodeSequences
            if (literalLength > literalCount - literalPosition
                || literalLength + matchLength > outputLimit - position
                || (uint)(offset - 1) >= (uint)Math.Min(position + literalLength, window))
            {
                break;
            }

            if (offsetValue > 3 || repeat != 0)
            {
                if (offsetValue > 3 || repeat != 1)
                {
                    offset3 = offset2;
                }

                offset2 = offset1;
                offset1 = offset;
            }

            literalsLengthState = nextLiteralsLengthState;
            offsetState = nextOffsetState;
            matchLengthState = nextMatchLengthState;
            bitPosition = nextBitPosition;
            unsafe
            {
                ref var destination = ref Unsafe.Add(ref output, position);
                CopyLiterals(ref destination, ref Unsafe.Add(ref literals, literalPosition), literalLength);
                CopyMatch(ref Unsafe.Add(ref destination, literalLength), offset, matchLength);
            }

            literalPosition += literalLength;
            position += literalLength + matchLength;
            remaining--;
        }

        execution.Remaining = remaining;
        execution.BitPosition = bitPosition;
        execution.LiteralsLengthState = literalsLengthState;
        execution.OffsetState = offsetState;
        execution.MatchLengthState = matchLengthState;
        execution.Position = position;
        execution.LiteralPosition = literalPosition;
        execution.Offset1 = offset1;
        execution.Offset2 = offset2;
        execution.Offset3 = offset3;
    }

    /// <summary>Returns the <paramref name="count"/> bits of <paramref name="word"/> from bit <paramref name="shift"/> (below 64).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ExtractBits(ulong word, int shift, int count)
    {
        if (Bmi2.X64.IsSupported)
            return (uint)Bmi2.X64.ZeroHighBits(word >> shift, (ulong)count);

        return (uint)((word >> shift) & ((1UL << count) - 1));
    }

    /// <summary>
    /// Decodes a sequence (section 3.1.1.3.2.1.2) with the checks of the end of its bitstream, and the next states unless
    /// it is the last one.
    /// </summary>
    private static DecodedSequence DecodeSequence(ref BackwardBitReader reader, SequenceSymbol literalsLengthSymbol, SequenceSymbol offsetSymbol, SequenceSymbol matchLengthSymbol, bool isLast)
    {
        var sequence = default(DecodedSequence);
        sequence.OffsetValue = (int)(offsetSymbol.BaseValue + (uint)reader.ReadBits(offsetSymbol.AdditionalBits));
        sequence.MatchLength = (int)(matchLengthSymbol.BaseValue + (uint)reader.ReadBits(matchLengthSymbol.AdditionalBits));
        sequence.LiteralsLength = (int)(literalsLengthSymbol.BaseValue + (uint)reader.ReadBits(literalsLengthSymbol.AdditionalBits));
        if (sequence.OffsetValue <= 0)
            throw Corrupt("an offset is too large.");

        if (!isLast)
        {
            sequence.LiteralsLengthState = literalsLengthSymbol.NextStateBaseline + (int)reader.ReadBits(literalsLengthSymbol.StateBits);
            sequence.MatchLengthState = matchLengthSymbol.NextStateBaseline + (int)reader.ReadBits(matchLengthSymbol.StateBits);
            sequence.OffsetState = offsetSymbol.NextStateBaseline + (int)reader.ReadBits(offsetSymbol.StateBits);
        }

        if (reader.IsOverflowed)
            throw Corrupt("a sequences bitstream is truncated.");

        return sequence;
    }

    /// <summary>
    /// Sets up the FSE table of one symbol type from its compression mode (section 3.1.1.3.2.1): the predefined table, or
    /// the described table, whose <see cref="FseTable.SequenceSymbols"/> are built from the baselines and the numbers of
    /// extra bits of its codes (none for the offsets), or the table of the previous block. The position of the data in its
    /// section is advanced past the table description.
    /// </summary>
    private FseTable SetUpTable(ReadOnlySpan<byte> data, int mode, FseTable? previous, FseTable predefined, FseTable described, int maxSymbol, ReadOnlySpan<int> codeBaselines, ReadOnlySpan<byte> codeBits, ref int position)
    {
        switch (mode)
        {
            case 0:
                return predefined;

            case 1:
                if (data.IsEmpty)
                    throw Corrupt("an RLE table description is truncated.");

                if (data[0] > maxSymbol)
                    throw Corrupt("an RLE symbol is too large.");

                described.SetRle(data[0]);
                described.BuildSequenceSymbols(codeBaselines, codeBits);
                position++;
                return described;

            case 2:
                position += ReadFseTable(data, described, maxSymbol, described.MaxAccuracyLog);
                described.BuildSequenceSymbols(codeBaselines, codeBits);
                return described;

            default:
                return previous ?? throw Corrupt("a table is repeated before it is defined.");
        }
    }

    /// <summary>Reads an FSE table description (section 4.1.1) and builds the decoding table.</summary>
    /// <returns>The number of bytes of the description.</returns>
    private int ReadFseTable(ReadOnlySpan<byte> data, FseTable table, int maxSymbol, int maxAccuracyLog)
    {
        var reader = new ForwardBitReader(data);
        var accuracyLog = (int)reader.ReadBits(4) + 5;
        if (accuracyLog > maxAccuracyLog)
            throw Corrupt("an FSE table has a larger accuracy log than allowed.");

        var remaining = (1 << accuracyLog) + 1;
        var symbol = 0;
        var distribution = _distribution.AsSpan();
        while (remaining > 1)
        {
            if (symbol > maxSymbol)
                throw Corrupt("an FSE table has too many symbols.");

            // Values from 0 to remaining: the small ones use one bit less
            var bits = BitOperations.Log2((uint)remaining) + 1;
            var threshold = (1 << bits) - 1 - remaining;
            var low = (int)reader.PeekBits(bits - 1);
            int value;
            if (low < threshold)
            {
                value = low;
                reader.Skip(bits - 1);
            }
            else
            {
                value = (int)reader.PeekBits(bits);
                if (value >= (1 << (bits - 1)))
                {
                    value -= threshold;
                }

                reader.Skip(bits);
            }

            var probability = value - 1;
            distribution[symbol++] = (short)probability;
            remaining -= probability < 0 ? 1 : probability;
            if (probability == 0)
            {
                // Repeat flags: more symbols of probability zero
                while (true)
                {
                    var repeat = (int)reader.ReadBits(2);
                    if (symbol + repeat > maxSymbol + 1)
                        throw Corrupt("an FSE table has too many symbols.");

                    distribution.Slice(symbol, repeat).Clear();
                    symbol += repeat;
                    if (repeat != 3)
                        break;
                }
            }

            if (reader.IsOverflowed)
                throw Corrupt("an FSE table description is truncated.");
        }

        if (remaining != 1)
            throw Corrupt("the probabilities of an FSE table do not sum to its size.");

        table.Build(distribution[..symbol], accuracyLog);
        return reader.BytesUsed;
    }

    /// <summary>The header of a frame (section 3.1.1.1).</summary>
    /// <param name="Length">The length of the header, without the magic number.</param>
    /// <param name="WindowSize">The size of the window.</param>
    /// <param name="ContentSize">The size of the content, or <see langword="null"/> when the header does not have it.</param>
    /// <param name="HasChecksum">Whether a checksum of 4 bytes follows the last block.</param>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct FrameHeader(int Length, ulong WindowSize, ulong? ContentSize, bool HasChecksum)
    {
        /// <summary>Gets the largest number of bytes that a block of the frame takes or produces (section 3.1.1.2.4).</summary>
        public int BlockMaximumSize => (int)Math.Min(WindowSize, MaxBlockSize);
    }

    /// <summary>The errors of the execution of a sequence (section 3.1.1.4), thrown once the next sequences decode.</summary>
    private enum ExecutionError
    {
        None,
        TooManyLiterals,
        OutputOverflow,
        InvalidOffset,
    }

    /// <summary>A sequence decoded by <see cref="DecodeSequence"/>, and the next states.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct DecodedSequence
    {
        public int LiteralsLength;
        public int OffsetValue;
        public int MatchLength;
        public int LiteralsLengthState;
        public int OffsetState;
        public int MatchLengthState;
    }

    /// <summary>The values of <see cref="DecodeSequences"/> that <see cref="ExecuteSequences"/> updates.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct SequenceExecution
    {
        /// <summary>The number of sequences left to decode.</summary>
        public int Remaining;

        /// <summary>The position in the bitstream of the sequences, in bits.</summary>
        public int BitPosition;

        public int LiteralsLengthState;

        public int OffsetState;

        public int MatchLengthState;

        /// <summary>The position in the content of the frame.</summary>
        public int Position;

        /// <summary>The position in the literals of the block.</summary>
        public int LiteralPosition;

        public int Offset1;

        public int Offset2;

        public int Offset3;
    }

    /// <summary>
    /// The decoding of a state of the table of a sequence field (section 3.1.1.3.2.1): the value of its code and the
    /// next state, in one 64-bit value, so that the decoding of a sequence keeps each entry in one register.
    /// </summary>
    private readonly struct SequenceSymbol(uint baseValue, int additionalBits, int stateBits, int nextStateBaseline)
    {
        private readonly ulong _value = baseValue | ((ulong)additionalBits << 32) | ((ulong)stateBits << 40) | ((ulong)nextStateBaseline << 48);

        /// <summary>The baseline of the literals length code or the match length code, or 2^code for an offset code.</summary>
        public uint BaseValue => (uint)_value;

        /// <summary>The number of extra bits of the value: those of the length code, or the offset code.</summary>
        public int AdditionalBits => (byte)(_value >> 32);

        /// <summary>The number of bits of the next state.</summary>
        public int StateBits => (byte)(_value >> 40);

        /// <summary>The baseline of the next state.</summary>
        public int NextStateBaseline => (int)(_value >> 48);
    }

    /// <summary>An FSE decoding table (section 4.1): the symbol, the number of bits and the baseline of each state.</summary>
    private sealed class FseTable
    {
        private readonly ushort[] _next = new ushort[256];

        public FseTable(int maxAccuracyLog, bool hasSequenceSymbols)
        {
            MaxAccuracyLog = maxAccuracyLog;
            Symbols = new byte[1 << maxAccuracyLog];
            Bits = new byte[1 << maxAccuracyLog];
            Baselines = new int[1 << maxAccuracyLog];
            SequenceSymbols = hasSequenceSymbols ? new SequenceSymbol[1 << maxAccuracyLog] : [];
        }

        public int MaxAccuracyLog { get; }

        public int AccuracyLog { get; private set; }

        public byte[] Symbols { get; }

        public byte[] Bits { get; }

        public int[] Baselines { get; }

        /// <summary>Creates the table of a predefined distribution of a sequence field (section 3.1.1.3.2.2).</summary>
        public static FseTable CreatePredefined(ReadOnlySpan<short> distribution, int accuracyLog, ReadOnlySpan<int> codeBaselines, ReadOnlySpan<byte> codeBits)
        {
            var table = new FseTable(accuracyLog, hasSequenceSymbols: true);
            table.Build(distribution, accuracyLog);
            table.BuildSequenceSymbols(codeBaselines, codeBits);
            return table;
        }

        /// <summary>Gets the entry of each state of a table of a sequence field.</summary>
        public SequenceSymbol[] SequenceSymbols { get; }

        /// <summary>Sets <see cref="SequenceSymbols"/> from the table, with the baselines and the numbers of extra bits of the length codes, or none for the offset codes.</summary>
        public void BuildSequenceSymbols(ReadOnlySpan<int> codeBaselines, ReadOnlySpan<byte> codeBits)
        {
            var size = 1 << AccuracyLog;
            var entries = SequenceSymbols.AsSpan(0, size);
            for (var state = 0; state < entries.Length; state++)
            {
                var symbol = Symbols[state];
                entries[state] = codeBaselines.IsEmpty
                    ? new SequenceSymbol(1u << symbol, symbol, Bits[state], Baselines[state])
                    : new SequenceSymbol((uint)codeBaselines[symbol], codeBits[symbol], Bits[state], Baselines[state]);
            }
        }

        public void SetRle(byte symbol)
        {
            AccuracyLog = 0;
            Symbols[0] = symbol;
            Bits[0] = 0;
            Baselines[0] = 0;
        }

        public void Build(ReadOnlySpan<short> distribution, int accuracyLog)
        {
            var size = 1 << accuracyLog;
            var high = size - 1;
            var symbols = Symbols.AsSpan(0, size);

            // "Less than 1" symbols take one cell each from the end of the table
            for (var s = 0; s < distribution.Length; s++)
            {
                if (distribution[s] == -1)
                {
                    symbols[high--] = (byte)s;
                    _next[s] = 1;
                }
                else
                {
                    _next[s] = (ushort)distribution[s];
                }
            }

            // The other symbols are spread over the remaining cells
            var step = (size >> 1) + (size >> 3) + 3;
            var mask = size - 1;
            var position = 0;
            for (var s = 0; s < distribution.Length; s++)
            {
                for (var i = 0; i < distribution[s]; i++)
                {
                    symbols[position] = (byte)s;
                    do
                    {
                        position = (position + step) & mask;
                    }
                    while (position > high);
                }
            }

            if (position != 0)
                throw Corrupt("an FSE distribution does not fill its table.");

            // The states of a symbol, in their natural order, give the next states from its count up
            for (var state = 0; state < size; state++)
            {
                var symbol = symbols[state];
                var next = _next[symbol]++;
                var bits = accuracyLog - BitOperations.Log2(next);
                Bits[state] = (byte)bits;
                Baselines[state] = (next << bits) - size;
            }

            AccuracyLog = accuracyLog;
        }
    }

    /// <summary>
    /// Reads a bitstream backward (sections 4.1 and 4.2.2): from the bit below the final 1 bit of its last byte down to
    /// its first bit, each value little-endian. Reading past the start gives zeros and marks the reader overflowed.
    /// </summary>
    private ref struct BackwardBitReader
    {
        private readonly ReadOnlySpan<byte> _data;
        private long _position;

        public BackwardBitReader(ReadOnlySpan<byte> data)
        {
            if (data.IsEmpty || data[^1] == 0)
                throw Corrupt("a bitstream does not end with its final bit.");

            _data = data;
            _position = (8L * (data.Length - 1)) + BitOperations.Log2(data[^1]);
        }

        public readonly bool IsOverflowed => _position < 0;

        public readonly bool IsEmpty => _position == 0;

        /// <summary>Gets or sets the number of bits left to read, negative once the reader has read past the start.</summary>
        public long Position
        {
            readonly get => _position;
            set => _position = value;
        }

        public ulong ReadBits(int count)
        {
            var value = PeekBits(count);
            _position -= count;
            return value;
        }

        public void Skip(int count) => _position -= count;

        /// <summary>Gets the next <paramref name="count"/> bits (at most 32), the first one as the most significant.</summary>
        public readonly ulong PeekBits(int count)
        {
            if (count == 0)
                return 0;

            var start = _position - count;
            if (start >= 0)
                return Extract(start, count);

            // Below the first bit of the stream: zeros
            if (_position <= 0)
                return 0;

            return Extract(0, (int)_position) << (int)-start;
        }

        private readonly ulong Extract(long bit, int count)
        {
            var index = (int)(bit >> 3);
            var shift = (int)(bit & 7);
            ulong word;
            if (_data.Length - index >= 8)
            {
                word = BinaryPrimitives.ReadUInt64LittleEndian(_data[index..]);
            }
            else
            {
                word = 0;
                for (var i = index; i < _data.Length; i++)
                {
                    word |= (ulong)_data[i] << (8 * (i - index));
                }
            }

            return (word >> shift) & ((1UL << count) - 1);
        }
    }

    /// <summary>Reads a bitstream forward, each value little-endian (section 4.1.1). Reading past the end gives zeros and marks the reader overflowed.</summary>
    private ref struct ForwardBitReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private long _position;

        public readonly bool IsOverflowed => _position > 8L * _data.Length;

        public readonly int BytesUsed => (int)((_position + 7) >> 3);

        public ulong ReadBits(int count)
        {
            var value = PeekBits(count);
            _position += count;
            return value;
        }

        public void Skip(int count) => _position += count;

        public readonly ulong PeekBits(int count)
        {
            if (count == 0)
                return 0;

            var index = (int)(_position >> 3);
            var shift = (int)(_position & 7);
            ulong word = 0;
            for (var i = 0; i < 8 && index + i < _data.Length; i++)
            {
                word |= (ulong)_data[index + i] << (8 * i);
            }

            return (word >> shift) & ((1UL << count) - 1);
        }
    }
}
