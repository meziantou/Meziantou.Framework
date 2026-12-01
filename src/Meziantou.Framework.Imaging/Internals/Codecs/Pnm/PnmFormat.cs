using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The constants of the Netpbm portable anymap family (PBM, PGM, PPM and PAM) shared by the decoder and the encoder.
/// </summary>
internal static class PnmFormat
{
    /// <summary>The largest <c>MAXVAL</c> the formats allow.</summary>
    public const int MaxSampleValue = 65535;

    /// <summary>
    /// The largest number of header bytes (magic, tokens, comments and, for PAM, lines up to <c>ENDHDR</c>) read before the
    /// raster. A longer header is rejected, so adversarial whitespace and comments cannot make the header walk unbounded.
    /// </summary>
    public const int MaxHeaderLength = 64 * 1024;

    /// <summary>The largest number of bytes of one PAM header line.</summary>
    public const int MaxHeaderLineLength = 1024;

    /// <summary>The number of header tokens parsed between two cancellation checks.</summary>
    public const int PlainCancellationInterval = 64 * 1024;

    /// <summary>Determines whether a byte is Netpbm white space (space, tab, line feed, carriage return, vertical tab or form feed).</summary>
    public static bool IsWhiteSpace(byte value) => value is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r' or 0x0B or 0x0C;

    /// <summary>Labels decoded samples with what the configuration says they measure; the samples of a bitmap are black or white whatever it is.</summary>
    public static void SetColorDescription(ImageMetadata metadata, PnmTupleType tupleType, PnmColorInterpretation interpretation)
    {
        if (tupleType is PnmTupleType.BlackAndWhite or PnmTupleType.BlackAndWhiteAlpha)
            return;

        switch (interpretation)
        {
            case PnmColorInterpretation.Bt709:
                metadata.Cicp = new CicpColorDescription(colorPrimaries: 1, transferCharacteristics: 1, matrixCoefficients: 0, fullRange: true);
                break;

            case PnmColorInterpretation.Linear:
                metadata.TransferFunction = ColorTransferFunction.Linear;
                break;
        }
    }

    /// <summary>
    /// Determines whether the description of an image is an interpretation other than sRGB: the BT.709 primaries with the
    /// BT.709 transfer function (Rec. ITU-T H.273 table 3: 1, and 6, 14 and 15, functionally the same) or linear light (8).
    /// </summary>
    public static bool IsDescribedAs(ImageMetadata metadata, PnmColorInterpretation interpretation)
    {
        var isLinear = metadata.TransferFunction == ColorTransferFunction.Linear;
        return interpretation == PnmColorInterpretation.Bt709
            ? !isLinear && metadata.Cicp is { ColorPrimaries: 1, TransferCharacteristics: 1 or 6 or 14 or 15 }
            : metadata.Cicp is { } cicp ? cicp is { ColorPrimaries: 1, TransferCharacteristics: 8 } : isLinear;
    }

    /// <summary>Creates the exception reported for malformed PNM data.</summary>
    public static InvalidImageContentException Invalid(string message) => new(message, ImageFormat.Pnm);

    /// <summary>Creates the exception reported for a recognized but unsupported PNM variant.</summary>
    public static UnsupportedImageFeatureException Unsupported(string message, string feature) => new(message, ImageFormat.Pnm, feature);
}
