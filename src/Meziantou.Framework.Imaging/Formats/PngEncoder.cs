using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Formats;

/// <summary>Immutable settings for lossless PNG and APNG encoding.</summary>
/// <remarks>
/// <para>
/// By default the PNG color type and bit depth follow the pixel format: grayscale for <see cref="Gray8"/>/<see cref="Gray16"/>,
/// grayscale with alpha for <see cref="La16"/>/<see cref="La32"/> (and <see cref="A8"/>, written as black with its alpha),
/// RGB for <see cref="Rgb24"/>/<see cref="Rgb48"/>, RGBA for <see cref="Rgba32"/>/<see cref="Bgra32"/>/<see cref="Rgba64"/>,
/// and 16-bit samples for the 16-bit pixel formats. <see cref="PngPixelLayout.Indexed"/> writes a palette instead, for the
/// images whose colors it can hold exactly, and <see cref="PngPixelLayout.Narrowest"/> chooses the layout of a still image
/// from one pass over its pixels. The highest <see cref="Effort"/> chooses the layout, the filters and the animation frame
/// rectangles that give the smallest file. Encoding never reduces precision, never reduces colors (unless
/// <see cref="AllowColorReduction"/> is set) and never drops alpha.
/// </para>
/// <para>
/// Animated output is written with freshly computed control data: full-canvas frames by default, or the rectangles that
/// changed with <see cref="OptimizeFrames"/> or the <see cref="Effort"/> 9; delta information from a
/// decoded source is never reused. PNG
/// and APNG writers require <see cref="ImageWriterOptions.ExpectedFrameCount"/>.
/// </para>
/// <para>
/// The output is always a standard PNG file: Apple's CgBI variant (iOS-optimized PNG), which the decoder reads, is never
/// written.
/// </para>
/// <para>
/// Metadata (subject to <see cref="ImageEncoder.MetadataHandling"/>): the CICP color description, the mastering display
/// color volume and the content light level (<c>cICP</c>, <c>mDCV</c>, <c>cLLI</c>), the ICC profile (<c>iCCP</c>), the
/// resolution (<c>pHYs</c>), EXIF (<c>eXIf</c>), XMP and text entries (<c>tEXt</c>, <c>zTXt</c>, <c>iTXt</c>), and the raw
/// chunks of <see cref="Metadata.ImageMetadata.PngChunks"/>, at their position, that are safe to copy
/// (<see cref="WriteUnsafeToCopyChunks"/> for the others).
/// </para>
/// </remarks>
public sealed class PngEncoder : ImageEncoder
{
    /// <inheritdoc />
    public override ImageFormat Format => ImageFormat.Png;

    internal override ImageEncoderCodec Codec => PngEncoderCodec.Instance;

    /// <inheritdoc />
    internal override bool StoresPixelFormat(PixelFormat format) => format is PixelFormat.La16 or PixelFormat.La32 or PixelFormat.Rgb48;

    /// <summary>Gets the animation mode. Defaults to <see cref="PngAnimationMode.Auto"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="PngAnimationMode"/>.</exception>
    public PngAnimationMode AnimationMode
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The animation mode is not valid.");

