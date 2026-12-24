using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging;

/// <summary>An owned, disposable image whose frames store pixels of type <typeparamref name="TPixel"/>.</summary>
/// <typeparam name="TPixel">
/// The pixel type: <see cref="Rgba32"/>, <see cref="Bgra32"/>, <see cref="Rgb24"/>, <see cref="Rgba64"/>,
/// <see cref="Gray8"/>, <see cref="Gray16"/>, <see cref="RgbaFloat"/>, <see cref="RgbaHalf"/>, <see cref="La16"/>,
/// <see cref="La32"/>, <see cref="Rgb48"/>, <see cref="A8"/>, <see cref="Argb32"/>, <see cref="Abgr32"/>,
/// <see cref="Bgr565"/>, <see cref="Rgba1010102"/>, <see cref="Cmyk32"/> or <see cref="Cmyk64"/>. Other unmanaged types are
/// rejected with a <see cref="NotSupportedException"/>.
/// </typeparam>
/// <remarks>See <see cref="Image"/> for the ownership, frame and atomicity contract.</remarks>
public sealed class Image<TPixel> : Image
    where TPixel : unmanaged
{
    private readonly ImageFrameCollection<TPixel> _frames;

    /// <summary>Initializes a new single-frame still image whose pixels are all zero (transparent black, or black for formats without alpha).</summary>
    /// <param name="width">The width. Must be positive.</param>
    /// <param name="height">The height. Must be positive.</param>
    /// <param name="configuration">The configuration, or <see langword="null"/> for <see cref="ImageConfiguration.Default"/>.</param>
    /// <exception cref="NotSupportedException"><typeparamref name="TPixel"/> is not a built-in pixel struct.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is not positive.</exception>
    /// <exception cref="ImageResourceLimitException">The image exceeds a configured limit.</exception>
    /// <remarks>An image of a floating-point pixel type is labeled as linear light (<see cref="ColorTransferFunction.Linear"/>).</remarks>
    public Image(int width, int height, ImageConfiguration? configuration = null)
        : this(ValidateCanvas(width, height, configuration), new Size(width, height), scope: null, layoutOptions: null)
    {
        LabelNewImage();
    }

    /// <summary>Initializes a new single-frame still image filled with the specified pixel value.</summary>
    /// <param name="width">The width. Must be positive.</param>
    /// <param name="height">The height. Must be positive.</param>
    /// <param name="fill">The value of every pixel.</param>
    /// <param name="configuration">The configuration, or <see langword="null"/> for <see cref="ImageConfiguration.Default"/>.</param>
    /// <exception cref="NotSupportedException"><typeparamref name="TPixel"/> is not a built-in pixel struct.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is not positive.</exception>
    /// <exception cref="ImageResourceLimitException">The image exceeds a configured limit.</exception>
    /// <remarks>An image of a floating-point pixel type is labeled as linear light (<see cref="ColorTransferFunction.Linear"/>).</remarks>
    public Image(int width, int height, TPixel fill, ImageConfiguration? configuration = null)
        : this(ValidateCanvas(width, height, configuration), new Size(width, height), scope: null, layoutOptions: null)
    {
        LabelNewImage();
        // Storage is zeroed on allocation: only a non-zero value needs to be written
        if (unsafe(MemoryMarshal.AsBytes(new ReadOnlySpan<TPixel>(in fill))).ContainsAnyExcept((byte)0))
        {
            using var lease = FrameCore(0).Storage.AcquireLease();
            for (var y = 0; y < height; y++)
            {
                lease.GetRow<TPixel>(y).Fill(fill);
            }
        }
    }

    /// <summary>
    /// Initializes a new single-frame still image with a zeroed frame (unless <paramref name="clearPixels"/> is <see langword="false"/>). This is the internal construction hook used by
    /// imports, clones and decoders: <paramref name="configuration"/> and <paramref name="size"/> must already be validated
    /// (<see cref="ImageResourceLimits.EnsureCanvasWithinLimits(long, long)"/>).
    /// </summary>
    /// <param name="configuration">The configuration captured by the image.</param>
    /// <param name="size">The canvas size.</param>
    /// <param name="scope">
    /// The allocation scope, or <see langword="null"/> for a new one. Sequential readers pass their scope so that the
    /// images they return stay charged to it until those images are disposed, even after the reader is disposed.
    /// </param>
    /// <param name="layoutOptions">The storage layout (tests use it to force segmented or padded rows), or <see langword="null"/> for the default.</param>
    /// <param name="clearPixels">
    /// <see langword="false"/> when the caller writes every row of the first frame before the image is used, and disposes
    /// of it when it fails before: its pixels are then not zeroed.
    /// </param>
    internal Image(ImageConfiguration configuration, Size size, AllocationScope? scope, PixelStorageLayoutOptions? layoutOptions, bool clearPixels = true)
        : base(configuration, size, scope, layoutOptions)
    {
        _ = PixelFormats.GetPixelFormat<TPixel>();
        _frames = new ImageFrameCollection<TPixel>(this);
        AppendFrameCore(new FrameMetadata(), clearPixels);
    }

    /// <summary>
    /// Initializes a new single-frame still image over memory the caller owns (<see cref="Image.WrapMemory{TPixel}(Memory{byte}, int, int, int, Action?, ImageConfiguration?)"/>):
    /// the arguments are validated, and the memory holds <paramref name="size"/> rows at <paramref name="stride"/>.
    /// </summary>
    internal Image(ImageConfiguration configuration, Size size, Memory<byte> memory, nint pointer, long stride, Action? release)
        : base(configuration, size, scope: null, layoutOptions: null)
    {
        _frames = new ImageFrameCollection<TPixel>(this);
        var layout = PixelStorageLayout.CreateExternal(size.Width, size.Height, PixelFormats.GetBytesPerPixel(PixelFormats.GetPixelFormat<TPixel>()), stride);
        AppendFrameCore(Owner.AttachExternal(layout, memory, pointer, release), new FrameMetadata());
        LabelNewImage();
    }

    /// <inheritdoc />
    public override PixelFormat PixelFormat => PixelFormats.GetPixelFormat<TPixel>();

    /// <summary>Gets the typed view of the displayed frames. The frame objects are the same as those of the untyped <see cref="Image.Frames"/>.</summary>
    /// <exception cref="ObjectDisposedException">The image is disposed.</exception>
    public override ImageFrameCollection<TPixel> Frames
    {
        get
        {
            ThrowIfDisposed();
            return _frames;
        }
    }

    /// <summary>Gets the typed poster frame, or <see langword="null"/> if none.</summary>
    /// <exception cref="ObjectDisposedException">The image is disposed.</exception>
    public override ImageFrame<TPixel>? PosterFrame
    {
        get
        {
            ThrowIfDisposed();
            return (ImageFrame<TPixel>?)PosterCore;
        }
    }

    /// <inheritdoc />
    public override Image<TPixel> Clone()
    {
        ThrowIfDisposed();

        // Every row of every frame is copied before the clone is returned: they are not zeroed
        var clone = new Image<TPixel>(Configuration, Size, scope: null, LayoutOptions, clearPixels: false);
        try
        {
            clone.CopyFrameFrom(FrameCore(0), 0);
            for (var i = 1; i < FrameCountCore; i++)
            {
                CopyPixels(FrameCore(i), clone.AppendFrameUnchecked(FrameCore(i).MetadataCore.Clone(), clear: false));
            }

            if (PosterCore is { } poster)
            {
                CopyPixels(poster, clone.AttachPosterFrameUnchecked(poster.MetadataCore.Clone(), clear: false));
            }

            clone.CopyImageStateFrom(Metadata.Clone(), Animation);
            return clone;
        }
        catch
        {
            clone.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public override Image<TPixel> CloneFrame(int index)
    {
        ThrowIfDisposed();
        if ((uint)index >= (uint)FrameCountCore)
            throw new ArgumentOutOfRangeException(nameof(index), index, "The frame index is out of range.");

        return CloneStill(FrameCore(index));
    }

    /// <inheritdoc />
    public override Image<TPixel> ClonePosterFrame()
    {
        ThrowIfDisposed();
        var poster = PosterCore ?? throw new InvalidOperationException("The image has no poster frame.");
        return CloneStill(poster);
    }

    /// <inheritdoc />
    public override ImageFrame<TPixel> AppendFrame() => (ImageFrame<TPixel>)AppendBlankFrame();

    /// <inheritdoc />
    public override ImageFrame<TPixel> AppendFrame(ImageFrame source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return (ImageFrame<TPixel>)InsertFrameCopy(Frames.Count, source, "append a frame");
    }

    /// <inheritdoc />
    public override ImageFrame<TPixel> InsertFrame(int index, ImageFrame source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return (ImageFrame<TPixel>)InsertFrameCopy(index, source, "insert a frame");
    }

    /// <inheritdoc />
    public override ImageFrame<TPixel> SetPosterFrame(ImageFrame source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return (ImageFrame<TPixel>)SetPosterFrameCopy(source);
    }

    /// <summary>Gets a displayed frame without validation.</summary>
    internal ImageFrame<TPixel> FrameAt(int index) => (ImageFrame<TPixel>)FrameCore(index);

    /// <summary>
    /// Appends a zeroed frame without the structural checks of <see cref="AppendFrame()"/> (no lease or frame-count check):
    /// used while building an image that is not yet visible to callers (clones, conversions, decoders that charge frames
    /// through their own <see cref="InputResourceTracker"/>).
    /// </summary>
    /// <param name="metadata">The metadata of the frame, or <see langword="null"/> for the default ones.</param>
    /// <param name="clear"><see langword="false"/> when the caller writes every row before the image is used, and disposes of the image when it fails before: the frame is then not zeroed.</param>
    internal ImageFrame<TPixel> AppendFrameUnchecked(FrameMetadata? metadata = null, bool clear = true) => (ImageFrame<TPixel>)AppendFrameCore(metadata ?? new FrameMetadata(), clear);

    /// <summary>Attaches a poster frame to an image under construction that has none, zeroed unless <paramref name="clear"/> is <see langword="false"/> (see <see cref="AppendFrameUnchecked"/>).</summary>
    internal ImageFrame<TPixel> AttachPosterFrameUnchecked(FrameMetadata? metadata = null, bool clear = true) => (ImageFrame<TPixel>)AttachPosterFrameCore(metadata ?? new FrameMetadata(), clear);

    private protected override ImageFrame CreateFrame(PixelStorage storage, FrameMetadata metadata) => new ImageFrame<TPixel>(this, storage, metadata);

    internal override AutoCropAnalysis<TPixel> CreateAutoCropAnalysis(bool success, Rectangle bounds, Rgba64 backgroundColor, double weightX, double weightY, RgbaFloat? floatingPointBackground = null)
    {
        // A floating-point background is a pixel of the image (finite, a half when the pixels are halves): it converts exactly
        TPixel background = default;
        if (floatingPointBackground is { } exact && PixelConverter.IsFloat<TPixel>())
        {
            PixelConverter.ConvertRow(new ReadOnlySpan<RgbaFloat>(in exact), new Span<TPixel>(ref background));
        }
        else
        {
            PixelConverter.ConvertRow(new ReadOnlySpan<Rgba64>(in backgroundColor), new Span<TPixel>(ref background));
        }

        return new AutoCropAnalysis<TPixel>(success, Size, bounds, backgroundColor, background, weightX, weightY);
    }

    internal override bool IsAnalysisOfThisPixelType(AutoCropAnalysis analysis) => analysis is AutoCropAnalysis<TPixel>;

    private static ImageConfiguration ValidateCanvas(int width, int height, ImageConfiguration? configuration)
    {
        _ = PixelFormats.GetPixelFormat<TPixel>();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        configuration ??= ImageConfiguration.Default;
        configuration.Limits.EnsureCanvasWithinLimits(width, height);
        return configuration;
    }

    /// <summary>Creates a new still image from one frame: pixels, a copy of the frame metadata and of the image metadata; no animation settings and no poster.</summary>
    private Image<TPixel> CloneStill(ImageFrame source)
    {
        // Every row is copied before the image is returned: they are not zeroed
        var result = new Image<TPixel>(Configuration, Size, scope: null, LayoutOptions, clearPixels: false);
        try
        {
            result.CopyFrameFrom(source, 0);
            result.CopyImageStateFrom(Metadata.Clone(), animation: null);
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private void CopyFrameFrom(ImageFrame source, int index)
    {
        var destination = FrameCore(index);
        destination.MetadataCore = source.MetadataCore.Clone();
        CopyPixels(source, destination);
    }
}
