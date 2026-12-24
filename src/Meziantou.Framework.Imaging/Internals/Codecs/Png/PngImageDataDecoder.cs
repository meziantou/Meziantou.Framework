namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Decodes the image datastream of one PNG image (the concatenated <c>IDAT</c> data, or the <c>fdAT</c> data of an APNG
/// frame) incrementally: zlib inflation of the pushed compressed pieces, scanline reconstruction (all filters), Adam7
/// pass geometry (empty passes have no scanline), and expansion to source pixels (<see cref="PngSampleFormat"/>).
/// </summary>
/// <remarks>
/// <para>
/// Push-model use: <see cref="Feed"/> copies a bounded piece of compressed data, then <see cref="TryReadRow"/> returns the
/// reconstructed rows that piece completes, until the inflater starves; finally <see cref="Complete"/> validates the end of
/// the datastream. The image data of an Apple CgBI file (<see cref="PngSampleFormat.IsAppleCgbi"/>) is a raw deflate
/// datastream instead of a zlib one: it has no header and no Adler-32 trailer (<see cref="PngZlibInflater"/> inflates
/// both). Memory is bounded by two scanlines, one expanded row (none when the scanline
/// bytes already are the source pixels), one compressed piece and the window of the inflater (the data of the image and
/// 1 KiB, at most 96 KiB: <see cref="PngZlibInflater.GetWindowLength"/>), whatever the image or chunk sizes (the scanlines
/// and the row are those of the widest pass that is decoded); every buffer is charged to the operation scope as decoder
/// state. The two scanline buffers are swapped after each row instead of being copied. The scanlines are copied from the
/// window of the inflater, which decodes until it is full.
/// </para>
/// <para>
/// Validation (every failure is <see cref="InvalidImageContentException"/>): invalid zlib data (header, deflate blocks,
/// Adler-32 mismatch), an invalid filter type, an out-of-range palette index, decompressed data longer than the image
/// (checked as soon as the last scanline is complete, so the expansion is bounded by the image size), data shorter than the
/// image, a datastream that does not end (truncated: no final block or no Adler-32 trailer), and bytes after its end
/// (<see cref="PngZlibInflater"/> knows where the deflate data ends).
/// </para>
/// <para>
/// Lenient decoding (<see cref="ImageCodecContext.IsLenient"/>, zlib datastreams only) ignores the data after the image, as
/// libpng, FFmpeg, Apple ImageIO and the browsers do: the bytes after the end of the datastream are skipped, and the data
/// longer than the image is decompressed to check that the datastream is valid up to its checksum (libpng rejects a
/// truncated one and FFmpeg a corrupted one), and charged to the work of the input.
/// </para>
/// <para>
/// Scaled decoding: an Adam7 datastream decoded at 1/2, 1/4 or 1/8 of its size stops after the first passes, which hold
/// the pixel at the top left of each block of that many pixels a side (<see cref="PngInterlace.GetPassCountForScale"/>), and
/// gives the rows of the reduced image. Nothing after these passes is inflated: the data that follows them is neither
/// decompressed nor validated, and the checksum of the datastream is not checked.
/// </para>
/// </remarks>
internal sealed class PngImageDataDecoder : IDisposable
{
    private const int FeedCapacity = 32 * 1024;

    /// <summary>An output limit that no datastream reaches.</summary>
    private const long UnlimitedOutput = long.MaxValue / 2;

    private readonly ImageCodecContext _context;
    private readonly PngSampleFormat _format;
    private readonly int _width;
    private readonly int _height;
    private readonly bool _interlaced;
    private readonly int _passCount;
    private readonly int _scaleDenominator;
    private readonly bool _isPartial;
    private readonly bool _ignoresExtraData;
    private readonly long _totalScanlines;
    private PooledBuffer? _scanlineBuffer;
    private PooledBuffer? _previousBuffer;
    private PooledBuffer? _pixelBuffer;
    private PooledBuffer? _feedBuffer;
    private PooledBuffer? _window;
    private PooledBuffer? _extraDataWindow;
    private PngZlibInflater? _inflater;

    private int _pass = -1;
    private int _passWidth;
    private int _passHeight;
    private int _passRow;
    private int _scanlineLength;
    private int _filled;
    private long _decodedScanlines;
    private bool _done;
    private bool _firstScanlineOfPass;

    /// <summary>Creates the decoder of one image.</summary>
    /// <param name="context">The per-input context (allocation scope, cancellation).</param>
    /// <param name="format">The sample layout.</param>
    /// <param name="width">The image width (the canvas, or an APNG frame region).</param>
    /// <param name="height">The image height.</param>
    /// <param name="interlaced">Whether the datastream is Adam7-interlaced.</param>
    /// <param name="scaleDenominator">
    /// The factor by which the image is reduced: 1, or 2, 4 or 8 for an interlaced datastream, whose first passes alone are
    /// then decoded. The rows are those of the reduced image.
    /// </param>
    /// <exception cref="ImageResourceLimitException">The working buffers exceed the allocation limit.</exception>
    public PngImageDataDecoder(ImageCodecContext context, PngSampleFormat format, int width, int height, bool interlaced, int scaleDenominator = 1)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(format);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        _context = context;
        _format = format;
        _width = width;
        _height = height;
        if (scaleDenominator != 1 && !interlaced)
            throw new ArgumentOutOfRangeException(nameof(scaleDenominator), scaleDenominator, "Only an interlaced PNG image is decoded at a reduced size.");

        _interlaced = interlaced;
        _scaleDenominator = scaleDenominator;
        _passCount = interlaced ? PngInterlace.GetPassCountForScale(scaleDenominator) : 1;
        _ignoresExtraData = context.IsLenient && !format.IsAppleCgbi;
        _isPartial = _passCount < (interlaced ? PngInterlace.PassCount : 1);
        var widestPass = 0;
        var dataLength = 0L;
        for (var pass = 0; pass < _passCount; pass++)
        {
            var (passWidth, passHeight) = GetPassSize(pass);
            if (passWidth > 0)
            {
                _totalScanlines += passHeight;
                dataLength += passHeight * (format.GetScanlineLength(passWidth) + 1);
                widestPass = Math.Max(widestPass, passWidth);
            }
        }

        // The widest scanline is the full width when every pass is decoded (non-interlaced, or Adam7 pass 7 / pass 6)
        var scanlineLength = format.GetScanlineLength(widestPass) + 1;
        var pixelLength = (long)widestPass * format.SourceBytesPerPixel;
        if (scanlineLength > CheckedSizes.MaxBufferLength || pixelLength > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(context.Limits);

        var scope = context.Scope;
        try
        {
            _scanlineBuffer = scope.Rent((int)scanlineLength, AllocationKind.DecoderState, clear: false);
            _previousBuffer = scope.Rent((int)scanlineLength, AllocationKind.DecoderState, clear: false);
            if (!format.IsIdentity)
            {
                _pixelBuffer = scope.Rent((int)pixelLength, AllocationKind.DecoderState, clear: false);
            }

            _feedBuffer = scope.Rent(FeedCapacity, AllocationKind.DecoderState, clear: false);
            // The data of the image, and one byte more that shows that the data is longer (the data after the passes of a
            // reduced image is not decoded)
            var outputLimit = _isPartial ? dataLength : dataLength + 1;
            _window = scope.Rent(PngZlibInflater.GetWindowLength(outputLimit), AllocationKind.DecoderState, clear: false);
            _inflater = _ignoresExtraData && !_isPartial
                ? new PngZlibInflater(_feedBuffer.RawBuffer, _window.RawBuffer, UnlimitedOutput, rawDeflate: false, rentWindow: RentExtraDataWindow)
                : new PngZlibInflater(_feedBuffer.RawBuffer, _window.RawBuffer, outputLimit, format.IsAppleCgbi);
        }
        catch
        {
            Dispose();
            throw;
        }

        StartNextPass();
    }

    /// <summary>Gets the number of scanlines of the datastream (Adam7: every non-empty pass).</summary>
    public long TotalScanlines => _totalScanlines;

    /// <summary>Gets a value indicating whether every scanline that is decoded was decoded.</summary>
    public bool IsComplete => _done;

    /// <summary>
    /// Gets the pass whose scanlines are being decoded (0 when the datastream is not interlaced; the number of passes
    /// once every scanline was decoded), and the number of its rows that were read.
    /// </summary>
    public (int Pass, int Rows) Progress => _done ? (_passCount, 0) : (_pass, _passRow);

    /// <summary>Copies the next piece of compressed data. Call <see cref="TryReadRow"/> until it returns <see langword="false"/> before the next call.</summary>
    /// <returns>The number of bytes taken (at most an internal bound); feed the rest afterward.</returns>
    public int Feed(ReadOnlySpan<byte> compressed)
    {
        var inflater = _inflater ?? throw new ObjectDisposedException(nameof(PngImageDataDecoder));

        // The passes after those of a reduced image are not decoded: their data is skipped
        if (_done && _isPartial)
            return compressed.Length;

        // Lenient: the bytes after the end of the datastream are skipped
        if (_done && _ignoresExtraData && inflater.IsEnded)
            return compressed.Length;

        // A finished inflater stops reading its source: unread bytes follow the end of the zlib datastream
        if (inflater.Available != 0)
        {
            throw _done
                ? Invalid("The PNG image data has extra bytes after the end of its zlib datastream.")
                : Invalid(string.Create(CultureInfo.InvariantCulture, $"The zlib datastream of the PNG image data ends after {_decodedScanlines} of {_totalScanlines} scanlines."));
        }

        return inflater.Push(compressed);
    }

    /// <summary>Reconstructs the next row whose scanline is complete in the data fed so far.</summary>
    /// <param name="row">The row: valid until the next call.</param>
    /// <returns><see langword="false"/> when more compressed data is needed, or when every scanline was decoded.</returns>
    /// <exception cref="InvalidImageContentException">The datastream is invalid or longer than the image.</exception>
    public bool TryReadRow(out PngDecodedRow row)
    {
        var inflater = _inflater ?? throw new ObjectDisposedException(nameof(PngImageDataDecoder));
        row = default;
        if (_done)
        {
            if (!_isPartial)
            {
                EnsureNoExtraData();
            }

            return false;
        }

        var scanline = _scanlineBuffer!.RawBuffer.AsSpan(0, _scanlineLength);
        while (_filled < _scanlineLength)
        {
            // Never past the scanline: what follows the image is checked once every scanline was read (EnsureNoExtraData)
            var inflated = inflater.Inflate(_scanlineLength - _filled);
            if (inflated.IsEmpty)
                return false;

            inflated.CopyTo(scanline[_filled..]);
            _filled += inflated.Length;
        }

        _context.CancellationToken.ThrowIfCancellationRequested();
        var data = scanline[1..];
        if (_firstScanlineOfPass)
        {
            // The row above the first scanline of a pass is zero. Cleared here, not when the pass starts: the last row of
            // the previous pass may still be referenced by the caller
            _previousBuffer!.RawBuffer.AsSpan(0, _scanlineLength).Clear();
            _firstScanlineOfPass = false;
        }

        PngFilters.Unfilter(scanline[0], data, _previousBuffer!.RawBuffer.AsSpan(1), _format.FilterBytesPerPixel);
        ReadOnlySpan<byte> pixels = data;
        if (_pixelBuffer is { } pixelBuffer)
        {
            var expanded = pixelBuffer.RawBuffer.AsSpan(0, _passWidth * _format.SourceBytesPerPixel);
            _format.Expand(data, _passWidth, expanded);
            pixels = expanded;
        }

        // The reconstructed scanline becomes the previous one (both buffers keep the filter byte slot); it stays untouched
        // until the scanline after the next one, so the row may reference it
        (_scanlineBuffer, _previousBuffer) = (_previousBuffer, _scanlineBuffer);

        // The origin and the steps of the passes of a reduced image are multiples of its scale
        var (x0, y0, dx, dy) = _interlaced ? PngInterlace.GetPass(_pass) : (0, 0, 1, 1);
        var scale = _scaleDenominator;
        row = new PngDecodedRow((y0 + (_passRow * dy)) / scale, x0 / scale, dx / scale, _passWidth, pixels);
        _filled = 0;
        _decodedScanlines++;
        _passRow++;
        if (_passRow == _passHeight)
        {
            StartNextPass();
        }

        return true;
    }

    /// <summary>Validates the end of the datastream once all its compressed data was fed and its rows read.</summary>
    /// <exception cref="InvalidImageContentException">The data is shorter or longer than the image, or the zlib datastream is truncated or followed by extra data.</exception>
    public void Complete()
    {
        ObjectDisposedException.ThrowIf(_inflater is null, this);

        if (!_done)
        {
            // Rows complete in the data fed so far are read first by the caller; nothing else can be produced
            throw Invalid(string.Create(CultureInfo.InvariantCulture, $"The PNG image data ends after {_decodedScanlines} of {_totalScanlines} scanlines (truncated or too short zlib datastream)."));
        }

        // The data after the passes of a reduced image is not decompressed: its end cannot be checked
        if (_isPartial)
            return;

        EnsureNoExtraData();
        _inflater.Complete();
    }

    public void Dispose()
    {
        _inflater?.Dispose();
        _inflater = null;
        _feedBuffer?.Dispose();
        _feedBuffer = null;
        _window?.Dispose();
        _window = null;
        _extraDataWindow?.Dispose();
        _extraDataWindow = null;
        _pixelBuffer?.Dispose();
        _pixelBuffer = null;
        _previousBuffer?.Dispose();
        _previousBuffer = null;
        _scanlineBuffer?.Dispose();
        _scanlineBuffer = null;
    }

    private static InvalidImageContentException Invalid(string message, Exception? innerException = null) => new(message, ImageFormat.Png, innerException);

    private (int Width, int Height) GetPassSize(int pass) => _interlaced ? PngInterlace.GetPassSize(_width, _height, pass) : (_width, _height);

    private void StartNextPass()
    {
        while (++_pass < _passCount)
        {
            (_passWidth, _passHeight) = GetPassSize(_pass);
            if (_passWidth == 0)
                continue; // empty pass: no scanline at all, not even filter bytes

            _passRow = 0;
            _scanlineLength = (int)(_format.GetScanlineLength(_passWidth) + 1);
            _firstScanlineOfPass = true;
            return;
        }

        _done = true;
    }

    private byte[] RentExtraDataWindow(int length)
    {
        _extraDataWindow = _context.Scope.Rent(length, AllocationKind.DecoderState, clear: false);
        return _extraDataWindow.RawBuffer;
    }

    private void EnsureNoExtraData()
    {
        if (_ignoresExtraData)
        {
            // About a nanosecond per byte: a few compressed bytes can give a lot of data
            int count;
            while ((count = _inflater!.Inflate(int.MaxValue).Length) != 0)
            {
                _context.CancellationToken.ThrowIfCancellationRequested();
                _context.Tracker.Work.Charge(count);
            }

            return;
        }

        // The image is complete: the zlib datastream may only end (Adler-32 trailer), never produce more bytes
        if (!_inflater!.Inflate(1).IsEmpty)
            throw Invalid("The PNG image data decompresses to more bytes than the image needs.");

        // A finished inflater stops reading its source: unread pushed bytes follow the end of the zlib datastream
        if (_inflater.Available != 0)
            throw Invalid("The PNG image data has extra bytes after the end of its zlib datastream.");
    }
}
