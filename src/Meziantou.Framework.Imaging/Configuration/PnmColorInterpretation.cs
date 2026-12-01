namespace Meziantou.Framework.Imaging;

/// <summary>
/// What the gray and color samples of a Netpbm file (PGM, PPM and PAM) measure. The file does not say it: the formats
/// define BT.709 samples, and their specifications name the sRGB and linear-light variants as common.
/// </summary>
/// <remarks>
/// The interpretation is a label: no pixel is converted. The alpha samples are linear whatever the interpretation, and the
/// samples of a bitmap (PBM, PAM <c>BLACKANDWHITE</c> tuples) are black or white, which every interpretation agrees on.
/// </remarks>
public enum PnmColorInterpretation
{
    /// <summary>
    /// sRGB samples, the variant ImageMagick and Apple ImageIO read. This is the default: the image has no color description,
    /// as any other untagged image.
    /// </summary>
    Srgb = 0,

    /// <summary>
    /// Samples with the BT.709 primaries and transfer function, as the PGM and PPM specifications define them. The image is
    /// labeled with the CICP color description (1, 1, 0, full range).
    /// </summary>
    Bt709 = 1,

    /// <summary>Linear-light samples with the BT.709 primaries. The image is labeled with <see cref="Metadata.ColorTransferFunction.Linear"/>.</summary>
    Linear = 2,
}
