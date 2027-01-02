namespace Meziantou.Framework.Imaging;

/// <summary>Identifies an encoded image file format.</summary>
/// <remarks>
/// Formats are detected from content, never from file names. Animated PNG (APNG) is reported as <see cref="Png"/>:
/// it is a PNG variant, not a competing signature. New formats are added as new members; the formats of the codecs an
/// application registers (<see cref="ImageConfiguration.Codecs"/>) are all <see cref="Custom"/>.
/// </remarks>
public enum ImageFormat
{
    /// <summary>The format is unknown or not recognized.</summary>
    Unknown = 0,

    /// <summary>Portable Network Graphics, including animated PNG (APNG).</summary>
    /// <remarks>
    /// Apple's CgBI variant (the iOS-optimized PNG files of application bundles: premultiplied BGRA samples in a raw
    /// deflate datastream) is decoded too, and never written. Its colors are un-premultiplied to <c>round(c * 255 / a)</c>,
    /// as Apple ImageIO decodes them: this is lossy for low alpha values (a color with an alpha of 1 can only be 0 or 255).
    /// </remarks>
    Png = 1,

    /// <summary>Graphics Interchange Format (GIF87a and GIF89a).</summary>
    Gif = 2,

    /// <summary>JPEG (JFIF/EXIF) sequential and progressive images, Huffman coded or arithmetic coded.</summary>
    Jpeg = 3,

    /// <summary>WebP (RIFF container): lossy VP8 and lossless VP8L still images and animations.</summary>
    WebP = 4,

    /// <summary>Quite OK Image format: lossless 8-bit RGB and RGBA still images.</summary>
    Qoi = 5,

    /// <summary>Windows BMP (device-independent bitmap), uncompressed subset.</summary>
    Bmp = 6,

    /// <summary>Truevision TGA (TARGA), true-color, grayscale and color-mapped still images.</summary>
    Tga = 7,

    /// <summary>Netpbm portable anymap family: PBM, PGM, PPM (<c>P1</c> to <c>P6</c>) and PAM (<c>P7</c>).</summary>
    Pnm = 8,

    /// <summary>
    /// Tagged Image File Format, including BigTIFF. A TIFF file is a document of one or more pages; use
    /// <see cref="ImageCollection"/> to reach pages other than the first one.
    /// </summary>
    Tiff = 9,

    /// <summary>
    /// Windows icon container. An icon file holds alternative representations of one drawing; use
    /// <see cref="ImageCollection"/> to reach representations other than the default one.
    /// </summary>
    Ico = 10,

    /// <summary>Windows cursor container: an icon directory whose entries also carry a hotspot.</summary>
    Cur = 11,

    /// <summary>
    /// Windows animated cursor (RIFF <c>ACON</c> container): an animation whose frames are icon or cursor images, each
    /// with its own hotspot (<see cref="Metadata.FrameMetadata.Hotspot"/>).
    /// </summary>
    Ani = 12,

    /// <summary>
    /// AV1 Image File Format: still images and image sequences coded with AV1 in an ISO base media (HEIF) container.
    /// </summary>
    Avif = 13,

    /// <summary>
    /// JPEG XL (ISO/IEC 18181): a bare codestream or its container, still images and animations, lossy (VarDCT) and
    /// lossless (Modular) coding. Encoding is lossless.
    /// </summary>
    JpegXl = 14,

    /// <summary>
    /// High Efficiency Image File Format images coded with HEVC (H.265): still images and image sequences in an ISO base
    /// media (HEIF) container.
    /// </summary>
    Heic = 15,

    /// <summary>
    /// JPEG 2000 (ISO/IEC 15444-1): a codestream or a JP2 file, coded with the reversible or the irreversible wavelet
    /// transformation. Codestreams that use the high-throughput block coder (ISO/IEC 15444-15, HTJ2K) are read.
    /// </summary>
    Jpeg2000 = 16,

    /// <summary>
    /// OpenEXR: high dynamic range scene-linear images of 16-bit (half) or 32-bit floating-point samples, stored as scan
    /// lines or tiles with lossless or lossy compression.
    /// </summary>
    OpenExr = 17,

    /// <summary>
    /// Radiance HDR (RGBE): high dynamic range linear-light images whose pixels share an exponent between their three
    /// colors, stored flat or run-length encoded (<c>.hdr</c>, <c>.pic</c>).
    /// </summary>
    Radiance = 18,

    /// <summary>
    /// Adobe Photoshop documents (<c>.psd</c>) and large documents (PSB, <c>.psb</c>): the composite image Photoshop stores
    /// next to the layers is read (the layers are not rendered). Only read: no encoder writes this format.
    /// </summary>
    Psd = 19,

    /// <summary>
    /// Adobe Digital Negative (DNG): the raw samples of a camera sensor (a color filter array or linear raw data) in a TIFF
    /// profile, rendered to scene-referred linear light. DNG is read, never written.
    /// </summary>
    Dng = 20,

    /// <summary>
    /// DDS (DirectDraw Surface): textures of Direct3D, block-compressed (BC1 to BC7) or uncompressed, with mipmaps, cube
    /// maps, arrays and volume textures (<c>.dds</c>). Read only; <see cref="ImageCollection"/> reaches every surface.
    /// </summary>
    Dds = 21,

    /// <summary>
    /// DPX (SMPTE ST 268, Digital Moving-Picture Exchange): film scans and video frames of 1 to 16-bit integer or 32 and
    /// 64-bit floating-point components, RGB, luma or Cb, Y, Cr, in either byte order (<c>.dpx</c>).
    /// </summary>
    Dpx = 22,

    /// <summary>
    /// Kodak Cineon: film scans, usually 10-bit printing densities, the predecessor of DPX (<c>.cin</c>). Only decoding is
    /// supported.
    /// </summary>
    Cineon = 23,

    /// <summary>
    /// KTX 2.0 (Khronos Texture): GPU textures with mip levels, array layers, cube faces and depth slices, uncompressed or
    /// block-compressed (BC1 to BC7, ETC2, EAC, ASTC, Basis Universal ETC1S and UASTC), optionally supercompressed
    /// (<c>.ktx2</c>). Read only.
    /// </summary>
    Ktx2 = 24,

    /// <summary>
    /// JPEG XR (ITU-T T.832 | ISO/IEC 29199-2), and its former names HD Photo and Windows Media Photo (<c>.jxr</c>,
    /// <c>.wdp</c>, <c>.hdp</c>). Read only.
    /// </summary>
    JpegXr = 25,

    /// <summary>
    /// A format read or written by a <see cref="CustomImageCodec"/> of <see cref="ImageConfiguration.Codecs"/>, not by the
    /// library itself. <see cref="ImageInfo.FormatInfo"/> and <see cref="Formats.CustomImageEncoder.FormatInfo"/> tell which one.
    /// </summary>
    Custom = 1000,
}
