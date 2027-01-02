using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The metadata an encoder writes, computed once from <see cref="ImageMetadata"/>, the output format and the encoder's
/// <see cref="MetadataHandling"/> policy. Every encoder uses this plan so that the save-time
/// metadata policy is identical across formats:
/// <list type="bullet">
/// <item><see cref="MetadataHandling.Strict"/>: metadata the format cannot represent throws <see cref="UnsupportedImageFeatureException"/>;</item>
/// <item><see cref="MetadataHandling.DiscardUnsupported"/>: such metadata is silently dropped;</item>
/// <item><see cref="MetadataHandling.Strip"/>: no optional metadata is written (and nothing is validated).</item>
/// </list>
/// Malformed caller-supplied payloads (EXIF, ICC, XMP) that would be written throw <see cref="InvalidImageContentException"/>
/// regardless of the policy (except <see cref="MetadataHandling.Strip"/>). The typed orientation is authoritative: the EXIF
/// payload is rewritten (or synthesized) from it and its pixel-dimension tags are reconciled with the canvas size.
/// <see cref="ImageMetadata.SourceFormat"/> never influences the plan. Animation timing is not metadata and is not handled here.
/// </summary>
internal sealed class MetadataWritePlan
{
    /// <summary>The largest XMP packet storable in one JPEG APP1 segment (65,533 payload bytes minus the 29-byte namespace header).</summary>
    public const int MaxJpegStandardXmpBytes = 65_533 - 29;

    /// <summary>The largest EXIF payload storable in one JPEG APP1 segment (65,533 payload bytes minus the 6-byte <c>Exif\0\0</c> header).</summary>
    public const int MaxJpegExifBytes = 65_533 - 6;

    /// <summary>The largest ICC profile storable in JPEG APP2 segments (255 segments of 65,533 - 14 bytes).</summary>
    public const long MaxJpegIccBytes = 255L * (65_533 - 14);

    /// <summary>The largest comment storable in one JPEG COM segment (Latin-1, one byte per character).</summary>
    public const int MaxJpegCommentLength = 65_533;

    private static readonly MetadataWritePlan Empty = new(null, null, null, [], null, ColorTransferFunction.Srgb);

    private MetadataWritePlan(IccProfile? iccProfile, byte[]? exif, XmpProfile? xmpProfile, IReadOnlyList<ImageTextEntry> textEntries, ImageResolution? resolution, ColorTransferFunction transferFunction, ExifOrientation orientation = ExifOrientation.TopLeft, CicpColorDescription? cicp = null, ContentLightLevel? contentLightLevel = null, MasteringDisplayColorVolume? masteringDisplay = null, PixelAspectRatio? pixelAspectRatio = null, IReadOnlyList<PngChunk>? pngChunks = null, CineonHeader? cineonHeader = null, float[]? chromaticities = null)
    {
        Chromaticities = chromaticities;
        PngChunks = pngChunks ?? [];
        CineonHeader = cineonHeader;
        TransferFunction = transferFunction;
        Cicp = cicp;
        ContentLightLevel = contentLightLevel;
        MasteringDisplay = masteringDisplay;
        PixelAspectRatio = pixelAspectRatio;
        IccProfile = iccProfile;
        Exif = exif;
        XmpProfile = xmpProfile;
        TextEntries = textEntries;
        Resolution = resolution;
        Orientation = orientation;
    }

    /// <summary>
    /// Gets the header fields a Cineon file copies (<see cref="ImageMetadata.CineonHeader"/>), or <see langword="null"/>: they
    /// describe the film scan, and the Cineon encoder writes them unless the policy is <see cref="MetadataHandling.Strip"/>.
    /// </summary>
    public CineonHeader? CineonHeader { get; }

    /// <summary>
    /// Gets the orientation to write in the format's own orientation field (the TIFF <c>Orientation</c> tag), or
    /// <see cref="ExifOrientation.TopLeft"/>. Formats that store orientation inside an EXIF block get it from
    /// <see cref="Exif"/> instead, which <see cref="ExifTiff"/> already reconciled.
    /// </summary>
    public ExifOrientation Orientation { get; }

    /// <summary>
    /// Gets the CICP color description to write, or <see langword="null"/>: for AVIF, which stores any description, and
    /// for JPEG XL, which stores the ones its enumerated color encoding expresses, when no ICC profile is written.
    /// </summary>
    public CicpColorDescription? Cicp { get; }

    /// <summary>
    /// Gets the chromaticities to write (the x and y of red, green, blue and white), or <see langword="null"/>: for OpenEXR and
    /// Radiance HDR, those of the ICC profile their decoders make for chromaticities without a CICP code point.
    /// </summary>
    public float[]? Chromaticities { get; }

    /// <summary>Gets the content light level to write, or <see langword="null"/>.</summary>
    public ContentLightLevel? ContentLightLevel { get; }

    /// <summary>Gets the mastering display color volume to write, or <see langword="null"/>.</summary>
    public MasteringDisplayColorVolume? MasteringDisplay { get; }

    /// <summary>Gets the pixel aspect ratio to write, or <see langword="null"/> (square pixels included, when the format has no field for them).</summary>
    public PixelAspectRatio? PixelAspectRatio { get; }

    /// <summary>Gets the ICC profile to write, or <see langword="null"/>.</summary>
    public IccProfile? IccProfile { get; }

    /// <summary>Gets the TIFF-structured EXIF data to write (orientation and dimensions reconciled), or <see langword="null"/>.</summary>
    public byte[]? Exif { get; }

    /// <summary>Gets the XMP packet to write, or <see langword="null"/>.</summary>
    public XmpProfile? XmpProfile { get; }

    /// <summary>Gets the text entries to write, in order.</summary>
    public IReadOnlyList<ImageTextEntry> TextEntries { get; }

