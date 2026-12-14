using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the style sheets of the trees (<c>document.styleSheets</c> and <c>shadowRoot.styleSheets</c>), whose owner
/// nodes are cached until a node is inserted or removed: each pair of characters of the input is an operation and an
/// operand, which picks a node or a parent. The operations create a style element (<c>s</c>), an SVG style element
/// (<c>v</c>), a link element (<c>l</c>), an xml-stylesheet processing instruction (<c>p</c>) or a div (<c>d</c>) and insert
/// it, attach a shadow root to a div (<c>h</c>), remove a node (<c>r</c>), insert it elsewhere (<c>m</c>), move it with
/// <c>moveBefore()</c> (<c>M</c>), adopt it into the other document (<c>a</c>), change the text (<c>t</c>) or the type
/// (<c>x</c>) of a style element, change the href of a link (<c>u</c>), or run the event loop that loads the style sheets of
/// the links and of the processing instructions (<c>w</c>). After each operation, the style sheets of each document and
/// shadow root are compared with the ones of the elements of the tree, walked in tree order.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int StyleSheetListMaxLength = 256;

    private static string[] StyleSheetListTokens => ["s", "v", "l", "p", "d", "h", "r", "m", "M", "a", "t", "x", "u", "w", "s0", "d0h0", "w0"];

    [FuzzTarget("webplatform-style-sheet-list")]
    [FuzzSeedSource(nameof(GetStyleSheetListSeeds))]
    [FuzzDictionary(nameof(StyleSheetListTokens))]
    public static void StyleSheetLists(string input)
    {
        if (input.Length > StyleSheetListMaxLength)
        {
            input = input[..StyleSheetListMaxLength];
        }

        using var context = new BrowsingContext(new BrowsingContextOptions { TimeProvider = FrozenTimeProvider.Instance, DocumentLoader = new StyleSheetListLoader() });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><html><head></head><body><style>a {}</style></body></html>");
        context.EventLoop.RunUntilIdle();
        var other = document.Implementation.CreateHtmlDocument("other");
        Document[] documents = [document, other];
        var roots = new List<Node> { document, other };
        var nodes = new List<Node> { document.Body!, document.Head!, other.Body!, other.Head! };
        var counter = 0;
        for (var i = 0; i + 1 < input.Length; i += 2)
        {
            var operand = input[i + 1];
            var node = nodes[operand % nodes.Count];
            var parentIndex = operand % (roots.Count + nodes.Count);
            var parent = parentIndex < roots.Count ? roots[parentIndex] : nodes[parentIndex - roots.Count];
            var ownerDocument = parent as Document ?? parent.OwnerDocument!;
            try
            {
                switch (input[i])
                {
                    case 's':
                        var style = ownerDocument.CreateElement("style");
                        style.TextContent = "s" + (counter++).ToString(CultureInfo.InvariantCulture) + " {}";
                        Insert(parent, style, node);
                        break;
                    case 'v':
                        var svgStyle = ownerDocument.CreateElementNS(Namespaces.Svg, "style");
                        svgStyle.TextContent = "v" + (counter++).ToString(CultureInfo.InvariantCulture) + " {}";
                        Insert(parent, svgStyle, node);
                        break;
                    case 'l':
                        var link = ownerDocument.CreateElement("link");
                        link.SetAttribute("rel", "stylesheet");
                        link.SetAttribute("href", "l" + (counter++).ToString(CultureInfo.InvariantCulture) + ".css");
                        Insert(parent, link, node);
                        break;
                    case 'p':
                        Insert(parent, ownerDocument.CreateProcessingInstruction("xml-stylesheet", "href=\"p" + (counter++).ToString(CultureInfo.InvariantCulture) + ".css\""), node);
                        break;
                    case 'd':
                        Insert(parent, ownerDocument.CreateElement("div"), node);
                        break;
                    case 'h' when node is HtmlElement { LocalName: "div", ShadowRoot: null } host:
                        roots.Add(host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open }));
                        break;
                    case 'r':
                        node.ParentNode?.RemoveChild(node);
                        break;
                    case 'm':
                        parent.InsertBefore(node, parent.FirstChild);
                        break;
                    case 'M':
                        if (parent is Element parentElement)
                        {
                            parentElement.MoveBefore(node, parentElement.FirstChild);
                        }

                        break;
                    case 'a':
                        documents[ReferenceEquals(node.OwnerDocument, document) ? 1 : 0].AdoptNode(node);
                        break;
                    case 't' when node is Element { LocalName: "style" }:
                        node.TextContent = "t" + (counter++).ToString(CultureInfo.InvariantCulture) + " {}";
                        break;
                    case 'x' when node is Element { LocalName: "style" } styleElement:
                        if (styleElement.HasAttribute("type"))
                        {
                            styleElement.RemoveAttribute("type");
                        }
                        else
                        {
                            styleElement.SetAttribute("type", "text/plain");
                        }

                        break;
                    case 'u' when node is HtmlLinkElement linkElement:
                        linkElement.SetAttribute("href", "u" + (counter++).ToString(CultureInfo.InvariantCulture) + ".css");
                        break;
                    case 'w':
                        context.EventLoop.RunUntilIdle();
                        break;
                }
            }
            catch (DomException)
            {
                // The insertion was not valid (e.g. a node inserted in itself, or a second element in a document)
            }

            AssertStyleSheetLists(roots, readListFirst: (i & 2) == 0);
        }

        context.EventLoop.RunUntilIdle();
        AssertStyleSheetLists(roots, readListFirst: true);

        void Insert(Node parent, Node child, Node referenceNode)
        {
            parent.InsertBefore(child, ReferenceEquals(referenceNode.ParentNode, parent) ? referenceNode : null);
            nodes.Add(child);
        }
    }

    /// <summary>Compares the style sheets of each tree with the ones of the nodes of the tree, in tree order (https://drafts.csswg.org/cssom/#documentorshadowroot-document-or-shadow-root-css-style-sheets).</summary>
    private static void AssertStyleSheetLists(List<Node> roots, bool readListFirst)
    {
        for (var i = 0; i < roots.Count; i++)
        {
            var root = roots[i];
            var list = root switch
            {
                Document document => document.StyleSheets,
                ShadowRoot shadowRoot => shadowRoot.StyleSheets,
                _ => throw new InvalidOperationException("Unexpected root"),
            };

            List<CssStyleSheet>? actual = readListFirst ? [.. list] : null;
            var expected = new List<CssStyleSheet>();
            if (root is Document { LinkHeaderStyleSheets: { } linkHeaderStyleSheets })
            {
                expected.AddRange(linkHeaderStyleSheets.OfType<CssStyleSheet>());
            }

            for (var node = root.FirstChild; node is not null; node = NextInTreeOrder(root, node))
            {
                var sheet = node switch
                {
                    HtmlStyleElement style => style.Sheet,
                    SvgStyleElement style => style.Sheet,
                    HtmlLinkElement link => link.Sheet,
                    ProcessingInstruction processingInstruction => processingInstruction.Sheet,
                    _ => null,
                };

                if (sheet is not null)
                {
                    expected.Add(sheet);
                }
            }

            actual ??= [.. list];
            FuzzAssert.Equal(expected.Count, (int)list.Length, $"The length of the style sheets of the tree {i.ToString(CultureInfo.InvariantCulture)}");
            FuzzAssert.True(expected.SequenceEqual(actual), $"The style sheets of the tree {i.ToString(CultureInfo.InvariantCulture)} are [{Describe(actual)}] instead of [{Describe(expected)}]");
        }

        static Node? NextInTreeOrder(Node root, Node node)
        {
            if (node.FirstChild is { } child)
                return child;

            while (!ReferenceEquals(node, root))
            {
                if (node.NextSibling is { } sibling)
                    return sibling;

                node = node.ParentNode!;
            }

            return null;
        }

        static string Describe(List<CssStyleSheet> sheets) => string.Join(", ", sheets.Select(sheet => sheet.Href ?? (sheet.CssRules.Length > 0 ? sheet.CssRules[0].CssText : "")));
    }

    /// <summary>Serves a style sheet for every URL (the links and the xml-stylesheet processing instructions).</summary>
    private sealed class StyleSheetListLoader : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken) => ValueTask.FromResult<DocumentResource?>(DocumentResource.Create("p { color: green }", "text/css"));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetStyleSheetListSeeds()
    {
        string[] values =
        [
            "s0s1v0l0p0d0w0",
            "d0h4s5v5l5w0t5x5",
            "s0s0s0m3r4s1t3x3x3",
            "d0d1h4h5s6s7m8M8a6a7w0",
            "p\u0000s\u0002l\u0003w0p\u0000r\u0004r\u0005w0",
            "d0h4d4h7s8l8p8w0a4w0s4a4t9u9w0",
            "s0d0h5s6a5s6a5s6",
            "l0l1l2w0u4u5r4M6w0x3",
            "d0d4d5d6s7v8h4h5h6m7m8M7r6w0",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("style-sheet-list-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
