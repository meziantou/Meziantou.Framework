namespace Meziantou.Framework.Imaging.Formats;

/// <summary>The sample layout written by <see cref="PngEncoder"/>.</summary>
public enum PngPixelLayout
{
    /// <summary>
    /// The color type and the bit depth follow the pixel format, losslessly: grayscale for
    /// <see cref="PixelFormat.Gray8"/>/<see cref="PixelFormat.Gray16"/>, grayscale with alpha for
    /// <see cref="PixelFormat.La16"/>/<see cref="PixelFormat.La32"/>/<see cref="PixelFormat.A8"/>, RGB for
    /// <see cref="PixelFormat.Rgb24"/>/<see cref="PixelFormat.Rgb48"/> and RGBA for the other pixel formats with alpha, with
    /// 16-bit samples for the 16-bit pixel formats. This is the default: the
    /// mapping never depends on the pixels, and a palette is never written. At the
    /// <see cref="PngEncoder.Effort"/> 9, the layout is the one that gives the smallest file instead, a palette included.
    /// </summary>
    Auto = 0,

    /// <summary>
    /// Indexed color (color type 3): indexes into a palette (<c>PLTE</c>) of at most 256 colors, each with its own alpha
    /// (<c>tRNS</c>, written only when an entry is not opaque). The pixels are stored exactly: the palette holds every
    /// distinct combination of color and alpha, the color of fully transparent pixels included, in a deterministic order,
    /// and the indexes use the smallest bit depth that holds it (1, 2, 4 or 8 bits). The encoder never reduces colors: an
    /// image with more than 256 distinct colors is rejected with an <see cref="UnsupportedImageFeatureException"/> before
    /// anything of it is written, and so is a pixel of a 16-bit pixel format whose samples 8 bits cannot represent
    /// exactly (a palette stores 8-bit samples).
    /// <para>
    /// A file has a single palette, written before the first image: it holds the colors of every image that is known at
    /// that point. The eager save methods know every frame and the poster of an animation; a sequential
    /// <see cref="ImageWriter{TPixel}"/> only knows the first image it is given, so every later frame must use the colors
    /// of that image, and a frame that does not is rejected before anything of it is written.
    /// </para>
    /// <para>
    /// An indexed file is read back as <see cref="PixelFormat.Rgba32"/>, whatever the pixel format it was written from. An
    /// ICC profile must be an RGB profile, also for a grayscale pixel format.
    /// </para>
    /// <para>
    /// At the <see cref="PngEncoder.Effort"/> 9, the palette holds the same colors (plus a transparent entry for an
    /// animation), and the indexes are 8-bit when they compress smaller than at the smallest bit depth, and always in an
    /// animation.
    /// </para>
    /// </summary>
    Indexed = 1,

    /// <summary>
    /// The narrowest exact layout that the pixels of a still image allow, found by reading them once: encoding costs about one
    /// more pass over the pixels. The filters follow <see cref="PngEncoder.Filter"/>.
    /// <list type="bullet">
    /// <item><description>
    /// The candidates are grayscale when every pixel is gray (1, 2, 4, 8 or 16 bits), no alpha when every pixel is opaque,
    /// 8-bit samples when the 16-bit ones are 8-bit values, and a palette of 1, 2, 4 or 8 bits (with <c>tRNS</c> for its
    /// translucent entries) when the image has at most 256 colors and they are 8-bit colors. The one with the smallest
    /// unfiltered data (its <c>PLTE</c> and <c>tRNS</c> chunks included) is written; on a tie, the layout without a palette.
    /// </description></item>
    /// <item><description>
    /// The analysis stops as soon as nothing more can change the choice: once there are more than 256 colors, a pixel is
    /// not gray, a pixel is translucent (or the pixel format has no alpha) and a 16-bit sample is not an 8-bit value (or
    /// the samples are 8-bit). An opaque image of a pixel format with alpha is read to its last pixel.
    /// </description></item>
    /// <item><description>
    /// An ICC profile keeps its color space: a grayscale layout is a candidate only when the profile describes gray, and
    /// the RGB and palette layouts only when it describes RGB.
    /// </description></item>
    /// <item><description>
    /// An animated PNG is written as with <see cref="Auto"/>: the layout of a sequential writer would have to hold the
    /// frames that come after the header.
    /// </description></item>
    /// </list>
    /// <para>
    /// The pixel values are stored exactly, but the file may be read back with another pixel format than the one it was
    /// written from: for example <see cref="PixelFormat.Rgb24"/> for an opaque <see cref="PixelFormat.Rgba32"/> image,
    /// <see cref="PixelFormat.Gray8"/> for a gray one, or <see cref="PixelFormat.Rgba32"/> for a palette. The smallest
    /// unfiltered data is usually, not always, the smallest file: the <see cref="PngEncoder.Effort"/> 9 compresses the
    /// candidates to find it, and gives the same output as with <see cref="Auto"/>.
    /// </para>
    /// </summary>
    Narrowest = 2,
}