    /// <summary>
    /// Gets the raw ancillary chunks to write, in order: for PNG only, the chunks of <see cref="ImageMetadata.PngChunks"/>
    /// that are safe to copy, and the others with <see cref="PngEncoder.WriteUnsafeToCopyChunks"/>.
    /// </summary>
    public IReadOnlyList<PngChunk> PngChunks { get; }

    /// <summary>Gets the resolution to write, or <see langword="null"/>.</summary>
    public ImageResolution? Resolution { get; }

    /// <summary>
    /// Gets the transfer function to declare: <see cref="ColorTransferFunction.Linear"/> only for formats that store the label
    /// (QOI), for samples it describes alone or that a linear CICP description equivalent to it describes;
    /// <see cref="ColorTransferFunction.Srgb"/> otherwise, when <see cref="Cicp"/> describes the samples, or when the label is
    /// discarded or stripped.
    /// </summary>
    public ColorTransferFunction TransferFunction { get; }

    /// <summary>Creates the plan for an encoder.</summary>
    /// <param name="metadata">The image metadata, or <see langword="null"/> for none.</param>
    /// <param name="format">The output format.</param>
    /// <param name="handling">The encoder's metadata policy.</param>
    /// <param name="canvasSize">The canvas size, used to reconcile EXIF dimension tags.</param>
    /// <param name="pixelFormat">
    /// The pixel format of the written frames, or <see langword="null"/> when unknown. When known, an ICC profile whose color
    /// space cannot label these pixels (gray profiles for gray formats, RGB profiles for color
    /// formats) is unsupported metadata: it follows <paramref name="handling"/> like any other unrepresentable item.
    /// </param>
    /// <param name="encoder">The encoder settings, for the formats whose settings change what the output stores; <see langword="null"/> otherwise.</param>
    /// <returns>The plan.</returns>
    /// <exception cref="UnsupportedImageFeatureException">Metadata cannot be represented and <paramref name="handling"/> is <see cref="MetadataHandling.Strict"/>.</exception>
    /// <exception cref="InvalidImageContentException">A payload that would be written is malformed.</exception>
    public static MetadataWritePlan Create(ImageMetadata? metadata, ImageFormat format, MetadataHandling handling, Size canvasSize, PixelFormat? pixelFormat = null, ImageEncoder? encoder = null)
    {
        if (metadata is null || handling == MetadataHandling.Strip)
            return Empty;

        // A JPEG 2000 codestream that is not in a JP2 file stores no metadata
        var capabilities = encoder is Jpeg2000Encoder { Container: Jpeg2000Container.Codestream } ? FormatCapabilities.Get(ImageFormat.Unknown) : FormatCapabilities.Get(format, pixelFormat, encoder);
        var context = new PlanContext(format, handling);

        IccProfile? icc = null;
        float[]? chromaticities = null;
        if (metadata.IccProfile is { } iccProfile)
        {
            if (format is ImageFormat.OpenExr or ImageFormat.Radiance && metadata.Cicp is null && (pixelFormat is null || ColorProfileCompatibility.IsCompatible(iccProfile, pixelFormat.Value)))
            {
                chromaticities = LinearColorProfile.TryGetChromaticities(iccProfile);
            }

            if (chromaticities is not null)
            {
                // The format stores the numbers the profile was made from
            }
            else if (!capabilities.Icc)
            {
                context.Unsupported("ICC color profile");
            }
            else
            {
                if (!MetadataValidation.TryValidateIccProfile(iccProfile.Data.Span, out var error))
                    throw new InvalidImageContentException("The ICC profile is malformed: " + error, format);

                // WebP, BMP and GIF store RGB samples whatever the pixel format: a gray source is written as RGB
                var labeled = format is ImageFormat.WebP or ImageFormat.Bmp or ImageFormat.Gif && pixelFormat is { } source && PixelFormats.IsGrayscale(source) ? PixelFormat.Rgb24 : pixelFormat;
                if (labeled is { } pixels && !ColorProfileCompatibility.IsCompatible(iccProfile.ColorSpace, pixels))
                {
                    context.Unsupported(string.Create(CultureInfo.InvariantCulture, $"ICC color profile declaring the {iccProfile.ColorSpace} color space for {pixels} pixels"));
                }
                else if (format == ImageFormat.Jpeg && iccProfile.Data.Length > MaxJpegIccBytes)
                {
                    context.Unsupported("ICC color profile larger than 255 JPEG APP2 segments");
                }
                else if (format == ImageFormat.Jpeg2000 && !Jpeg2000RestrictedIcc.IsRestricted(iccProfile.Data.Span))
                {
                    context.Unsupported("ICC color profile that is neither a grayscale profile nor a matrix-based RGB profile (the only ones a JP2 file allows)");
                }
                else
                {
                    icc = iccProfile;
                }
            }
        }

        byte[]? exif = null;
        if (capabilities.Exif)
        {
            if (metadata.ExifProfile is { } exifProfile)
            {
                exif = ExifTiff.Rewrite(exifProfile.Data.Span, metadata.Orientation, canvasSize, removeThumbnail: false, format, metadata.Resolution);
                if (format == ImageFormat.Jpeg && exif.Length > MaxJpegExifBytes)
                {
                    // The new resolution can make the block longer than its segment: the block then keeps the one it has
                    exif = ExifTiff.Rewrite(exifProfile.Data.Span, metadata.Orientation, canvasSize, removeThumbnail: false, format);
                }
            }
            else if (metadata.Orientation != ExifOrientation.TopLeft && !capabilities.NativeOrientation)
            {
                exif = ExifTiff.CreateMinimal(metadata.Orientation);
            }

            if (exif is not null && format == ImageFormat.Jpeg && exif.Length > MaxJpegExifBytes)
            {
                context.Unsupported("EXIF profile larger than one JPEG APP1 segment");
                exif = null;
            }
            else if (exif is not null && format == ImageFormat.JpegXr && JpegXrFileWriter.HasReservedTags(exif))
            {
                // The other tags are written
                context.Unsupported("EXIF tags whose numbers are reserved (0x1000 to 0x3FFF and 0x5000 to 0x7FFF)");
            }
        }
        else
        {
            if (metadata.ExifProfile is not null)
            {
                context.Unsupported("EXIF profile");
            }

            if (metadata.Orientation != ExifOrientation.TopLeft && !capabilities.NativeOrientation)
            {
                context.Unsupported("EXIF orientation other than TopLeft");
            }
        }

        XmpProfile? xmp = null;
        if (metadata.XmpProfile is { } xmpProfile)
        {
            if (!capabilities.Xmp)
            {
                context.Unsupported("XMP packet");
            }
            else
            {
                if (!MetadataValidation.TryValidateXmpPacket(xmpProfile.Data.Span, out var error))
                    throw new InvalidImageContentException("The XMP packet is malformed: " + error, format);

                var reconciled = XmpPacketReconciler.Reconcile(xmpProfile, metadata.Orientation, canvasSize);
                if (format == ImageFormat.Jpeg && reconciled.Data.Length > MaxJpegStandardXmpBytes)
                {
                    // Dimensions with more digits can make the packet longer than its segment: the packet then keeps the ones it has
                    reconciled = XmpPacketReconciler.Reconcile(xmpProfile, metadata.Orientation, size: null);
                }

                xmpProfile = reconciled;
                if (format == ImageFormat.Jpeg && xmpProfile.Data.Length > MaxJpegStandardXmpBytes)
                {
                    context.Unsupported("XMP packet larger than one JPEG APP1 segment (extended XMP)");
                }
                else if (format == ImageFormat.Gif && xmpProfile.Data.Span.Contains((byte)0))
                {
                    // The packet is stored as it is and read as data sub-blocks: a 0x00 byte would end them
                    context.Unsupported("XMP packet with a NUL character (a GIF stores the packet as it is)");
                }
                else
                {
                    xmp = xmpProfile;
                }
            }
        }

        var text = new List<ImageTextEntry>(metadata.TextEntries.Count);
        foreach (var entry in metadata.TextEntries)
        {
            if (capabilities.IsTextEntrySupported(entry) && !(capabilities.HasUniqueTextKeywords && ContainsKeyword(text, entry.Keyword)))
            {
                text.Add(entry);
            }
            else
            {
                context.Unsupported(string.Create(CultureInfo.InvariantCulture, $"text entry '{entry.Keyword}'"));
            }
        }

        ImageResolution? resolution = null;
        if (metadata.Resolution is { } value)
        {
            // The resolution of the EXIF data is enough for a format that has no field for it, or whose field cannot hold it. One
            // that only came from EXIF data the caller has removed since is not reported: the caller removed it
            var isOptional = metadata.IsResolutionFromExif || (exif is not null && ExifTiff.HasResolution(exif, value));
            if (!capabilities.Resolution)
            {
                if (!isOptional)
                {
                    context.Unsupported("resolution");
                }
            }
            else
            {
                bool representable;
                try
                {
                    if (format == ImageFormat.Jpeg)
                    {
                        _ = ResolutionConversion.ToJfifDensity(value);
                    }
                    else if (format == ImageFormat.Tiff)
                    {
                        _ = ResolutionConversion.ToTiffRational(value);
                    }
                    else if (format == ImageFormat.Jpeg2000)
                    {
                        _ = ResolutionConversion.ToJp2Resolution(value);
                    }
                    else if (format == ImageFormat.JpegXr)
                    {
                        // Single-precision numbers, where 0 stands for no resolution
                        if (!IsSingleResolution(value.HorizontalDpi) || !IsSingleResolution(value.VerticalDpi))
                            throw new UnsupportedImageFeatureException("The resolution is outside the range of the JPEG XR fields.", format, "Resolution");
                    }
                    else if (format == ImageFormat.Psd)
                    {
                        // Fixed-point numbers of 16.16 bits: from 1/65536 to 32,767 pixels per inch
                        if (!IsPsdResolution(value.HorizontalDpi) || !IsPsdResolution(value.VerticalDpi))
                            throw new UnsupportedImageFeatureException("The resolution is outside the range of the PSD fields.", format, "Resolution");
                    }
                    else
                    {
                        _ = ResolutionConversion.ToPngPhys(value);
                    }

                    representable = true;
                }
                catch (UnsupportedImageFeatureException)
                {
                    representable = false;
                }

                if (representable)
                {
                    resolution = value;
                }
                else if (!isOptional)
                {
                    context.Unsupported("resolution (outside the range of the format's integer density fields)");
                }
            }
        }

        var transferFunction = ColorTransferFunction.Srgb;
        CicpColorDescription? storedCicp;
        if (capabilities.LinearOnly)
        {
            // OpenEXR and Radiance HDR samples are linear light, described by the chromaticities of their primaries: the
            // label of any other samples would change their meaning
            transferFunction = ColorTransferFunction.Linear;
            storedCicp = null;
            if (metadata.Cicp is { } exrCicp)
            {
                // DDS has no primaries (BT.709), KTX 2.0 those of its data format descriptor
                var storable = format switch
                {
                    ImageFormat.Dds => exrCicp.ColorPrimaries is 1,
                    ImageFormat.Ktx2 => Ktx2TextureWriter.CanStore(exrCicp),
                    _ => exrCicp.ColorPrimaries is 1 or 9 or 11 or 12,
                };
                if (exrCicp.TransferCharacteristics == CicpTransfer.Linear && storable)
                {
                    storedCicp = exrCicp;
                }
                else if (!IsLinearSrgbEquivalent(exrCicp, metadata.TransferFunction))
                {
                    context.Unsupported($"CICP color description other than linear BT.709, BT.2020 or P3 primaries ({ImageFormatNames.Get(format)} stores linear-light samples)");
                }
            }
            else if (metadata.TransferFunction != ColorTransferFunction.Linear && metadata.IccProfile is null)
            {
                context.Unsupported($"sRGB transfer function ({ImageFormatNames.Get(format)} stores linear-light samples: sRGB-encoded samples would be read as linear light)");
            }
        }
        else if (encoder is PnmEncoder { PixelLayout: not PnmPixelLayout.Bitmap, ColorInterpretation: not PnmColorInterpretation.Srgb } pnm)
        {
            // A Netpbm file does not say what its samples measure: they must be what the encoder was told
            storedCicp = null;
            if (!PnmFormat.IsDescribedAs(metadata, pnm.ColorInterpretation))
            {
                context.Unsupported(pnm.ColorInterpretation == PnmColorInterpretation.Bt709
                    ? "color description, which is not the BT.709 one PnmEncoder.ColorInterpretation declares"
                    : "color description, which is not the linear-light one PnmEncoder.ColorInterpretation declares");
            }
        }
        else
        {
            // AVIF and HEIC store any CICP color description; PNG stores it when no ICC profile is written (its cICP chunk
            // takes precedence over the profile); JPEG XL, DPX and KTX 2.0 store the ones they can enumerate, as their color
            // encoding, when no ICC profile is written. Elsewhere a written ICC profile describes the colors in its place
            storedCicp = capabilities.Cicp || (capabilities.CicpWithoutIcc && icc is null) ? metadata.Cicp : null;
            if (metadata.TransferFunction == ColorTransferFunction.Linear)
            {
                if (capabilities.LinearTransfer)
                {
                    transferFunction = ColorTransferFunction.Linear;
                }
                else if (icc is not null || storedCicp is not { TransferCharacteristics: CicpTransfer.Linear })
                {
                    // Writing linear-light samples without the label, or a description that says it, would relabel them as sRGB
                    context.Unsupported("linear transfer function (linear-light samples would be read as sRGB)");
                }
            }
            else if (capabilities.LinearTransfer && icc is null && metadata.Cicp is { } described && IsLinearSrgbEquivalent(described, metadata.TransferFunction))
            {
                // The label says what the description says
                transferFunction = ColorTransferFunction.Linear;
            }
            else if (capabilities.ImpliesLinearTransfer && icc is null && (metadata.Cicp is null || IsSrgbEquivalent(metadata.Cicp)))
            {
                // The format reads the samples as linear light: writing samples labeled sRGB would relabel them as linear
                context.Unsupported("sRGB transfer function (floating-point TIFF samples without an ICC profile are read as linear light)");
            }

            // Without profile, dropping a description that is not equivalent to what the file says without it would relabel
            // the samples: linear BT.2020 is neither sRGB nor linear sRGB
            if (storedCicp is null && metadata.Cicp is { } cicp && icc is null
                && !(transferFunction == ColorTransferFunction.Linear ? IsLinearSrgbEquivalent(cicp, transferFunction) : IsSrgbEquivalent(cicp)))
            {
                var enumerated = format switch
                {
                    ImageFormat.Dpx => DpxFormat.FromCicp(cicp) is not null,
                    ImageFormat.Ktx2 => Ktx2TextureWriter.CanStore(cicp),
                    _ => JpegXlEncoderColor.FromCicp(cicp) is not null,
                };
                if (capabilities.EnumeratedCicp && enumerated)
                {
                    // The description has a transfer function: it is declared in the place of the label
                    storedCicp = cicp;
                    transferFunction = ColorTransferFunction.Srgb;
                }
                else
                {
                    var read = transferFunction == ColorTransferFunction.Linear || capabilities.ImpliesLinearTransfer ? "linear sRGB" : "sRGB";
                    context.Unsupported($"CICP color description (the samples would be read as {read})");
                }
            }
        }

        // The light levels and the mastering display describe high dynamic range samples: dropping them changes how the
        // samples are displayed, like dropping the color description they complete
        // JPEG XL has no light levels, but the upper bound of the light of a PQ image is one
        var hasContentLightLevel = capabilities.ContentLightLevel || (format == ImageFormat.JpegXl && metadata.ContentLightLevel is { } level && JpegXlFeaturePolicy.CanStore(level, storedCicp));
        var contentLightLevel = hasContentLightLevel ? metadata.ContentLightLevel : null;
        if (metadata.ContentLightLevel is not null && !hasContentLightLevel)
        {
            context.Unsupported("content light level");
        }

        // PNG stores the mastering display with a color description only (mDCV needs a cICP chunk)
        var hasMasteringDisplay = capabilities.MasteringDisplay && (!capabilities.CicpWithoutIcc || storedCicp is not null);
        var masteringDisplay = hasMasteringDisplay ? metadata.MasteringDisplay : null;
        if (metadata.MasteringDisplay is not null && !hasMasteringDisplay)
        {
            context.Unsupported("mastering display color volume");
        }

        // Pixels are square in a format that has no field for their shape: only another ratio would be lost
        var pixelAspectRatio = capabilities.PixelAspectRatio ? metadata.PixelAspectRatio : null;
        if (metadata.PixelAspectRatio is { IsSquare: false } && !capabilities.PixelAspectRatio)
        {
            context.Unsupported("pixel aspect ratio");
        }

        if (format == ImageFormat.Gif && pixelAspectRatio is not null && GifPixelAspectRatio.Encode(pixelAspectRatio) is null)
        {
            context.Unsupported("pixel aspect ratio (a GIF stores a multiple of 1/64, from 1/4 to 270/64)");
            pixelAspectRatio = null;
        }

        if (format == ImageFormat.Png && pixelAspectRatio is not null && !IsStoredAsPngAspectRatio(pixelAspectRatio, resolution, context))
        {
            pixelAspectRatio = null;
        }

        var orientation = capabilities.NativeOrientation ? metadata.Orientation : ExifOrientation.TopLeft;
        if (format == ImageFormat.Ktx2 && Ktx2TextureWriter.GetOrientation(orientation) is null)
        {
            // KTXorientation flips the axes, it cannot transpose them
            context.Unsupported("orientation that transposes the image (KTXorientation only flips the axes)");
            orientation = ExifOrientation.TopLeft;
        }

        // The encoder writes the image data again: a chunk that depends on it is only copied when the caller says it still
        // describes the image (PNG specification, section 14.2). The other formats have no raw chunks.
        List<PngChunk>? pngChunks = null;
        if (format == ImageFormat.Png && metadata.PngChunks.Count > 0)
        {
            var writeUnsafe = encoder is PngEncoder { WriteUnsafeToCopyChunks: true };
            pngChunks = [.. metadata.PngChunks.Where(chunk => chunk.IsSafeToCopy || writeUnsafe)];
        }

        var cineonHeader = format == ImageFormat.Cineon ? metadata.CineonHeader : null;
        return new MetadataWritePlan(icc, exif, xmp, text, resolution, transferFunction, orientation, storedCicp, contentLightLevel, masteringDisplay, pixelAspectRatio, pngChunks, cineonHeader, chromaticities);
    }

