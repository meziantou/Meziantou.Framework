namespace Meziantou.Framework.Imaging.Formats;

/// <summary>
/// Selects the levels of the transform of a JPEG XR image whose blocks overlap. The overlap hides the edges of the blocks of a
/// strongly compressed image, and makes encoding and decoding slower.
/// </summary>
public enum JpegXrOverlap
{
    /// <summary>Chooses automatically: <see cref="None"/> for a lossless image, <see cref="OneLevel"/> for a lossy one. This is the default.</summary>
    Auto = 0,

    /// <summary>The blocks do not overlap.</summary>
    None = 1,

    /// <summary>The blocks of 4x4 samples overlap.</summary>
    OneLevel = 2,

    /// <summary>The blocks of 4x4 samples overlap, and so do the macroblocks of 16x16 samples.</summary>
    TwoLevels = 3,
}
