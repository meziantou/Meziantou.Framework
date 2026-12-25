using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Tests.Css;

public sealed class CssValueTests
{
    [Fact]
    public void AllPropertyGrammarsParse()
    {
        var failures = new List<string>();
        foreach (var property in CssPropertyRegistry.Properties)
        {
            if (property.AliasOf is null && property.Grammar.Length > 0 && CssPropertyRegistry.GetGrammar(property) is null)
            {
                failures.Add(property.Name + ": " + property.Grammar);
            }
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures));
    }

    public static TheoryData<string, int> ColorTests()
    {
        var data = new TheoryData<string, int>();
        foreach (var file in Directory.GetFiles(TestPaths.External("css-parsing-tests"), "color_*.json").Order(StringComparer.Ordinal))
        {
            var tests = JsonNode.Parse(File.ReadAllText(file))!.AsArray();
            for (var i = 0; i < tests.Count / 2; i++)
            {
                data.Add(Path.GetFileName(file), i);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ColorTests))]
    public void Color(string file, int index)
    {
        var tests = TestJson.Load(TestPaths.External("css-parsing-tests", file));
        var input = tests[index * 2].GetString()!;
        Assert.SkipWhen(tests[(index * 2) + 1].ValueKind == JsonValueKind.Array, "light-dark() colors are not resolved");
        var expected = tests[(index * 2) + 1].GetString();

        // The test suite predates the serialization of the legacy colors defined by CSS Color 4: their channels are
        // rounded, and a color with a none component keeps its color function. The suite resolves none to 0.
        if (System.Text.RegularExpressions.Regex.IsMatch(input, "^(rgba?|hsla?|hwb)\\(", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.ExplicitCapture))
        {
            input = System.Text.RegularExpressions.Regex.Replace(input, "\\bnone\\b", "0", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        // The test suite also predates the clamping of the lightness of lab(), lch(), oklab() and oklch() and of the chroma of
        // lch() and oklch() (https://drafts.csswg.org/css-color-4/#specifying-lab-lch)
        if (expected is not null && System.Text.RegularExpressions.Regex.Match(expected, @"^(?<name>(ok)?(lab|lch))\((?<l>-?[0-9.]+) (?<c>-?[0-9.]+) ", System.Text.RegularExpressions.RegexOptions.ExplicitCapture) is { Success: true } lab)
        {
            var name = lab.Groups["name"].Value;
            var lightness = Math.Clamp(double.Parse(lab.Groups["l"].Value, System.Globalization.CultureInfo.InvariantCulture), 0, name.StartsWith("ok", StringComparison.Ordinal) ? 1 : 100);
            var chroma = double.Parse(lab.Groups["c"].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (name.EndsWith("lch", StringComparison.Ordinal))
            {
                chroma = Math.Max(0, chroma);
            }

            expected = FormattableString.Invariant($"{name}({lightness} {chroma} ") + expected[lab.Length..];
        }

        var value = CssParser.ParseComponentValue(input, out _);
        var actual = value is null ? null : CssColor.Parse(value)?.Serialize(roundLegacyChannels: false);

        // The alpha of a hex color is an 8-bit value serialized with 2 or 3 decimals (the suite uses 6 decimals)
        Assert.True(SerializationEquals(expected, actual, input.StartsWith('#', StringComparison.Ordinal) ? 1 / 510.0 : 0), $"Input: {input}\nExpected: {expected}\nActual:   {actual}");
    }

    // The numbers are compared with a tolerance: the test suite rounds some values differently in the last decimal, and the
    // numbers are serialized with 6 significant digits
    private static bool SerializationEquals(string? expected, string? actual, double tolerance)
    {
        if (expected is null || actual is null)
            return expected == actual;

        var expectedParts = System.Text.RegularExpressions.Regex.Split(expected, @"(-?[0-9.]+)");
        var actualParts = System.Text.RegularExpressions.Regex.Split(actual, @"(-?[0-9.]+)");
        if (expectedParts.Length != actualParts.Length)
            return false;

        for (var i = 0; i < expectedParts.Length; i++)
        {
            if (expectedParts[i] == actualParts[i])
                continue;

            if (!double.TryParse(expectedParts[i], System.Globalization.CultureInfo.InvariantCulture, out var a) || !double.TryParse(actualParts[i], System.Globalization.CultureInfo.InvariantCulture, out var b) || Math.Abs(a - b) > Math.Max(Math.Max(1.5e-6, Math.Abs(a) * 5e-6), tolerance))
                return false;
        }

        return true;
    }

    [Theory]
    [InlineData("margin", "1px 2px", true)]
    [InlineData("margin", "1px 2px 3px 4px 5px", false)]
    [InlineData("color", "red", true)]
    [InlineData("color", "rgb(1, 2, 3)", true)]
    [InlineData("color", "10px", false)]
    [InlineData("display", "block flow", true)]
    [InlineData("display", "blocky", false)]
    [InlineData("width", "calc(100% - 10px)", true)]
    [InlineData("width", "-10px", false)]
    [InlineData("background", "url(a.png) no-repeat red", true)]
    [InlineData("font", "bold 12px/1.5 Arial, sans-serif", true)]
    [InlineData("border", "1px solid red", true)]
    [InlineData("grid-template-columns", "repeat(2, 1fr)", true)]
    [InlineData("transition", "opacity 1s ease-in, color 2s", true)]
    [InlineData("d", "none", true)]
    [InlineData("d", "path('M 0 0 L 10 10')", true)]
    [InlineData("d", "path('M 0 0 L 10')", false)] // The path data must not contain errors
    [InlineData("d", "path('')", false)]
    [InlineData("d", "path(evenodd, 'M 0 0')", false)]
    [InlineData("d", "'M 0 0'", false)]
    [InlineData("clip-path", "path(evenodd, 'M 0 0 h 10')", true)]
    [InlineData("clip-path", "path(evenodd, 'M 0 0 h')", false)]
    [InlineData("clip-path", "ellipse(3% 4%)", true)]
    [InlineData("clip-path", "ellipse(3% closest-side at 100% 0%)", true)]
    [InlineData("clip-path", "ellipse(3%)", false)]
    [InlineData("clip-path", "ellipse(3% at 100% 0%)", false)]
    [InlineData("clip-path", "ellipse(closest-side)", false)]
    [InlineData("clip-path", "ellipse(-1px)", false)]
    [InlineData("offset-path", "path('M 0 0 h 10')", true)]
    [InlineData("offset-path", "path(evenodd, 'M 0 0 h 10')", false)] // The fill rule does not apply to a motion path
    [InlineData("offset-path", "polygon(evenodd, 1px 2px)", true)]
    [InlineData("offset-path", "circle(10px) border-box", true)]
    [InlineData("cursor", "auto", true)]
    [InlineData("cursor", "url(a.png), auto", true)]
    [InlineData("cursor", "url(a.png) 1 2, url(b.png), auto", true)]
    [InlineData("cursor", "url(a.png) auto", false)] // The comma that ends [<cursor-image>,] is not omitted
    [InlineData("cursor", "url(a.png) url(b.png), auto", false)]
    public void Validation(string property, string value, bool valid)
    {
        var definition = CssPropertyRegistry.Get(property)!;
        var grammar = CssPropertyRegistry.GetGrammar(definition)!;
        var values = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(value));
        Assert.Equal(valid, ValueMatcher.Matches(grammar, values));
    }

    [Theory]
    [InlineData(ValueMatcher.MaxRepetitions, true)]
    [InlineData(ValueMatcher.MaxRepetitions + 1, false)]
    [InlineData(100_000, false)] // WPT css/css-grid/parsing/grid-template-columns-crash.html: fails fast on every platform
    public void Validation_RepetitionsAreLimited(int count, bool valid)
    {
        var grammar = CssPropertyRegistry.GetGrammar(CssPropertyRegistry.Get("grid-template-columns")!)!;
        var value = string.Join(' ', Enumerable.Range(0, count).Select(i => i.ToString(CultureInfo.InvariantCulture) + "px"));
        var values = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(value));
        Assert.Equal(valid, ValueMatcher.Matches(grammar, values));
    }

    /// <summary>The comma-separated lists have no limit: polygon() with 1,000 vertices was invalid, while path() accepts more of them.</summary>
    [Theory]
    [InlineData("shape-outside", "polygon(", "{0}px {0}px", ")", true)]
    [InlineData("clip-path", "polygon(evenodd round 2px, ", "{0}% calc({0}px + 1%)", ")", true)]
    [InlineData("clip-path", "polygon(", "{0}px", ")", false)]
    [InlineData("clip-path", "polygon(", "{0}px {0}px", ",)", false)]
    [InlineData("clip-path", "polygon(", "{0}px {0}px", ", 1px)", false)]
    [InlineData("clip-path", "polygon(", "{0}px {0}px", ", 1px 2px 3px)", false)]
    [InlineData("clip-path", "polygon(", "{0}px {0}px", ", , 1px 2px)", false)]
    [InlineData("clip-path", "shape(from 0px 0px, ", "line to {0}px {0}px", ")", true)]
    [InlineData("box-shadow", "", "{0}px 0px red", "", true)]
    [InlineData("box-shadow", "", "{0}px 0px red", ", none", false)]
    [InlineData("background-size", "", "{0}px", ", cover", true)]
    [InlineData("column-rule-width", "repeat(auto, 1px), ", "{0}px", "", true)]
    [InlineData("column-rule-width", "", "{0}px", ", repeat(auto, 1px)", true)]
    [InlineData("column-rule-width", "", "{0}px", ", repeat(auto, 1px), repeat(auto, 1px)", false)]
    [InlineData("cursor", "", "url(a{0}.png) 1 2", " auto", false)]
    [InlineData("cursor", "", "url(a{0}.png) 1 2", "", false)]
    public void Validation_LongCommaSeparatedLists(string property, string prefix, string component, string suffix, bool valid)
    {
        CpuTimeBudget.Run(property, TimeSpan.FromSeconds(10), () =>
        {
            var grammar = CssPropertyRegistry.GetGrammar(CssPropertyRegistry.Get(property)!)!;
            foreach (var count in new[] { 5, ValueMatcher.MaxRepetitions - 1, ValueMatcher.MaxRepetitions, ValueMatcher.MaxRepetitions + 1, 20_000 })
            {
                var value = prefix + string.Join(", ", Enumerable.Range(0, count).Select(i => component.Replace("{0}", i.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))) + suffix;
                var values = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(value));
                Assert.Equal((count, valid), (count, ValueMatcher.Matches(grammar, values)));
            }

            return 0;
        });
    }

    // cross-fade() has two syntaxes: the arguments of each function were matched with each of them, so the time was multiplied
    // at each level (24 levels did not complete in 30 seconds)
    [Theory]
    [InlineData("cross-fade({0})", "foo", 0)]
    [InlineData("cross-fade({0} 20%, red)", "foo", 0)]
    [InlineData("cross-fade(url(a.png), {0}, 50%)", "foo", 0)]
    [InlineData("cross-fade({0}, red)", "foo", 0)]
    [InlineData("-webkit-cross-fade({0}, url(a.png), 0.5)", "red", 0)]
    [InlineData("cross-fade({0})", "red", ValueMatcher.MaxFunctionDepth)]
    [InlineData("cross-fade(20% {0}, red)", "url(b.png)", ValueMatcher.MaxFunctionDepth)]
    [InlineData("cross-fade(url(a.png), {0}, 50%)", "url(b.png)", ValueMatcher.MaxFunctionDepth)]
    [InlineData("light-dark({0}, none)", "url(b.png)", ValueMatcher.MaxFunctionDepth)]
    [InlineData("image-set(cross-fade({0}) 1x)", "url(b.png)", ValueMatcher.MaxFunctionDepth / 2)]
    [InlineData("image-set(cross-fade(url(a.png), {0}, 0.2) 1x)", "foo", 0)]
    public void Validation_NestedImageFunctions_IsNotExponential(string format, string innermost, int validLevels)
    {
        CpuTimeBudget.Run(format, TimeSpan.FromSeconds(5), () =>
        {
            foreach (var levels in new[] { 1, 2, 12, 24, 32, 33, 64, 65, 100, 500, 100_000 })
            {
                var (before, after) = format.Split("{0}") is [var first, var last] ? (first, last) : default;
                var value = string.Concat(Enumerable.Repeat(before, levels)) + innermost + string.Concat(Enumerable.Repeat(after, levels));
                var valid = levels <= validLevels;
                Assert.True(Meziantou.Framework.WebPlatform.Css.Om.Css.Supports("background-image", value) == valid, $"{levels} levels");

                var document = HtmlDocumentParser.ParseDocument("<style>p { background-image: " + value + " }</style><p>");
                Assert.True(((CssStyleRule)document.StyleSheets[0]!.CssRules[0]).Style.Length == (valid ? 1u : 0u), $"{levels} levels in a style sheet");

                var element = (HtmlElement)document.QuerySelector("p")!;
                element.Style.SetProperty("background-image", value);
                Assert.True(element.Style.Length == (valid ? 1u : 0u), $"{levels} levels in the style attribute");
            }

            return true;
        });
    }

    [Theory]
    [InlineData("1", false)]
    [InlineData("url(a.png) 1 2", false)]
    [InlineData("url(a.png) 1 2,", true)]
    public void Validation_CursorImages_IsNotExponential(string image, bool valid)
    {
        // A value that does not match was backtracked through every way of matching its repetitions, whose number grows
        // exponentially with the number of components (fuzz regression): the comma that ends [<cursor-image>,]* was omitted
        // as if no component followed it, so that each image (any component, as <url-set> is not defined) and its hotspot
        // could end anywhere, and a url() is both a <url> and a <url-set>. 100 images would take years.
        const int Count = 100;
        var grammar = CssPropertyRegistry.GetGrammar(CssPropertyRegistry.Get("cursor")!)!;
        var value = string.Join(' ', Enumerable.Repeat(image, Count)) + " 'a.png'";
        var values = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(value));
        Assert.False(ValueMatcher.Matches(grammar, values));

        values = ValueMatcher.RemoveWhitespace(CssParser.ParseListOfComponentValues(string.Join(' ', Enumerable.Repeat(image, Count)) + " auto"));
        Assert.Equal(valid, ValueMatcher.Matches(grammar, values));
    }

    [Theory]
    [InlineData("currentcolor", "rgb(255, 0, 0)")]
    [InlineData("color-mix(in srgb, currentcolor 50%, red)", "color-mix(in srgb, rgb(255, 0, 0) 50%, red)")]
    [InlineData("currentcolor currentcolor", "rgb(255, 0, 0) rgb(255, 0, 0)")]
    [InlineData("--currentcolor currentcolor-x currentcolor", "--currentcolor currentcolor-x rgb(255, 0, 0)")]
    [InlineData("red", "red")]
    [InlineData("", "")]
    public void ReplaceCurrentColor(string value, string expected)
    {
        Assert.Equal(expected, CssValueComputer.ReplaceCurrentColor(value, "rgb(255, 0, 0)"));
    }

    [Fact]
    public void ReplaceCurrentColor_ReturnsSameInstances()
    {
        const string Color = "rgb(255, 0, 0)";
        Assert.Same(Color, CssValueComputer.ReplaceCurrentColor("currentcolor", Color));

        var value = "solid red";
        Assert.Same(value, CssValueComputer.ReplaceCurrentColor(value, Color));
    }
}
