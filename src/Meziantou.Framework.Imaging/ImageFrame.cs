using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging;

/// <summary>A borrowed view of one full-canvas displayed frame (or of the poster frame) of an <see cref="Image"/>.</summary>
/// <remarks>
/// <para>
/// Frames are owned by their image and are not disposable. A frame reference becomes invalid when the frame is removed,
/// when the poster frame is replaced, or when the image is disposed; using an invalid reference throws an
/// <see cref="ObjectDisposedException"/>. Moving frames and geometry operations keep frame identity: a reference keeps
/// designating the same logical frame after a successful resize or reorder.
/// </para>
/// <para>
/// Pixel access goes through scoped leases (<see cref="ProcessPixelBytes(PixelBytesAction)"/>,
/// <see cref="ImageFrame{TPixel}.ProcessPixelRows(PixelRowsAction{TPixel})"/>): the spans handed to a callback are valid
/// only during that callback. While a lease is active, disposing the image, structural edits, storage replacement and
/// conflicting pixel access throw an <see cref="InvalidOperationException"/>. Rows are contiguous, but the frame as a
/// whole is not guaranteed to be stored contiguously.
/// </para>
/// <para>
/// The accesses that can write pixels (the row and byte callbacks, the setter of the indexer, custom pixel rows) remove the
/// EXIF thumbnail of the image, which an edit makes stale, even when the callback only reads the pixels or throws. The getter
/// of the indexer and the copies keep it.
/// </para>
/// </remarks>
public abstract class ImageFrame
{
    private PixelStorage _storage;
    private FrameMetadata _metadata;

    private protected ImageFrame(Image image, PixelStorage storage, FrameMetadata metadata)
    {
        OwnerImage = image;
        _storage = storage;
        _metadata = metadata;
        metadata.Owner = this;
    }

    /// <summary>Gets the frame width, in pixels (always the canvas width).</summary>
    public int Width => Size.Width;

    /// <summary>Gets the frame height, in pixels (always the canvas height).</summary>
    public int Height => Size.Height;

    /// <summary>Gets the frame size (always the canvas size).</summary>
    /// <exception cref="ObjectDisposedException">The frame is no longer attached to a live image.</exception>
    public Size Size
    {
        get
        {
            var storage = GetStorage();
            return new Size(storage.Width, storage.Height);
        }
    }

    /// <summary>Gets the pixel format (always the image pixel format).</summary>
    public abstract PixelFormat PixelFormat { get; }

    /// <summary>Gets the mutable per-frame metadata, such as the display duration and the cursor hotspot.</summary>
    /// <exception cref="ObjectDisposedException">The frame is no longer attached to a live image.</exception>
    public FrameMetadata Metadata
    {
        get
        {
            _ = GetStorage();
            return MetadataCore;
        }
    }

    /// <summary>Gets the pixel storage without validation. Geometry transactions replace it (<see cref="ReplaceStorage"/>); removal disposes it.</summary>
    internal PixelStorage Storage => _storage;

    /// <summary>Gets the image this frame belongs to (pixel operations on a frame reconcile the image metadata).</summary>
    internal Image OwnerImage { get; }

    /// <summary>
    /// Gets or sets the metadata without validation. Only set while the owning image is being built (clones). The metadata
    /// is attached to this frame, which bounds its hotspot; a replaced instance is detached.
    /// </summary>
    internal FrameMetadata MetadataCore
    {
        get => _metadata;
        set
        {
            _metadata.Owner = null;
            value.Owner = this;
            _metadata = value;
        }
    }

    /// <summary>Gets a value indicating whether the frame is attached to a live image.</summary>
    internal bool IsValid => !_storage.IsDisposed;

    /// <summary>Gives scoped access to the visible pixel bytes, row by row, in the layout of <see cref="PixelFormat"/> (16-bit components in native endianness).</summary>
    /// <param name="action">The callback. It must not be asynchronous and must not retain the spans.</param>
    /// <exception cref="InvalidOperationException">A conflicting lease is active.</exception>
    /// <exception cref="ObjectDisposedException">The frame is no longer attached to a live image.</exception>
    public void ProcessPixelBytes(PixelBytesAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        using var lease = AcquireWritableLease();
        action(new PixelBytesAccessor(lease.Storage, lease.Token, PixelFormat));
    }

