using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Formatting;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the minified HTML: when the markup of a document with all its tags is parsed to the same document, so is the
/// minified markup, in quirks mode and in no-quirks mode. The whitespace that the minifier removes changes the document, so the
/// two markups are also compared after its removal: with and without the optional tags.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int HtmlMinifyMaxLength = 1024;

    private static readonly HtmlMinifyFormatter AllTagsFormatter = new()
    {
        RemoveComments = false,
        CollapseWhitespace = false,
        TrimTrailingWhitespaceInPreformattedText = false,
        OmitOptionalTags = false,
        RemoveAttributeQuotes = false,
        RemoveScriptTypeAttribute = false,
    };

    private static readonly HtmlMinifyFormatter SameTreeMinifyFormatter = new()
    {
        RemoveComments = false,
        CollapseWhitespace = false,
        TrimTrailingWhitespaceInPreformattedText = false,
        RemoveScriptTypeAttribute = false,
    };

    private static string[] HtmlMinifyTokens =>
    [
        "<!DOCTYPE html>", "<!DOCTYPE html PUBLIC \"-//W3C//DTD HTML 3.2//EN\">",
        .. from name in new[]
           {
               "html", "head", "body", "p", "div", "span", "b", "a", "label", "ul", "li", "dl", "dt", "dd", "ruby", "rt", "rp", "rtc", "select", "datalist", "optgroup",
               "option", "table", "caption", "colgroup", "col", "thead", "tbody", "tfoot", "tr", "td", "th", "template", "script", "title", "pre", "textarea",
               "listing", "form", "button", "noscript", "object", "h1", "svg", "foreignObject", "my-element",
           }
           from tag in new[] { "<" + name + ">", "</" + name + ">" }
           select tag,
        "<hr>", "<br>", "<!--c-->", "<?a b?>", " ", "\n", "&#13;", "x", " style=float:left", " style=position:absolute", " a='\"'", " a=/",
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetHtmlMinifySeeds()
    {
        foreach (var (name, data) in GetSeeds("html"))
        {
            if (data.Length <= HtmlMinifyMaxLength)
                yield return (name, data);
        }

        var inputs = new[]
        {
            "<!DOCTYPE html><label><p>one</p></label>two<b><p>three</p></b>four<div><p>five</p></div>",
            "<p>one</p><table><tr><td>two</td></tr></table>",
            "<!DOCTYPE html PUBLIC \"-//W3C//DTD HTML 3.2//EN\"><p>one<table><caption>c</caption><script></script><tr><td>two</td></tr></table>",
            "<!DOCTYPE html><ul><li><dd>one</dd></li><li><p>two</p></li></ul><dl><dt>a</dt><dd><li>b</li></dd><dd>c</dd></dl>",
            "<!DOCTYPE html><div><optgroup>a</optgroup><optgroup>b</optgroup><option>c</option><hr><option>d</option></div><select><option>e</option><hr><optgroup><option>f</option></optgroup><optgroup></optgroup></select>",
            "<!DOCTYPE html><div><rt>a</rt><rt>b</rt></div><ruby>c<rt><p>d</p></rt><rp>e</rp></ruby>",
            "<!DOCTYPE html><textarea>\n\nx</textarea><pre>\n\ny</pre><listing>\n \n</listing>",
            "<!DOCTYPE html><template><colgroup><col></colgroup><tbody><tr><td>a</td></tr></tbody></template><table><colgroup><col></colgroup><template></template></table>",
            "<!DOCTYPE html><html><?a b?><body><p>c <span style=position:absolute>d</span> e</p></body><!--f--></html><!--g-->",
        };
        for (var i = 0; i < inputs.Length; i++)
        {
            yield return ($"minify-{i}.html", Encoding.UTF8.GetBytes(inputs[i]));
        }
    }

    [FuzzTarget("webplatform-html-minify", MaxLength = HtmlMinifyMaxLength)]
    [FuzzSeedSource(nameof(GetHtmlMinifySeeds))]
    [FuzzDictionary(nameof(HtmlMinifyTokens))]
    public static void HtmlMinify(string input)
    {
        // The parser clones the selected options into the selectedcontent elements: parsing the markup of the clones clones them again
        if (input.Length > HtmlMinifyMaxLength || input.Contains("selectedcontent", StringComparison.OrdinalIgnoreCase))
            return;

        var document = HtmlDocumentParser.ParseDocument(input);

        // The markup cannot express every document (see the webplatform-html target)
        var markup = document.ToHtml(AllTagsFormatter);
        if (IsSameDocument(document, HtmlDocumentParser.ParseDocument(markup)))
        {
            var minified = document.ToHtml(SameTreeMinifyFormatter);
            FuzzAssert.True(IsSameDocument(document, HtmlDocumentParser.ParseDocument(minified)), $"The minified markup is not parsed to the same document:{Environment.NewLine}{FuzzAssert.Format(markup)}{Environment.NewLine}{FuzzAssert.Format(minified)}");
        }

        var withTags = document.ToHtml(new HtmlMinifyFormatter { OmitOptionalTags = false });
        var withTagsDocument = HtmlDocumentParser.ParseDocument(withTags);
        if (withTagsDocument.ToHtml(AllTagsFormatter) == document.ToHtml(new HtmlMinifyFormatter { OmitOptionalTags = false, RemoveAttributeQuotes = false, RemoveScriptTypeAttribute = true }))
        {
            var withoutTags = document.ToHtml(new HtmlMinifyFormatter());
            FuzzAssert.True(IsSameDocument(withTagsDocument, HtmlDocumentParser.ParseDocument(withoutTags)), $"The markup without the optional tags is not parsed to the same document:{Environment.NewLine}{FuzzAssert.Format(withTags)}{Environment.NewLine}{FuzzAssert.Format(withoutTags)}");
        }

        // The serialization is compared too: isEqualNode() does not compare the contents of the templates
        static bool IsSameDocument(Document document, Document other) => document.CompatMode == other.CompatMode && document.IsEqualNode(other) && document.ToHtml(AllTagsFormatter) == other.ToHtml(AllTagsFormatter);
    }

    private static readonly HtmlFormatter[] NoScriptFormatters =
    [
        new HtmlMinifyFormatter(),
        new HtmlMinifyFormatter { StyleElementFormatter = new CssMinifyFormatter() },
        new HtmlPrettyFormatter { StyleElementFormatter = new CssPrettyFormatter() },
    ];

    private static string[] NoScriptTokens =>
    [
        "</noscript>", "</noscript", "\\3c/noscript>", "\\3c ", "\\00003c", "&lt;/noscript>", "<!--", "-->", "/*", "*/", "<style>", "</style>", "a{content:\"", "\"}", "url(",
        "@import \"", "@namespace \"", "<template>", "</template>", "<svg>", "<iframe>", "</iframe>", "<p title=\"", "\">", "<noscript>",
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetNoScriptSeeds()
    {
        var inputs = new[]
        {
            "<style>a::after { content: \"\\3c/noscript>\\3cimg src=x>\" }</style>",
            "<div><style>a { background: url(\"\\3c/NOSCRIPT >\") }</style></div>",
            "<style>/*</noscript>*/ a { color: red }</style>",
            "<!--</noscript>--><p>a</p>",
            "<template><!--</noscript>--></template><svg><!--</noscript>--></svg>",
            "<p title=\"</noscript>\">a</p><iframe></noscript></iframe>",
        };
        for (var i = 0; i < inputs.Length; i++)
        {
            yield return ($"noscript-{i}.html", Encoding.UTF8.GetBytes(inputs[i]));
        }
    }

    /// <summary>
    /// The content of a <c>noscript</c> element, read as elements, is read as a text that ends at the first end tag when
    /// scripting is enabled: the formatters must not add or remove an end tag.
    /// </summary>
    [FuzzTarget("webplatform-html-format-noscript", MaxLength = HtmlMinifyMaxLength)]
    [FuzzSeedSource(nameof(GetNoScriptSeeds))]
    [FuzzDictionary(nameof(NoScriptTokens))]
    public static void HtmlFormatNoScript(string input)
    {
        if (input.Length > HtmlMinifyMaxLength)
            return;

        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><body><noscript>" + input + "</noscript>");
        foreach (var element in document.QuerySelectorAll("noscript"))
        {
            // The content of a noscript element of SVG or MathML is always read as elements
            if (element is not HtmlElement)
                continue;

            var expected = CountEndTags(element.ToHtml(HtmlFormatter.Default));
            foreach (var formatter in NoScriptFormatters)
            {
                var html = element.ToHtml(formatter);
                FuzzAssert.Equal(expected, CountEndTags(html), $"The formatter changes the end tags of the noscript element: {FuzzAssert.Format(html)}");
            }
        }

        static int CountEndTags(string html)
        {
            var count = 0;
            for (var index = 0; (index = html.IndexOf("</noscript", index, StringComparison.OrdinalIgnoreCase)) >= 0; index++)
            {
                count++;
            }

            return count;
        }
    }
}
