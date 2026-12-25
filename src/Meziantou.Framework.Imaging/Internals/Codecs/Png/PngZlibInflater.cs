using Meziantou.Framework.Hashing;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Inflates the image datastream of a PNG image for <see cref="PngImageDataDecoder"/>: a zlib datastream, or the raw
/// deflate datastream of an Apple CgBI file (no header, no Adler-32 trailer), pushed in bounded pieces. <see cref="PsdStructureParser"/> inflates the ZIP-compressed
/// image data of PSD files with it.
/// </summary>
/// <remarks>
/// <para>
/// Push-model use: <see cref="Push"/> copies a piece of compressed data, then <see cref="Inflate"/> decompresses until it
/// returns no byte (more data is needed, or the datastream ended); a piece is pushed only once the previous one was read
/// (<see cref="Available"/> is 0). Once the datastream ended, its bytes after the end stay available, which the decoder
/// reports as extra data, and <see cref="Complete"/> checks that it did end.
/// </para>
/// <para>
/// The managed <see cref="DeflateInflater"/> decodes the deflate data into a window of the last 32 KiB and the bytes
/// decoded after them, and <see cref="Inflate"/> returns them where they are. A step of the data (a block header, a code
/// and its extra bits) that a piece holds only in part is decoded once the next piece completes it: its bytes are kept and
/// copied before the next piece, and they are not <see cref="Available"/>. The zlib header (compression method 8, a
/// window of at most 32 KiB, no preset dictionary, check bits) and the Adler-32 trailer are read here; the decoder reports
/// where the deflate data ends, so the trailer is the 4 bytes that follow it, and the checksum is computed with the
/// vectorized <see cref="Adler32"/>.
/// </para>
/// </remarks>
internal sealed class PngZlibInflater : IDisposable
{
    /// <summary>The longest distance of a match: the bytes of history kept when the window slides.</summary>
    private const int HistoryLength = 32 * 1024;

    /// <summary>
    /// The smallest storage of a pushed piece: it holds the bytes kept from the previous piece, up to the length of a
    /// dynamic block header (563 bytes), and the next bytes.
    /// </summary>
    public const int MinimumBufferLength = 1024;

    /// <summary>The longest useful window: the history, and room for the bytes decoded after it.</summary>
    private const int MaximumWindowLength = HistoryLength + (64 * 1024);

    /// <summary>The most bytes decoded ahead of those returned (errors are reported that far ahead at most).</summary>
    private const int ReadAhead = 32 * 1024;

    private readonly bool _rawDeflate;
    private readonly byte[] _buffer;
    private readonly Func<int, byte[]>? _rentWindow;
    private byte[] _window;
    private readonly long _outputLimit;
    private readonly ImageFormat _format;
    private DeflateInflater? _inflater = DeflateInflater.Rent();
    private long _decoded;

    // The pushed bytes not read yet: [_offset, _length); the bytes of a step that needs more data are kept (_kept)
    private int _offset;
    private int _length;
    private bool _kept;

    // The decoded bytes not returned yet: [_pending, _windowPosition)
    private int _pending;
    private int _windowPosition;
    private Stage _stage;

    // The bytes of the zlib header or of the Adler-32 trailer read so far
    private int _fieldLength;
    private uint _field;
    private uint _adler = Adler32.Compute([]);

