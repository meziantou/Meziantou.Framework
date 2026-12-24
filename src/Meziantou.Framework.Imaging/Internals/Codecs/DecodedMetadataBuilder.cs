using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Collects the metadata of one input for identification and decoding, shared by every codec:
/// payloads are preserved byte for byte, structurally validated before adoption (an invalid payload is skipped like
/// unsupported ancillary data), the first occurrence wins, and every retained or decompressed byte is charged to
/// <see cref="ImageResourceLimits.MaxMetadataBytes"/> before it is retained.
/// </summary>
internal sealed class DecodedMetadataBuilder
{
    /// <summary>
    /// The number of metadata bytes charged for each retained text entry or PNG chunk, on top of its own bytes: the managed
    /// objects that hold an entry cost memory even when its content is empty, so a file made of empty entries (an empty GIF
    /// comment is 3 bytes) cannot retain an unbounded number of them.
    /// </summary>
    internal const int EntryOverheadBytes = 64;

    private readonly InputResourceTracker _tracker;

    public DecodedMetadataBuilder(InputResourceTracker tracker, ImageFormat format)
    {
        ArgumentNullException.ThrowIfNull(tracker);
        _tracker = tracker;
        Metadata = new ImageMetadata { SourceFormat = format };
    }

    /// <summary>Gets the metadata collected so far (owned by the builder; snapshots are cloned by <see cref="ImageInfo"/> and decoders).</summary>
    public ImageMetadata Metadata { get; }

    public InputResourceTracker Tracker => _tracker;

    /// <summary>Charges metadata bytes about to be retained or produced.</summary>
    /// <exception cref="ImageResourceLimitException">The metadata limit is exceeded.</exception>
    public void Charge(long bytes) => _tracker.ChargeMetadataBytes(bytes);

    /// <summary>
    /// Adopts an EXIF payload (from the TIFF header), its orientation, and its resolution when the container gives none,
    /// unless one was already adopted or it is malformed. The orientation of a malformed payload is still adopted when its IFD0
    /// is readable.
    /// </summary>
    /// <param name="data">The payload.</param>
    /// <param name="adoptOrientation"><see langword="false"/> for a format whose container, not the EXIF tag, gives the orientation.</param>
    /// <param name="alreadyCharged"><see langword="true"/> when the caller charged the bytes of the payload before reading them.</param>
    /// <returns><see langword="true"/> if the payload was adopted.</returns>
    public bool TryAdoptExif(ReadOnlySpan<byte> data, bool adoptOrientation = true, bool alreadyCharged = false)
    {
        if (Metadata.ExifProfile is not null)
            return false;

        if (!MetadataValidation.TryValidateExif(data, out _))
        {
            // The block is not kept, but a damaged thumbnail, Exif or GPS directory must not turn the image: the orientation is
            // in IFD0, which browsers and other readers read on its own
            if (adoptOrientation && ExifTiff.ReadOrientation(data) is { } orientation)
            {
                Metadata.Orientation = orientation;
            }

            return false;
        }

        if (!alreadyCharged)
            Charge(data.Length);

        Metadata.ExifProfile = new ExifProfile(new MetadataBlob(data));
        if (adoptOrientation)
            Metadata.Orientation = ExifTiff.ReadOrientation(data) ?? ExifOrientation.TopLeft;

        // The container has the last word: it gives a resolution, or the shape of pixels without a physical size
        if (Metadata.Resolution is null && Metadata.PixelAspectRatio is null or { IsSquare: true })
        {
            Metadata.SetResolution(ExifTiff.ReadResolution(data), isFromExif: true);
        }

        return true;
    }

    /// <summary>Adopts an XMP packet, unless one was already adopted or it is not valid UTF-8.</summary>
    /// <returns><see langword="true"/> if the packet was adopted.</returns>
    /// <param name="data">The packet.</param>
    /// <param name="alreadyCharged"><see langword="true"/> when the bytes were already charged (decompressed).</param>
    public bool TryAdoptXmp(ReadOnlySpan<byte> data, bool alreadyCharged = false)
    {
        if (Metadata.XmpProfile is not null || !MetadataValidation.TryValidateXmpPacket(data, out _))
            return false;

        if (!alreadyCharged)
        {
            Charge(data.Length);
        }

        Metadata.XmpProfile = new XmpProfile(new MetadataBlob(data));
        return true;
    }

