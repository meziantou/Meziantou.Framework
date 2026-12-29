using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Markdown;
using Meziantou.Framework.WebPlatform;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.HtmlToMarkdownFuzz;

/// <summary>
/// Builds a document from the elements that the converter writes as Markdown: the first bytes are the options, then each
/// byte is a tag or a text of <see cref="Tokens"/>. The document is converted, and the Markdown is rendered with the
/// extensions that the documentation lists. Both documents must display the same words, with the same formats, and hold the
/// same sequence of headings, list items, links, images, code blocks, block quotes and thematic breaks. The parts of the
/// document that the documentation lists in its limitations are removed before the conversion.
/// </summary>
public static class HtmlToMarkdownRoundTripFuzzTargets
{
    private const MarkdownExtensions DocumentedExtensions = MarkdownExtensions.PipeTables | MarkdownExtensions.TaskLists | MarkdownExtensions.Strikethrough | MarkdownExtensions.DefinitionLists;

    private static readonly MarkdownParseOptions[] ParseOptions =
    [
        new() { Extensions = DocumentedExtensions },
        new() { Extensions = MarkdownExtensions.GitHubFlavored | MarkdownExtensions.DefinitionLists },
        new() { Extensions = DocumentedExtensions | MarkdownExtensions.Mathematics },
    ];

    private static readonly string[] Tokens =
    [
        // Texts that Markdown can read as something else, depending on what is around them
        "a", "b", "xy", "1", "10", " ", "\n", "  ", "\t", "&nbsp;", "\u3000", "é", "日本", "「", "€", "🎉",
        ".", ")", "(", "1.", "2)", "-", "--", "---", "+", "*", "**", "_", "__", "#", "##", "=", "==", ":", ":-", ":::", "|", "~", "~~", "~~~",
        "`", "```", "\\", "[", "]", "[x]", "[ ]", "](x)", "!", "\"", "'", "/", ",", ";", "&amp;", "&amp;lt;", "lt;", "&lt;", "&gt;", "&lt;b>",
        "https://a.example/", "www.example.com", "a@example.com", "&#13;", "$", "^", "{", "}",

        "<br>", "<hr>", "<p>", "</p>", "<div>", "</div>", "<section>", "</section>", "<span>", "</span>",
        "<h1>", "</h1>", "<h2>", "</h2>", "<h3>", "</h3>", "<h6>", "</h6>",
        "<b>", "</b>", "<strong>", "</strong>", "<i>", "</i>", "<em>", "</em>", "<s>", "</s>", "<del>", "</del>",
        "<code>", "</code>", "<pre>", "</pre>", "<pre><code>", "</code></pre>", "<blockquote>", "</blockquote>",
        "<ul>", "</ul>", "<ol>", "</ol>", "<ol start=\"2\">", "<ol start=\"0\">", "<li>", "</li>", "<li value=\"5\">", "<li value=\"1\">",
        "<li><input type=\"checkbox\">", "<li><input type=\"checkbox\" checked>",
        "<a href=\"x\">", "<a href=\"/?a=1&amp;copy;=2&amp;b=(\" title=\"t &quot;|\">", "<a href=\"\" title=\"t\">", "<a href=\"y|z\">", "</a>",
        "<img src=\"i.png\" alt=\"a\">", "<img src=\"j k.png\" alt=\"[*b|\" title=\"t\">",
        "<table>", "</table>", "<caption>", "</caption>", "<thead>", "</thead>", "<tbody>", "</tbody>", "<tr>", "</tr>",
        "<th>", "</th>", "<td>", "</td>", "<dl>", "</dl>", "<dt>", "</dt>", "<dd>", "</dd>", "<script>s</script>", "<!-- c -->", "$$",
    ];

