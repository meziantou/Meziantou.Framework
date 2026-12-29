using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Markdown;
using Meziantou.Framework.WebPlatform;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.HtmlToMarkdownFuzz;

/// <summary>
/// Converts HTML with options read from the first bytes of the input. Besides not throwing, the options that only change
/// how some constructs are written must agree with the default code path when the input has none of these constructs:
/// the CSS white-space handling without a white-space declaration, the span handling without a colspan or rowspan
/// attribute. The raw HTML of a complex table must be the only difference between the two table handlings. When no
/// option asks for the HTML of the input, the rendered Markdown must hold no element and no attribute of the input, and
/// its only raw HTML is the tags that the converter writes. When the unknown elements are passed through, the rendered
/// Markdown of the sanitized input must hold no other element than those of the sanitized input, and no event handler.
/// The Markdown is read with CommonMark, with the extended autolinks of GitHub Flavored Markdown and of Markdig, which
/// read a URL of the text through the backtick that starts a code span after it, and with the formulas, which a dollar of the
/// text can start.
/// </summary>
public static partial class HtmlToMarkdownFuzzTargets
{
    private static readonly MarkdownParseOptions[] ParseOptions =
    [
        MarkdownParseOptions.Default,
        MarkdownParseOptions.GitHubFlavored,
        new() { Extensions = MarkdownExtensions.MarkdigAutolinks },
        new() { Extensions = MarkdownExtensions.GitHubFlavored | MarkdownExtensions.Mathematics },
        new() { Extensions = MarkdownExtensions.PipeTables | MarkdownExtensions.TaskLists | MarkdownExtensions.Strikethrough | MarkdownExtensions.DefinitionLists | MarkdownExtensions.MarkdigAutolinks | MarkdownExtensions.Footnotes | MarkdownExtensions.Mathematics },
    ];

    private static readonly string[] Tokens =
    [
        "<sub>", "</sub>", "<sup>", "</sup>", "<u>", "</u>", "<kbd>", "</kbd>",
        "<video", "</video>", "<audio", "</audio>", "<iframe", "</iframe>", "<source", " src=", " title=", " controls",
        " style=", "white-space:", "white-space-collapse:", "pre", "pre-wrap", "pre-line", "break-spaces", "nowrap",
        "preserve", "preserve-breaks", "preserve-spaces", "collapse", "!important", "inherit",
        "<table>", "</table>", "<thead>", "<tbody>", "<tfoot>", "<tr>", "<th>", "<td>", " colspan=", " rowspan=", " align=",
        "<p>", "<div>", "<ul>", "<ol>", "<li>", "<pre>", "<code>", "<br>", "<blockquote>", "<h1>", "<h2>", "<hr>", "<dl>",
        "<dt>", "<dd>", "<mark>", "<a href=", "<img", " alt=", "<strong>", "<em>", "<del>", "<script>", "<span>",
        "<input type=checkbox checked>", "&lt;", "&gt;", "&#10;", "&#13;", "<details open ontoggle=x>", "<img src=x onerror=x>",
        "&nbsp;", "&amp;", "\t", "\n", "\r", "~", "^", "++", "`", "\\", "*", "_", "#", "1.", "|", "\"",
        "https://", "http://", "HTTP://", "ftp://", "www.", "mailto:", "tel:", "example.com/", ":", "//", "(", ")", "<object>",
        "$", "$$", "[", "](", "![", "[^1]", "a@example.com", "<o:p>", "<st1:place>", "<u [x](y)>",
    ];

