namespace Meziantou.Framework.WebPlatform.Rendering;

/// <summary>
/// An image the display list draws: the image of an <c>img</c> element, of a poster frame, of a CSS image or a bitmap (a snapshot
/// of a canvas, an <c>ImageBitmap</c>). The encoded bytes are kept only when a <see cref="RenderingBackend"/> may need them (when
/// it is configured); the image is decoded by the backend when it is first drawn, and the decoded image is cached
/// (see <see cref="DecodedImageCache"/> for the memory of the images of a page).
/// </summary>
/// <remarks>
/// <para>
/// An image resource has variants that share its bytes and its decoder: the image with or without its EXIF orientation
/// (<see cref="WithOrientation"/>, <c>image-orientation</c>), and the frames of an animated image (<see cref="GetFrame"/>). Each
/// variant caches its decoded pixels; only the last decoded frames of an animation are kept.
/// </para>
/// <para>
/// The frame of an animated image displayed at a time (<see cref="GetDisplayedFrame"/>) depends on the time elapsed since the
/// image became available, on the clock of its event loop (the virtual clock of the tests): the animation is shared by the
/// elements that display the same image, as in the browsers (<c>image-animation: normal</c>). The other values of
/// <c>image-animation</c> give the position of the animation of an element (<see cref="ImageAnimationTimelines"/>,
/// <see cref="GetFrameAt"/>).
/// </para>
/// </remarks>
internal sealed class PaintImage
{
    /// <summary>
    /// The duration of the frames whose encoded duration is 10ms or less, in milliseconds: as in the browsers, such frames are
    /// displayed for 100ms (many GIF images were made for the user agents that did not honor the short durations).
    /// </summary>
    private const double ShortFrameDuration = 100;

    /// <summary>The number of decoded frames of an animated image kept in memory (the frames displayed most recently).</summary>
    private const int MaxDecodedFrames = 2;

    private readonly ImageResource _resource;

    // The decoded pixels: written under the lock of the resource, but for ReleaseDecodedPixels
    private volatile DecodedPixels? _decoded;
    private bool _decodeFailed;

    // The entry of the pixels released by ReleaseDecodedImage, which are still counted
    private DecodedImageCache.Entry? _releasedEntry;

    /// <summary>Creates an image from its resource.</summary>
    /// <param name="url">The URL of the image (for the dumps), or an empty string.</param>
    /// <param name="width">The natural width of the image in image pixels, with its EXIF orientation.</param>
    /// <param name="height">The natural height of the image in image pixels, with its EXIF orientation.</param>
    /// <param name="data">The encoded bytes of the image, or empty when they are not kept.</param>
    /// <param name="mimeType">The MIME type essence of the resource, or null.</param>
    /// <param name="orientation">The EXIF orientation of the image (<see cref="ImageMetadata.GetExifOrientation"/>), applied by this image.</param>
    public PaintImage(string url, double width, double height, ReadOnlyMemory<byte> data, string? mimeType, ExifOrientation orientation = ExifOrientation.TopLeft)
    {
        _resource = new ImageResource(data, mimeType, orientation);
        _resource.Root = this;
        Url = url;
        Width = width;
        Height = height;
        Orientation = orientation;
    }

    /// <summary>Creates an image from a bitmap of a backend (e.g. the snapshot of a canvas).</summary>
    public PaintImage(string url, RenderingBackend backend, RenderingImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        _resource = new ImageResource(default, mimeType: null, ExifOrientation.TopLeft);
        _resource.Root = this;
        Url = url;
        Width = image.Width;
        Height = image.Height;
        Orientation = ExifOrientation.TopLeft;
        _decoded = new DecodedPixels(backend, image, CacheEntry: null);
    }

    /// <summary>
    /// Creates an image that has the encoded bytes and the animation clock of the resource of this image, but shares nothing
    /// else with it: what this image decodes can be collected while the new image is kept.
    /// </summary>
    internal PaintImage CreateWithoutDecodedPixels()
    {
        var root = Root;
        return new(root.Url, root.Width, root.Height, Data, MimeType, _resource.EncodedOrientation)
        {
            IsCorsSameOrigin = IsCorsSameOrigin,
            ContentDpr = ContentDpr,
            AnimationClock = AnimationClock,
            IsAnimated = IsAnimated,
            DecodedImages = DecodedImages,
        };
    }

    /// <summary>Creates a variant of an image: another orientation or another frame.</summary>
    private PaintImage(PaintImage root, ExifOrientation orientation, int frame)
    {
        _resource = root._resource;
        Url = root.Url;
        var swap = orientation.SwapsAxes() != root.Orientation.SwapsAxes();
        Width = swap ? root.Height : root.Width;
        Height = swap ? root.Width : root.Height;
        Orientation = orientation;
        Frame = frame;
    }

