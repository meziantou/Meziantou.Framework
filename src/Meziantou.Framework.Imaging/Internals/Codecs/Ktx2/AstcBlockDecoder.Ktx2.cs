namespace Meziantou.Framework.Imaging.Internals;

// The parts of the ASTC decoder that depend on KTX 2.0 (the rest of the decoder does not depend on KTX 2.0)
internal static partial class AstcBlockDecoder
{
    /// <summary>
    /// Gets the operation mode and the decode mode of a format: sRGB, linear LDR (UNORM, decode_float16 unless
    /// <c>KTXastcDecodeMode</c> is <c>unorm8</c>) or HDR (SFLOAT).
    /// </summary>
    public static AstcProfile GetProfile(Ktx2VkFormat format, Ktx2OutputPrecision precision)
    {
        if (format.IsSrgb)
            return AstcProfile.Srgb;

        if (format.NumericType == Ktx2NumericType.Sfloat)
            return AstcProfile.Hdr;

        return precision == Ktx2OutputPrecision.Byte ? AstcProfile.LinearUnorm8 : AstcProfile.Linear;
    }

    private static partial Exception Illegal(string reason) => Ktx2Format.Invalid("an ASTC block is illegal: " + reason + " (section 23.23 of the Khronos Data Format Specification).");
}
