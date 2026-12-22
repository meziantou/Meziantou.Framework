// A port of the LZMA2 decoder of xz-utils (liblzma) and of the LZMA SDK (Lzma2Dec.c), which are in the public domain.
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// Decodes an LZMA2 stream: a sequence of LZMA and uncompressed chunks that ends with a 0x00 control byte. The decoder
/// reads exactly the bytes of the stream, so a container can read what follows from the same <see cref="LzmaInputBuffer"/>.
/// </summary>
internal sealed class Lzma2DecoderStream : LzmaInputDecoderStream
{
    private readonly bool _ownsInput;
    private readonly LzmaDecoder _decoder;
    private int _pending;
    private int _chunkRemaining;
    private int _chunkEnd;
    private bool _chunkIsLzma;
    private bool _needDictionaryReset = true;
    private bool _needProperties = true;
    private bool _finished;
    private bool _disposed;

    /// <param name="input">The compressed data.</param>
    /// <param name="dictionaryProperty">The LZMA2 dictionary property (0 to 40).</param>
    /// <param name="leaveOpen">Whether to leave <paramref name="input"/> open when the stream is disposed.</param>
    /// <param name="maxOutputLength">The largest length of the decompressed data when it is known (the window is never larger), or -1.</param>
    /// <param name="maxMemoryUsage">The number of bytes the decoder may allocate for its window.</param>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The stream owns the buffer")]
    public Lzma2DecoderStream(Stream input, byte dictionaryProperty, bool leaveOpen, long maxOutputLength = -1, long maxMemoryUsage = long.MaxValue)
        : this(new LzmaInputBuffer(input, leaveOpen), dictionaryProperty, ownsInput: true, maxOutputLength, maxMemoryUsage)
    {
    }

    /// <summary>Decodes the LZMA2 data at the position of a buffer that the caller owns (the XZ reader).</summary>
    internal Lzma2DecoderStream(LzmaInputBuffer input, byte dictionaryProperty, bool ownsInput, long maxOutputLength, long maxMemoryUsage)
        : base(input)
    {
        _ownsInput = ownsInput;
        _decoder = new LzmaDecoder(LzmaConstants.GetLzma2DictionarySize(dictionaryProperty), maxOutputLength, maxMemoryUsage);
    }

    /// <summary>Gets a value indicating whether the end of the LZMA2 stream was read.</summary>
    internal bool IsFinished => _finished && _pending == _decoder.WindowPosition;

    internal override int Decode(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (buffer.IsEmpty)
            return 0;

        while (true)
        {
            var available = _decoder.WindowPosition - _pending;
            if (available > 0)
            {
                var count = Math.Min(available, buffer.Length);
                _decoder.Window.AsSpan(_pending, count).CopyTo(buffer);
                _pending += count;
                return count;
            }

            if (_finished)
                return 0;

            if (_chunkRemaining == 0)
            {
                if (!TryReadChunkHeader())
                    return NeedsInput;

                continue;
            }

            if (_decoder.WindowPosition == _decoder.WindowCapacity)
            {
                _decoder.MakeRoom();
                _pending = _decoder.WindowPosition;
            }

            var room = _decoder.WindowCapacity - _decoder.WindowPosition;
            if (!_chunkIsLzma)
            {
                if (!Input.IsBuffered(1))
                    return NeedsInput;

                if (Input.Available == 0)
                    throw UnexpectedEnd();

                var count = Math.Min(Math.Min(room, _chunkRemaining), Input.Available);
                _decoder.AppendUncompressed(Input.ReadExactly(count));
                _chunkRemaining -= count;
                continue;
            }

            var before = _decoder.WindowPosition;
            var limit = before + Math.Min(Math.Min(room, _chunkRemaining), Math.Max(buffer.Length, 1 << 16));
            var inputPosition = Input.Position;
            if (inputPosition > _chunkEnd)
                throw new InvalidDataException("The LZMA2 data is corrupt.");

            if (_decoder.Decode(Input.Buffer, ref inputPosition, _chunkEnd, limit))
                throw new InvalidDataException("The LZMA2 data is corrupt: an LZMA chunk contains an end marker.");

            if (inputPosition > _chunkEnd)
                throw new InvalidDataException("The LZMA2 data is corrupt: a chunk is longer than its compressed size.");

            Input.Position = inputPosition;
            _chunkRemaining -= _decoder.WindowPosition - before;
        }
    }