    /// <summary>The URL of the image, or an empty string.</summary>
    public string Url { get; }

    /// <summary>The natural width of the image in image pixels (in the orientation of this image).</summary>
    public double Width { get; }

    /// <summary>The natural height of the image in image pixels (in the orientation of this image).</summary>
    public double Height { get; }

    /// <summary>The encoded bytes of the image, or empty when they were not kept.</summary>
    public ReadOnlyMemory<byte> Data => _resource.Data;

    /// <summary>The MIME type essence of the resource, or null.</summary>
    public string? MimeType => _resource.MimeType;

    /// <summary>The last bitmap of a canvas that counted the pixels of the image (see <see cref="Dom.CanvasBitmap.CountImage"/>), or 0.</summary>
    internal int CountedBy { get; set; }

    /// <summary>Whether the image is an SVG image (https://svgwg.org/svg2-draft/conform.html#processing-modes), painted by its document (<see cref="Css.Layout.SvgImage"/>) instead of being decoded by the backend.</summary>
    public bool IsSvg => MimeType == "image/svg+xml";

    /// <summary>The document of an SVG image once it is parsed (see <see cref="Css.Layout.SvgImage.Get"/>), or null (shared by the variants of the image).</summary>
    internal Css.Layout.SvgImage? SvgImage
    {
        get => _resource.SvgImage;
        set => _resource.SvgImage = value;
    }

    /// <summary>Whether the document of an SVG image cannot be parsed (it is not painted).</summary>
    internal bool SvgImageFailed
    {
        get => _resource.SvgImageFailed;
        set => _resource.SvgImageFailed = value;
    }

    /// <summary>The orientation applied to the pixels of this image (<see cref="ExifOrientation.TopLeft"/>: as encoded).</summary>
    public ExifOrientation Orientation { get; }

    /// <summary>The frame of an animated image this image draws (0 for a still image).</summary>
    public int Frame { get; }

    /// <summary>
    /// Whether the image is CORS-same-origin with the document that displays it: <c>image-orientation: none</c> does not apply to
    /// the other images (https://drafts.csswg.org/css-images-3/#valdef-image-orientation-none), which keep their EXIF orientation.
    /// </summary>
    public bool IsCorsSameOrigin
    {
        get => _resource.IsCorsSameOrigin;
        init => _resource.IsCorsSameOrigin = value;
    }

    /// <summary>
    /// The density of the image given by the <c>Content-DPR</c> header of its response (see <see cref="Dom.ImageNaturalSize.WithContentDpr"/>),
    /// or 1: the natural size of an SVG image, given by its document, is divided by it (the natural size of a raster image,
    /// <see cref="Width"/> and <see cref="Height"/>, is already divided by it).
    /// </summary>
    public double ContentDpr
    {
        get => _resource.ContentDpr;
        init => _resource.ContentDpr = value;
    }

    /// <summary>
    /// The clock of the animation of an animated image and the timestamp of its start (when the image became available), or
    /// null: the first frame is displayed.
    /// </summary>
    public (TimeProvider Clock, long Start)? AnimationClock
    {
        get => _resource.AnimationClock;
        init => _resource.AnimationClock = value;
    }

    /// <summary>
    /// Whether the image is an animated image (<see cref="ImageMetadata.IsAnimated"/>, read from its encoded bytes when it is
    /// created): the <c>:animated-image</c> pseudo-class (https://drafts.csswg.org/css-image-animation-1/#selectordef-animated-image)
    /// matches the elements that display it.
    /// </summary>
    public bool IsAnimated
    {
        get => _resource.IsAnimated;
        init => _resource.IsAnimated = value;
    }

    /// <summary>The decoded images of the page of the image, which limit the memory of its pixels, or null when it is not limited.</summary>
    public DecodedImageCache? DecodedImages
    {
        get => _resource.DecodedImages;
        init => _resource.DecodedImages = value;
    }

    /// <summary>The image of the resource of this image (with the orientation of the resource and its first frame): the same object for all its variants.</summary>
    public PaintImage Root => _resource.Root!;

    /// <summary>
    /// Returns the image with or without the EXIF orientation of its resource (<c>image-orientation</c>): an image that is not
    /// CORS-same-origin always keeps its orientation.
    /// </summary>
    public PaintImage WithOrientation(bool fromImage)
    {
        var orientation = fromImage || !IsCorsSameOrigin ? _resource.EncodedOrientation : ExifOrientation.TopLeft;
        return GetVariant(orientation, Frame);
    }

    /// <summary>Returns the image that draws a frame of the animation of this image.</summary>
    public PaintImage GetFrame(int frame) => GetVariant(Orientation, frame);