    [FuzzTarget("html-to-markdown-round-trip")]
    [FuzzSeedSource(nameof(GetSeeds))]
    internal static void RoundTrip(ReadOnlySpan<byte> data)
    {
        var options = ReadOptions(ref data);
        var sb = new StringBuilder();
        foreach (var value in data)
        {
            sb.Append(Tokens[value % Tokens.Length]);
        }

        var html = RemoveLimitations(sb.ToString());
        if (html is null)
            return;

        var body = HtmlDocumentParser.ParseDocument("<body>" + html + "</body>").Body!;
        var expected = Content.Read(body.CloneNode(subtree: true));
        var markdown = HtmlToMarkdown.Convert(body, options);
        foreach (var parseOptions in ParseOptions)
        {
            var rendered = MarkdownConverter.ToHtml(markdown, parseOptions);
            var actual = Content.Read(HtmlDocumentParser.ParseDocument("<body>" + rendered + "</body>").Body!);
            var message = $"\nExtensions: {parseOptions.Extensions}\nHTML: {html}\nMarkdown: {markdown}\nRendered: {rendered}\n";
            FuzzAssert.Equal(expected.Words, actual.Words, "The words are not the same" + message);
            FuzzAssert.Equal(expected.Formats, actual.Formats, "The formats are not the same" + message);
            FuzzAssert.Equal(expected.Structure, actual.Structure, "The structure is not the same" + message);
        }
    }

    private static HtmlToMarkdownOptions ReadOptions(ref ReadOnlySpan<byte> data)
    {
        var value = FuzzReader.ReadByte(ref data);
        return new HtmlToMarkdownOptions
        {
            EmphasisMarker = (EmphasisMarker)(value & 1),
            HeadingStyle = (HeadingStyle)((value >> 1) & 1),
            CodeBlockStyle = (CodeBlockStyle)((value >> 2) & 1),
            LineBreakStyle = (LineBreakStyle)((value >> 3) & 1),
            CodeBlockFenceCharacter = ((value >> 4) & 1) == 0 ? '`' : '~',
            UnorderedListMarker = "-*+"[(value >> 5) % 3],
        };
    }

    // =========================================================================
    // Limitations
    // =========================================================================

    /// <summary>
    /// Removes what the documentation lists in the limitations of the converter: the lists of a table cell, the pipes of the
    /// code of a table cell, the elements and the text that are directly in a list, the elements in a code, the blocks and the
    /// lists that need a blank line in a list or a definition that is in a definition, and the checkboxes
    /// that are not the marker of a task list item. Returns <see langword="null"/> when they are still there once the HTML is
    /// parsed again, or when too many containers are nested.
    /// </summary>
    private static string? RemoveLimitations(string html)
    {
        // Moving the elements can create new ones
        for (var i = 0; i < 3; i++)
        {
            var body = HtmlDocumentParser.ParseDocument("<body>" + html + "</body>").Body!;
            if (!RemoveLimitations(body))
                return HasTooManyContainers(body) ? null : html;

            html = body.InnerHtml;
        }

        return null;
    }

    // The content of the block quotes, the lists and the definitions that are deeper is written in the last level
    private static bool HasTooManyContainers(Element body)
    {
        const int MaximumContainerDepth = 64;
        foreach (var element in body.Descendants().OfType<Element>())
        {
            var depth = 0;
            for (var parent = element; parent is not null; parent = parent.ParentElement)
            {
                if (parent.LocalName is "blockquote" or "ul" or "ol" or "dd")
                    depth++;
            }

            if (depth > MaximumContainerDepth)
                return true;
        }

        return false;
    }

