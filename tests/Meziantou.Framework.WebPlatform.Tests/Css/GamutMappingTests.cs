using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Tests.Css;

/// <summary>The CSS gamut mapping of the painted colors (https://drafts.csswg.org/css-color-4/#css-gamut-mapping) and the rec2020 transfer function.</summary>
public sealed class GamutMappingTests
{
    private static (int R, int G, int B) Paint(string color, RenderingColorSpace gamut = RenderingColorSpace.Srgb)
    {
        var parsed = CssValueComputer.ParseCssColorValue(color);
        Assert.NotNull(parsed);
        var display = DisplayColor.FromCss(parsed, gamut);
        Assert.NotNull(display);
        return (ToByte(display.Value.R), ToByte(display.Value.G), ToByte(display.Value.B));

        static int ToByte(float value) => (int)Math.Round(value * 255, MidpointRounding.AwayFromZero);
    }

    private static void AssertColor((int R, int G, int B) expected, (int R, int G, int B) actual)
    {
        Assert.InRange(actual.R, expected.R - 1, expected.R + 1);
        Assert.InRange(actual.G, expected.G - 1, expected.G + 1);
        Assert.InRange(actual.B, expected.B - 1, expected.B + 1);
    }

    // The expected values are the ones of the Ray Trace algorithm of color.js (css/css-color/canvas-srgb-gamut-mapping.html)
    [Theory]
    [InlineData("oklch(90% 0.35 0)", 255, 207, 220)]
    [InlineData("oklch(80% 0.35 30)", 255, 161, 145)]
    [InlineData("oklch(90% 0.3 240)", 190, 228, 255)]
    [InlineData("oklch(40% 0.35 210)", 0, 81, 92)]
    [InlineData("oklch(60% 0.35 60)", 188, 104, 0)]
    public void OutOfGamutColorsAreGamutMapped(string color, int r, int g, int b) => AssertColor((r, g, b), Paint(color));

    [Theory]
    [InlineData("lch(100% 110 60)", 255, 255, 255)]
    [InlineData("oklch(100% 0.3 60)", 255, 255, 255)]
    [InlineData("oklch(99.9999% 0.2 45)", 255, 255, 255)]
    [InlineData("lch(0% 110 60)", 0, 0, 0)]
    [InlineData("oklch(0% 0.3 60)", 0, 0, 0)]
    public void LightnessLimitsAreWhiteAndBlack(string color, int r, int g, int b) => Assert.Equal((r, g, b), Paint(color));

    // The edge cases of the Ray Trace algorithm near black and white (w3c/csswg-drafts#14698): the anchor is clamped to the
    // gamut, a small component of the ray still limits it, and a degenerate ray finds no intersection
    [Theory]
    [InlineData("oklch(1.54% 0.90 275.02)", 0, 0, 0)]
    [InlineData("oklch(3.08% 0.30 48.8)", 0, 0, 0)]
    [InlineData("oklch(0.0001220703125 0.4 19.75)", 0, 0, 0)]
    [InlineData("oklch(0.9999999999990905 0.4 105.5)", 255, 255, 255)]
    [InlineData("oklch(0.99999994 0.05 0)", 255, 255, 255)]
    [InlineData("oklch(0.99999994 0.05 240)", 255, 255, 255)]
    public void LightnessesCloseToTheLimitsAreGamutMapped(string color, int r, int g, int b) => AssertColor((r, g, b), Paint(color));

    [Theory]
    [InlineData("rgb(200 100 50)", 200, 100, 50)]
    [InlineData("color(srgb 0.2 0.4 0.6)", 51, 102, 153)]
    [InlineData("oklch(60% 0.1 120)", 121, 137, 64)]
    public void ColorsInsideOfTheGamutAreNotChanged(string color, int r, int g, int b) => AssertColor((r, g, b), Paint(color));

    [Fact]
    public void LegacySrgbColorsAreClamped() => Assert.Equal((0, 255, 0), Paint("hsl(120, 200%, 50%)"));