    private PaintImage GetVariant(ExifOrientation orientation, int frame)
    {
        if (orientation == Orientation && frame == Frame)
            return this;

        var root = _resource.Root!;
        if (orientation == root.Orientation && frame == 0)
            return root;

        lock (_resource.Lock)
        {
            var variants = _resource.Variants ??= [];
            if (!variants.TryGetValue((orientation, frame), out var variant))
            {
                variant = new PaintImage(root, orientation, frame);
                variants.Add((orientation, frame), variant);
            }

            return variant;
        }
    }

    /// <summary>
    /// Returns the decoder of the image opened by a backend (<see cref="RenderingBackend.CreateImageDecoder"/>), opened the first
    /// time, or null when the bytes were not kept or the backend cannot decode them.
    /// </summary>
    public RenderingImageDecoder? GetDecoder(RenderingBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        lock (_resource.Lock)
            return GetDecoderCore(backend);
    }

    private RenderingImageDecoder? GetDecoderCore(RenderingBackend backend)
    {
        var resource = _resource;
        if (ReferenceEquals(resource.DecoderBackend, backend))
            return resource.Decoder;

        if (resource.Data.IsEmpty)
            return null;

        resource.Decoder?.Dispose();
        resource.DecoderBackend = backend;
        resource.Decoder = backend.CreateImageDecoder(resource.Data, resource.MimeType);
        return resource.Decoder;
    }

    /// <summary>
    /// Returns the image decoded by a backend (<see cref="RenderingImageDecoder.DecodeFrame"/>), decoded the first time, or null
    /// when it cannot be decoded (its bytes were not kept, or the backend does not support its format, or the data is corrupted),
    /// or when it does not fit in the memory of the images of the page (<see cref="RenderingBackend.MaxImageBytesPerPage"/>).
    /// </summary>
    public RenderingImage? GetDecodedImage(RenderingBackend backend)
    {
        ArgumentNullException.ThrowIfNull(backend);
        lock (_resource.Lock)
        {
            if (_decoded is { } current && ReferenceEquals(current.Backend, backend))
            {
                if (current.CacheEntry is { } usedEntry)
                {
                    _resource.DecodedImages!.Use(usedEntry);
                }

                return current.Image;
            }

            if (_decodeFailed || GetDecoderCore(backend) is not { } decoder || Frame >= decoder.FrameCount)
                return null;

            // An image that does not fit now can fit later: this is not a failure of the decoding
            var cache = _resource.DecodedImages;
            if (_releasedEntry is { } releasedEntry)
            {
                cache!.Remove(releasedEntry);
                _releasedEntry = null;
            }

            var entry = cache?.TryReserve(this, decoder.DecodedByteCount, backend.MaxImageBytesPerPage);
            if (cache is not null && entry is null)
                return null;

            RenderingImage? decoded = null;
            try
            {
                decoded = decoder.DecodeFrame(Frame, Orientation, convertToSrgb: true);
            }
            finally
            {
                if (decoded is null && entry is not null)
                {
                    cache!.Remove(entry);
                }
            }

            if (decoded is null)
            {
                _decodeFailed = true;
                return null;
            }

            // The pixels decoded by another backend are replaced
            RemoveDecodedPixels();
            _decoded = new DecodedPixels(backend, decoded, entry);
            if (entry is not null)
            {
                cache!.Complete(entry);
            }

            // Only the last decoded frames of an animation are kept (the display lists that draw an older frame decode it again)
            if (Frame > 0)
            {
                var frames = _resource.DecodedFrames ??= new Queue<PaintImage>();
                frames.Enqueue(this);
                while (frames.Count > MaxDecodedFrames)
                {
                    var evicted = frames.Dequeue();
                    if (!ReferenceEquals(evicted, this))
                    {
                        evicted.RemoveDecodedPixels();
                    }
                }
            }

            return decoded;
        }
    }

    /// <summary>
    /// Releases the decoded pixels of an image that its user does not need anymore (e.g. it is embedded in a PDF document), to
    /// not keep them until the image is collected. They are still counted in the images of the rendering in progress, whose
    /// limit also bounds what is made from them. The image is decoded again the next time it is needed.
    /// </summary>
    public void ReleaseDecodedImage()
    {
        lock (_resource.Lock)
        {
            // The pixels that are not decoded from encoded bytes (the snapshot of a canvas) have no entry
            if (_decoded is { CacheEntry: { } entry })
            {
                _releasedEntry = entry;
                _decoded = null;
            }
        }
    }

    /// <summary>Releases the decoded pixels, and stops counting them.</summary>
    private void RemoveDecodedPixels()
    {
        if (_decoded is { CacheEntry: { } entry })
        {
            _resource.DecodedImages!.Remove(entry);
        }

        _decoded = null;
    }

