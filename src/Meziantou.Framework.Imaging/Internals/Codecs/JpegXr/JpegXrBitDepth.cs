namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The type of the samples that a codestream gives (OUTPUT_BITDEPTH).</summary>
internal enum JpegXrBitDepth
{
    /// <summary>One bit, where 1 is white.</summary>
    White1 = 0,
    UInt8 = 1,
    UInt16 = 2,

    /// <summary>A 16-bit fixed-point number with 13 fractional bits.</summary>
    Fixed16 = 3,
    Half = 4,

    /// <summary>A 32-bit fixed-point number with 24 fractional bits.</summary>
    Fixed32 = 6,
    Float = 7,
    Rgb555 = 8,
    Rgb101010 = 9,
    Rgb565 = 10,

    /// <summary>One bit, where 1 is black.</summary>
    Black1 = 15,
}
