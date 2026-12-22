using System.Buffers;
using System.Buffers.Binary;
using System.IO.Hashing;
using System.Numerics;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.BZip2;

/// <summary>
/// Decodes bzip2 data: the streams written by bzip2 (and the concatenated streams of pbzip2 and lbzip2), with the randomized
/// blocks of bzip2 0.9.0. The CRC of each block and the combined CRC of each stream are checked. The data after the last
/// stream are ignored when they do not start with the header of a stream, unless they are a stream whose header is damaged.
/// </summary>
/// <remarks>
/// <para>
/// The decoder reads the Huffman codes with lookup tables, and inverts the Burrows-Wheeler transform with the vector of
/// the successors of each position, packed with the byte of the position in a single array, as bzip2 does.
/// </para>
/// <para>
/// The decoder can stop anywhere when it needs more input: the header of a block is decoded again from its start, and the
/// state of the other parts is kept. A read returns at most the end of the block, before the next one is read.
/// </para>
/// </remarks>
internal sealed class BZip2DecoderStream : ResumableDecoderStream
{
    private const int InputBufferSize = 64 * 1024;
    private const int MaxRunLength = 2 * 1024 * 1024;

    // The vector grows with the data of the block, up to the size of the blocks
    private const int MinVectorLength = 4 * 1024;

    private readonly bool _multiStream;

    // The bits not read yet are the _bitCount lowest bits of _bitBuffer, the next one first. The last _paddingBits of them are
    // zeros added after the end of the input, so that the codes can be looked up: reading them is an error.
    private ulong _bitBuffer;
    private int _bitCount;
    private int _paddingBits;

    private readonly BZip2HuffmanDecoder[] _codes = [new(), new(), new(), new(), new(), new()];
    private readonly byte[] _selectors = new byte[BZip2Constants.MaxSelectors];
    private readonly byte[] _lengths = new byte[BZip2Constants.MaxAlphabetSize];
    private uint[] _tt = [];
    private int _blockSize;

    private State _state;
    private uint _streamCrc;
    private readonly Crc32 _blockCrc = new(BZip2Constants.CrcParameters);
    private uint _expectedBlockCrc;

    // The header of the current block
    private int _origin;
    private int _usedCount;
    private int _groupCount;
    private int _selectorCount;

    // The move-to-front lists: the tables of the selectors, then the bytes of the block
    private readonly byte[] _tables = new byte[BZip2Constants.MaxGroups];
    private readonly byte[] _symbols = new byte[256];

    // The progress in the selectors, in the lengths of the codes (of the table _tableIndex), and in the symbols
    private int _selectorIndex;
    private int _tableIndex;
    private int _lengthIndex;
    private int _currentLength;
    private int _groupRemaining;
    private int _run;
    private int _runWeight;
    private int _blockLength;
    private readonly int[] _counts = new int[256];

    // The output of the current block: the position in the vector, the number of positions left, and the state of the
    // run-length decoding (4 equal bytes are followed by the number of times the byte is repeated)
    private uint _position;
    private int _remaining;
    private int _lastByte;
    private int _runLength;
    private int _repeat;
    private bool _randomized;
    private int _randomCountdown;
    private int _randomIndex;

    public BZip2DecoderStream(Stream input, bool leaveOpen, bool multiStream = true)
        : base(input, InputBufferSize, leaveOpen)
    {
        _multiStream = multiStream;
    }

    private enum State
    {
        FirstStreamHeader,
        NextStreamHeader,
        BlockHeader,
        Selectors,
        CodeLengths,
        Symbols,
        BlockData,
        Ended,
    }

    protected override bool TryDecode(Span<byte> buffer, out int written)
    {
        written = 0;
        while (true)
        {
            var completed = true;
            switch (_state)
            {
                case State.FirstStreamHeader:
                    completed = TryReadFirstStreamHeader();
                    break;

                case State.NextStreamHeader:
                    completed = TryReadNextStreamHeader();
                    break;

                case State.BlockHeader:
                    completed = TryReadBlockHeader();
                    break;

                case State.Selectors:
                    completed = TryReadSelectors();
                    break;

                case State.CodeLengths:
                    completed = TryReadCodeLengths();
                    break;

                case State.Symbols:
                    completed = TryDecodeSymbols();
                    break;

                case State.BlockData:
                    written = _randomized ? WriteRandomized(buffer) : Write(buffer);
                    _blockCrc.Append(buffer[..written]);
                    if (_remaining is 0 && _repeat is 0)
                    {
                        EndBlock();
                    }

                    if (written > 0)
                        return true;

                    break;

                default:
                    return true;
            }

            if (!completed)
                return false;
        }
    }