    [FuzzTarget("html-to-markdown")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Convert(ReadOnlySpan<byte> data)
    {
        var options = ReadOptions(ref data);
        var html = FuzzText.Decode(data);

        string markdown;
        try
        {
            markdown = HtmlToMarkdown.Convert(html, options);
        }
        catch (ArgumentException)
        {
            // MaxElementCount: the parser recreates the open formatting elements in each paragraph
            return;
        }

        FuzzAssert.False(markdown.Length > 0 && (markdown[0] is '\n' or '\r' || markdown[^1] is '\n' or '\r'), "The Markdown starts or ends with a line break");

        if (!html.Contains("white-space", StringComparison.OrdinalIgnoreCase))
        {
            var other = HtmlToMarkdown.Convert(html, CopyOptions(options, o => o.UseCssWhiteSpace = !options.UseCssWhiteSpace));
            FuzzAssert.Equal(markdown, other, "UseCssWhiteSpace changes the Markdown of an input without white-space declaration");
        }

        if (!html.Contains("span", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var spanHandling in Enum.GetValues<TableSpanHandling>())
            {
                var other = HtmlToMarkdown.Convert(html, CopyOptions(options, o => o.TableSpanHandling = spanHandling));
                FuzzAssert.Equal(markdown, other, $"TableSpanHandling.{spanHandling} changes the Markdown of an input without span");
            }
        }

        if (options.UnknownElementHandling is not UnknownElementHandling.PassThrough
            && options.EmbeddedContentStyle is not EmbeddedContentStyle.Html
            && options.ComplexTableHandling is not ComplexTableHandling.Html)
        {
            AssertNoElementOfTheInput(html, markdown);
            AssertNoRawHtmlFromTheInput(html, markdown);
        }

        if (options.UnknownElementHandling is UnknownElementHandling.PassThrough)
        {
            AssertSanitizedHtmlStaysSafe(html, options);
        }

        var flatten = options.ComplexTableHandling is ComplexTableHandling.Flatten
            ? markdown
            : HtmlToMarkdown.Convert(html, CopyOptions(options, o => o.ComplexTableHandling = ComplexTableHandling.Flatten));
        var raw = options.ComplexTableHandling is ComplexTableHandling.Html
            ? markdown
            : HtmlToMarkdown.Convert(html, CopyOptions(options, o => o.ComplexTableHandling = ComplexTableHandling.Html));
        if (flatten != raw)
        {
            FuzzAssert.True(raw.Contains("<table", StringComparison.Ordinal), "ComplexTableHandling.Html changes the Markdown without writing a table as HTML");
        }
    }

    // The containers whose content can be an element written as raw HTML
    private static readonly string[] RawHtmlContainers =
    [
        "{0}", "<p>a {0} b</p>", "a<br>{0}<br>b", "<ul><li>{0}</li></ul>", "<ol><li>a<ul><li>b {0}</li></ul></li></ol>", "<blockquote>a {0}</blockquote>",
        "<h1>{0}</h1>", "<table><tr><td>{0}</td></tr></table>", "<dl><dt>{0}</dt><dd>{0}</dd></dl>",
    ];

    private static readonly string[] RawHtmlTags = ["x-a", "center", "mark"];

    // The characters that start a block, or that end a line, a cell, a code span or a tag
    private const string AttributeValueCharacters = "\n\n\n\r\t  ab1-*+#=~`:.)>|\\&;<\"'_";

    /// <summary>
    /// The attributes of an element passed through as raw HTML have the same value once the Markdown is rendered, whatever
    /// the block that holds the element. The first two bytes are the element and its container, and each other byte is a
    /// character of the value.
    /// </summary>
    [FuzzTarget("html-to-markdown-raw-html-attribute")]
    [FuzzSeedSource(nameof(GetRawHtmlAttributeSeeds))]
    internal static void RawHtmlAttribute(ReadOnlySpan<byte> data)
    {
        var tag = RawHtmlTags[FuzzReader.ReadByte(ref data) % RawHtmlTags.Length];
        var container = RawHtmlContainers[FuzzReader.ReadByte(ref data) % RawHtmlContainers.Length];
        var value = new StringBuilder();
        foreach (var b in data)
        {
            value.Append(AttributeValueCharacters[b % AttributeValueCharacters.Length]);
        }

        var attribute = value.Replace("&", "&amp;").Replace("\"", "&quot;").ToString();
        var document = HtmlDocumentParser.ParseDocument("<body>" + container.Replace("{0}", $"<{tag} title=\"{attribute}\">c</{tag}>", StringComparison.Ordinal) + "</body>");
        var expected = GetTitles(document);
        var markdown = HtmlToMarkdown.Convert(document);
        var rendered = MarkdownConverter.ToHtml(markdown, new MarkdownParseOptions { Extensions = MarkdownExtensions.GitHubFlavored | MarkdownExtensions.DefinitionLists });
        FuzzAssert.Equal(expected, GetTitles(HtmlDocumentParser.ParseDocument(rendered)), $"The attributes are not the same\nHTML: {document.Body!.InnerHtml}\nMarkdown: {markdown}\nRendered: {rendered}");

        static string GetTitles(Document document) => string.Join('\0', document.Descendants().OfType<Element>().Where(element => element.HasAttribute("title")).Select(element => element.LocalName + "=" + element.GetAttribute("title")));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRawHtmlAttributeSeeds()
    {
        for (var container = 0; container < RawHtmlContainers.Length; container++)
        {
            yield return ($"seed-{container:D4}", [(byte)container, (byte)container, .. "a\n- b\n\n# a\n  1. `|".Select(c => (byte)Math.Max(0, AttributeValueCharacters.IndexOf(c, StringComparison.Ordinal)))]);
        }
    }

    // The texts that Markdown reads as syntax, depending on what is around them, and the elements whose tags are around them
    private static readonly string[] RawHtmlTextTokens =
    [
        "a", "b", "1", " ", "  ", "\n", "\n", "\t", "&nbsp;", "é", "*", "**", "***", "_", "__", "~", "~~", "~~~", "`", "```", "$", "$$", "|", "-", "---", "+", "=", "===", "#", ".", ")", "(", ":", "::: ", "!", "@", "\"", "'", "/",
        "\\", "[", "]", "[x](javascript:alert(1))", "![x](y)", "[x][y]", "[x]: y", "[^1]", "[^1]: a", "[ ] ", "[x] ", "https://", "http:", "//", "ftp://", "mailto:", "tel:", "www.", "example.com", "a@example.com", "|-|-|", "| a | b |",
        "&lt;", "&gt;", "&lt;u&gt;", "&lt;https://a.example&gt;", "&lt;!--", "&amp;", "&amp;lt;", "&amp;#42;", "1. ", "2) ", "- ", "* ", "+ ", "# ", "&gt; ", ":   ", "~   ", "***\n", "* * *", "_ _ _", "+---+",
        "<b>", "</b>", "<i>", "</i>", "<a href=\"/a_b\">", "</a>", "<img src=\"i*.png\" alt=\"[x](y)\">", "<span title=\"`*[x](y)|$\n\">", "</span>", "<o:p>", "</o:p>", "<st1:place>", "<b[x](y)>", "<b [x](y) c=d>", "<b @c=\"[x](y)\">", "<!-- c -->", "<!--\n-->",
        "==", "++", "^", "^^", "^^^ ", "\"\"", "::", "{", "}", "{#id .c}", "{a=b}", "{{ a }}", "a. ", "iv) ",
    ];

    // The text of an element written as raw HTML is not syntax for the extensions of Markdig either
    private static readonly MarkdownParseOptions[] RawHtmlTextParseOptions = [.. ParseOptions, new() { Extensions = MarkdownExtensions.Advanced }];

    /// <summary>
    /// The content of an element passed through as raw HTML is the same once the Markdown is rendered, whatever the block that
    /// holds the element: its text, and the elements that it holds. No text becomes a link, an image or another element. The
    /// first two bytes are the element and its container, and each other byte is a text or a tag of <see cref="RawHtmlTextTokens"/>.
    /// </summary>
    [FuzzTarget("html-to-markdown-raw-html-text")]
    [FuzzSeedSource(nameof(GetRawHtmlTextSeeds))]
    internal static void RawHtmlText(ReadOnlySpan<byte> data)
    {
        var tag = RawHtmlTags[FuzzReader.ReadByte(ref data) % RawHtmlTags.Length];
        var container = RawHtmlContainers[FuzzReader.ReadByte(ref data) % RawHtmlContainers.Length];
        var content = new StringBuilder();
        var openTags = new Stack<string>();
        foreach (var b in data)
        {
            // The parser would move the elements that are not closed, or a link in a link, out of their parent
            var token = RawHtmlTextTokens[b % RawHtmlTextTokens.Length];
            if (token is ['<', '/', ..])
            {
                if (openTags.Count == 0 || token != $"</{openTags.Peek()}>")
                    continue;

                openTags.Pop();
            }
            else if (token is ['<', not '!', ..] && !token.StartsWith("<img", StringComparison.Ordinal))
            {
                var name = token[1..token.IndexOfAny([' ', '>'])];
                if (openTags.Contains(name))
                    continue;

                openTags.Push(name);
            }
            else if (token.Contains('@', StringComparison.Ordinal) && openTags.Contains("a"))
            {
                // GitHub Flavored Markdown links the email addresses of any text, even in a link
                continue;
            }

            content.Append(token);
        }

        while (openTags.TryPop(out var name))
        {
            content.Append("</").Append(name).Append('>');
        }

        var document = HtmlDocumentParser.ParseDocument("<body>" + container.Replace("{0}", $"<{tag}>{content}</{tag}>", StringComparison.Ordinal) + "</body>");
        var expected = ReadContent(document);
        var markdown = HtmlToMarkdown.Convert(document);
        foreach (var parseOptions in RawHtmlTextParseOptions)
        {
            // The definitions and the tables are text without their extensions
            var extensions = parseOptions.Extensions | MarkdownExtensions.DefinitionLists;
            if (!extensions.HasFlag(MarkdownExtensions.PipeTables))
                extensions |= MarkdownExtensions.Tables;

            var rendered = MarkdownConverter.ToHtml(markdown, new MarkdownParseOptions { Extensions = extensions });
            var actual = ReadContent(HtmlDocumentParser.ParseDocument(rendered));
            FuzzAssert.Equal(expected, actual, $"The content is not the same with {extensions}\nHTML: {document.Body!.InnerHtml}\nMarkdown: {markdown}\nRendered: {rendered}");
        }

        // The words, and the elements that are not the blocks of the container
        static string ReadContent(Document document)
        {
            var sb = new StringBuilder();
            Read(document.Body!);
            return sb.ToString().Trim();

            void Read(Node parent)
            {
                for (var node = parent.FirstChild; node is not null; node = node.NextSibling)
                {
                    if (node is Text text)
                    {
                        foreach (var c in text.Data)
                        {
                            Append(c);
                        }
                    }
                    else if (node is Element element)
                    {
                        // A line break of a table cell is a br. The tags that Markdown does not read are removed.
                        var isBlock = element.LocalName is "br" or "p" or "ul" or "ol" or "li" or "blockquote" or "h1" or "table" or "thead" or "tbody" or "tr" or "td" or "th" or "dl" or "dt" or "dd" or "center";
                        // GitHub Flavored Markdown links the email addresses of any text.
                        var isRemoved = element.LocalName.AsSpan().IndexOfAny(":[") >= 0
                            || (element.LocalName is "a" && element.GetAttribute("href") is { } href && (href.StartsWith("mailto:", StringComparison.Ordinal) || href.StartsWith("xmpp:", StringComparison.Ordinal)) && href.EndsWith(element.TextContent ?? "", StringComparison.Ordinal));
                        if (isBlock)
                        {
                            Append(' ');
                        }
                        else if (!isRemoved)
                        {
                            sb.Append('<').Append(element.LocalName).Append('>');
                        }

                        Read(element);
                        if (isBlock)
                        {
                            Append(' ');
                        }
                        else if (!isRemoved)
                        {
                            sb.Append("</").Append(element.LocalName).Append('>');
                        }
                    }
                }
            }

            void Append(char c)
            {
                if (!char.IsWhiteSpace(c))
                {
                    sb.Append(c);
                }
                else if (sb.Length > 0 && sb[^1] is not ' ')
                {
                    sb.Append(' ');
                }
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRawHtmlTextSeeds()
    {
        // Each token, in each container
        for (var token = 0; token < RawHtmlTextTokens.Length; token++)
        {
            yield return ($"seed-{token:D4}", [(byte)token, (byte)token, (byte)token, 0, (byte)token, 3, (byte)token, 5, (byte)token]);
        }

        for (var container = 0; container < RawHtmlContainers.Length; container++)
        {
            string[] texts = ["[x](javascript:alert(1)) *** ![x](y)", "a@example.com __www.example.com\n- ~~https://", "[x]: y\n| a | b |\n|-|-|\n1. "];
            for (var i = 0; i < texts.Length; i++)
            {
                yield return ($"text-{container:D2}-{i}", [0, (byte)container, .. Encode(texts[i])]);
            }
        }

        // The longest token at each position. The other characters are letters.
        static List<byte> Encode(string text)
        {
            var result = new List<byte>();
            for (var index = 0; index < text.Length;)
            {
                var token = 0;
                for (var i = 1; i < RawHtmlTextTokens.Length; i++)
                {
                    if (string.CompareOrdinal(text, index, RawHtmlTextTokens[i], 0, RawHtmlTextTokens[i].Length) == 0 && (RawHtmlTextTokens[i].Length > RawHtmlTextTokens[token].Length || token == 0))
                        token = i;
                }

                result.Add((byte)token);
                index += RawHtmlTextTokens[token].Length;
            }

            return result;
        }
    }

    private static readonly string[] RawTextTags = ["xmp", "plaintext", "iframe", "noembed", "noframes"];

    /// <summary>
    /// The text of the elements whose text is not decoded by the browser does not become elements once the Markdown is rendered,
    /// also when the renderer writes their tags as text (the tag filter of GitHub Flavored Markdown), and the text that a browser
    /// displays is the same. The first two bytes are the element and its container, and each other byte is a text of
    /// <see cref="RawHtmlTextTokens"/>, tags included.
    /// </summary>
    [FuzzTarget("html-to-markdown-raw-text-element")]
    [FuzzSeedSource(nameof(GetRawHtmlTextSeeds))]
    internal static void RawTextElement(ReadOnlySpan<byte> data)
    {
        var tag = RawTextTags[FuzzReader.ReadByte(ref data) % RawTextTags.Length];
        var container = RawHtmlContainers[FuzzReader.ReadByte(ref data) % RawHtmlContainers.Length];
        var content = new StringBuilder();
        foreach (var b in data)
        {
            content.Append(RawHtmlTextTokens[b % RawHtmlTextTokens.Length]);
        }

        var document = HtmlDocumentParser.ParseDocument("<body>" + container.Replace("{0}", $"<{tag}>{content}</{tag}>", StringComparison.Ordinal) + "</body>");
        var markdown = HtmlToMarkdown.Convert(document);
        foreach (var parseOptions in RawHtmlTextParseOptions)
        {
            var extensions = parseOptions.Extensions | MarkdownExtensions.DefinitionLists;
            if (!extensions.HasFlag(MarkdownExtensions.PipeTables))
                extensions |= MarkdownExtensions.Tables;

            var html = MarkdownConverter.ToHtml(markdown, new MarkdownParseOptions { Extensions = extensions });
            var rendered = HtmlDocumentParser.ParseDocument(html);
            foreach (var element in rendered.Body!.Descendants().OfType<Element>())
            {
                var isExpected = element.LocalName is "p" or "br" or "ul" or "ol" or "li" or "blockquote" or "h1" or "table" or "thead" or "tbody" or "tr" or "th" or "td" or "dl" or "dt" or "dd" or "pre" or "iframe" or "noembed" or "noframes"
                    || (element.LocalName is "a" && element.GetAttribute("href") is { } href && (href.StartsWith("mailto:", StringComparison.Ordinal) || href.StartsWith("xmpp:", StringComparison.Ordinal)));
                FuzzAssert.True(isExpected, $"The text has the element {element.LocalName} with {extensions}\nHTML: {document.Body!.InnerHtml}\nMarkdown: {markdown}\nRendered: {html}");
            }

            if (tag is "xmp" or "plaintext")
                FuzzAssert.Equal(GetText(document), GetText(rendered), $"The text is not the same with {extensions}\nHTML: {document.Body!.InnerHtml}\nMarkdown: {markdown}\nRendered: {html}");
        }

        static string GetText(Document document) => string.Concat((document.Body!.TextContent ?? "").Where(c => !char.IsWhiteSpace(c)));
    }

    /// <summary>
    /// The size of the Markdown is bounded by the one of the document, whatever the containers around long blocks and the
    /// number of positions that the tables add. The bytes are the options, then a kind of block, a count and a kind of container.
    /// </summary>
    [FuzzTarget("html-to-markdown-output-size", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetOutputSizeSeeds))]
    internal static void OutputSize(ReadOnlySpan<byte> data)
    {
        const int MaximumInputLength = 400_000;
        string[] starts = ["<ul><li>", "<ol start=999000000><li>", "<blockquote>", "<dl><dt>t</dt><dd>"];
        string[] ends = ["</ul>", "</ol>", "</blockquote>", "</dl>"];

        var spanHandling = (TableSpanHandling)(FuzzReader.ReadByte(ref data) % 3);
        var html = new StringBuilder();
        while (!data.IsEmpty)
        {
            var kind = FuzzReader.ReadByte(ref data);
            var count = FuzzReader.ReadByte(ref data) + 1;
            var depth = FuzzReader.ReadByte(ref data) % 80;
            var container = depth % starts.Length;
            var length = html.Length;
            Repeat(starts[container], depth);
            switch (kind % 6)
            {
                case 0:
                    html.Append("<pre>");
                    Repeat("a\n", count * 100);
                    html.Append("</pre>");
                    break;

                case 1:
                    Repeat("a<br>", count * 50);
                    break;

                case 2:
                    Repeat("<p>a</p>", count * 10);
                    break;

                case 3:
                    Repeat("<ul><li>a</li></ul>b", count * 10);
                    break;

                case 4:
                    html.Append("<table><tr>");
                    Repeat("<td>a", count);
                    Repeat("<tr><td>b", 100);
                    html.Append("</table>");
                    break;

                default:
                    html.Append("<table>");
                    Repeat("<tr><td colspan=1000 rowspan=2>a", count);
                    html.Append("</table>");
                    break;
            }

            Repeat(ends[container], depth);
            if (html.Length > MaximumInputLength)
            {
                html.Length = length;
                break;
            }
        }

        var markdown = HtmlToMarkdown.Convert(html.ToString(), new() { TableSpanHandling = spanHandling });

        // The markers are at most 1,000,000 characters or 4 times the text, and the tables add 500,000 positions and copy
        // 1,000,000 characters
        var maximumLength = 5_000_000 + (8L * html.Length);
        FuzzAssert.True(markdown.Length <= maximumLength, $"The Markdown has {markdown.Length} characters, for {html.Length} characters of HTML");

        void Repeat(string value, int count)
        {
            for (var i = 0; i < count; i++)
            {
                html.Append(value);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOutputSizeSeeds()
    {
        for (byte kind = 0; kind < 6; kind++)
        {
            yield return ($"block-{kind}", [1, kind, 10, 3]);
            for (byte container = 64; container < 68; container++)
            {
                yield return ($"nested-block-{kind}-{container}", [(byte)(container % 3), kind, 255, container]);
            }

            yield return ($"blocks-{kind}", [2, .. Enumerable.Repeat<byte[]>([kind, 99, 0], 20).SelectMany(value => value)]);
        }
    }

    /// <summary>
    /// When no option asks for the HTML of the input, the converter writes no element and no attribute of the input: once
    /// rendered, the Markdown holds only the elements of the Markdown syntax, and the elements that the converter writes
    /// without attributes (<c>br</c> in a table cell, <c>sub</c>, <c>sup</c>, <c>u</c> and <c>kbd</c>), with the attributes
    /// of the Markdown syntax.
    /// </summary>
    private static void AssertNoElementOfTheInput(string html, string markdown)
    {
        foreach (var parseOptions in ParseOptions)
        {
            var rendered = MarkdownConverter.ToHtml(markdown, parseOptions);
            var document = HtmlDocumentParser.ParseDocument(rendered);
            foreach (var element in document.Descendants().OfType<Element>())
            {
                if (ConverterElements.Contains(element.LocalName))
                {
                    FuzzAssert.True(element.Attributes.Count == 0, $"The rendered Markdown contains a <{element.LocalName}> element with attributes.\nHTML: {html}\nMarkdown: {markdown}\nRendered: {rendered}");
                    continue;
                }

                FuzzAssert.True(MarkdownElements.Contains(element.LocalName), $"The rendered Markdown contains a <{element.LocalName}> element.\nHTML: {html}\nMarkdown: {markdown}\nRendered: {rendered}");
                foreach (var attribute in element.Attributes)
                {
                    FuzzAssert.True(MarkdownAttributes.Contains(attribute.LocalName), $"The rendered Markdown contains a <{element.LocalName}> element with a {attribute.LocalName} attribute.\nHTML: {html}\nMarkdown: {markdown}\nRendered: {rendered}");
                }
            }
        }
    }

    /// <summary>
    /// When no option asks for the HTML of the input, the only raw HTML of the Markdown is the tags that the converter writes
    /// without attributes: no character of the text, of the code or of an attribute value is read as raw HTML.
    /// </summary>
    private static void AssertNoRawHtmlFromTheInput(string html, string markdown)
    {
        foreach (var parseOptions in ParseOptions)
        {
            foreach (var node in MarkdownSyntaxTree.ParseText(markdown, parseOptions).GetRoot().DescendantNodes())
            {
                var rawHtml = node switch
                {
                    MarkdownRawHtmlSyntax inline => inline.Html,
                    MarkdownHtmlBlockSyntax block => block.Html,
                    _ => null,
                };

                if (rawHtml is not null)
                {
                    FuzzAssert.False(ConverterTags().Replace(rawHtml, "").Contains('<', StringComparison.Ordinal), $"The Markdown holds raw HTML with {parseOptions.Extensions}.\nRaw HTML: {rawHtml}\nHTML: {html}\nMarkdown: {markdown}");
                }
            }
        }
    }

    // The tags that the converter writes when no option asks for the HTML of the input. The formats are written with their
    // tags where Markdown would not read their markers, and a code span too in a link.
    [GeneratedRegex("</?(?:br|sub|sup|u|kbd|strong|em|del|code)>", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex ConverterTags();

    /// <summary>
    /// HTML sanitized with <see cref="Document.ParseHtml"/>, then converted with <see cref="UnknownElementHandling.PassThrough"/>,
    /// as the documentation recommends: once rendered, the Markdown holds only the elements of the sanitized HTML, the
    /// elements of the Markdown syntax and the elements that the converter writes, and no event handler. The text, the
    /// code and the attribute values of the input must not become elements.
    /// </summary>
    private static void AssertSanitizedHtmlStaysSafe(string html, HtmlToMarkdownOptions options)
    {
        var sanitizedHtml = Document.ParseHtml(html).Body?.InnerHtml ?? "";
        var sanitizedDocument = HtmlDocumentParser.ParseDocument("<body>" + sanitizedHtml + "</body>");
        var markdown = HtmlToMarkdown.Convert(sanitizedDocument, options);
        var inputElements = sanitizedDocument.Descendants().OfType<Element>().Select(element => element.LocalName).ToHashSet(StringComparer.Ordinal);
        foreach (var parseOptions in ParseOptions)
        {
            var rendered = MarkdownConverter.ToHtml(markdown, parseOptions);
            var document = HtmlDocumentParser.ParseDocument(rendered);
            foreach (var element in document.Descendants().OfType<Element>())
            {
                FuzzAssert.True(MarkdownElements.Contains(element.LocalName) || ConverterElements.Contains(element.LocalName) || inputElements.Contains(element.LocalName), $"The rendered Markdown of the sanitized HTML contains a <{element.LocalName}> element.\nHTML: {sanitizedHtml}\nMarkdown: {markdown}\nRendered: {rendered}");
                foreach (var attribute in element.Attributes)
                {
                    FuzzAssert.False(attribute.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase), $"The rendered Markdown of the sanitized HTML contains a <{element.LocalName}> element with a {attribute.LocalName} attribute.\nHTML: {sanitizedHtml}\nMarkdown: {markdown}\nRendered: {rendered}");
                }
            }
        }
    }

    // The elements that the renderer writes for the syntax of Markdown, and their attributes
    private static readonly HashSet<string> MarkdownElements =
    [
        "html", "head", "body", "p", "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "pre", "code", "ul", "ol", "li", "hr",
        "table", "thead", "tbody", "tr", "th", "td", "strong", "em", "del", "a", "img", "input", "dl", "dt", "dd",
    ];

    private static readonly HashSet<string> MarkdownAttributes = ["href", "src", "alt", "title", "align", "start", "class", "type", "checked", "disabled"];

    // The elements that the converter writes as raw HTML, without attributes
    private static readonly HashSet<string> ConverterElements = ["br", "sub", "sup", "u", "kbd"];

    private static HtmlToMarkdownOptions ReadOptions(ref ReadOnlySpan<byte> data)
    {
        var b0 = FuzzReader.ReadByte(ref data);
        var b1 = FuzzReader.ReadByte(ref data);
        var b2 = FuzzReader.ReadByte(ref data);
        return new HtmlToMarkdownOptions
        {
            SubscriptStyle = (SubscriptStyle)(b0 & 3),
            SuperscriptStyle = (SuperscriptStyle)((b0 >> 2) & 3),
            UnderlineStyle = (UnderlineStyle)((b0 >> 4) & 3),
            KeyboardStyle = (KeyboardStyle)((b0 >> 6) & 3),
            EmbeddedContentStyle = (EmbeddedContentStyle)(b1 & 3),
            TableSpanHandling = (TableSpanHandling)(((b1 >> 2) & 3) % 3),
            ComplexTableHandling = (ComplexTableHandling)((b1 >> 4) & 1),
            UseCssWhiteSpace = ((b1 >> 5) & 1) == 0,
            UnknownElementHandling = (UnknownElementHandling)(((b1 >> 6) & 3) % 3),
            LineBreakStyle = (LineBreakStyle)(b2 & 1),
            EmphasisMarker = (EmphasisMarker)((b2 >> 1) & 1),
            HeadingStyle = (HeadingStyle)((b2 >> 2) & 1),
            CodeBlockStyle = (CodeBlockStyle)((b2 >> 3) & 1),
            UseSimplePunctuation = ((b2 >> 4) & 1) == 1,
            EmojiShortcodeMode = (EmojiShortcodeMode)(((b2 >> 5) & 3) % 3),
        };
    }

    private static HtmlToMarkdownOptions CopyOptions(HtmlToMarkdownOptions options, Action<HtmlToMarkdownOptions> configure)
    {
        var copy = new HtmlToMarkdownOptions
        {
            EmphasisMarker = options.EmphasisMarker,
            HeadingStyle = options.HeadingStyle,
            CodeBlockStyle = options.CodeBlockStyle,
            CodeBlockFenceCharacter = options.CodeBlockFenceCharacter,
            UnorderedListMarker = options.UnorderedListMarker,
            ThematicBreak = options.ThematicBreak,
            LineBreakStyle = options.LineBreakStyle,
            UseSimplePunctuation = options.UseSimplePunctuation,
            EmojiShortcodeMode = options.EmojiShortcodeMode,
            UnknownElementHandling = options.UnknownElementHandling,
            SubscriptStyle = options.SubscriptStyle,
            SuperscriptStyle = options.SuperscriptStyle,
            UnderlineStyle = options.UnderlineStyle,
            KeyboardStyle = options.KeyboardStyle,
            EmbeddedContentStyle = options.EmbeddedContentStyle,
            UseCssWhiteSpace = options.UseCssWhiteSpace,
            TableSpanHandling = options.TableSpanHandling,
            ComplexTableHandling = options.ComplexTableHandling,
            MaxInputLength = options.MaxInputLength,
            MaxElementCount = options.MaxElementCount,
        };
        configure(copy);
        return copy;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        // Each input gets one of these option sets in turn: the defaults, and the options of the new features
        byte[][] prefixes =
        [
            [0, 0, 0],
            [0b10_10_10_10, 0b00_0_1_10_10, 0],
            [0b11_01_01_01, 0b01_0_0_01_01, 0b0_01_1_0_1_1_1],
            [0b01_11_11_11, 0b10_1_1_00_11, 0b1_00_0_1_0_0_0],
        ];

        var index = 0;
        foreach (var html in GetSeedInputs())
        {
            yield return FuzzSeed.FromText($"seed-{index:D4}", prefixes[index % prefixes.Length], html);
            index++;
        }

        foreach (var seed in GetUntrustedSeeds())
        {
            yield return seed;
        }

        foreach (var seed in GetHtmlBlockSeeds())
        {
            yield return seed;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHtmlBlockSeeds()
    {
        // The defaults, which pass the unknown elements through, and Strip and StripKeepContent with the Html style of sub,
        // sup, u and kbd, embedded content as links and trailing spaces line breaks, so that the property of untrusted
        // HTML applies
        byte[][] prefixes =
        [
            [0, 0, 0],
            [0b01_01_01_01, 0b01_0_0_00_10, 0],
            [0b01_01_01_01, 0b10_0_0_00_10, 0],
            [0b01_01_01_01, 0b10_0_0_00_10, 0b0_00_0_0_0_0_1],
        ];

        // A tag written as raw HTML at the start of a line starts an HTML block, where the Markdown that follows the tag
        // is read as HTML
        string[] inputs =
        [
            "<address>a</address>&lt;img src=x onerror=alert(1)//&gt;",
            "<p><sub>\n</sub>&lt;img src=x onerror=alert(1)//&gt;</p>",
            "<wbr><br>&lt;img src=x onerror=alert(1)//&gt;",
            "a<br><br><wbr><br><code>&lt;img src=x onerror=alert(1)//&gt;</code>",
            "<p><a href=\"x\"><code>]:&lt;img src=x onerror=alert(1)//&gt;</code></a></p><p><sub>a<br>b</sub><sup>a<br>b</sup></p>",
            "<address>a</address><code>&lt;img src=x onerror=alert(1)//&gt;</code><a href=\"https://example.com\" title=\"&lt;img src=x onerror=alert(1)//&gt;\">b</a>",
            "<ul><li><menu>a</menu>&lt;img src=x onerror=alert(1)//&gt;<ul><li>b</li></ul></li></ul><blockquote><search>a</search><code>&lt;img src=x onerror=alert(1)//&gt;</code></blockquote>",
            "<mark>a\n<center>b</center></mark><code>&lt;img src=x onerror=alert(1)//&gt;</code><p><textarea>a</textarea><code>&lt;img src=x onerror=alert(1)//&gt;</code></p>",
            "<h1><center>a</center><code>&lt;img src=x onerror=alert(1)//&gt;</code></h1><dl><dt><center>a</center><code>&lt;img src=x onerror=alert(1)//&gt;</code></dt><dd>b</dd></dl>",
            "<sub><br>&lt;img src=x onerror=alert(1)//&gt;</sub><sup><br>&lt;img src=x onerror=alert(1)//&gt;</sup><u><br>&lt;img src=x onerror=alert(1)//&gt;</u><kbd><br>&lt;img src=x onerror=alert(1)//&gt;</kbd>",
            "<p>a<br><sub><br><code>&lt;img src=x onerror=alert(1)//&gt;</code><br></sub>b<br><kbd>\n<code>&lt;img src=x onerror=alert(1)//&gt;</code></kbd></p>",

            // An extended autolink of the text, after an element passed through, would read into the code span
            "<p><mark>a</mark> see https://example.com/x<code>&lt;img src=x onerror=alert(1)//&gt;</code></p><address>a</address> www.example.com/x<code>&lt;img src=x onerror=alert(1)//&gt;</code>",
            "<table><tr><th>h</th></tr><tr><td><mark>a</mark> ht<b></b>tps://example.com/x<code>&lt;img src=x onerror=alert(1)//&gt;</code></td></tr></table><h2><mark>a</mark> tel:1<code>&lt;img src=x onerror=alert(1)//&gt;</code></h2>",

            // A backtick of the text of an element passed through would pair with the backticks of a code span
            "<p><x-a>`</x-a><code>&lt;img src=x onerror=alert(1)&gt;</code></p><address>x = 33;\n`a</address><code>&lt;img src=x onerror=alert(1)//&gt;</code>",
            "<p><textarea title=\"`\">`</textarea><code>&lt;img src=x onerror=alert(1)&gt;</code></p><x-a>`a`</x-a><p><mark>``</mark><code>&lt;img src=x onerror=alert(1)&gt;</code></p>",
        ];

        var index = 0;
        foreach (var html in inputs)
        {
            foreach (var prefix in prefixes)
            {
                yield return FuzzSeed.FromText($"html-block-{index:D4}", prefix, html);
                index++;
            }
        }
    }

    private static IEnumerable<string> GetSeedInputs()
    {
        // More containers than the maximum depth, directly in each other or in items
        yield return string.Concat(Enumerable.Repeat("<ul>", 66)) + "<li>a</li>b<ol><li>c</li></ol><dl><dt>d</dt><dd>e</dd></dl><blockquote>f</blockquote>";
        yield return string.Concat(Enumerable.Repeat("<ul><li>", 66)) + "a<ul><li>b</li></ul>c";

        // The inputs of the unit tests of the new features
        yield return "<p>H<sub>2</sub>O, E = mc<sup>2</sup>, <u>underlined</u>, press <kbd>Ctrl</kbd>+<kbd>C</kbd></p>";
        yield return "<p>a<sub>b<sub>c</sub></sub> <sub><code>b c</code></sub> <sub><a href=\"/x\">b c</a></sub> ~a~ 2^10 C++</p>";
        yield return "<p><kbd><kbd>Ctrl</kbd>+<kbd>`</kbd></kbd></p>";
        yield return "<p>Demo: <video controls title=\"Product demo\"><source src=\"demo.mp4\" type=\"video/mp4\"></video></p><iframe src=\"https://example.com/map\"></iframe>";
        yield return "<audio><source><source src=\"b.ogg\"></audio><video title=\"[x]\" src=\"a b.mp4\"></video><video>\n\n<source src=\"a.mp4\">\n  \n</video>";
        yield return "<p style=\"white-space: pre\">Name:  Alice\n  Role: admin\tx</p>";
        yield return "<div style=\"white-space: pre-line\">\n  <p>a\n# b\n1. c</p>\n  <p style=\"white-space-collapse: preserve-spaces\">a  b\nc</p>\n</div>";
        yield return "<table><tr><td style=\"white-space: pre\">a\nb</td></tr></table><h2 style=\"white-space: pre\">a\nb</h2>";
        yield return "<table><tr><th>Fruit</th><th colspan=\"2\" align=\"right\">Price</th></tr><tr><td rowspan=\"2\">Apple</td><td>$1.20</td><td>each</td></tr><tr><td>$10</td><td>per box</td></tr></table>";
        yield return "<table><thead><tr><th rowspan=\"0\">A</th><th>B</th></tr></thead><tbody><tr><td rowspan=\"0\">x</td><td colspan=\" +2px\">1</td></tr><tr><td>2</td></tr></tbody><tfoot><tr><td>f</td></tr></tfoot></table>";
        yield return "<table><tr><td><pre>a\n\nb</pre><script>alert(1)</script></td><td><p>c</p><p>d</p></td></tr><tr><td><ul><li>a</li></ul></td></tr></table>";
        yield return "<p style=\"white-space: pre !important; white-space: normal\"><span>a</span>\tb\n\nc</p><mark title=\"a\n\nb\"><!--a\n\nsecret\n-->x</mark><x-a><pre>a\n<script>x</script>\nb</pre><textarea>a\n\nb</textarea></x-a>";
        yield return "<table>" + string.Concat(Enumerable.Repeat("<tr><td colspan=\"1000\" rowspan=\"0\">x</td></tr>", 20)) + "</table>";

        yield return string.Concat(Enumerable.Repeat("<select><button><selectedcontent></selectedcontent></button><option selected><template>", 16)) + "<i>a</i>";

        foreach (var html in GetSpecificationExamples())
        {
            yield return html;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetUntrustedSeeds()
    {
        // Strip, with code blocks indented; StripKeepContent, with backslash line breaks. Both write keyboard input as code
        // spans and embedded content as links, so that the property of untrusted HTML applies.
        byte[][] prefixes =
        [
            [0b10_00_00_00, 0b01_0_0_00_10, 0b0_00_0_1_0_0_0],
            [0b10_00_00_00, 0b10_0_0_00_10, 0b0_00_0_0_0_0_1],
        ];

        var index = 0;
        foreach (var html in GetUntrustedSeedInputs())
        {
            foreach (var prefix in prefixes)
            {
                yield return FuzzSeed.FromText($"untrusted-{index:D4}", prefix, html);
                index++;
            }
        }
    }

    private static IEnumerable<string> GetUntrustedSeedInputs()
    {
        // Attribute values and code written in the Markdown: they must not end a block or a table cell
        yield return "<p><code>x&#10;&#10;&lt;img src=x onerror=alert(1)&gt;</code> <kbd>x\n&lt;div onclick=alert(1)&gt;</kbd></p>";
        yield return "<blockquote><p><a href=\"https://example.com\" title=\"x&#10;<details open ontoggle=alert(1)>\">t</a></p></blockquote>";
        yield return "<ul><li><img src=a alt=\"x&#10;<details open ontoggle=alert(1)>\" title=\"x&#13;y\"><img src=a alt=\"x`\" title=\"`<img src=y onerror=alert(1)>\"></li></ul>";
        yield return "<table><tr><th>h</th></tr><tr><td><code>a|&lt;img src=x onerror=alert(1)&gt;</code> <a href=\"x|y\" title=\"c|<b>\">t</a> <img src=\"e|f\" alt=\"g|<b>\"></td></tr></table>";
        yield return "<table><tr><td><pre>a|&lt;img src=x onerror=alert(1)&gt;\n\n  b</pre></td></tr></table><h2><pre>&lt;img src=x onerror=alert(1)&gt;</pre></h2>";
        yield return "<dl><dt>t</dt><dd><pre>&lt;img src=x onerror=alert(1)&gt;</pre></dd></dl><strong>a<pre>x\n&lt;div onclick=alert(1)&gt;</pre>b</strong><ul><li><pre>x&#13;&lt;div onclick=alert(1)&gt;</pre></li></ul>";

        // A URL of the text, before a code span: GitHub Flavored Markdown and Markdig read the URL up to whitespace or <,
        // through the backtick that starts the code span, whose content would be read as raw HTML
        yield return "<p>see https://example.com/x<code>&lt;img src=x onerror=alert(1)&gt;</code></p><p>see www.example.com/x<code>&lt;img src=x onerror=alert(1)&gt;</code></p>";
        yield return "<p>see ht<b></b>tps://example.com/x<code>&lt;img src=x onerror=alert(1)&gt;</code> <span>ww</span>w.example.com/x<kbd>&lt;img src=x onerror=alert(1)&gt;</kbd></p>";
        yield return "<h2>HTTP://example.com/x<code>&lt;img src=x onerror=alert(1)&gt;</code></h2><table><tr><th>h</th></tr><tr><td>tel:1<code>&lt;img src=x onerror=alert(1)&gt;</code></td></tr></table><ul><li>ftp://example.com/x<code>&lt;img src=x onerror=alert(1)&gt;</code><ul><li>b</li></ul></li></ul><dl><dt>mailto:a@example.com<code>&lt;img src=x onerror=alert(1)&gt;</code></dt><dd>(www.example.com/x<code>&lt;img src=x onerror=alert(1)&gt;</code></dd></dl>";
        yield return "<p><a href=\"https://example.com/\">a <video src=\"https://example.com/v.mp4\"></video> https://example.com/x</a><code>&lt;img src=x onerror=alert(1)&gt;</code></p><p><a href=\"https://example.com/\">a<object><a href=\"https://example.com/b\">b</a></object> https://example.com/x</a><code>&lt;img src=x onerror=alert(1)&gt;</code></p>";
        yield return "<p><input type=\"checkbox\">(https://example.com/x<code>&lt;img src=x onerror=alert(1)&gt;</code>) <a href=\"https://example.com/\" title=\"www.example.com\">https://example.com/x<code>&lt;img src=x onerror=alert(1)&gt;</code></a></p>";
        yield return "<p>xhttps://example.com/x<code>a</code> https:/example.com/x<code>b</code> awww.example.com<code>c</code> hotel:1<code>d</code></p>";
        yield return "<p>whttps://example.com/x<code>&lt;img src=x onerror=alert(1)&gt;</code></p><p><em>a</em>wwhttp://example.com/x<code>&lt;img src=x onerror=alert(1)&gt;</code></p>";

        // Two code spans that touch, a ! before a link, the brackets of a checkbox before parentheses or a colon, and an
        // indented code block after a list, which would continue its last item
        yield return "<p><code>a</code><code>b</code> <code>``</code><code>&lt;img src=x onerror=alert(1)&gt;</code> <code> ^`` </code><span><code>&lt;img src=x onerror=alert(1)&gt;</code></span> <code>a\\</code><code>&lt;img src=x onerror=alert(1)&gt;</code> a`<code>b</code></p>";
        yield return "<p>Hi!<a href=\"https://example.com/\">a</a> \\!<a href=\"https://example.com/\">b</a></p>";
        yield return "<p><input type=\"checkbox\">(javascript:alert(1))</p><p><input type=\"checkbox\" checked>: javascript:alert(1)</p><p><input type=\"checkbox\" checked></p><ul><li>a <input type=\"checkbox\"></li><li><input type=\"checkbox\">(javascript:alert(1))</li><li><input type=\"checkbox\" checked>Done</li><li><p><input type=\"checkbox\" checked> Done</p><p>a</p></li></ul>";
        yield return "<ul><li>one</li></ul><pre><code>two\n&lt;img src=x onerror=alert(1)&gt;</code></pre><ol start=\"10\"><li>one</li></ol><div><pre>two</pre><p>x</p></div><ul><li>a<ul><li>b</li></ul><pre>c</pre></li></ul><pre>a</pre><pre>b</pre><hr><pre>b\n\nc</pre>";

        // The examples of the specifications, which hold every construct of Markdown
        foreach (var html in GetSpecificationExamples())
        {
            yield return html;
        }
    }

    /// <summary>Gets the HTML of the examples of the specifications of Markdown.</summary>
    internal static IEnumerable<string> GetSpecificationExamples()
    {
        var assembly = typeof(HtmlToMarkdownFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("Specs.", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            foreach (var html in GetExampleHtml(FuzzResources.ReadText(assembly, name)))
            {
                yield return html;
            }
        }
    }

    // The examples of the specifications: the Markdown, a line with ".", then the HTML, between fences ending with "example"
    private static IEnumerable<string> GetExampleHtml(string content)
    {
        var lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("````", StringComparison.Ordinal) || !lines[i].EndsWith("example", StringComparison.Ordinal))
                continue;

            var html = new List<string>();
            var inHtml = false;
            for (i++; i < lines.Length && !lines[i].StartsWith("````", StringComparison.Ordinal); i++)
            {
                if (!inHtml && lines[i] == ".")
                {
                    inHtml = true;
                }
                else if (inHtml)
                {
                    html.Add(lines[i]);
                }
            }

            if (html.Count > 0)
                yield return string.Join('\n', html).Replace('→', '\t');
        }
    }
}
