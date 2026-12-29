using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.Intrinsics;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Deflate64;

/// <summary>
/// Decodes raw Deflate data (RFC 1951) or Deflate64 data (the "enhanced deflating" method 9 of zip): a window of 64 KiB,
/// the length code 285 that is followed by 16 extra bits (lengths 3 to 65538), and the distance codes 30 and 31.
/// </summary>
/// <remarks>
/// The decoder stops at the end of the final block. It reads its input in chunks: <see cref="GetUnconsumedInput"/> returns
/// the bytes it read after the end of the data, from the next byte boundary, so that a reader can find what follows them
/// (such as the data descriptor of a zip entry) in a stream that cannot seek.
/// </remarks>
internal class Deflate64DecoderStream : ResumableDecoderStream
{
    private const int InputBufferSize = 16 * 1024;
    private const int MaxLiteralLengthCodes = 288;
    private const int MaxDistanceCodes = 32;
    private const int CodeLengthCodes = 19;

    // The matches are copied 16 bytes at a time: a copy writes at most this number of bytes after its end
    private const int CopyMargin = 32;

    // An iteration of the fast loop adds 3 times at most 7 bytes to the bit buffer (4 times for the longest lengths of
    // Deflate64), and reads 8 bytes each time
    private const int FastInputLength = 32;
    private const int FastLiterals = 3;

    // https://www.rfc-editor.org/rfc/rfc1951#section-3.2.5
    private static readonly uint[] DeflateLiteralLengthEntries = CreateLiteralLengthEntries(deflate64: false);
    private static readonly uint[] Deflate64LiteralLengthEntries = CreateLiteralLengthEntries(deflate64: true);
    private static readonly uint[] DeflateDistanceEntries = CreateDistanceEntries(validCodes: 30);
    private static readonly uint[] Deflate64DistanceEntries = CreateDistanceEntries(validCodes: 32);
    private static readonly uint[] CodeLengthEntries = [.. Enumerable.Range(0, CodeLengthCodes).Select(static symbol => DeflateDecodeTable.CreateEntry(symbol))];
    private static readonly byte[] CodeLengthOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    private readonly bool _deflate64;
    private readonly int _windowSize;
    private readonly int _distanceCodeCount;

    // The output: the last window of the output, then the bytes that are not returned yet, from _start to _end. When it is
    // full, the last window moves to the start of the buffer. The buffer has at least CopyMargin more bytes than _limit.
    private byte[] _output;
    private readonly int _limit;
    private int _start;
    private int _end;

    // The bits not consumed yet are the _bitCount lowest bits of _bits. The bits above them can be the ones of the next bytes.
    private ulong _bits;
    private int _bitCount;

    private readonly DeflateDecodeTable _literalLengthCode = new(MaxLiteralLengthCodes, mainBits: 11);
    private readonly DeflateDecodeTable _distanceCode = new(MaxDistanceCodes, mainBits: 9);
    private readonly DeflateDecodeTable _codeLengthCode = new(CodeLengthCodes, mainBits: 7);
    private readonly byte[] _lengths = new byte[MaxLiteralLengthCodes + MaxDistanceCodes];

    private State _state;
    private bool _finalBlock;
    private int _storedRemaining;

    // The match in progress: its distance is 0 until it is decoded
    private int _matchLength;
    private int _matchDistance;
    private ExceptionDispatchInfo? _error;

    public Deflate64DecoderStream(Stream input, bool deflate64, bool leaveOpen)
        : base(input, InputBufferSize, leaveOpen)
    {
        _deflate64 = deflate64;
        _windowSize = deflate64 ? 65536 : 32768;
        _distanceCodeCount = deflate64 ? 32 : 30;
        _limit = 2 * _windowSize;
        _output = ArrayPool<byte>.Shared.Rent(_limit + CopyMargin);
    }

    private enum State
    {
        BlockHeader,
        StoredBlock,
        HuffmanBlock,
        Completed,
    }

    /// <summary>Gets a value indicating whether the final block is decoded.</summary>
    public bool IsCompleted => _state is State.Completed;

