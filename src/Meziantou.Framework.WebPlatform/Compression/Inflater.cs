using System.Buffers.Binary;
using System.IO.Hashing;
using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Compression;

/// <summary>The header and the trailer around the DEFLATE data.</summary>
internal enum InflaterWrapper
{
    /// <summary>The raw DEFLATE data (RFC 1951).</summary>
    None,

    /// <summary>The zlib format (RFC 1950).</summary>
    ZLib,

    /// <summary>The gzip format (RFC 1952), with a single member.</summary>
    Gzip,
}

/// <summary>
/// An incremental DEFLATE decoder (RFC 1951) and its zlib (RFC 1950) and gzip (RFC 1952) wrappers, with the requirements
/// of the Compression Standard (https://compression.spec.whatwg.org/#supported-formats): the preset dictionaries of zlib
/// (FDICT), the incorrect checksums, a gzip header CRC (FHCRC) that does not match, and the input after the end of the
/// data (or of the first gzip member) are errors. The base class library cannot be used: its decoders read from a stream
/// and do not report where the compressed data ends.
/// </summary>
/// <remarks>
/// The input is retained until it is consumed. Each step (a header, a block header, a code and its extra bits...) is
/// decoded only when the input contains all of it: otherwise the bit position is restored and the step is decoded again
/// when the next chunk is received. The symbols are decoded with lookup tables from a 64-bit buffer, except at the end of
/// the input and at the end of a chunk of the output, where they are decoded one by one with the checks of each step.
/// </remarks>
internal sealed class Inflater : Decompressor
{
    private const int WindowSize = 32768;
    private const int MaxCodeLength = 15;

    // The maximum length of a match (https://www.rfc-editor.org/rfc/rfc1951#section-3.2.5)
    private const int MaxMatchLength = 258;

    // The input is decoded in slices of this size, so that the bytes that are retained do not depend on the size of the chunks
    private const int InputSliceSize = 65536;

