namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The color format of the samples that a codestream gives (OUTPUT_CLR_FMT).</summary>
internal enum JpegXrOutputColorFormat
{
    Gray = 0,
    Yuv420 = 1,
    Yuv422 = 2,
    Yuv444 = 3,
    Cmyk = 4,
    CmykDirect = 5,
    Components = 6,
    Rgb = 7,
    Rgbe = 8,
}
