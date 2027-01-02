using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Formats;

/// <summary>The base class of the immutable encoder settings accepted by the save and writer APIs.</summary>
/// <remarks>
/// Encoders are immutable and thread-safe; a single instance can be reused for any number of save operations.
/// The encoders of the formats the library does not write derive from <see cref="CustomImageEncoder"/>; this class cannot
/// be derived otherwise.
/// </remarks>
public abstract class ImageEncoder
{
    private protected ImageEncoder()
    {
    }

    /// <summary>Gets the format produced by this encoder.</summary>
    public abstract ImageFormat Format { get; }

    /// <summary>
    /// Gets the codec that writes the format. An encoder refers to its codec directly, without any table of the codecs, so
    /// that the trimmer removes the codecs of the encoders an application does not use.
    /// </summary>
    internal abstract Internals.ImageEncoderCodec Codec { get; }

    /// <summary>Gets the policy applied to metadata the format cannot represent. Defaults to <see cref="MetadataHandling.Strict"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="Formats.MetadataHandling"/>.</exception>
    public MetadataHandling MetadataHandling
    {
        get => _metadataHandling;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The metadata handling is not valid.");

            _metadataHandling = value;
        }
    }

    private MetadataHandling _metadataHandling;

    /// <summary>
    /// Gets the conversion that reduces floating-point pixels (<see cref="RgbaFloat"/>, <see cref="RgbaHalf"/>, and the gray
    /// formats <see cref="GrayFloat"/>, <see cref="GrayHalf"/>, <see cref="LaFloat"/>, <see cref="LaHalf"/>) to 16-bit integer
    /// ones (<see cref="Rgba64"/>, or <see cref="Gray16"/> and <see cref="La32"/> for gray pixels, widened to
    /// <see cref="Rgba64"/> for an encoder that does not store them) before they are encoded, or <see langword="null"/> (the
    /// default) to reject them.
    /// It only applies to the outputs that do not store floating-point samples: every format but OpenEXR, Radiance HDR, PSD,
    /// DNG, DPX, TIFF, DDS and KTX 2.0, and the DPX, TIFF, DDS and KTX 2.0 settings that cannot (<see cref="DpxEncoder"/>,
    /// <see cref="TiffEncoder"/>, <see cref="DdsEncoder"/>, <see cref="Ktx2Encoder"/>). <see cref="OpenExrEncoder"/> always
    /// stores them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The reduction is the one of <see cref="Image.CloneAs{TPixel}(PixelConversionOptions?)"/> with these options: samples
    /// that are not numbers are rejected, and samples outside [0, 1] are rejected unless
    /// <see cref="PixelConversionOptions.OutOfRangeSamples"/> clips them or <see cref="PixelConversionOptions.ToneMapping"/>
    /// compresses the highlights first. The peak of the tone mapping of an eager save is the one of all its frames; a
    /// sequential writer takes the one of each frame, unless the options give it. The reduced pixels are then encoded like
    /// any 16-bit integer pixels, with the rules of the encoder (an 8-bit format also needs its
    /// <c>AllowBitDepthReduction</c>), and the labels of the image (such as
    /// <see cref="Metadata.ColorTransferFunction.Linear"/>) follow <see cref="MetadataHandling"/>.
    /// </para>
    /// <para>
    /// Every frame is reduced before it is encoded, in memory charged to the writer: an eager save holds the reduced copy
    /// of all of its frames.
    /// </para>
    /// </remarks>
    public PixelConversionOptions? FloatingPointConversion { get; init; }

    /// <summary>
    /// Gets a value indicating whether the output stores floating-point pixels as they are, in which case
    /// <see cref="FloatingPointConversion"/> is not used.
    /// </summary>
    internal virtual bool StoresFloatingPointSamples => false;

    /// <summary>
    /// Gets a value indicating whether the output stores CMYK pixels (<see cref="PixelFormat.Cmyk32"/>,
    /// <see cref="PixelFormat.Cmyk64"/>) as they are. The other outputs reject them: converting inks to RGB converts colors,
    /// which is explicit (<see cref="PixelConversionOptions.CmykConversion"/>).
    /// </summary>
    internal virtual bool StoresCmykPixels => false;

    /// <summary>
    /// Creates a copy of the settings that writes the image of a gain map: the same settings, without gain map, and with a
    /// metadata policy of its own.
    /// </summary>
    /// <param name="metadataHandling">The metadata policy of the copy.</param>
    /// <param name="imageSize">The size of the primary image.</param>
    /// <param name="gainMapSize">The size of the image of the gain map.</param>
    /// <returns>The copy.</returns>
    /// <exception cref="UnsupportedImageFeatureException">A setting of the primary image has no equivalent for the image of the gain map.</exception>
    internal ImageEncoder CloneForGainMapImage(MetadataHandling metadataHandling, Size imageSize, Size gainMapSize)
    {
        var clone = (ImageEncoder)MemberwiseClone();
        clone._metadataHandling = metadataHandling;
        clone.PrepareGainMapImageSettings(imageSize, gainMapSize);
        return clone;
    }

    /// <summary>Adapts a copy made by <see cref="CloneForGainMapImage"/>: removes its gain map, and the settings that only apply to the primary image.</summary>
    /// <param name="imageSize">The size of the primary image.</param>
    /// <param name="gainMapSize">The size of the image of the gain map.</param>
    private protected virtual void PrepareGainMapImageSettings(Size imageSize, Size gainMapSize)
    {
    }

    /// <summary>
    /// Gets a value indicating whether the output stores pixels of a format that widens (<see cref="PixelFormatWidening.IsWidened"/>:
    /// <see cref="PixelFormat.La16"/>, <see cref="PixelFormat.La32"/>, <see cref="PixelFormat.Rgb48"/>, <see cref="PixelFormat.A8"/>
    /// and the interoperability formats) as they are; otherwise the writer gives the encoder a copy of the frames widened
    /// without any loss (<see cref="PixelFormatWidening"/>). The other formats always return <see langword="true"/>.
    /// </summary>
    /// <param name="format">The pixel format of the frames.</param>
    /// <returns><see langword="true"/> if the encoder receives the frames in <paramref name="format"/>.</returns>
    internal virtual bool StoresPixelFormat(PixelFormat format) => !PixelFormatWidening.IsWidened(format);

    /// <summary>Creates the encoder of a format with its default settings.</summary>
    /// <param name="format">The format to write.</param>
    /// <returns>
    /// A new encoder whose <see cref="Format"/> is <paramref name="format"/>, such as a <see cref="PngEncoder"/> for
    /// <see cref="ImageFormat.Png"/>. <see cref="ImageFormat.Ico"/> and <see cref="ImageFormat.Cur"/> both give an
    /// <see cref="IcoEncoder"/>, of the matching <see cref="IcoEncoder.Kind"/>.
    /// </returns>
    /// <remarks>This method is thread-safe. To change a setting, create the encoder type directly with an object initializer.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="format"/> is <see cref="ImageFormat.Unknown"/>, <see cref="ImageFormat.Custom"/> (use
    /// <see cref="CustomImageCodec.CreateEncoder"/>) or not a defined value.
    /// </exception>
    public static ImageEncoder Create(ImageFormat format) => format switch
    {
        ImageFormat.Png => new PngEncoder(),
        ImageFormat.Gif => new GifEncoder(),
        ImageFormat.Jpeg => new JpegEncoder(),
        ImageFormat.WebP => new WebPEncoder(),
        ImageFormat.Qoi => new QoiEncoder(),
        ImageFormat.Bmp => new BmpEncoder(),
        ImageFormat.Tga => new TgaEncoder(),
        ImageFormat.Pnm => new PnmEncoder(),
        ImageFormat.Tiff => new TiffEncoder(),
        ImageFormat.Ico => new IcoEncoder(),
        ImageFormat.Cur => new IcoEncoder { Kind = IconKind.Cursor },
        ImageFormat.Ani => new AniEncoder(),
        ImageFormat.Avif => new AvifEncoder(),
        ImageFormat.JpegXl => new JpegXlEncoder(),
        ImageFormat.Heic => new HeicEncoder(),
        ImageFormat.Jpeg2000 => new Jpeg2000Encoder(),
        ImageFormat.OpenExr => new OpenExrEncoder(),
        ImageFormat.Radiance => new RadianceEncoder(),
        ImageFormat.Psd => new PsdEncoder(),
        ImageFormat.Dng => new DngEncoder(),
        ImageFormat.Dds => new DdsEncoder(),
        ImageFormat.Dpx => new DpxEncoder(),
        ImageFormat.Cineon => new CineonEncoder(),
        ImageFormat.Ktx2 => new Ktx2Encoder(),
        ImageFormat.JpegXr => throw new ArgumentOutOfRangeException(nameof(format), format, "JPEG XR files can be read but not written."),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "The format is unknown or not a defined value."),
    };

    /// <summary>
    /// Creates the encoder a file extension selects: the one <c>Save(path)</c> uses when no encoder is given.
    /// </summary>
    /// <param name="extension">
    /// The extension, with or without its leading period (<c>.png</c> or <c>png</c>), compared without regard to ASCII case.
    /// A path is not an extension: use <see cref="Path.GetExtension(string)"/> first.
    /// </param>
    /// <returns>
    /// The default encoder of the format of the extension (<see cref="Create(ImageFormat)"/>), with the settings of the
    /// variant some extensions name: <c>.apng</c> gives an animated <see cref="PngEncoder"/>
    /// (<see cref="PngAnimationMode.Animated"/>), <c>.pbm</c> a <see cref="PnmEncoder"/> of
    /// <see cref="PnmPixelLayout.Bitmap"/> pixels, <c>.j2k</c>, <c>.j2c</c> and <c>.jpc</c> a <see cref="Jpeg2000Encoder"/>
    /// of a bare codestream (<see cref="Jpeg2000Container.Codestream"/>), and <c>.jph</c> and <c>.jhc</c> a
    /// <see cref="Jpeg2000Encoder"/> of the high-throughput block coder (<see cref="Jpeg2000BlockCoder.HighThroughput"/>),
    /// which writes a JPH file or a bare codestream, and <c>.psb</c> a <see cref="PsdEncoder"/> of the large document format
    /// (<see cref="PsdEncoder.LargeDocument"/>).
    /// </returns>
    /// <remarks>
    /// The extensions are those of <see cref="ImageFormatInfo.FileExtensions"/>. This method is thread-safe.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="extension"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The extension is not recognized, or names files the library reads but does not write (<c>.jpx</c>, <c>.jpf</c>,
    /// <c>.jpx</c>, <c>.jpf</c>).
    /// </exception>
    public static ImageEncoder FromFileExtension(string extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        var normalized = extension.StartsWith('.', StringComparison.Ordinal) ? extension : "." + extension;
        return FromExtension(normalized, nameof(extension));
    }

    /// <summary>Selects the default encoder for a file name, from its extension (see <see cref="FromFileExtension(string)"/>).</summary>
    /// <param name="path">The file path.</param>
    /// <returns>The encoder.</returns>
    /// <exception cref="ArgumentException">The extension is not recognized.</exception>
    internal static ImageEncoder FromPath(string path) => FromExtension(Path.GetExtension(path), nameof(path));

    /// <summary>
    /// Selects the default encoder for a file name: the encoder of the first custom codec of <paramref name="configuration"/>
    /// whose format has the extension (<see cref="CustomImageCodec.CreateEncoder"/>), otherwise the built-in one
    /// (<see cref="FromFileExtension(string)"/>).
    /// </summary>
    /// <param name="path">The file path.</param>
    /// <param name="configuration">The configuration of the image.</param>
    /// <returns>The encoder.</returns>
    /// <exception cref="ArgumentException">The extension is not recognized, or belongs to a custom codec that does not write its format.</exception>
    internal static ImageEncoder FromPath(string path, ImageConfiguration configuration)
    {
        var extension = Path.GetExtension(path);
        if (extension.Length > 1)
        {
            foreach (var codec in configuration.Codecs)
            {
                if (codec.FormatInfo.HasFileExtension(extension))
                    return codec.CreateEncoder() ?? throw new ArgumentException($"The {codec.FormatInfo.Name} codec reads files of the extension '{extension}' but does not write them. Specify an encoder explicitly.", nameof(path));
            }
        }

        return FromExtension(extension, nameof(path));
    }

    private static ImageEncoder FromExtension(string extension, string parameterName)
    {
        // The variants an extension names; every other extension selects the default encoder of its format
        if (extension.Equals(".apng", StringComparison.OrdinalIgnoreCase))
            return new PngEncoder { AnimationMode = PngAnimationMode.Animated };

        if (extension.Equals(".pbm", StringComparison.OrdinalIgnoreCase))
            return new PnmEncoder { PixelLayout = PnmPixelLayout.Bitmap };

        if (extension.Equals(".j2k", StringComparison.OrdinalIgnoreCase) || extension.Equals(".j2c", StringComparison.OrdinalIgnoreCase) || extension.Equals(".jpc", StringComparison.OrdinalIgnoreCase))
            return new Jpeg2000Encoder { Container = Jpeg2000Container.Codestream };

        if (extension.Equals(".jph", StringComparison.OrdinalIgnoreCase))
            return new Jpeg2000Encoder { BlockCoder = Jpeg2000BlockCoder.HighThroughput };

        if (extension.Equals(".jhc", StringComparison.OrdinalIgnoreCase))
            return new Jpeg2000Encoder { BlockCoder = Jpeg2000BlockCoder.HighThroughput, Container = Jpeg2000Container.Codestream };

        // The files of these extensions are read, never written: the extended file format
        if (extension.Equals(".jpx", StringComparison.OrdinalIgnoreCase) || extension.Equals(".jpf", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"JPEG 2000 files of the extended format ('{extension}') can be read but not written. Use the extension '.jp2', or specify an encoder explicitly.", parameterName);

        if (extension.Equals(".jxr", StringComparison.OrdinalIgnoreCase) || extension.Equals(".wdp", StringComparison.OrdinalIgnoreCase) || extension.Equals(".hdp", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"JPEG XR files ('{extension}') can be read but not written. Specify an encoder of another format explicitly.", parameterName);

        if (extension.Equals(".psb", StringComparison.OrdinalIgnoreCase))
            return new PsdEncoder { LargeDocument = true };

        if (extension.Length > 1 && ImageFormatInfo.TryGetByFileExtension(extension, out var info))
            return Create(info.Format);

        throw new ArgumentException($"Cannot select an encoder for the file extension '{extension}'. Specify an encoder explicitly.", parameterName);
    }
}
