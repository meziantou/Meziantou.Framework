using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Markdown;

namespace Meziantou.Framework.AtlassianDataFormat.Fuzz;

/// <summary>
/// An invalid document must only throw <see cref="AdfException"/>. The overloads of the parser must agree, the JSON a
/// document is written to must parse to the same document, and the Markdown of a document must not depend on whether
/// it was read from its JSON or from the JSON it was written to, nor on how its text is split into text nodes. The Markdown
/// of a text must read back as the same text with the same marks, and the text of an attribute must not be read as raw HTML.
/// </summary>
public static partial class AtlassianDataFormatFuzzTargets
{
    private static readonly string[] Tokens =
    [
        "{", "}", "[", "]", ":", ",", "\"", "\\", "\\u0000", "\\ud800", "null", "true", "false", "0", "-1", "1e400",
        "\"type\"", "\"version\"", "\"content\"", "\"text\"", "\"marks\"", "\"attrs\"", "\"doc\"", "\"paragraph\"", "\"heading\"", "\"level\"",
        "\"bulletList\"", "\"orderedList\"", "\"listItem\"", "\"order\"", "\"codeBlock\"", "\"language\"", "\"blockquote\"", "\"panel\"", "\"panelType\"",
        "\"table\"", "\"tableRow\"", "\"tableCell\"", "\"tableHeader\"", "\"colspan\"", "\"rowspan\"", "\"mediaSingle\"", "\"mediaGroup\"", "\"mediaInline\"", "\"media\"",
        "\"mention\"", "\"emoji\"", "\"shortName\"", "\"status\"", "\"color\"", "\"date\"", "\"timestamp\"", "\"inlineCard\"", "\"blockCard\"", "\"embedCard\"", "\"url\"",
        "\"rule\"", "\"hardBreak\"", "\"taskList\"", "\"taskItem\"", "\"state\"", "\"DONE\"", "\"decisionList\"", "\"decisionItem\"", "\"expand\"", "\"nestedExpand\"", "\"title\"",
        "\"layoutSection\"", "\"layoutColumn\"", "\"width\"", "\"extension\"", "\"bodiedExtension\"", "\"inlineExtension\"", "\"placeholder\"", "\"caption\"",
        "\"strong\"", "\"em\"", "\"code\"", "\"link\"", "\"href\"", "\"strike\"", "\"underline\"", "\"textColor\"", "\"subsup\"", "\"backgroundColor\"", "\"alignment\"", "\"indentation\"", "\"breakout\"", "\"border\"", "\"annotation\"",
        "\"blockTaskItem\"", "\"syncBlock\"", "\"bodiedSyncBlock\"", "\"resourceId\"", "\"localId\"", "\"panelIconId\"", "\"fontSize\"", "\"dataConsumer\"", "\"sources\"", "\"fragment\"", "\"name\"",
    ];

    private static readonly string[] TextTokens =
    [
        "\u0001", "\u0002", "\u0003", "\r\n", "\n", "\r", "\t", "    ", "1.", "1)", "2024)", "1234567890.", "+ ", "- ", "* ", "#", "###### ",
        "=", "===", "---", "- - -", "___", ">", "<", "<div>", "&", "&amp;", "&copy;", "&#169;", "&#x41;", "`", "```", "~", "~~~", "\\", "[", "]", "]:",
        "(", ")", "_", "*", "|", "!", "\"",
    ];

    private static readonly string[] MarkTokens =
    [
        "\u0001", "\u0002", "\u0003", "\u0004", "\u0005", "\u0006", "\u0007", "\u0008", "\n", "\n\n", " ", "\u00A0", "*", "**", "_", "__", "~", "~~", "`", "!", "[", "]", "(", ")",
        "\\", "|", "&amp;", "<", ">", "\"", "'", ":", ".", "-", "$", "€", "é", "日", "（", "）", "😀", "a", "1",
    ];

    private static readonly string[] AttributeTokens =
    [
        "<", ">", "</", "/>", "<img src=x onerror=alert(1)>", "<script>", "</summary>", "<details>", "<div>", "<!--", "-->", "<?", "<!X", "<![CDATA[",
        "`", "``", "```", "~~~", "\\", "|", "\r\n", "\n", "\r", "\n\n", "\t", " ", "\u00A0", "(", ")", "[", "]", "](", "\"", "'", "&", "&lt;", "&#96;",
        "&amp;", "https:", "javascript:", "mailto:", "a:", "*", "_", "#", "- ", "1. ", ">", "    ", "https://", "HTTP://", "ftp://", "://", "//", "www.",
        "tel:", "example.com/", "{text}", "{id}", "{color}", "{", "}",
    ];

    /// <summary>
    /// CommonMark, GitHub Flavored Markdown, whose extended autolinks read a URL of the text through the backtick that
    /// starts a code span, the pipe tables of Markdig, and the autolinks of Markdig.
    /// </summary>
    private static readonly MarkdownParseOptions[] ParseOptions =
    [
        MarkdownParseOptions.Default,
        MarkdownParseOptions.GitHubFlavored,
        new() { Extensions = MarkdownExtensions.PipeTables },
        new() { Extensions = MarkdownExtensions.MarkdigAutolinks },
    ];

    /// <summary>The parsers that read the text and its marks back: CommonMark, and GitHub Flavored Markdown.</summary>
    private static readonly MarkdownParseOptions[] TextParseOptions = [MarkdownParseOptions.Default, MarkdownParseOptions.GitHubFlavored];

    private const string LinkDestination = "https://example.com/";