    /// <summary>Gives scoped access to the visible pixel bytes, passing caller state to avoid closure allocations.</summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <param name="state">The state passed to <paramref name="action"/>.</param>
    /// <param name="action">The callback. Use a static lambda to avoid allocations. It must not retain the spans.</param>
    /// <exception cref="InvalidOperationException">A conflicting lease is active.</exception>
    /// <exception cref="ObjectDisposedException">The frame is no longer attached to a live image.</exception>
    public void ProcessPixelBytes<TState>(TState state, PixelBytesAction<TState> action)
        where TState : allows ref struct
    {
        ArgumentNullException.ThrowIfNull(action);
        using var lease = AcquireWritableLease();
        action(new PixelBytesAccessor(lease.Storage, lease.Token, PixelFormat), state);
    }

    /// <summary>Copies the visible pixel bytes to a caller buffer. Bytes between rows (stride padding) are left untouched.</summary>
    /// <param name="destination">The destination buffer.</param>
    /// <param name="strideInBytes">
    /// The distance between the starts of two consecutive destination rows, in bytes, or 0 for tightly packed rows. Must be
    /// 0 or at least <c>Width * bytesPerPixel</c>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="strideInBytes"/> is invalid.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is too short (the last row only needs <c>Width * bytesPerPixel</c> bytes).</exception>
    /// <exception cref="InvalidOperationException">A conflicting lease is active.</exception>
    /// <exception cref="ObjectDisposedException">The frame is no longer attached to a live image.</exception>
    public void CopyPixelBytesTo(Span<byte> destination, int strideInBytes = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(strideInBytes);
        var storage = GetStorage();
        var rowLength = storage.RowLength;
        var stride = RowStride.Resolve(strideInBytes, rowLength, nameof(strideInBytes), "bytes");
        RowStride.EnsureLength(destination.Length, stride, rowLength, storage.Height, nameof(destination), "bytes");
        using var lease = storage.AcquireLease();
        lease.CopyRowsTo(destination, stride);
    }

    /// <summary>
    /// Copies the pixels of the frame to a caller buffer of a custom pixel type: the pixels are converted to its storage
    /// format (<see cref="ICustomPixel{TSelf}.StorageFormat"/>) with the rules of <see cref="Image.CloneAs{TPixel}(PixelConversionOptions?)"/>
    /// when the frame has another format, then to the custom pixels (<see cref="ICustomPixel{TSelf}.FromStorage"/>). Pixels
    /// between rows (stride padding) are left untouched.
    /// </summary>
    /// <typeparam name="TPixel">The custom pixel type.</typeparam>
    /// <param name="destination">The destination buffer.</param>
    /// <param name="strideInPixels">
    /// The distance between the starts of two consecutive destination rows, in pixels, or 0 for tightly packed rows. Must be
    /// 0 or at least <see cref="Width"/>.
    /// </param>
    /// <param name="options">The conversion options, or <see langword="null"/> for <see cref="PixelConversionOptions.Default"/>.</param>
    /// <exception cref="NotSupportedException">The storage format of <typeparamref name="TPixel"/> is not a built-in pixel format.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="strideInPixels"/> is invalid.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is too short (the last row only needs <see cref="Width"/> pixels).</exception>
    /// <exception cref="UnsupportedImageFeatureException">The conversion to the storage format would lose information that the options do not allow to lose (nothing is written).</exception>
    /// <exception cref="ImageResourceLimitException">The working row exceeds the allocation limit.</exception>
    /// <exception cref="InvalidOperationException">A conflicting lease is active.</exception>
    /// <exception cref="ObjectDisposedException">The frame is no longer attached to a live image.</exception>
    public void CopyCustomPixelDataTo<TPixel>(Span<TPixel> destination, int strideInPixels = 0, PixelConversionOptions? options = null)
        where TPixel : unmanaged, ICustomPixel<TPixel>
    {
        var format = CustomPixels.GetStorageFormat<TPixel>();
        ArgumentOutOfRangeException.ThrowIfNegative(strideInPixels);
        var storage = GetStorage();
        var width = storage.Width;
        var stride = RowStride.Resolve(strideInPixels, width, nameof(strideInPixels), "pixels");
        RowStride.EnsureLength(destination.Length, stride, width, storage.Height, nameof(destination), "pixels");
        PixelStorage? copy = null;
        try
        {
            ref var start = ref unsafe(Unsafe.As<TPixel, byte>(ref MemoryMarshal.GetReference(destination)));
            if (storage.Overlaps(in start, (((storage.Height - 1) * stride) + width) * CustomPixels.GetSize<TPixel>(), out _))
            {
                // The destination shares bytes with the wrapped memory, and its pixels may be larger: the rows are read from a copy
                copy = OwnerImage.Owner.Allocate(width, storage.Height, storage.BytesPerPixel, options: null, AllocationKind.Temporary);
                using var leases = PixelLeasePair.Acquire(storage, copy);
                leases.First.CopyTo(leases.Second);
            }

            CopyCustomPixels(copy ?? storage, format, destination, stride, width, options);
        }
        finally
        {
            copy?.Dispose();
        }
    }