    private static bool RemoveLimitations(Element body)
    {
        var changed = false;
        foreach (var text in body.Descendants().OfType<Text>().ToList())
        {
            if (text.Data.Contains('|', StringComparison.Ordinal) && HasAncestor(text, "code", "pre") && HasAncestor(text, "td", "th"))
            {
                text.Data = text.Data.Replace('|', '/');
                changed = true;
            }
        }

        foreach (var element in body.Descendants().OfType<Element>().ToList())
        {
            if (!body.Contains(element))
                continue;

            switch (element.LocalName)
            {
                case "p" or "div" or "section" or "h1" or "h2" or "h3" or "h6" or "hr" or "pre" or "blockquote" or "table" or "dl" or "ul" or "ol" when IsInContainerOfDefinition(element):
                    Unwrap(element);
                    break;

                case "ul" or "ol" or "li" when HasAncestor(element, "td", "th"):
                    Unwrap(element);
                    break;

                case "ul" or "ol":
                    foreach (var child in element.ChildNodes.ToList())
                    {
                        if (child is Comment or Element { LocalName: "li" or "script" } || (child is Element { LocalName: "ul" or "ol", PreviousElementSibling.LocalName: "li" or "ul" or "ol" }) || (child is Text text && string.IsNullOrWhiteSpace(text.Data)))
                            continue;

                        Remove(child);
                    }

                    if (element.FirstElementChild is null)
                        Remove(element);

                    break;

                case "li" when element.ParentElement?.LocalName is not ("ul" or "ol"):
                    Unwrap(element);
                    break;

                // The caption is displayed before the rows
                case "caption" when element.PreviousElementSibling is { LocalName: not "caption" }:
                    var table = element.ParentNode!;
                    Remove(element);
                    table.InsertBefore(element, table.FirstChild);
                    break;

                // So are the rows of the header
                case "thead" when element.PreviousElementSibling is { LocalName: not ("caption" or "thead") }:
                    var previousElement = element.PreviousElementSibling;
                    Remove(element);
                    previousElement.ParentNode!.InsertBefore(element, previousElement);
                    break;

                // A definition needs a term
                case "dd" when !HasTerm(element):
                    Unwrap(element);
                    break;

                case "dt" or "dd" when !IsInDefinitionList(element):
                    Unwrap(element);
                    break;

                case "input" when element.ParentElement is not { LocalName: "li" } || HasAncestor(element, "a", "h1", "h2", "h3", "h6", "dt") || element.PreviousSibling is not null || element.NextSibling is not Text { Data: [' ', 'x', ..] }:
                    if (element.ParentElement is { LocalName: "li" } && element.PreviousSibling is null && !HasAncestor(element, "a", "h1", "h2", "h3", "h6", "dt"))
                    {
                        element.ParentNode!.InsertBefore(element.OwnerDocument!.CreateTextNode(" x"), element.NextSibling);
                        changed = true;
                    }
                    else
                    {
                        Remove(element);
                    }

                    break;

                case not ("br" or "code") when HasAncestor(element, "code", "pre"):
                    Unwrap(element);
                    break;

                case "code" when HasAncestor(element, "code") || (HasAncestor(element, "pre") && (element.ParentElement!.LocalName is not "pre" || element.NextSibling is not null || element.PreviousSibling is not null)):
                    Unwrap(element);
                    break;
            }
        }

        return changed;

        void Remove(Node node)
        {
            node.ParentNode!.RemoveChild(node);
            changed = true;
        }

        void Unwrap(Element element)
        {
            while (element.FirstChild is { } child)
            {
                element.ParentNode!.InsertBefore(child, element);
            }

            Remove(element);
        }
    }

    private static bool HasTerm(Element definition)
    {
        for (var node = definition.PreviousSibling; node is not null; node = node.PreviousSibling)
        {
            var hasContent = !string.IsNullOrWhiteSpace(node.TextContent) || node is Element { LocalName: "img" } || (node is Element element && element.QuerySelector("img") is not null);
            if (hasContent)
                return node is Element { LocalName: "dt" or "dd" };
        }

        return false;
    }

    private static bool IsInDefinitionList(Element element) => element.ParentElement is { LocalName: "dl" } or { LocalName: "div", ParentElement.LocalName: "dl" };

    private static bool IsInContainerOfDefinition(Element element)
    {
        for (var parent = element.ParentElement; parent is not null; parent = parent.ParentElement)
        {
            if (parent.LocalName is "li" or "dd" && HasAncestor(parent, "dd"))
                return true;
        }

        return false;
    }

