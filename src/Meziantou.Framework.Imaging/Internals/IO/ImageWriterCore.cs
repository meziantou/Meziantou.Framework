using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The pixel-type-independent implementation of <see cref="ImageWriter{TPixel}"/> and of the eager <c>Image.Save</c> methods
///: the option snapshot, the shared container constraints, the call-order state
/// machine, flushing and atomic path publication around a codec's <see cref="ImageEncoderSession"/>.
/// </summary>
/// <remarks>
/// <para>State machine: <c>Ready</c> → <c>Completed</c> (successful <see cref="Complete"/>), or <c>Faulted</c>; then <c>Disposed</c>.</para>
/// <list type="bullet">
/// <item><description>
/// Creation validates everything that does not depend on pixels before any output exists (encoder resolution, frame count
/// and animation constraints, canvas limits, metadata policy, encoder availability); stream writers write nothing until the
/// first frame, path writers create their temporary file last.
/// </description></item>
/// <item><description>
/// Preflight failures (state and argument errors, frame-count overflow, missing frames at completion, a pre-canceled token,
/// codec frame validation, overlapping calls) leave the writer usable. Failures once encoding started (codec errors, I/O,
/// cancellation) fault it: the session and buffers are released immediately and a path output is not published.
/// </description></item>
/// <item><description>Frames are borrowed until the call (or the returned task) completes; nothing references them afterward.</description></item>
/// <item><description>A successful <see cref="Complete"/> may be repeated (no effect). Disposal without one aborts the output.</description></item>
/// <item><description>
/// Caller streams are left open unless <see cref="ImageWriterOptions.LeaveOpen"/> is false; they are flushed by completion. They
/// are never sought, except by outputs whose capabilities require a seekable destination (animated WebP, ANI, TIFF, ...):
/// such writers write the session's patches (<see cref="ImageOutputBuffer.Patches"/>) at completion, after the last byte,
/// relative to the stream position at creation. They reject a non-seekable stream when they are created, except animated
/// WebP, whose writer then keeps the whole output in its buffer, applies the patches there and writes it at completion.
/// </description></item>
/// </list>
/// </remarks>
internal sealed class ImageWriterCore : IDisposable, IAsyncDisposable
{
    private readonly Stream _stream;
    private readonly bool _ownsStream;
    private readonly AtomicFileOutput? _file;
    private readonly ImageOutputBuffer _output;
    private readonly long _startPosition;

    // An animated WebP output to a non-seekable stream: the whole output stays in the buffer, the patches are applied there,
    // and it is written at completion
    private readonly bool _holdsOutput;
    private ImageEncoderSession? _session;
    private WriterState _state;
    private int _busy;
    private bool _posterWritten;

    // The copies of the frames of an eager save that the session encodes (16-bit copies of floating-point frames, 8-bit copies
    // reduced to the palette of indexed PNG output), made by PreflightFrames, kept until the writer is released
    private List<(ImageFrame Source, Image Reduced)>? _reducedFrames;
    private PngColorReduction? _colorReduction;

    private ImageWriterCore(ImageWriterOptions options, ImageOutputCapabilities capabilities, PixelFormat pixelFormat, ImageEncoderSession session, AllocationScope scope, Stream stream, bool ownsStream, AtomicFileOutput? file)
    {
        Options = options;
        Capabilities = capabilities;
        PixelFormat = pixelFormat;
        EncodedPixelFormat = GetEncodedPixelFormat(options.Encoder!, pixelFormat);
        ReducedPixelFormat = GetReducedPixelFormat(options.Encoder!, pixelFormat);
        Scope = scope;
        _session = session;
        _stream = stream;
        _ownsStream = ownsStream;
        _file = file;
        _output = new ImageOutputBuffer(scope);
        _holdsOutput = HoldsOutput(capabilities, stream);
        _startPosition = capabilities.RequiresSeekableOutput && !_holdsOutput ? stream.Position : 0;
    }

    private enum WriterState
    {
        Ready,
        Completed,
        Faulted,
        Disposed,
    }

    /// <summary>Gets the option snapshot (encoder resolved; metadata and animation settings cloned).</summary>
    public ImageWriterOptions Options { get; }

