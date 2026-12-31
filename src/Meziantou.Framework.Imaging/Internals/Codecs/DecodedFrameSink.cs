using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The destination of the displayed frames (and the separate poster) produced by a decoder, shared by eager loads and
/// sequential readers. Decoders produce rows in a lossless <em>source</em> layout of
/// their choice; the sink converts them to the requested representation row by row.
/// </summary>
/// <remarks>
/// <para>
/// Decoders obtain their sink from <see cref="Create"/> (in the header callback, once the canvas and the encoded sample
/// layout are known) and never depend on the kind of sink:
/// </para>
/// <list type="bullet">
/// <item><description>
/// <see cref="DecodedImageBuilder"/> (eager loads) appends every frame to one image, returned by <see cref="Build"/>.
/// </description></item>
/// <item><description>
/// <see cref="SequentialFrameSink"/> (readers) writes each image into the target requested by the current reader call: a
/// new owned image charged to the reader scope, the caller's <c>ReadFrameInto</c> destination, or a scratch image for a
/// poster the caller skipped. <see cref="EndImage"/> hands the image to the reader and requests a yield.
/// </description></item>
/// </list>
/// <para>Per image, decoders call:</para>
/// <list type="number">
/// <item><description><see cref="BeginFrame"/> or <see cref="BeginPoster"/> (the frame is charged to the per-input limits);</description></item>
/// <item><description>
/// <see cref="WriteRow(int, ReadOnlySpan{byte})"/> or <see cref="LeaseCurrentFrame"/> for every row of the full-canvas
/// displayed image (the compositor output, never an encoded delta rectangle). Rows that are not written stay zero
/// (transparent black, or black); a compositor keeps its own canvas, so caller edits of returned images never affect it;
/// </description></item>
/// <item><description>
/// <see cref="EndImage"/>, whose result says whether the walk continues (<see langword="false"/> once the frame limit is
/// reached: the rest of the data is not examined).
/// </description></item>
/// </list>
/// <para>
/// In sequential mode the pixel target is bound lazily, on the first row access (or at <see cref="EndImage"/>): a decoder may
/// begin a frame in its header callback (for example a JPEG frame begun at the first scan), but must not write pixels before
/// the container walker yielded to the reader after the header.
/// </para>
/// </remarks>
internal abstract class DecodedFrameSink : IDisposable
{
    // The pixels that a worker of WriteRows writes at least (about 20 microseconds), and the rows of a band
    private const long MinPixelsPerWorker = 32 * 1024;
    private const int MinRowsPerBand = 8;

    private protected DecodedFrameSink(ImageCodecContext context, ImageDecodeRequest request, ImageFormat format, Size canvas, PixelFormat defaultPixelFormat, PixelFormat sourcePixelFormat, IccProfile? iccProfile)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        context.Limits.EnsureCanvasWithinLimits(canvas.Width, canvas.Height);
        Context = context;
        Request = request;
        Format = format;
        Canvas = canvas;
        SourcePixelFormat = sourcePixelFormat;
        DestinationPixelFormat = request.PixelFormat ?? defaultPixelFormat;
        if (request.PixelFormat is null && !ColorProfileCompatibility.IsCompatible(iccProfile, DestinationPixelFormat))
        {
            // The decoder chose the representation: a profile that cannot label it is not adopted (never applied)
            iccProfile = null;
        }

