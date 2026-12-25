using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering.Functions;

namespace Meziantou.Framework.Pdf.Rendering.Colors;

internal sealed class LabSpace : RenderColorSpace
{
    private readonly double[] _whitePoint;
    private readonly CieConversion _conversion;
    private readonly double[] _range;

    public LabSpace(PdfDictionary? dictionary)
    {
        _whitePoint = CieConversion.ReadWhitePoint(dictionary);
        _conversion = new CieConversion(_whitePoint);
        _range = ReadRange(dictionary);
    }

    public override int ComponentCount => 3;

    public override double[] GetDefaultDecode(int bitsPerComponent) => [0, 100, _range[0], _range[1], _range[2], _range[3]];

    public override RgbColor ToRgb(ReadOnlySpan<double> components)
    {
        var l = Math.Clamp(components.Length > 0 ? components[0] : 0, 0, 100);
        var a = Math.Clamp(components.Length > 1 ? components[1] : 0, _range[0], _range[1]);
        var b = Math.Clamp(components.Length > 2 ? components[2] : 0, _range[2], _range[3]);
        var m = (l + 16) / 116;
        var lx = m + (a / 500);
        var nz = m - (b / 200);
        return _conversion.FromXyz(_whitePoint[0] * G(lx), _whitePoint[1] * G(m), _whitePoint[2] * G(nz));
    }

    /// <summary>Reads the ranges of the a* and b* components: a pair that is reversed or not finite is the default one.</summary>
    private static double[] ReadRange(PdfDictionary? dictionary)
    {
        if (RenderFunction.ReadNumbers(dictionary?.Get<PdfArray>(PdfName.Create("Range"))) is not { Length: 4 } range)
            return [-100, 100, -100, 100];

        for (var i = 0; i < range.Length; i += 2)
        {
            if (!double.IsFinite(range[i]) || !double.IsFinite(range[i + 1]) || range[i] > range[i + 1])
            {
                (range[i], range[i + 1]) = (-100, 100);
            }
        }

        return range;
    }

    private static double G(double x) => x >= 6.0 / 29 ? x * x * x : 108.0 / 841 * (x - (4.0 / 29));
}