    public ImageOutputCapabilities Capabilities { get; }

    /// <summary>Gets the pixel format of the frames the caller writes.</summary>
    public PixelFormat PixelFormat { get; }

    /// <summary>
    /// Gets the pixel format the session encodes: <see cref="PixelFormat"/>, 16-bit integers for a floating-point format
    /// (<see cref="PixelFormatWidening.GetReducedFloatingPointFormat"/>), whose frames are reduced with
    /// <see cref="ImageEncoder.FloatingPointConversion"/> first, the
    /// lossless widening of a format the encoder does not store (<see cref="PixelFormatWidening"/>), or
    /// <see cref="PixelFormat.Rgba32"/> for indexed PNG output that reduces colors (<see cref="PngColorReduction"/>).
    /// </summary>
    public PixelFormat EncodedPixelFormat { get; }

    /// <summary>
    /// Gets the pixel format of the frames once their floating-point samples are reduced (<see cref="PixelFormatWidening.GetReducedFloatingPointFormat"/>)
    /// or their format is widened for the encoder, before any color reduction.
    /// </summary>
    private PixelFormat ReducedPixelFormat { get; }

    /// <summary>Gets a value indicating whether the session encodes copies of the frames instead of the frames (<see cref="EncodedPixelFormat"/>).</summary>
    private bool ReducesFrames => EncodedPixelFormat != PixelFormat || PngColorReduction.Applies(Options.Encoder!);

    public Size CanvasSize => Options.CanvasSize;

    public ImageFormat Format => Capabilities.Format;

    public int FramesWritten { get; private set; }

    /// <summary>Gets the writer allocation scope (session state and output buffer; tests only).</summary>
    internal AllocationScope Scope { get; }

    /// <summary>Gets whether a failure after an operation started faulted the writer; a cancellation before it starts leaves the writer usable (tests only).</summary>
    internal bool IsFaulted => _state == WriterState.Faulted;

    /// <summary>Gets the temporary file path of a path writer (tests only).</summary>
    internal string? TemporaryPath => _file?.TemporaryPath;

    /// <summary>Gets the atomic output of a path writer (tests only).</summary>
    internal AtomicFileOutput? FileOutput => _file;

