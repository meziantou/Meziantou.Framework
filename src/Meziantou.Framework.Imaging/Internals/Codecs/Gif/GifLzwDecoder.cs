using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The variable-length-code LZW decoder of GIF image data (GIF89a specification, Appendix F), written from the specification.
/// It is incremental: input bytes (the concatenated data sub-blocks) are pushed in any pieces and color indices are pulled into
/// caller buffers of any size, so neither the compressed data nor the decoded image is ever buffered as a whole.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>
/// Codes are packed least-significant bit first. With a minimum code size <c>m</c> (1 to 11), the clear code is <c>2^m</c>, the
/// end code <c>2^m + 1</c>, the first table code <c>2^m + 2</c>, and codes start with <c>m + 1</c> bits. The code size grows by
/// one bit when the next table code reaches <c>2^size</c>, up to 12 bits.
/// </description></item>
/// <item><description>
/// A full table (4096 codes) is not an error: the decoder keeps reading 12-bit codes without adding entries until a clear code
/// (the "deferred clear" used by some encoders). A stream may start without a clear code (the table starts initialized).
/// </description></item>
/// <item><description>
/// Malformed codes are <see cref="InvalidImageContentException"/>: a code above the next table code, the next table code
/// itself (the <c>KwKwK</c> case) when no previous code exists, and a table code as the first code after a clear. A literal
/// code above 255 (minimum code sizes of 9 to 11) is a color index that no color table has: it is malformed too, whatever the
/// table, since the indices are returned as bytes.
/// </description></item>
/// <item><description>
/// After the end code, the remaining input (padding bits and any further sub-blocks) is ignored, like the reference decoders.
/// After the last pixel of the image, <see cref="ReadTrailer"/> ignores everything, as browsers do: a string longer than the
/// pixels that remain is cut, and data codes after the last pixel (a stream that is reset and goes on) are not decoded.
/// Whether the decoded index count matches the image is checked by the caller (<see cref="GifDecoder"/>).
/// </description></item>
/// <item><description>
/// Working memory: the code table (per code: its first index, its length, its last 1 to 4 indices and the code of the rest of its string) and
/// one 4096-byte string buffer, rented once from the operation scope as <see cref="AllocationKind.DecoderState"/> and reused
/// by every image.
/// </description></item>
/// </list>
/// </remarks>
internal sealed class GifLzwDecoder : IDisposable
{
    /// <summary>The number of codes of a full table (12-bit codes).</summary>
    public const int MaxCodes = 4096;

    private const int MaxCodeSize = 12;

    // Each code keeps the last 1 to 4 indices of its string (a chunk, the first index in the low byte) and an entry that packs
    // the first index of the string (bits 24 to 31), its length (bits 12 to 23: at most 4091 indices) and the code whose
    // string is the rest, a multiple of 4 indices long (bits 0 to 11, only meaningful when there is a rest). The entry of a
    // code that is not a string (the clear and end codes, the literals above 255) is 0.
    private const int ChunkLength = sizeof(uint);
    private const int LengthShift = 12;
    private const int FirstIndexShift = 24;
    private const uint HeadMask = MaxCodes - 1;
    private const int ChunkOffset = MaxCodes * sizeof(uint);
    private const int StringOffset = ChunkOffset + (MaxCodes * ChunkLength);
    private const int StateLength = StringOffset + MaxCodes;

    private PooledBuffer? _state;
    private int _clearCode;
    private int _endCode;
    private int _minimumCodeSize;
    private int _codeSize;
    private int _codeMask;
    private int _nextCode;
    private int _previousCode;
    private uint _bits;
    private int _bitCount;
    private int _pendingStart;
    private int _pendingLength;
    private int _bufferedCode; // the code whose whole string is in the string buffer, or -1

    /// <summary>Allocates the code table.</summary>
    /// <exception cref="ImageResourceLimitException">The table exceeds the live-allocation limit.</exception>
    public GifLzwDecoder(AllocationScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _state = scope.Rent(StateLength, AllocationKind.DecoderState, clear: false);
    }

    /// <summary>Gets a value indicating whether the end code was read.</summary>
    public bool IsEnded { get; private set; }