    /// <param name="buffer">The storage of one pushed piece (its capacity bounds each push), of <see cref="MinimumBufferLength"/> bytes at least.</param>
    /// <param name="window">
    /// The storage of the decoded bytes: at least <see cref="GetWindowLength"/> bytes for the length of the data of the
    /// image (a longer window slides less often). With <paramref name="rentWindow"/>, the output limit does not matter.
    /// </param>
    /// <param name="outputLimit">
    /// The most bytes to decode: the data of the image, and one byte more that shows that the data is longer (none when the
    /// data after it is not decoded, as for the first passes of a reduced Adam7 image).
    /// </param>
    /// <param name="rawDeflate">Whether the datastream is raw deflate data (Apple CgBI) instead of a zlib datastream.</param>
    /// <param name="format">The format of the file, for the messages of the exceptions.</param>
    /// <param name="rentWindow">
    /// Gives a longer window, of the given length at least, to a datastream that is longer than the data of the image, which
    /// is an error without it. The previous window must stay valid as long as the inflater.
    /// </param>
    public PngZlibInflater(byte[] buffer, byte[] window, long outputLimit, bool rawDeflate, ImageFormat format = ImageFormat.Png, Func<int, byte[]>? rentWindow = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(window);
        ArgumentOutOfRangeException.ThrowIfNegative(outputLimit);
        ArgumentOutOfRangeException.ThrowIfLessThan(buffer.Length, MinimumBufferLength, nameof(buffer));
        ArgumentOutOfRangeException.ThrowIfLessThan(window.Length, rentWindow is null ? GetWindowLength(outputLimit) : 1024, nameof(window));
        _buffer = buffer;
        _window = window;
        _outputLimit = outputLimit;
        _rawDeflate = rawDeflate;
        _format = format;
        _rentWindow = rentWindow;
        _stage = rawDeflate ? Stage.Deflate : Stage.Header;
        _inflater.Reset();
    }

    private enum Stage
    {
        Header,
        Deflate,
        Trailer,
        End,

        /// <summary>The output limit was reached: nothing more is decoded.</summary>
        Limit,
    }

    /// <summary>Gets the number of pushed bytes not read yet (after the end of the datastream: the bytes that follow it).</summary>
    public int Available => _kept ? 0 : _length - _offset;

    /// <summary>Gets a value indicating whether the datastream ended, its checksum included.</summary>
    public bool IsEnded => _stage == Stage.End && _pending == _windowPosition;

    /// <summary>Gets the length of the window of decoded bytes for an output limit.</summary>
    /// <param name="dataLength">The output limit (the length of the decompressed data of the image, and one byte).</param>
    /// <remarks>
    /// The window holds the data and 1 KiB more, or 32 KiB of history and 64 KiB of decoded bytes: a window that holds
    /// the data never slides, the bytes the decoder does not take before more data are decoded show that the data is
    /// longer than the image, and the decoder always has 258 bytes (a match) of room once the window returned its bytes.
    /// </remarks>
    public static int GetWindowLength(long dataLength) => (int)Math.Min(MaximumWindowLength, dataLength + 1024);

    /// <summary>Copies the next piece of compressed data; the previous piece must have been read completely.</summary>
    /// <returns>The number of bytes copied (at most the buffer capacity, less the bytes kept from the previous piece).</returns>
    public int Push(ReadOnlySpan<byte> compressed)
    {
        ObjectDisposedException.ThrowIf(_inflater is null, this);
        if (Available != 0)
            throw new InvalidOperationException("The previous compressed piece was not consumed by the inflater.");

        // The bytes of a step that the previous piece holds only in part come first
        var kept = _length - _offset;
        _buffer.AsSpan(_offset, kept).CopyTo(_buffer);
        var count = Math.Min(compressed.Length, _buffer.Length - kept);
        compressed[..count].CopyTo(_buffer.AsSpan(kept));
        _offset = 0;
        _length = kept + count;
        _kept = false;
        return count;
    }