    /// <summary>Creates a writer over a caller stream.</summary>
    /// <exception cref="ArgumentException">No encoder, or the options are invalid for the output.</exception>
    public static ImageWriterCore Create(Stream stream, ImageWriterOptions options, PixelFormat pixelFormat)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var snapshot = CreateSnapshot(options, encoder: null);
        var (capabilities, session, scope) = Prepare(snapshot, pixelFormat, stream);
        try
        {
            return new ImageWriterCore(snapshot, capabilities, pixelFormat, session, scope, stream, ownsStream: !snapshot.LeaveOpen, file: null);
        }
        catch
        {
            // Reading the start position of a seekable output can fail. The caller stream is left as is, like when the
            // options are rejected: the writer was not created, so it did not take the stream over
            session.Dispose();
            throw;
        }
    }

    /// <summary>Creates a writer publishing a file atomically. The encoder is inferred from the extension when not specified.</summary>
    /// <exception cref="ArgumentException">The extension is not recognized, or the options are invalid for the output.</exception>
    public static ImageWriterCore Create(string path, ImageWriterOptions options, PixelFormat pixelFormat, bool asynchronous)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(options);
        var snapshot = CreateSnapshot(options, options.Encoder ?? ImageEncoder.FromPath(path));
        var (capabilities, session, scope) = Prepare(snapshot, pixelFormat, stream: null);
        AtomicFileOutput? file = null;
        try
        {
            file = AtomicFileOutput.Create(path, asynchronous);
            return new ImageWriterCore(snapshot, capabilities, pixelFormat, session, scope, file.Stream, ownsStream: true, file);
        }
        catch
        {
            // No writer took the session and the temporary file over
            file?.Abort();
            session.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Runs the frame preflight (the metadata policy of the frame settings, then <see cref="ImageEncoderSession.ValidateFrame"/>)
    /// on every image of an eager save before any output, so that an unrepresentable frame (for example a duration that does
    /// not fit the format, or a cursor hotspot the format cannot store) fails before the first byte instead of after the
    /// preceding frames were written. The session then receives all of them (<see cref="ImageEncoderSession.PlanFrames"/>).
    /// </summary>
    /// <param name="poster">The separate poster, if any.</param>
    /// <param name="frames">The displayed frames.</param>
    public void PreflightFrames(ImageFrame? poster, IReadOnlyList<ImageFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        var session = _session ?? throw new InvalidOperationException("The writer has no active encoding session.");
        if (ReducesFrames)
        {
            (poster, frames) = ReduceFrames(poster, frames, sequential: false);
        }

        if (poster is not null)
        {
            Preflight(session, poster, isPoster: true);
        }

        foreach (var frame in frames)
        {
            Preflight(session, frame, isPoster: false);
        }

        session.PlanFrames(poster, frames);
    }

    public void WritePosterFrame(ImageFrame frame)
    {
        Enter(CancellationToken.None);
        Image? temporary = null;
        try
        {
            ValidatePoster(ref frame, ref temporary);
            Run(isPoster: true, frame);
        }
        finally
        {
            temporary?.Dispose();
            Exit();
        }
    }

    public ValueTask WritePosterFrameAsync(ImageFrame frame, CancellationToken cancellationToken)
    {
        // Argument errors are reported synchronously
        ArgumentNullException.ThrowIfNull(frame);
        ValidateFrameShape(frame);
        return WritePosterFrameCoreAsync(frame, cancellationToken);
    }

    public void WriteFrame(ImageFrame frame)
    {
        Enter(CancellationToken.None);
        Image? temporary = null;
        try
        {
            ValidateFrame(ref frame, ref temporary);
            Run(isPoster: false, frame);
        }
        finally
        {
            temporary?.Dispose();
            Exit();
        }
    }

    public ValueTask WriteFrameAsync(ImageFrame frame, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ValidateFrameShape(frame);
        return WriteFrameCoreAsync(frame, cancellationToken);
    }

    public void Complete()
    {
        if (EnterComplete(CancellationToken.None))
            return;

        try
        {
            ValidateCompletion();
            var session = BeginOperation(CancellationToken.None);
            try
            {
                session.BeginComplete(FramesWritten);
                Pump(session);
                ApplyPatches();
                if (_file is not null)
                {
                    _file.Publish();
                }
                else
                {
                    _stream.Flush();
                }

                OnCompleted();
            }
            catch
            {
                Fault();
                throw;
            }
        }
        finally
        {
            Exit();
        }
    }

    public async ValueTask CompleteAsync(CancellationToken cancellationToken)
    {
        if (EnterComplete(cancellationToken))
            return;

        try
        {
            ValidateCompletion();
            var session = BeginOperation(cancellationToken);
            try
            {
                session.BeginComplete(FramesWritten);
                await PumpAsync(session, cancellationToken).ConfigureAwait(false);
                await ApplyPatchesAsync(cancellationToken).ConfigureAwait(false);
                if (_file is not null)
                {
                    await _file.PublishAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                OnCompleted();
            }
            catch
            {
                await FaultAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            Exit();
        }
    }

    public void Dispose()
    {
        if (!BeginDispose())
            return;

        ReleaseSession();
        _file?.Abort();
        if (_ownsStream && _file is null)
        {
            _stream.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!BeginDispose())
            return;

        ReleaseSession();
        if (_file is not null)
        {
            await _file.AbortAsync().ConfigureAwait(false);
        }
        else if (_ownsStream)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static ImageWriterOptions CreateSnapshot(ImageWriterOptions options, ImageEncoder? encoder)
    {
        ArgumentNullException.ThrowIfNull(options);
        var snapshot = options.CreateSnapshot();
        if (encoder is null)
        {
            if (snapshot.Encoder is null)
                throw new ArgumentException("An encoder is required when writing to a stream.", nameof(options));

            return snapshot;
        }

        return new ImageWriterOptions(snapshot.CanvasSize)
        {
            Encoder = encoder,
            ExpectedFrameCount = snapshot.ExpectedFrameCount,
            Metadata = snapshot.Metadata,
            Animation = snapshot.Animation,
            Configuration = snapshot.Configuration,
            LeaveOpen = snapshot.LeaveOpen,
        };
    }

    /// <summary>Validates the snapshot and creates the session, before any output exists.</summary>
    private static (ImageOutputCapabilities Capabilities, ImageEncoderSession Session, AllocationScope Scope) Prepare(ImageWriterOptions snapshot, PixelFormat pixelFormat, Stream? stream)
    {
        var encoder = snapshot.Encoder!;
        var capabilities = ImageOutputCapabilities.ForWriter(snapshot);
        if (capabilities.RequiresSeekableOutput && capabilities.Format == ImageFormat.Ani && stream is { CanSeek: false })
            throw new ArgumentException("ANI output requires a seekable stream: the frame and step counts and the sizes are written before the frames and patched once every frame is written. Write to a seekable stream or a path.", nameof(stream));

        if (capabilities.RequiresSeekableOutput && capabilities.Format == ImageFormat.Tiff && stream is { CanSeek: false })
            throw new ArgumentException("Compressed TIFF output requires a seekable stream: a directory stores the offsets of the strips it describes, so the pointer to it is written only once the strips are compressed. Write to a seekable stream or a path, or set TiffEncoder.Compression to None.", nameof(stream));

        if (capabilities.RequiresSeekableOutput && capabilities.Format == ImageFormat.OpenExr && stream is { CanSeek: false })
            throw new ArgumentException("Compressed OpenEXR output requires a seekable stream: the offsets of the chunks are written before the chunks and patched once they are written. Write to a seekable stream or a path, or set OpenExrEncoder.Compression to None.", nameof(stream));

        if (capabilities.RequiresSeekableOutput && stream is { CanSeek: false } && !HoldsOutput(capabilities, stream))
            throw new ArgumentException($"{capabilities.Name} animation output requires a seekable stream: the file size is written before the frames and patched once every frame is written. Write to a seekable stream or a path, or write a still image (ImageWriterOptions.ExpectedFrameCount = 1, no animation settings).", nameof(stream));

        // Floating-point pixels are reduced to 16 bits first, unless the encoder stores them: the session never sees them otherwise
        EnsureEncodable(encoder, capabilities, pixelFormat);
        var isGrayscale = PixelFormats.IsGrayscale(pixelFormat);
        pixelFormat = GetEncodedPixelFormat(encoder, pixelFormat);

        // A profile describes the written samples: the bilevel and palette layouts of TIFF and the palette layout of PNG do
        // not follow the pixel format
        var labeledFormat = encoder switch
        {
            TiffEncoder tiff => TiffSampleLayout.GetLabeledPixelFormat(tiff.PixelLayout, pixelFormat),
            PngEncoder png => PngEncodedLayout.GetLabeledPixelFormat(png.PixelLayout, pixelFormat),
            _ => pixelFormat,
        };

        var imageMetadata = snapshot.Metadata;
        if (isGrayscale && !PixelFormats.IsGrayscale(labeledFormat) && imageMetadata?.IccProfile is { ColorSpace: IccProfileColorSpace.Gray } profile && LinearColorProfile.TryGetChromaticities(profile) is { } chromaticities)
        {
            // Gray samples widened to three equal colors are the same colors with the RGB profile of the same chromaticities
            imageMetadata = imageMetadata.Clone();
            imageMetadata.IccProfile = LinearColorProfile.TryCreate(chromaticities, gray: false);
        }

        var metadata = MetadataWritePlan.Create(imageMetadata, capabilities.Format, encoder.MetadataHandling, snapshot.CanvasSize, labeledFormat, encoder);
        var animation = capabilities.IsAnimated ? snapshot.Animation?.Clone() ?? new AnimationMetadata() : null;
        var scope = AllocationScope.Create(snapshot.Configuration, "ImageWriter");
        var options = new ImageEncoderSessionOptions(encoder, capabilities, snapshot.CanvasSize, pixelFormat, snapshot.ExpectedFrameCount, metadata, animation, snapshot.Configuration, scope);
        var session = ImageEncoderOverrides.GetCodec(encoder, capabilities.Format).CreateSession(options);
        return (capabilities, session, scope);
    }

    private async ValueTask WritePosterFrameCoreAsync(ImageFrame frame, CancellationToken cancellationToken)
    {
        Enter(cancellationToken);
        Image? temporary = null;
        try
        {
            ValidatePoster(ref frame, ref temporary);
            await RunAsync(isPoster: true, frame, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            temporary?.Dispose();
            Exit();
        }
    }

    private async ValueTask WriteFrameCoreAsync(ImageFrame frame, CancellationToken cancellationToken)
    {
        Enter(cancellationToken);
        Image? temporary = null;
        try
        {
            ValidateFrame(ref frame, ref temporary);
            await RunAsync(isPoster: false, frame, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            temporary?.Dispose();
            Exit();
        }
    }

    private void Enter(CancellationToken cancellationToken)
    {
        EnterCore();
        try
        {
            if (_state == WriterState.Completed)
                throw new InvalidOperationException("The writer is completed: no frame can be written after Complete.");

            EnsureNotFaulted();
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch
        {
            Exit();
            throw;
        }
    }

    /// <returns><see langword="true"/> when the writer is already completed (repeating a successful completion has no effect).</returns>
    private bool EnterComplete(CancellationToken cancellationToken)
    {
        EnterCore();
        try
        {
            if (_state == WriterState.Completed)
            {
                Exit();
                return true;
            }

            EnsureNotFaulted();
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
        catch
        {
            Exit();
            throw;
        }
    }

    private void EnterCore()
    {
        ObjectDisposedException.ThrowIf(_state == WriterState.Disposed, this);
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new InvalidOperationException("Another operation is in progress on this writer: a writer supports one operation at a time.");

        if (_state == WriterState.Disposed)
        {
            Exit();
            throw new ObjectDisposedException(GetType().Name);
        }
    }

    private void Exit() => Volatile.Write(ref _busy, 0);

    private void EnsureNotFaulted()
    {
        if (_state == WriterState.Faulted)
            throw new InvalidOperationException("The writer is faulted: a previous operation failed and the output is aborted. Dispose it.");
    }

    private bool BeginDispose()
    {
        if (_state == WriterState.Disposed)
            return false;

        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new InvalidOperationException("The writer cannot be disposed while an operation is in progress.");

        _state = WriterState.Disposed;
        Exit();
        return true;
    }

    private void ValidatePoster(ref ImageFrame frame, ref Image? temporary)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!Capabilities.SupportsPosterFrame)
            throw new InvalidOperationException($"{Capabilities.Name} output does not support poster frames: only animated PNG output stores a separate poster.");

        if (_posterWritten)
            throw new InvalidOperationException("The poster frame was already written.");

        if (FramesWritten > 0)
            throw new InvalidOperationException("The poster frame must be written before the first displayed frame.");

        ValidateFrameShape(frame);
        frame = GetEncodedFrame(frame, ref temporary);
        PreflightReduced(frame, isPoster: true);
    }

    private void ValidateFrame(ref ImageFrame frame, ref Image? temporary)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (FramesWritten >= (Options.ExpectedFrameCount ?? Capabilities.MaxFrameCount ?? int.MaxValue))
        {
            throw new InvalidOperationException(Options.ExpectedFrameCount is { } expected
                ? string.Create(CultureInfo.InvariantCulture, $"The expected frame count ({expected}) was already written.")
                : $"{Capabilities.Name} output stores a single frame.");
        }

        ValidateFrameShape(frame);
        frame = GetEncodedFrame(frame, ref temporary);
        PreflightReduced(frame, isPoster: false);
    }

    /// <summary>
    /// The preflight of a frame of a sequential write: the palette that the first image of indexed PNG output determined is only
    /// kept once that image is accepted.
    /// </summary>
    private void PreflightReduced(ImageFrame frame, bool isPoster)
    {
        try
        {
            Preflight(_session!, frame, isPoster);
        }
        catch
        {
            _colorReduction?.Rollback();
            throw;
        }

        _colorReduction?.Commit();
    }

    private static PixelFormat GetEncodedPixelFormat(ImageEncoder encoder, PixelFormat pixelFormat) => PngColorReduction.Applies(encoder) ? PixelFormat.Rgba32 : GetReducedPixelFormat(encoder, pixelFormat);

    private static PixelFormat GetReducedPixelFormat(ImageEncoder encoder, PixelFormat pixelFormat)
        => PixelFormats.IsFloatingPoint(pixelFormat) && !encoder.StoresFloatingPointSamples ? PixelFormatWidening.GetReducedFloatingPointFormat(encoder, pixelFormat) : PixelFormatWidening.GetEncodedFormat(encoder, pixelFormat);

    /// <summary>Rejects floating-point pixels before anything exists, unless the encoder stores them or says how to reduce them.</summary>
    private static void EnsureEncodable(ImageEncoder encoder, ImageOutputCapabilities capabilities, PixelFormat pixelFormat)
    {
        if (PixelFormats.IsCmyk(pixelFormat) && !encoder.StoresCmykPixels)
            throw CreateCmykOutputException(capabilities.Name, capabilities.Format, pixelFormat);

        if (PixelFormats.IsFloatingPoint(pixelFormat) && !encoder.StoresFloatingPointSamples && encoder.FloatingPointConversion is null)
        {
            throw new UnsupportedImageFeatureException(
                $"{capabilities.Name} output does not store floating-point samples, so encoding {pixelFormat} pixels would discard their range and precision. Set {encoder.GetType().Name}.FloatingPointConversion to reduce them to 16-bit integers, or convert the image explicitly with CloneAs.",
                capabilities.Format,
                "Floating-point samples");
        }
    }

    /// <summary>Creates the error of CMYK pixels given to an output that stores colors of light only.</summary>
    internal static UnsupportedImageFeatureException CreateCmykOutputException(string formatName, ImageFormat format, PixelFormat pixelFormat)
        => new($"{formatName} output does not store CMYK samples, so encoding {pixelFormat} pixels would convert their colors. Convert the image explicitly with CloneAs and PixelConversionOptions.CmykConversion, or save it as JPEG or TIFF.", format, "CMYK samples");

    /// <summary>
    /// Gets the frame the session encodes: the frame itself, or its reduction (the one made by <see cref="PreflightFrames"/>
    /// for an eager save, else a temporary one the caller disposes once the frame is written).
    /// </summary>
    private ImageFrame GetEncodedFrame(ImageFrame frame, ref Image? temporary)
    {
        if (!ReducesFrames)
            return frame;

        if (_reducedFrames is not null)
        {
            foreach (var (source, reduced) in _reducedFrames)
            {
                if (ReferenceEquals(source, frame))
                    return reduced.FrameCore(0);
            }
        }

        var (reducedFrames, owned) = ReduceImages([frame], sequential: true);
        temporary = owned[0];
        return reducedFrames[0];
    }

    private (ImageFrame? Poster, IReadOnlyList<ImageFrame> Frames) ReduceFrames(ImageFrame? poster, IReadOnlyList<ImageFrame> frames, bool sequential)
    {
        var all = new List<ImageFrame>(frames.Count + 1);
        if (poster is not null)
        {
            all.Add(poster);
        }

        all.AddRange(frames);
        var (_, owned) = ReduceImages(all, sequential);
        _reducedFrames ??= [];
        for (var i = 0; i < all.Count; i++)
        {
            _reducedFrames.Add((all[i], owned[i]));
        }

        var reducedPoster = poster is null ? null : _reducedFrames[^all.Count].Reduced.FrameCore(0);
        var reducedFrames = new ImageFrame[frames.Count];
        for (var i = 0; i < reducedFrames.Length; i++)
        {
            reducedFrames[i] = _reducedFrames[_reducedFrames.Count - frames.Count + i].Reduced.FrameCore(0);
        }

        return (reducedPoster, reducedFrames);
    }

    /// <summary>
    /// Reduces images to the pixel format the session encodes: their floating-point samples to 16 bits or their format to its
    /// lossless widening, then their colors to the palette of indexed PNG output. The returned images are owned by the caller (the intermediate copies are disposed).
    /// </summary>
    private (ImageFrame[] Frames, Image[] Owned) ReduceImages(List<ImageFrame> images, bool sequential)
    {
        var owned = new Image[images.Count];
        var frames = new ImageFrame[images.Count];
        var floats = new Image?[images.Count];
        try
        {
            if (ReducedPixelFormat != PixelFormat)
            {
                var plan = CreateReductionPlan();
                Image.PrepareConversion(plan, images);
                for (var i = 0; i < images.Count; i++)
                {
                    floats[i] = Reduce(images[i], plan);
                }
            }

            var sources = new ImageFrame[images.Count];
            for (var i = 0; i < images.Count; i++)
            {
                sources[i] = floats[i]?.FrameCore(0) ?? images[i];
            }

            if (PngColorReduction.Applies(Options.Encoder!))
            {
                var reduction = _colorReduction ??= new PngColorReduction((PngEncoder)Options.Encoder!, Options.Configuration, Scope, CanvasSize, sequential);
                if (!sequential)
                {
                    reduction.Plan(sources);
                }

                for (var i = 0; i < images.Count; i++)
                {
                    owned[i] = reduction.Reduce(sources[i]);
                    floats[i]?.Dispose();
                    floats[i] = null;
                }
            }
            else
            {
                for (var i = 0; i < images.Count; i++)
                {
                    owned[i] = floats[i]!;
                    floats[i] = null;
                }
            }

            for (var i = 0; i < images.Count; i++)
            {
                frames[i] = owned[i].FrameCore(0);
            }

            return (frames, owned);
        }
        catch
        {
            foreach (var image in floats)
            {
                image?.Dispose();
            }

            foreach (var image in owned)
            {
                image?.Dispose();
            }

            throw;
        }
    }

    private PixelConversionPlan CreateReductionPlan()
        => PixelConversionPlan.Create(PixelFormat, ReducedPixelFormat, Options.Encoder!.FloatingPointConversion, sourceProfile: null, Format);

    private Image Reduce(ImageFrame frame, PixelConversionPlan plan)
    {
        var image = Image.CreateForDecoder(ReducedPixelFormat, Options.Configuration, CanvasSize, Scope);
        try
        {
            Image.ConvertFramePixels(frame, image.FrameCore(0), plan);
            return image;
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The preflight of one frame, shared by eager saves and sequential writes: the metadata policy of the per-frame
    /// settings (a cursor hotspot the output cannot store), then the codec's own checks.
    /// </summary>
    private void Preflight(ImageEncoderSession session, ImageFrame frame, bool isPoster)
    {
        MetadataWritePlan.ValidateFrameMetadata(frame.MetadataCore, Format, Options.Encoder!.MetadataHandling);
        session.ValidateFrame(frame, isPoster);
    }

    private void ValidateFrameShape(ImageFrame frame)
    {
        // Liveness first (ObjectDisposedException), then geometry and type: frames are never resized or converted implicitly
        var storage = frame.GetStorage();
        if (frame.PixelFormat != PixelFormat)
            throw new ArgumentException($"The frame has the pixel format {frame.PixelFormat}; the writer encodes {PixelFormat}.", nameof(frame));

        if (storage.Width != CanvasSize.Width || storage.Height != CanvasSize.Height)
            throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"The frame is {storage.Width}x{storage.Height} but the canvas is {CanvasSize.Width}x{CanvasSize.Height}."), nameof(frame));
    }

    private void ValidateCompletion()
    {
        if (FramesWritten == 0)
            throw new InvalidOperationException("No frame was written: an image has at least one displayed frame.");

        if (Options.ExpectedFrameCount is { } expected && FramesWritten != expected)
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"{FramesWritten} frame(s) were written but ImageWriterOptions.ExpectedFrameCount is {expected}."));
    }

    private ImageEncoderSession BeginOperation(CancellationToken cancellationToken)
    {
        var session = _session!;
        session.CancellationToken = cancellationToken;
        return session;
    }

    private void Run(bool isPoster, ImageFrame frame)
    {
        var session = BeginOperation(CancellationToken.None);
        try
        {
            Begin(session, isPoster, frame);
            Pump(session);
            OnWritten(isPoster);
        }
        catch
        {
            Fault();
            throw;
        }
        finally
        {
            session.CancellationToken = CancellationToken.None;
        }
    }

    private async ValueTask RunAsync(bool isPoster, ImageFrame frame, CancellationToken cancellationToken)
    {
        var session = BeginOperation(cancellationToken);
        try
        {
            Begin(session, isPoster, frame);
            await PumpAsync(session, cancellationToken).ConfigureAwait(false);
            OnWritten(isPoster);
        }
        catch
        {
            await FaultAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            session.CancellationToken = CancellationToken.None;
        }
    }

    private void Begin(ImageEncoderSession session, bool isPoster, ImageFrame frame)
    {
        if (isPoster)
        {
            session.BeginPosterFrame(frame);
        }
        else
        {
            session.BeginFrame(frame, FramesWritten);
        }
    }

    private void OnWritten(bool isPoster)
    {
        if (isPoster)
        {
            _posterWritten = true;
        }
        else
        {
            FramesWritten++;
        }
    }

    /// <summary>
    /// Gets whether an output keeps every byte in its buffer until completion: an animated WebP written to a non-seekable
    /// stream, whose RIFF size and flags are known only at the end (the format has no other way to store them).
    /// </summary>
    private static bool HoldsOutput(ImageOutputCapabilities capabilities, Stream? stream)
        => capabilities.RequiresSeekableOutput && capabilities.Format == ImageFormat.WebP && stream is { CanSeek: false };

    private void Pump(ImageEncoderSession session)
    {
        while (true)
        {
            session.CancellationToken.ThrowIfCancellationRequested();
            var done = session.Encode(_output);
            if (!_holdsOutput && (done || _output.ShouldFlush))
            {
                _output.FlushTo(_stream);
            }

            if (done)
                return;
        }
    }

    private async ValueTask PumpAsync(ImageEncoderSession session, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var done = session.Encode(_output);
            if (!_holdsOutput && (done || _output.ShouldFlush))
            {
                await _output.FlushToAsync(_stream, cancellationToken).ConfigureAwait(false);
            }

            if (done)
                return;
        }
    }

    /// <summary>Writes the session's patches over the already written output, then returns to the end of the output.</summary>
    private void ApplyPatches()
    {
        if (_holdsOutput)
        {
            _output.ApplyPatches();
            _output.FlushTo(_stream);
            return;
        }

        if (_output.Patches is not { Count: > 0 } patches)
            return;

        var end = _stream.Position;
        foreach (var (offset, data) in patches)
        {
            _stream.Position = _startPosition + offset;
            _stream.Write(data);
        }

        _stream.Position = end;
    }

    private async ValueTask ApplyPatchesAsync(CancellationToken cancellationToken)
    {
        if (_holdsOutput)
        {
            _output.ApplyPatches();
            await _output.FlushToAsync(_stream, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (_output.Patches is not { Count: > 0 } patches)
            return;

        var end = _stream.Position;
        foreach (var (offset, data) in patches)
        {
            _stream.Position = _startPosition + offset;
            await _stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        }

        _stream.Position = end;
    }

    private void OnCompleted()
    {
        _state = WriterState.Completed;
        ReleaseSession();
    }

    private void Fault()
    {
        MarkFaulted();

        // A failed path output is never published: delete the temporary file now (the destination is untouched)
        _file?.Abort();
    }

    /// <summary>The asynchronous counterpart of <see cref="Fault"/>, used by the asynchronous operations.</summary>
    private async ValueTask FaultAsync()
    {
        MarkFaulted();
        if (_file is not null)
        {
            await _file.AbortAsync().ConfigureAwait(false);
        }
    }

    private void MarkFaulted()
    {
        _state = WriterState.Faulted;
        ReleaseSession();
    }

    private void ReleaseSession()
    {
        _session?.Dispose();
        _session = null;
        _output.Dispose();
        if (_reducedFrames is not null)
        {
            foreach (var (_, reduced) in _reducedFrames)
            {
                reduced.Dispose();
            }

            _reducedFrames = null;
        }
    }
}
