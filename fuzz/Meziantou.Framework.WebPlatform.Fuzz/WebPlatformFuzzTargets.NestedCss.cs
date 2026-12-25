using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;
using CssApi = Meziantou.Framework.WebPlatform.Css.Om.Css;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the values that nest many functions or blocks in each other, which are parsed, matched and computed by
/// recursion. The lines of the input are the name of a property, the number of levels, the text before the nested value, the
/// innermost value and the text after the nested value. The value is valid or not whatever the size of the stack, and in the
/// same way in <c>CSS.supports()</c>, in the style attribute and in a style sheet. The time of a function that has several
/// syntaxes must not be multiplied at each level (the fuzzer reports a timeout).
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int NestedCssMaxLevels = 300;

    private static readonly System.Buffers.SearchValues<char> NestedCssPropertyCharacters = System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyz-");

    [FuzzTarget("webplatform-nested-css", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetNestedCssSeeds))]
    [FuzzDictionary(nameof(CssTokens))]
    public static void NestedCss(string input)
    {
        if (input.Split('\n') is not [var property, var levelsText, var before, var innermost, var after] || property.AsSpan().ContainsAnyExcept(NestedCssPropertyCharacters) || !int.TryParse(levelsText, NumberStyles.None, CultureInfo.InvariantCulture, out var levels))
            return;

        levels %= NestedCssMaxLevels + 1;
        var value = string.Concat(Enumerable.Repeat(before, levels)) + innermost + string.Concat(Enumerable.Repeat(after, levels));
        if (string.IsNullOrWhiteSpace(value))
            return; // An empty value removes the property from the style attribute

        var expected = RunNestedCss(property, value, stackSize: 16 * 1024 * 1024);
        FuzzAssert.Equal(expected, RunNestedCss(property, value, stackSize: 512 * 1024), "The value is not the same with another size of the stack");
    }

    private static string RunNestedCss(string property, string value, int stackSize)
    {
        string? result = null;
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                // The values parsed with the other stack are not reused
                ParsedValueCache.Declarations.Clear();
                var supported = CssApi.Supports(property, value);
                ParsedValueCache.Declarations.Clear();

                var document = CreateDocument();
                var element = document.CreateElement<HtmlElement>("div");
                document.Body!.AppendChild(element);
                element.Style.SetProperty(property, value);
                FuzzAssert.Equal(supported, element.Style.Length > 0, "CSS.supports() and the style attribute do not accept the same value");

                var text = element.Style.CssText;
                var style = document.CreateElement<HtmlElement>("style");
                style.TextContent = "div { " + text + " }";
                document.Head!.AppendChild(style);
                element.Style.CssText = "";

                // The computed value of a long chain of substitutions depends on the size of the stack: it is only computed
                _ = document.GetStyleEngine().GetStyle(element).GetComputedValue(property);
                result = supported + text;
            }
#pragma warning disable CA1031 // The exception is rethrown by the calling thread
            catch (Exception ex)
#pragma warning restore CA1031
            {
                exception = ex;
            }
        }, stackSize);
        thread.Start();
        thread.Join();
        return exception is null ? result! : throw new InvalidOperationException("The nested value failed: " + exception.Message, exception);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNestedCssSeeds()
    {
        (string Property, string Before, string Innermost, string After)[] values =
        [
            ("background-image", "cross-fade(", "foo", ")"),
            ("background-image", "cross-fade(", "red", ")"),
            ("background-image", "cross-fade(url(a), ", "url(b)", ", 50%)"),
            ("background-image", "cross-fade(", "foo", " 20%, red)"),
            ("background-image", "-webkit-cross-fade(", "red", ", url(a), .5)"),
            ("background-image", "light-dark(none, ", "url(a)", ")"),
            ("background-image", "image-set(cross-fade(", "url(a)", ") 1x)"),
            ("background", "cross-fade(", "foo", ") red"),
            ("color", "color-mix(in srgb, ", "blue", ", red)"),
            ("color", "rgb(from ", "red", " r g b)"),
            ("width", "calc(1px + ", "1em", ")"),
            ("width", "min(1px, ", "1em", ")"),
            ("width", "calc-size(auto, ", "size", ")"),
            ("width", "var(--a, ", "1px", ")"),
            ("width", "if(media(width > 0px): ", "1px", "; else: 2px)"),
            ("width", "if((", "media(width > 0px)", "): 1px; else: 2px)"),
            ("width", "attr(data-a type(<length>), ", "1px", ")"),
            ("--a", "{", "1px", "}"),
        ];
        foreach (var levels in new[] { 2, 24, 64, 65, 240, 300 })
        {
            foreach (var (property, before, innermost, after) in values)
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"nested-css-{property}-{levels}-{before}{innermost}"), Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{property}\n{levels}\n{before}\n{innermost}\n{after}")));
            }
        }
    }
}