    /// <summary>Parses a document (after 4 option bytes, the options of the Markdown), writes it, parses it again, and converts it to Markdown.</summary>
    [FuzzTarget("adf-document", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Document(ReadOnlySpan<byte> data)
    {
        var options = ReadOptions(ref data);
        var json = FuzzText.Decode(data);

        AdfDocument document;
        try
        {
            document = AdfDocument.Parse(json);
        }
        catch (AdfException)
        {
            FuzzAssert.False(AdfDocument.TryParse(json, out _), "TryParse accepts a document that Parse rejects");
            return;
        }

        FuzzAssert.True(AdfDocument.TryParse(json, out var tried), "TryParse rejects a document that Parse accepts");
        var written = document.ToJsonString();
        FuzzAssert.Equal(written, tried.ToJsonString(), "TryParse and Parse give different documents");
        _ = document.Descendants().Count();

        using (var element = JsonDocument.Parse(json))
        {
            FuzzAssert.Equal(written, AdfDocument.Parse(element.RootElement).ToJsonString(), "The JsonElement overload gives another document");
        }

        if (TryParseNode(json) is { } node)
        {
            // Writing the node reads every string, also those the reader ignores: an escaped unpaired surrogate there
            // only fails this overload
            try
            {
                FuzzAssert.Equal(written, AdfDocument.Parse(node).ToJsonString(), "The JsonNode overload gives another document");
            }
            catch (AdfException ex) when (ex.InnerException is InvalidOperationException)
            {
            }
        }

        AdfDocument reparsed;
        try
        {
            reparsed = AdfDocument.Parse(written);
            FuzzAssert.Equal(written, AdfDocument.Parse(document.ToJsonString(indented: true)).ToJsonString(), "The indented JSON of the document parses to another document");
        }
        catch (AdfException ex)
        {
            FuzzAssert.Fail($"The JSON of the document is not a valid document: {ex.Message}");
            return;
        }

        FuzzAssert.Equal(written, reparsed.ToJsonString(), "The JSON of the document parses to another document");

        string markdown;
        try
        {
            markdown = document.ToMarkdown(options);
        }
        catch (AdfException) when (options.UnknownNodeHandling == AdfUnknownNodeHandling.Throw)
        {
            return;
        }

        FuzzAssert.Equal(markdown, reparsed.ToMarkdown(options), "The document read from its JSON converts to other Markdown");

        // The text of consecutive text nodes with the same marks is written as one text
        if (TrySplitTextNodes(written) is { } splitJson)
        {
            FuzzAssert.Equal(markdown, AdfDocument.Parse(splitJson).ToMarkdown(options), $"Splitting the text nodes changes the Markdown.\nJSON: {FuzzText.Escape(splitJson)}");
        }
    }

    /// <summary>
    /// Splits in two the text nodes of the paragraphs, the headings and the code blocks, which write the text of
    /// consecutive text nodes with the same marks as one text. Returns whether a node was split.
    /// </summary>
    private static bool SplitTextNodes(JsonNode? node)
    {
        var split = false;
        if (node is JsonObject obj)
        {
            if (obj["type"] is JsonValue type && type.TryGetValue<string>(out var typeName) && typeName is "paragraph" or "heading" or "codeBlock" && obj["content"] is JsonArray content)
            {
                for (var i = content.Count - 1; i >= 0; i--)
                {
                    if (content[i] is JsonObject child && child["type"] is JsonValue childType && childType.TryGetValue<string>(out var childTypeName) && childTypeName is "text"
                        && child["text"] is JsonValue textValue && textValue.TryGetValue<string>(out var text) && text.Length >= 2)
                    {
                        // A surrogate pair is not split: each half would not be valid text
                        var index = text.Length / 2;
                        if (char.IsLowSurrogate(text[index]) && char.IsHighSurrogate(text[index - 1]))
                        {
                            index++;
                        }

                        if (index >= text.Length)
                            continue;

                        var second = child.DeepClone().AsObject();
                        second["text"] = text[index..];
                        child["text"] = text[..index];
                        content.Insert(i + 1, second);
                        split = true;
                    }
                }
            }

            foreach (var (_, value) in obj.ToArray())
            {
                split |= SplitTextNodes(value);
            }
        }
        else if (node is JsonArray array)
        {
            foreach (var item in array.ToArray())
            {
                split |= SplitTextNodes(item);
            }
        }

        return split;
    }

    /// <summary>Returns the JSON of the document with its text nodes split in two, or <see langword="null"/> when no node is split.</summary>
    private static string? TrySplitTextNodes(string json)
    {
        // A string with an escaped unpaired surrogate ("\ud800") can be parsed, but not read as a string nor written
        try
        {
            return TryParseNode(json) is { } node && SplitTextNodes(node) ? node.ToJsonString() : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes a text (after 1 option byte) in the blocks that hold text, converts the document to Markdown, and reads the
    /// Markdown back with a CommonMark parser and a GitHub Flavored Markdown one: the text must read back as the same text,
    /// also before a link and in a cell of a pipe table. In the text, U+0001 is a hard break, U+0002 starts another text node (with an underline, which Markdown drops), and U+0003 starts or ends inline
    /// code.
    /// </summary>
    [FuzzTarget("adf-text")]
    [FuzzSeedSource(nameof(GetTextSeeds))]
    [FuzzDictionary(nameof(TextTokens))]
    internal static void Text(byte option, string input)
    {
        var options = new AdfToMarkdownOptions
        {
            HeadingStyle = (option & 0x01) != 0 ? AdfHeadingStyle.Setext : AdfHeadingStyle.Atx,
            UnorderedListMarker = FuzzReader.Pick(['-', '*', '+'], (byte)(option >> 1)),
            LineBreakStyle = (option & 0x80) != 0 ? AdfLineBreakStyle.Backslash : AdfLineBreakStyle.TrailingSpaces,
        };
        var headingLevel = ((option >> 3) % 3) + 1;

        // The line breaks of a heading are <br>, which are not in the plain text: a heading with them is checked below
        var inlines = ReadInlines(input);
        var headingInlines = inlines.Where(node => node is not AdfHardBreak).ToArray();
        AdfNode[] splitInlines = [new AdfText { Text = "1" }, .. inlines];
        var document = new AdfDocument
        {
            Content =
            [
                new AdfParagraph { Content = inlines },
                new AdfParagraph { Content = splitInlines },
                new AdfHeading { Level = headingLevel, Content = headingInlines },
                new AdfBulletList { Content = [new AdfListItem { Content = [new AdfParagraph { Content = inlines }] }] },
                new AdfOrderedList { Content = [new AdfListItem { Content = [new AdfParagraph { Content = inlines }] }] },
                new AdfBlockquote { Content = [new AdfParagraph { Content = inlines }] },
            ],
        };

        var markdown = document.ToMarkdown(options);
        var expected = string.Join('\n', GetText(inlines), GetText(splitInlines), GetHeadingText(headingInlines), GetText(inlines), GetText(inlines), GetText(inlines));
        var expectedLines = GetLines(expected);
        foreach (var parseOptions in TextParseOptions)
        {
            var tree = MarkdownSyntaxTree.ParseText(markdown, parseOptions);
            var actualLines = GetLines(MarkdownPlainTextRenderer.ToPlainText(tree));
            FuzzAssert.True(expectedLines.SequenceEqual(actualLines, StringComparer.Ordinal), $"The Markdown does not read back as the text of the document.\nMarkdown: {FuzzText.Escape(markdown)}\nExpected: {FuzzText.Escape(string.Join('\n', expectedLines))}\nActual: {FuzzText.Escape(string.Join('\n', actualLines))}");

            // The text can only add paragraphs, with its empty lines: a code block reads as the same text
            var nodes = tree.GetRoot().DescendantNodes().ToList();
            FuzzAssert.True(
                !nodes.Any(node => node is MarkdownCodeBlockSyntax or MarkdownHtmlBlockSyntax or MarkdownThematicBreakSyntax or MarkdownRawHtmlSyntax or MarkdownTableSyntax or MarkdownLinkSyntax or MarkdownStrikethroughSyntax or MarkdownEmphasisSyntax)
                    && nodes.OfType<MarkdownHeadingSyntax>().Count() <= 1
                    && nodes.OfType<MarkdownListSyntax>().Count() <= 2
                    && nodes.OfType<MarkdownListItemSyntax>().Count() <= 2
                    && nodes.OfType<MarkdownBlockQuoteSyntax>().Count() <= 1,
                $"The text starts a block or a mark.\nMarkdown: {FuzzText.Escape(markdown)}");
        }

        // The text, then a link: in a paragraph, in a heading, whose line breaks are <br>, and in a cell, whose lines are joined
        // with <br>
        AdfNode[] linkInlines = [.. inlines, new AdfText { Text = "x", Marks = [new AdfLinkMark { Href = LinkDestination }] }];
        var linkParagraph = new AdfParagraph { Content = linkInlines };
        AdfNode[] linkBlocks =
        [
            linkParagraph,
            new AdfHeading { Level = headingLevel, Content = linkInlines },
            new AdfTable { Content = [new AdfTableRow { Content = [new AdfTableHeader { Content = [linkParagraph] }] }] },
        ];
        foreach (var block in linkBlocks)
        {
            var linkMarkdown = new AdfDocument { Content = [block] }.ToMarkdown(options);
            var expectedText = RemoveWhitespace(GetText(inlines) + "x");
            foreach (var parseOptions in TextParseOptions)
            {
                if (block is AdfTable && parseOptions == MarkdownParseOptions.Default)
                    continue;

                var tree = MarkdownSyntaxTree.ParseText(linkMarkdown, parseOptions);
                var actualText = RemoveWhitespace(MarkdownPlainTextRenderer.ToPlainText(tree));
                FuzzAssert.True(expectedText == actualText, $"The Markdown does not read back as the text before the link.\nMarkdown: {FuzzText.Escape(linkMarkdown)}\nExpected: {FuzzText.Escape(expectedText)}\nActual: {FuzzText.Escape(actualText)}");

                var nodes = tree.GetRoot().DescendantNodes().ToList();
                FuzzAssert.True(
                    nodes.OfType<MarkdownLinkSyntax>().ToArray() is [{ IsImage: false, Destination: LinkDestination }]
                        && nodes.OfType<MarkdownTableCellSyntax>().Count() == (block is AdfTable ? 1 : 0)
                        && nodes.OfType<MarkdownHeadingSyntax>().Count() == (block is AdfHeading ? 1 : 0)
                        && nodes.OfType<MarkdownRawHtmlSyntax>().All(node => node.Html is "<br>" && block is not AdfParagraph)
                        && !nodes.Any(node => node is MarkdownCodeBlockSyntax or MarkdownHtmlBlockSyntax or MarkdownThematicBreakSyntax or MarkdownListSyntax or MarkdownBlockQuoteSyntax),
                    $"The text before the link changes the link, or starts a block.\nMarkdown: {FuzzText.Escape(linkMarkdown)}");
            }
        }

        static AdfNode[] ReadInlines(string text)
        {
            var nodes = new List<AdfNode>();
            var isCode = false;
            var isNewNode = false;
            var start = 0;
            for (var i = 0; i <= text.Length; i++)
            {
                if (i < text.Length && text[i] is not ('\u0001' or '\u0002' or '\u0003'))
                    continue;

                if (i > start)
                {
                    List<AdfMark> marks = [];
                    if (isCode)
                    {
                        marks.Add(new AdfCodeMark());
                    }

                    if (isNewNode)
                    {
                        marks.Add(new AdfUnderlineMark());
                    }

                    nodes.Add(new AdfText { Text = text[start..i], Marks = marks });
                }

                if (i < text.Length)
                {
                    switch (text[i])
                    {
                        case '\u0001':
                            nodes.Add(new AdfHardBreak());
                            break;

                        case '\u0002':
                            isNewNode = !isNewNode;
                            break;

                        default:
                            isCode = !isCode;
                            break;
                    }
                }

                start = i + 1;
            }

            return [.. nodes];
        }

        // A hard break is a line ending, and the parser reads the line endings of inline code as spaces. The text of
        // consecutive nodes is one text: a CR that ends a node and a LF that starts the next one are one line ending.
        static string GetText(IEnumerable<AdfNode> nodes)
        {
            var sb = new StringBuilder();
            var code = new StringBuilder();
            foreach (var node in nodes)
            {
                if (node is AdfText text && text.GetMark<AdfCodeMark>() is not null)
                {
                    code.Append(text.Text);
                    continue;
                }

                AppendCode();
                sb.Append(node is AdfText plainText ? plainText.Text : "\n");
            }

            AppendCode();
            return sb.ToString();

            void AppendCode()
            {
                sb.Append(code.ToString().Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' '));
                code.Clear();
            }
        }

        // A heading is one line: its line endings are spaces
        static string GetHeadingText(IEnumerable<AdfNode> nodes) => GetText(nodes).Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');

        // The parser replaces U+0000, and removes the spaces and the tabs that start or end a line, and the empty lines. The
        // converter removes the whitespace that ends a block.
        static string[] GetLines(string text) => text.Replace('\0', '\uFFFD').Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();
    }

    /// <summary>
    /// Writes a text (after 1 option byte) in text nodes with marks, converts the document to Markdown, and reads the Markdown
    /// back: each character that is not whitespace must have the marks of its node, in a paragraph and in a cell of a pipe table.
    /// In the text, U+0001 is a hard break, and U+0002 to U+0008 start or end a mark: strong, emphasis, strikethrough, code,
    /// subscript, superscript and link. The text is also the name of the cards and of the media in a link, which must be written
    /// in this link only.
    /// </summary>
    [FuzzTarget("adf-marks")]
    [FuzzSeedSource(nameof(GetMarkSeeds))]
    [FuzzDictionary(nameof(MarkTokens))]
    internal static void TextMarks(byte option, string input)
    {
        var options = new AdfToMarkdownOptions
        {
            EmphasisMarker = (option & 0x01) != 0 ? AdfEmphasisMarker.Underscore : AdfEmphasisMarker.Asterisk,
            LineBreakStyle = (option & 0x02) != 0 ? AdfLineBreakStyle.Backslash : AdfLineBreakStyle.TrailingSpaces,
        };

        // The parsers do not read an unpaired surrogate as the same kind of character: it is replaced, as an encoding does
        input = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(input));

        var inlines = new List<AdfNode>();
        var expected = new List<(char Character, Marks Marks)>();
        var hasStrike = false;
        var marks = Marks.None;
        var start = 0;
        for (var i = 0; i <= input.Length; i++)
        {
            if (i < input.Length && input[i] is not (>= '\u0001' and <= '\u0008'))
                continue;

            if (i > start)
            {
                var text = input[start..i];
                inlines.Add(new AdfText { Text = text, Marks = CreateMarks(marks) });
                AppendCharacters(expected, text, marks);
                hasStrike |= (marks & Marks.Strike) != Marks.None;
            }

            if (i < input.Length)
            {
                if (input[i] is '\u0001')
                {
                    inlines.Add(new AdfHardBreak { Marks = CreateMarks(marks & ~Marks.Code) });
                }
                else
                {
                    marks ^= (Marks)(1 << (input[i] - '\u0002'));
                }
            }

            start = i + 1;
        }

        var paragraph = new AdfParagraph { Content = inlines };
        foreach (var isInTable in new[] { false, true })
        {
            AdfNode block = isInTable ? new AdfTable { Content = [new AdfTableRow { Content = [new AdfTableHeader { Content = [paragraph] }] }] } : paragraph;
            var markdown = new AdfDocument { Content = [block] }.ToMarkdown(options);
            foreach (var parseOptions in TextParseOptions)
            {
                // The strikethrough and the tables are extensions of GitHub Flavored Markdown
                if ((isInTable || hasStrike) && parseOptions == MarkdownParseOptions.Default)
                    continue;

                var html = MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText(markdown, parseOptions));
                var actual = ReadCharacters(html);
                FuzzAssert.True(expected.SequenceEqual(actual), $"The Markdown does not read back as the text with its marks.\nMarkdown: {FuzzText.Escape(markdown)}\nHTML: {FuzzText.Escape(html)}\nExpected: {Format(expected)}\nActual: {Format(actual)}");
            }
        }

        CheckNodesInALink(string.Concat(input.Where(c => c is not (>= '\u0001' and <= '\u0008'))), options);

        static AdfMark[] CreateMarks(Marks marks)
        {
            var result = new List<AdfMark>();
            if ((marks & Marks.Strong) != Marks.None)
            {
                result.Add(new AdfStrongMark());
            }

            if ((marks & Marks.Emphasis) != Marks.None)
            {
                result.Add(new AdfEmphasisMark());
            }

            if ((marks & Marks.Strike) != Marks.None)
            {
                result.Add(new AdfStrikeMark());
            }

            if ((marks & Marks.Code) != Marks.None)
            {
                result.Add(new AdfCodeMark());
            }

            if ((marks & Marks.Subscript) != Marks.None)
            {
                result.Add(new AdfSubSupMark { Type = AdfSubSupType.Subscript });
            }

            if ((marks & Marks.Superscript) != Marks.None)
            {
                result.Add(new AdfSubSupMark { Type = AdfSubSupType.Superscript });
            }

            if ((marks & Marks.Link) != Marks.None)
            {
                result.Add(new AdfLinkMark { Href = LinkDestination });
            }

            return [.. result];
        }

        static void AppendCharacters(List<(char Character, Marks Marks)> characters, string text, Marks marks)
        {
            foreach (var c in text)
            {
                if (!char.IsWhiteSpace(c))
                {
                    characters.Add((c is '\0' ? '\uFFFD' : c, marks));
                }
            }
        }

        // The other tags are the ones of the blocks, the line breaks, and the links of the email addresses of the text
        static List<(char Character, Marks Marks)> ReadCharacters(string html)
        {
            var result = new List<(char Character, Marks Marks)>();
            var open = new Stack<Marks>();
            var index = 0;
            while (index < html.Length)
            {
                if (html[index] is not '<')
                {
                    var end = html.IndexOf('<', index, StringComparison.Ordinal);
                    end = end < 0 ? html.Length : end;
                    AppendCharacters(result, WebUtility.HtmlDecode(html[index..end]), open.Aggregate(Marks.None, (current, mark) => current | mark));
                    index = end;
                    continue;
                }

                var tagEnd = html.IndexOf('>', index, StringComparison.Ordinal) + 1;
                var tag = html[index..tagEnd];
                index = tagEnd;
                if (tag.StartsWith("</", StringComparison.Ordinal))
                {
                    _ = open.Pop();
                }
                else if (tag is not ("<br />" or "<br>"))
                {
                    open.Push(tag switch
                    {
                        "<strong>" => Marks.Strong,
                        "<em>" => Marks.Emphasis,
                        "<del>" => Marks.Strike,
                        "<code>" => Marks.Code,
                        "<sub>" => Marks.Subscript,
                        "<sup>" => Marks.Superscript,
                        "<a href=\"" + LinkDestination + "\">" => Marks.Link,
                        _ => Marks.None,
                    });
                }
            }

            return result;
        }

        static string Format(List<(char Character, Marks Marks)> characters) => string.Join(' ', characters.Select(item => FuzzText.Escape(item.Character.ToString()) + ":" + item.Marks));
    }

    /// <summary>
    /// Writes the nodes that are links themselves, with a link mark: the Markdown must have one link, the one of the mark, whose
    /// text is the name of the node.
    /// </summary>
    private static void CheckNodesInALink(string text, AdfToMarkdownOptions options)
    {
        const string NodeUrl = "https://example.com/node";

        // A blank line ends the paragraph, and the link
        text = text.Replace('\r', ' ').Replace('\n', ' ');
        var expectedText = RemoveWhitespace(text);
        if (expectedText.Length == 0)
            return;

        AdfMark[] marks = [new AdfLinkMark { Href = LinkDestination }];
        var data = JsonSerializer.SerializeToElement(new Dictionary<string, string>(StringComparer.Ordinal) { ["name"] = text });
        AdfNode[] blocks =
        [
            new AdfParagraph { Content = [new AdfInlineCard { Url = NodeUrl, Data = data, Marks = marks }] },
            new AdfParagraph { Content = [new AdfMediaInline { Type = AdfMediaType.Link, Id = "id", Alt = text, Marks = marks }] },
            new AdfParagraph { Content = [new AdfMedia { Type = AdfMediaType.Link, Id = "id", Alt = text, Marks = marks }] },
            new AdfParagraph { Content = [new AdfBlockCard { Url = NodeUrl, Data = data, Marks = marks }] },
            new AdfMediaSingle { Content = [new AdfMedia { Type = AdfMediaType.Link, Id = "id", Alt = text, Marks = marks }] },
            new AdfMediaSingle { Content = [new AdfMedia { Type = AdfMediaType.Link, Id = "id", Alt = text }], Marks = marks },
        ];

        options.MediaUrlResolver = _ => NodeUrl;
        foreach (var block in blocks)
        {
            foreach (var isInTable in new[] { false, true })
            {
                AdfNode content = isInTable ? new AdfTable { Content = [new AdfTableRow { Content = [new AdfTableHeader { Content = [block] }] }] } : block;
                var markdown = new AdfDocument { Content = [content] }.ToMarkdown(options);
                foreach (var parseOptions in TextParseOptions)
                {
                    if (isInTable && parseOptions == MarkdownParseOptions.Default)
                        continue;

                    var tree = MarkdownSyntaxTree.ParseText(markdown, parseOptions);
                    FuzzAssert.True(
                        tree.GetRoot().DescendantNodes().OfType<MarkdownLinkSyntax>().ToArray() is [{ IsImage: false, Destination: LinkDestination }],
                        $"The link of the mark is not the only link.\nMarkdown: {FuzzText.Escape(markdown)}");

                    var actualText = RemoveWhitespace(MarkdownPlainTextRenderer.ToPlainText(tree));
                    FuzzAssert.True(expectedText == actualText, $"The text of the link is not the name of the node.\nMarkdown: {FuzzText.Escape(markdown)}\nExpected: {FuzzText.Escape(expectedText)}\nActual: {FuzzText.Escape(actualText)}");
                }
            }
        }
    }

    private static string RemoveWhitespace(string text) => string.Concat(text.Replace('\0', '\uFFFD').Where(c => !char.IsWhiteSpace(c)));

    [Flags]
    private enum Marks
    {
        None = 0,
        Strong = 1 << 0,
        Emphasis = 1 << 1,
        Strike = 1 << 2,
        Code = 1 << 3,
        Subscript = 1 << 4,
        Superscript = 1 << 5,
        Link = 1 << 6,
    }

    /// <summary>
    /// Writes a text (after 5 option bytes, the options of the Markdown) in the attributes that the Markdown holds, such as
    /// the text and the color of a status, the language of a code block, the URL of a card, the text of an emoji, the
    /// title of an expand, and the destination and the title of a link, and in the code of code blocks, in blocks, lists,
    /// quotes and tables, and among inline nodes. The Markdown is read back with CommonMark parsers (see
    /// <see cref="ParseOptions"/>): no character of the text may be read as raw HTML. The only raw HTML is the tags the
    /// converter writes itself. When the schemes of the URLs are limited, no link can have another one. Each node is written alone in a paragraph and in a table, so that the Markdown of another
    /// one, such as the backticks of a code span, does not hide what it writes, and then all together.
    /// </summary>
    [FuzzTarget("adf-attributes")]
    [FuzzSeedSource(nameof(GetAttributeSeeds))]
    [FuzzDictionary(nameof(AttributeTokens))]
    internal static void Attributes(ReadOnlySpan<byte> data)
    {
        var options = ReadOptions(ref data);
        var extraOptions = FuzzReader.ReadByte(ref data);
        if ((extraOptions & 0x01) != 0)
        {
            options.StatusFormat = "**{text}** ({color})";
        }

        // The Markdown of the formats is not checked: the default format of the mentions has no link
        if ((extraOptions & 0x02) != 0)
        {
            options.AllowedUrlSchemes = ["https"];
            options.MentionFormat = "@{text}";
        }

        var text = FuzzText.Decode(data);
        CheckFormats(text);
        options.MediaUrlResolver = media => media.Type is AdfMediaType.External ? null : text;

        AdfNode[] attributeInlines =
        [
            new AdfStatus { Text = text, Color = text },
            new AdfEmoji { ShortName = text, Text = text },
            new AdfEmoji { ShortName = text, Fallback = text },
            new AdfEmoji { ShortName = text },
            new AdfMention { Id = text, Text = text },
            new AdfDate { Timestamp = text },
            new AdfInlineCard { Url = text },
            new AdfInlineExtension { ExtensionKey = "key", ExtensionType = "type", Text = text },
            new AdfMediaInline { Type = AdfMediaType.File, Id = "id", Alt = text },
            new AdfText { Text = "b", Marks = [new AdfLinkMark { Href = text, Title = text }] },
            new AdfText { Text = text, Marks = [new AdfLinkMark { Href = text, Title = text }, new AdfStrongMark()] },

            // Text, then a code span: an extended autolink of the text would read into the code span
            new AdfText { Text = text },
            new AdfText { Text = text, Marks = [new AdfCodeMark()] },
            new AdfText { Text = text, Marks = [new AdfSubSupMark { Type = AdfSubSupType.Subscript }] },

            // A block among inline nodes is written on one line
            CodeBlock(),
        ];

        // Code spans one after the other, before or after another one: their backticks must not join into one run
        AdfNode[] codeSpans = [new AdfStatus { Text = text }, new AdfText { Text = text, Marks = [new AdfCodeMark()] }, CodeBlock()];
        AdfNode[] neighbors = [new AdfStatus { Text = "a" }, new AdfText { Text = "a", Marks = [new AdfCodeMark()] }];
        var adjacent = codeSpans.SelectMany(node => neighbors.SelectMany(neighbor => new[] { new AdfParagraph { Content = [neighbor, node] }, new AdfParagraph { Content = [node, neighbor] } }));

        AdfNode[] isolated = [.. attributeInlines.SelectMany(inline => WithTable(new AdfParagraph { Content = [new AdfText { Text = "a " }, inline, new AdfText { Text = " c" }] })), .. adjacent.SelectMany(WithTable), .. GetBlocks([new AdfText { Text = "x" }]).SelectMany(WithTable)];
        AdfNode[] combined = [.. GetBlocks([new AdfText { Text = "a " }, .. attributeInlines, new AdfText { Text = " c" }])];
        foreach (var blocks in new[] { isolated, combined })
        {
            var markdown = new AdfDocument { Content = blocks }.ToMarkdown(options);
            foreach (var parseOptions in ParseOptions)
            {
                foreach (var node in MarkdownSyntaxTree.ParseText(markdown, parseOptions).GetRoot().DescendantNodes())
                {
                    var html = node switch
                    {
                        MarkdownRawHtmlSyntax rawHtml => rawHtml.Html,
                        MarkdownHtmlBlockSyntax htmlBlock => htmlBlock.Html,
                        _ => null,
                    };

                    if (html is not null)
                    {
                        FuzzAssert.False(ConverterTags().Replace(html, "").Contains('<', StringComparison.Ordinal), $"The text of an attribute or of a code block is read as raw HTML.\nHTML: {FuzzText.Escape(html)}\nMarkdown: {FuzzText.Escape(markdown)}");
                    }

                    // The parser makes the links of the extended autolinks, such as an email address of the text
                    var destination = node switch
                    {
                        MarkdownLinkSyntax link => link.Destination,
                        MarkdownAutolinkSyntax { IsExtended: false } autolink => autolink.Destination,
                        _ => null,
                    };

                    if (options.AllowedUrlSchemes is not null && destination is not null)
                    {
                        // The browsers ignore the control characters and the spaces at the start, and the tabs and the line endings
                        var scheme = UrlScheme().Match(destination).Groups["scheme"].Value.ReplaceLineEndings("").Replace("\t", "", StringComparison.Ordinal);
                        FuzzAssert.True(scheme.Length == 0 || scheme.Equals("https", StringComparison.OrdinalIgnoreCase), $"A link has a scheme that is not allowed.\nDestination: {FuzzText.Escape(destination)}\nMarkdown: {FuzzText.Escape(markdown)}");
                    }
                }
            }
        }

        // The block, then the block alone in a table: the cells of a pipe table are flattened into one line
        static AdfNode[] WithTable(AdfNode block) => [block, new AdfTable { Content = [new AdfTableRow { Content = [new AdfTableCell { Content = [block] }] }] }];

        AdfCodeBlock CodeBlock() => new() { Language = text, Content = [new AdfText { Text = text }] };

        IEnumerable<AdfNode> GetBlocks(AdfNode[] inlines) =>
        [
            new AdfParagraph { Content = inlines },
            new AdfHeading { Level = 2, Content = inlines },
            CodeBlock(),
            new AdfBlockquote { Content = [CodeBlock()] },
            new AdfBlockCard { Url = text },
            new AdfEmbedCard { Url = text },
            new AdfExtension { ExtensionKey = "key", ExtensionType = "type", Text = text },
            new AdfMediaSingle { Content = [new AdfMedia { Type = AdfMediaType.External, Url = text, Alt = text }, new AdfCaption { Content = inlines }] },
            new AdfMediaGroup { Content = [new AdfMedia { Type = AdfMediaType.File, Id = "id", Alt = text }] },
            new AdfExpand { Title = text, Content = [new AdfParagraph { Content = inlines }] },
            new AdfPanel { PanelType = AdfPanelType.Info, Content = [new AdfParagraph { Content = inlines }] },
            new AdfBulletList { Content = [new AdfListItem { Content = [new AdfParagraph { Content = inlines }, new AdfNestedExpand { Title = text, Content = [new AdfParagraph { Content = inlines }] }, CodeBlock()] }] },
            new AdfTaskList { Content = [new AdfTaskItem { State = AdfTaskState.ToDo, Content = inlines }] },
            new AdfTable
            {
                Content =
                [
                    new AdfTableRow { Content = [new AdfTableHeader { Content = [new AdfParagraph { Content = inlines }] }, new AdfTableHeader { Content = [CodeBlock()] }] },
                    new AdfTableRow { Content = [new AdfTableCell { Content = [new AdfParagraph { Content = inlines }] }, new AdfTableCell { Content = [new AdfNestedExpand { Title = text, Content = [new AdfParagraph { Content = inlines }] }, new AdfBlockCard { Url = text }] }] },
                ],
            },
        ];
    }

    /// <summary>The values of a format are written as text, also when they hold the placeholders of the format.</summary>
    private static void CheckFormats(string text)
    {
        // Another value than the text, with the same characters
        var other = "1" + text;
        var name = text.TrimStart('@');
        var options = new AdfToMarkdownOptions { MentionFormat = "¦{id}¦{text}¦{id}¦", StatusFormat = "¦{color}¦{text}¦{color}¦" };
        Check(new AdfMention { Id = other, Text = text }, $"¦{other}¦{name}¦{other}¦");

        // A status is one line
        var line = ToLine(text);
        var otherLine = ToLine(other);
        Check(new AdfStatus { Text = text, Color = other }, $"¦{otherLine}¦{line}¦{otherLine}¦");

        void Check(AdfNode node, string expectedText)
        {
            var actual = ToMarkdown(node);
            var expected = ToMarkdown(new AdfText { Text = expectedText });
            FuzzAssert.Equal(expected, actual, $"The values of the format of a {node.Kind} are not written as text");
        }

        string ToMarkdown(AdfNode node) => new AdfDocument { Content = [new AdfParagraph { Content = [node] }] }.ToMarkdown(options);

        static string ToLine(string value) => value.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');
    }

    [GeneratedRegex("""^[\x00-\x20]*(?<scheme>[a-z][a-z0-9+.\-\t\r\n]*):""", RegexOptions.ExplicitCapture | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex UrlScheme();

    /// <summary>The tags the converter writes: the marks that Markdown has no delimiter for or cannot delimit, the line breaks of a pipe table cell, and the elements of the HTML styles.</summary>
    [GeneratedRegex("""</?(?:sub|sup|strong|em|del|br|details|summary|div|table|tr|td|th)(?: (?:colspan|rowspan)="[0-9]+"| data-panel-type="[a-z]+")*>""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex ConverterTags();

    private static JsonNode? TryParseNode(string json)
    {
        // JsonNode rejects what JsonDocument accepts, such as duplicate property names
        try
        {
            return JsonNode.Parse(json);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static AdfToMarkdownOptions ReadOptions(ref ReadOnlySpan<byte> data)
    {
        var b0 = FuzzReader.ReadByte(ref data);
        var b1 = FuzzReader.ReadByte(ref data);
        var b2 = FuzzReader.ReadByte(ref data);
        var b3 = FuzzReader.ReadByte(ref data);
        return new AdfToMarkdownOptions
        {
            HeadingStyle = Pick<AdfHeadingStyle>(b0),
            EmphasisMarker = Pick<AdfEmphasisMarker>(b0 >> 2),
            CodeBlockStyle = Pick<AdfCodeBlockStyle>(b0 >> 4),
            CodeBlockFenceCharacter = (b0 & 0x40) != 0 ? '~' : '`',
            UnorderedListMarker = FuzzReader.Pick(['-', '*', '+'], b1),
            ThematicBreak = (b1 & 0x04) != 0 ? "***" : "---",
            LineBreakStyle = Pick<AdfLineBreakStyle>(b1 >> 3),
            PanelStyle = Pick<AdfPanelStyle>(b1 >> 5),
            ExpandStyle = Pick<AdfExpandStyle>(b2),
            TableStyle = Pick<AdfTableStyle>(b2 >> 2),
            MediaRendering = Pick<AdfMediaRendering>(b2 >> 4),
            EmojiRendering = Pick<AdfEmojiRendering>(b2 >> 6),
            TaskListStyle = Pick<AdfTaskListStyle>(b3),
            DecisionListStyle = Pick<AdfDecisionListStyle>(b3 >> 2),
            UnknownNodeHandling = Pick<AdfUnknownNodeHandling>(b3 >> 4),
            MentionFormat = (b3 & 0x40) != 0 ? "[{text}]({id})" : "@{text}",
            DateFormat = (b3 & 0x80) != 0 ? "O" : "yyyy-MM-dd",
        };

        static T Pick<T>(int value)
            where T : struct, Enum => FuzzReader.Pick(Enum.GetValues<T>(), (byte)value);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextSeeds()
    {
        // The texts of the unit tests of the escaping
        string[] texts =
        [
            "1. a", "2024) a", "1.", "+ a", "- a", "* a", "-", "=", "== ", "===", "---", "- - -", "___", "# a", "###### a", "#", "a #", "Issue ##", "C#",
            "> a", "    a", "\ta", "   1) a", "```", "~~~", "<div>", "[a]: b", "&amp; &copy; &#169; &#x41;", "R&D, a & b, &copy and &;",
            "+1, 3.14, 1234567890. and = b", "See 1. and + b", "a\n1. b\r\n# c\r+ d", "a\n\n    b", "a  \nb", "a\\", "first\u00011. item",
            "first\u0001    code", "1\u0002. a", "&amp\u0002;", "\u0003a\n1. b\u0003", "x\u0003 \u0003y", "x\u0003`a\u0003y", "x\u0003 a \u0003y",
            "Issue \u0003#1\u0003 - done", "Look!", "Look\\!", "use ~a~ here", "a\u0001b", "\u0001\u0001a", "\u0003a\\|b\u0003", "a|b", "a\\",
        ];

        for (var i = 0; i < texts.Length; i++)
        {
            yield return FuzzSeed.FromText("text-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), [(byte)(i * 37)], texts[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMarkSeeds()
    {
        // The texts of the unit tests of the marks. The escapes have four digits: "\u0002a" is a strong "a".
        string[] texts =
        [
            "\u0002Name:\u0002value", "Status\u0002:\u0002 ok", "a\u0002(b)\u0002c", "a\u0004(b)\u0004c", "\u0003\"quoted\"\u0003s", "x\u0002\u00072\u0007\u0002",
            "\u0002a\u0005b\u0005\u0002", "\u0002a\u0004b\u0004\u0002", "a\u0003b\u0003c", "a\u0002b\u0002c", "\u0002a\u0002\u0003b\u0003", "\u0003a\u0002b\u0002c\u0003",
            "\u0003a\u0002b\u0003c\u0002", "\u0004a\u0004\u0002b\u0002\u0004c\u0004", "\u0002a\u0008b\u0008c\u0002", "\u0008a\u0002b\u0008\u0002c", "Look!\u0008here\u0008",
            "\u0002*\u0002\u0003a\u0003", "\u0002€5\u0002x", "\u0002日本（語）\u0002です", "a\u0005\u0003`\u0003\u0005b", "\u0006a\u0006\u0007b\u0007\u0006\u0003c\u0003\u0006",
            "\u0002a\u0001b\u0002", "\u0002a\u0001\u0001b\u0001\u0002", "\u0002 a \u0002b", "\u0002a\n\nb\u0002", "\u0005a|b\u0005", "\u0005a\\|b\u0005", "\u0002a*b_c~d\u0002",

            // The names of the cards and of the media in a link
            "card", "a*b", "https://example.com/[a]", "[a](https://example.com/)", "![a](b)", "<https://example.com/>", "a@example.com", "Look!", "a|b",
        ];

        for (var i = 0; i < texts.Length; i++)
        {
            for (var option = 0; option < 4; option++)
            {
                yield return FuzzSeed.FromText(FormattableString.Invariant($"marks-{i}-{option}"), [(byte)option], texts[i]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAttributeSeeds()
    {
        // The attributes of the unit tests of the escaping
        string[] texts =
        [
            "In progress", "a`<img src=x onerror=alert(1)>`b", "`<img src=x onerror=alert(1)>", "a``b`<img>", "<b>x</b>\n# y",
            "a|<img src=x onerror=alert(1)>", "c#", "js\n```\n<img src=x onerror=alert(1)>", "js\r<div>", "js `x`", "~~~", "<script>",
            "img src=x onerror=alert(1)", "img src=x\nonerror=alert(1)", "x><img src=x onerror=alert(1)>", "https://example.com/><img src=x onerror=alert(1)>",
            "https://example.com/`a", "script>", "a:b", "mailto:a@example.com", "https://example.com/a\\b|c", "https://example.com/(a", "C:\\a\\b",
            "a\u00A0b`c", "</summary><img src=x onerror=alert(1)>\n\n<script>alert(\"&\")</script>", "a\r\nb 😀 é", "a\n# b <img>",
            "a\n\n<img src=x onerror=alert(1)> `b` [c] | &amp;", ":grinning:", "<img src=x onerror=alert(1)>\n  if (a | b)\r\n\n`x`\n",
            "a\r<img src=x onerror=alert(1)>\r\nb", "see https://example.com/x a <img src=x onerror=alert(1)>", "www.example.com/ <img src=x onerror=alert(1)>",
            "mailto:a@example.com <img src=x onerror=alert(1)>", "HTTP://example.com/\\<img src=x onerror=alert(1)>", "/https:/ <img src=x onerror=alert(1)>",
            "ww <img src=x onerror=alert(1)>", "https://example.com/x y <img src=x onerror=alert(1)>", "<img src=x onerror=alert(1)> www.example.com",
            "<img src=x onerror=alert(1)> https://example.com", "<img src=x onerror=alert(1)> whttps://example.com", "`<img src=x onerror=alert(1)>",
            "javascript:alert(1)", " java\nscript:alert(1)", "java&#115;cript:alert(1)", "javascript&colon;alert(1)", "a@example.com",
            "{text}", "{id}", "{color}", "{id}{text}{color}", "{te{id}xt}", "@{text}",
        ];

        // The option bytes (see ReadOptions): the default options; the HTML expands and panels, pipe tables, a tilde fence,
        // short names of emoji, links for media and mentions, and a status format that escapes the text; the HTML expands
        // and tables, indented code blocks and underscores; indented code blocks in pipe tables
        (string Name, byte[] Prefix)[] optionSets =
        [
            ("defaults", [0x00, 0x00, 0x00, 0x00, 0x00]),
            ("html", [0x41, 0x60, 0x55, 0x40, 0x01]),
            ("html-table", [0x14, 0x28, 0x04, 0x80, 0x00]),
            ("indented", [0x10, 0x00, 0x00, 0x00, 0x00]),
            ("https-only", [0x00, 0x00, 0x00, 0x00, 0x02]),
        ];

        for (var i = 0; i < texts.Length; i++)
        {
            foreach (var (name, prefix) in optionSets)
            {
                yield return FuzzSeed.FromText(FormattableString.Invariant($"attribute-{i}-{name}"), prefix, texts[i]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        var assembly = typeof(AtlassianDataFormatFuzzTargets).Assembly;
        const string Prefix = "Seeds/adf/";

        // The names of the resources use the directory separator of the OS that built the project (%(RecursiveDir))
        var index = 0;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.Replace('\\', '/').StartsWith(Prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var text = FuzzResources.ReadText(assembly, name);
            byte[] prefix = [(byte)(index * 37), (byte)(index * 101), (byte)(index * 13), (byte)(index * 7)];
            index++;
            yield return FuzzSeed.FromText(name.Replace('\\', '/')[Prefix.Length..], prefix, text);
        }
    }
}