    /// <summary>Reads the header of a stream: "BZh" and the size of the blocks, in hundreds of kB.</summary>
    private bool TryReadFirstStreamHeader()
    {
        var header = Input.Buffer.AsSpan(Input.Position, Input.End - Input.Position);
        if (!IsStreamHeader(header))
            throw new InvalidDataException("The data do not start with the header of a bzip2 stream.");

        if (header.Length < BZip2Constants.StreamHeaderLength)
        {
            if (Input.IsEndOfStream)
                throw header.IsEmpty ? new InvalidDataException("The data do not start with the header of a bzip2 stream.") : Truncated();

            return false;
        }

        BeginStream(header);
        return true;
    }

    /// <summary>
    /// Reads what follows a stream: another stream, the end of the input, or other data, which are ignored. As the magic number
    /// that follows the header of a stream is not in other data, a damaged header does not hide the rest of the file.
    /// </summary>
    private bool TryReadNextStreamHeader()
    {
        const int MagicLength = 6;

        // The rest of the last byte of the previous stream is padding: return the whole bytes of the bit buffer to the input
        Input.Position -= (_bitCount - _paddingBits) >> 3;
        _bitBuffer = 0;
        _bitCount = 0;
        _paddingBits = 0;

        var data = Input.Buffer.AsSpan(Input.Position, Input.End - Input.Position);
        if (IsStreamHeader(data))
        {
            if (data.Length >= BZip2Constants.StreamHeaderLength)
            {
                BeginStream(data);
                return true;
            }

            if (!Input.IsEndOfStream)
                return false;

            if (!data.IsEmpty)
                throw Truncated();
        }
        else if (data.Length >= BZip2Constants.StreamHeaderLength + MagicLength)
        {
            var magic = BinaryPrimitives.ReadUInt64BigEndian(data[(BZip2Constants.StreamHeaderLength - 2)..]) & 0xFFFF_FFFF_FFFF;
            if (magic is BZip2Constants.BlockMagic or BZip2Constants.EndOfStreamMagic)
                throw new InvalidDataException("The header of a bzip2 stream is damaged.");
        }
        else if (!Input.IsEndOfStream)
        {
            return false;
        }

        _state = State.Ended;
        return true;
    }

    /// <summary>Gets a value indicating whether the data are the start of the header of a stream, which can be truncated.</summary>
    private static bool IsStreamHeader(ReadOnlySpan<byte> data)
    {
        var magic = "BZh"u8;
        if (data.Length <= magic.Length)
            return magic.StartsWith(data);

        return data.StartsWith(magic) && data[magic.Length] is >= (byte)'1' and <= (byte)'9';
    }

    private void BeginStream(ReadOnlySpan<byte> header)
    {
        _blockSize = (header[BZip2Constants.StreamHeaderLength - 1] - '0') * BZip2Constants.BlockSizeUnit;
        _streamCrc = 0;
        _state = State.BlockHeader;
        Input.Position += BZip2Constants.StreamHeaderLength;
    }

    /// <summary>Reads the start of a block, up to its selectors, or the end of the stream.</summary>
    private bool TryReadBlockHeader()
    {
        // The header is decoded from its start each time more input is available
        var (position, bitBuffer, bitCount, paddingBits) = (Input.Position, _bitBuffer, _bitCount, _paddingBits);
        if (TryReadBlockHeaderCore())
            return true;

        (Input.Position, _bitBuffer, _bitCount, _paddingBits) = (position, bitBuffer, bitCount, paddingBits);
        return false;
    }