    private void CopyCustomPixels<TPixel>(PixelStorage storage, PixelFormat format, Span<TPixel> destination, long stride, int width, PixelConversionOptions? options)
        where TPixel : unmanaged, ICustomPixel<TPixel>
    {
        var sourceLength = storage.RowLength;
        if (format == PixelFormat)
        {
            using var lease = storage.AcquireLease();
            for (var y = 0; y < storage.Height; y++)
            {
                TPixel.FromStorage(lease.GetRowBytes(y)[..sourceLength], destination.Slice(RowStride.GetOffset(y, stride), width));
            }

            return;
        }

        // Every row is checked before the first one is written
        var plan = PixelConversionPlan.Create(PixelFormat, format, options, OwnerImage.Metadata.IccProfile);
        Image.PrepareConversion(plan, [this]);
        using var row = CustomPixels.RentRow(OwnerImage.Owner.Scope, width, PixelFormats.GetBytesPerPixel(format));
        using (var lease = storage.AcquireLease())
        {
            for (var y = 0; y < storage.Height; y++)
            {
                _ = plan.ConvertRow(lease.GetRowBytes(y)[..sourceLength], row.Span);
                TPixel.FromStorage(row.Span, destination.Slice(RowStride.GetOffset(y, stride), width));
            }
        }
    }

    /// <summary>
    /// Gives the pixels of the frame, row by row, as pixels of a custom pixel type that the callback may change: each row
    /// is converted from the storage format (<see cref="ICustomPixel{TSelf}.FromStorage"/>), given to the callback, and
    /// converted back (<see cref="ICustomPixel{TSelf}.ToStorage"/>). The frame must have the storage format of the type.
    /// </summary>
    /// <typeparam name="TPixel">The custom pixel type.</typeparam>
    /// <param name="action">The callback, called once per row from the top. It must not retain the span.</param>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">The storage format of <typeparamref name="TPixel"/> is not a built-in pixel format.</exception>
    /// <exception cref="InvalidOperationException">The frame does not have the storage format of <typeparamref name="TPixel"/> (convert the image first with <see cref="Image.CloneAs{TPixel}(PixelConversionOptions?)"/>), or a conflicting lease is active.</exception>
    /// <exception cref="ImageResourceLimitException">The working row exceeds the allocation limit.</exception>
    /// <exception cref="ObjectDisposedException">The frame is no longer attached to a live image.</exception>
    /// <remarks>An exception of the callback stops the processing: the rows before it are already changed.</remarks>
    public void ProcessCustomPixelRows<TPixel>(CustomPixelRowAction<TPixel> action)
        where TPixel : unmanaged, ICustomPixel<TPixel>
    {
        ArgumentNullException.ThrowIfNull(action);
        var format = CustomPixels.GetStorageFormat<TPixel>();
        if (format != PixelFormat)
            throw new InvalidOperationException($"The frame stores {PixelFormat} pixels, but the pixel type '{typeof(TPixel).FullName}' converts from and to {format} pixels. Convert the image first (CloneAs), or copy its pixels with CopyCustomPixelDataTo.");

        var storage = GetStorage();
        var width = storage.Width;
        var rowLength = storage.RowLength;
        using var row = CustomPixels.RentRow(OwnerImage.Owner.Scope, width, CustomPixels.GetSize<TPixel>());
        var pixels = unsafe(MemoryMarshal.Cast<byte, TPixel>(row.Span))[..width];
        using var lease = AcquireWritableLease();
        for (var y = 0; y < storage.Height; y++)
        {
            var bytes = lease.GetRowBytes(y)[..rowLength];
            TPixel.FromStorage(bytes, pixels);
            action(pixels, y);
            TPixel.ToStorage(pixels, bytes);
        }
    }