    /// <summary>
    /// Determines whether a pixel aspect ratio is written in the pHYs chunk of a PNG file, which is the place of the resolution
    /// when there is one: the densities that are written for it must then have this ratio, which needs no other field.
    /// </summary>
    private static bool IsStoredAsPngAspectRatio(PixelAspectRatio ratio, ImageResolution? resolution, PlanContext context)
    {
        if (resolution is null)
        {
            if (ResolutionConversion.ToPngPhys(ratio) is not null)
                return true;

            context.Unsupported("pixel aspect ratio (outside the range of the format's integer density fields)");
            return false;
        }

        var (x, y) = ResolutionConversion.ToPngPhys(resolution);
        if ((ulong)ratio.HorizontalSpacing * x != (ulong)ratio.VerticalSpacing * y)
        {
            context.Unsupported("pixel aspect ratio with a resolution that gives another one (the pHYs chunk stores one or the other)");
        }

        return false;
    }

    private static bool IsSingleResolution(double value) => (float)value is > 0 and < float.PositiveInfinity;

    private static bool IsPsdResolution(double dpi) => Math.Round(dpi * 65536, MidpointRounding.AwayFromZero) is >= 1 and <= int.MaxValue;

    private static bool ContainsKeyword(List<ImageTextEntry> entries, string keyword)
    {
        foreach (var entry in entries)
        {
            if (string.Equals(entry.Keyword, keyword, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Applies the metadata policy to the settings of one frame: a cursor hotspot is stored by cursor outputs only, so for
    /// any other output it is metadata the format cannot represent.
    /// </summary>
    /// <param name="metadata">The frame settings.</param>
    /// <param name="format">The output format.</param>
    /// <param name="handling">The encoder's metadata policy.</param>
    /// <exception cref="UnsupportedImageFeatureException">The frame has a hotspot the output cannot store and <paramref name="handling"/> is <see cref="MetadataHandling.Strict"/>.</exception>
    public static void ValidateFrameMetadata(FrameMetadata metadata, ImageFormat format, MetadataHandling handling)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        if (metadata.Hotspot is not null && !ImageOutputCapabilities.StoresFrameHotspot(format))
        {
            new PlanContext(format, handling).Unsupported("cursor hotspot");
        }
    }

    /// <summary>
    /// Returns whether a CICP color description labels samples that are displayed like untagged sRGB samples: BT.709 or
    /// unspecified primaries (1, 2) with the sRGB or an unspecified transfer function (13, 2).
    /// </summary>
    internal static bool IsSrgbEquivalent(CicpColorDescription cicp) => cicp.ColorPrimaries is 1 or 2 && cicp.TransferCharacteristics is 13 or 2;

    /// <summary>
    /// Returns whether a CICP color description labels samples that are displayed like samples labeled
    /// <see cref="ColorTransferFunction.Linear"/>: BT.709 or unspecified primaries (1, 2) with the linear transfer function (8),
    /// or with an unspecified one (2) that the label completes. Linear samples of other primaries are not linear sRGB.
    /// </summary>
    private static bool IsLinearSrgbEquivalent(CicpColorDescription cicp, ColorTransferFunction label)
        => cicp.ColorPrimaries is 1 or 2 && (cicp.TransferCharacteristics is CicpTransfer.Linear || (cicp.TransferCharacteristics is 2 && label == ColorTransferFunction.Linear));

    [StructLayout(LayoutKind.Auto)]
    private readonly struct PlanContext(ImageFormat format, MetadataHandling handling)
    {
        public void Unsupported(string feature)
        {
            if (handling == MetadataHandling.Strict)
                throw new UnsupportedImageFeatureException($"The {format} format cannot store the {feature}. Remove it, or set the encoder's MetadataHandling to DiscardUnsupported or Strip.", format, "Metadata: " + feature);
        }
    }

    /// <summary>The metadata each output format can store.</summary>
    internal sealed class FormatCapabilities
    {
        private static readonly FormatCapabilities None = new(icc: false, exif: false, xmp: false, resolution: false, TextSupport.None);
        private static readonly FormatCapabilities Qoi = new(icc: false, exif: false, xmp: false, resolution: false, TextSupport.None, linearTransfer: true);
        // PNG stores a CICP color description in a cICP chunk when no ICC profile is written, with the mastering display
        // (mDCV, which needs the cICP chunk) and the light levels (cLLI); a pHYs chunk stores a resolution, or the pixel
        // aspect ratio when there is none
        private static readonly FormatCapabilities Png = new(icc: true, exif: true, xmp: true, resolution: true, TextSupport.PngKeywords, cicpWithoutIcc: true, contentLightLevel: true, masteringDisplay: true, pixelAspectRatio: true);
        // GIF stores an ICC profile and an XMP packet in application extensions (ICCRGBG1012, XMP DataXMP), and the pixel
        // aspect ratios that the byte of its logical screen descriptor can express (GifPixelAspectRatio)
        private static readonly FormatCapabilities Gif = new(icc: true, exif: false, xmp: true, resolution: false, TextSupport.CommentsOnly, pixelAspectRatio: true);
        private static readonly FormatCapabilities Jpeg = new(icc: true, exif: true, xmp: true, resolution: true, TextSupport.JpegComments);
        private static readonly FormatCapabilities WebP = new(icc: true, exif: true, xmp: true, resolution: false, TextSupport.None);
        private static readonly FormatCapabilities Bmp = new(icc: true, exif: false, xmp: false, resolution: true, TextSupport.None);

        private static readonly FormatCapabilities Ani = new(icc: false, exif: false, xmp: false, resolution: false, TextSupport.AniInfo);

        // TIFF stores the orientation in its own tag, so no EXIF block has to be synthesized for it
        private static readonly FormatCapabilities Tiff = new(icc: true, exif: false, xmp: true, resolution: true, TextSupport.None, nativeOrientation: true);

        // A TIFF page of floating-point samples is linear light, unless an ICC profile describes it
        private static readonly FormatCapabilities TiffFloatingPoint = new(icc: true, exif: false, xmp: true, resolution: true, TextSupport.None, linearTransfer: true, nativeOrientation: true, impliesLinearTransfer: true);

        // AVIF stores the orientation as item properties (irot and imir), the color description in a colr box, and the
        // light levels, the mastering display and the shape of the pixels in clli, mdcv and pasp boxes
        private static readonly FormatCapabilities Avif = new(icc: true, exif: true, xmp: true, resolution: false, TextSupport.None, nativeOrientation: true, cicp: true, contentLightLevel: true, masteringDisplay: true, pixelAspectRatio: true);

        // HEIC has the container of AVIF, with the same clli, mdcv and pasp boxes (HeifContainerFeatures.DisplayMetadata)
        private static readonly FormatCapabilities Heic = new(icc: true, exif: true, xmp: true, resolution: false, TextSupport.None, nativeOrientation: true, cicp: true, contentLightLevel: true, masteringDisplay: true, pixelAspectRatio: true);

        // JPEG XL stores the orientation, the linear transfer function and an enumerable CICP description in its image header
        private static readonly FormatCapabilities JpegXl = new(icc: true, exif: true, xmp: true, resolution: false, TextSupport.None, linearTransfer: true, nativeOrientation: true, enumeratedCicp: true);

        // A JP2 file; the orientation is the one of its EXIF data
        private static readonly FormatCapabilities Jp2 = new(icc: true, exif: true, xmp: true, resolution: true, TextSupport.None);

        // OpenEXR stores linear light only, with the chromaticities of its primaries (BT.709 without the attribute)
        private static readonly FormatCapabilities OpenExr = new(icc: false, exif: false, xmp: false, resolution: false, TextSupport.None, linearTransfer: true, linearOnly: true);
        private static readonly FormatCapabilities Radiance = new(icc: false, exif: false, xmp: false, resolution: false, TextSupport.None, linearTransfer: true, linearOnly: true);

        // DPX stores the orientation and the pixel aspect ratio in its image headers, and the transfer characteristics
        // and colorimetric specifications of Tables 5A and 5B: linear light, BT.709 and the two BT.601 systems
        // PSD stores its metadata as image resources; the samples of a 32-bit document without ICC profile are linear light
        private static readonly FormatCapabilities Psd = new(icc: true, exif: true, xmp: true, resolution: true, TextSupport.None);
        private static readonly FormatCapabilities PsdFloatingPoint = new(icc: true, exif: true, xmp: true, resolution: true, TextSupport.None, linearTransfer: true, impliesLinearTransfer: true);

        // JPEG XR stores the orientation as its spatial transformation; its floating-point samples without ICC profile are linear light
        private static readonly FormatCapabilities JpegXr = new(icc: true, exif: true, xmp: true, resolution: true, TextSupport.None, nativeOrientation: true);
        private static readonly FormatCapabilities JpegXrFloatingPoint = new(icc: true, exif: true, xmp: true, resolution: true, TextSupport.None, linearTransfer: true, nativeOrientation: true, impliesLinearTransfer: true);

        // A DNG raw image stores linear values, labeled by a linearization table for integer samples
        private static readonly FormatCapabilities Dng = new(icc: false, exif: false, xmp: true, resolution: false, TextSupport.None, linearTransfer: true, nativeOrientation: true);
        private static readonly FormatCapabilities DngFloatingPoint = new(icc: false, exif: false, xmp: true, resolution: false, TextSupport.None, linearTransfer: true, nativeOrientation: true, impliesLinearTransfer: true);

        // Cineon stores the orientation of its pixels, and no other metadata (its header is copied from CineonHeader)
        private static readonly FormatCapabilities Cineon = new(icc: false, exif: false, xmp: false, resolution: false, TextSupport.None, nativeOrientation: true);

        private static readonly FormatCapabilities Dpx = new(icc: false, exif: false, xmp: false, resolution: false, TextSupport.None, linearTransfer: true, nativeOrientation: true, enumeratedCicp: true, pixelAspectRatio: true);

        // KTX 2.0 stores the transfer function and the primaries in its data format descriptor, and KTXorientation; its
        // floating-point formats are linear light. DDS stores nothing but linear light for its floating-point formats
        private static readonly FormatCapabilities Ktx2 = new(icc: false, exif: false, xmp: false, resolution: false, TextSupport.None, linearTransfer: true, nativeOrientation: true, enumeratedCicp: true);
        private static readonly FormatCapabilities Ktx2FloatingPoint = new(icc: false, exif: false, xmp: false, resolution: false, TextSupport.None, linearTransfer: true, nativeOrientation: true, linearOnly: true);
        private static readonly FormatCapabilities DdsFloatingPoint = new(icc: false, exif: false, xmp: false, resolution: false, TextSupport.None, linearTransfer: true, linearOnly: true);

        private FormatCapabilities(bool icc, bool exif, bool xmp, bool resolution, TextSupport text, bool linearTransfer = false, bool nativeOrientation = false, bool cicp = false, bool enumeratedCicp = false, bool contentLightLevel = false, bool masteringDisplay = false, bool pixelAspectRatio = false, bool cicpWithoutIcc = false, bool impliesLinearTransfer = false, bool linearOnly = false)
        {
            ImpliesLinearTransfer = impliesLinearTransfer;
            LinearOnly = linearOnly;
            CicpWithoutIcc = cicpWithoutIcc;
            ContentLightLevel = contentLightLevel;
            MasteringDisplay = masteringDisplay;
            PixelAspectRatio = pixelAspectRatio;
            Cicp = cicp;
            EnumeratedCicp = enumeratedCicp;
            LinearTransfer = linearTransfer;
            NativeOrientation = nativeOrientation;
            Icc = icc;
            Exif = exif;
            Xmp = xmp;
            Resolution = resolution;
            Text = text;
        }

        private enum TextSupport
        {
            None,
            CommentsOnly,
            JpegComments,
            PngKeywords,
            AniInfo,
        }

        public bool Icc { get; }

        public bool Exif { get; }

        public bool Xmp { get; }

        public bool Resolution { get; }

        /// <summary>Gets a value indicating whether the format can declare linear-light samples (QOI colorspace 1).</summary>
        public bool LinearTransfer { get; }

        /// <summary>
        /// Gets a value indicating whether the samples are read as linear light when no ICC profile describes them (the
        /// floating-point samples of TIFF), so that samples labeled sRGB cannot be stored without being relabeled.
        /// </summary>
        public bool ImpliesLinearTransfer { get; }

        /// <summary>
        /// Gets a value indicating whether the format stores linear-light samples only (OpenEXR), described by the
        /// chromaticities of linear CICP descriptions: an sRGB label or another description cannot be stored.
        /// </summary>
        public bool LinearOnly { get; }

        /// <summary>
        /// Gets a value indicating whether the format stores the orientation in a field of its own (the TIFF <c>Orientation</c>
        /// tag, the AVIF <c>irot</c> and <c>imir</c> properties): no EXIF block is created to hold it.
        /// </summary>
        public bool NativeOrientation { get; }

        /// <summary>
        /// Gets a value indicating whether the format stores the CICP color descriptions that its own color encoding can
        /// enumerate, when no ICC profile is written (JPEG XL).
        /// </summary>
        public bool EnumeratedCicp { get; }

        /// <summary>Gets a value indicating whether the format stores any CICP color description (AVIF).</summary>
        public bool Cicp { get; }

        /// <summary>
        /// Gets a value indicating whether the format stores any CICP color description when no ICC profile is written (PNG,
        /// whose description takes precedence over the profile), and the mastering display only with it.
        /// </summary>
        public bool CicpWithoutIcc { get; }

        /// <summary>Gets a value indicating whether the format stores a content light level (the <c>clli</c> box of AVIF and HEIC).</summary>
        public bool ContentLightLevel { get; }

        /// <summary>Gets a value indicating whether the format stores a mastering display color volume (the <c>mdcv</c> box of AVIF and HEIC).</summary>
        public bool MasteringDisplay { get; }

        /// <summary>Gets a value indicating whether the format stores the aspect ratio of the pixels (a <c>pasp</c> box in AVIF and HEIC).</summary>
        public bool PixelAspectRatio { get; }

        /// <summary>
        /// Gets a value indicating whether the format stores at most one text entry per keyword (the ANI <c>INFO</c> list has
        /// one title and one author): a second entry with the same keyword cannot be represented.
        /// </summary>
        public bool HasUniqueTextKeywords => Text == TextSupport.AniInfo;

        private TextSupport Text { get; }

        /// <summary>Gets the capabilities of a format for the pixels it writes.</summary>
        /// <param name="format">The output format.</param>
        /// <param name="pixelFormat">The pixel format of the written frames, or <see langword="null"/> when unknown.</param>
        /// <returns>The capabilities.</returns>
        public static FormatCapabilities Get(ImageFormat format, PixelFormat? pixelFormat)
            => pixelFormat is { } written && PixelFormats.IsFloatingPoint(written) ? format switch
            {
                ImageFormat.Tiff => TiffFloatingPoint,
                ImageFormat.Psd => PsdFloatingPoint,
                ImageFormat.JpegXr => JpegXrFloatingPoint,
                ImageFormat.Dng => DngFloatingPoint,
                _ => Get(format),
            } : Get(format);

        /// <summary>Gets the capabilities of a format for the pixels it writes with the settings of an encoder.</summary>
        /// <param name="format">The output format.</param>
        /// <param name="pixelFormat">The pixel format of the written frames, or <see langword="null"/> when unknown.</param>
        /// <param name="encoder">The encoder settings, or <see langword="null"/>.</param>
        /// <returns>The capabilities.</returns>
        public static FormatCapabilities Get(ImageFormat format, PixelFormat? pixelFormat, ImageEncoder? encoder) => encoder switch
        {
            // The texture formats of floating-point or signed samples store linear light
            DdsEncoder dds => DdsTextureWriter.IsFloatingPoint(dds.TextureFormat ?? DdsTextureWriter.GetDefaultFormat(pixelFormat ?? PixelFormat.Rgba32)) ? DdsFloatingPoint : None,
            Ktx2Encoder ktx2 => Ktx2TextureWriter.IsFloatingPoint(ktx2.TextureFormat ?? Ktx2TextureWriter.GetDefaultFormat(pixelFormat ?? PixelFormat.Rgba32)) ? Ktx2FloatingPoint : Ktx2,
            _ => Get(format, pixelFormat),
        };

        public static FormatCapabilities Get(ImageFormat format) => format switch
        {
            ImageFormat.Png => Png,
            ImageFormat.Gif => Gif,
            ImageFormat.Jpeg => Jpeg,
            ImageFormat.WebP => WebP,
            ImageFormat.Qoi => Qoi,
            ImageFormat.Bmp => Bmp,
            ImageFormat.Tiff => Tiff,
            ImageFormat.Ani => Ani,
            ImageFormat.Avif => Avif,
            ImageFormat.Heic => Heic,
            ImageFormat.JpegXl => JpegXl,
            ImageFormat.Jpeg2000 => Jp2,
            ImageFormat.JpegXr => JpegXr,
            ImageFormat.OpenExr => OpenExr,
            ImageFormat.Radiance => Radiance,
            ImageFormat.Dpx => Dpx,
            ImageFormat.Psd => Psd,
            ImageFormat.Dng => Dng,
            ImageFormat.Cineon => Cineon,
            ImageFormat.Ktx2 => Ktx2,
            _ => None,
        };

        public bool IsTextEntrySupported(ImageTextEntry entry) => Text switch
        {
            // GIF comment extensions store a bare comment (no keyword, language or translation) in any number of sub-blocks;
            // they are read as Latin-1, so the value must be Latin-1 to round-trip
            TextSupport.CommentsOnly => IsBareComment(entry) && !entry.Value.AsSpan().ContainsAnyExceptInRange('\0', 'ÿ'),

            // JPEG COM segments are read as Latin-1: one segment per comment, so the value must be
            // Latin-1 and fit one segment (a longer comment would come back as several entries)
            TextSupport.JpegComments => IsBareComment(entry) && entry.Value.Length <= MaxJpegCommentLength && !entry.Value.AsSpan().ContainsAnyExceptInRange('\0', 'ÿ'),
            TextSupport.PngKeywords => IsValidPngTextEntry(entry),

            // The ANI INFO list stores a title (INAM) and an author (IART) as NUL-terminated strings read as Latin-1
            TextSupport.AniInfo => IsAniInfoKeyword(entry.Keyword) && entry.LanguageTag is null && entry.TranslatedKeyword is null && !entry.Value.AsSpan().ContainsAnyExceptInRange('\u0001', 'ÿ'),
            _ => false,
        };

        private static bool IsAniInfoKeyword(string keyword) => keyword is AniFormat.TitleKeyword or AniFormat.AuthorKeyword;

        private static bool IsBareComment(ImageTextEntry entry) => string.Equals(entry.Keyword, ImageTextEntry.CommentKeyword, StringComparison.Ordinal) && entry.LanguageTag is null && entry.TranslatedKeyword is null;

        /// <summary>
        /// PNG text entries (tEXt/zTXt/iTXt): a valid keyword (<see cref="IsValidPngKeyword"/>) other than the XMP keyword
        /// <c>XML:com.adobe.xmp</c> (reserved for <see cref="ImageMetadata.XmpProfile"/>); a value and a translated keyword
        /// without NUL characters and encodable as UTF-8 (no unpaired surrogate); a well-formed language tag
        /// (<see cref="LanguageTagSyntax"/>).
        /// </summary>
        internal static bool IsValidPngTextEntry(ImageTextEntry entry)
        {
            if (!IsValidPngKeyword(entry.Keyword) || string.Equals(entry.Keyword, "XML:com.adobe.xmp", StringComparison.Ordinal))
                return false;

            if (!IsValidPngText(entry.Value) || (entry.TranslatedKeyword is not null && !IsValidPngText(entry.TranslatedKeyword)))
                return false;

            return entry.LanguageTag is null || LanguageTagSyntax.IsWellFormed(entry.LanguageTag);

            static bool IsValidPngText(string value) => !value.Contains('\0', StringComparison.Ordinal) && !HasLoneSurrogate(value);

            static bool HasLoneSurrogate(string value)
            {
                for (var i = 0; i < value.Length; i++)
                {
                    if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                    {
                        i++;
                    }
                    else if (char.IsSurrogate(value[i]))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>PNG keywords: 1-79 printable Latin-1 characters (32-126, 161-255), no leading, trailing or consecutive spaces.</summary>
        internal static bool IsValidPngKeyword(string keyword)
        {
            if (keyword.Length is < 1 or > 79 || keyword[0] == ' ' || keyword[^1] == ' ')
                return false;

            for (var i = 0; i < keyword.Length; i++)
            {
                var c = keyword[i];
                if (c is not ((>= ' ' and <= '~') or (>= '¡' and <= 'ÿ')))
                    return false;

                if (c == ' ' && keyword[i - 1] == ' ')
                    return false;
            }

            return true;
        }
    }
}
