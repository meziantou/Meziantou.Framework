using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.PdfRendering;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Fuzz;

public static partial class WebPlatformFuzzTargets
{
    private const int PdfGradientSamples = 32;
    private const int PdfGradientStopLength = 5;

    /// <summary>
    /// Checks the functions that the shapes of a PDF document painted with the same gradient share: the first byte of the input is
    /// the repetition of the gradient and its interpolation, the next ones the offset and the color of each stop. The arrays with
    /// the same stops have the same functions, and a repeated function has the colors of the function in each period.
    /// </summary>
    [FuzzTarget("webplatform-pdf-gradients", MaxLength = 1 + (8 * PdfGradientStopLength))]
    [FuzzSeedSource(nameof(GetPdfGradientsSeeds))]
    public static void PdfGradients(ReadOnlySpan<byte> input)
    {
        if (input.Length < 1 + PdfGradientStopLength)
            return;

        var count = (input[0] & 3) + 1;
        var startsReflected = (input[0] & 4) != 0;
        var alternates = (input[0] & 8) != 0;
        var stops = new GradientStop[(input.Length - 1) / PdfGradientStopLength];
        for (var i = 0; i < stops.Length; i++)
        {
            var data = input.Slice(1 + (i * PdfGradientStopLength), PdfGradientStopLength);
            stops[i] = new GradientStop(data[0] / 255d, new DisplayColor(data[1] / 255f, data[2] / 255f, data[3] / 255f, data[4] / 255f));
        }

        var gradient = new LinearGradientShader(PhysicalOffset.Zero, new PhysicalOffset(1, 0), stops, SpreadMode.Pad) { InterpolatesPremultiplied = (input[0] & 16) != 0 };
        var cache = new GradientFunctionCache();
        var functions = cache.Get(gradient);
        FuzzAssert.True(ReferenceEquals(functions, cache.Get(gradient)), "The functions of an array of stops are created twice");
        FuzzAssert.True(ReferenceEquals(functions, cache.Get(gradient with { Stops = [.. stops] })), "The functions of the same stops are created twice");
        FuzzAssert.False(ReferenceEquals(functions, cache.Get(gradient with { InterpolatesPremultiplied = !gradient.InterpolatesPremultiplied })), "The functions do not depend on the interpolation");
        FuzzAssert.False(ReferenceEquals(functions, cache.Get(gradient with { Stops = [.. stops, new GradientStop(1, new DisplayColor(2, 2, 2, 2))] })), "The functions do not depend on the stops");

        var repeated = functions.Repeat(count, startsReflected, alternates);
        FuzzAssert.True(ReferenceEquals(repeated, functions.Repeat(count, startsReflected, alternates)), "The repeated functions are created twice");
        FuzzAssert.Equal(functions.Alpha, repeated.Alpha, "The opacity of the repeated functions is not the one of the functions");
        FuzzAssert.Equal(functions.Alphas is null, repeated.Alphas is null, "The repeated functions do not have the alphas of the functions");

        Check(PdfDeviceColorSpace.Rgb, functions.Colors, repeated.Colors);
        if (functions.Alphas is not null)
        {
            Check(PdfDeviceColorSpace.Gray, functions.Alphas, repeated.Alphas!);
        }

        void Check(PdfDeviceColorSpace colorSpace, PdfFunction function, PdfFunction repeatedFunction)
        {
            var written = WriteFunction(colorSpace, function);
            var writtenRepeated = WriteFunction(colorSpace, repeatedFunction);
            for (var period = 0; period < count; period++)
            {
                var isReflected = startsReflected != (alternates && period % 2 == 1);
                for (var i = 0; i < PdfGradientSamples; i++)
                {
                    // The samples are not at the offset of a stop (a multiple of 1/255), where the color of a hard stop changes
                    var position = ((2 * i) + 1) / (2d * PdfGradientSamples);
                    var expected = EvaluateFunction(written, isReflected ? 1 - position : position);
                    var actual = EvaluateFunction(writtenRepeated, (period + position) / count);
                    FuzzAssert.True(expected.Zip(actual).All(pair => Math.Abs(pair.First - pair.Second) < 1e-6), $"The color of the period {period} at {position} is {string.Join(' ', actual)} instead of {string.Join(' ', expected)}");
                }
            }
        }

        static PdfDictionary WriteFunction(PdfDeviceColorSpace colorSpace, PdfFunction function)
        {
            var page = new PdfDocument().Pages.Add(new PdfSize(1, 1));
            page.CreateContentBuilder().SetFillPattern(new PdfShadingPattern(PdfShading.Axial(colorSpace, 0, 0, 1, 0, function)));
            var patterns = page.Resources!.Get<PdfDictionary>(PdfName.Create("Pattern"))!;
            return patterns.Get<PdfDictionary>(patterns.Keys.Single())!.Get<PdfDictionary>(PdfName.Create("Shading"))!.Get<PdfDictionary>(PdfName.Create("Function"))!;
        }

        // The exponential functions, all linear (ISO 32000-2, 7.10.3), and the stitching functions (7.10.4)
        static double[] EvaluateFunction(PdfDictionary function, double x)
        {
            if (function.GetInteger(PdfName.Create("FunctionType"), 0) == 2)
            {
                var c0 = function.Get<PdfArray>(PdfName.Create("C0"))!;
                var c1 = function.Get<PdfArray>(PdfName.Create("C1"))!;
                return [.. Enumerable.Range(0, c0.Count).Select(i => c0.GetNumber(i) + (x * (c1.GetNumber(i) - c0.GetNumber(i))))];
            }

            var functions = function.Get<PdfArray>(PdfName.Create("Functions"))!;
            var bounds = function.Get<PdfArray>(PdfName.Create("Bounds"))!;
            var encode = function.Get<PdfArray>(PdfName.Create("Encode"))!;
            var index = 0;
            while (index < bounds.Count && x >= bounds.GetNumber(index))
            {
                index++;
            }

            var start = index == 0 ? 0 : bounds.GetNumber(index - 1);
            var end = index == bounds.Count ? 1 : bounds.GetNumber(index);
            var encodeStart = encode.GetNumber(2 * index);
            var encoded = encodeStart + ((x - start) * (encode.GetNumber((2 * index) + 1) - encodeStart) / (end - start));
            return EvaluateFunction((PdfDictionary)functions.GetResolved(index)!, encoded);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPdfGradientsSeeds()
    {
        byte[] two = [0, 255, 0, 0, 255, 255, 0, 0, 255, 255];
        byte[] transparent = [0, 255, 0, 0, 230, 100, 0, 255, 0, 0, 255, 0, 0, 255, 25];
        byte[] hardStops = [50, 255, 0, 0, 255, 128, 255, 255, 0, 80, 128, 0, 255, 0, 255, 230, 0, 0, 255, 255];
        foreach (var (name, stops) in ((string, byte[])[])[("two", two), ("transparent", transparent), ("hard-stops", hardStops), ("single", [100, 0, 128, 0, 128])])
        {
            yield return (name, [16, .. stops]);
            yield return (name + "-repeat", [3, .. stops]);
            yield return (name + "-reflect", [2 | 8 | 16, .. stops]);
            yield return (name + "-starts-reflected", [3 | 4 | 8, .. stops]);
        }
    }
}