    /// <summary>Prepares the decoder for a new image datastream.</summary>
    /// <param name="minimumCodeSize">The LZW minimum code size of the image (1 to 11; validated by the walker).</param>
    public void Reset(int minimumCodeSize)
    {
        if (minimumCodeSize is < 1 or > 11)
            throw new ArgumentOutOfRangeException(nameof(minimumCodeSize), minimumCodeSize, "The LZW minimum code size must be 1 to 11.");

        _minimumCodeSize = minimumCodeSize;
        _clearCode = 1 << minimumCodeSize;
        _endCode = _clearCode + 1;
        _bits = 0;
        _bitCount = 0;
        _pendingStart = 0;
        _pendingLength = 0;
        IsEnded = false;

        // Literal codes are one-byte strings: their chunk is the index itself
        var state = GetState();
        var entries = GetEntries(state);
        var chunks = GetChunks(state);
        var literals = Math.Min(_clearCode, byte.MaxValue + 1);
        for (var code = 0; code < literals; code++)
        {
            entries[code] = ((uint)code << FirstIndexShift) | (1 << LengthShift);
            chunks[code] = (uint)code;
        }

        entries[literals..(_endCode + 1)].Clear();
        ResetTable();
    }

    /// <summary>
    /// Decodes color indices into <paramref name="output"/> until it is full, the input is exhausted, or the end code is read.
    /// Consumed input bytes are removed from <paramref name="input"/> (all of it once the end code was read).
    /// </summary>
    /// <returns>The number of indices written.</returns>
    /// <exception cref="InvalidImageContentException">The stream contains an invalid code.</exception>
    public int Decode(ref ReadOnlySpan<byte> input, scoped Span<byte> output)
    {
        if (IsEnded)
        {
            input = default;
            return 0;
        }

        var buffer = GetState().Slice(StringOffset, MaxCodes);
        var written = 0;

        // The rest of a string that did not fit in the previous output buffer
        if (_pendingLength > 0)
        {
            written = Math.Min(_pendingLength, output.Length);
            buffer.Slice(_pendingStart, written).CopyTo(output);
            _pendingStart += written;
            _pendingLength -= written;
        }

        var offset = 0;
        while (written < output.Length)
        {
            DecodeStrings(input, ref offset, output, ref written);
            if (written == output.Length || !DecodeCode(input, ref offset, output, ref written))
                break;
        }

        input = input[offset..];
        return written;
    }

    /// <summary>
    /// Reads what follows the last pixel of the image: nothing more is decoded, as browsers do. The codes that follow (an end
    /// code, clear codes, data codes or the rest of a string longer than the image) and the further sub-blocks are ignored.
    /// </summary>
    public void ReadTrailer(ref ReadOnlySpan<byte> input)
    {
        IsEnded = true;
        _pendingLength = 0;
        input = default;
    }

    public void Dispose()
    {
        _state?.Dispose();
        _state = null;
    }

    /// <summary>
    /// Decodes the codes of strings while nothing needs a special case: stops, before the code, at a clear code, an end code or
    /// an invalid code, when fewer than 4 input bytes are left, or when the string may not fit in the output. Every one of
    /// them is then decoded by <see cref="DecodeCode"/>, which gives the same result for the other codes.
    /// </summary>
    /// <remarks>
    /// The codes are read at their bit position, so that the next code only depends on the size of this one, and the literals
    /// are strings like the others: the branches left are the ones that a real image predicts well.
    /// </remarks>
    private void DecodeStrings(ReadOnlySpan<byte> input, ref int offset, Span<byte> output, ref int outputOffset)
    {
        // The bits that are not consumed yet must come from the last byte read of this input
        if (_previousCode < 0 || _bitCount > Math.Min(offset, 1) * 8 || input.Length < sizeof(uint))
            return;

        var state = GetState();
        ref var source = ref unsafe(MemoryMarshal.GetReference(input));
        ref var target = ref unsafe(MemoryMarshal.GetReference(output));
        ref var entries = ref unsafe(MemoryMarshal.GetReference(GetEntries(state)));
        ref var chunks = ref unsafe(MemoryMarshal.GetReference(GetChunks(state)));
        var position = (offset * 8L) - _bitCount;
        var positionEnd = (input.Length - sizeof(uint) + 1) * 8L;
        var written = outputOffset;
        var codeSize = _codeSize;
        var codeMask = (uint)_codeMask;
        var next = (uint)_nextCode;
        var previous = (uint)_previousCode;

        // Codes have at most 12 bits, so every index of the tables is below MaxCodes
        var previousEntry = unsafe(Unsafe.Add(ref entries, previous));
        var previousChunk = unsafe(Unsafe.Add(ref chunks, previous));
        while (position < positionEnd)
        {
            var bits = unsafe(Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref source, (nint)(position >> 3))));
            if (!BitConverter.IsLittleEndian)
            {
                bits = BinaryPrimitives.ReverseEndianness(bits);
            }