    private static bool HasAncestor(Node node, params ReadOnlySpan<string> names)
    {
        for (var parent = node.ParentElement; parent is not null; parent = parent.ParentElement)
        {
            if (names.Contains(parent.LocalName))
                return true;
        }

        return false;
    }

    // =========================================================================
    // Content of a document
    // =========================================================================

    /// <summary>The content of a document that Markdown can write.</summary>
    /// <param name="Words">The text, where each run of whitespace and each limit of a block is a space.</param>
    /// <param name="Formats">The formats of each character of the words.</param>
    /// <param name="Structure">The blocks, the links and the images, one per line.</param>
    private sealed record Content(string Words, string Formats, string Structure)
    {
        public static Content Read(Node body)
        {
            foreach (var script in body.Descendants().OfType<Element>().Where(element => element.LocalName is "script").ToList())
            {
                script.ParentNode!.RemoveChild(script);
            }

            var words = new StringBuilder();
            var formats = new StringBuilder();
            var structure = new StringBuilder();
            Read(body, format: 0);
            return new Content(words.ToString().Trim(), formats.ToString().Trim(), structure.ToString());

            void Read(Node parent, int format)
            {
                var listNumber = 0;
                if (parent is Element { LocalName: "ol" } list)
                    listNumber = ReadInteger(list.GetAttribute("start")) ?? 1;

                for (var node = parent.FirstChild; node is not null; node = node.NextSibling)
                {
                    if (node is Text text)
                    {
                        foreach (var c in text.Data)
                        {
                            Add(c, format);
                        }

                        continue;
                    }

                    if (node is not Element element)
                        continue;

                    // The text of a code block has no format, but the one of a code span: the code of a definition is in code spans
                    var isInSingleBlock = HasAncestor(element, "a", "h1", "h2", "h3", "h6", "td", "th", "dt");
                    var isCodeBlock = element.LocalName is "pre" && !isInSingleBlock;
                    var childFormat = isCodeBlock && !HasAncestor(element, "dd") ? 0 : format | element.LocalName switch
                    {
                        "b" or "strong" => 1,
                        "i" or "em" => 2,
                        "s" or "del" => 4,
                        "a" when IsLink(element) => 8,
                        "code" when !HasAncestor(element, "pre") => 16,

                        // Written as code spans where Markdown has no code blocks
                        "pre" when HasAncestor(element, "a", "h1", "h2", "h3", "h6", "td", "th", "dt") || isCodeBlock => 16,
                        _ => 0,
                    };

                    // Two code spans that touch are separated by a space, and a link that holds blocks is written as a block
                    var hasText = !string.IsNullOrWhiteSpace(element.TextContent);
                    var isSeparated = element.LocalName switch
                    {
                        "code" => hasText,
                        "a" => !HasAncestor(element, "a") && element.Descendants().OfType<Element>().Any(IsBlock),
                        var name => name is "br" || IsBlock(element),
                    };
                    if (isSeparated)
                        Add(' ', format: 0);

                    switch (element.LocalName)
                    {
                        case "h1" or "h2" or "h3" or "h6" when !isInSingleBlock && hasText:
                            structure.Append(element.LocalName).Append('\n');
                            break;

                        case "blockquote" when !isInSingleBlock && hasText:
                            structure.Append("quote\n");
                            break;

                        case "hr" when !isInSingleBlock:
                            structure.Append("hr\n");
                            break;

                        case "li" when !isInSingleBlock:
                            if (parent is Element { LocalName: "ol" })
                            {
                                listNumber = ReadInteger(element.GetAttribute("value")) ?? listNumber;
                                structure.Append(CultureInfo.InvariantCulture, $"item {listNumber}\n");
                                listNumber++;
                            }
                            else
                            {
                                structure.Append("item\n");
                            }

                            break;

                        case "input":
                            structure.Append(element.HasAttribute("checked") ? "[x]\n" : "[ ]\n");
                            break;

                        case "pre" when isCodeBlock && !HasAncestor(element, "dd"):
                            structure.Append("code ").Append(GetCode(element).Replace("\n", "\\n", StringComparison.Ordinal)).Append('\n');
                            break;

                        case "a" when IsLink(element):
                            structure.Append("link ").Append(Uri.UnescapeDataString(element.GetAttribute("href")!)).Append(' ').Append(element.GetAttribute("title")).Append('\n');
                            break;

                        case "img":
                            structure.Append("image ").Append(Uri.UnescapeDataString(element.GetAttribute("src") ?? "")).Append(' ').Append(element.GetAttribute("alt")).Append('\n');
                            break;
                    }

                    Read(element, childFormat);
                    if (isSeparated)
                        Add(' ', format: 0);
                }
            }

            void Add(char c, int format)
            {
                if (char.IsWhiteSpace(c))
                {
                    if (words.Length > 0 && words[^1] is not ' ')
                    {
                        words.Append(' ');
                        formats.Append(' ');
                    }

                    return;
                }

                words.Append(c);
                formats.Append((char)('A' + format));
            }

            static bool IsBlock(Element element) => element.LocalName is not ("b" or "strong" or "i" or "em" or "s" or "del" or "a" or "span" or "img" or "input" or "code" or "br");

            static bool IsLink(Element element) => element.HasAttribute("href") && !IsExtendedAutolink(element) && !HasAncestor(element, "a");

            // The URLs and the email addresses of the text stay as they are, and the extension for the links reads them
            static bool IsExtendedAutolink(Element element) => element.TextContent is { Length: > 0 } text && element.GetAttribute("href") is { } href && !element.HasAttribute("title") && (href == text || href == "http://" + text || href == "mailto:" + text);

            static int? ReadInteger(string? value) => int.TryParse(value, CultureInfo.InvariantCulture, out var result) ? result : null;

            static string GetCode(Element element)
            {
                var sb = new StringBuilder();
                foreach (var node in element.Descendants())
                {
                    if (node is Text text)
                    {
                        sb.Append(text.Data);
                    }
                    else if (node is Element { LocalName: "br" })
                    {
                        sb.Append('\n');
                    }
                }

                // A list item removes the spaces of the blank lines
                return string.Join('\n', sb.ToString().ReplaceLineEndings("\n").Split('\n').Select(line => string.IsNullOrWhiteSpace(line) ? "" : line)).TrimEnd();
            }
        }
    }