    /// <summary>Draws on this frame only.</summary>
    /// <remarks>
    /// The callback runs once, while the pixels of the frame are leased. See <see cref="DrawingCanvas"/> for the
    /// coordinates and the rendering rules, and <see cref="Image.Draw(DrawingAction, CancellationToken)"/> to draw on every
    /// frame of an image.
    /// </remarks>
    /// <param name="action">The callback that draws. It must not be asynchronous and must not retain the canvas.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests. It is checked by every drawing call.</param>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A conflicting lease is active.</exception>
    /// <exception cref="ImageResourceLimitException">The working storage would exceed the allocation limit.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled. The shapes already drawn stay, and some rows of the one being drawn may be painted.</exception>
    /// <exception cref="ObjectDisposedException">The frame is no longer attached to a live image.</exception>
    public void Draw(DrawingAction action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        using var session = BeginDrawing(cancellationToken);
        action(new DrawingCanvas(session));
    }

    /// <summary>Draws on this frame only, passing caller state to avoid closure allocations.</summary>
    /// <typeparam name="TState">The type of the state.</typeparam>
    /// <param name="state">The state passed to <paramref name="action"/>.</param>
    /// <param name="action">The callback that draws. Use a static lambda to avoid allocations. It must not retain the canvas.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests. It is checked by every drawing call.</param>
    /// <exception cref="ArgumentNullException"><paramref name="action"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A conflicting lease is active.</exception>
    /// <exception cref="ImageResourceLimitException">The working storage would exceed the allocation limit.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled. The shapes already drawn stay, and some rows of the one being drawn may be painted.</exception>
    /// <exception cref="ObjectDisposedException">The frame is no longer attached to a live image.</exception>
    public void Draw<TState>(TState state, DrawingAction<TState> action, CancellationToken cancellationToken = default)
        where TState : allows ref struct
    {
        ArgumentNullException.ThrowIfNull(action);
        using var session = BeginDrawing(cancellationToken);
        action(new DrawingCanvas(session), state);
    }

    /// <summary>
    /// Encodes this frame to a file as a still image, without copying its pixels. The file is written to a temporary file in
    /// the same directory and published only after encoding succeeds; on failure an existing file at <paramref name="path"/>
    /// is left unchanged.
    /// </summary>
    /// <remarks>
    /// The output is the one of <c>image.CloneFrame(index).Save(path, encoder)</c> (or of <see cref="Image.ClonePosterFrame"/>
    /// for the poster frame): the pixels and the metadata of this frame (duration, cursor hotspot) with the metadata of its
    /// image, and no animation settings and no poster. The rules that prevent a silent loss apply to the frame as they apply
    /// to that image: for example, alpha needs <see cref="JpegEncoder.BackgroundColor"/> to be written to JPEG.
    /// </remarks>
    /// <param name="path">The destination path.</param>
    /// <param name="encoder">
    /// The encoder, or <see langword="null"/> to select it from the file extension, as <see cref="Image.Save(string, ImageEncoder?)"/> does.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty, or <paramref name="encoder"/> is <see langword="null"/> and the extension is not recognized.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The frame cannot be encoded without a loss that the encoder settings do not allow (alpha, precision, metadata, canvas size).</exception>
    /// <exception cref="InvalidOperationException">A pixel lease is active on this frame.</exception>
    /// <exception cref="IOException">An I/O error occurred.</exception>
    /// <exception cref="ObjectDisposedException">The frame is no longer attached to a live image.</exception>
    public void Save(string path, ImageEncoder? encoder = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        EnsureNotLeased();
        encoder ??= ImageEncoder.FromPath(path, OwnerImage.Configuration);
        OwnerImage.SaveFrame(this, path, encoder);
    }