    /// <summary>Decompresses the next bytes of the datastream.</summary>
    /// <param name="maximum">The largest number of bytes to return.</param>
    /// <returns>
    /// The decompressed bytes, valid until the next call; none when more compressed data is needed or the datastream
    /// ended.
    /// </returns>
    /// <exception cref="InvalidImageContentException">The datastream is invalid (header, deflate data or checksum).</exception>
    public ReadOnlySpan<byte> Inflate(int maximum)
    {
        var inflater = _inflater ?? throw new ObjectDisposedException(nameof(PngZlibInflater));
        while (true)
        {
            if (_pending < _windowPosition)
            {
                var count = Math.Min(maximum, _windowPosition - _pending);
                var start = _pending;
                _pending += count;
                return _window.AsSpan(start, count);
            }

            switch (_stage)
            {
                case Stage.Header:
                    if (!TryReadField(2))
                        return [];

                    if (!DeflateInflater.IsValidZlibHeader((ushort)_field))
                        throw Invalid($"The zlib header of the {FormatName} image data is invalid.");

                    (_field, _fieldLength) = (0, 0);
                    _stage = Stage.Deflate;
                    break;

                case Stage.Deflate:
                {
                    if (_kept)
                        return [];

                    // The output ends at the limit (a match may then be copied in part, nothing is decoded after it), else
                    // where a step that does not fit is decoded after a slide
                    var start = _windowPosition;
                    var end = (int)Math.Min(Math.Min(_window.Length, start + ReadAhead), start + (_outputLimit - _decoded));
                    var atLimit = start + (_outputLimit - _decoded) == end;
                    var status = inflater.Decode(_buffer.AsSpan(0, _length), ref _offset, _window.AsSpan(0, end), ref _windowPosition, partialMatches: atLimit);
                    _decoded += _windowPosition - start;
                    if (!_rawDeflate)
                    {
                        _adler = Adler32.Append(_adler, _window.AsSpan(start, _windowPosition - start));
                    }

                    switch (status)
                    {
                        case InflateStatus.Done:
                            _stage = _rawDeflate ? Stage.End : Stage.Trailer;
                            break;

                        case InflateStatus.InvalidData:
                            throw Invalid(_rawDeflate ? "The deflate datastream of the Apple CgBI image data is invalid." : $"The zlib datastream of the {FormatName} image data is invalid.");

                        case InflateStatus.NeedMoreData:
                            // The bytes left are the start of a step: they wait for the next piece
                            _kept = true;
                            break;

                        case InflateStatus.DestinationTooSmall when atLimit:
                            _stage = Stage.Limit;
                            break;

                        case InflateStatus.DestinationTooSmall when end < _window.Length:
                            // The bytes decoded ahead are returned first
                            break;

                        default:
                            // The window is full and every byte of it was returned: the last 32 KiB stay, the history of
                            // the next matches. A window that holds the data of the image has room until the data is
                            // longer than the image, which the bytes not returned yet show
                            if (start == _windowPosition)
                            {
                                if (_rentWindow is not null && _window.Length < MaximumWindowLength)
                                {
                                    var window = _rentWindow(MaximumWindowLength);
                                    _window.AsSpan(0, _windowPosition).CopyTo(window);
                                    _window = window;
                                    break;
                                }

                                if (_windowPosition < HistoryLength)
                                    throw Invalid($"The {FormatName} image data decompresses to more bytes than the image needs.");

                                _window.AsSpan(_windowPosition - HistoryLength, HistoryLength).CopyTo(_window);
                                _windowPosition = HistoryLength;
                                _pending = HistoryLength;
                            }

                            break;
                    }

                    break;
                }

                case Stage.Trailer:
                    if (!TryReadField(4))
                        return [];

                    if (_field != _adler)
                        throw Invalid($"The Adler-32 checksum of the zlib datastream of the {FormatName} image data does not match its decompressed bytes.");

                    _stage = Stage.End;
                    break;

                default:
                    return [];
            }
        }
    }

    /// <summary>Validates that the datastream ended, once all its compressed data was pushed and inflated.</summary>
    /// <exception cref="InvalidImageContentException">The datastream does not end (truncated).</exception>
    public void Complete()
    {
        ObjectDisposedException.ThrowIf(_inflater is null, this);
        if (_stage != Stage.End)
        {
            throw Invalid(_rawDeflate
                ? "The deflate datastream of the Apple CgBI image data does not end with its final block (truncated datastream)."
                : $"The {FormatName} image data does not end with the Adler-32 checksum of its zlib datastream (truncated datastream).");
        }
    }

    public void Dispose()
    {
        if (_inflater is { } inflater)
        {
            _inflater = null;
            DeflateInflater.Return(inflater);
        }
    }

    private string FormatName => ImageFormatNames.Get(_format);

    private InvalidImageContentException Invalid(string message) => new(message, _format);

    /// <summary>Reads the bytes of the header or the trailer (big-endian) until it has <paramref name="length"/> of them.</summary>
    /// <returns><see langword="false"/> when every pushed byte was read before.</returns>
    private bool TryReadField(int length)
    {
        while (_fieldLength < length)
        {
            if (_offset == _length)
                return false;

            _field = (_field << 8) | _buffer[_offset++];
            _fieldLength++;
        }

        return true;
    }
}
