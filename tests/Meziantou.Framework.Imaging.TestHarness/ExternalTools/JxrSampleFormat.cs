namespace Meziantou.Framework.Imaging.TestHarness.ExternalTools;

/// <summary>A format of samples of <see cref="JxrTool"/>; the values are those of the <c>-c</c> option of the tools.</summary>
public enum JxrSampleFormat
{
    Gray8 = 2,
    Gray16 = 3,
    GrayFixed16 = 4,
    GrayHalf = 5,
    GrayFloat = 8,
    Rgb24 = 9,
    Rgb48 = 10,
    RgbFixed16 = 11,
    RgbHalf = 12,
    Bgra32 = 22,
    Rgba64 = 23,
    RgbaHalf = 25,
    RgbaFloat = 28,
}
