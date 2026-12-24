namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The working samples of a texture: 8-bit, 16-bit, half-precision or single-precision floating-point RGBA.</summary>
internal enum TexturePrecision
{
    Byte,
    UInt16,

    /// <summary>The halves of a frame, for the targets of <see cref="Float"/> samples.</summary>
    Half,
    Float,
}