    // =========================================================================
    // Seeds
    // =========================================================================

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        var index = 0;
        foreach (var html in GetSeedInputs())
        {
            yield return ($"seed-{index:D4}", [(byte)(index * 37), .. Encode(html)]);
            index++;
        }
    }

    /// <summary>Gets the tokens of a document. A character that is not a token is a letter, and a tag that is not a token is skipped.</summary>
    private static List<byte> Encode(string html)
    {
        var result = new List<byte>();
        var index = 0;
        while (index < html.Length)
        {
            var token = -1;
            for (var i = 0; i < Tokens.Length; i++)
            {
                if (string.CompareOrdinal(html, index, Tokens[i], 0, Tokens[i].Length) == 0 && (token < 0 || Tokens[i].Length > Tokens[token].Length))
                    token = i;
            }

            if (token >= 0)
            {
                result.Add((byte)token);
                index += Tokens[token].Length;
            }
            else if (html[index] is '<' && html.IndexOf('>', index, StringComparison.Ordinal) is >= 0 and var end)
            {
                index = end + 1;
            }
            else
            {
                result.Add(0);
                index++;
            }
        }

        return result;
    }

    private static IEnumerable<string> GetSeedInputs()
    {
        // The inputs of the unit tests
        yield return "<b>Note:</b>a <i>\"a\"</i>b a<i>(b)</i> <b><code>x</code></b>y 日本<b>「日本</b>é";
        yield return "<b>a</b><b>b</b><em>a</em><em>b</em><s>a</s><s>b</s><em>a<em>b</em></em> <b>a<i>b</i></b><i>a</i><b>b</b>";
        yield return "<p><b><br>a</b></p><p><b>a<br></b>b</p><p>a<b> </b>b</p><p><b> </b></p><p>&nbsp;a&nbsp;</p>";
        yield return "<a href=\"x\"><p>a</p><p>b</p></a><a href=\"x\"><h2>a</h2><p>b</p></a><b>a<p>b</p></b><h1><p>a</p><p>b</p></h1>";
        yield return "<a href=\"/?a=1&amp;copy;=2&amp;b=(\" title=\"t &quot;|\">a</a> <a href=\"\" title=\"t\">b</a> <img src=\"j k.png\" alt=\"[*b|\" title=\"t\">";
        yield return "<ul><li>a</li></ul><ul><li>b</li></ul><ol><li>a</li></ol><ol><li>b</li><li value=\"5\">b</li></ol><ul><li><hr></li></ul>";
        yield return "<ul><li>a</li><ul><li>b</li></ul></ul><ol><li>a</li><ol><li>b</li></ol></ol><dl><div><dt>a</dt><dd>b</dd></div></dl>";
        yield return "<ul><li>a<ol start=\"2\"><li>b</li></ol></li></ul><ul><li>a<ul><li></li></ul></li></ul><ul><li>a<ol><li></li></ol></li></ul>";
        yield return "<ul><li><ul><li><ul><li></li></ul></li></ul></li></ul><ul><li><ol><li>b</li></ol></li></ul>";
        yield return "<ul><li><input type=\"checkbox\"> a</li><li><input type=\"checkbox\" checked> b<ul><li>a</li></ul></li></ul>";
        yield return "<table><caption>a</caption><thead><tr><th>a</th><th>b</th></tr></thead><tbody><tr><td>a|<table><tr><td>a</td><td>b</td></tr></table></td><td><h2>b</h2><p>a</p></td></tr></tbody></table>";
        yield return "<table><tr></tr></table><table><tr><td><code>a|b</code><a href=\"y|z\">|</a></td></tr><tr></tr><tr><td><pre>a\nb</pre></td><td>b</td></tr></table>";
        yield return "<pre>a<br>b</pre><pre><code>a<br>b</code></pre><code>a<br>b</code><pre>a<script>s</script></pre><pre>\n\na\n\n</pre>";
        yield return "a<br>:-<br>: a<br> - a<br>+ b<br> # a<br>1. b<br>2) a<br>=<br>~~~<br>---<br>```";
        yield return "<h1>a #</h1><h2>#</h2><h2>1. a</h2><h1>- b</h1><h2>: a</h2><h3>a<br>b</h3>~<b></b>~a~<b></b>~ &amp;<b></b>lt;a";
        yield return "<ul><li>a</li></ul><pre>b</pre><dl><dt>a</dt><dd>b</dd><dd><p>a</p><p>b</p></dd></dl><pre>a</pre><pre>b</pre><hr><pre>a</pre>";
        yield return "<ul><li><pre>---</pre></li><li><pre>- -</pre></li><li><ul><li><pre>-</pre></li></ul></li><li><pre>**</pre></li></ul>";
        yield return "<ul><li>a<ul><li><table><tr><td></td></tr></table></li></ul></li><li>b<ul><li><ul><li><table><tr><td></td></tr></table></li></ul></li></ul></li></ul>";
        yield return "<blockquote><p>a</p><blockquote>b</blockquote><ul><li>a<pre>b</pre></li></ul></blockquote><blockquote>a</blockquote>";
        yield return "<p>https://a.example/<b>a</b> www.example.com<code>a</code> a@example.com !<a href=\"x\">https://a.example/</a></p>";

        // The HTML of the examples of the specifications, which hold every construct of Markdown
        foreach (var html in HtmlToMarkdownFuzzTargets.GetSpecificationExamples())
        {
            yield return html;
        }
    }
}
