using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the search of the anchor elements: each byte of the input adds an element to the document (an anchor in the flow, an
/// absolutely positioned box that is an anchor, uses one, or both, a container of the next elements, a shadow tree...). Each box uses
/// the same anchor whether the layout reads all the candidates for each box, or keeps the acceptable ones for the boxes of a
/// containing block, also once a part of the document is changed.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int AnchorCandidatesMaxLength = 128;

    [FuzzTarget("webplatform-anchor-candidates", MaxLength = AnchorCandidatesMaxLength)]
    [FuzzSeedSource(nameof(GetAnchorCandidatesSeeds))]
    internal static void AnchorCandidates(ReadOnlySpan<byte> data)
    {
        const string Style = """
            <style>
              b { display: block; height: 7px }
              i { position: absolute; width: 20px; height: 5px }
              .a { anchor-name: --a }
              .b { anchor-name: --b, --a }
              .t { position-anchor: --a; top: anchor(bottom, 1px); left: anchor(--b right, 2px) }
              .o { position-try-fallbacks: flip-block, flip-inline }
              .r { position: relative; padding-top: 3px }
              .p { position: absolute; top: 11px; left: 13px; width: 90px }
              .s { anchor-scope: --a }
              .v { content-visibility: hidden }
              .f { position: fixed }
            </style>
            """;
        string[] items =
        [
            "<b class=a></b>", "<b class=b></b>", "<i class=a></i>", "<i class=b style='top: 40px'></i>", "<i class=t></i>", "<i class='t a'></i>",
            "<i class='t b o'></i>", "<i class='t f a'></i>", "<div class=r>", "<div class=p>", "<div class=s>", "<div class=v>", "<div class='r s a'>", "</div>",
            "<div><template shadowrootmode=open><style>i { position: absolute; width: 9px; height: 3px; position-anchor: --a; top: anchor(bottom, 5px) } b { display: block; height: 4px; anchor-name: --a }</style><b></b><i></i><slot></slot></template>",
            "<span class='r a'>text",
        ];

        var html = new StringBuilder(Style);
        foreach (var value in data)
        {
            // The high bits repeat the element, for the lists of anchors to be long enough
            html.Insert(html.Length, items[value & 15], ((value >> 4) & 7) + 1);
        }

        using var expectedContext = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance });
        using var actualContext = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance });
        var expected = expectedContext.Navigate("https://example.com/", _ => html.ToString());
        var actual = actualContext.Navigate("https://example.com/", _ => html.ToString());
        expected.GetLayoutEngine().MaxAnchorCandidatesReadForEachBox = int.MaxValue;
        actual.GetLayoutEngine().MaxAnchorCandidatesReadForEachBox = 0;
        Compare("");

        var changed = data.Length == 0 ? 0 : data[^1];
        foreach (var document in new[] { expected, actual })
        {
            var elements = document.QuerySelectorAll("b, i, div").OfType<HtmlElement>().ToArray();
            if (elements.Length > 0)
            {
                elements[changed % elements.Length].Style.CssText = "anchor-name: none; position: static";
                elements[(changed * 7) % elements.Length].InnerHtml = "<b class=a></b><i class='t a'></i>";
            }
        }

        Compare(" once the document is changed");

        void Compare(string suffix)
        {
            var expectedText = GetGeometry(expected);
            var actualText = GetGeometry(actual);
            FuzzAssert.Equal(expectedText, actualText, $"the anchors differ{suffix}: {html}");
        }

        static string GetGeometry(Document document)
        {
            var result = new StringBuilder();
            foreach (var element in document.QuerySelectorAll("i, div").OfType<Element>())
            {
                Append(element);
                if (element.ShadowRoot?.QuerySelector("i") is { } inner)
                {
                    Append(inner);
                }
            }

            return result.ToString();

            void Append(Element element)
            {
                var rect = element.GetBoundingClientRect();
                result.AppendLine(CultureInfo.InvariantCulture, $"{rect.X},{rect.Y} {rect.Width}x{rect.Height}");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAnchorCandidatesSeeds()
    {
        yield return ("anchor-candidates-chain", [0x75, 0x75, 0x75, 0x75, 0x75, 0x04]);
        yield return ("anchor-candidates-options", [0x03, 0x76, 0x76, 0x76, 0x74]);
        yield return ("anchor-candidates-containers", [0x08, 0x70, 0x74, 0x09, 0x71, 0x75, 0x0D, 0x74, 0x0D, 0x74]);
        yield return ("anchor-candidates-later-anchors", [0x74, 0x72, 0x74, 0x73, 0x09, 0x70, 0x0D, 0x04]);
        yield return ("anchor-candidates-scopes", [0x0C, 0x75, 0x0A, 0x72, 0x75, 0x0D, 0x74, 0x0D, 0x74]);
        yield return ("anchor-candidates-skipped", [0x0B, 0x70, 0x75, 0x0D, 0x74, 0x0B, 0x75]);
        yield return ("anchor-candidates-shadow-trees", [0x0E, 0x70, 0x0D, 0x0E, 0x75, 0x0D, 0x74]);
        yield return ("anchor-candidates-inline-containers", [0x0F, 0x72, 0x75, 0x08, 0x77, 0x74]);
    }
}