            var code = (bits >> (int)(position & 7)) & codeMask;
            uint entry;
            if (code < next)
            {
                entry = unsafe(Unsafe.Add(ref entries, code));
                if (entry == 0)
                    break;
            }
            else if (code == next)
            {
                // KwKwK: the string of the previous code followed by its own first index, which is the entry added below. The next
                // code is a code, so the table is not full
                entry = previousEntry;
            }
            else
            {
                break;
            }

            if (next < MaxCodes)
            {
                // The string of the previous code followed by the first index of this one: the index extends the chunk of the
                // previous code, or starts a chunk after it when that chunk is full. The code only exists once next is incremented
                var chunkCount = (int)(previousEntry >> LengthShift) & (ChunkLength - 1);
                var nextChunk = (chunkCount == 0 ? 0 : previousChunk) | ((entry >> FirstIndexShift) << (chunkCount * 8));
                var nextEntry = (chunkCount == 0 ? (previousEntry & ~HeadMask) | previous : previousEntry) + (1 << LengthShift);
                unsafe
                {
                    Unsafe.Add(ref entries, next) = nextEntry;
                    Unsafe.Add(ref chunks, next) = nextChunk;
                }

                if (code == next)
                {
                    entry = nextEntry;
                }
            }

            // Whole chunks are written: up to 3 indices after the string are overwritten (they are not written yet)
            var length = (int)(entry >> LengthShift) & (MaxCodes - 1);
            if (length + (ChunkLength - 1) > output.Length - written)
                break;

            var chunk = unsafe(Unsafe.Add(ref chunks, code));
            if (code == next && length > Vector128<byte>.Count && length <= written)
            {
                // KwKwK, in the runs of a color or of a pattern: the previous string is just before in the output, and its first
                // index, which ends this one, is the first that is copied. No call here: it would spill the state of the loop
                ref var destination = ref unsafe(Unsafe.Add(ref target, written));
                ref var repeated = ref unsafe(Unsafe.Subtract(ref destination, length - 1));
                var last = length - Vector128<byte>.Count;
                for (var i = 0; i < last; i += Vector128<byte>.Count)
                {
                    unsafe { Vector128.LoadUnsafe(ref repeated, (nuint)i).StoreUnsafe(ref destination, (nuint)i); }
                }

                unsafe { Vector128.LoadUnsafe(ref repeated, (nuint)last).StoreUnsafe(ref destination, (nuint)last); }
            }
            else
            {
                WriteString(ref entries, ref chunks, ref target, written, entry, chunk, length);
            }

