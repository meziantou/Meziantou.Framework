namespace Meziantou.Framework.Imaging.Formats;

/// <summary>How a JPEG XR image is compressed.</summary>
public enum JpegXrCompression
{
    /// <summary>
    /// No quantization: the decoded samples are the samples of the image, for 8-bit and 16-bit integers and for
    /// half-precision numbers, the color of fully transparent pixels included. A negative zero becomes zero.
    /// </summary>
    Lossless = 0,

    /// <summary>
    /// A quantization that <see cref="JpegXrEncoder.Quality"/> sets. The opacity channel is not quantized.
    /// </summary>
    Lossy = 1,
}