    /// <summary>Encodes this frame to a stream as a still image, without copying its pixels, starting at the current position of the stream. The stream is left open.</summary>
    /// <remarks>The output is the one of <see cref="Save(string, ImageEncoder?)"/>.</remarks>
    /// <param name="stream">The writable destination stream.</param>
    /// <param name="encoder">The encoder. Required, as a stream has no file name to infer the format from.</param>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> or <paramref name="encoder"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not writable, or not seekable and the output needs to seek (compressed TIFF and OpenEXR, DNG, ANI).</exception>
    /// <exception cref="UnsupportedImageFeatureException">The frame cannot be encoded without a loss that the encoder settings do not allow.</exception>
    /// <exception cref="InvalidOperationException">A pixel lease is active on this frame.</exception>
    /// <exception cref="IOException">An I/O error occurred.</exception>
    /// <exception cref="ObjectDisposedException">The frame is no longer attached to a live image.</exception>
    public void Save(Stream stream, ImageEncoder encoder)
    {
        Image.ValidateWritableStream(stream);
        ArgumentNullException.ThrowIfNull(encoder);
        EnsureNotLeased();
        OwnerImage.SaveFrame(this, stream, encoder);
    }

    /// <summary>Asynchronously encodes this frame to a file as a still image, with the output and the atomic-publication guarantees of <see cref="Save(string, ImageEncoder?)"/>.</summary>
    /// <param name="path">The destination path.</param>
    /// <param name="encoder">The encoder, or <see langword="null"/> to select it from the file extension.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests. On cancellation, no file is published.</param>
    /// <returns>A task that completes when the file has been published.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="path"/> is empty, or <paramref name="encoder"/> is <see langword="null"/> and the extension is not recognized.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The frame cannot be encoded without a loss that the encoder settings do not allow.</exception>
    /// <exception cref="InvalidOperationException">A pixel lease is active on this frame.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    /// <exception cref="ObjectDisposedException">The frame is no longer attached to a live image.</exception>
    public Task SaveAsync(string path, ImageEncoder? encoder = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        EnsureNotLeased();
        encoder ??= ImageEncoder.FromPath(path, OwnerImage.Configuration);
        return OwnerImage.SaveFrameAsync(this, path, encoder, cancellationToken);
    }

    /// <summary>Asynchronously encodes this frame to a stream as a still image, starting at the current position of the stream. The stream is left open.</summary>
    /// <param name="stream">The writable destination stream.</param>
    /// <param name="encoder">The encoder.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the frame has been written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> or <paramref name="encoder"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not writable, or not seekable and the output needs to seek.</exception>
    /// <exception cref="UnsupportedImageFeatureException">The frame cannot be encoded without a loss that the encoder settings do not allow.</exception>
    /// <exception cref="InvalidOperationException">A pixel lease is active on this frame.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    /// <exception cref="ObjectDisposedException">The frame is no longer attached to a live image.</exception>
    public Task SaveAsync(Stream stream, ImageEncoder encoder, CancellationToken cancellationToken = default)
    {
        Image.ValidateWritableStream(stream);
        ArgumentNullException.ThrowIfNull(encoder);
        EnsureNotLeased();
        return OwnerImage.SaveFrameAsync(this, stream, encoder, cancellationToken);
    }

    /// <summary>Converts a paint color to the pixel type of the frame (see <see cref="DrawingKernels.ConvertColor{TPixel}"/>).</summary>
    internal abstract DrawingColor ConvertDrawingColor(Rgba64 color);

    /// <summary>Converts paint colors to the pixel type of the frame: four samples per color, laid out as <see cref="DrawingColor"/>.</summary>
    internal abstract void ConvertDrawingColors(ReadOnlySpan<Rgba64> colors, Span<ushort> destination);

    /// <summary>Reads pixels of a row as 16-bit colors for a drawing, with the rules of pixel conversion (see <see cref="DrawingKernels.ReadColors{TPixel}"/>). The caller holds the lease of the storage.</summary>
    internal abstract void ReadRgba64(PixelStorage storage, int y, int x, Span<Rgba64> destination);

