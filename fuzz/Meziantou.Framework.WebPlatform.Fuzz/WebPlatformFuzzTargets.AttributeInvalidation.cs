using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the invalidation of the styles and of the boxes after the attribute changes (see
/// <c>StyleEngine.IsSelectorOnlyAttribute</c>): each group of 3 characters of the input sets an attribute of an element of a
/// document whose style sheet references the attributes (attribute selectors, <c>:has()</c>, sibling combinators, generated
/// content, <c>attr()</c>), or removes it, then lays out the document. The kept styles and the patched box trees are verified
/// (<see cref="StyleEngine.VerifyInvalidations"/>, <see cref="LayoutEngine.VerifyIncrementalLayout"/>), and at the end the
/// computed styles and the layout are compared with the ones of a new document parsed from the serialization of the document.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int AttributeInvalidationMaxLength = 192;

    private const string AttributeInvalidationStyleSheet = """
        [title] { color: green } [title=big] { font-size: 30px } [role=button]::after { content: 'b' } p::before { content: attr(title) }
        [aria-expanded=true] + p { margin-left: 10px } div:has([role=option]) { border: 1px solid } [data-state=open] > p { display: none }
        [tabindex] { outline: 1px solid } [lang|=en] { width: 50% } [dir=rtl] span { float: right } .x { display: flex }
        [draggable=true] ~ p { padding: 2px } [itemscope] p:first-child { content: attr(data-state) } span[translate=no] { display: block }
        """;

    private const string AttributeInvalidationBody = "<div id=e0><p id=e1>a <span id=e2>b</span></p><p id=e3>c</p></div><div id=e4><span id=e5>d</span><p id=e6>e</p></div><link id=e7><style id=e8></style>";

    private const int AttributeInvalidationElementCount = 9;

    private static readonly string[] AttributeInvalidationNames = ["title", "role", "tabindex", "data-state", "aria-expanded", "translate", "itemscope", "draggable", "lang", "dir", "hidden", "class", "alt"];

    /// <summary>The values of the attributes; the index after the last one removes the attribute.</summary>
    private static readonly string[] AttributeInvalidationValues = ["", "a", "big", "button", "option", "true", "open", "en", "rtl", "no", "x"];

    private static readonly string[] AttributeInvalidationProperties = ["color", "font-size", "display", "margin-left", "border-top-width", "width", "float", "padding-top", "outline-style"];

    private static string[] AttributeInvalidationTokens => [.. Enumerable.Range(0, 13).Select(static i => ((char)('a' + i)).ToString())];

    [FuzzTarget("webplatform-attribute-invalidation")]
    [FuzzSeedSource(nameof(GetAttributeInvalidationSeeds))]
    [FuzzDictionary(nameof(AttributeInvalidationTokens))]
    public static void AttributeInvalidation(string input)
    {
        if (input.Length > AttributeInvalidationMaxLength)
        {
            input = input[..AttributeInvalidationMaxLength];
        }

        var previousStyles = StyleEngine.VerifyInvalidations;
        var previousLayout = LayoutEngine.VerifyIncrementalLayout;
        StyleEngine.VerifyInvalidations = true;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, Viewport = new ViewportOptions { Width = 400, Height = 300 } });
            var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>" + AttributeInvalidationStyleSheet + "</style>" + AttributeInvalidationBody);
            var layoutEngine = document.GetLayoutEngine();
            layoutEngine.EnsureLayout();
            for (var i = 0; i + 2 < input.Length; i += 3)
            {
                var element = document.GetElementById("e" + Index(input[i], AttributeInvalidationElementCount).ToString(CultureInfo.InvariantCulture))!;
                var name = AttributeInvalidationNames[Index(input[i + 1], AttributeInvalidationNames.Length)];
                var value = Index(input[i + 2], AttributeInvalidationValues.Length + 1);
                if (value < AttributeInvalidationValues.Length)
                {
                    element.SetAttribute(name, AttributeInvalidationValues[value]);
                }
                else
                {
                    element.RemoveAttribute(name);
                }

                // (the styles and the boxes are verified when they are updated)
                layoutEngine.EnsureLayout();
            }

            // The styles and the layout are the ones of a new document
            using var expectedContext = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, Viewport = new ViewportOptions { Width = 400, Height = 300 } });
            var expected = expectedContext.Navigate("https://example.com/", _ => "<!DOCTYPE html>" + document.DocumentElement!.OuterHtml);
            for (var i = 0; i < AttributeInvalidationElementCount; i++)
            {
                var id = "e" + i.ToString(CultureInfo.InvariantCulture);
                var actualStyle = document.DefaultView!.GetComputedStyle(document.GetElementById(id)!);
                var expectedStyle = expected.DefaultView!.GetComputedStyle(expected.GetElementById(id)!);
                foreach (var property in AttributeInvalidationProperties)
                {
                    FuzzAssert.Equal(expectedStyle.GetPropertyValue(property), actualStyle.GetPropertyValue(property), $"The {property} of #{id} is not the one of a new document");
                }

                FuzzAssert.Equal(
                    expected.DefaultView!.GetComputedStyle(expected.GetElementById(id)!, "::before").GetPropertyValue("content"),
                    document.DefaultView!.GetComputedStyle(document.GetElementById(id)!, "::before").GetPropertyValue("content"),
                    $"The content of #{id}::before is not the one of a new document");
            }

            FuzzAssert.Equal(expected.GetLayoutEngine().Dump(), layoutEngine.Dump(), "The layout is not the layout of a new document");
        }
        finally
        {
            StyleEngine.VerifyInvalidations = previousStyles;
            LayoutEngine.VerifyIncrementalLayout = previousLayout;
        }

        static int Index(char value, int count) => (int)((uint)(value - 'a') % (uint)count);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAttributeInvalidationSeeds()
    {
        // (element, attribute, value) as indexes; the value index after the last value removes the attribute
        (int Element, int Attribute, int Value)[][] values =
        [
            // title and role: attribute selectors, :has(), generated content, attr()
            [(1, 0, 1), (1, 0, 2), (3, 0, 10), (3, 0, 11), (1, 0, 11)],
            [(2, 1, 3), (4, 1, 3), (3, 1, 3), (2, 1, 4), (5, 1, 4), (4, 1, 11), (3, 1, 11), (2, 1, 11)],

            // data-*, aria-*, tabindex, draggable, itemscope, translate: sibling combinators, child combinators, content of the element
            [(0, 3, 6), (1, 4, 5), (5, 7, 5), (4, 6, 0), (0, 3, 1), (1, 4, 11), (2, 5, 9), (1, 2, 0), (4, 6, 11)],

            // The attributes invalidated for the whole document (lang, dir, hidden, class, alt), and the title of link and style elements
            [(4, 8, 7), (4, 9, 8), (2, 10, 0), (0, 11, 10), (6, 12, 1), (7, 0, 1), (8, 0, 2), (4, 9, 11)],
            [(0, 11, 10), (0, 0, 2), (0, 11, 11), (1, 1, 3), (0, 0, 11)],
        ];
        for (var i = 0; i < values.Length; i++)
        {
            var text = new StringBuilder();
            foreach (var (element, attribute, value) in values[i])
            {
                text.Append((char)('a' + element)).Append((char)('a' + attribute)).Append((char)('a' + value));
            }

            yield return ("attribute-invalidation-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(text.ToString()));
        }
    }
}
