using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Rendering.Functions;

namespace Meziantou.Framework.Pdf.Rendering.Colors;

/// <summary>The CIE-based RGB color space (8.6.5.3): the components, raised to their gamma, are mixed by the matrix into XYZ.</summary>
internal sealed class CalRgbSpace : RenderColorSpace
{
    private readonly CieConversion _conversion;
    private readonly double[] _gamma;
    private readonly double[] _matrix;

    // The components n / 255 raised to the gamma of each component
    private readonly double[] _powers = new double[3 * 256];

    public CalRgbSpace(PdfDictionary? dictionary)
    {
        _conversion = new CieConversion(CieConversion.ReadWhitePoint(dictionary));
        _gamma = RenderFunction.ReadNumbers(dictionary?.Get<PdfArray>(PdfName.Create("Gamma"))) is { Length: 3 } gamma ? gamma : [1, 1, 1];
        _matrix = RenderFunction.ReadNumbers(dictionary?.Get<PdfArray>(PdfNames.Matrix)) is { Length: 9 } matrix ? matrix : [1, 0, 0, 0, 1, 0, 0, 0, 1];
        for (var i = 0; i < _powers.Length; i++)
        {
            _powers[i] = Math.Pow((i % 256) / 255.0, _gamma[i / 256]);
        }
    }

    public override int ComponentCount => 3;

    public override RgbColor ToRgb(ReadOnlySpan<double> components)
    {
        var a = Linearize(components, 0);
        var b = Linearize(components, 1);
        var c = Linearize(components, 2);
        var x = (_matrix[0] * a) + (_matrix[3] * b) + (_matrix[6] * c);
        var y = (_matrix[1] * a) + (_matrix[4] * b) + (_matrix[7] * c);
        var z = (_matrix[2] * a) + (_matrix[5] * b) + (_matrix[8] * c);
        return _conversion.FromXyz(x, y, z);
    }

    private double Linearize(ReadOnlySpan<double> components, int index)
    {
        var value = Math.Clamp(components.Length > index ? components[index] : 0, 0, 1);

        // The samples of an image of 8 bits per component are the numbers of the table: the power is already computed
        var sample = (int)((value * 255) + 0.5);
        return sample / 255.0 == value ? _powers[(256 * index) + sample] : Math.Pow(value, _gamma[index]);
    }
}