    // https://www.rfc-editor.org/rfc/rfc1951#section-3.2.5
    private static readonly ushort[] LengthBase = [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];
    private static readonly byte[] LengthExtraBits = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];
    private static readonly ushort[] DistanceBase = [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577];
    private static readonly byte[] DistanceExtraBits = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];

    // https://www.rfc-editor.org/rfc/rfc1951#section-3.2.7: the order of the code lengths of the code length alphabet
    private static readonly byte[] CodeLengthOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    private static readonly Huffman FixedLiteralLengthCode = CreateFixedLiteralLengthCode();
    private static readonly Huffman FixedDistanceCode = CreateFixedDistanceCode();

    private readonly InflaterWrapper _wrapper;
    private State _state;

    // The input that is not consumed yet; _bitPosition is the position of the next bit in _input
    private byte[] _input = [];
    private int _inputLength;
    private long _bitPosition;

    // The output: the current chunk starts at _chunkStart and ends at _outputEnd. The bytes before _outputEnd are the sliding
    // window of the back-references: 32 KiB, or all the output when it is shorter. When a chunk starts, there is enough space
    // after it for a whole chunk, so the window is moved to the start of the buffer once for each 64 KiB of output at most.
    private readonly byte[] _output = new byte[WindowSize + (2 * OutputChunkSize)];
    private int _chunkStart;
    private int _outputEnd;
    private int _checksumStart;
    private OutputHandler? _onOutput;
    private long _totalOutput;

    private bool _finalBlock;
    private int _storedRemaining;

    // The codes of the current block, and the codes whose tables are reused by the dynamic blocks
    private Huffman? _literalLengthCode;
    private Huffman? _distanceCode;
    private Huffman? _dynamicLiteralLengthCode;
    private Huffman? _dynamicDistanceCode;
    private Huffman? _codeLengthCode;
    private readonly Adler32? _adler32;
    private readonly Crc32? _crc32;

    // The decoding of the gzip header: the next field, the flags, the remaining length of FEXTRA and the CRC of the header
    private GzipHeaderField _gzipField;
    private int _gzipFlags;
    private int _gzipExtraRemaining;
    private Crc32? _gzipHeaderCrc;

    public Inflater(InflaterWrapper wrapper)
    {
        _wrapper = wrapper;
        if (wrapper == InflaterWrapper.ZLib)
        {
            _adler32 = new Adler32();
        }
        else if (wrapper == InflaterWrapper.Gzip)
        {
            _crc32 = new Crc32();
        }
    }

    private enum State
    {
        Header,
        BlockHeader,
        StoredBlock,
        HuffmanBlock,
        Trailer,
        Ended,
    }

    private enum GzipHeaderField
    {
        Fixed,
        ExtraLength,
        Extra,
        Name,
        Comment,
        HeaderCrc,
    }

    public override bool IsEnded => _state == State.Ended;

    public override void Decompress(ReadOnlySpan<byte> input, OutputHandler onOutput)
    {
        HasTrailingInput = false;
        if (_state == State.Ended)
        {
            HasTrailingInput = !input.IsEmpty;
            return;
        }

        _onOutput = onOutput;
        StartChunk();
        do
        {
            RunningScript.InterruptCheck?.Invoke();
            var slice = input[..Math.Min(input.Length, InputSliceSize)];
            input = input[slice.Length..];
            AppendInput(slice);
            while (Step())
            {
            }

            if (_state == State.Ended)
            {
                // The rest of the last byte of the DEFLATE data is padding
                HasTrailingInput = !input.IsEmpty || _inputLength > (_bitPosition + 7) >> 3;
                _input = [];
                _inputLength = 0;
                _bitPosition = 0;
                break;
            }

            DiscardConsumedInput();
        }
        while (!input.IsEmpty);

        UpdateChecksum();
        if (_outputEnd > _chunkStart)
        {
            onOutput(_output.AsSpan(_chunkStart, _outputEnd - _chunkStart));
        }

        _onOutput = null;
    }

    public override void Dispose()
    {
    }

    /// <summary>Decodes the next step: returns false when more input is needed or the end of the data is reached.</summary>
    private bool Step()
    {
        switch (_state)
        {
            case State.Header:
                return ReadHeader();

            case State.BlockHeader:
                return ReadBlockHeader();

            case State.StoredBlock:
                return CopyStoredBlock();

            case State.HuffmanBlock:
                return DecodeHuffmanBlock();

            case State.Trailer:
                return ReadTrailer();

            default:
                return false;
        }
    }

    private bool ReadHeader()
    {
        switch (_wrapper)
        {
            case InflaterWrapper.ZLib:
                // https://www.rfc-editor.org/rfc/rfc1950#section-2.2
                if (AvailableBytes < 2)
                    return false;

                var cmf = _input[0];
                var flg = _input[1];
                if ((cmf & 0x0F) != 8)
                    throw new InvalidDataException("The compression method of the zlib data is not deflate");

                if ((cmf >> 4) > 7)
                    throw new InvalidDataException("The window size of the zlib data is invalid");

                if (((cmf << 8) | flg) % 31 != 0)
                    throw new InvalidDataException("The header check bits of the zlib data are invalid");

                if ((flg & 0x20) != 0)
                    throw new InvalidDataException("The zlib data requires a preset dictionary");

                _bitPosition = 16;
                break;

            case InflaterWrapper.Gzip:
                if (!ReadGzipHeader())
                    return false;

                break;
        }

        _state = State.BlockHeader;
        return true;
    }

    // https://www.rfc-editor.org/rfc/rfc1952#section-2.3
    // The header is decoded field by field: the bytes of the complete fields are consumed (and discarded with the rest of the
    // consumed input), so a long FEXTRA, FNAME or FCOMMENT field received in many chunks is neither retained nor scanned again.
    private bool ReadGzipHeader()
    {
        var offset = (int)(_bitPosition >> 3);
        var header = _input.AsSpan(offset, _inputLength - offset);
        while (true)
        {
            switch (_gzipField)
            {
                case GzipHeaderField.Fixed:
                    if ((header.Length >= 1 && header[0] != 0x1F) || (header.Length >= 2 && header[1] != 0x8B))
                        throw new InvalidDataException("The gzip data does not start with the gzip identification bytes");

                    if (header.Length >= 3 && header[2] != 8)
                        throw new InvalidDataException("The compression method of the gzip data is not deflate");

                    if (header.Length >= 4 && (header[3] & 0xE0) != 0)
                        throw new InvalidDataException("The reserved flags of the gzip header are set");

                    if (header.Length < 10)
                        return false;

                    _gzipFlags = header[3];
                    if ((_gzipFlags & 0x02) != 0)
                    {
                        _gzipHeaderCrc = new Crc32();
                    }

                    ConsumeGzipHeader(ref header, 10);
                    _gzipField = GzipHeaderField.ExtraLength;
                    break;

                // FEXTRA
                case GzipHeaderField.ExtraLength:
                    if ((_gzipFlags & 0x04) != 0)
                    {
                        if (header.Length < 2)
                            return false;

                        _gzipExtraRemaining = BinaryPrimitives.ReadUInt16LittleEndian(header);
                        ConsumeGzipHeader(ref header, 2);
                    }

                    _gzipField = GzipHeaderField.Extra;
                    break;

                case GzipHeaderField.Extra:
                    var extraLength = Math.Min(_gzipExtraRemaining, header.Length);
                    ConsumeGzipHeader(ref header, extraLength);
                    _gzipExtraRemaining -= extraLength;
                    if (_gzipExtraRemaining > 0)
                        return false;

                    _gzipField = GzipHeaderField.Name;
                    break;

                // FNAME and FCOMMENT: zero-terminated strings
                case GzipHeaderField.Name:
                case GzipHeaderField.Comment:
                    if ((_gzipFlags & (_gzipField == GzipHeaderField.Name ? 0x08 : 0x10)) != 0)
                    {
                        var end = header.IndexOf((byte)0);
                        if (end < 0)
                        {
                            ConsumeGzipHeader(ref header, header.Length);
                            return false;
                        }

                        ConsumeGzipHeader(ref header, end + 1);
                    }

                    _gzipField = _gzipField == GzipHeaderField.Name ? GzipHeaderField.Comment : GzipHeaderField.HeaderCrc;
                    break;

                // FHCRC: the two least significant bytes of the CRC-32 of the header
                default:
                    if (_gzipHeaderCrc is not null)
                    {
                        if (header.Length < 2)
                            return false;

                        if ((ushort)_gzipHeaderCrc.GetCurrentHashAsUInt32() != BinaryPrimitives.ReadUInt16LittleEndian(header))
                            throw new InvalidDataException("The CRC of the gzip header is incorrect");

                        _bitPosition += 16;
                    }

                    return true;
            }
        }
    }

    private void ConsumeGzipHeader(ref Span<byte> header, int length)
    {
        _gzipHeaderCrc?.Append(header[..length]);
        header = header[length..];
        _bitPosition += length * 8L;
    }

    // https://www.rfc-editor.org/rfc/rfc1951#section-3.2.3
    private bool ReadBlockHeader()
    {
        var start = _bitPosition;
        if (!TryReadBits(3, out var header))
            return false;

        _finalBlock = (header & 1) != 0;
        switch (header >> 1)
        {
            case 0:
                // https://www.rfc-editor.org/rfc/rfc1951#section-3.2.4
                AlignToByte();
                if (AvailableBytes < 4)
                {
                    _bitPosition = start;
                    return false;
                }

                var offset = (int)(_bitPosition >> 3);
                var length = BinaryPrimitives.ReadUInt16LittleEndian(_input.AsSpan(offset));
                var complement = BinaryPrimitives.ReadUInt16LittleEndian(_input.AsSpan(offset + 2));
                if (length != (ushort)~complement)
                    throw new InvalidDataException("The length of a stored block does not match its complement");

                _bitPosition += 32;
                _storedRemaining = length;
                _state = State.StoredBlock;
                return true;

            case 1:
                _literalLengthCode = FixedLiteralLengthCode;
                _distanceCode = FixedDistanceCode;
                _state = State.HuffmanBlock;
                return true;

            case 2:
                if (!ReadDynamicCodes())
                {
                    _bitPosition = start;
                    return false;
                }

                _state = State.HuffmanBlock;
                return true;

            default:
                throw new InvalidDataException("The block type of the DEFLATE data is invalid");
        }
    }

    // https://www.rfc-editor.org/rfc/rfc1951#section-3.2.7
    private bool ReadDynamicCodes()
    {
        if (!TryReadBits(5, out var hlit) || !TryReadBits(5, out var hdist) || !TryReadBits(4, out var hclen))
            return false;

        var literalLengthCount = hlit + 257;
        var distanceCount = hdist + 1;
        if (literalLengthCount > 286 || distanceCount > 30)
            throw new InvalidDataException("The DEFLATE data has too many length or distance codes");

        Span<byte> lengths = stackalloc byte[286 + 30];
        lengths.Clear();
        for (var i = 0; i < hclen + 4; i++)
        {
            if (!TryReadBits(3, out var length))
                return false;

            lengths[CodeLengthOrder[i]] = (byte)length;
        }

        var codeLengthCode = _codeLengthCode ??= new Huffman(symbolCount: 19, tableBits: 7, HuffmanKind.CodeLength);
        codeLengthCode.Build(lengths[..19]);
        var count = literalLengthCount + distanceCount;
        var index = 0;
        while (index < count)
        {
            if (!TryDecodeSymbol(codeLengthCode, out var symbol))
                return false;

            if (symbol < 16)
            {
                lengths[index++] = (byte)symbol;
                continue;
            }

            byte repeatedLength = 0;
            int repeat;
            if (symbol == 16)
            {
                if (index == 0)
                    throw new InvalidDataException("The DEFLATE data repeats a code length with no previous length");

                repeatedLength = lengths[index - 1];
                if (!TryReadBits(2, out repeat))
                    return false;

                repeat += 3;
            }
            else if (symbol == 17)
            {
                if (!TryReadBits(3, out repeat))
                    return false;

                repeat += 3;
            }
            else
            {
                if (!TryReadBits(7, out repeat))
                    return false;

                repeat += 11;
            }

            if (index + repeat > count)
                throw new InvalidDataException("The DEFLATE data has too many code lengths");

            lengths.Slice(index, repeat).Fill(repeatedLength);
            index += repeat;
        }

        if (lengths[256] == 0)
            throw new InvalidDataException("The DEFLATE data has no end-of-block code");

        _dynamicLiteralLengthCode ??= new Huffman(symbolCount: 288, Huffman.LiteralLengthTableBits, HuffmanKind.LiteralLength);
        _dynamicLiteralLengthCode.Build(lengths[..literalLengthCount]);
        _dynamicDistanceCode ??= new Huffman(symbolCount: 30, Huffman.DistanceTableBits, HuffmanKind.Distance);
        _dynamicDistanceCode.Build(lengths.Slice(literalLengthCount, distanceCount));
        _literalLengthCode = _dynamicLiteralLengthCode;
        _distanceCode = _dynamicDistanceCode;
        return true;
    }

    private bool CopyStoredBlock()
    {
        if (_storedRemaining == 0)
        {
            _state = _finalBlock ? State.Trailer : State.BlockHeader;
            return true;
        }

        var count = Math.Min(_storedRemaining, AvailableBytes);
        if (count == 0)
            return false;

        EnsureChunkHasSpace();
        count = Math.Min(count, ChunkEnd - _outputEnd);
        _input.AsSpan((int)(_bitPosition >> 3), count).CopyTo(_output.AsSpan(_outputEnd));
        _outputEnd += count;
        _totalOutput += count;
        _bitPosition += count * 8L;
        _storedRemaining -= count;
        return true;
    }

    // https://www.rfc-editor.org/rfc/rfc1951#section-3.2.5
    private bool DecodeHuffmanBlock()
    {
        var literalLengthCode = _literalLengthCode!;
        var distanceCode = _distanceCode!;
        while (true)
        {
            if (DecodeSymbols(literalLengthCode, distanceCode))
            {
                _state = _finalBlock ? State.Trailer : State.BlockHeader;
                return true;
            }

            var start = _bitPosition;
            if (!TryDecodeSymbol(literalLengthCode, out var symbol))
                return false;

            if (symbol < 256)
            {
                WriteByte((byte)symbol);
                continue;
            }

            if (symbol == 256)
            {
                _state = _finalBlock ? State.Trailer : State.BlockHeader;
                return true;
            }

            symbol -= 257;
            if (symbol >= LengthBase.Length)
                throw new InvalidDataException("The DEFLATE data has an invalid length code");

            if (!TryReadBits(LengthExtraBits[symbol], out var extra) || !TryDecodeSymbol(distanceCode, out var distanceSymbol))
            {
                _bitPosition = start;
                return false;
            }

            var length = LengthBase[symbol] + extra;
            if (distanceSymbol >= DistanceBase.Length)
                throw new InvalidDataException("The DEFLATE data has an invalid distance code");

            if (!TryReadBits(DistanceExtraBits[distanceSymbol], out extra))
            {
                _bitPosition = start;
                return false;
            }

            var distance = DistanceBase[distanceSymbol] + extra;
            if (distance > _outputEnd)
                throw new InvalidDataException("The DEFLATE data refers to a distance too far back");

            while (length > 0)
            {
                EnsureChunkHasSpace();
                var count = Math.Min(length, ChunkEnd - _outputEnd);
                CopyMatch(_output, _outputEnd, distance, count);
                _outputEnd += count;
                _totalOutput += count;
                length -= count;
            }
        }
    }

    /// <summary>
    /// Decodes the symbols while the input has the bits of the longest match and the chunk of the output has space for it.
    /// Returns true after the end of the block.
    /// </summary>
    private bool DecodeSymbols(Huffman literalLengthCode, Huffman distanceCode)
    {
        // Each iteration reads at most 16 bytes of the input, and writes at most five literals and a match
        const int MaxInputSize = 16;
        const int MaxOutputSize = 5 + MaxMatchLength;

        var input = _input.AsSpan(0, _inputLength);
        var output = _output;
        var outputEnd = _outputEnd;
        var outputLimit = ChunkEnd - MaxOutputSize;
        var inputLimit = _inputLength - MaxInputSize;
        var position = (int)(_bitPosition >> 3);
        if (position > inputLimit || outputEnd > outputLimit)
            return false;

        var literalLengthTable = literalLengthCode.Table;
        var distanceTable = distanceCode.Table;

        // The next bits of the input: at least bitCount bits are valid. A refill adds whole bytes: there are 56 bits or more after it.
        var bits = BinaryPrimitives.ReadUInt64LittleEndian(input[position..]);
        var bitCount = 56;
        position += 7;
        var skipped = (int)(_bitPosition & 7);
        bits >>= skipped;
        bitCount -= skipped;

        var isEndOfBlock = false;
        while (position <= inputLimit && outputEnd <= outputLimit)
        {
            Refill(input, ref position, ref bits, ref bitCount);
            var entry = literalLengthTable[(int)bits & (literalLengthTable.Length - 1)];
            if ((entry & Huffman.LiteralFlag) != 0)
            {
                // The 56 bits of a refill have at least 5 codes of the table. The low 6 bits of the entry of a literal, which are the
                // count of the shift, are the length of its code: the low byte of the sum of the entries is the number of bits.
                var used = 0;
                var count = 1;
                output[outputEnd] = (byte)(entry >> 16);
                bits >>= (int)entry;
                used += (int)entry;
                entry = literalLengthTable[(int)bits & (literalLengthTable.Length - 1)];
                if ((entry & Huffman.LiteralFlag) != 0)
                {
                    count = 2;
                    output[outputEnd + 1] = (byte)(entry >> 16);
                    bits >>= (int)entry;
                    used += (int)entry;
                    entry = literalLengthTable[(int)bits & (literalLengthTable.Length - 1)];
                    if ((entry & Huffman.LiteralFlag) != 0)
                    {
                        count = 3;
                        output[outputEnd + 2] = (byte)(entry >> 16);
                        bits >>= (int)entry;
                        used += (int)entry;
                        entry = literalLengthTable[(int)bits & (literalLengthTable.Length - 1)];
                        if ((entry & Huffman.LiteralFlag) != 0)
                        {
                            count = 4;
                            output[outputEnd + 3] = (byte)(entry >> 16);
                            bits >>= (int)entry;
                            used += (int)entry;
                            entry = literalLengthTable[(int)bits & (literalLengthTable.Length - 1)];
                            if ((entry & Huffman.LiteralFlag) != 0)
                            {
                                count = 5;
                                output[outputEnd + 4] = (byte)(entry >> 16);
                                bits >>= (int)entry;
                                used += (int)entry;
                                entry = literalLengthTable[(int)bits & (literalLengthTable.Length - 1)];
                            }
                        }
                    }
                }

                outputEnd += count;
                bitCount -= used & 0xFF;
                if ((entry & Huffman.LiteralFlag) != 0)
                    continue;

                // A match has at most 48 bits
                if (bitCount < 48)
                {
                    if (position > inputLimit)
                        break;

                    Refill(input, ref position, ref bits, ref bitCount);
                    entry = literalLengthTable[(int)bits & (literalLengthTable.Length - 1)];
                    if ((entry & Huffman.LiteralFlag) != 0)
                        continue;
                }
            }

            if (entry == 0)
            {
                entry = literalLengthCode.DecodeLongCode(bits);
                if ((entry & Huffman.LiteralFlag) != 0)
                {
                    output[outputEnd++] = (byte)(entry >> 16);
                    bits >>= (int)entry & 15;
                    bitCount -= (int)entry & 15;
                    continue;
                }
            }

            bits >>= (int)entry & 15;
            bitCount -= (int)entry & 15;
            if ((entry & Huffman.EndOfBlockFlag) != 0)
            {
                isEndOfBlock = true;
                break;
            }

            if ((entry & Huffman.InvalidFlag) != 0)
                throw new InvalidDataException("The DEFLATE data has an invalid length code");

            var extraBits = (int)(entry >> 4) & 15;
            var length = (int)(entry >> 16) + ((int)bits & ((1 << extraBits) - 1));
            bits >>= extraBits;
            bitCount -= extraBits;

            entry = distanceTable[(int)bits & (distanceTable.Length - 1)];
            if (entry == 0)
            {
                entry = distanceCode.DecodeLongCode(bits);
            }

            bits >>= (int)entry & 15;
            extraBits = (int)(entry >> 4) & 15;
            var distance = (int)(entry >> 16) + ((int)bits & ((1 << extraBits) - 1));
            bits >>= extraBits;
            bitCount -= ((int)entry & 15) + extraBits;

            // The bytes before outputEnd are the window, or all the output
            if (distance > outputEnd)
                throw new InvalidDataException("The DEFLATE data refers to a distance too far back");

            CopyMatch(output, outputEnd, distance, length);
            outputEnd += length;
        }

        _totalOutput += outputEnd - _outputEnd;
        _outputEnd = outputEnd;
        _bitPosition = (position * 8L) - bitCount;
        return isEndOfBlock;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Refill(ReadOnlySpan<byte> input, ref int position, ref ulong bits, ref int bitCount)
    {
        // The bits above bitCount are already the ones of the byte at the position, so they can be added again
        bits |= BinaryPrimitives.ReadUInt64LittleEndian(input[position..]) << bitCount;
        position += (63 - bitCount) >> 3;
        bitCount |= 56;
    }

    /// <summary>Copies a match of the window to the end of the output: the bytes that the match itself adds are repeated.</summary>
    private static void CopyMatch(byte[] output, int outputEnd, int distance, int length)
    {
        var destination = output.AsSpan(outputEnd, length);
        if (distance >= length)
        {
            output.AsSpan(outputEnd - distance, length).CopyTo(destination);
        }
        else if (distance == 1)
        {
            destination.Fill(output[outputEnd - 1]);
        }
        else
        {
            // The copied length doubles at each iteration, as the source starts at the same position
            var source = output.AsSpan(outputEnd - distance);
            var copied = 0;
            while (copied < length)
            {
                var count = Math.Min(distance + copied, length - copied);
                source[..count].CopyTo(destination[copied..]);
                copied += count;
            }
        }
    }

    private bool ReadTrailer()
    {
        AlignToByte();
        var offset = (int)(_bitPosition >> 3);
        switch (_wrapper)
        {
            case InflaterWrapper.ZLib:
                // https://www.rfc-editor.org/rfc/rfc1950#section-2.2: ADLER32, most significant byte first
                if (AvailableBytes < 4)
                    return false;

                UpdateChecksum();
                if (BinaryPrimitives.ReadUInt32BigEndian(_input.AsSpan(offset)) != _adler32!.GetCurrentHashAsUInt32())
                    throw new InvalidDataException("The ADLER-32 checksum of the zlib data is incorrect");

                _bitPosition += 32;
                break;

            case InflaterWrapper.Gzip:
                // https://www.rfc-editor.org/rfc/rfc1952#section-2.3.1: CRC32 and ISIZE (the size modulo 2^32)
                if (AvailableBytes < 8)
                    return false;

                UpdateChecksum();
                if (BinaryPrimitives.ReadUInt32LittleEndian(_input.AsSpan(offset)) != _crc32!.GetCurrentHashAsUInt32())
                    throw new InvalidDataException("The CRC-32 of the gzip data is incorrect");

                if (BinaryPrimitives.ReadUInt32LittleEndian(_input.AsSpan(offset + 4)) != (uint)_totalOutput)
                    throw new InvalidDataException("The size of the gzip data is incorrect");

                _bitPosition += 64;
                break;
        }

        _state = State.Ended;
        return false;
    }

    private int AvailableBytes => _inputLength - (int)((_bitPosition + 7) >> 3);

    private void AlignToByte() => _bitPosition = (_bitPosition + 7) & ~7L;

    private bool TryReadBits(int count, out int value)
    {
        value = 0;
        if (_bitPosition + count > (long)_inputLength << 3)
            return false;

        for (var i = 0; i < count; i++)
        {
            var position = _bitPosition + i;
            value |= ((_input[(int)(position >> 3)] >> (int)(position & 7)) & 1) << i;
        }

        _bitPosition += count;
        return true;
    }

    /// <summary>Decodes a symbol of a canonical Huffman code, reading its bits one by one (the first bit is the most significant bit of the code).</summary>
    private bool TryDecodeSymbol(Huffman huffman, out int symbol)
    {
        var limit = (long)_inputLength << 3;
        var position = _bitPosition;
        var code = 0;
        var first = 0;
        var index = 0;
        for (var length = 1; length <= MaxCodeLength; length++)
        {
            if (position >= limit)
            {
                symbol = 0;
                return false;
            }

            code |= (_input[(int)(position >> 3)] >> (int)(position & 7)) & 1;
            position++;
            var count = huffman.Counts[length];
            if (code - first < count)
            {
                symbol = huffman.Symbols[index + code - first];
                _bitPosition = position;
                return true;
            }

            index += count;
            first = (first + count) << 1;
            code <<= 1;
        }

        throw new InvalidDataException("The DEFLATE data has an invalid code");
    }

    private int ChunkEnd => _chunkStart + OutputChunkSize;

    private void WriteByte(byte value)
    {
        EnsureChunkHasSpace();
        _output[_outputEnd++] = value;
        _totalOutput++;
    }

    /// <summary>Gives the chunk of the output when it is full, and starts the next one.</summary>
    private void EnsureChunkHasSpace()
    {
        if (_outputEnd < ChunkEnd)
            return;

        UpdateChecksum();
        _onOutput!(_output.AsSpan(_chunkStart, OutputChunkSize));
        StartChunk();
    }

    private void StartChunk()
    {
        if (_outputEnd + OutputChunkSize > _output.Length)
        {
            _output.AsSpan(_outputEnd - WindowSize, WindowSize).CopyTo(_output);
            _outputEnd = WindowSize;
        }

        _chunkStart = _outputEnd;
        _checksumStart = _outputEnd;
    }

    private void UpdateChecksum()
    {
        var output = _output.AsSpan(_checksumStart, _outputEnd - _checksumStart);
        _checksumStart = _outputEnd;
        _adler32?.Append(output);
        _crc32?.Append(output);
    }

    private void AppendInput(ReadOnlySpan<byte> input)
    {
        if (_inputLength + input.Length > _input.Length)
        {
            Array.Resize(ref _input, Math.Max(_inputLength + input.Length, _input.Length * 2));
        }

        input.CopyTo(_input.AsSpan(_inputLength));
        _inputLength += input.Length;
    }

    private void DiscardConsumedInput()
    {
        var consumed = (int)(_bitPosition >> 3);
        if (consumed == 0)
            return;

        _input.AsSpan(consumed, _inputLength - consumed).CopyTo(_input);
        _inputLength -= consumed;
        _bitPosition -= consumed * 8L;
    }

    private static Huffman CreateFixedLiteralLengthCode()
    {
        // https://www.rfc-editor.org/rfc/rfc1951#section-3.2.6
        Span<byte> lengths = stackalloc byte[288];
        lengths[..144].Fill(8);
        lengths[144..256].Fill(9);
        lengths[256..280].Fill(7);
        lengths[280..].Fill(8);
        var code = new Huffman(symbolCount: 288, Huffman.LiteralLengthTableBits, HuffmanKind.LiteralLength);
        code.Build(lengths);
        return code;
    }

    private static Huffman CreateFixedDistanceCode()
    {
        // The codes 30 and 31 are not used
        Span<byte> lengths = stackalloc byte[30];
        lengths.Fill(5);
        var code = new Huffman(symbolCount: 30, Huffman.DistanceTableBits, HuffmanKind.FixedDistance);
        code.Build(lengths);
        return code;
    }

    private enum HuffmanKind
    {
        CodeLength,
        LiteralLength,
        Distance,
        FixedDistance,
    }

    /// <summary>
    /// A canonical Huffman code: the number of codes of each length and the symbols ordered by code, and a lookup table indexed by
    /// the next bits of the input. An entry of the table has the length of the code (bits 0 to 3), the number of extra bits
    /// (bits 4 to 7), the flags, and from the bit 16 the literal or the base of the length or of the distance. An entry is 0
    /// when the code is longer than the bits of the table, or is not a code.
    /// </summary>
    private sealed class Huffman(int symbolCount, int tableBits, HuffmanKind kind)
    {
        public const int LiteralLengthTableBits = 10;
        public const int DistanceTableBits = 9;
        public const uint LiteralFlag = 1 << 8;
        public const uint EndOfBlockFlag = 1 << 9;
        public const uint InvalidFlag = 1 << 10;

        private readonly short[] _counts = new short[MaxCodeLength + 1];
        private readonly short[] _symbols = new short[symbolCount];

        public short[] Counts => _counts;

        public short[] Symbols => _symbols;

        public uint[] Table { get; } = new uint[1 << tableBits];

        /// <summary>
        /// Sets the lengths of the codes of the symbols. In a dynamic block, an over-subscribed code is an error, and so is an
        /// incomplete code, except a single code of one bit and a code without any symbol (whose use is an error), as in zlib.
        /// </summary>
        public void Build(ReadOnlySpan<byte> lengths)
        {
            Array.Clear(_counts);
            foreach (var length in lengths)
            {
                _counts[length]++;
            }

            // The number of unused codes: negative when the code is over-subscribed, positive when it is incomplete
            var left = 1;
            var maxLength = 0;
            for (var length = 1; length <= MaxCodeLength; length++)
            {
                left = (left << 1) - _counts[length];
                if (left < 0)
                    throw new InvalidDataException("The DEFLATE data has an over-subscribed Huffman code");

                if (_counts[length] != 0)
                {
                    maxLength = length;
                }
            }

            if (left > 0 && maxLength != 0 && kind != HuffmanKind.FixedDistance && (kind == HuffmanKind.CodeLength || maxLength != 1))
                throw new InvalidDataException("The DEFLATE data has an incomplete Huffman code");

            // The index of the next symbol, and the next code, of each length
            Span<short> offsets = stackalloc short[MaxCodeLength + 2];
            Span<int> codes = stackalloc int[MaxCodeLength + 2];
            offsets.Clear();
            codes.Clear();
            for (var length = 1; length <= MaxCodeLength; length++)
            {
                offsets[length + 1] = (short)(offsets[length] + _counts[length]);
                codes[length + 1] = (codes[length] + _counts[length]) << 1;
            }

            var table = Table;
            Array.Clear(table);
            for (var symbol = 0; symbol < lengths.Length; symbol++)
            {
                var length = lengths[symbol];
                if (length == 0)
                    continue;

                _symbols[offsets[length]++] = (short)symbol;
                var code = codes[length]++;
                if (length > tableBits)
                    continue;

                // The first bit of the input is the most significant bit of the code
                var entry = CreateEntry(symbol, length);
                for (var index = ReverseBits(code, length); index < table.Length; index += 1 << length)
                {
                    table[index] = entry;
                }
            }
        }

        /// <summary>Decodes a code that has no entry in the table, from the next bits of the input (at least <see cref="MaxCodeLength"/>), and returns its entry.</summary>
        public uint DecodeLongCode(ulong bits)
        {
            var code = 0;
            var first = 0;
            var index = 0;
            for (var length = 1; length <= MaxCodeLength; length++)
            {
                code |= (int)bits & 1;
                bits >>= 1;
                var count = _counts[length];
                if (code - first < count)
                    return CreateEntry(_symbols[index + code - first], length);

                index += count;
                first = (first + count) << 1;
                code <<= 1;
            }

            throw new InvalidDataException("The DEFLATE data has an invalid code");
        }

        private uint CreateEntry(int symbol, int length)
        {
            var entry = (uint)length;
            if (kind is HuffmanKind.Distance or HuffmanKind.FixedDistance)
                return entry | ((uint)DistanceExtraBits[symbol] << 4) | ((uint)DistanceBase[symbol] << 16);

            if (kind == HuffmanKind.CodeLength || symbol < 256)
                return entry | LiteralFlag | ((uint)symbol << 16);

            if (symbol == 256)
                return entry | EndOfBlockFlag;

            symbol -= 257;
            return symbol < LengthBase.Length
                ? entry | ((uint)LengthExtraBits[symbol] << 4) | ((uint)LengthBase[symbol] << 16)
                : entry | InvalidFlag;
        }

        private static int ReverseBits(int code, int length)
        {
            var result = 0;
            for (var i = 0; i < length; i++)
            {
                result = (result << 1) | (code & 1);
                code >>= 1;
            }

            return result;
        }
    }
}