            field = value;
        }
    }

    /// <summary>Gets the pixel layout. Defaults to <see cref="PngPixelLayout.Auto"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="PngPixelLayout"/>.</exception>
    public PngPixelLayout PixelLayout
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The pixel layout is not valid.");

            field = value;
        }
    }

    /// <summary>
    /// Gets a value indicating whether <see cref="PngPixelLayout.Indexed"/> may reduce the colors of an image that its palette
    /// cannot store exactly: more than 256 distinct colors (or than <see cref="QuantizeOptions.MaxColors"/>), colors that are
    /// not in <see cref="QuantizeOptions.Palette"/>, 16-bit samples that 8 bits cannot represent, or, for a sequential writer,
    /// a later frame with colors that are not in the palette of the first image. Defaults to <see langword="false"/>: such an
    /// image is rejected with an <see cref="UnsupportedImageFeatureException"/>, as without this setting. When
    /// <see langword="true"/>, the colors are reduced as <see cref="Quantization"/> says. An image whose colors fit is always
    /// stored exactly. Ignored by the other layouts.
    /// </summary>
    public bool AllowColorReduction { get; init; }

    /// <summary>
    /// Gets how <see cref="PngPixelLayout.Indexed"/> reduces colors when <see cref="AllowColorReduction"/> is set. Defaults
    /// to <see cref="QuantizeOptions.Default"/>: at most 256 entries, without dithering. Ignored otherwise.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A PNG file has one palette, written before its first image. An eager save computes it from every frame and the poster
    /// (a deterministic variance-based median cut of their colors, see <see cref="PaletteBuilder"/>, or
    /// <see cref="QuantizeOptions.Palette"/>), and a sequential writer from the first image it is given; every image then maps
    /// to it, with the dithering of <see cref="QuantizeOptions.Dithering"/>, as
    /// <see cref="ImageProcessingExtensions.Quantize(Image, QuantizeOptions?, CancellationToken)"/> does. Alpha is reduced with
    /// the colors: entries may be translucent (<c>tRNS</c>), and fully transparent pixels share one entry.
    /// </para>
    /// <para>
    /// Each image is reduced into a copy of 8-bit RGBA pixels, charged to the resource limits of the writer: an eager save
    /// keeps the copies of every image until it completes, a sequential writer the copy of the image it writes.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    public QuantizeOptions Quantization
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = QuantizeOptions.Default;

    /// <summary>
    /// Gets the compression effort, from 0 (fastest, largest output) to 9 (slowest, smallest output). Defaults to 5. The effort
    /// never changes the decoded pixels.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Effort 0 does not compress the data. The efforts 1 to 8 compress it once, at the zlib levels 2 to 9: the effort 5 is the
    /// default level of zlib (6). The zlib level 1 is not used: it writes fixed Huffman codes, which make filtered photographs
    /// about a third larger for little time saved. With <see cref="PngFilter.Adaptive"/>, a sample of the rows is compressed with
    /// and without a search for matches: most photographs are noisy, and their data is smaller without it, whatever the level.
    /// </para>
    /// <para>
    /// Effort 9 searches the lossless options and writes the smallest file it finds; the pixels, the alpha values (the color of
    /// fully transparent pixels included), the frames, their durations, the poster and the metadata are stored exactly. Encoding
    /// is many times slower than at the other efforts.
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// <b>Layout.</b> The color type and the bit depth are the ones the pixels need: grayscale (1, 2, 4, 8 or 16 bits),
    /// grayscale with alpha, RGB or RGBA (8 or 16 bits), a <c>tRNS</c> color key when every transparent pixel has one
    /// color that no opaque pixel has, or a palette of at most 256 colors. The candidate layouts are compared by
    /// compressing every image known before the header is written, and the smallest total is kept. With
    /// <see cref="PngPixelLayout.Indexed"/>, only palettes are candidates.
    /// </description></item>
    /// <item><description>
    /// <b>Filters and compression.</b> Every image is compressed with each filter strategy (<see cref="PngFilter"/>,
    /// or only the fixed filter that <see cref="Filter"/> selects) at the zlib level 9, or at a fast level for a photograph. The best
    /// strategy is then compressed by a slower encoder, which weighs the cost of each match and splits the data into blocks, and
    /// by zlib with other settings when that saves little; the smallest is written. The slower encoder uses at most 17 MB, whatever the
    /// size of the image, and is skipped when they do not fit in <see cref="ImageResourceLimits.MaxLiveAllocationBytes"/>. A still image is never larger than with the settings of the default encoder, which are
    /// compared too. <see cref="Interlaced"/> is respected.
    /// </description></item>
    /// <item><description>
    /// <b>Animation frames.</b> Each frame stores the rectangle that differs from the canvas it is drawn on, with the
    /// blending and the disposal of the previous frame that give the smallest data. The frames are computed from the
    /// displayed frames, never from the delta information of a decoded source. Frame zero covers the canvas when it is
    /// the default image. For an animation saved at once, a layout without a transparent value is also tried with one (a
    /// <c>tRNS</c> color key that no pixel has, or a transparent palette entry), which lets the frames skip their unchanged
    /// pixels: the layout trial compresses the frames as the regions that changed, so the transparent value is only
    /// written when it saves more than it costs. The samples and the palette indexes of an animation have 8 bits at least,
    /// because some decoders misplace the packed pixels of a frame region.
    /// </description></item>
    /// </list>
    /// <para>
    /// A file has a single layout, written before its first image. The eager save methods know every frame and the poster
    /// of an animation, so the layout of effort 9 fits all of them. A sequential <see cref="ImageWriter{TPixel}"/> only knows
    /// the first image it is given: a later frame that the layout cannot store (more colors, alpha values, or samples that need
    /// more bits) is rejected with an <see cref="UnsupportedImageFeatureException"/> before anything of it is written. At effort 9, a
    /// sequential writer also writes each animation frame when it is given the next one (or when it completes), because
    /// the control data of a frame holds the disposal chosen for the next one.
    /// </para>
    /// <para>
    /// A file written at effort 9 may be read back with another pixel format than the one it was written from (for example
    /// <see cref="PixelFormat.Rgb24"/> for an opaque <see cref="PixelFormat.Rgba32"/> image, or
    /// <see cref="PixelFormat.Rgba32"/> for a file with a color key or a palette); the pixel values are the same.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not between 0 and 9.</exception>
    public int Effort
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 0);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 9);
            field = value;
        }
    } = 5;

    /// <summary>Gets the row filter strategy. Defaults to <see cref="PngFilter.Adaptive"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="PngFilter"/>.</exception>
    public PngFilter Filter
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The filter is not valid.");

            field = value;
        }
    }

    /// <summary>
    /// Gets a value indicating whether the image is a rendered page (text, flat areas, gradients, photographs). For a still
    /// image with 8-bit samples, the layout, the row filters and the compression level then follow the pixels, and
    /// <see cref="PixelLayout"/>, <see cref="Filter"/> and <see cref="Effort"/> are ignored: see
    /// <see cref="PngOptimizedEncoderSession"/>. The pixels are stored exactly.
    /// </summary>
    internal bool ScreenContent { get; init; }

    /// <summary>Gets a value indicating whether Adam7 interlacing is used. Defaults to <see langword="false"/>.</summary>
    public bool Interlaced { get; init; }

    /// <summary>
    /// Gets a value indicating whether the chunks of <see cref="Metadata.ImageMetadata.PngChunks"/> that are not safe to copy
    /// (<see cref="Metadata.PngChunk.IsSafeToCopy"/>) are written. Defaults to <see langword="false"/>.
    /// </summary>
    /// <remarks>
    /// Such a chunk depends on the image data, which the encoder always writes again: the PNG specification (section 14.2)
    /// forbids copying it to a file whose image data changed, so it is not written by default. Set the property when the
    /// chunks still describe the image, for example when the pixels did not change or the chunks were made for them. The
    /// chunks that are safe to copy are always written (subject to <see cref="ImageEncoder.MetadataHandling"/>).
    /// </remarks>
    public bool WriteUnsafeToCopyChunks { get; init; }

    /// <summary>
    /// Gets a value indicating whether the frames of an animation after the first one are written as the region of the
    /// canvas that changes, with the layout, the filters and the effort of the other settings. Defaults to
    /// <see langword="false"/>: every frame covers the canvas. The <see cref="Effort"/> 9 always writes such
    /// regions (choosing them by compressing the candidates) and ignores the setting.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Each frame stores the bounding box of the pixels that differ from the canvas it is drawn on, with the disposal of the
    /// previous frame (<c>APNG_DISPOSE_OP_NONE</c>, <c>BACKGROUND</c> or <c>PREVIOUS</c>) that gives the smallest box. The box
    /// is blended with <c>APNG_BLEND_OP_OVER</c>, its unchanged pixels fully transparent, when the layout has a transparent
    /// value (an alpha channel, or a fully transparent palette entry), some pixels do not change, and every pixel that
    /// changes is opaque, or not fully transparent where the canvas is (both give the pixel exactly); otherwise with
    /// <c>APNG_BLEND_OP_SOURCE</c>, which reproduces every pixel. A frame equal to the previous one is a 1x1 region. The first
    /// frame and the poster cover the canvas, and the displayed frames, their durations, the play count and the number of
    /// frames are exactly the same as without the setting. The palette indexes of <see cref="PngPixelLayout.Indexed"/> have
    /// 8 bits, because some decoders misplace the packed pixels of a frame region.
    /// </para>
    /// <para>
    /// The encoder keeps two copies of the canvas (4 bytes per pixel, 8 for the 16-bit pixel formats), and the compressed
    /// data of each frame until the next one is given: the <c>fcTL</c> chunk of a frame holds the disposal chosen for the
    /// next one.
    /// </para>
    /// </remarks>
    public bool OptimizeFrames { get; init; }

    /// <summary>
    /// Gets how frame durations are converted to APNG <c>delay_num / delay_den</c> (16-bit unsigned values). Defaults to
    /// <see cref="FrameDurationRounding.RequireExact"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="FrameDurationRounding"/>.</exception>
    public FrameDurationRounding DurationRounding
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The duration rounding is not valid.");

            field = value;
        }
    }
}