    /// <summary>
    /// Reads the header of the next chunk, once the buffered input contains it, and the data of the chunk when it is an LZMA
    /// chunk (64 KiB at most).
    /// </summary>
    /// <returns><see langword="false"/> when the input must be filled first.</returns>
    private bool TryReadChunkHeader()
    {
        if (_chunkIsLzma)
        {
            if (Input.Position != _chunkEnd || !_decoder.IsRangeDecoderFinished || _decoder.HasPendingMatch)
                throw new InvalidDataException("The LZMA2 data is corrupt: a chunk is shorter than its compressed size.");

            _chunkIsLzma = false;
        }

        if (!Input.IsBuffered(1))
            return false;

        if (Input.Available == 0)
            throw UnexpectedEnd();

        var control = Input.AvailableSpan[0];
        if (control == 0)
        {
            Input.Position++;
            _finished = true;
            return true;
        }

        if (control is > 2 and < 0x80)
            throw new InvalidDataException("The LZMA2 data is corrupt: the control byte is invalid.");

        // An uncompressed chunk has a size, an LZMA chunk two sizes, then the properties when they change
        var headerLength = control < 0x80 ? 3 : control < 0xC0 ? 5 : 6;
        if (!Input.IsBuffered(headerLength))
            return false;

        if (Input.Available < headerLength)
            throw UnexpectedEnd();

        var header = Input.AvailableSpan[..headerLength];
        var packedSize = 0;
        if (control >= 0x80)
        {
            packedSize = BinaryPrimitives.ReadUInt16BigEndian(header[3..]) + 1;
            if (packedSize >= 5 && !Input.IsBuffered(headerLength + packedSize))
                return false;

            if (packedSize < 5 || Input.Available < headerLength + packedSize)
                throw UnexpectedEnd();
        }

        if (control >= 0xE0 || control == 1)
        {
            _needProperties = true;
            _needDictionaryReset = false;

            // The decoded data was copied out of the window before the header is read
            _decoder.ResetDictionary();
            _pending = 0;
        }
        else if (_needDictionaryReset)
        {
            throw new InvalidDataException("The LZMA2 data is corrupt: the first chunk does not reset the dictionary.");
        }

        if (control < 0x80)
        {
            _chunkRemaining = BinaryPrimitives.ReadUInt16BigEndian(header[1..]) + 1;
            Input.Position += headerLength;
            return true;
        }

        if (control >= 0xC0)
        {
            if (!LzmaDecoder.TryDecodeProperties(header[5], out var lc, out var lp, out var pb) || lc + lp > 4)
                throw new InvalidDataException("The LZMA2 data is corrupt: the LZMA properties are invalid.");

            _decoder.SetProperties(lc, lp, pb);
            _decoder.ResetState();
            _needProperties = false;
        }
        else if (_needProperties)
        {
            throw new InvalidDataException("The LZMA2 data is corrupt: an LZMA chunk does not set the properties.");
        }
        else if (control >= 0xA0)
        {
            _decoder.ResetState();
        }

        _chunkRemaining = ((control & 0x1F) << 16) + BinaryPrimitives.ReadUInt16BigEndian(header[1..]) + 1;
        _chunkIsLzma = true;
        var position = Input.Position + headerLength;
        _chunkEnd = position + packedSize;
        _decoder.InitializeRangeDecoder(Input.Buffer, ref position);
        Input.Position = position;
        return true;
    }

    private static InvalidDataException UnexpectedEnd() => new("Unexpected end of data.");

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _decoder.Dispose();
            if (_ownsInput)
            {
                Input.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
