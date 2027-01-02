using System.Runtime.InteropServices;
using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Xps;

/// <summary>An sRGB color with its opacity: each component is from 0 to 1.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct XpsColor(double Alpha, double Red, double Green, double Blue)
{
    public static XpsColor FromLinear(double alpha, double red, double green, double blue) => new XpsColor(alpha, Encode(red), Encode(green), Encode(blue)).Clamp();

    public XpsColor Clamp() => new(Math.Clamp(Alpha, 0, 1), Math.Clamp(Red, 0, 1), Math.Clamp(Green, 0, 1), Math.Clamp(Blue, 0, 1));

    public PdfColor ToPdfColor() => PdfColor.FromRgb(Red, Green, Blue);

    /// <summary>Gets the color between two colors, mixed in sRGB, or in linear light (<c>ScRgbLinearInterpolation</c>).</summary>
    public static XpsColor Interpolate(XpsColor start, XpsColor end, double position, bool linearLight)
    {
        var alpha = double.Lerp(start.Alpha, end.Alpha, position);
        return linearLight
            ? FromLinear(alpha, double.Lerp(Decode(start.Red), Decode(end.Red), position), double.Lerp(Decode(start.Green), Decode(end.Green), position), double.Lerp(Decode(start.Blue), Decode(end.Blue), position))
            : new XpsColor(alpha, double.Lerp(start.Red, end.Red, position), double.Lerp(start.Green, end.Green, position), double.Lerp(start.Blue, end.Blue, position));
    }

    // IEC 61966-2-1
    private static double Encode(double value) => value <= 0.0031308 ? value * 12.92 : (1.055 * Math.Pow(value, 1 / 2.4)) - 0.055;

    private static double Decode(double value) => value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
}