    /// <summary>
    /// Adopts an uncompressed ICC profile whose bytes were already charged (decompressed or reassembled), unless one was
    /// already adopted, it is malformed, or its color space cannot label the encoded samples (a grayscale profile for color
    /// samples, or the reverse: such a file violates its format specification).
    /// </summary>
    /// <param name="data">The profile bytes; ownership is transferred.</param>
    /// <param name="grayscaleSamples">Whether the encoded samples are grayscale.</param>
    /// <returns><see langword="true"/> if the profile was adopted.</returns>
    public bool TryAdoptIccProfile(byte[] data, bool grayscaleSamples)
        => TryAdoptIccProfile(data, grayscaleSamples ? IccProfileColorSpace.Gray : IccProfileColorSpace.Rgb);

    /// <summary>
    /// Adopts an uncompressed ICC profile whose bytes were already charged, unless one was already adopted, it is
    /// malformed, or it does not declare the color space of the encoded samples.
    /// </summary>
    /// <param name="data">The profile bytes; ownership is transferred.</param>
    /// <param name="expected">The color space of the encoded samples.</param>
    /// <returns><see langword="true"/> if the profile was adopted.</returns>
    public bool TryAdoptIccProfile(byte[] data, IccProfileColorSpace expected)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (Metadata.IccProfile is not null || !MetadataValidation.TryValidateIccProfile(data, out _))
            return false;

        var profile = new IccProfile(MetadataBlob.FromOwnedArray(data));
        if (profile.ColorSpace != expected)
            return false;

        Metadata.IccProfile = profile;
        return true;
    }

    /// <summary>Sets the resolution that the container gives, unless it already gave one. It replaces the one of the EXIF data.</summary>
    public void TrySetResolution(ImageResolution? resolution)
    {
        if (resolution is not null && (Metadata.Resolution is null || Metadata.IsResolutionFromExif))
        {
            Metadata.Resolution = resolution;
        }
    }

    /// <summary>
    /// Sets the pixel aspect ratio that the container gives instead of a resolution, unless one was already set. The resolution
    /// of the EXIF data does not apply to pixels that are not square.
    /// </summary>
    public void TrySetPixelAspectRatio(PixelAspectRatio? ratio)
    {
        Metadata.PixelAspectRatio ??= ratio;
        if (Metadata.IsResolutionFromExif && Metadata.PixelAspectRatio is { IsSquare: false })
        {
            Metadata.Resolution = null;
        }
    }

    /// <summary>Adds a text entry, in file order. The caller charges its bytes first; this method charges <see cref="EntryOverheadBytes"/>.</summary>
    /// <exception cref="ImageResourceLimitException">The metadata limit is exceeded.</exception>
    public void AddText(string keyword, string value, string? languageTag = null, string? translatedKeyword = null)
    {
        Charge(EntryOverheadBytes);
        Metadata.TextEntries.Add(new ImageTextEntry(keyword, value, languageTag, translatedKeyword));
    }

    /// <summary>Adds an unknown PNG chunk, in file order, charging its bytes and <see cref="EntryOverheadBytes"/>.</summary>
    /// <param name="name">The chunk type.</param>
    /// <param name="data">The chunk data.</param>
    /// <param name="position">The position of the chunk relative to the critical chunks.</param>
    /// <exception cref="ImageResourceLimitException">The metadata limit is exceeded.</exception>
    public void AddPngChunk(string name, ReadOnlySpan<byte> data, PngChunkPosition position)
    {
        Charge(data.Length + (long)EntryOverheadBytes);
        Metadata.PngChunks.Add(new PngChunk(name, new MetadataBlob(data), position));
    }
}
