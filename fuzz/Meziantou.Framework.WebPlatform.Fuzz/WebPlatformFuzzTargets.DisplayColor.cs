using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the colors of the display lists: the input is a used color as the painting reads it. The colors parsed by
/// <c>DisplayColor.Parse</c> are memoized by text: the memoized color is the one of the parse without memoization, in and
/// out of the scopes that change the conversion of the colors (the out-of-range channels of the animations, the gamut of
/// another surface).
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int DisplayColorMaxLength = 512;

    /// <summary>The tokens of the target: the color functions, their keywords and the named and system colors.</summary>
    private static string[] DisplayColorTokens =>
    [
        "rgb(", "rgba(", "hsl(", "hsla(", "hwb(", "lab(", "lch(", "oklab(", "oklch(", "color(", "color-mix(", "light-dark(", "contrast-color(", "color-layers(", "color-hdr(", "calc(",
        ")", ",", "/", "%", "deg", "turn", "none", "from ", "in ", "srgb", "srgb-linear", "display-p3", "rec2020", "xyz", "longer hue", "#", "e+",
        "currentcolor", "transparent", "red", "rebeccapurple", "Canvas", "CanvasText", "ButtonFace", "ActiveBorder",
    ];

    /// <summary>Parses the input as a used color, with and without memoization, and checks that the results are the same.</summary>
    public static void DisplayColorParse(string input)
    {
        var expected = DisplayColor.ParseUncached(input);
        FuzzAssert.Equal(expected, DisplayColor.Parse(input), $"The parsed color is not the uncached color: {FuzzAssert.Format(input)}");
        FuzzAssert.Equal(expected, DisplayColor.Parse(input), $"The memoized color is not the uncached color: {FuzzAssert.Format(input)}");

        using (CssColor.KeepOutOfRangeRgb())
        {
            FuzzAssert.Equal(DisplayColor.ParseUncached(input), DisplayColor.Parse(input), $"The color with out-of-range channels is not the uncached color: {FuzzAssert.Format(input)}");
        }

        using (DisplayColor.PaintForGamut(RenderingColorSpace.DisplayP3))
        {
            FuzzAssert.Equal(DisplayColor.ParseUncached(input), DisplayColor.Parse(input), $"The Display P3 color is not the uncached color: {FuzzAssert.Format(input)}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDisplayColorSeeds()
    {
        string[] values =
        [
            "rgb(255, 0, 0)", "rgba(10, 20, 30, 0.5)", "rgb(10 20 30 / 50%)", "rgb(300 none 0)", "hsl(120, 100%, 25%)", "hsl(120 200% 50%)", "hwb(90 10% 20%)",
            "#abc", "#11223344", "rebeccapurple", "RED", "transparent", "rgba(0, 0, 0, 0)", "Canvas", "CanvasText", "ActiveBorder", "currentcolor",
            "light-dark(red, blue)", "color-mix(in srgb, red 30%, blue)", "color-mix(in oklch, currentcolor, Canvas)", "rgb(from red r g 50)", "contrast-color(navy)",
            "oklch(60% 0.35 60)", "color(display-p3 1 0 0)", "", "foo", "rgb(", "red blue", "calc(1)",
        ];

        for (var i = 0; i < values.Length; i++)
        {
            yield return ("display-color-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