            written += length;
            position += codeSize;
            previous = code;
            previousEntry = entry;
            previousChunk = chunk;
            if (next < MaxCodes)
            {
                next++;
                if (next > codeMask && codeSize < MaxCodeSize)
                {
                    codeSize++;
                    codeMask = (codeMask << 1) | 1;
                }
            }
        }

        outputOffset = written;
        offset = (int)((position + 7) >> 3);
        _bitCount = (int)((offset * 8L) - position);
        _bits = _bitCount == 0 ? 0 : (uint)input[offset - 1] >> (8 - _bitCount);
        _codeSize = codeSize;
        _codeMask = (int)codeMask;
        _nextCode = (int)next;
        _previousCode = (int)previous;
    }

    /// <summary>Decodes one code, whatever it is. The end of a string longer than the output is kept for the next call.</summary>
    /// <returns><see langword="false"/> when the input is exhausted or the end code was read.</returns>
    private bool DecodeCode(ReadOnlySpan<byte> input, ref int offset, Span<byte> output, ref int written)
    {
        while (_bitCount < _codeSize)
        {
            if (offset == input.Length)
                return false;

            _bits |= (uint)input[offset++] << _bitCount;
            _bitCount += 8;
        }

        var code = (int)(_bits & (uint)_codeMask);
        _bits >>= _codeSize;
        _bitCount -= _codeSize;
        if (code == _clearCode)
        {
            ResetTable();
            return true;
        }

        if (code == _endCode)
        {
            IsEnded = true;
            offset = input.Length; // padding bits and later sub-blocks are ignored
            return false;
        }

        var previous = _previousCode;
        if (previous < 0)
        {
            // First code after a clear (or at the start of the stream): the table holds only the literals
            if (code > _endCode)
                throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The GIF LZW code {code} follows a clear code but is not a color index."));

            if (code > byte.MaxValue)
                throw InvalidIndex(code);

            output[written++] = (byte)code;
            _previousCode = code;
            GrowCodeSize(); // a minimum code size of 1 starts with a full 2-bit code space
            return true;
        }

        if (code < _clearCode && code > byte.MaxValue)
            throw InvalidIndex(code);

        if (code > _nextCode || code == MaxCodes)
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The GIF LZW code {code} is not defined (the next table code is {_nextCode})."));

        var state = GetState();
        var entries = GetEntries(state);
        var chunks = GetChunks(state);
        var extendsBuffer = code == _nextCode && previous == _bufferedCode;
        if (_nextCode < MaxCodes)
        {
            // The string of the previous code followed by the first index of this one (of the previous one for the KwKwK case)
            var previousEntry = entries[previous];
            var first = entries[code == _nextCode ? previous : code] >> FirstIndexShift;
            var chunkCount = (int)(previousEntry >> LengthShift) & (ChunkLength - 1);
            if (chunkCount == 0)
            {
                chunks[_nextCode] = first;
                entries[_nextCode] = ((previousEntry & ~HeadMask) | (uint)previous) + (1 << LengthShift);
            }
            else
            {
                chunks[_nextCode] = chunks[previous] | (first << (chunkCount * 8));
                entries[_nextCode] = previousEntry + (1 << LengthShift);
            }

            _nextCode++;
            GrowCodeSize();
        }

        _previousCode = code;

        // The string is expanded in the buffer, whose length is a multiple of the length of a chunk
        var entry = entries[code];
        var length = (int)(entry >> LengthShift) & (MaxCodes - 1);
        var buffer = state.Slice(StringOffset, MaxCodes);
        if (extendsBuffer)
        {
            // KwKwK after a string that is still there (runs longer than a row): only the last index is missing
            buffer[length - 1] = (byte)(entry >> FirstIndexShift);
        }
        else
        {
            var current = code;
            for (var end = (length - 1) & ~(ChunkLength - 1); end >= 0; end -= ChunkLength)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(buffer[end..], chunks[current]);
                current = (int)(entries[current] & HeadMask);
            }
        }

        _bufferedCode = code;
        var count = Math.Min(length, output.Length - written);
        buffer[..count].CopyTo(output[written..]);
        written += count;
        _pendingStart = count;
        _pendingLength = length - count;
        return true;
    }

    /// <summary>Writes the chunks of a string: up to 3 indices after it are overwritten.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteString(ref uint entries, ref uint chunks, ref byte target, int offset, uint entry, uint lastChunk, int length)
    {
        // The chunk before the last one is written without testing whether there is one: the last chunk then overwrites it
        var head = entry & HeadMask;
        var end = (length - 1) & ~(ChunkLength - 1);
        WriteChunk(ref target, offset + Math.Max(end - ChunkLength, 0), unsafe(Unsafe.Add(ref chunks, head)));
        WriteChunk(ref target, offset + end, lastChunk);
        for (end -= 2 * ChunkLength; end >= 0; end -= ChunkLength)
        {
            head = unsafe(Unsafe.Add(ref entries, head)) & HeadMask;
            WriteChunk(ref target, offset + end, unsafe(Unsafe.Add(ref chunks, head)));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteChunk(ref byte target, int offset, uint chunk)
    {
        if (!BitConverter.IsLittleEndian)
        {
            chunk = BinaryPrimitives.ReverseEndianness(chunk);
        }

        unsafe { Unsafe.WriteUnaligned(ref Unsafe.Add(ref target, offset), chunk); }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void GrowCodeSize()
    {
        if (_nextCode >= 1 << _codeSize && _codeSize < MaxCodeSize)
        {
            _codeSize++;
            _codeMask = (1 << _codeSize) - 1;
        }
    }

    private void ResetTable()
    {
        _codeSize = _minimumCodeSize + 1;
        _codeMask = (1 << _codeSize) - 1;
        _nextCode = _endCode + 1;
        _previousCode = -1;
        _bufferedCode = -1;
    }

    private Span<byte> GetState() => (_state ?? throw new ObjectDisposedException(nameof(GifLzwDecoder))).RawBuffer.AsSpan(0, StateLength);

    private static Span<uint> GetEntries(Span<byte> state) => unsafe(MemoryMarshal.Cast<byte, uint>(state[..ChunkOffset]));

    private static Span<uint> GetChunks(Span<byte> state) => unsafe(MemoryMarshal.Cast<byte, uint>(state[ChunkOffset..StringOffset]));

    private static InvalidImageContentException InvalidIndex(int index) => Invalid(string.Create(CultureInfo.InvariantCulture, $"The GIF color index {index} is outside the largest color table (256 entries)."));

    private static InvalidImageContentException Invalid(string message) => new(message, ImageFormat.Gif);
}