    /// <summary>Reads pixels of a row as 16-bit colors outside of a drawing, with the rules and the failures of pixel conversion. The caller holds the lease of the storage.</summary>
    internal abstract void ReadConvertedRgba64(PixelStorage storage, int y, int x, Span<Rgba64> destination);

    /// <summary>
    /// Reads pixels of a row as paint colors of a frame of the same pixel type, laid out as <see cref="DrawingColor"/>
    /// (see <see cref="DrawingKernels.ReadDrawingColors{TPixel}"/>). The caller holds the lease of the storage.
    /// </summary>
    internal abstract void ReadDrawingColors(PixelStorage storage, int y, int x, Span<ushort> destination);

    /// <summary>
    /// Composites a paint over a run of pixels, weighted by their coverage, with the kernel of the frame pixel type. The
    /// drawing session holds the lease of the storage for its whole duration.
    /// </summary>
    internal abstract void CompositePixels(PixelStorage storage, int y, int x, ReadOnlySpan<uint> coverage, scoped in DrawingSource source);

    /// <summary>Gets a value indicating whether <see cref="CompositePixels"/> writes the same samples to every pixel of a run of full coverage, whatever they were (see <see cref="DrawingKernels.IsUniformOverFullCoverage{TPixel}"/>).</summary>
    internal abstract bool IsUniformOverFullCoverage(scoped in DrawingSource source, int length);

    /// <summary>Computes the colors a color matrix gives to pixels of a row, as paint colors (see <see cref="ColorMatrixKernel"/>). The caller holds the lease of the storage.</summary>
    internal abstract void ApplyColorMatrix(PixelStorage storage, int y, int x, ColorMatrix matrix, Span<ushort> destination);

    /// <summary>Stores the colors <see cref="ApplyColorMatrix"/> gave to pixels of a row. The caller holds the lease of the storage.</summary>
    internal abstract void WriteColorMatrixResult(PixelStorage storage, int y, int x, ReadOnlySpan<ushort> colors);

    /// <summary>Mirrors the leased pixels in place with the kernel of the frame pixel type.</summary>
    internal abstract void FlipPixels(scoped in PixelLease lease, FlipMode mode, CancellationToken cancellationToken);

    /// <summary>Converts the leased pixels to grayscale in place with the kernel of the frame pixel type.</summary>
    internal abstract void GrayscalePixels(scoped in PixelLease lease, CancellationToken cancellationToken);

    /// <summary>Gives a color to the leased pixels within a tolerance of another one, in place, with the kernel of the frame pixel type.</summary>
    internal abstract void ReplaceColorPixels(scoped in PixelLease lease, Rgba64 color, Rgba64 replacement, int tolerance, CancellationToken cancellationToken);

    /// <summary>Writes a region of the leased source, permuted by <paramref name="transform"/>, to the leased destination (geometry transactions).</summary>
    internal abstract void TransformPixels(scoped in PixelLease source, scoped in PixelLease destination, Rectangle region, OrientationTransform transform, CancellationToken cancellationToken);

    /// <summary>Resamples the leased source to the leased destination with the scalar reference resampler (resize transactions).</summary>
    internal abstract void ResizePixels(scoped in PixelLease source, scoped in PixelLease destination, ResizePlan plan, CancellationToken cancellationToken);

    /// <summary>Writes the leased source, transformed by the geometry of <paramref name="plan"/>, to the leased destination (transformation transactions).</summary>
    internal abstract void WarpPixels(scoped in PixelLease source, scoped in PixelLease destination, WarpPlan plan, CancellationToken cancellationToken);

    /// <summary>Convolves the leased pixels in place with the kernel of the frame pixel type.</summary>
    internal abstract void ConvolvePixels(scoped in PixelLease lease, ConvolutionPlan plan, CancellationToken cancellationToken);

    /// <summary>Blurs the leased pixels in place with the box blur of the frame pixel type.</summary>
    internal abstract void BoxBlurPixels(scoped in PixelLease lease, BoxBlurPlan plan, CancellationToken cancellationToken);

    /// <summary>Replaces the leased pixels in place with the medians of their neighborhoods.</summary>
    internal abstract void MedianPixels(scoped in PixelLease lease, MedianPlan plan, CancellationToken cancellationToken);