    private bool TryReadBlockHeaderCore()
    {
        if (!TryReadBits(24, out var magicHigh) || !TryReadBits(24, out var magicLow))
            return false;

        var magic = ((ulong)magicHigh << 24) | magicLow;
        if (magic is BZip2Constants.EndOfStreamMagic)
        {
            if (!TryReadBits(32, out var crc))
                return false;

            if (crc != _streamCrc)
                throw new InvalidDataException("The combined CRC of the bzip2 stream is incorrect.");

            _state = _multiStream ? State.NextStreamHeader : State.Ended;
            return true;
        }

        if (magic is not BZip2Constants.BlockMagic)
            throw new InvalidDataException("The bzip2 data have an invalid block header.");

        if (!TryReadBits(32, out _expectedBlockCrc) || !TryReadBits(1, out var randomized) || !TryReadBits(24, out var origin))
            return false;

        // The bytes used in the block, in groups of 16
        if (!TryReadBits(16, out var groups))
            return false;

        var usedCount = 0;
        for (var i = 0; i < 16; i++)
        {
            if ((groups & (0x8000u >> i)) is 0)
                continue;

            if (!TryReadBits(16, out var bits))
                return false;

            for (var j = 0; j < 16; j++)
            {
                if ((bits & (0x8000u >> j)) is not 0)
                {
                    _symbols[usedCount++] = (byte)((i * 16) + j);
                }
            }
        }

        if (usedCount is 0)
            throw new InvalidDataException("The bzip2 block does not use any byte.");

        if (!TryReadBits(3, out var groupCount))
            return false;

        if (groupCount is < BZip2Constants.MinGroups or > BZip2Constants.MaxGroups)
            throw new InvalidDataException("The bzip2 block has an invalid number of Huffman tables.");

        if (!TryReadBits(15, out var selectorCount))
            return false;

        if (selectorCount is 0)
            throw new InvalidDataException("The bzip2 block has no selector.");

        _randomized = randomized is not 0;
        _origin = (int)origin;
        _usedCount = usedCount;
        _groupCount = (int)groupCount;
        _selectorCount = (int)selectorCount;
        for (var i = 0; i < _tables.Length; i++)
        {
            _tables[i] = (byte)i;
        }

        _selectorIndex = 0;
        _state = State.Selectors;
        return true;
    }

    /// <summary>Reads the selectors, which are move-to-front encoded, in unary.</summary>
    private bool TryReadSelectors()
    {
        var tables = _tables.AsSpan();
        while (_selectorIndex < _selectorCount)
        {
            if (!TryPeekBits(BZip2Constants.MaxGroups, out var bits))
                return false;

            // The number of ones before the first zero
            var index = BitOperations.LeadingZeroCount(~(bits << (32 - BZip2Constants.MaxGroups)));
            if (index >= _groupCount)
            {
                // The bits after the end of the input are zeros: the selector does not contain any
                throw new InvalidDataException("The bzip2 block has an invalid selector.");
            }

            ConsumeBits(index + 1);
            var table = tables[index];
            for (var j = index; j > 0; j--)
            {
                tables[j] = tables[j - 1];
            }

            tables[0] = table;

            // bzip2 1.0.8 ignores the selectors after the maximum
            if (_selectorIndex < BZip2Constants.MaxSelectors)
            {
                _selectors[_selectorIndex] = table;
            }

            _selectorIndex++;
        }

        _selectorCount = Math.Min(_selectorCount, BZip2Constants.MaxSelectors);
        _tableIndex = 0;
        _lengthIndex = -1;
        _state = State.CodeLengths;
        return true;
    }

    /// <summary>Reads the lengths of the codes of each table, as deltas from the first one.</summary>
    private bool TryReadCodeLengths()
    {
        var alphabetSize = _usedCount + 2;
        while (_tableIndex < _groupCount)
        {
            if (_lengthIndex < 0)
            {
                if (!TryReadBits(5, out var length))
                    return false;

                _currentLength = (int)length;
                _lengthIndex = 0;
            }

            while (_lengthIndex < alphabetSize)
            {
                if (_currentLength is < 1 or > BZip2Constants.MaxCodeLength)
                    throw new InvalidDataException("The bzip2 block has an invalid Huffman code length.");

                // 0 ends the length, 10 increments it, and 11 decrements it
                if (!TryPeekBits(2, out var delta))
                    return false;

                if (delta < 2)
                {
                    ConsumeBits(1);
                    _lengths[_lengthIndex++] = (byte)_currentLength;
                }
                else
                {
                    ConsumeBits(2);
                    _currentLength += delta is 2 ? 1 : -1;
                }
            }

            _codes[_tableIndex++].Build(_lengths.AsSpan(0, alphabetSize));
            _lengthIndex = -1;
        }

        Array.Clear(_counts);
        _blockLength = 0;
        _selectorIndex = 0;
        _groupRemaining = 0;
        _run = 0;
        _runWeight = 1;
        _state = State.Symbols;
        return true;
    }

