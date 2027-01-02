namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The color format of the coded components of an image plane (INTERNAL_CLR_FMT).</summary>
internal enum JpegXrInternalColorFormat
{
    Gray = 0,
    Yuv420 = 1,
    Yuv422 = 2,
    Yuv444 = 3,
    Yuvk = 4,
    Components = 6,
}