    /// <summary>Replaces the blocks of the leased pixels by their means, in place (<see cref="EffectKernels.Pixelate{TPixel}"/>).</summary>
    internal abstract void PixelatePixels(scoped in PixelLease lease, int size, EffectScratch scratch, CancellationToken cancellationToken);

    /// <summary>Applies the oil painting effect to the leased pixels, in place (<see cref="EffectKernels.OilPaint{TPixel}"/>).</summary>
    internal abstract void OilPaintPixels(scoped in PixelLease lease, int levels, int radius, EffectScratch scratch, CancellationToken cancellationToken);

    /// <summary>Composites the leased pixels over an opaque background, in place (<see cref="EffectKernels.Flatten{TPixel}"/>).</summary>
    internal abstract void FlattenPixels(scoped in PixelLease lease, Rgba64 background, int maxDegreeOfParallelism, CancellationToken cancellationToken);

    /// <summary>Converts the colors of the leased source to the leased destination with an ICC conversion (color profile transactions), with the input tables of 16-bit samples when given.</summary>
    internal abstract void ConvertColorPixels(scoped in PixelLease source, scoped in PixelLease destination, IccPipeline pipeline, IccUInt16InputTables? uint16Tables, CancellationToken cancellationToken);

    /// <summary>Runs the current pass of an auto-crop analysis over the leased pixels, which are only read.</summary>
    internal abstract void AutoCropAnalyzePixels(scoped in PixelLease lease, AutoCropAnalyzer analyzer, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the rectangle of the leased source located at <paramref name="origin"/> to the leased destination, filling
    /// what lies outside the source with the background of <paramref name="fill"/> (geometry transactions): its typed
    /// background when it is an analysis of the frame pixel type, otherwise its <see cref="AutoCropAnalysis.BackgroundColor"/>,
    /// which must then be exactly representable in the frame pixel format.
    /// </summary>
    internal abstract void ExtendPixels(scoped in PixelLease source, scoped in PixelLease destination, Point origin, AutoCropAnalysis fill, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the rectangle of the leased source located at <paramref name="origin"/> to the leased destination, filling
    /// what lies outside the source with <paramref name="fill"/> converted to the frame pixel format (geometry transactions).
    /// </summary>
    internal abstract void ExtendPixels(scoped in PixelLease source, scoped in PixelLease destination, Point origin, Rgba64 fill, CancellationToken cancellationToken);

    /// <summary>
    /// Leases the pixels for a caller that can write them: the EXIF thumbnail of the image, which the edit makes stale, is
    /// removed first, so that it is never kept when the caller writes pixels, then throws.
    /// </summary>
    private protected PixelLease AcquireWritableLease()
    {
        var lease = GetStorage().AcquireLease();
        OwnerImage.Metadata.RemoveStaleThumbnail();
        return lease;
    }

    /// <summary>Replaces the storage after a committed geometry transaction; the frame keeps its identity.</summary>
    /// <param name="storage">The replacement storage, owned by the same image.</param>
    internal void ReplaceStorage(PixelStorage storage) => _storage = storage;

    /// <summary>Gets the storage of an attached frame.</summary>
    /// <exception cref="ObjectDisposedException">The frame was removed, replaced, or its image was disposed.</exception>
    internal PixelStorage GetStorage()
    {
        var storage = _storage;
        if (storage.IsDisposed)
            ThrowDetached();

        return storage;
    }

    /// <summary>Validates that the pixels of an attached frame can be read now, before a save creates any output.</summary>
    /// <exception cref="ObjectDisposedException">The frame is no longer attached to a live image.</exception>
    /// <exception cref="InvalidOperationException">A pixel lease is active on this frame.</exception>
    private void EnsureNotLeased()
    {
        using var lease = GetStorage().AcquireLease();
    }

    private DrawingSession BeginDrawing(CancellationToken cancellationToken)
    {
        var storage = GetStorage();
        cancellationToken.ThrowIfCancellationRequested();
        return DrawingSession.Begin(OwnerImage, [this], [storage], cancellationToken);
    }

    [DoesNotReturn]
    private static void ThrowDetached()
        => throw new ObjectDisposedException(nameof(ImageFrame), "The frame is no longer attached to a live image: it was removed or replaced, or its image was disposed.");
}
