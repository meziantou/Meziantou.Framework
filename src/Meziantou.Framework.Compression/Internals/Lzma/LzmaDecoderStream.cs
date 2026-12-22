// A port of the LZMA decoder of the LZMA SDK by Igor Pavlov, and of xz-utils (liblzma), which are in the public domain.
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// Decodes a raw LZMA stream (the data of the 7z and zip LZMA methods, of the .lzma and .lz formats). The data ends after
/// <c>outputLength</c> bytes, or at the end marker when the length is unknown (-1). With a known length, an end marker right
/// after the data is accepted (zip LZMA with the EOS flag) and is not read, unless <see cref="TryReadEndMarker"/> is called.
/// </summary>
internal sealed class LzmaDecoderStream : LzmaInputDecoderStream
{
    private readonly bool _ownsInput;
    private readonly LzmaDecoder _decoder;
    private readonly long _outputLength;
    private long _produced;
    private int _pending;
    private bool _initialized;
    private bool _finished;
    private bool _disposed;

    /// <param name="input">The compressed data.</param>
    /// <param name="properties">The 5-byte LZMA properties: the lc/lp/pb byte, then the dictionary size (little-endian).</param>
    /// <param name="outputLength">The length of the decompressed data, or -1 to decode until the end marker.</param>
    /// <param name="leaveOpen">Whether to leave <paramref name="input"/> open when the stream is disposed.</param>
    /// <param name="maxMemoryUsage">The number of bytes the decoder may allocate for its window.</param>
    public LzmaDecoderStream(Stream input, ReadOnlySpan<byte> properties, long outputLength, bool leaveOpen, long maxMemoryUsage = long.MaxValue)
        : this(input, ParseProperties(input, properties), outputLength, leaveOpen, maxMemoryUsage)
    {
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The stream owns the buffer")]
    private LzmaDecoderStream(Stream input, (int Lc, int Lp, int Pb, uint DictionarySize) properties, long outputLength, bool leaveOpen, long maxMemoryUsage)
        : this(new LzmaInputBuffer(input, leaveOpen), properties.Lc, properties.Lp, properties.Pb, properties.DictionarySize, outputLength, maxMemoryUsage)
    {
        _ownsInput = true;
    }

    /// <summary>Decodes the LZMA data at the position of a buffer that the caller owns (the .lzma and .lz readers).</summary>
    internal LzmaDecoderStream(LzmaInputBuffer input, int lc, int lp, int pb, uint dictionarySize, long outputLength, long maxMemoryUsage)
        : base(input)
    {
        _outputLength = outputLength;
        _decoder = new LzmaDecoder(dictionarySize, outputLength, maxMemoryUsage);
        _decoder.SetProperties(lc, lp, pb);
        _decoder.ResetState();
    }

    public override long Length => _outputLength >= 0 ? _outputLength : throw new NotSupportedException();

    private static (int Lc, int Lp, int Pb, uint DictionarySize) ParseProperties(Stream input, ReadOnlySpan<byte> properties)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (properties.Length < 5)
            throw new InvalidDataException("The LZMA properties are too short.");

        if (!LzmaDecoder.TryDecodeProperties(properties[0], out var lc, out var lp, out var pb))
            throw new InvalidDataException("The LZMA properties are invalid.");

        return (lc, lp, pb, BinaryPrimitives.ReadUInt32LittleEndian(properties[1..]));
    }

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
                _produced += count;
                return count;
            }

            if (_finished)
                return 0;

            if (_outputLength >= 0 && _produced >= _outputLength)
            {
                _finished = true;
                return 0;
            }

            if (!TryInitialize() || !TryDecodeSome(buffer.Length))
                return NeedsInput;
        }
    }

    /// <summary>
    /// Reads the end marker that may follow the data when their length is known. All the data must have been read. The input is
    /// then after the last byte of the LZMA data.
    /// </summary>
    /// <returns><see langword="false"/> when the input must be filled first.</returns>
    /// <exception cref="InvalidDataException">The LZMA data continues after its declared length.</exception>
    internal bool TryReadEndMarker()
    {
        if (!TryInitialize())
            return false;

        if (_outputLength < 0 || _decoder.IsRangeDecoderFinished)
            return true;

        MakeRoom();
        if (!_decoder.HasPendingMatch)
        {
            if (!_decoder.IsNextSymbolComplete(Input.AvailableSpan) && !Input.IsBuffered(Input.Available + 1))
                return false;

            var position = Input.Position;
            if (_decoder.Decode(Input.Buffer, ref position, position, _decoder.WindowPosition + 1) && position <= Input.End)
            {
                Input.Position = position;
                if (_decoder.IsRangeDecoderFinished)
                    return true;
            }
        }

        throw new InvalidDataException("The LZMA data continues after its declared length.");
    }

    private bool TryInitialize()
    {
        if (!_initialized)
        {
            if (!Input.IsBuffered(5))
                return false;

            if (Input.Available < 5)
                throw new InvalidDataException("Unexpected end of data.");

            var position = Input.Position;
            _decoder.InitializeRangeDecoder(Input.Buffer, ref position);
            Input.Position = position;
            _initialized = true;
        }

        return true;
    }

    private void MakeRoom()
    {
        if (_decoder.WindowPosition == _decoder.WindowCapacity)
        {
            _decoder.MakeRoom();
            _pending = _decoder.WindowPosition;
        }
    }

    /// <summary>Decodes at least 1 symbol, or returns <see langword="false"/> when the buffered input does not contain a whole symbol.</summary>
    private bool TryDecodeSome(int requested)
    {
        MakeRoom();
        var start = _decoder.WindowPosition;
        long limit = Math.Min(_decoder.WindowCapacity, start + (long)Math.Max(requested, 1 << 16));
        if (_outputLength >= 0)
        {
            limit = Math.Min(limit, start + (_outputLength - _produced));
        }

        var endMarker = false;
        if (Input.Available >= LzmaInputBuffer.Padding)
        {
            // The symbols that start before the padding are complete
            var position = Input.Position;
            endMarker = _decoder.Decode(Input.Buffer, ref position, Input.End - LzmaInputBuffer.Padding, (int)limit);
            Input.Position = position;
        }
        else
        {
            // Close to the end of the buffered data, a symbol is decoded only when all its bytes are there. Waiting for more
            // input would block the symbols that are complete.
            while (!endMarker)
            {
                var position = Input.Position;
                if (_decoder.HasPendingMatch)
                {
                    _decoder.Decode(Input.Buffer, ref position, inputLimit: -1, (int)limit);
                }

                if (_decoder.WindowPosition >= limit)
                    break;

                if (!_decoder.IsNextSymbolComplete(Input.AvailableSpan))
                {
                    if (_decoder.WindowPosition > start)
                        break;

                    if (!Input.IsBuffered(Input.Available + 1))
                        return false;

                    throw new InvalidDataException("Unexpected end of data.");
                }

                endMarker = _decoder.Decode(Input.Buffer, ref position, position, _decoder.WindowPosition + 1);
                Input.Position = position;
            }
        }

        if (endMarker)
        {
            if (_outputLength >= 0 && _produced + (_decoder.WindowPosition - _pending) != _outputLength)
                throw new InvalidDataException("The LZMA data ends before the declared length.");

            _finished = true;
        }

        return true;
    }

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
