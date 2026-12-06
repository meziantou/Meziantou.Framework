namespace Meziantou.Framework.Imaging.Internals;

// The ASTC decoder of Meziantou.Framework.Imaging, linked in the software WebGPU backend: an illegal block decodes to the
// error color (see SoftwareTexels.DecodeAstc)
internal static partial class AstcBlockDecoder
{
    private static partial Exception Illegal(string reason) => new InvalidDataException("The ASTC block is illegal: " + reason + ".");
}