    /// <summary>Releases the decoded pixels counted by an entry of the cache: they are decoded again the next time they are needed.</summary>
    /// <remarks>
    /// Called by the cache under its lock. The lock of the resource is not taken, as a thread that holds it can wait for the one
    /// of the cache. The users of the pixels keep their own reference to them: the pixels are not disposed of.
    /// </remarks>
    internal void ReleaseDecodedPixels(DecodedImageCache.Entry entry)
    {
        if (_decoded is { } current && ReferenceEquals(current.CacheEntry, entry))
        {
            Interlocked.CompareExchange(ref _decoded, null, current);
        }
    }

    /// <summary>
    /// Returns the frame of the animation displayed now (https://html.spec.whatwg.org/multipage/images.html#img-req-data: an
    /// animated image is played from the time it became available, on the clock of its event loop), and the time in
    /// milliseconds until the next frame is displayed, or null when the image no longer changes (a still image, an animation
    /// that ended, or an image without clock or that the backend cannot decode).
    /// </summary>
    public PaintImage GetDisplayedFrame(RenderingBackend backend, out double? nextChange)
    {
        if (AnimationClock is not ({ } clock, var start))
        {
            nextChange = null;
            return this;
        }

        return GetFrameAt(backend, clock.GetElapsedTime(start).TotalMilliseconds, playing: true, out nextChange);
    }

    /// <summary>
    /// Returns the frame of the animation displayed at a position of its timeline, in milliseconds from its start, and, when the
    /// animation is playing, the time in milliseconds until the next frame is displayed (null when the image no longer changes:
    /// a still image, an animation that ended or is paused, an image that the backend cannot decode).
    /// </summary>
    public PaintImage GetFrameAt(RenderingBackend backend, double position, bool playing, out double? nextChange)
    {
        nextChange = null;
        int frameCount;
        int repetitions;
        double[] durations;
        lock (_resource.Lock)
        {
            if (GetDecoderCore(backend) is not { FrameCount: > 1 } decoder)
                return this;

            frameCount = decoder.FrameCount;
            repetitions = decoder.RepetitionCount;
            durations = _resource.FrameDurations ??= GetDurations(decoder);
        }

        var total = 0.0;
        foreach (var duration in durations)
        {
            total += duration;
        }

        var elapsed = Math.Max(0, position);
        if (repetitions >= 0 && elapsed >= total * (repetitions + 1))
            return GetFrame(frameCount - 1);

        var time = elapsed % total;
        for (var i = 0; i < frameCount; i++)
        {
            if (time < durations[i])
            {
                if (playing)
                {
                    nextChange = durations[i] - time;
                }

                return GetFrame(i);
            }

            time -= durations[i];
        }

        return GetFrame(frameCount - 1);

        static double[] GetDurations(RenderingImageDecoder decoder)
        {
            var result = new double[decoder.FrameCount];
            for (var i = 0; i < result.Length; i++)
            {
                var duration = decoder.GetFrameDuration(i);
                result[i] = duration <= 10 ? ShortFrameDuration : duration;
            }

            return result;
        }
    }

    /// <inheritdoc/>
    public override string ToString()
    {
        var name = Url.Length > 0 ? Url : "(image)";
        return Frame > 0 ? name + " frame " + Frame.ToString(System.Globalization.CultureInfo.InvariantCulture) : name;
    }

    /// <summary>The pixels of the image decoded by a backend, and their entry in the cache of the page (null when they are not counted).</summary>
    private sealed record DecodedPixels(RenderingBackend Backend, RenderingImage Image, DecodedImageCache.Entry? CacheEntry);

    /// <summary>The state shared by the variants of an image resource.</summary>
    private sealed class ImageResource(ReadOnlyMemory<byte> data, string? mimeType, ExifOrientation encodedOrientation)
    {
        public Lock Lock { get; } = new();

        public ReadOnlyMemory<byte> Data { get; } = data;

        public string? MimeType { get; } = mimeType;

        /// <summary>The EXIF orientation of the encoded image.</summary>
        public ExifOrientation EncodedOrientation { get; } = encodedOrientation;

        public PaintImage? Root { get; set; }

        public bool IsCorsSameOrigin { get; set; } = true;

        public double ContentDpr { get; set; } = 1;

        public (TimeProvider Clock, long Start)? AnimationClock { get; set; }

        public bool IsAnimated { get; set; }

        public DecodedImageCache? DecodedImages { get; set; }

        public Dictionary<(ExifOrientation Orientation, int Frame), PaintImage>? Variants { get; set; }

        public RenderingBackend? DecoderBackend { get; set; }

        public RenderingImageDecoder? Decoder { get; set; }

        public double[]? FrameDurations { get; set; }

        public Queue<PaintImage>? DecodedFrames { get; set; }

        public Css.Layout.SvgImage? SvgImage { get; set; }

        public bool SvgImageFailed { get; set; }
    }
}