    /// <summary>Decodes the Huffman codes, the move-to-front and the runs of zeros of a block, and creates the vector of the inverse transform.</summary>
    private bool TryDecodeSymbols()
    {
        var input = Input.Buffer;
        var inputEnd = Input.End;
        var position = Input.Position;
        var bitBuffer = _bitBuffer;
        var bitCount = _bitCount;

        var tt = _tt;
        var mtf = _symbols.AsSpan();
        var counts = _counts.AsSpan(0, 256);
        var length = _blockLength;
        var selectorIndex = _selectorIndex;
        var groupRemaining = _groupRemaining;
        var run = _run;
        var runWeight = _runWeight;
        var endOfBlock = _usedCount + 1;
        var code = _codes[_selectors[Math.Max(0, selectorIndex - 1)]];
        var lookup = code.Lookup;
        while (true)
        {
            // Decode a symbol. A block is followed by at least the 80 bits of the end of the stream: a code can always be looked
            // up with the bits of the longest one.
            if (bitCount < BZip2Constants.MaxCodeLength)
            {
                if (inputEnd - position >= sizeof(ulong))
                {
                    var count = (63 - bitCount) >> 3;
                    bitBuffer = (bitBuffer << (count * 8)) | (BinaryPrimitives.ReadUInt64BigEndian(input.AsSpan(position)) >> (64 - (count * 8)));
                    bitCount += count * 8;
                    position += count;
                }
                else
                {
                    (Input.Position, _bitBuffer, _bitCount) = (position, bitBuffer, bitCount);
                    var refilled = TryRefill(BZip2Constants.MaxCodeLength);
                    (position, bitBuffer, bitCount) = (Input.Position, _bitBuffer, _bitCount);
                    if (!refilled)
                    {
                        _blockLength = length;
                        _selectorIndex = selectorIndex;
                        _groupRemaining = groupRemaining;
                        _run = run;
                        _runWeight = runWeight;
                        return false;
                    }
                }
            }

            if (groupRemaining is 0)
            {
                if (selectorIndex >= _selectorCount)
                    throw new InvalidDataException("The bzip2 block has too few selectors.");

                code = _codes[_selectors[selectorIndex++]];
                lookup = code.Lookup;
                groupRemaining = BZip2Constants.GroupSize;
            }

            groupRemaining--;
            var next = (uint)(bitBuffer >> (bitCount - BZip2Constants.MaxCodeLength)) & 0xFFFFF;
            int entry = lookup[(int)(next >> (BZip2Constants.MaxCodeLength - BZip2HuffmanDecoder.LookupBits))];
            if (entry is 0)
            {
                entry = code.DecodeLong(next);
            }

            bitCount -= entry & 31;
            if (bitCount < _paddingBits)
                throw Truncated();

            var symbol = entry >> 5;
            if (symbol <= BZip2Constants.RunB)
            {
                // A run of the first byte of the list, its length written in bijective base 2
                if (run is 0)
                {
                    runWeight = 1;
                }

                run += (symbol + 1) * runWeight;
                runWeight <<= 1;
                if (runWeight >= MaxRunLength)
                    throw new InvalidDataException("The bzip2 block has a run that is too long.");

                continue;
            }

            if (run > 0)
            {
                if (run > _blockSize - length)
                    throw new InvalidDataException("The bzip2 block is larger than the block size of the stream.");

                if (run > tt.Length - length)
                {
                    tt = GrowVector(length, run);
                }

                var value = mtf[0];
                tt.AsSpan(length, run).Fill(value);
                counts[value] += run;
                length += run;
                run = 0;
            }

            if (symbol == endOfBlock)
                break;

            if (symbol > endOfBlock)
                throw new InvalidDataException("The bzip2 block has an invalid symbol.");

            if (length >= _blockSize)
                throw new InvalidDataException("The bzip2 block is larger than the block size of the stream.");

            if (length >= tt.Length)
            {
                tt = GrowVector(length, 1);
            }

            var b = BZip2Constants.MoveToFront(mtf, symbol - 1);
            tt[length++] = b;
            counts[b]++;
        }

        (Input.Position, _bitBuffer, _bitCount) = (position, bitBuffer, bitCount);
        BeginBlockData(length);
        return true;
    }

    private uint[] GrowVector(int length, int count)
    {
        var tt = ArrayPool<uint>.Shared.Rent(Math.Min(_blockSize, Math.Max(MinVectorLength, Math.Max(length + count, length * 2))));
        _tt.AsSpan(0, length).CopyTo(tt);
        ReleaseVector();
        _tt = tt;
        return tt;
    }

    private void ReleaseVector()
    {
        if (_tt.Length > 0)
        {
            ArrayPool<uint>.Shared.Return(_tt);
            _tt = [];
        }
    }

    private void BeginBlockData(int length)
    {
        if (_origin >= length)
            throw new InvalidDataException("The origin pointer of the bzip2 block is invalid.");

        // The vector of the inverse transform: the bytes sorted by a stable counting sort give the first column
        var tt = _tt;
        Span<int> starts = stackalloc int[256];
        var sum = 0;
        for (var i = 0; i < 256; i++)
        {
            starts[i] = sum;
            sum += _counts[i];
        }

        for (var i = 0; i < length; i++)
        {
            var b = (byte)tt[i];
            tt[starts[b]++] |= (uint)i << 8;
        }

        _position = tt[_origin] >> 8;
        _remaining = length;
        _lastByte = -1;
        _runLength = 0;
        _repeat = 0;
        _randomCountdown = 0;
        _randomIndex = 0;
        _blockCrc.Reset();
        _state = State.BlockData;
    }