    private static uint[] CreateLiteralLengthEntries(bool deflate64)
    {
        ReadOnlySpan<ushort> bases = [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];
        ReadOnlySpan<byte> extraBits = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];
        var entries = new uint[MaxLiteralLengthCodes];
        for (var i = 0; i < 256; i++)
        {
            entries[i] = DeflateDecodeTable.CreateEntry(i, flags: DeflateDecodeTable.LiteralFlag);
        }

        entries[256] = DeflateDecodeTable.CreateEntry(0, flags: DeflateDecodeTable.EndOfBlockFlag);
        for (var i = 0; i < bases.Length; i++)
        {
            entries[257 + i] = DeflateDecodeTable.CreateEntry(bases[i], extraBits[i]);
        }

        if (deflate64)
        {
            entries[285] = DeflateDecodeTable.CreateEntry(3, extraBits: 16);
        }

        entries.AsSpan(286).Fill(DeflateDecodeTable.CreateEntry(0, flags: DeflateDecodeTable.InvalidSymbolFlag));
        return entries;
    }

    private static uint[] CreateDistanceEntries(int validCodes)
    {
        ReadOnlySpan<int> bases = [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577, 32769, 49153];
        ReadOnlySpan<byte> extraBits = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13, 14, 14];
        var entries = new uint[MaxDistanceCodes];
        for (var i = 0; i < entries.Length; i++)
        {
            entries[i] = i < validCodes ? DeflateDecodeTable.CreateEntry(bases[i], extraBits[i]) : DeflateDecodeTable.CreateEntry(0, flags: DeflateDecodeTable.InvalidSymbolFlag);
        }

        return entries;
    }

    /// <summary>
    /// Gets the bytes read from the input after the end of the final block (from the next byte boundary), once
    /// <see cref="Stream.Read(Span{byte})"/> has returned 0. They are valid until the decoder is reset or disposed.
    /// </summary>
    public ReadOnlyMemory<byte> GetUnconsumedInput()
    {
        if (_state is not State.Completed)
            throw new InvalidOperationException("The deflate data are not decoded to their end.");

        return Input.Buffer.AsMemory(Input.Position, Input.End - Input.Position);
    }

    /// <summary>Decodes other data from the input, once the previous ones are decoded to their end.</summary>
    public void Reset()
    {
        if (_state is not State.Completed)
            throw new InvalidOperationException("The deflate data are not decoded to their end.");

        Input.Reset();
        RestartDecoder();
    }

    /// <summary>Decodes other data from the current position of the input: they do not refer to the previous ones, whose output is returned.</summary>
    protected void RestartDecoder()
    {
        _start = 0;
        _end = 0;
        _state = State.BlockHeader;
    }

    protected override bool TryDecode(Span<byte> buffer, out int written)
    {
        if (_start == _end)
        {
            _error?.Throw();
            Decode();
            if (_start == _end)
            {
                written = 0;
                return _state is State.Completed;
            }
        }

        written = Math.Min(_end - _start, buffer.Length);
        _output.AsSpan(_start, written).CopyTo(buffer);
        _start += written;
        return true;
    }

    /// <summary>Decodes until the output is full, until the end of the data, or until more input is needed.</summary>
    private void Decode()
    {
        // Every byte is returned: keep only the window
        if (_limit - _end < _windowSize / 2)
        {
            _output.AsSpan(_end - _windowSize, _windowSize).CopyTo(_output);
            _start = _end = _windowSize;
        }

        try
        {
            var hasInput = true;
            while (hasInput && _end < _limit && _state is not State.Completed)
            {
                hasInput = _state switch
                {
                    State.BlockHeader => TryReadBlockHeader(),
                    State.StoredBlock => TryCopyStoredBlock(),
                    _ => TryDecodeHuffmanBlock(),
                };
            }
        }
        catch (InvalidDataException ex) when (_end > _start)
        {
            // Return the data that precede the error first
            _error = ExceptionDispatchInfo.Capture(ex);
        }
    }

    /// <summary>Reads the header of a block, with its Huffman codes.</summary>
    /// <returns><see langword="false"/> when more input is needed: the header is then decoded again from its start.</returns>
    private bool TryReadBlockHeader()
    {
        var (position, bits, bitCount) = (Input.Position, _bits, _bitCount);
        if (TryReadBlockHeaderCore())
            return true;

        if (Input.IsEndOfStream)
            throw Truncated();

        (Input.Position, _bits, _bitCount) = (position, bits, bitCount);
        return false;
    }

    private bool TryReadBlockHeaderCore()
    {
        if (!TryReadBits(1, out var isFinal) || !TryReadBits(2, out var type))
            return false;

        switch (type)
        {
            case 0:
                AlignToByte();
                if (!TryReadBits(16, out var length) || !TryReadBits(16, out var complement))
                    return false;

                if (length != (~complement & 0xFFFF))
                    throw new InvalidDataException("The length of a stored block does not match its complement.");

                _storedRemaining = (int)length;
                _state = State.StoredBlock;
                break;

            case 1:
                Span<byte> lengths = _lengths;
                lengths[..144].Fill(8);
                lengths[144..256].Fill(9);
                lengths[256..280].Fill(7);
                lengths[280..288].Fill(8);
                BuildCodes(lengths[..288], distanceLengths: [5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5]);
                _state = State.HuffmanBlock;
                break;

            case 2:
                if (!TryReadDynamicCodes())
                    return false;

                _state = State.HuffmanBlock;
                break;

            default:
                throw new InvalidDataException("The deflate data have an invalid block type.");
        }

        _finalBlock = isFinal is not 0;
        return true;
    }

    // https://www.rfc-editor.org/rfc/rfc1951#section-3.2.7
    private bool TryReadDynamicCodes()
    {
        if (!TryReadBits(5, out var value1) || !TryReadBits(5, out var value2) || !TryReadBits(4, out var value3))
            return false;

        var literalLengthCount = (int)value1 + 257;
        var distanceCount = (int)value2 + 1;
        var codeLengthCount = (int)value3 + 4;
        if (literalLengthCount > 286 || distanceCount > _distanceCodeCount)
            throw new InvalidDataException("The deflate data have too many length or distance codes.");

        Span<byte> lengths = _lengths;
        lengths[..CodeLengthCodes].Clear();
        for (var i = 0; i < codeLengthCount; i++)
        {
            if (!TryReadBits(3, out var length))
                return false;

            lengths[CodeLengthOrder[i]] = (byte)length;
        }

        if (!_codeLengthCode.Build(lengths[..CodeLengthCodes], CodeLengthEntries))
            throw new InvalidDataException("The deflate data have an empty code length code.");

        var count = literalLengthCount + distanceCount;
        var index = 0;
        while (index < count)
        {
            if (!TryReadCode(_codeLengthCode, out var symbol))
                return false;

            if (symbol < 16)
            {
                lengths[index++] = (byte)symbol;
                continue;
            }

            byte repeated = 0;
            uint repeat;
            switch (symbol)
            {
                case 16:
                    if (index is 0)
                        throw new InvalidDataException("The deflate data repeat a code length with no previous length.");

                    if (!TryReadBits(2, out repeat))
                        return false;

                    repeated = lengths[index - 1];
                    repeat += 3;
                    break;

                case 17:
                    if (!TryReadBits(3, out repeat))
                        return false;

                    repeat += 3;
                    break;

                default:
                    if (!TryReadBits(7, out repeat))
                        return false;

                    repeat += 11;
                    break;
            }

            if (index + repeat > count)
                throw new InvalidDataException("The deflate data have too many code lengths.");

            lengths.Slice(index, (int)repeat).Fill(repeated);
            index += (int)repeat;
        }

        if (lengths[256] is 0)
            throw new InvalidDataException("The deflate data have no end-of-block code.");

        BuildCodes(lengths[..literalLengthCount], lengths.Slice(literalLengthCount, distanceCount));
        return true;
    }

    private void BuildCodes(ReadOnlySpan<byte> literalLengths, ReadOnlySpan<byte> distanceLengths)
    {
        _literalLengthCode.Build(literalLengths, _deflate64 ? Deflate64LiteralLengthEntries : DeflateLiteralLengthEntries);
        _distanceCode.Build(distanceLengths, _deflate64 ? Deflate64DistanceEntries : DeflateDistanceEntries);
    }

    private bool TryCopyStoredBlock()
    {
        ReturnBitsToInput();
        while (_storedRemaining > 0)
        {
            var count = Math.Min(Math.Min(_storedRemaining, _limit - _end), Input.End - Input.Position);
            if (count is 0)
            {
                // The output is full, or the input is empty
                if (_end == _limit)
                    return true;

                return Input.IsEndOfStream ? throw Truncated() : false;
            }

            Input.Buffer.AsSpan(Input.Position, count).CopyTo(_output.AsSpan(_end));
            Input.Position += count;
            _end += count;
            _storedRemaining -= count;
        }

        EndBlock();
        return true;
    }

    /// <summary>Decodes the symbols of a block, until its end, until the output is full, or until more input is needed.</summary>
    /// <returns><see langword="false"/> when more input is needed.</returns>
    private bool TryDecodeHuffmanBlock()
    {
        var output = _output;
        var limit = _limit;
        var end = _end;
        var input = Input.Buffer;
        var inputEnd = Input.End;
        var position = Input.Position;
        var bits = _bits;
        var bitCount = _bitCount;
        var (literalEntries, literalMainBits, literalMainMask, literalSecondMask) = _literalLengthCode.GetTables();
        var (distanceEntries, distanceMainBits, distanceMainMask, distanceSecondMask) = _distanceCode.GetTables();
        while (true)
        {
            if (_matchDistance > 0)
            {
                var count = Math.Min(_matchLength, limit - end);
                CopyMatch(output, end, _matchDistance, count);
                end += count;
                _matchLength -= count;
                if (_matchLength is 0)
                {
                    _matchDistance = 0;
                }
            }

            // The fast loop: an iteration has enough input and output, and leaves the other cases to the code after it. It starts
            // with the entry of the next symbol, whose code is not consumed
            if (_matchLength is 0 && limit - end >= FastLiterals && inputEnd - position >= FastInputLength)
            {
                Refill(input, ref position, ref bits, ref bitCount);
                var symbol = DeflateDecodeTable.Lookup(literalEntries, literalMainBits, literalMainMask, literalSecondMask, bits);
                do
                {
                    if ((symbol & DeflateDecodeTable.LiteralFlag) is not 0)
                    {
                        // The 56 bits contain 3 codes of 15 bits
                        Consume(symbol, ref bits, ref bitCount);
                        output[end++] = (byte)(symbol >> DeflateDecodeTable.ValueShift);
                        symbol = DeflateDecodeTable.Lookup(literalEntries, literalMainBits, literalMainMask, literalSecondMask, bits);
                        if ((symbol & DeflateDecodeTable.LiteralFlag) is not 0)
                        {
                            Consume(symbol, ref bits, ref bitCount);
                            output[end++] = (byte)(symbol >> DeflateDecodeTable.ValueShift);
                            symbol = DeflateDecodeTable.Lookup(literalEntries, literalMainBits, literalMainMask, literalSecondMask, bits);
                            if ((symbol & DeflateDecodeTable.LiteralFlag) is not 0)
                            {
                                Consume(symbol, ref bits, ref bitCount);
                                output[end++] = (byte)(symbol >> DeflateDecodeTable.ValueShift);
                                Refill(input, ref position, ref bits, ref bitCount);
                                symbol = DeflateDecodeTable.Lookup(literalEntries, literalMainBits, literalMainMask, literalSecondMask, bits);
                                continue;
                            }
                        }

                        Refill(input, ref position, ref bits, ref bitCount);
                    }

                    if (symbol is 0 || (symbol & (DeflateDecodeTable.EndOfBlockFlag | DeflateDecodeTable.InvalidSymbolFlag)) is not 0)
                        break;

                    var length = ReadValue(symbol, ref bits, ref bitCount);
                    if (bitCount < DeflateDecodeTable.MaxCodeLength + 14)
                    {
                        // Only the longest lengths of Deflate64
                        Refill(input, ref position, ref bits, ref bitCount);
                    }

                    symbol = DeflateDecodeTable.Lookup(distanceEntries, distanceMainBits, distanceMainMask, distanceSecondMask, bits);
                    if (symbol is 0 || (symbol & DeflateDecodeTable.InvalidSymbolFlag) is not 0)
                    {
                        _matchLength = length;
                        break;
                    }

                    var distance = ReadValue(symbol, ref bits, ref bitCount);
                    if (distance > end || length > limit - end)
                    {
                        _matchLength = length;
                        SetMatchDistance(distance, end);
                        break;
                    }

                    // The processor looks up the next symbol while it copies the match
                    Refill(input, ref position, ref bits, ref bitCount);
                    symbol = DeflateDecodeTable.Lookup(literalEntries, literalMainBits, literalMainMask, literalSecondMask, bits);
                    CopyMatch(output, end, distance, length);
                    end += length;
                }
                while (limit - end >= FastLiterals && inputEnd - position >= FastInputLength);
            }

            if (_matchDistance > 0 && end < limit)
                continue;

            var isFull = end == limit;
            if (!isFull)
            {
                // A symbol, or the distance of a match, with the bits that are available
                while (bitCount <= 56 && position < inputEnd)
                {
                    bits &= (1UL << bitCount) - 1;
                    bits |= (ulong)input[position++] << bitCount;
                    bitCount += 8;
                }

                var isDistance = _matchLength > 0;
                var symbol = isDistance
                    ? DeflateDecodeTable.Lookup(distanceEntries, distanceMainBits, distanceMainMask, distanceSecondMask, bits)
                    : DeflateDecodeTable.Lookup(literalEntries, literalMainBits, literalMainMask, literalSecondMask, bits);

                // Without a code, the next bits can complete a longer one
                var symbolLength = symbol is 0 ? DeflateDecodeTable.MaxCodeLength : (int)(symbol & DeflateDecodeTable.TotalLengthMask);
                if (symbolLength <= bitCount)
                {
                    _end = end;
                    if (symbol is 0)
                        throw new InvalidDataException("The compressed data contain an invalid Huffman code.");

                    if ((symbol & DeflateDecodeTable.InvalidSymbolFlag) is not 0)
                        throw new InvalidDataException(isDistance ? "The deflate data contain an invalid distance code." : "The deflate data contain an invalid length code.");

                    if (isDistance)
                    {
                        SetMatchDistance(ReadValue(symbol, ref bits, ref bitCount), end);
                    }
                    else if ((symbol & DeflateDecodeTable.LiteralFlag) is not 0)
                    {
                        Consume(symbol, ref bits, ref bitCount);
                        output[end++] = (byte)(symbol >> DeflateDecodeTable.ValueShift);
                    }
                    else if ((symbol & DeflateDecodeTable.EndOfBlockFlag) is not 0)
                    {
                        Consume(symbol, ref bits, ref bitCount);
                        (Input.Position, _bits, _bitCount) = (position, bits, bitCount);
                        EndBlock();
                        return true;
                    }
                    else
                    {
                        _matchLength = ReadValue(symbol, ref bits, ref bitCount);
                    }

                    continue;
                }
            }

            _end = end;
            (Input.Position, _bits, _bitCount) = (position, bits, bitCount);
            if (!isFull && Input.IsEndOfStream)
                throw Truncated();

            return isFull;
        }
    }

    private void SetMatchDistance(int distance, int end)
    {
        if (distance > end)
        {
            _end = end;
            throw new InvalidDataException("The deflate data refer to a distance before the start of the data.");
        }

        _matchDistance = distance;
    }

    /// <summary>Adds bytes to the bit buffer, which then has 56 to 63 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Refill(byte[] input, ref int position, ref ulong bits, ref int bitCount)
    {
        bits |= BinaryPrimitives.ReadUInt64LittleEndian(input.AsSpan(position)) << bitCount;
        position += (63 - bitCount) >> 3;
        bitCount |= 56;
    }

    /// <summary>Consumes the bits of a symbol.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Consume(uint entry, ref ulong bits, ref int bitCount)
    {
        bits >>= (int)entry;
        bitCount -= (int)(entry & DeflateDecodeTable.TotalLengthMask);
    }

    /// <summary>Consumes the bits of a length or of a distance, and returns its value.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ReadValue(uint entry, ref ulong bits, ref int bitCount)
    {
        // The extra bits follow the code
        var symbolBits = bits & ((1UL << (int)entry) - 1);
        var value = (int)(entry >> DeflateDecodeTable.ValueShift) + (int)(symbolBits >> (int)((entry >> DeflateDecodeTable.CodeLengthShift) & DeflateDecodeTable.CodeLengthMask));
        Consume(entry, ref bits, ref bitCount);
        return value;
    }

    /// <summary>Copies a match, which can overlap its source. The bytes after its end, up to <see cref="CopyMargin"/>, are overwritten.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopyMatch(byte[] output, int end, int distance, int length)
    {
        // The source and the bytes that are written are in the array
        var source = end - distance;
        if (source < 0 || distance <= 0 || length < 0 || (uint)end + (uint)length + CopyMargin > (uint)output.Length)
            ThrowInvalidMatch();

        ref var start = ref output[0];
        var destinationEnd = end + length;
        unsafe
        {
            // The bytes from the source are periodic: each copy of the period doubles it, until a vector does not overlap its source
            while (distance < Vector128<byte>.Count && end < destinationEnd)
            {
                Vector128.LoadUnsafe(ref start, (nuint)source).StoreUnsafe(ref start, (nuint)end);
                end += distance;
                distance *= 2;
            }

            while (end < destinationEnd)
            {
                Vector128.LoadUnsafe(ref start, (nuint)(end - distance)).StoreUnsafe(ref start, (nuint)end);
                end += Vector128<byte>.Count;
            }
        }
    }

    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    private static void ThrowInvalidMatch() => throw new UnreachableException();

    private void EndBlock()
    {
        if (_finalBlock)
        {
            _state = State.Completed;
            AlignToByte();
            ReturnBitsToInput();
        }
        else
        {
            _state = State.BlockHeader;
        }
    }

    private void AlignToByte()
    {
        _bits >>= _bitCount & 7;
        _bitCount -= _bitCount & 7;
    }

    /// <summary>Returns the bytes of the bit buffer to the input. The bit buffer contains only whole bytes.</summary>
    private void ReturnBitsToInput()
    {
        Input.Position -= _bitCount >> 3;
        _bitCount = 0;
        _bits = 0;
    }

    /// <summary>Reads <paramref name="count"/> bits (at most 16), or returns <see langword="false"/> when more input is needed.</summary>
    private bool TryReadBits(int count, out uint value)
    {
        AddBytes();
        value = (uint)(_bits & ((1UL << count) - 1));
        if (_bitCount < count)
            return false;

        _bits >>= count;
        _bitCount -= count;
        return true;
    }

    private bool TryReadCode(DeflateDecodeTable code, out uint symbol)
    {
        AddBytes();
        var (entries, mainBits, mainMask, secondMask) = code.GetTables();
        var entry = DeflateDecodeTable.Lookup(entries, mainBits, mainMask, secondMask, _bits);
        var length = entry is 0 ? DeflateDecodeTable.MaxCodeLength : (int)(entry & DeflateDecodeTable.TotalLengthMask);
        symbol = entry >> DeflateDecodeTable.ValueShift;
        if (_bitCount < length)
            return false;

        if (entry is 0)
            throw new InvalidDataException("The compressed data contain an invalid Huffman code.");

        _bits >>= length;
        _bitCount -= length;
        return true;
    }

    private void AddBytes()
    {
        if (_bitCount < 32 && Input.End - Input.Position >= sizeof(ulong))
        {
            var position = Input.Position;
            _bits &= (1UL << _bitCount) - 1;
            Refill(Input.Buffer, ref position, ref _bits, ref _bitCount);
            Input.Position = position;
            return;
        }

        while (_bitCount < 32 && Input.Position < Input.End)
        {
            _bits &= (1UL << _bitCount) - 1;
            _bits |= (ulong)Input.Buffer[Input.Position++] << _bitCount;
            _bitCount += 8;
        }
    }

    protected override void Release()
    {
        ArrayPool<byte>.Shared.Return(_output);
        _output = [];
    }

    private static InvalidDataException Truncated() => new("The compressed data are truncated.");
}
