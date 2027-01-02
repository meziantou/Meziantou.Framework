namespace Meziantou.Framework.Imaging.Formats;

/// <summary>Selects the chroma subsampling of lossy color JPEG XR output.</summary>
/// <remarks>
/// Subsampling blurs the color edges and makes the image faster to decode. It does not make a photograph smaller for the
/// same visual quality: lower <see cref="JpegXrEncoder.Quality"/> instead.
/// </remarks>
public enum JpegXrChromaSubsampling
{
    /// <summary>4:4:4, no chroma subsampling. This is the default.</summary>
    Ratio444 = 0,

    /// <summary>4:2:2, chroma halved horizontally.</summary>
    Ratio422 = 1,

    /// <summary>4:2:0, chroma halved horizontally and vertically.</summary>
    Ratio420 = 2,
}