        Plan = PixelConversionPlan.Create(sourcePixelFormat, DestinationPixelFormat, request.Conversion, iccProfile, format);
        Plan.EnsureWithinBudget(canvas.Area);
    }

    public ImageFormat Format { get; }

    public Size Canvas { get; }

    // Whether the next displayed frame is already charged to the limits (ChargeNextFrame)
    private bool _isNextFrameCharged;

    /// <summary>Gets the layout of the rows passed to <see cref="WriteRow(int, ReadOnlySpan{byte})"/>.</summary>
    public PixelFormat SourcePixelFormat { get; }

    /// <summary>Gets the pixel format of the produced frames.</summary>
    public PixelFormat DestinationPixelFormat { get; }

    /// <summary>Gets the validated conversion from <see cref="SourcePixelFormat"/> to <see cref="DestinationPixelFormat"/>.</summary>
    public PixelConversionPlan Plan { get; }

    /// <summary>Gets the number of displayed frames started so far.</summary>
    public int FrameCount { get; private set; }

    /// <summary>Gets a value indicating whether a poster frame was started.</summary>
    public bool HasPoster { get; private set; }

    /// <summary>Gets a value indicating whether <see cref="ImageDecodeRequest.FrameLimit"/> displayed frames have been started.</summary>
    public bool IsFrameLimitReached => Request.FrameLimit is { } limit && FrameCount >= limit;

    private protected ImageCodecContext Context { get; }

    /// <summary>Gets a value indicating whether the decoder writes every row of the frame that was started last: its pixels do not need to be zeroed.</summary>
    private protected bool IsFullyWritten { get; private set; }

    private protected ImageDecodeRequest Request { get; }

    /// <summary>Creates the sink of the operation: a <see cref="SequentialFrameSink"/> for readers, otherwise a <see cref="DecodedImageBuilder"/>.</summary>
    /// <param name="context">The per-input context.</param>
    /// <param name="request">The requested representation and selection.</param>
    /// <param name="format">The decoded format.</param>
    /// <param name="canvas">The canvas size.</param>
    /// <param name="defaultPixelFormat">The default working representation of the file.</param>
    /// <param name="sourcePixelFormat">The layout of the rows the decoder produces.</param>
    /// <param name="iccProfile">The decoded ICC profile, or <see langword="null"/>.</param>
    /// <returns>The sink.</returns>
    /// <exception cref="ImageResourceLimitException">The canvas exceeds a limit.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The conversion policy rejects the profile.</exception>
    public static DecodedFrameSink Create(ImageCodecContext context, ImageDecodeRequest request, ImageFormat format, Size canvas, PixelFormat defaultPixelFormat, PixelFormat sourcePixelFormat, IccProfile? iccProfile)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Sequential is { } session
            ? new SequentialFrameSink(session, context, request, format, canvas, defaultPixelFormat, sourcePixelFormat, iccProfile)
            : new DecodedImageBuilder(context, request, format, canvas, defaultPixelFormat, sourcePixelFormat, iccProfile);
    }

    /// <summary>
    /// Charges the next displayed frame to the limits, for a decoder that only starts it (<see cref="BeginFrame"/>) once its
    /// samples are computed: its pixels then count for the <see cref="WorkBudget"/> of the work that computes them.
    /// </summary>
    /// <exception cref="ImageResourceLimitException">A frame or pixel limit is exceeded.</exception>
    public void ChargeNextFrame()
    {
        if (_isNextFrameCharged || Request.IsEmbeddedPayload)
            return;

        Context.Tracker.ChargeFrame(Canvas);
        _isNextFrameCharged = true;
    }

    /// <summary>Starts the next displayed frame (zeroed: transparent black or black, unless <paramref name="isFullyWritten"/> is set).</summary>
    /// <param name="duration">The exact frame duration.</param>
    /// <param name="hotspot">The cursor hotspot of the frame, already validated by the decoder to be inside the canvas, or <see langword="null"/>.</param>
    /// <param name="waitsForUserInput">Whether the next frame is displayed on user input (<see cref="FrameMetadata.WaitsForUserInput"/>).</param>
    /// <param name="isFullyWritten">
    /// Whether the decoder writes every row of the frame before it ends the image, and fails the whole operation when it cannot: the
    /// pixels are then not zeroed, and hold unspecified data until their row is written.
    /// </param>
    /// <exception cref="ImageResourceLimitException">A frame, pixel or allocation limit is exceeded.</exception>
    /// <exception cref="InvalidOperationException">The frame limit is already reached, or the hotspot is outside the canvas (decoder bug).</exception>
    public void BeginFrame(FrameDuration duration, Point? hotspot = null, bool waitsForUserInput = false, bool isFullyWritten = false)
    {
        if (IsFrameLimitReached)
            throw new InvalidOperationException("The requested frame limit is already reached.");

        if (hotspot is { } point && (point.X < 0 || point.Y < 0 || point.X >= Canvas.Width || point.Y >= Canvas.Height))
            throw new InvalidOperationException("The hotspot is outside the canvas.");

        Context.CancellationToken.ThrowIfCancellationRequested();
        ChargeNextFrame();
        IsFullyWritten = isFullyWritten;
        OnBeginFrame(duration, hotspot, waitsForUserInput);

        // A frame whose pixels exceed the live-allocation limit is still charged when it is started again
        _isNextFrameCharged = false;
        FrameCount++;
    }

    /// <summary>
    /// Gets a value indicating whether the caller asked for the next rendering of the frame, which may be an intermediate
    /// one: only a sequential reader does.
    /// </summary>
    public virtual bool WantsRefinement => false;

    /// <summary>
    /// Starts an intermediate rendering of the frame that is being decoded: its rows are written like the ones of a frame,
    /// then <see cref="EndRefinement"/> gives it to the caller. No frame is counted: the frame itself follows.
    /// </summary>
    public virtual void BeginRefinement(FrameDuration duration) => throw new NotSupportedException("Only a sequential reader shows a frame before it is complete.");

    /// <summary>Registers the decoder that shows the frame it is decoding when the input ends before it: only a sequential reader asks for it.</summary>
    public virtual void SetPartialFrameRenderer(IPartialFrameRenderer renderer)
    {
    }

    /// <summary>Ends the intermediate rendering that was started.</summary>
    /// <param name="downsampling">The factor by which the rendering reduces the resolution of the frame.</param>
    /// <param name="passCount">The number of passes the rendering holds.</param>
    public virtual void EndRefinement(int downsampling, int passCount) => throw new NotSupportedException("Only a sequential reader shows a frame before it is complete.");

    /// <summary>Starts the separate poster frame.</summary>
    /// <exception cref="ImageResourceLimitException">A frame or allocation limit is exceeded.</exception>
    /// <exception cref="InvalidOperationException">A poster was already started.</exception>
    public void BeginPoster()
    {
        if (HasPoster)
            throw new InvalidOperationException("The poster frame was already started.");

        Context.CancellationToken.ThrowIfCancellationRequested();
        Context.Tracker.ChargeFrame(Canvas, isPoster: true);
        IsFullyWritten = false;
        OnBeginPoster();
        HasPoster = true;
    }

    /// <summary>Writes one row of the current frame, converting it from <see cref="SourcePixelFormat"/>.</summary>
    /// <param name="y">The row index.</param>
    /// <param name="sourceRow">Exactly <c>Canvas.Width</c> source pixels.</param>
    /// <exception cref="UnsupportedImageFeatureException">The row has non-opaque pixels and the destination has no alpha and no background is configured.</exception>
    public void WriteRow(int y, ReadOnlySpan<byte> sourceRow)
    {
        using var lease = LeaseCurrentFrame();
        WriteRow(lease, y, sourceRow);
    }

    /// <summary>Writes one row through a lease obtained from <see cref="LeaseCurrentFrame"/> (decoders writing many rows per call).</summary>
    public void WriteRow(scoped in PixelLease lease, int y, ReadOnlySpan<byte> sourceRow) => WriteRow(sourceRow, lease.GetRowBytes(y));

    /// <summary>
    /// Gets a value indicating whether several threads may convert rows of the frame at the same time
    /// (<see cref="WriteRow(PixelStorage, int, ReadOnlySpan{byte})"/>): a color conversion keeps the state of its pipeline.
    /// </summary>
    public bool CanWriteRowsConcurrently => !Plan.ConvertsCmykColors;

    /// <summary>
    /// Writes one row to the storage of a lease obtained from <see cref="LeaseCurrentFrame"/>, which a worker cannot capture: the
    /// workers of a decoder write different rows of the frame at the same time (<see cref="CanWriteRowsConcurrently"/>).
    /// </summary>
    public void WriteRow(PixelStorage storage, int y, ReadOnlySpan<byte> sourceRow) => WriteRow(sourceRow, storage.GetRowSpanCore(y));

    /// <summary>Computes the pixels of a row, in the layout of <see cref="SourcePixelFormat"/>; several threads may call it at the same time.</summary>
    /// <param name="y">The row index.</param>
    /// <param name="row">Receives exactly <c>Canvas.Width</c> pixels; it holds unspecified data.</param>
    public delegate void RowSource(int y, Span<byte> row);

    /// <summary>
    /// Writes every row of the current frame, from samples that are all decoded: the rows of a large frame are computed and
    /// converted by several workers (<see cref="ImageConfiguration.MaxDegreeOfParallelism"/>). The pixels and the errors are those
    /// of the rows written one after the other.
    /// </summary>
    /// <param name="source">Computes a row, in the frame itself when the rows are stored without conversion.</param>
    /// <exception cref="UnsupportedImageFeatureException">A row has non-opaque pixels and the destination has no alpha and no background is configured.</exception>
    public void WriteRows(RowSource source)
    {
        var height = Canvas.Height;
        var rowLength = Plan.IsIdentity ? 0 : checked(Canvas.Width * PixelFormats.GetBytesPerPixel(SourcePixelFormat));
        var workers = GetRowWorkerCount();
        using var target = LeaseCurrentFrame();
        var storage = target.Storage;
        using var rows = RentRows(rowLength, ref workers);
        if (workers == 1)
        {
            WriteBand(0, height, rows.RawBuffer);
            return;
        }

        var bands = RowBands.GetBandCount(height / MinRowsPerBand, workers);
        RowBands.RunParallelInItemOrder(bands, workers, (band, worker) => WriteBand(RowBands.GetBandStart(height, band, bands), RowBands.GetBandStart(height, band + 1, bands), rows.RawBuffer.AsSpan(rowLength * worker)));

        void WriteBand(int start, int end, Span<byte> row)
        {
            row = row[..rowLength];
            for (var y = start; y < end; y++)
            {
                if (((y - start) & 63) == 0)
                {
                    Context.CancellationToken.ThrowIfCancellationRequested();
                }

                if (rowLength == 0)
                {
                    source(y, storage.GetRowSpanCore(y));
                }
                else
                {
                    source(y, row);
                    WriteRow(storage, y, row);
                }
            }
        }
    }

    /// <summary>Converts and writes every row of the current frame from a frame of the same size, with several workers for a large one.</summary>
    /// <param name="source">The pixels, in the layout of <see cref="SourcePixelFormat"/>; they are leased by the caller.</param>
    /// <exception cref="UnsupportedImageFeatureException">A row has non-opaque pixels and the destination has no alpha and no background is configured.</exception>
    public void WriteRows(PixelStorage source)
    {
        var height = Canvas.Height;
        var workers = GetRowWorkerCount();
        using var target = LeaseCurrentFrame();
        var storage = target.Storage;
        var bands = workers == 1 ? 1 : RowBands.GetBandCount(height / MinRowsPerBand, workers);
        RowBands.RunParallelInItemOrder(bands, workers, (band, _) =>
        {
            Context.CancellationToken.ThrowIfCancellationRequested();
            var end = RowBands.GetBandStart(height, band + 1, bands);
            for (var y = RowBands.GetBandStart(height, band, bands); y < end; y++)
            {
                WriteRow(storage, y, source.GetRowSpanCore(y));
            }
        });
    }

    /// <summary>Gets the number of workers that convert the rows of a frame.</summary>
    public int GetRowWorkerCount() => CanWriteRowsConcurrently ? RowBands.GetLightWorkerCount(Canvas, Context.Configuration.EffectiveMaxDegreeOfParallelism, MinPixelsPerWorker) : 1;

    // Rents a row per worker; the rows are written on the calling thread when the ones of the workers exceed the live-allocation limit
    private PooledBuffer RentRows(int rowLength, ref int workers)
    {
        if (workers > 1 && (long)rowLength * workers <= int.MaxValue)
        {
            try
            {
                return Context.Scope.Rent(rowLength * workers, AllocationKind.DecoderState, clear: false);
            }
            catch (ImageResourceLimitException)
            {
            }
        }

        workers = 1;
        return Context.Scope.Rent(rowLength, AllocationKind.DecoderState, clear: false);
    }

    private void WriteRow(ReadOnlySpan<byte> sourceRow, Span<byte> destination)
    {
        var expected = (long)Canvas.Width * PixelFormats.GetBytesPerPixel(SourcePixelFormat);
        if (sourceRow.Length != expected)
            throw new ArgumentException($"The source row has {sourceRow.Length} bytes; {expected} are expected.", nameof(sourceRow));

        if (Plan.IsIdentity)
        {
            sourceRow.CopyTo(destination);
        }
        else
        {
            Plan.ConvertRow(sourceRow, destination);
        }
    }

    /// <summary>
    /// Gets row <paramref name="y"/> of the current frame when the rows are stored without conversion
    /// (<see cref="PixelConversionPlan.IsIdentity"/>), so that a decoder expands its samples there instead of into a
    /// scratch row that <see cref="WriteRow(in PixelLease, int, ReadOnlySpan{byte})"/> would copy.
    /// </summary>
    /// <returns>Exactly <c>Canvas.Width</c> pixels of <see cref="SourcePixelFormat"/>, or an empty span when the rows are converted.</returns>
    public Span<byte> GetDirectRow(scoped in PixelLease lease, int y) => Plan.IsIdentity ? lease.GetRowBytes(y) : default;

    /// <summary>
    /// Leases the pixels of the current frame. When <see cref="SourcePixelFormat"/> equals <see cref="DestinationPixelFormat"/>,
    /// decoders may write destination rows directly (for example a compositor copying its canvas).
    /// </summary>
    /// <returns>The lease; dispose it before returning from the parser call.</returns>
    public PixelLease LeaseCurrentFrame() => GetCurrentFrame().GetStorage().AcquireLease();

    /// <summary>
    /// Ends the current displayed frame or poster: every row of the displayed image has been written. For sequential
    /// readers, the image is handed to the reader and a yield is requested (container walkers stop at their next yield point).
    /// </summary>
    /// <returns><see langword="true"/> to continue the walk; <see langword="false"/> once the frame limit is reached.</returns>
    /// <exception cref="InvalidOperationException">No image was started (decoder bug).</exception>
    public bool EndImage()
    {
        OnEndImage();
        return !IsFrameLimitReached;
    }

    /// <summary>
    /// Fills the current frame with the pixels of an earlier displayed frame of the same load, already converted to
    /// <see cref="DestinationPixelFormat"/>: a container that shows one stored image at several steps (an animated cursor
    /// sequence) decodes it once. Only eager loads support it; such containers are never read sequentially.
    /// </summary>
    /// <param name="frameIndex">The zero-based index of the earlier displayed frame.</param>
    /// <exception cref="NotSupportedException">The sink belongs to a sequential reader.</exception>
    public virtual void CopyFromFrame(int frameIndex)
        => throw new NotSupportedException("Only eager loads keep the earlier frames of the input.");

    /// <summary>
    /// Replaces the image-wide metadata given to the images produced afterward by a sequential reader (for example metadata
    /// found between frames). Eager loads receive their metadata in <see cref="Build"/> and ignore it. By default, readers use
    /// the metadata of the header snapshot.
    /// </summary>
    /// <param name="metadata">The metadata (copied).</param>
    public virtual void UpdateMetadata(ImageMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
    }

    /// <summary>
    /// Adopts an ICC profile found once the sink was created (a BMP profile stored after the pixel data), with the rules of
    /// the constructor: a profile that cannot label the representation the decoder chose is not adopted, and one that
    /// cannot label a requested pixel format is resolved by <see cref="ColorProfileCompatibility.Resolve"/>.
    /// </summary>
    /// <param name="profile">The decoded ICC profile.</param>
    /// <exception cref="UnsupportedImageFeatureException">The profile cannot label the requested pixel format and may not be discarded.</exception>
    public void AdoptColorProfile(IccProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (Request.PixelFormat is null && !ColorProfileCompatibility.IsCompatible(profile, DestinationPixelFormat))
            return;

        Plan.AdoptSourceColorProfile(profile);
    }

    /// <summary>Completes an eager load and transfers the image to the caller.</summary>
    /// <param name="metadata">The decoded metadata (copied; the source format and the resolved color profile are set).</param>
    /// <param name="animation">The animation settings, or <see langword="null"/> for a still image (created by default when there are several frames or a poster).</param>
    /// <returns>The image.</returns>
    /// <exception cref="InvalidOperationException">The sink belongs to a sequential reader, or no displayed frame was produced.</exception>
    public abstract Image Build(ImageMetadata metadata, AnimationMetadata? animation);

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Creates the image-wide metadata of a decoded image: a copy with the source format and the resolved color profile.</summary>
    private protected ImageMetadata CreateImageMetadata(ImageMetadata metadata)
    {
        var result = metadata.Clone();
        result.SourceFormat = Format;
        result.IccProfile = Plan.ColorProfile;

        // Decoding an area is a crop: the EXIF thumbnail shows the whole image
        if (Request.Region is not null)
        {
            result.ReconcileGeometry(Canvas);
        }

        return result;
    }

    private protected abstract void OnBeginFrame(FrameDuration duration, Point? hotspot, bool waitsForUserInput);

    private protected abstract void OnBeginPoster();

    private protected abstract ImageFrame GetCurrentFrame();

    private protected abstract void OnEndImage();

    protected virtual void Dispose(bool disposing)
    {
    }
}
