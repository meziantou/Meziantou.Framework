using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The CSS notations of the color value types: a text. A parse never throws, a color it accepts has finite components, a hue
/// in [0, 360) and an alpha in [0, 1], and the text the color is formatted to reads back as a color of the same type.
/// </summary>
public static partial class ImagingFuzzTargets
{
    private static string[] CssColorTokens =>
    [
        "rgb(", "rgba(", "hsl(", "hsla(", "hwb(", "lab(", "lch(", "oklab(", "oklch(", ")", "none", "deg", "grad", "rad", "turn", "%", " / ", ", ",
        "e308", "e-308", "1e306", "-", "+", ".5", "360", "0", "100%",
    ];

    [FuzzTarget("imaging-css-color")]
    [FuzzSeedSource(nameof(GetCssColorSeeds))]
    [FuzzDictionary(nameof(CssColorTokens))]
    internal static void CssColorTarget(string text)
    {
        if (Hsl.TryParse(text, out var hsl, out var alpha))
        {
            CheckCssColor(text, alpha, hsl.H, hsl.S, hsl.L, hsl.H);
            FuzzAssert.True(Hsl.TryParse(hsl.ToCssString(alpha), out _, out _), "A formatted hsl() color is not read back");
        }

        if (Hwb.TryParse(text, out var hwb, out alpha))
        {
            CheckCssColor(text, alpha, hwb.H, hwb.W, hwb.B, hwb.H);
            FuzzAssert.True(Hwb.TryParse(hwb.ToCssString(alpha), out _, out _), "A formatted hwb() color is not read back");
        }

        if (CieLab.TryParse(text, out var lab, out alpha))
        {
            CheckCssColor(text, alpha, hue: 0, lab.L, lab.A, lab.B);
            FuzzAssert.True(CieLab.TryParse(lab.ToCssString(alpha), out _, out _), "A formatted lab() color is not read back");
        }

        if (CieLch.TryParse(text, out var lch, out alpha))
        {
            CheckCssColor(text, alpha, lch.H, lch.L, lch.C, lch.H);
            FuzzAssert.True(CieLch.TryParse(lch.ToCssString(alpha), out _, out _), "A formatted lch() color is not read back");
        }

        if (Oklab.TryParse(text, out var oklab, out alpha))
        {
            CheckCssColor(text, alpha, hue: 0, oklab.L, oklab.A, oklab.B);
            FuzzAssert.True(Oklab.TryParse(oklab.ToCssString(alpha), out _, out _), "A formatted oklab() color is not read back");
        }

        if (Oklch.TryParse(text, out var oklch, out alpha))
        {
            CheckCssColor(text, alpha, oklch.H, oklch.L, oklch.C, oklch.H);
            FuzzAssert.True(Oklch.TryParse(oklch.ToCssString(alpha), out _, out _), "A formatted oklch() color is not read back");
        }

        _ = Rgba32.TryParseCss(text, out _);
    }

    private static void CheckCssColor(string text, double alpha, double hue, double first, double second, double third)
    {
        FuzzAssert.True(double.IsFinite(first) && double.IsFinite(second) && double.IsFinite(third), "A component is not finite: " + text);
        FuzzAssert.True(hue is >= 0 and < 360, "The hue is not in [0, 360): " + text);
        FuzzAssert.True(alpha is >= 0 and <= 1, "The alpha is not in [0, 1]: " + text);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCssColorSeeds()
    {
        string[] texts =
        [
            "hsl(120, 50%, 25%)", "hsla(120 50% 25% / 0.5)", "hwb(0.5turn 10% 20%)", "lab(50 20 -30)", "lab(50% 40% -40% / none)", "lch(50 30 200grad)",
            "oklab(0.5 0.1 -0.1)", "oklch(50% 100% 3rad / 25%)", "rgb(255 0 10%)", "rgba(1, 2, 3, 0.5)",
            "hsl(1e308turn 50% 50%)", "lch(50 30 1e308turn)", "oklch(0.5 0.1 1e308grad)", "hsl(1e307rad 50% 50%)", "lab(50 1.7e308% -1.7e308%)",
        ];
        for (var i = 0; i < texts.Length; i++)
        {
            yield return FuzzSeed.FromText($"color-{i}", texts[i]);
        }
    }
}