    [Fact]
    public void DisplayP3ColorsAreMappedToTheGamutOfTheSurface()
    {
        // Outside of sRGB: mapped at constant OkLCh lightness on an sRGB surface, unchanged on a Display P3 surface (as extended sRGB)
        var srgb = Paint("color(display-p3 1 0 0)");
        Assert.Equal(255, srgb.R);
        Assert.InRange(srgb.G, 40, 60);

        var parsed = CssValueComputer.ParseCssColorValue("color(display-p3 1 0 0)")!;
        var p3 = DisplayColor.FromCss(parsed, RenderingColorSpace.DisplayP3)!.Value;
        Assert.True(p3.R > 1);
        Assert.True(p3.G < 0);
    }

    [Fact]
    public void Rec2020UsesThePure24GammaTransferFunction() => AssertColor((0, 128, 0), Paint("color(rec2020 0.3323222 0.5097924 0.1917788)"));

    // The parsed colors are memoized by text: the memoized result is the one of the parse, which only depends on the text
    [Theory]
    [InlineData("rgb(255, 0, 0)")]
    [InlineData("rgba(10, 20, 30, 0.5)")]
    [InlineData("rgb(10 20 30 / 50%)")]
    [InlineData("rgb(300 none 0)")]
    [InlineData("hsl(120, 100%, 25%)")]
    [InlineData("hsl(120 200% 50%)")]
    [InlineData("hwb(90 10% 20%)")]
    [InlineData("#abc")]
    [InlineData("#11223344")]
    [InlineData("rebeccapurple")]
    [InlineData("RED")]
    [InlineData("transparent")]
    [InlineData("rgba(0, 0, 0, 0)")]
    [InlineData("Canvas")]
    [InlineData("CanvasText")]
    [InlineData("ActiveBorder")]
    [InlineData("currentcolor")]
    [InlineData("light-dark(red, blue)")]
    [InlineData("color-mix(in srgb, red 30%, blue)")]
    [InlineData("color-mix(in oklch, currentcolor, Canvas)")]
    [InlineData("rgb(from red r g 50)")]
    [InlineData("contrast-color(navy)")]
    [InlineData("oklch(60% 0.35 60)")]
    [InlineData("color(display-p3 1 0 0)")]
    [InlineData("")]
    [InlineData("foo")]
    [InlineData("rgb(")]
    [InlineData("red blue")]
    [InlineData("calc(1)")]
    public void ParseReturnsTheColorsOfTheUncachedParse(string color)
    {
        var expected = DisplayColor.ParseUncached(color);
        Assert.Equal(expected, DisplayColor.Parse(color));
        Assert.Equal(expected, DisplayColor.Parse(color));

        using (CssColor.KeepOutOfRangeRgb())
        {
            var expectedOutOfRange = DisplayColor.ParseUncached(color);
            Assert.Equal(expectedOutOfRange, DisplayColor.Parse(color));
            Assert.Equal(expectedOutOfRange, DisplayColor.Parse(color));
        }

        using (DisplayColor.PaintForGamut(RenderingColorSpace.DisplayP3))
        {
            Assert.Equal(DisplayColor.ParseUncached(color), DisplayColor.Parse(color));
        }

        Assert.Equal(expected, DisplayColor.Parse(color));
    }

    [Fact]
    public void ParseKeepsTheOutOfRangeChannelsOfTheMemoizedColors()
    {
        var clamped = DisplayColor.Parse("rgb(300 none 0)");
        using var scope = CssColor.KeepOutOfRangeRgb();
        var outOfRange = DisplayColor.Parse("rgb(300 none 0)");
        Assert.NotEqual(clamped, outOfRange);
        Assert.Equal(DisplayColor.ParseUncached("rgb(300 none 0)"), outOfRange);
    }

    [Fact]
    public void ParseConvertsTheMemoizedColorsToTheGamutOfTheSurface()
    {
        var srgb = DisplayColor.Parse("color(display-p3 1 0 0)")!.Value;
        Assert.True(srgb.R <= 1);
        using (DisplayColor.PaintForGamut(RenderingColorSpace.DisplayP3))
        {
            Assert.True(DisplayColor.Parse("color(display-p3 1 0 0)")!.Value.R > 1);
        }

        using var detection = DisplayColor.DetectOutOfGamutColors();
        _ = DisplayColor.Parse("color(display-p3 1 0 0)");
        Assert.True(detection.HasOutOfGamutColors);
    }
}
