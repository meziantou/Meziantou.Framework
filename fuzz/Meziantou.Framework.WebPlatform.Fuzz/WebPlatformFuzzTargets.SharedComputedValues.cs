using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the computed values shared by the equivalent elements (see <c>StyleEngine.ShareComputedValues</c>): the input
/// selects the rules of the style sheet of a document with repeated elements, then changes of its elements. After each change, the
/// values of the styles that use the values of another style are compared with the ones of a style that computes its own values,
/// and the layout of the changed document with the one of a new document.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int SharedComputedValuesMaxLength = 96;

    private const int SharedComputedValuesElementCount = 24;

    /// <summary>The declarations of the rules and of the style attributes: values that depend on the parent, the font, the tree, the attributes, the custom properties, the containers...</summary>
    private static readonly string[] SharedComputedValuesDeclarations =
    [
        "color: red", "font-size: 1.5em", "font-size: larger", "line-height: 2ex", "width: 5ch", "padding: 1em 1lh", "margin: var(--a, 3px)", "--a: 7px",
        "width: calc(sibling-index() * 5px)", "font-family: monospace", "display: inherit", "display: flex", "display: contents", "display: none", "float: left", "position: absolute",
        "writing-mode: vertical-rl", "direction: rtl", "margin-inline-start: 4px", "margin-left: 2px", "zoom: 1.5", "container-type: inline-size", "width: 50cqw", "text-emphasis: dot",
        "all: unset", "font: inherit", "width: inherit; border: 1px solid", "text-align: -webkit-center", "height: attr(data-h type(<length>), 9px)", "color: currentcolor", "border-collapse: collapse", "font-size: revert",
        "display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 2", "text-indent: 2rem", "overflow: hidden", "font-size: 20px",
    ];

    private static readonly string[] SharedComputedValuesSelectors = ["td", "tr", "p", "b", ".x", "tr:nth-child(odd) td", "td > b", "table", "div", "[lang=ja] *", "p + p", "*"];

    private static string[] SharedComputedValuesTokens => [.. Enumerable.Range(0, SharedComputedValuesDeclarations.Length).Select(static i => ((char)(' ' + i)).ToString())];

    [FuzzTarget("webplatform-shared-computed-values")]
    [FuzzSeedSource(nameof(GetSharedComputedValuesSeeds))]
    [FuzzDictionary(nameof(SharedComputedValuesTokens))]
    public static void SharedComputedValues(string input)
    {
        if (input.Length > SharedComputedValuesMaxLength)
        {
            input = input[..SharedComputedValuesMaxLength];
        }

        if (input.Length == 0)
            return;

        // The first character is the number of rules, each one a selector and a declaration
        var position = 1;
        var html = new StringBuilder("<!DOCTYPE html><style>");
        for (var count = Index(input[0], 8); count > 0 && position + 1 < input.Length; count--, position += 2)
        {
            html.Append(SharedComputedValuesSelectors[Index(input[position], SharedComputedValuesSelectors.Length)]).Append(" { ")
                .Append(SharedComputedValuesDeclarations[Index(input[position + 1], SharedComputedValuesDeclarations.Length)]).Append(" } ");
        }

        html.Append("</style><table>");
        html.Insert(html.Length, "<tr><td>a <b>b</b></td><td class=x>c</td></tr>", 4);
        html.Append("</table><div>");
        html.Insert(html.Length, "<p>d <b>e</b></p>", 4);
        html.Append("</div>");

        var previousStyles = StyleEngine.VerifyInvalidations;
        StyleEngine.VerifyInvalidations = true;
        try
        {
            using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, Viewport = new ViewportOptions { Width = 400, Height = 300 } });
            var document = context.Navigate("https://example.com/", _ => html.ToString());
            var elements = document.Body!.QuerySelectorAll("*").Cast<Element>().ToArray();
            FuzzAssert.True(elements.Length >= SharedComputedValuesElementCount, "the document has the repeated elements");
            VerifySharedComputedValues(document);
            for (; position + 2 < input.Length; position += 3)
            {
                var element = elements[Index(input[position], elements.Length)];
                var value = input[position + 2];
                switch (Index(input[position + 1], 7))
                {
                    case 0 or 1:
                        element.SetAttribute("style", SharedComputedValuesDeclarations[Index(value, SharedComputedValuesDeclarations.Length)]);
                        break;
                    case 2:
                        element.SetAttribute("class", Index(value, 2) == 0 ? "x" : "");
                        break;
                    case 3:
                        element.SetAttribute("lang", Index(value, 2) == 0 ? "ja" : "en");
                        break;
                    case 4:
                        element.SetAttribute("data-h", Index(value, 40).ToString(CultureInfo.InvariantCulture) + "px");
                        break;
                    case 5:
                        element.Remove();
                        break;
                    case 6 when elements[Index(value, elements.Length)] is var other && !element.Contains(other):
                        other.Append(element);
                        break;
                }

                VerifySharedComputedValues(document);
            }
        }
        finally
        {
            StyleEngine.VerifyInvalidations = previousStyles;
        }

        static int Index(char value, int count) => (int)((uint)(value - ' ') % (uint)count);
    }

    private static void VerifySharedComputedValues(Document document)
    {
        document.GetLayoutEngine().EnsureLayout();
        var engine = document.GetStyleEngine();
        foreach (var node in document.QuerySelectorAll("*"))
        {
            var element = (Element)node;
            var style = engine.GetStyle(element);
            if (style.ValueSource is null)
                continue;

            var expected = new ComputedStyle(engine, element, pseudoElement: null, style.Parent, style.InitialCascade, cascadedShared: true);
            foreach (var entry in CssPropertyRegistry.Entries)
            {
                FuzzAssert.Equal(expected.GetComputedValue(entry.Name), style.GetComputedValue(entry.Name), entry.Name);
            }

            FuzzAssert.Equal(expected.FontSize, style.FontSize, "the font size");
            FuzzAssert.Equal(expected.LineHeight, style.LineHeight, "the line height");
            FuzzAssert.Equal(expected.IsLegacyLineClampBox, style.IsLegacyLineClampBox, "the legacy line clamp");
            FuzzAssert.Equal(expected.Layout.Box, style.Layout.Box, "the box model");
            FuzzAssert.Equal(expected.Layout.Text, style.Layout.Text, "the text properties");
            FuzzAssert.Equal(expected.Layout.Fragmentation, style.Layout.Fragmentation, "the fragmentation properties");
            FuzzAssert.Equal(GetFontValues(expected.Layout.Font), GetFontValues(style.Layout.Font), "the font properties");
            FuzzAssert.True(expected.Layout.Font.Families.AsSpan().SequenceEqual(style.Layout.Font.Families), "the font families");
        }
    }

    private static (double Weight, double Width, FontStyle Style, FontSizeAdjust SizeAdjust, FontKerning Kerning, FontSynthesis Synthesis, bool OpticalSizing, string FeatureSettings, string VariationSettings) GetFontValues(FontLayoutStyle font)
        => (font.Weight, font.Width, font.Style, font.SizeAdjust, font.Kerning, font.Synthesis, font.OpticalSizing, font.FeatureSettings, font.VariationSettings);

    private static IEnumerable<string> GetSharedComputedValuesSeeds()
    {
        yield return " ";

        // Each declaration for the cells and for the paragraphs, then for the style attribute of an element
        for (var i = 0; i < SharedComputedValuesDeclarations.Length; i++)
        {
            var declaration = (char)(' ' + i);
            yield return "\"" + " " + declaration + "\"" + declaration;
            yield return "!" + "#" + declaration + "! " + declaration + "%\" " + "(& " + "*# " + "+$%";
        }
    }
}
