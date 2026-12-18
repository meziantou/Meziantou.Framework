using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.Internals;

/// <summary>The color space of the decoded YUV frames.</summary>
internal static class VideoColorSpaces
{
    /// <summary>
    /// Returns the color space of a frame: the values of the configuration, else the matrix and the range that the decoder
    /// gives, else the convention of the decoders for the streams that do not tell (BT.601 for the standard definition,
    /// BT.709 above, limited range).
    /// </summary>
    public static VideoColorSpaceInit Create(VideoColorSpaceInit? configured, VideoMatrixCoefficients? matrix, bool? fullRange, int height)
    {
        var resolvedMatrix = configured?.Matrix ?? matrix ?? (height < 720 ? VideoMatrixCoefficients.Smpte170m : VideoMatrixCoefficients.Bt709);
        var isStandardDefinition = resolvedMatrix is VideoMatrixCoefficients.Smpte170m or VideoMatrixCoefficients.Bt470bg;
        return new VideoColorSpaceInit
        {
            Primaries = configured?.Primaries ?? (isStandardDefinition ? VideoColorPrimaries.Smpte170m : VideoColorPrimaries.Bt709),
            Transfer = configured?.Transfer ?? (isStandardDefinition ? VideoTransferCharacteristics.Smpte170m : VideoTransferCharacteristics.Bt709),
            Matrix = resolvedMatrix,
            FullRange = configured?.FullRange ?? fullRange ?? false,
        };
    }
}
