namespace Meziantou.Framework.Imaging.Metadata;

/// <summary>An immutable XMP packet, stored as UTF-8 bytes without container-specific prefixes.</summary>
/// <remarks>
/// The packet of an image is preserved as-is, including after geometry changes. The properties that describe the file are
/// reconciled when the image is saved: existing <c>tiff:Orientation</c> properties get <see cref="ImageMetadata.Orientation"/>,
/// and existing dimensions (<c>tiff:ImageWidth</c>, <c>tiff:ImageLength</c>, <c>exif:PixelXDimension</c>,
/// <c>exif:PixelYDimension</c>) the size of the image. The <c>Container:Directory</c> and <c>hdrgm</c> properties of an Ultra HDR
/// photo are removed when they list a gain map, which is not in the saved image unless
/// <see cref="Formats.JpegEncoder.GainMap"/> writes one, with its own properties. The rest of the packet is written byte for byte, and so is a
/// packet that is not well-formed XML.
/// </remarks>
public sealed class XmpProfile
{
    /// <summary>Initializes a new instance of the <see cref="XmpProfile"/> class.</summary>
    /// <param name="data">The UTF-8 XMP packet. It is validated when serialized.</param>
    /// <exception cref="ArgumentNullException"><paramref name="data"/> is <see langword="null"/>.</exception>
    public XmpProfile(MetadataBlob data)
    {
        ArgumentNullException.ThrowIfNull(data);
        Data = data;
    }

    /// <summary>Gets the raw XMP packet.</summary>
    public MetadataBlob Data { get; }
}
