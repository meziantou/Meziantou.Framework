using System.Collections.ObjectModel;

namespace Meziantou.Framework.Imaging.Metadata;

/// <summary>
/// Mutable image-wide metadata: orientation, resolution, pixel aspect ratio, color profile, transfer function, CICP color
/// description, content light level, mastering display color volume, EXIF, XMP and text entries.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Clone"/> produces an independent container: mutable state (such as <see cref="TextEntries"/>) is copied,
/// while immutable values (profiles, blobs, text entries) are shared.
/// </para>
/// <para>
/// When an image is saved, metadata the encoder cannot represent causes an <see cref="UnsupportedImageFeatureException"/>
/// unless the encoder's <see cref="Formats.ImageEncoder.MetadataHandling"/> allows discarding it.
/// </para>
/// </remarks>
public sealed class ImageMetadata
{
    /// <summary>Gets or sets the format the image was decoded from. This is informational only and never selects an output format.</summary>
    public ImageFormat SourceFormat { get; set; }

    /// <summary>Gets or sets the orientation of the stored pixels. Defaults to <see cref="ExifOrientation.TopLeft"/>.</summary>
    /// <remarks>This typed value is authoritative: it overrides the orientation tag of <see cref="ExifProfile"/> when serialized.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="ExifOrientation"/>.</exception>
    public ExifOrientation Orientation
    {
        get;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The orientation must be between 1 and 8.");

            field = value;
        }
    } = ExifOrientation.TopLeft;

    /// <summary>
    /// Gets or sets the physical resolution, or <see langword="null"/> if unspecified. An operation that swaps the axes of the
    /// image (a quarter turn, an orientation that transposes) swaps its terms.
    /// </summary>
    /// <remarks>
    /// Decoders report the resolution of the container (PNG <c>pHYs</c>, JFIF density...), or the one of the EXIF data when the
    /// container gives none. On save, the value is authoritative: it is written to the container, and the resolution of
    /// <see cref="ExifProfile"/>, when it has one, is rewritten to match. A format whose container has no resolution (WebP, AVIF,
    /// HEIC, JPEG XL) stores it when the EXIF data has one. <see langword="null"/> leaves the EXIF data unchanged. A value that
    /// was only read from the EXIF data can be lost with it: when <see cref="ExifProfile"/> is removed, the formats that have
    /// no place for the value drop it, whatever the <see cref="Formats.ImageEncoder.MetadataHandling"/>.
    /// </remarks>
    public ImageResolution? Resolution
    {
        get => _resolution;
        set => SetResolution(value, isFromExif: false);
    }

    /// <summary>
    /// Gets a value indicating whether <see cref="Resolution"/> was read from the EXIF data of a file whose container gives
    /// none, and not set since.
    /// </summary>
    internal bool IsResolutionFromExif { get; private set; }

    /// <summary>Gets or sets the ICC color profile, or <see langword="null"/> if the pixels are untagged (assumed sRGB or sGray).</summary>
    public IccProfile? IccProfile { get; set; }

    /// <summary>
    /// Gets or sets the transfer function of the stored color samples. Defaults to <see cref="ColorTransferFunction.Srgb"/>
    /// (sRGB encoded, or described by <see cref="IccProfile"/>).
    /// </summary>
    /// <remarks>
    /// This is a label: setting it does not convert the pixels. <see cref="ImageProcessingExtensions.ConvertColorProfile"/>
    /// converts <see cref="ColorTransferFunction.Linear"/> samples as linear light and resets the label. Linear-light
    /// resizing (<see cref="ResizeWorkingSpace.LinearSrgb"/>) and convolution (<see cref="ConvolutionWorkingSpace.LinearSrgb"/>) filter
    /// <see cref="ColorTransferFunction.Linear"/> samples directly, as they already are linear light. The encoders of the
    /// formats that have no field for <see cref="ColorTransferFunction.Linear"/>, and whose samples are not linear light, treat
    /// it as metadata they cannot store (<see cref="Formats.ImageEncoder.MetadataHandling"/>), unless they store a
    /// <see cref="Cicp"/> that has linear transfer characteristics.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="ColorTransferFunction"/>.</exception>
    public ColorTransferFunction TransferFunction
    {
        get;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The transfer function is not valid.");

            field = value;
        }
    }

    /// <summary>
    /// Gets or sets the CICP color description of the pixels, or <see langword="null"/> when none is signalled (the pixels are
    /// assumed sRGB, or described by <see cref="IccProfile"/>).
    /// </summary>
    /// <remarks>
    /// This is a label: loading and saving never convert the pixels. When an <see cref="IccProfile"/> is also present, the
    /// profile describes the color primaries and the transfer function. Without profile,
    /// <see cref="ImageProcessingExtensions.ConvertColorProfile"/> converts the pixels from the color space of the
    /// description (and removes it), and linear-light resizing and convolution decode the samples with the function of
    /// its transfer characteristics. AVIF and HEIC files declare a description, and so do the JPEG XL
    /// files whose enumerated color encoding has code points. The AVIF and HEIC encoders store any description and the JPEG XL
    /// encoder the ones the format can enumerate; the other encoders treat a description that is equivalent neither to sRGB
    /// nor to the linear sRGB samples their format stores as metadata they cannot store
    /// (<see cref="Formats.ImageEncoder.MetadataHandling"/>).
    /// </remarks>
    public CicpColorDescription? Cicp { get; set; }

    /// <summary>Gets or sets the content light level of high dynamic range pixels, or <see langword="null"/> when none is declared.</summary>
    /// <remarks>
    /// This is a label: no operation computes it from the pixels, and the operations that keep the color space of the
    /// pixels keep it. <see cref="ImageProcessingExtensions.ConvertColorProfile"/> removes it, since it no longer describes
    /// the converted pixels. AVIF, HEIC and PNG store it, and JPEG XL stores the maximum level of PQ samples as its intensity
    /// target; the other encoders treat it as metadata they cannot store
    /// (<see cref="Formats.ImageEncoder.MetadataHandling"/>).
    /// </remarks>
    public ContentLightLevel? ContentLightLevel { get; set; }

    /// <summary>Gets or sets the color volume of the display the pixels were mastered on, or <see langword="null"/> when none is declared.</summary>
    /// <remarks>
    /// This is a label: it does not describe the color space of the pixels (<see cref="Cicp"/> or
    /// <see cref="IccProfile"/> does). <see cref="ImageProcessingExtensions.ConvertColorProfile"/> removes it, since it no
    /// longer describes the converted pixels. Only AVIF stores it; the other encoders treat it as metadata they cannot
    /// store (<see cref="Formats.ImageEncoder.MetadataHandling"/>).
    /// </remarks>
    public MasteringDisplayColorVolume? MasteringDisplay { get; set; }

    /// <summary>Gets or sets the aspect ratio of the pixels, or <see langword="null"/> when none is declared (the pixels are square).</summary>
    /// <remarks>
    /// This is a label: no operation resamples the pixels to make them square. The operations that swap the axes of the
    /// image swap its terms. AVIF, HEIC and DPX store it, PNG when there is no <see cref="Resolution"/> (whose densities give
    /// the ratio otherwise), and GIF in multiples of 1/64; the other encoders treat a ratio that is not square as metadata
    /// they cannot store (<see cref="Formats.ImageEncoder.MetadataHandling"/>).
    /// </remarks>
    public PixelAspectRatio? PixelAspectRatio { get; set; }

    /// <summary>
    /// Gets or sets the windows of the OpenEXR file the image was decoded from, or <see langword="null"/> for the other
    /// formats. This is informational only, like <see cref="SourceFormat"/>: it describes the file, not the pixels.
    /// </summary>
    /// <remarks>
    /// No operation updates it, and every encoder ignores it: <see cref="Formats.OpenExrEncoder"/> writes both windows from
    /// (0, 0), the size of the image.
    /// </remarks>
    public OpenExrWindows? OpenExrWindows { get; set; }

    /// <summary>
    /// Gets or sets the variables of the header of the Radiance HDR file the image was decoded from, or
    /// <see langword="null"/> for the other formats. This is informational only, like <see cref="SourceFormat"/>: it
    /// describes the file, not the pixels (the exposure and the color correction it reports are not applied).
    /// </summary>
    /// <remarks>No operation updates it, and every encoder ignores it.</remarks>
    public RadianceHeader? RadianceHeader { get; set; }

    /// <summary>
    /// Gets or sets the properties of the DNG file the image was rendered from (its version and the camera that wrote it),
    /// or <see langword="null"/> for the other formats. This is informational only, like <see cref="SourceFormat"/>: it
    /// describes the file, not the pixels.
    /// </summary>
    /// <remarks>No operation updates it, and every encoder ignores it.</remarks>
    public DngProperties? DngProperties { get; set; }

    /// <summary>
    /// Gets or sets the fields of the headers of the DPX file the image was decoded from, or <see langword="null"/> for the
    /// other formats. This is informational only, like <see cref="SourceFormat"/>: it describes the file, not the pixels (the
    /// transfer characteristic it reports is not applied).
    /// </summary>
    /// <remarks>No operation updates it, and every encoder ignores it.</remarks>
    public DpxHeader? DpxHeader { get; set; }

    /// <summary>
    /// Gets or sets the fields of the header of the Cineon file the image was decoded from, or <see langword="null"/> for the
    /// other formats. This is informational only, like <see cref="SourceFormat"/>: it describes the file, not the pixels.
    /// </summary>
    /// <remarks>No operation updates it. <see cref="Formats.CineonEncoder"/> copies its fields; the other encoders ignore it.</remarks>
    public CineonHeader? CineonHeader { get; set; }

    /// <summary>
    /// Gets or sets the header, the data format descriptor and the key/value data of the KTX 2.0 file the image was
    /// decoded from, or <see langword="null"/> for the other formats. This is informational only, like
    /// <see cref="SourceFormat"/>: it describes the file, not the pixels.
    /// </summary>
    /// <remarks>No operation updates it, and every encoder ignores it.</remarks>
    public Ktx2Header? Ktx2Header { get; set; }

    /// <summary>Gets or sets the EXIF profile, or <see langword="null"/> if none.</summary>
    public ExifProfile? ExifProfile { get; set; }

    /// <summary>
    /// Gets or sets the XMP packet, or <see langword="null"/> if none. When the image is saved, the orientation and the dimensions
    /// that the packet has are rewritten to match the image (see <see cref="Metadata.XmpProfile"/>).
    /// </summary>
    public XmpProfile? XmpProfile { get; set; }

    /// <summary>Gets the textual entries, in file order. <see langword="null"/> entries are rejected.</summary>
    public IList<ImageTextEntry> TextEntries { get; } = new NonNullCollection<ImageTextEntry>();

    /// <summary>
    /// Gets the ancillary chunks of a PNG file that the library does not interpret, in file order. <see langword="null"/>
    /// entries are rejected.
    /// </summary>
    /// <remarks>
    /// The PNG decoder fills it; <see cref="Formats.PngEncoder"/> writes the chunks that are safe to copy, and the others
    /// with <see cref="Formats.PngEncoder.WriteUnsafeToCopyChunks"/>. The other encoders ignore it: the chunks only have a
    /// meaning in a PNG file.
    /// </remarks>
    public IList<PngChunk> PngChunks { get; } = new NonNullCollection<PngChunk>();

    /// <summary>Creates an independent copy of this metadata.</summary>
    /// <returns>A new instance; mutable state is copied and immutable values are shared.</returns>
    public ImageMetadata Clone()
    {
        var result = new ImageMetadata
        {
            SourceFormat = SourceFormat,
            Orientation = Orientation,
            IccProfile = IccProfile,
            TransferFunction = TransferFunction,
            Cicp = Cicp,
            ContentLightLevel = ContentLightLevel,
            MasteringDisplay = MasteringDisplay,
            PixelAspectRatio = PixelAspectRatio,
            OpenExrWindows = OpenExrWindows,
            RadianceHeader = RadianceHeader,
            DngProperties = DngProperties,
            DpxHeader = DpxHeader,
            CineonHeader = CineonHeader,
            Ktx2Header = Ktx2Header,
            ExifProfile = ExifProfile,
            XmpProfile = XmpProfile,
        };

        result.SetResolution(Resolution, IsResolutionFromExif);
        foreach (var entry in TextEntries)
        {
            result.TextEntries.Add(entry);
        }

        foreach (var chunk in PngChunks)
        {
            result.PngChunks.Add(chunk);
        }

        return result;
    }

    /// <summary>Sets <see cref="Resolution"/> and where it comes from.</summary>
    /// <param name="resolution">The resolution.</param>
    /// <param name="isFromExif"><see langword="true"/> when only the EXIF data gives the resolution.</param>
    internal void SetResolution(ImageResolution? resolution, bool isFromExif)
    {
        _resolution = resolution;
        IsResolutionFromExif = isFromExif && resolution is not null;
    }

    /// <summary>
    /// Reconciles the metadata after a geometry change (crop, auto-crop, resize, rotation) that produced a canvas of
    /// <paramref name="newSize"/>: existing EXIF pixel-dimension tags are updated and the EXIF thumbnail, now stale, is
    /// removed with the previews chained after it (their bytes are zeroed, never re-emitted). The typed <see cref="Orientation"/> is kept; it is written to the
    /// EXIF data when the image is serialized. A malformed EXIF profile is left unchanged (serializing it fails).
    /// </summary>
    /// <param name="newSize">The new canvas size.</param>
    internal void ReconcileGeometry(Size newSize) => ExifProfile = GetReconciledExifProfile(newSize, normalizeOrientation: false);

    /// <summary>
    /// Computes, without modifying this instance, the EXIF profile matching a canvas of <paramref name="newSize"/> after a
    /// geometry change (see <see cref="ReconcileGeometry(Size)"/>). Transactional operations compute it before their commit
    /// and assign it afterwards, so a failure leaves the metadata unchanged.
    /// </summary>
    /// <param name="newSize">The new canvas size.</param>
    /// <param name="normalizeOrientation">
    /// <see langword="true"/> when the pixels were transformed to the upright orientation (auto-orient): an existing
    /// orientation tag (whatever its value) is rewritten to <see cref="ExifOrientation.TopLeft"/>. No tag is added when there is none.
    /// </param>
    /// <returns>The reconciled profile, the current profile when it is malformed, or <see langword="null"/> when there is none.</returns>
    internal ExifProfile? GetReconciledExifProfile(Size newSize, bool normalizeOrientation)
    {
        if (ExifProfile is not { } exif)
            return null;

        var data = exif.Data.Span;
        if (!Internals.ExifTiff.IsValid(data))
            return exif;

        ExifOrientation? orientation = normalizeOrientation && Internals.ExifTiff.HasOrientationTag(data) ? ExifOrientation.TopLeft : null;
        var updated = Internals.ExifTiff.Rewrite(data, orientation, newSize, removeThumbnail: true);
        return new ExifProfile(MetadataBlob.FromOwnedArray(updated));
    }

    /// <summary>
    /// Removes the EXIF thumbnail after an in-place pixel edit (flip, grayscale, convolve) made it stale. The dimension tags and the
    /// orientation are unchanged. Nothing is done when there is no thumbnail or the profile is malformed.
    /// </summary>
    internal void RemoveStaleThumbnail()
    {
        // Profiles are immutable: the last one that was examined is not parsed again (a pixel written by the indexer calls
        // this method)
        if (ExifProfile is not { } exif || ReferenceEquals(exif, _profileWithoutThumbnail))
            return;

        if (Internals.ExifTiff.HasThumbnail(exif.Data.Span))
        {
            var updated = Internals.ExifTiff.Rewrite(exif.Data.Span, orientation: null, pixelSize: null, removeThumbnail: true);
            exif = new ExifProfile(MetadataBlob.FromOwnedArray(updated));
            ExifProfile = exif;
        }

        _profileWithoutThumbnail = exif;
    }

    private ImageResolution? _resolution;

    // The last profile RemoveStaleThumbnail examined: it has no thumbnail
    private ExifProfile? _profileWithoutThumbnail;

    private sealed class NonNullCollection<T> : Collection<T>
        where T : class
    {
        protected override void InsertItem(int index, T item)
        {
            ArgumentNullException.ThrowIfNull(item);
            base.InsertItem(index, item);
        }

        protected override void SetItem(int index, T item)
        {
            ArgumentNullException.ThrowIfNull(item);
            base.SetItem(index, item);
        }
    }
}