    private int Write(Span<byte> output)
    {
        var tt = _tt;
        var position = _position;
        var remaining = _remaining;
        var last = _lastByte;
        var run = _runLength;
        var repeat = _repeat;
        var written = 0;
        while (written < output.Length)
        {
            if (repeat > 0)
            {
                var count = Math.Min(repeat, output.Length - written);
                output.Slice(written, count).Fill((byte)last);
                written += count;
                repeat -= count;
                continue;
            }

            if (remaining is 0)
                break;

            var entry = tt[position];
            position = entry >> 8;
            var value = (int)(entry & 0xFF);
            remaining--;
            if (run is 4)
            {
                repeat = value;
                run = 0;
                continue;
            }

            if (value == last)
            {
                run++;
            }
            else
            {
                last = value;
                run = 1;
            }

            output[written++] = (byte)value;
        }

        _position = position;
        _remaining = remaining;
        _lastByte = last;
        _runLength = run;
        _repeat = repeat;
        return written;
    }

    private int WriteRandomized(Span<byte> output)
    {
        var tt = _tt;
        var written = 0;
        while (written < output.Length)
        {
            if (_repeat > 0)
            {
                var count = Math.Min(_repeat, output.Length - written);
                output.Slice(written, count).Fill((byte)_lastByte);
                written += count;
                _repeat -= count;
                continue;
            }

            if (_remaining is 0)
                break;

            var entry = tt[_position];
            _position = entry >> 8;
            var value = (int)(entry & 0xFF);
            _remaining--;

            // The lowest bit of a byte is flipped at the distances of the table
            if (_randomCountdown is 0)
            {
                _randomCountdown = BZip2Constants.RandomNumbers[_randomIndex];
                _randomIndex = (_randomIndex + 1) & 511;
            }

            _randomCountdown--;
            if (_randomCountdown is 1)
            {
                value ^= 1;
            }

            if (_runLength is 4)
            {
                _repeat = value;
                _runLength = 0;
                continue;
            }

            if (value == _lastByte)
            {
                _runLength++;
            }
            else
            {
                _lastByte = value;
                _runLength = 1;
            }

            output[written++] = (byte)value;
        }

        return written;
    }

    private void EndBlock()
    {
        var crc = _blockCrc.GetCurrentHashAsUInt32();
        if (crc != _expectedBlockCrc)
            throw new InvalidDataException("The CRC of the bzip2 block is incorrect.");

        _streamCrc = BitOperations.RotateLeft(_streamCrc, 1) ^ crc;
        _state = State.BlockHeader;
    }

    /// <summary>Reads <paramref name="count"/> bits (at most 32), or returns <see langword="false"/> when more input is needed.</summary>
    private bool TryReadBits(int count, out uint value)
    {
        if (!TryPeekBits(count, out value))
            return false;

        ConsumeBits(count);
        return true;
    }

    /// <summary>Returns the next <paramref name="count"/> bits (at most 32) without consuming them. The bits after the end of the input are zeros.</summary>
    private bool TryPeekBits(int count, out uint value)
    {
        if (_bitCount < count && !TryRefill(count))
        {
            value = 0;
            return false;
        }

        value = (uint)((_bitBuffer >> (_bitCount - count)) & ((1UL << count) - 1));
        return true;
    }

    private void ConsumeBits(int count)
    {
        _bitCount -= count;
        if (_bitCount < _paddingBits)
            throw Truncated();
    }

    /// <summary>Adds the buffered input to the bit buffer. Returns <see langword="false"/> when it has fewer than <paramref name="count"/> bits, and the input is not at its end.</summary>
    private bool TryRefill(int count)
    {
        var input = Input;
        while (_bitCount <= 56)
        {
            byte value = 0;
            if (input.Position < input.End)
            {
                value = input.Buffer[input.Position++];
            }
            else if (input.IsEndOfStream)
            {
                _paddingBits += 8;
            }
            else
            {
                break;
            }

            _bitBuffer = (_bitBuffer << 8) | value;
            _bitCount += 8;
        }

        return _bitCount >= count;
    }

    private static InvalidDataException Truncated() => new("The bzip2 data are truncated.");

    protected override void Release() => ReleaseVector();
}
