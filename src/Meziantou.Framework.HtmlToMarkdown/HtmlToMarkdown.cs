using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Meziantou.Framework.WebPlatform;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework;

/// <summary>Converts HTML fragments to Markdown text.</summary>
public static partial class HtmlToMarkdown
{
    // The characters EscapeMarkdown may rewrite: text without any of them is returned unchanged
    private static readonly SearchValues<char> MarkdownSpecialCharacters = SearchValues.Create("\\*_`[]|<>&~^-#+");

    // The characters for which char.IsWhiteSpace returns true, except ' '
    private static readonly SearchValues<char> WhiteSpaceExceptSpace = CreateWhiteSpaceExceptSpace();

    /// <summary>Converts an HTML fragment to Markdown using default options.</summary>
    /// <param name="html">The HTML fragment to convert.</param>
    /// <returns>The converted Markdown text.</returns>
    public static string Convert(string html)
    {
        return Convert(html, new HtmlToMarkdownOptions());
    }

    /// <summary>Converts an HTML fragment to Markdown using the specified options.</summary>
    /// <param name="html">The HTML fragment to convert.</param>
    /// <param name="options">The conversion options.</param>
    /// <returns>The converted Markdown text.</returns>
    public static string Convert(string html, HtmlToMarkdownOptions options)
    {
        if (string.IsNullOrWhiteSpace(html))
            return "";

        var document = HtmlDocumentParser.ParseDocument("<body>" + html + "</body>");
        var body = document.Body!;
        var state = new ConversionState(options, body);
        ConvertDescendants(body, state);
        var result = ConvertChildNodes(body, state);
        return result.Trim('\n', '\r');
    }

    // =========================================================================
    // Core traversal
    // =========================================================================

    /// <summary>
    /// Converts every descendant of <paramref name="root"/> bottom-up using an explicit
    /// stack, so that deeply nested documents cannot overflow the call stack. Every node
    /// is converted before any of its ancestors, and the result is recorded in
    /// <paramref name="state"/> for the ancestor to read back.
    /// </summary>
    private static void ConvertDescendants(Node root, ConversionState state)
    {
        var stack = new Stack<(Node Node, bool ChildrenConverted)>();
        PushChildren(stack, root);

        while (stack.Count > 0)
        {
            var (node, childrenConverted) = stack.Pop();
            if (childrenConverted)
            {
                state.SetConverted(node, ConvertNode(node, state));
                continue;
            }

            stack.Push((node, ChildrenConverted: true));
            if (!IsOpaqueElement(node))
                PushChildren(stack, node);
        }

        static void PushChildren(Stack<(Node Node, bool ChildrenConverted)> stack, Node parent)
        {
            for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
                stack.Push((child, ChildrenConverted: false));
        }
    }

    /// <summary>
    /// Gets a value indicating whether an element is converted from its raw text or outer
    /// HTML. The descendants of such an element are never read back, so the traversal does
    /// not need to convert them.
    /// </summary>
    private static bool IsOpaqueElement(Node node)
    {
        return node is Element el && el.LocalName is "pre" or "code" or "script" or "style" or "noscript";
    }

    private static string ConvertNode(Node node, ConversionState state)
    {
        return node switch
        {
            Text text => ConvertText(text, state),
            Element element => ConvertElement(element, state),
            _ => "",
        };
    }

    private static string ConvertText(Text text, ConversionState state)
    {
        var whiteSpace = state.Options.UseCssWhiteSpace ? state.GetWhiteSpace(text.ParentElement) : WhiteSpaceMode.Collapse;
        if (whiteSpace is WhiteSpaceMode.Collapse)
            return ConvertTextSegment(CollapseWhitespace(text.Data), state);

        return ConvertPreservedWhiteSpaceText(text, whiteSpace, state);
    }

    private static string ConvertTextSegment(string content, ConversionState state)
    {
        if (state.Options.UseSimplePunctuation)
            content = ApplySimplePunctuation(content);

        content = EscapeMarkdown(content, state.Options);
        if (state.Options.EmojiShortcodeMode is not EmojiShortcodeMode.None)
        {
            content = ReplaceEmojiWithShortcodes(content, state.Options.EmojiShortcodeMode);
        }

        return content;
    }

    /// <summary>
    /// Converts a text whose style preserves its line breaks, its spaces, or both. A preserved line break becomes a hard
    /// line break. A run of preserved spaces keeps one space, and writes the other ones as <c>&amp;nbsp;</c> because a
    /// renderer collapses consecutive spaces: all of them at the start of a line, where Markdown removes the indentation.
    /// </summary>
    private static string ConvertPreservedWhiteSpaceText(Text text, WhiteSpaceMode whiteSpace, ConversionState state)
    {
        var data = text.Data.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (whiteSpace is WhiteSpaceMode.PreserveSpaces)
            data = data.Replace('\n', ' ');

        var lineBreak = text.ParentElement is { } parent && (parent.LocalName is "td" or "th" || IsInTableCell(parent))
            ? "<br>"
            : GetHardLineBreak(state);

        var sb = new StringBuilder(data.Length);
        var lines = data.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
                sb.Append(lineBreak);

            var line = lines[i];
            if (whiteSpace is WhiteSpaceMode.PreserveBreaks)
            {
                // Collapsible spaces around a preserved line break are removed, as a browser does
                line = CollapseWhitespace(line);
                if (i > 0)
                    line = line.TrimStart(' ');

                if (i < lines.Length - 1)
                    line = line.TrimEnd(' ');
            }

            // A line between two preserved line breaks has to hold something: a line made of nothing but spaces
            // would be a blank line, which ends the paragraph
            if (line.Length == 0)
            {
                if (i > 0 && i < lines.Length - 1)
                    sb.Append("&nbsp;");
            }
            else if (whiteSpace is WhiteSpaceMode.PreserveBreaks)
            {
                sb.Append(ConvertTextSegment(line, state));
            }
            else
            {
                // A tab advances to a multiple of 8 columns from the start of the line, which can be in a previous text
                var startColumn = i == 0 && line.Contains('\t', StringComparison.Ordinal) ? state.GetStartColumn(text) : 0;
                AppendPreservedSpaces(sb, ConvertTextSegment(ExpandTabs(line, startColumn), state));
            }
        }

        return sb.ToString();

        static void AppendPreservedSpaces(StringBuilder sb, string line)
        {
            var index = 0;
            while (index < line.Length)
            {
                if (line[index] is not ' ')
                {
                    sb.Append(line[index]);
                    index++;
                    continue;
                }

                var start = index;
                while (index < line.Length && line[index] is ' ')
                    index++;

                for (var i = start; i < index; i++)
                {
                    if (i == start && start > 0)
                    {
                        sb.Append(' ');
                    }
                    else
                    {
                        sb.Append("&nbsp;");
                    }
                }
            }
        }

        // A tab advances to the next multiple of 8 columns, the default tab-size of CSS
        static string ExpandTabs(string line, int startColumn)
        {
            if (!line.Contains('\t', StringComparison.Ordinal))
                return line;

            var sb = new StringBuilder(line.Length + 8);
            foreach (var c in line)
            {
                if (c is '\t')
                {
                    sb.Append(' ', TabSize - ((startColumn + sb.Length) % TabSize));
                }
                else
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }
    }

    private const int TabSize = 8;

    private static string GetHardLineBreak(ConversionState state)
    {
        return state.Options.LineBreakStyle == LineBreakStyle.Backslash ? "\\\n" : "  \n";
    }

    /// <summary>Reads the <c>white-space</c> and <c>white-space-collapse</c> declarations of the style attribute of an element.</summary>
    private static WhiteSpaceMode? GetDeclaredWhiteSpace(Element element)
    {
        var style = element.GetAttribute("style");
        if (string.IsNullOrEmpty(style))
            return null;

        // An important declaration wins over the normal ones; otherwise the last valid declaration wins
        WhiteSpaceMode? result = null;
        var resultIsImportant = false;
        foreach (var (property, value, isImportant) in GetCssDeclarations(style))
        {
            if (resultIsImportant && !isImportant)
                continue;

            WhiteSpaceMode? mode;
            if (property.Equals("white-space", StringComparison.OrdinalIgnoreCase))
            {
                mode = ParseWhiteSpaceShorthand(value, out var isInherited);
                if (isInherited)
                {
                    result = null;
                    resultIsImportant = isImportant;
                    continue;
                }
            }
            else if (property.Equals("white-space-collapse", StringComparison.OrdinalIgnoreCase))
            {
                mode = ParseWhiteSpaceCollapse(value, out var isInherited);
                if (isInherited)
                {
                    result = null;
                    resultIsImportant = isImportant;
                    continue;
                }
            }
            else
            {
                continue;
            }

            // An invalid declaration is ignored: the previous one still applies
            if (mode is not null)
            {
                result = mode;
                resultIsImportant = isImportant;
            }
        }

        return result;

        static WhiteSpaceMode? ParseWhiteSpaceShorthand(string value, out bool isInherited)
        {
            isInherited = false;
            switch (value.ToLowerInvariant())
            {
                case "normal" or "nowrap" or "initial":
                    return WhiteSpaceMode.Collapse;
                case "pre" or "pre-wrap" or "break-spaces":
                    return WhiteSpaceMode.Preserve;
                case "pre-line":
                    return WhiteSpaceMode.PreserveBreaks;
                case "inherit" or "unset" or "revert" or "revert-layer":
                    isInherited = true;
                    return null;
            }

            // The longhand values, such as "preserve nowrap"
            WhiteSpaceMode? result = null;
            foreach (var part in value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.Equals("wrap", StringComparison.OrdinalIgnoreCase) || part.Equals("nowrap", StringComparison.OrdinalIgnoreCase))
                    continue;

                var collapse = ParseWhiteSpaceCollapse(part, out var partIsInherited);
                if (collapse is null || partIsInherited || result is not null)
                    return null;

                result = collapse;
            }

            return result;
        }

        static WhiteSpaceMode? ParseWhiteSpaceCollapse(string value, out bool isInherited)
        {
            isInherited = false;
            switch (value.ToLowerInvariant())
            {
                case "collapse" or "initial":
                    return WhiteSpaceMode.Collapse;
                case "preserve" or "break-spaces":
                    return WhiteSpaceMode.Preserve;
                case "preserve-breaks":
                    return WhiteSpaceMode.PreserveBreaks;
                case "preserve-spaces":
                    return WhiteSpaceMode.PreserveSpaces;
                case "inherit" or "unset" or "revert" or "revert-layer":
                    isInherited = true;
                    return null;
                default:
                    return null;
            }
        }
    }

    /// <summary>
    /// Splits an inline style into its declarations, with the property and the value trimmed and the
    /// <c>!important</c> flag removed from the value.
    /// </summary>
    private static IEnumerable<(string Property, string Value, bool IsImportant)> GetCssDeclarations(string style)
    {
        foreach (var declaration in style.Split(';'))
        {
            var colonIndex = declaration.IndexOf(':', StringComparison.Ordinal);
            if (colonIndex < 0)
                continue;

            var property = declaration[..colonIndex].Trim();
            var value = declaration[(colonIndex + 1)..].Trim();
            var isImportant = false;
            var bangIndex = value.LastIndexOf('!', StringComparison.Ordinal);
            if (bangIndex >= 0 && value[(bangIndex + 1)..].Trim().Equals("important", StringComparison.OrdinalIgnoreCase))
            {
                value = value[..bangIndex].Trim();
                isImportant = true;
            }

            yield return (property, value, isImportant);
        }
    }

    private static string ConvertElement(Element element, ConversionState state)
    {
        return element.LocalName switch
        {
            "h1" or "h2" or "h3" or "h4" or "h5" or "h6" => ConvertHeading(element, state),
            "p" => ConvertParagraph(element, state),
            "blockquote" => ConvertBlockquote(element, state),
            "pre" => ConvertPre(element, state),
            "ul" => ConvertUnorderedList(element, state),
            "ol" => ConvertOrderedList(element, state),
            "hr" => state.Options.ThematicBreak,
            "table" => ConvertTable(element, state),
            "dl" => ConvertDefinitionList(element, state),

            "strong" or "b" => ConvertStrong(element, state),
            "em" or "i" => ConvertEmphasis(element, state),
            "del" or "s" or "strike" => ConvertStrikethrough(element, state),
            "code" => ConvertInlineCode(element),
            "a" => ConvertLink(element, state),
            "img" => ConvertImage(element),
            "br" => ConvertBreak(element, state),
            "input" => ConvertInput(element),
            "sub" => ConvertSubscript(element, state),
            "sup" => ConvertSuperscript(element, state),
            "u" => ConvertUnderline(element, state),
            "kbd" => ConvertKeyboard(element, state),
            "video" or "audio" or "iframe" => ConvertEmbeddedContent(element, state),

            "script" or "style" or "noscript" => "",

            "div" or "article" or "section" or "nav" or "aside"
                or "header" or "footer" or "main" or "details" or "summary"
                or "figure" or "figcaption" => ConvertChildNodes(element, state),

            "span" => ConvertInlineContent(element, state),

            // ConvertTable reads the cells directly: the conversion of the rows and of the sections would be unused
            "thead" or "tbody" or "tfoot" or "tr" when IsRowOrSectionOfTable(element) => "",

            "thead" or "tbody" or "tfoot" or "tr" or "th" or "td"
                or "li" or "dt" or "dd" => ConvertChildNodes(element, state),

            _ => ConvertUnknownElement(element, state),
        };
    }

    /// <summary>
    /// Gets a value indicating whether a row or a section (<c>thead</c>, <c>tbody</c> or <c>tfoot</c>) belongs to a
    /// <c>table</c> element. Foreign content can hold these elements anywhere, such as a <c>tr</c> in an <c>svg</c>: their
    /// conversion is then read by their parent.
    /// </summary>
    private static bool IsRowOrSectionOfTable(Element element)
    {
        var parent = element.ParentElement;
        if (element.LocalName is "tr" && parent?.LocalName is "thead" or "tbody" or "tfoot")
            parent = parent.ParentElement;

        return parent?.LocalName is "table";
    }

    /// <summary>
    /// Processes children of a container node, grouping inline nodes and
    /// separating block elements with blank lines.
    /// </summary>
    private static string ConvertChildNodes(Node parent, ConversionState state)
    {
        // The buffers are shared by all the calls: the children are already converted, so nothing called here calls this
        // method again
        var blocks = state.Blocks;
        var inlineBuf = state.InlineBuffer;
        var inlineNodes = state.InlineNodes;
        blocks.Clear();
        inlineBuf.Clear();
        inlineNodes.Clear();

        for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
        {
            if (IsStrippedElement(child))
                continue;

            if (IsBlockElement(child))
            {
                FlushInlineBuffer(inlineBuf, inlineNodes, blocks, state);
                var block = state.GetConverted(child);
                if (!string.IsNullOrEmpty(block))
                    blocks.Add(block);
            }
            else
            {
                AppendInline(inlineBuf, state.GetConverted(child));
                inlineNodes.Add(child);
            }
        }

        FlushInlineBuffer(inlineBuf, inlineNodes, blocks, state);
        for (var i = 1; i < blocks.Count; i++)
        {
            blocks[i] = FenceIndentedCodeBlockAfter(blocks[i - 1], blocks[i], state.Options.CodeBlockFenceCharacter);
        }

        return string.Join("\n\n", blocks);
    }

    /// <summary>
    /// Writes fenced the indented code block that starts a block written after another one, when the last line of the
    /// other block is in a list or in an indented code block. The lines of the code, indented by four spaces, would continue
    /// the last item of the list, as a paragraph or a code block, and the code would be read as Markdown or raw HTML; after
    /// an indented code block, they would extend it. An indented code block has no language: the fenced one is the same code.
    /// </summary>
    private static string FenceIndentedCodeBlockAfter(string previous, string block, char fenceChar)
    {
        if (!block.StartsWith("    ", StringComparison.Ordinal) || !CanBeContinuedByIndentedLines(previous))
            return block;

        var lines = block.Split('\n');
        var count = 0;
        while (count < lines.Length && (lines[count].Length == 0 || lines[count].StartsWith("    ", StringComparison.Ordinal)))
            count++;

        while (lines[count - 1].Length == 0)
            count--;

        var code = string.Join('\n', lines.Take(count).Select(line => line.Length == 0 ? line : line[4..]));
        var fenced = FencedCodeBlock(code, language: null, fenceChar);
        return count == lines.Length ? fenced : fenced + "\n" + string.Join('\n', lines.Skip(count));

        // The last line is indented, in a list item or a code block, or starts a list item: a bullet, or a number of one to
        // nine digits and a . or a ), followed by whitespace or by nothing
        static bool CanBeContinuedByIndentedLines(string previous)
        {
            var line = previous.AsSpan(previous.LastIndexOf('\n', StringComparison.Ordinal) + 1);
            if (line.StartsWith(' ') || line.StartsWith('\t'))
                return true;

            var markerEnd = 0;
            if (line.Length > 0 && line[0] is '-' or '*' or '+')
            {
                markerEnd = 1;
            }
            else
            {
                while (markerEnd < line.Length && markerEnd < 9 && char.IsAsciiDigit(line[markerEnd]))
                    markerEnd++;

                if (markerEnd == 0 || markerEnd == line.Length || line[markerEnd] is not ('.' or ')'))
                    return false;

                markerEnd++;
            }

            return markerEnd == line.Length || line[markerEnd] is ' ' or '\t';
        }
    }

    /// <summary>
    /// Concatenates all children as inline content (no block grouping).
    /// Used inside inline elements like strong, em, a, etc.
    /// </summary>
    private static string ConvertInlineContent(Node parent, ConversionState state)
    {
        var firstChild = parent.FirstChild;
        if (firstChild is null)
            return "";

        if (firstChild.NextSibling is null)
            return state.GetConverted(firstChild);

        var sb = new StringBuilder();
        for (var child = firstChild; child is not null; child = child.NextSibling)
        {
            AppendInline(sb, state.GetConverted(child));
        }
        return sb.ToString();
    }

    /// <summary>
    /// Appends the Markdown of an inline node to the Markdown of the nodes before it. Two code spans cannot touch: their
    /// backticks would make a single run, which closes neither, and the code would be read as Markdown or raw HTML. A space
    /// separates them. A <c>!</c> of the text before a link would make it an image: it is escaped.
    /// </summary>
    private static void AppendInline(StringBuilder sb, string markdown)
    {
        if (sb.Length > 0 && markdown.Length > 0)
        {
            // A code span never ends with an escaped backtick (see CreateCodeSpan): this one is the end of a code span
            if (markdown[0] is '`' && sb[^1] is '`' && !IsEscaped(sb, sb.Length - 1))
            {
                sb.Append(' ');
            }
            else if (markdown[0] is '[' && sb[^1] is '!' && !IsEscaped(sb, sb.Length - 1))
            {
                sb.Insert(sb.Length - 1, '\\');
            }
        }

        sb.Append(markdown);

        // Whether the character at index is escaped by the backslashes before it
        static bool IsEscaped(StringBuilder sb, int index)
        {
            var backslashes = 0;
            while (index - backslashes > 0 && sb[index - backslashes - 1] is '\\')
                backslashes++;

            return backslashes % 2 == 1;
        }
    }

    // =========================================================================
    // Block converters
    // =========================================================================

    private static string ConvertHeading(Element element, ConversionState state)
    {
        // A heading is a single line: a line break in its content would end the heading and
        // turn the remainder into a separate paragraph.
        var content = EscapeExtendedAutolinks(CollapseHardLineBreaks(ConvertInlineContent(element, state)).Trim());
        if (content.Length == 0)
            return "";

        var level = element.LocalName[1] - '0'; // h1→1, h6→6

        if (state.Options.HeadingStyle == HeadingStyle.Setext && level <= 2)
        {
            var underline = new string(level == 1 ? '=' : '-', content.Length);
            return PreventHtmlBlockStarts(content) + "\n" + underline;
        }

        return new string('#', level) + " " + content;
    }

    /// <summary>
    /// Replaces hard line breaks with a single space so inline content fits on one line.
    /// A hard line break is a newline preceded either by trailing spaces or by a backslash,
    /// depending on <see cref="LineBreakStyle"/>; the backslash has to go with it.
    /// </summary>
    private static string CollapseHardLineBreaks(string content)
    {
        return CollapseWhitespace(content.Replace("\\\n", "\n", StringComparison.Ordinal));
    }

    private static string ConvertParagraph(Element element, ConversionState state)
    {
        var content = TrimInline(ConvertInlineContent(element, state));
        return PostProcessLineStart(content, HasSingleRawHtmlElement(element, state));
    }

    private static string ConvertBlockquote(Element element, ConversionState state)
    {
        var content = ConvertChildNodes(element, state);
        if (string.IsNullOrEmpty(content))
            return "";
        return PrefixLines(content, "> ", "> ", ">");
    }

    private static string ConvertPre(Element element, ConversionState state)
    {
        var codeElement = element.QuerySelector("code");

        // Only take the content from <code> when it is the sole significant child of the
        // <pre>. QuerySelector matches any descendant, so using it unconditionally would
        // silently drop everything around the match. The language may still come from a
        // nested <code>, because a wrong language annotation costs less than lost content.
        var contentElement = GetSingleSignificantChild(element) is Element { LocalName: "code" } soleCodeChild
            ? soleCodeChild
            : element;
        // A CR is a line ending in Markdown: the prefixes of the container blocks must be written on its line too
        var content = NormalizeLineEndings(contentElement.TextContent ?? "");
        if (!IsInBlockContainer(element))
            return ConvertPreToCodeSpans(element, content, state);

        var language = ExtractLanguage(codeElement) ?? ExtractLanguage(element);

        if (state.Options.CodeBlockStyle == CodeBlockStyle.Indented)
        {
            return PrefixLines(content.TrimEnd('\n'), "    ", "    ", "");
        }

        return FencedCodeBlock(content, language, state.Options.CodeBlockFenceCharacter);
    }

    /// <summary>
    /// Gets a value indicating whether the Markdown of an element is written as a block, on lines of its own, in the
    /// Markdown of each of its ancestors. A code block elsewhere, such as in a heading, a table cell, a definition, an
    /// inline element or an unknown element, would be written in a line of text, where its lines would be read as
    /// Markdown or raw HTML.
    /// </summary>
    private static bool IsInBlockContainer(Element element)
    {
        for (var parent = element.ParentElement; parent is not null; parent = parent.ParentElement)
        {
            switch (parent.LocalName)
            {
                case "body":
                    return true;

                case "blockquote" or "ul" or "ol" or "li" or "div" or "article" or "section" or "nav" or "aside"
                    or "header" or "footer" or "main" or "details" or "summary" or "figure" or "figcaption":
                    continue;

                default:
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Writes the lines of a code block that is not in a block container as code spans, separated by line breaks: a
    /// <c>&lt;br&gt;</c> in a table cell, whose row is a single line, else a hard line break. The empty lines are removed,
    /// because two consecutive line breaks would end the paragraph.
    /// </summary>
    private static string ConvertPreToCodeSpans(Element element, string content, ConversionState state)
    {
        var isInTableCell = IsInTableCell(element);
        var lineBreak = isInTableCell ? "<br>" : GetHardLineBreak(state);
        var sb = new StringBuilder();
        foreach (var line in content.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            if (sb.Length > 0)
                sb.Append(lineBreak);

            sb.Append(CreateCodeSpan(line, isInTableCell));
        }

        return sb.ToString();
    }

    private static string ConvertUnorderedList(Element element, ConversionState state)
    {
        var marker = state.Options.UnorderedListMarker + " ";
        var indent = new string(' ', marker.Length);
        var isLoose = IsLooseList(element);
        var items = new List<string>();

        for (var li = element.FirstElementChild; li is not null; li = li.NextElementSibling)
        {
            if (li.LocalName != "li")
                continue;
            var content = ConvertListItemContent(li, state);
            items.Add(PrefixLines(content, marker, indent, ""));
        }

        return string.Join(isLoose ? "\n\n" : "\n", items);
    }

    private static string ConvertOrderedList(Element element, ConversionState state)
    {
        var start = ParseListStart(element.GetAttribute("start"));
        var isLoose = IsLooseList(element);
        var items = new List<string>();
        var index = start;

        for (var li = element.FirstElementChild; li is not null; li = li.NextElementSibling)
        {
            if (li.LocalName != "li")
                continue;
            var marker = index + ". ";
            var indent = new string(' ', marker.Length);
            var content = ConvertListItemContent(li, state);
            items.Add(PrefixLines(content, marker, indent, ""));
            if (index < MaximumListStart)
                index++;
        }

        return string.Join(isLoose ? "\n\n" : "\n", items);
    }

    // CommonMark allows an ordered list marker of at most nine digits.
    private const int MaximumListStart = 999_999_999;

    /// <summary>
    /// Parses the start attribute of an ordered list. Values that cannot produce a valid
    /// Markdown list marker fall back to 1, because emitting them would turn the list into
    /// a plain paragraph.
    /// </summary>
    private static int ParseListStart(string? value)
    {
        if (!int.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var start))
            return 1;

        return start is < 0 or > MaximumListStart ? 1 : start;
    }

    /// <summary>
    /// Converts the content of a list item, using single newline before
    /// sublists (tight) and double newline before other block elements.
    /// </summary>
    private static string ConvertListItemContent(Element li, ConversionState state)
    {
        var parts = new List<(string Content, bool IsList)>();
        var inlineBuf = new StringBuilder();
        var inlineNodes = new List<Node>();

        for (var child = li.FirstChild; child is not null; child = child.NextSibling)
        {
            if (IsStrippedElement(child))
                continue;

            if (IsBlockElement(child))
            {
                var isList = child is Element el && el.LocalName is "ul" or "ol";
                var inline = TrimInline(CollapseInlineSpaces(inlineBuf.ToString()));
                inlineBuf.Clear();
                if (inline.Length > 0)
                {
                    // A sublist is written on the next line, which an HTML block would hold
                    parts.Add((PostProcessLineStart(inline, isSingleRawHtmlElement: !isList && IsSingleRawHtmlElement(inlineNodes, state)), false));
                }

                inlineNodes.Clear();
                var block = state.GetConverted(child);
                if (!string.IsNullOrEmpty(block))
                    parts.Add((block, isList));
            }
            else
            {
                AppendInline(inlineBuf, state.GetConverted(child));
                inlineNodes.Add(child);
            }
        }

        var remaining = TrimInline(CollapseInlineSpaces(inlineBuf.ToString()));
        if (remaining.Length > 0)
            parts.Add((PostProcessLineStart(remaining, IsSingleRawHtmlElement(inlineNodes, state)), false));

        var sb = new StringBuilder();
        for (var i = 0; i < parts.Count; i++)
        {
            if (i > 0)
            {
                // Sublists after inline text use \n; everything else uses \n\n
                sb.Append(parts[i].IsList && !parts[i - 1].IsList ? "\n" : "\n\n");
                sb.Append(FenceIndentedCodeBlockAfter(parts[i - 1].Content, parts[i].Content, state.Options.CodeBlockFenceCharacter));
            }
            else
            {
                sb.Append(parts[i].Content);
            }
        }

        return sb.ToString();
    }

    private static string ConvertTable(Element table, ConversionState state)
    {
        // A group holds the rows of a thead, a tbody or a tfoot: a cell cannot span the rows of another group
        var headerGroups = new List<List<Element>>();
        var bodyGroups = new List<List<Element>>();
        var footerGroups = new List<List<Element>>();
        List<Element>? directRows = null;

        for (var child = table.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            switch (child.LocalName)
            {
                case "thead":
                    headerGroups.Add(GetRows(child));
                    directRows = null;
                    break;

                case "tbody":
                    bodyGroups.Add(GetRows(child));
                    directRows = null;
                    break;

                case "tfoot":
                    footerGroups.Add(GetRows(child));
                    directRows = null;
                    break;

                case "tr":
                    if (directRows is null)
                    {
                        directRows = [];
                        bodyGroups.Add(directRows);
                    }

                    directRows.Add(child);
                    break;
            }
        }

        var groups = new List<List<Element>>(headerGroups.Count + bodyGroups.Count + footerGroups.Count);
        groups.AddRange(headerGroups);
        groups.AddRange(bodyGroups);
        groups.AddRange(footerGroups);

        // The table and the tables it contains copy no content when the table is written as raw HTML
        var remainingDuplicatedTableContentLength = state.RemainingDuplicatedTableContentLength;
        var rows = BuildTableGrid(groups, state, out var hasSpans, out var hasBlocks);
        if (rows.Count == 0)
            return "";

        if (state.Options.ComplexTableHandling is ComplexTableHandling.Html)
        {
            var headerRowCount = headerGroups.Sum(group => group.Count);
            if (hasBlocks || headerRowCount > 1 || (hasSpans && state.Options.TableSpanHandling is TableSpanHandling.Ignore))
            {
                state.RemainingDuplicatedTableContentLength = remainingDuplicatedTableContentLength;
                return GetRawHtml(table);
            }
        }

        var duplicateSpans = state.Options.TableSpanHandling is TableSpanHandling.Duplicate;
        var colCount = rows.Max(r => r.Count);
        var sb = new StringBuilder();

        // Header row (first row)
        var headerRow = rows[0];
        AppendTableRow(sb, headerRow, colCount, duplicateSpans);
        sb.Append('\n');

        // Separator row with alignment
        AppendSeparatorRow(sb, headerRow, colCount);

        // Body rows
        for (var i = 1; i < rows.Count; i++)
        {
            sb.Append('\n');
            AppendTableRow(sb, rows[i], colCount, duplicateSpans);
        }

        return sb.ToString();

        static List<Element> GetRows(Element group)
        {
            var rows = new List<Element>();
            for (var child = group.FirstElementChild; child is not null; child = child.NextElementSibling)
            {
                if (child.LocalName is "tr")
                    rows.Add(child);
            }

            return rows;
        }
    }

    private static string ConvertDefinitionList(Element element, ConversionState state)
    {
        var sb = new StringBuilder();
        var isFirst = true;
        var lastWasDt = false;

        for (var child = element.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (child.LocalName == "dt")
            {
                if (!isFirst)
                    sb.Append("\n\n");

                sb.Append(PreventHtmlBlockStarts(EscapeExtendedAutolinks(ConvertInlineContent(child, state).Trim())));
                lastWasDt = true;
                isFirst = false;
            }
            else if (child.LocalName == "dd")
            {
                if (!lastWasDt && !isFirst)
                    sb.Append('\n');
                else if (lastWasDt)
                    sb.Append('\n');

                // Convert as blocks so multiple paragraphs keep their separation, and
                // indent continuation lines so they stay part of the definition.
                var definition = ConvertChildNodes(child, state).Trim();
                sb.Append(PrefixLines(definition, ":   ", "    ", ""));
                lastWasDt = false;
                isFirst = false;
            }
        }

        return sb.ToString();
    }

    // =========================================================================
    // Inline converters
    // =========================================================================

    private static string ConvertStrong(Element element, ConversionState state)
    {
        // Collapse redundant nesting: <strong><strong>x</strong></strong>
        var onlyChild = GetSingleSignificantChild(element);
        if (onlyChild is Element childEl && childEl.LocalName is "strong" or "b")
            return state.GetConverted(childEl);

        var content = ConvertInlineContent(element, state);
        var marker = state.Options.EmphasisMarker == EmphasisMarker.Asterisk ? "**" : "__";
        return WrapInlineMarker(content, marker);
    }

    private static string ConvertEmphasis(Element element, ConversionState state)
    {
        var onlyChild = GetSingleSignificantChild(element);
        if (onlyChild is Element childEl && childEl.LocalName is "em" or "i")
            return state.GetConverted(childEl);

        var content = ConvertInlineContent(element, state);
        var marker = state.Options.EmphasisMarker == EmphasisMarker.Asterisk ? "*" : "_";
        return WrapInlineMarker(content, marker);
    }

    private static string ConvertStrikethrough(Element element, ConversionState state)
    {
        var content = ConvertInlineContent(element, state);
        return WrapInlineMarker(content, "~~");
    }

    private static string ConvertInlineCode(Element element)
    {
        return CreateCodeSpan(element.TextContent, IsInTableCell(element));
    }

    /// <summary>
    /// Writes a code span. The block structure is read before the code spans, so a line ending in a code span could end
    /// the paragraph, on a blank line, or start a block, such as an HTML block, and the rest of the code would be read
    /// as Markdown or raw HTML. A code span renders its line endings as spaces, so they are written as spaces. In a table
    /// cell, a pipe ends the cell even in a code span: it is escaped, and the table removes the backslash. A content that ends
    /// with a backslash is padded with spaces, so that the backticks that end a code span are never after a backslash, as an
    /// escaped backtick of the text is (see <see cref="AppendInline"/>).
    /// </summary>
    private static string CreateCodeSpan(string? content, bool isInTableCell)
    {
        if (string.IsNullOrEmpty(content))
            return "";

        content = ReplaceLineEndingsWithSpaces(content);
        if (isInTableCell)
            content = content.Replace("|", "\\|", StringComparison.Ordinal);

        // A code span whose content both begins and ends with a space has one space removed
        // from each end when it is parsed, so it has to be padded to survive the round trip.
        // Content made entirely of spaces is left alone: that rule does not apply to it.
        var needSpace = content.StartsWith('`', StringComparison.Ordinal)
            || content.EndsWith('`', StringComparison.Ordinal)
            || content.EndsWith('\\', StringComparison.Ordinal)
            || (content.StartsWith(' ', StringComparison.Ordinal)
                && content.EndsWith(' ', StringComparison.Ordinal)
                && content.AsSpan().Trim(' ').Length > 0);
        var openCount = CountMaxConsecutiveChars(content, '`') + 1;

        var sb = new StringBuilder();
        sb.Append('`', openCount);
        if (needSpace) sb.Append(' ');
        sb.Append(content);
        if (needSpace) sb.Append(' ');
        sb.Append('`', openCount);
        return sb.ToString();
    }

    private static string ConvertLink(Element element, ConversionState state)
    {
        // GetAttribute returns null only when the attribute is absent: <a href> yields "".
        var href = element.GetAttribute("href");
        if (href is null)
            return ConvertInlineContent(element, state);

        var title = element.GetAttribute("title");
        var content = ConvertInlineContent(element, state);

        // The text of a link cannot span blocks: a blank line, or a line that starts a block such as a list item, ends
        // the paragraph and the link is written as text. The text of a link that holds blocks is written on one line.
        if (ContainsBlankLine(content) || element.Descendants().Any(IsBlockElement))
        {
            content = CollapseHardLineBreaks(content).Trim();
        }

        var sb = new StringBuilder();
        sb.Append('[');
        sb.Append(content);
        sb.Append("](");
        AppendLinkDestination(sb, href, IsInTableCell(element));
        if (!string.IsNullOrEmpty(title))
        {
            AppendLinkTitle(sb, title);
        }
        sb.Append(')');
        return sb.ToString();
    }

    private static string ConvertImage(Element element)
    {
        var src = element.GetAttribute("src");
        if (string.IsNullOrEmpty(src))
            return "";

        var alt = element.GetAttribute("alt") ?? "";
        var title = element.GetAttribute("title");

        var sb = new StringBuilder();
        sb.Append("![");
        AppendImageDescription(sb, alt);
        sb.Append("](");
        AppendLinkDestination(sb, src, IsInTableCell(element));
        if (!string.IsNullOrEmpty(title))
        {
            AppendLinkTitle(sb, title);
        }
        sb.Append(')');
        return sb.ToString();
    }

    private static string ConvertBreak(Element element, ConversionState state)
    {
        if (IsInTableCell(element))
            return "<br>";
        return GetHardLineBreak(state);
    }

    private static string ConvertSubscript(Element element, ConversionState state)
    {
        return state.Options.SubscriptStyle switch
        {
            SubscriptStyle.Html => WrapInlineHtml(element, state),
            SubscriptStyle.Tilde => WrapCompactMarker(element, state, '~'),
            SubscriptStyle.Text => ConvertInlineContent(element, state),
            _ => ConvertUnknownElement(element, state),
        };
    }

    private static string ConvertSuperscript(Element element, ConversionState state)
    {
        return state.Options.SuperscriptStyle switch
        {
            SuperscriptStyle.Html => WrapInlineHtml(element, state),
            SuperscriptStyle.Caret => WrapCompactMarker(element, state, '^'),
            SuperscriptStyle.Text => ConvertInlineContent(element, state),
            _ => ConvertUnknownElement(element, state),
        };
    }

    private static string ConvertUnderline(Element element, ConversionState state)
    {
        return state.Options.UnderlineStyle switch
        {
            UnderlineStyle.Html => WrapInlineHtml(element, state),
            UnderlineStyle.PlusSigns => WrapInlineMarker(ConvertInlineContent(element, state), "++"),
            UnderlineStyle.Text => ConvertInlineContent(element, state),
            _ => ConvertUnknownElement(element, state),
        };
    }

    private static string ConvertKeyboard(Element element, ConversionState state)
    {
        return state.Options.KeyboardStyle switch
        {
            KeyboardStyle.Html => WrapInlineHtml(element, state),
            KeyboardStyle.CodeSpan => ConvertInlineCode(element),
            KeyboardStyle.Text => ConvertInlineContent(element, state),
            _ => ConvertUnknownElement(element, state),
        };
    }

    private static string ConvertEmbeddedContent(Element element, ConversionState state)
    {
        return state.Options.EmbeddedContentStyle switch
        {
            EmbeddedContentStyle.Html => GetInlineRawHtml(element, state),
            EmbeddedContentStyle.Link => ConvertEmbeddedContentToLink(element, state),
            EmbeddedContentStyle.Remove => "",
            _ => ConvertUnknownElement(element, state),
        };

        static string ConvertEmbeddedContentToLink(Element element, ConversionState state)
        {
            var src = element.GetAttribute("src");
            if (string.IsNullOrWhiteSpace(src) && element.LocalName is "video" or "audio")
            {
                for (var child = element.FirstElementChild; child is not null; child = child.NextElementSibling)
                {
                    if (child.LocalName is "source" && child.GetAttribute("src") is { } sourceSrc && !string.IsNullOrWhiteSpace(sourceSrc))
                    {
                        src = sourceSrc;
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(src))
                return "";

            src = src.Trim();
            var label = CollapseWhitespace(element.GetAttribute("title") ?? "").Trim();
            if (label.Length == 0)
                label = src;

            var sb = new StringBuilder();
            sb.Append('[');
            sb.Append(EscapeMarkdown(label, state.Options));
            sb.Append("](");
            AppendLinkDestination(sb, src, IsInTableCell(element));
            sb.Append(')');
            return sb.ToString();
        }
    }

    /// <summary>
    /// Writes the converted content of an element between its start and end tags, without its attributes. Markdown
    /// renders inline HTML tags, and still reads the Markdown between them. The whitespace and the hard line breaks at
    /// the start and at the end of the content are written outside the tags: a tag alone at the start of a line would
    /// start an HTML block, where the Markdown that follows it is read as raw HTML.
    /// </summary>
    private static string WrapInlineHtml(Element element, ConversionState state)
    {
        var content = ConvertInlineContent(element, state);
        if (string.IsNullOrWhiteSpace(content))
            return content;

        var start = 0;
        while (start < content.Length && IsInlineWhitespace(content, start))
            start++;

        var end = content.Length;
        while (end > start && IsInlineWhitespace(content, end - 1))
            end--;

        return content[..start] + "<" + element.LocalName + ">" + content[start..end] + "</" + element.LocalName + ">" + content[end..];

        // A space, a line ending, or the backslash of a hard line break
        static bool IsInlineWhitespace(string content, int index)
        {
            return content[index] switch
            {
                ' ' or '\n' => true,
                '\\' => index + 1 < content.Length && content[index + 1] is '\n',
                _ => false,
            };
        }
    }

    /// <summary>
    /// Writes the content between two markers that do not allow spaces, as the subscript (<c>~</c>) and superscript
    /// (<c>^</c>) extensions of Pandoc and markdown-it: the spaces of the content are escaped. Content that the markers
    /// cannot hold, such as a code span or a nested marker, is written as inline HTML.
    /// </summary>
    private static string WrapCompactMarker(Element element, ConversionState state, char marker)
    {
        var content = CollapseHardLineBreaks(ConvertInlineContent(element, state));
        if (string.IsNullOrWhiteSpace(content))
            return content;

        var start = 0;
        while (start < content.Length && content[start] == ' ')
            start++;

        var end = content.Length;
        while (end > start && content[end - 1] == ' ')
            end--;

        var inner = content[start..end];
        if (inner.Contains('`', StringComparison.Ordinal) || inner.Contains('<', StringComparison.Ordinal) || inner.Contains("](", StringComparison.Ordinal) || ContainsUnescaped(inner, marker) || inner.EndsWith('\\', StringComparison.Ordinal))
            return content[..start] + "<" + element.LocalName + ">" + inner + "</" + element.LocalName + ">" + content[end..];

        return content[..start] + marker + inner.Replace(" ", "\\ ", StringComparison.Ordinal) + marker + content[end..];

        static bool ContainsUnescaped(string text, char c)
        {
            var escaped = false;
            foreach (var current in text)
            {
                if (escaped)
                {
                    escaped = false;
                    continue;
                }

                if (current is '\\')
                {
                    escaped = true;
                }
                else if (current == c)
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Determines whether an element is inside a table cell by walking its ancestors.
    /// </summary>
    private static bool IsInTableCell(Element element)
    {
        for (var parent = element.ParentElement; parent is not null; parent = parent.ParentElement)
        {
            if (parent.LocalName is "td" or "th")
                return true;
        }

        return false;
    }

    /// <summary>
    /// Converts a checkbox. The one that starts a list item is the marker of a task list item, which whitespace follows.
    /// Elsewhere, its brackets are escaped: <c>[ ](x)</c> would be a link, and <c>[x]: x</c> a link reference definition.
    /// </summary>
    private static string ConvertInput(Element element)
    {
        if (!string.Equals(element.GetAttribute("type"), "checkbox", StringComparison.OrdinalIgnoreCase))
            return "";

        var marker = element.HasAttribute("checked") ? "[x]" : "[ ]";
        if (!IsTaskListMarker(element))
            return marker.Replace("[", "\\[", StringComparison.Ordinal).Replace("]", "\\]", StringComparison.Ordinal);

        return element.NextSibling is Text { Data: [' ' or '\t' or '\n' or '\r' or '\f', ..] } ? marker : marker + " ";
    }

    /// <summary>
    /// Gets a value indicating whether a checkbox is the first content of a list item, or of the paragraph, label or other
    /// element that starts it.
    /// </summary>
    private static bool IsTaskListMarker(Element checkbox)
    {
        Node node = checkbox;
        while (true)
        {
            for (var previous = node.PreviousSibling; previous is not null; previous = previous.PreviousSibling)
            {
                if (previous is not Comment && !IsStrippedElement(previous) && !(previous is Text text && text.Data.AsSpan().TrimStart(" \t\n\r\f").IsEmpty))
                    return false;
            }

            switch (node.ParentElement?.LocalName)
            {
                case "li":
                    return true;

                case "p" or "div" or "label" or "span":
                    node = node.ParentElement;
                    break;

                default:
                    return false;
            }
        }
    }

    private static string ConvertUnknownElement(Element element, ConversionState state)
    {
        return state.Options.UnknownElementHandling switch
        {
            UnknownElementHandling.Strip => "",
            UnknownElementHandling.StripKeepContent => ConvertChildNodes(element, state),
            _ => GetInlineRawHtml(element, state),
        };
    }

    /// <summary>
    /// Gets the outer HTML of an element with its script, style and noscript descendants
    /// removed. Those elements are stripped everywhere else, so passing an unknown element
    /// through verbatim must not reintroduce them.
    /// </summary>
    private static string GetOuterHtmlWithoutStrippedElements(Element element)
    {
        if (element.QuerySelector(StrippedElementsSelector) is null)
            return element.OuterHtml;

        return CopyWithoutStrippedElements(element).OuterHtml;
    }

    /// <summary>
    /// Copies an element and its descendants, except the script, style and noscript elements. The copy uses an
    /// explicit stack: <see cref="Node.CloneNode(bool)"/> with a subtree recurses once per nesting level, so a deeply
    /// nested document would overflow the call stack.
    /// </summary>
    private static Element CopyWithoutStrippedElements(Element element)
    {
        var copy = (Element)element.CloneNode(subtree: false);
        var stack = new Stack<(Node Source, Node Copy)>();
        Push(stack, element, copy);
        while (stack.Count > 0)
        {
            var (source, target) = stack.Pop();
            for (var child = source.FirstChild; child is not null; child = child.NextSibling)
            {
                if (IsStrippedElement(child))
                    continue;

                var childCopy = child.CloneNode(subtree: false);
                target.AppendChild(childCopy);
                Push(stack, child, childCopy);
            }
        }

        // Removing an element can leave two text nodes side by side
        copy.Normalize();
        return copy;

        static void Push(Stack<(Node Source, Node Copy)> stack, Node source, Node copy)
        {
            if (source.FirstChild is not null)
                stack.Push((source, copy));

            // The content of a template is not one of its children
            if (source is HtmlTemplateElement template && copy is HtmlTemplateElement templateCopy && template.Content.FirstChild is not null)
                stack.Push((template.Content, templateCopy.Content));
        }
    }

    /// <summary>
    /// Gets the HTML written for an element passed through as raw HTML. A blank line ends an HTML block, and a raw HTML
    /// tag cannot span one, so the blank lines are removed from the copy that is written. In text, where a line can be
    /// significant (in a <c>pre</c> element), an empty comment is inserted on the blank line instead: it renders nothing.
    /// The blank lines of comments, attribute values and raw text elements (<c>textarea</c>, <c>title</c>...) are
    /// removed, because markup there would be read as text.
    /// </summary>
    private static string GetRawHtml(Element element)
    {
        var html = GetOuterHtmlWithoutStrippedElements(element);
        if (!ContainsBlankLine(html) && !html.Contains('`', StringComparison.Ordinal))
            return html;

        // The text between the tags of inline HTML is Markdown: a backtick there would start or end a code span with a
        // backtick written after the element, and the code would be read as Markdown or raw HTML. It is written as a
        // character reference, which an HTML block keeps and the browser decodes, except in the raw text elements, where
        // it is not decoded. The text gets a character that is not in the HTML in its place, as the serializer would
        // escape the & of the reference.
        var backtick = '\uE000';
        while (html.Contains(backtick, StringComparison.Ordinal))
            backtick++;

        var clone = CopyWithoutStrippedElements(element);
        var document = element.OwnerDocument!;
        foreach (var node in clone.DescendantsAndSelf().ToList())
        {
            if (node is Text { ParentElement.LocalName: not ("xmp" or "iframe" or "noembed" or "noframes" or "plaintext") } textWithBacktick && textWithBacktick.Data.Contains('`', StringComparison.Ordinal))
                textWithBacktick.Data = textWithBacktick.Data.Replace('`', backtick);

            switch (node)
            {
                case Element el:
                    foreach (var attribute in el.Attributes)
                    {
                        if (ContainsBlankLine(attribute.Value))
                            attribute.Value = RemoveBlankLines(attribute.Value);
                    }

                    break;

                case Comment comment when ContainsBlankLine(comment.Data):
                    comment.Data = RemoveBlankLines(comment.Data);
                    break;

                case Text text when ContainsBlankLine(text.Data):
                    if (text.ParentElement?.LocalName is "textarea" or "title" or "xmp" or "iframe" or "noembed" or "noframes" or "plaintext")
                    {
                        text.Data = RemoveBlankLines(text.Data);
                    }
                    else
                    {
                        InsertCommentsOnBlankLines(text, document);
                    }

                    break;
            }
        }

        return clone.OuterHtml.Replace(backtick.ToString(), "&#96;", StringComparison.Ordinal);

        static void InsertCommentsOnBlankLines(Text text, Document document)
        {
            var parent = text.ParentNode!;
            var next = text.NextSibling;
            var lines = text.Data.Split('\n');
            var segment = new StringBuilder(lines[0]);
            var isFirstSegment = true;
            for (var i = 1; i < lines.Length; i++)
            {
                segment.Append('\n').Append(lines[i]);
                if (i < lines.Length - 1 && string.IsNullOrWhiteSpace(lines[i]))
                {
                    AddSegment(segment.ToString());
                    parent.InsertBefore(document.CreateComment(""), next);
                    segment.Clear();
                }
            }

            AddSegment(segment.ToString());

            void AddSegment(string value)
            {
                if (isFirstSegment)
                {
                    text.Data = value;
                    isFirstSegment = false;
                }
                else if (value.Length > 0)
                {
                    parent.InsertBefore(document.CreateTextNode(value), next);
                }
            }
        }
    }

    private static bool ContainsBlankLine(string value)
    {
        var index = value.IndexOf('\n', StringComparison.Ordinal);
        while (index >= 0)
        {
            var nextIndex = value.IndexOf('\n', index + 1, StringComparison.Ordinal);
            if (nextIndex < 0)
                return false;

            if (value.AsSpan(index + 1, nextIndex - index - 1).IsWhiteSpace())
                return true;

            index = nextIndex;
        }

        return false;
    }

    // Removes the lines made only of whitespace between two line breaks
    private static string RemoveBlankLines(string value)
    {
        var lines = value.Split('\n');
        var sb = new StringBuilder(value.Length);
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0 && i < lines.Length - 1 && string.IsNullOrWhiteSpace(lines[i]))
                continue;

            if (i > 0)
                sb.Append('\n');

            sb.Append(lines[i]);
        }

        return sb.ToString();
    }

    // =========================================================================
    // Table helpers
    // =========================================================================

    /// <summary>
    /// Places the cells of the rows in a grid. When <see cref="HtmlToMarkdownOptions.TableSpanHandling"/> honors the spans,
    /// a cell fills every position it spans, and the following cells of a row skip the positions that a cell of a
    /// previous row spans, as the table model of HTML does. A position that no cell fills is <see langword="null"/>.
    /// A span that would make the grid larger than <see cref="MaximumTableGridSize"/> (100,000) positions is ignored: the
    /// cell takes a single position, so that a small document cannot allocate a huge grid and produce a huge Markdown.
    /// When <see cref="TableSpanHandling.Duplicate"/> would copy more than <see cref="MaximumDuplicatedTableContentLength"/>
    /// characters in the document, the other positions of the following spans are empty, so that a small document
    /// cannot produce a huge Markdown by duplicating large cells.
    /// </summary>
    private static List<List<TableCell?>> BuildTableGrid(List<List<Element>> groups, ConversionState state, out bool hasSpans, out bool hasBlocks)
    {
        hasSpans = false;
        hasBlocks = false;
        var honorSpans = state.Options.TableSpanHandling is not TableSpanHandling.Ignore;
        var duplicateSpans = state.Options.TableSpanHandling is TableSpanHandling.Duplicate;
        var rowCount = groups.Sum(group => group.Count);
        var width = 0;
        long spannedPositions = 0;
        var rows = new List<List<TableCell?>>(rowCount);
        foreach (var group in groups)
        {
            var groupStart = rows.Count;
            var groupEnd = groupStart + group.Count;
            for (var i = 0; i < group.Count; i++)
            {
                rows.Add([]);
            }

            for (var i = 0; i < group.Count; i++)
            {
                var rowIndex = groupStart + i;
                var row = rows[rowIndex];
                var column = 0;
                for (var cell = group[i].FirstElementChild; cell is not null; cell = cell.NextElementSibling)
                {
                    if (cell.LocalName is not ("th" or "td"))
                        continue;

                    var content = ConvertTableCellContent(cell, state, out var cellHasBlocks);
                    hasBlocks |= cellHasBlocks;
                    var align = GetCellAlignment(cell);

                    // The limits and the meaning of 0 come from the table model of HTML
                    var colSpan = ParseSpan(cell.GetAttribute("colspan"), defaultValue: 1, maximum: 1000);
                    if (colSpan == 0)
                        colSpan = 1;

                    var rowSpan = ParseSpan(cell.GetAttribute("rowspan"), defaultValue: 1, maximum: 65534);
                    if (rowSpan == 0 || rowSpan > groupEnd - rowIndex)
                        rowSpan = groupEnd - rowIndex;

                    hasSpans |= colSpan > 1 || rowSpan > 1;
                    while (column < row.Count && row[column] is not null)
                        column++;

                    // The grid is written with as many columns as its widest row, in every row
                    if (!honorSpans
                        || (long)rowCount * Math.Max(width, column + colSpan) > MaximumTableGridSize
                        || spannedPositions + ((long)colSpan * rowSpan) > MaximumTableGridSize)
                    {
                        colSpan = 1;
                        rowSpan = 1;
                    }

                    width = Math.Max(width, column + colSpan);
                    var spannedContent = content;
                    if (colSpan > 1 || rowSpan > 1)
                    {
                        spannedPositions += (long)colSpan * rowSpan;
                        if (duplicateSpans)
                        {
                            var duplicatedLength = (((long)colSpan * rowSpan) - 1) * content.Length;
                            if (duplicatedLength > state.RemainingDuplicatedTableContentLength)
                            {
                                spannedContent = "";
                            }
                            else
                            {
                                state.RemainingDuplicatedTableContentLength -= duplicatedLength;
                            }
                        }
                    }

                    for (var r = 0; r < rowSpan; r++)
                    {
                        var target = rows[rowIndex + r];
                        for (var c = 0; c < colSpan; c++)
                        {
                            var targetColumn = column + c;
                            while (target.Count <= targetColumn)
                                target.Add(null);

                            var isSpanned = r > 0 || c > 0;
                            target[targetColumn] = new TableCell(isSpanned ? spannedContent : content, align, isSpanned);
                        }
                    }

                    column += colSpan;
                }
            }
        }

        return rows;
    }

    private const int MaximumTableGridSize = 100_000;
    private const int MaximumDuplicatedTableContentLength = 1_000_000;

    /// <summary>
    /// Parses a colspan or rowspan attribute with the rules for parsing non-negative integers of HTML: leading
    /// whitespace, an optional plus sign, then digits; the characters after the digits are ignored.
    /// </summary>
    private static int ParseSpan(string? value, int defaultValue, int maximum)
    {
        if (value is null)
            return defaultValue;

        var index = 0;
        while (index < value.Length && value[index] is ' ' or '\t' or '\n' or '\f' or '\r')
            index++;

        if (index < value.Length && value[index] is '+')
            index++;

        if (index >= value.Length || !char.IsAsciiDigit(value[index]))
            return defaultValue;

        var result = 0;
        while (index < value.Length && char.IsAsciiDigit(value[index]))
        {
            result = Math.Min(maximum, (result * 10) + (value[index] - '0'));
            index++;
        }

        return result;
    }

    // The blocks that a cell of a pipe table cannot hold
    private const string TableCellBlockSelector = "h1, h2, h3, h4, h5, h6, blockquote, pre, ul, ol, table, hr, dl";

    /// <summary>
    /// Gets the content of a table cell, which is already converted. Its block children are converted as blocks rather
    /// than concatenated; the result is collapsed onto a single line: a row of a pipe
    /// table cannot contain a line break. The cell is inline content, where the elements written as raw HTML are inline
    /// HTML: the starts of the extended autolinks of its text are escaped.
    /// </summary>
    private static string ConvertTableCellContent(Element cell, ConversionState state, out bool hasBlocks)
    {
        var content = state.GetConverted(cell).Trim();
        hasBlocks = content.Contains('\n', StringComparison.Ordinal) || cell.QuerySelector(TableCellBlockSelector) is not null;
        if (!content.Contains('\n', StringComparison.Ordinal))
            return EscapeExtendedAutolinks(content);

        var sb = new StringBuilder();
        foreach (var line in content.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
                continue;

            if (sb.Length > 0)
                sb.Append("<br>");

            sb.Append(trimmed);
        }

        return EscapeExtendedAutolinks(sb.ToString());
    }

    /// <summary>
    /// Gets the alignment of a table cell by checking, in order:
    /// 1. The CSS text-align property from the style attribute
    /// 2. The HTML align attribute
    /// </summary>
    private static string? GetCellAlignment(Element cell)
    {
        var style = cell.GetAttribute("style");
        if (style is not null)
        {
            var cssAlign = ExtractCssTextAlign(style);
            if (cssAlign is not null)
                return cssAlign;
        }

        return cell.GetAttribute("align")?.ToLowerInvariant() switch
        {
            "left" or "center" or "right" => cell.GetAttribute("align")!.ToLowerInvariant(),
            _ => null,
        };
    }

    /// <summary>
    /// Extracts the text-align value from an inline CSS style string.
    /// </summary>
    private static string? ExtractCssTextAlign(string style)
    {
        foreach (var (property, value, _) in GetCssDeclarations(style))
        {
            if (property.Equals("text-align", StringComparison.OrdinalIgnoreCase))
            {
                return value.ToLowerInvariant() switch
                {
                    "left" => "left",
                    "center" => "center",
                    "right" => "right",
                    _ => null,
                };
            }
        }

        return null;
    }

    private static void AppendTableRow(StringBuilder sb, List<TableCell?> row, int colCount, bool duplicateSpans)
    {
        sb.Append('|');
        for (var i = 0; i < colCount; i++)
        {
            sb.Append(' ');
            if (i < row.Count && row[i] is { } cell && (!cell.IsSpanned || duplicateSpans))
                sb.Append(cell.Content);

            sb.Append(" |");
        }
    }

    private static void AppendSeparatorRow(StringBuilder sb, List<TableCell?> headerRow, int colCount)
    {
        sb.Append('|');
        for (var i = 0; i < colCount; i++)
        {
            var align = i < headerRow.Count ? headerRow[i]?.Align : null;
            sb.Append(' ');
            sb.Append(align switch
            {
                "left" => ":---",
                "center" => ":---:",
                "right" => "---:",
                _ => "---",
            });
            sb.Append(" |");
        }
    }

    /// <summary>A position of the grid of a table.</summary>
    /// <param name="Content">The converted content of the cell.</param>
    /// <param name="Align">The alignment of the cell.</param>
    /// <param name="IsSpanned">Whether the position is covered by the span of a cell that starts at another position.</param>
    private readonly record struct TableCell(string Content, string? Align, bool IsSpanned);

    // =========================================================================
    // Code block helpers
    // =========================================================================

    private static string FencedCodeBlock(string content, string? language, char fenceChar)
    {
        content = content.TrimEnd('\n');
        var maxRun = CountMaxConsecutiveChars(content, fenceChar);
        var fenceLength = Math.Max(3, maxRun + 1);
        var fence = new string(fenceChar, fenceLength);

        var sb = new StringBuilder();
        sb.Append(fence);
        if (!string.IsNullOrEmpty(language))
            sb.Append(language);
        sb.Append('\n');
        sb.Append(content);
        sb.Append('\n');
        sb.Append(fence);
        return sb.ToString();
    }

    private static string? ExtractLanguage(Element? element)
    {
        if (element is null) return null;

        var classes = element.GetAttribute("class");
        if (classes is not null)
        {
            // The class attribute is separated by any whitespace, not only spaces.
            foreach (var cls in classes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (cls.StartsWith("language-", StringComparison.Ordinal))
                    return SanitizeLanguage(cls["language-".Length..]);
            }
        }

        var dataLang = element.GetAttribute("data-language");
        if (!string.IsNullOrEmpty(dataLang))
            return SanitizeLanguage(dataLang);

        return null;
    }

    /// <summary>
    /// Validates the info string of a fenced code block. The value comes from the document
    /// and is copied onto the opening fence, so one containing a line break or a fence
    /// character would end the code block early and let the rest of the attribute be
    /// interpreted as Markdown. Letters and digits are accepted, including non-ASCII ones,
    /// and anything outside the accepted set drops the info string.
    /// </summary>
    private static string? SanitizeLanguage(string language)
    {
        if (language.Length == 0)
            return null;

        foreach (var c in language)
        {
            if (!char.IsLetterOrDigit(c) && c is not ('-' or '+' or '_' or '.' or '#'))
                return null;
        }

        return language;
    }

    // =========================================================================
    // Text helpers
    // =========================================================================

    /// <summary>
    /// Appends a link or image title between double quotes. The quotes and the backslashes would end the title, and the
    /// line endings are written as character references: the block structure is read before the links, so a line ending
    /// could end the paragraph, a table row or a heading, or start a block, such as an HTML block, and the rest of the
    /// title would be read as Markdown or raw HTML. The characters that could start raw HTML or a code span, if the link
    /// is not read, and the pipes, which end a table cell, are escaped.
    /// </summary>
    private static void AppendLinkTitle(StringBuilder sb, string title)
    {
        sb.Append(" \"");
        AppendEscapedAttributeValue(sb, title, isTitle: true);
        sb.Append('"');
    }

    /// <summary>
    /// Appends the description of an image: its alternative text. The description is read as inline content, so the
    /// characters that Markdown always escapes in text are escaped: a bracket would end the description, a backtick would
    /// start a code span that hides the end of the image, and a <c>&lt;</c> would start raw HTML. The line endings are
    /// written as character references, as in <see cref="AppendLinkTitle"/>.
    /// </summary>
    private static void AppendImageDescription(StringBuilder sb, string text)
    {
        AppendEscapedAttributeValue(sb, text, isTitle: false);
    }

    private static void AppendEscapedAttributeValue(StringBuilder sb, string value, bool isTitle)
    {
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '\r':
                    sb.Append("&#13;");
                    break;

                case '\n':
                    sb.Append("&#10;");
                    break;

                // A backslash escape does not keep these characters from starting raw HTML or a code span when the
                // link or the image is not recognized, or when the line is read as an HTML block, where the backslash
                // can be read as the end of a URL. An entity reference is decoded as text.
                case '<':
                    sb.Append("&lt;");
                    break;

                case '>':
                    sb.Append("&gt;");
                    break;

                case '`':
                    sb.Append("&#96;");
                    break;

                case '\\' or '[' or ']' or '|':
                case '"' when isTitle:
                case '*' or '_' when !isTitle:
                    sb.Append('\\');
                    sb.Append(c);
                    break;

                // An entity reference is decoded in a title and in a description
                case '&' when i + 1 < value.Length && (char.IsAsciiLetter(value[i + 1]) || value[i + 1] is '#'):
                    sb.Append("&amp;");
                    break;

                default:
                    sb.Append(c);
                    break;
            }
        }
    }

    /// <summary>
    /// Appends a link or image destination, escaping the characters that would otherwise
    /// end it. The spaces, <c>&lt;</c>, <c>&gt;</c> and backticks are percent-encoded, as a
    /// renderer encodes them in the URL it writes. A backslash escape would not be enough:
    /// when the link is not recognized, for instance because its text holds a blank line, the
    /// destination is read as text, where an autolink can end on the backslash and leave the
    /// <c>&lt;</c> to start raw HTML. In a table cell, a pipe would end the cell, so it is
    /// escaped.
    /// </summary>
    private static void AppendLinkDestination(StringBuilder sb, string url, bool isInTableCell)
    {
        var escapeParentheses = !HasBalancedParentheses(url);
        foreach (var c in url)
        {
            switch (c)
            {
                case '(' or ')' when escapeParentheses:
                case '|' when isInTableCell:
                case '\\':
                    sb.Append('\\');
                    sb.Append(c);
                    break;

                default:
                    AppendUrlCharacter(sb, c);
                    break;
            }
        }
    }

    /// <summary>
    /// Determines whether the parentheses in a link destination are balanced. A bare
    /// destination may contain balanced parentheses, so only unbalanced ones need escaping.
    /// </summary>
    private static bool HasBalancedParentheses(string url)
    {
        var depth = 0;
        foreach (var c in url)
        {
            if (c is '(')
            {
                depth++;
            }
            else if (c is ')')
            {
                depth--;
                if (depth < 0)
                    return false;
            }
        }

        return depth == 0;
    }

    /// <summary>
    /// Appends a character of a URL, percent-encoding the control characters and the spaces,
    /// which cannot appear in a link destination without angle brackets, and the characters
    /// that start raw HTML or a code span when the destination is read as text.
    /// </summary>
    private static void AppendUrlCharacter(StringBuilder sb, char c)
    {
        if (char.IsControl(c) || c is ' ' or '<' or '>' or '`')
        {
            sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"%{(int)c:X2}");
        }
        else
        {
            sb.Append(c);
        }
    }

    private static string EscapeMarkdown(string text, HtmlToMarkdownOptions options)
    {
        var index = text.AsSpan().IndexOfAny(MarkdownSpecialCharacters);
        if (index < 0)
            return text;

        var sb = new StringBuilder(text.Length);
        var runStart = 0;
        while (index >= 0)
        {
            var i = runStart + index;

            // Append the run of characters that need no escaping at once
            sb.Append(text, runStart, i - runStart);

            var c = text[i];
            switch (c)
            {
                // Always escape
                case '\\' or '*' or '_' or '`' or '[' or ']' or '|':
                    sb.Append('\\');
                    sb.Append(c);
                    break;

                // A backslash escape is not processed in an HTML block, which a tag written as raw HTML can start on
                // the line of the text: an entity reference is decoded both in Markdown and in HTML
                case '<':
                    sb.Append("&lt;");
                    break;

                case '>':
                    sb.Append("&gt;");
                    break;

                // Escape & only when it could start an entity reference. Markdown has no
                // backslash escape for &, so the entity form is the only way to keep a
                // literal & from being decoded into a different character by the renderer.
                case '&':
                    if (i + 1 < text.Length && (char.IsAsciiLetter(text[i + 1]) || text[i + 1] is '#'))
                    {
                        sb.Append("&amp;");
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;

                // Escape ~ only in ~~ sequences (strikethrough), or everywhere when it marks subscripts
                case '~':
                    if (options.SubscriptStyle is SubscriptStyle.Tilde || (i + 1 < text.Length && text[i + 1] == '~') || (i > 0 && text[i - 1] == '~'))
                        sb.Append('\\');
                    sb.Append(c);
                    break;

                // Escape ^ when it marks superscripts
                case '^':
                    if (options.SuperscriptStyle is SuperscriptStyle.Caret)
                        sb.Append('\\');
                    sb.Append(c);
                    break;

                // Escape - at start of text or in sequences of 2+ (thematic break)
                case '-':
                    if (i == 0 || (i + 1 < text.Length && text[i + 1] == '-') || (i > 0 && text[i - 1] == '-'))
                        sb.Append('\\');
                    sb.Append(c);
                    break;

                // Escape # (heading) and + (bullet list) only at start of text, and + in sequences of 2+ when it marks underlines
                case '#' or '+':
                    if (i == 0 || (c is '+' && options.UnderlineStyle is UnderlineStyle.PlusSigns && ((i + 1 < text.Length && text[i + 1] == '+') || (i > 0 && text[i - 1] == '+'))))
                        sb.Append('\\');
                    sb.Append(c);
                    break;

                default:
                    sb.Append(c);
                    break;
            }

            runStart = i + 1;
            index = text.AsSpan(runStart).IndexOfAny(MarkdownSpecialCharacters);
        }

        sb.Append(text, runStart, text.Length - runStart);
        return sb.ToString();
    }

    private static string ApplySimplePunctuation(string text)
    {
        if (text.Length == 0)
            return text;

        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            switch (c)
            {
                case '“' or '”':
                    sb.Append('"');
                    break;
                case '‘' or '’':
                    sb.Append('\'');
                    break;
                case '–':
                    sb.Append("--");
                    break;
                case '—':
                    sb.Append("---");
                    break;
                case '…':
                    sb.Append("...");
                    break;
                case '«':
                    sb.Append("<<");
                    break;
                case '»':
                    sb.Append(">>");
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>Replaces each line ending of Markdown (CRLF, CR or LF) with a space.</summary>
    private static string ReplaceLineEndingsWithSpaces(string text)
    {
        if (text.AsSpan().IndexOfAny('\r', '\n') < 0)
            return text;

        return text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');
    }

    /// <summary>Replaces each line ending of Markdown (CRLF, CR or LF) with LF.</summary>
    private static string NormalizeLineEndings(string text)
    {
        if (!text.Contains('\r', StringComparison.Ordinal))
            return text;

        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    private static SearchValues<char> CreateWhiteSpaceExceptSpace()
    {
        var chars = new List<char>();
        for (var c = 0; c <= char.MaxValue; c++)
        {
            if (c is not ' ' && char.IsWhiteSpace((char)c))
            {
                chars.Add((char)c);
            }
        }

        return SearchValues.Create(chars.ToArray());
    }

    private static string CollapseWhitespace(string text)
    {
        // Nothing to collapse when the only white spaces are single ' '
        if (!text.AsSpan().ContainsAny(WhiteSpaceExceptSpace) && !text.Contains("  ", StringComparison.Ordinal))
            return text;

        var sb = new StringBuilder(text.Length);
        var lastWasSpace = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                if (!lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                lastWasSpace = false;
            }
        }
        return sb.ToString();
    }

    private static string ReplaceEmojiWithShortcodes(string text, EmojiShortcodeMode emojiShortcodeMode)
    {
        if (text.Length == 0)
            return text;

        var mappings = emojiShortcodeMode switch
        {
            EmojiShortcodeMode.GitHub => EmojiShortcodeMappings.GitHub,
            EmojiShortcodeMode.Unicode => EmojiShortcodeMappings.Unicode,
            _ => EmojiShortcodeMappings.GitHub,
        };

        if (mappings.Count == 0)
            return text;

        var sb = new StringBuilder(text.Length);
        var changed = false;
        var index = 0;
        while (index < text.Length)
        {
            var remaining = text.AsSpan(index);
            var length = StringInfo.GetNextTextElementLength(remaining);
            var element = remaining[..length];
            index += length;

            // No mapping key is a single ASCII character, so ordinary text can be copied
            // without materializing a string for every grapheme cluster.
            if (length == 1 && char.IsAscii(element[0]))
            {
                sb.Append(element[0]);
                continue;
            }

            var textElement = element.ToString();
            if (mappings.TryGetValue(textElement, out var shortcode))
            {
                sb.Append(shortcode);
                changed = true;
                continue;
            }

            if (emojiShortcodeMode == EmojiShortcodeMode.GitHub &&
                TryNormalizeVariationSelectors(textElement, out var normalizedTextElement) &&
                mappings.TryGetValue(normalizedTextElement, out shortcode))
            {
                sb.Append(shortcode);
                changed = true;
                continue;
            }

            sb.Append(textElement);
        }

        return changed ? sb.ToString() : text;
    }

    /// <summary>
    /// Removes variation selectors (U+FE0E/U+FE0F) so emoji text elements can
    /// match mappings that do not include those selectors.
    /// </summary>
    private static bool TryNormalizeVariationSelectors(string text, [NotNullWhen(true)] out string? normalizedText)
    {
        normalizedText = null;
        if (text.IndexOfAny('\uFE0E', '\uFE0F') < 0)
            return false;

        var sb = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is 0xFE0E or 0xFE0F)
                continue;

            sb.Append(rune);
        }

        normalizedText = sb.ToString();
        return normalizedText.Length > 0;
    }

    /// <summary>
    /// Escapes the starts of the extended autolinks of the inline content of a block (see
    /// <see cref="EscapeExtendedAutolinks"/>), and the constructs that would start a new block when they appear at the
    /// beginning of a line: ordered list markers such as "1." and "4)", setext heading underlines, and the
    /// tags that start an HTML block. This runs per line because a line break inside a paragraph
    /// puts text at the start of a line without it being the start of the block. The content made of a single element
    /// written as raw HTML is left as an HTML block, which holds nothing else, and where a backslash is not an escape.
    /// </summary>
    private static string PostProcessLineStart(string text, bool isSingleRawHtmlElement)
    {
        if (!isSingleRawHtmlElement)
            text = EscapeExtendedAutolinks(text);

        if (!text.Contains('\n', StringComparison.Ordinal))
            return EscapeLineStart(isSingleRawHtmlElement ? text : PreventHtmlBlockStart(text, isFirstLine: true));

        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            lines[i] = EscapeLineStart(isSingleRawHtmlElement ? lines[i] : PreventHtmlBlockStart(lines[i], isFirstLine: i == 0));
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// Prevents the lines of a block of inline content from starting an HTML block. The tags written as raw HTML (the
    /// unknown elements passed through, the tags of <see cref="SubscriptStyle.Html"/>...) can start a line. An HTML
    /// block holds the rest of its line, and often the next lines until a blank line, as raw HTML: the code spans, the
    /// link titles and the other Markdown written there would be read as HTML. Such a line starts with a space written
    /// as a character reference instead: the line is then text, the tag is inline HTML, and the space renders as the
    /// whitespace that starts the paragraph or that follows the line break.
    /// </summary>
    private static string PreventHtmlBlockStarts(string text)
    {
        if (!text.Contains('<', StringComparison.Ordinal))
            return text;

        if (!text.Contains('\n', StringComparison.Ordinal))
            return PreventHtmlBlockStart(text, isFirstLine: true);

        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            lines[i] = PreventHtmlBlockStart(lines[i], isFirstLine: i == 0);
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// Writes a line so that it does not start an HTML block, by the start conditions of CommonMark. A tag alone on its
    /// line (start condition 7) cannot interrupt a paragraph, so it starts an HTML block only on the first line of a
    /// block. No other line can start a block after a line that holds an HTML block, because none is left.
    /// </summary>
    private static string PreventHtmlBlockStart(string line, bool isFirstLine)
    {
        var span = line.AsSpan().TrimStart(" \t");
        if (span.Length < 2 || span[0] is not '<')
            return line;

        if (span[1] is '!' or '?' || HtmlBlockStartCondition1Or6Regex().IsMatch(span) || (isFirstLine && HtmlBlockStartCondition7Regex().IsMatch(span)))
            return "&#32;" + line;

        return line;
    }

    // The tag names of the start conditions 1 and 6 of the HTML blocks of CommonMark. "source" is in the list of the
    // previous versions of the specification, which some renderers still use.
    [SuppressMessage("Security", "MA0009:Regular expressions should not be vulnerable to Denial of Service attacks", Justification = "The regex matches in linear time")]
    [GeneratedRegex("^</?(?:script|pre|textarea|style|address|article|aside|base|basefont|blockquote|body|caption|center|col|colgroup|dd|details|dialog|dir|div|dl|dt|fieldset|figcaption|figure|footer|form|frame|frameset|h[123456]|head|header|hr|html|iframe|legend|li|link|main|menu|menuitem|nav|noframes|ol|optgroup|option|p|param|search|section|source|summary|table|tbody|td|tfoot|th|thead|title|tr|track|ul)(?:[ \t\n\v\f\r]|/?>|$)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture)]
    private static partial Regex HtmlBlockStartCondition1Or6Regex();

    // A complete open or closing tag followed only by whitespace (start condition 7)
    [SuppressMessage("Security", "MA0009:Regular expressions should not be vulnerable to Denial of Service attacks", Justification = "The regex matches in linear time")]
    [GeneratedRegex("^(?:<[A-Za-z][A-Za-z0-9-]*(?:[ \t\n\v\f\r]+[a-zA-Z_:][a-zA-Z0-9:._-]*(?:[ \t\n\v\f\r]*=[ \t\n\v\f\r]*(?:[^\"'=<>`\x00-\x20]+|'[^']*'|\"[^\"]*\"))?)*[ \t\n\v\f\r]*/?>|</[A-Za-z][A-Za-z0-9-]*[ \t\n\v\f\r]*>)[ \t\n\v\f\r]*$", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
    private static partial Regex HtmlBlockStartCondition7Regex();

    private static string EscapeLineStart(string line)
    {
        if (line.Length == 0)
            return line;

        // Ordered list marker: a run of digits followed by '.' or ')'
        var i = 0;
        while (i < line.Length && char.IsAsciiDigit(line[i]))
            i++;

        if (i > 0 && i < line.Length && line[i] is '.' or ')')
            return string.Concat(line.AsSpan(0, i), "\\", line.AsSpan(i, 1), line.AsSpan(i + 1));

        // Setext heading underline: a line containing nothing but '='
        if (line[0] is '=' && IsSetextUnderline(line))
            return "\\" + line;

        return line;

        static bool IsSetextUnderline(string line)
        {
            foreach (var c in line)
            {
                if (c is not ('=' or ' '))
                    return false;
            }

            return true;
        }
    }

    /// <summary>
    /// Wraps content with inline markers (e.g., ** for bold), moving
    /// leading/trailing whitespace outside the markers.
    /// </summary>
    private static string WrapInlineMarker(string content, string marker)
    {
        if (string.IsNullOrWhiteSpace(content))
            return "";

        var start = 0;
        while (start < content.Length && content[start] == ' ')
            start++;
        var end = content.Length;
        while (end > start && content[end - 1] == ' ')
            end--;

        if (start == end)
            return content;

        var sb = new StringBuilder();
        if (start > 0) sb.Append(' ', start);
        sb.Append(marker);
        sb.Append(content, start, end - start);
        sb.Append(marker);
        if (end < content.Length) sb.Append(' ', content.Length - end);
        return sb.ToString();
    }

    /// <summary>
    /// Adds prefixes to each line of content.
    /// </summary>
    private static string PrefixLines(string content, string firstPrefix, string otherPrefix, string emptyPrefix)
    {
        var lines = content.Split('\n');
        var sb = new StringBuilder();
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0) sb.Append('\n');

            if (i == 0)
            {
                sb.Append(firstPrefix);
                sb.Append(lines[i]);
            }
            else if (lines[i].Length == 0)
            {
                sb.Append(emptyPrefix);
            }
            else
            {
                sb.Append(otherPrefix);
                sb.Append(lines[i]);
            }
        }
        return sb.ToString();
    }

    // =========================================================================
    // Classification helpers
    // =========================================================================

    private static bool IsBlockElement(Node node)
    {
        return node is Element el && el.LocalName is
            "h1" or "h2" or "h3" or "h4" or "h5" or "h6"
            or "p" or "blockquote" or "pre" or "ul" or "ol" or "li"
            or "hr" or "table" or "thead" or "tbody" or "tfoot" or "tr"
            or "div" or "article" or "section" or "nav" or "aside"
            or "header" or "footer" or "main"
            or "dl" or "dt" or "dd" or "figure" or "figcaption"
            or "details" or "summary";
    }

    private const string StrippedElementsSelector = "script, style, noscript";

    private static bool IsStrippedElement(Node node)
    {
        return node is Element el && el.LocalName is "script" or "style" or "noscript";
    }

    /// <summary>
    /// A list is "loose" if any list item contains block elements other than sublists.
    /// </summary>
    private static bool IsLooseList(Element listElement)
    {
        for (var li = listElement.FirstElementChild; li is not null; li = li.NextElementSibling)
        {
            if (li.LocalName != "li")
                continue;
            for (var child = li.FirstElementChild; child is not null; child = child.NextElementSibling)
            {
                if (child.LocalName is not "ul" and not "ol" && IsBlockElement(child))
                    return true;
            }
        }
        return false;
    }

    private static int CountMaxConsecutiveChars(string text, char target)
    {
        var max = 0;
        var current = 0;
        foreach (var c in text)
        {
            if (c == target)
            {
                current++;
            }
            else
            {
                max = Math.Max(max, current);
                current = 0;
            }
        }
        return Math.Max(max, current);
    }

    /// <summary>
    /// Returns the single non-whitespace child node, or null if there are
    /// zero or multiple significant children.
    /// </summary>
    private static Node? GetSingleSignificantChild(Element element)
    {
        Node? result = null;
        for (var child = element.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Text text && string.IsNullOrWhiteSpace(text.Data))
                continue;
            if (result is not null)
                return null;
            result = child;
        }
        return result;
    }

    private static void FlushInlineBuffer(StringBuilder inlineBuf, List<Node> inlineNodes, List<string> blocks, ConversionState state)
    {
        var inline = TrimInline(CollapseInlineSpaces(inlineBuf.ToString()));
        inlineBuf.Clear();
        if (inline.Length > 0)
            blocks.Add(PostProcessLineStart(inline, IsSingleRawHtmlElement(inlineNodes, state)));

        inlineNodes.Clear();
    }

    /// <summary>
    /// Gets a value indicating whether the inline content of a block is a single element written as raw HTML. Such a
    /// block can be an HTML block: it holds nothing else than the HTML of the element.
    /// </summary>
    private static bool IsSingleRawHtmlElement(List<Node> nodes, ConversionState state)
    {
        var found = false;
        foreach (var node in nodes)
        {
            if (IsStrippedElement(node) || string.IsNullOrWhiteSpace(state.GetConverted(node)))
                continue;

            if (found || !state.IsRawHtml(node))
                return false;

            found = true;
        }

        return found;
    }

    /// <summary>
    /// Same as <see cref="IsSingleRawHtmlElement"/>, for a block whose inline content is all the children of a node.
    /// </summary>
    private static bool HasSingleRawHtmlElement(Node parent, ConversionState state)
    {
        var found = false;
        for (var node = parent.FirstChild; node is not null; node = node.NextSibling)
        {
            if (IsStrippedElement(node) || string.IsNullOrWhiteSpace(state.GetConverted(node)))
                continue;

            if (found || !state.IsRawHtml(node))
                return false;

            found = true;
        }

        return found;
    }

    /// <summary>
    /// Gets the HTML written for an element passed through as raw HTML among the inline content, and records it.
    /// </summary>
    private static string GetInlineRawHtml(Element element, ConversionState state)
    {
        state.SetRawHtml(element);
        return GetRawHtml(element);
    }

    /// <summary>
    /// Trims the inline content of a block: the whitespace, the hard line breaks at its start and at its end, which
    /// render nothing there, and a content made of nothing else than spaces preserved by CSS.
    /// </summary>
    private static string TrimInline(string content)
    {
        var start = 0;
        var end = content.Length;
        while (true)
        {
            while (start < end && char.IsWhiteSpace(content[start]))
                start++;

            if (start + 1 < end && content[start] is '\\' && content[start + 1] is '\n')
            {
                start += 2;
                continue;
            }

            break;
        }

        while (true)
        {
            while (end > start && char.IsWhiteSpace(content[end - 1]))
                end--;

            // A backslash that was followed by a line break is a hard line break
            if (end > start && end < content.Length && content[end - 1] is '\\' && content[end] is '\n')
            {
                end--;
                continue;
            }

            break;
        }

        var result = content[start..end];
        if (result.Contains("&nbsp;", StringComparison.Ordinal) && IsBlank(result))
            return "";

        return result;

        static bool IsBlank(string text)
        {
            var withoutSpaces = text.Replace("&nbsp;", "", StringComparison.Ordinal).Replace("\\\n", "", StringComparison.Ordinal);
            return string.IsNullOrWhiteSpace(withoutSpaces);
        }
    }

    /// <summary>
    /// Collapses runs of multiple spaces into a single space, except when
    /// the spaces precede a newline (trailing spaces for line breaks).
    /// </summary>
    private static string CollapseInlineSpaces(string text)
    {
        // Every run of spaces is a single space: nothing to collapse
        if (!text.Contains("  ", StringComparison.Ordinal))
            return text;

        var sb = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == ' ')
            {
                var start = i;
                while (i < text.Length && text[i] == ' ')
                    i++;

                if (i - start > 1 && i < text.Length && text[i] == '\n')
                    sb.Append("  "); // preserve trailing spaces before line break
                else
                    sb.Append(' ');
            }
            else
            {
                sb.Append(text[i]);
                i++;
            }
        }
        return sb.ToString();
    }

    // =========================================================================
    // State
    // =========================================================================

    private sealed class ConversionState
    {
        private readonly Dictionary<Node, string> _converted = [];
        private readonly HashSet<Element> _rawHtml = [];
        private readonly Dictionary<Element, WhiteSpaceMode> _whiteSpace = [];

        private readonly Node _root;
        private Dictionary<Text, int>? _startColumns;

        public HtmlToMarkdownOptions Options { get; }

        /// <summary>Gets the blocks of the node that <see cref="ConvertChildNodes"/> converts.</summary>
        public List<string> Blocks { get; } = [];

        /// <summary>Gets the pending inline content of the node that <see cref="ConvertChildNodes"/> converts.</summary>
        public StringBuilder InlineBuffer { get; } = new();

        /// <summary>Gets the nodes whose Markdown is in <see cref="InlineBuffer"/>.</summary>
        public List<Node> InlineNodes { get; } = [];

        /// <summary>Gets or sets the number of characters that the spans of the tables can still duplicate in the document.</summary>
        public long RemainingDuplicatedTableContentLength { get; set; } = MaximumDuplicatedTableContentLength;

        public ConversionState(HtmlToMarkdownOptions options, Node root)
        {
            Options = options;
            _root = root;
        }

        /// <summary>
        /// Gets the column of the rendered line at which a text starts, so that a tab advances to the same position as
        /// in a browser when elements split the line. A line starts at a block element, a <c>br</c> or a preserved line
        /// break. The columns of all the texts are computed in one pass, the first time one is needed.
        /// </summary>
        public int GetStartColumn(Text text)
        {
            if (_startColumns is null)
            {
                _startColumns = [];
                ComputeStartColumns();
            }

            return _startColumns.TryGetValue(text, out var column) ? column : 0;
        }

        private void ComputeStartColumns()
        {
            var column = 0;
            var stack = new Stack<(Node Node, bool Exiting)>();
            PushChildren(stack, _root);
            while (stack.Count > 0)
            {
                var (node, exiting) = stack.Pop();
                if (node is Text text)
                {
                    _startColumns![text] = column;
                    column = AdvanceColumn(column, text);
                    continue;
                }

                if (node is not Element element || IsStrippedElement(element))
                    continue;

                if (element.LocalName is "br" || IsBlockElement(element))
                    column = 0;

                if (!exiting)
                {
                    stack.Push((element, Exiting: true));
                    PushChildren(stack, element);
                }
            }

            static void PushChildren(Stack<(Node Node, bool Exiting)> stack, Node parent)
            {
                var children = parent.ChildNodes;
                for (var i = children.Count - 1; i >= 0; i--)
                {
                    stack.Push((children[i], Exiting: false));
                }
            }
        }

        private int AdvanceColumn(int column, Text text)
        {
            var whiteSpace = Options.UseCssWhiteSpace ? GetWhiteSpace(text.ParentElement) : WhiteSpaceMode.Collapse;
            var data = whiteSpace switch
            {
                WhiteSpaceMode.Collapse or WhiteSpaceMode.PreserveBreaks => CollapseWhitespaceExceptLineBreaks(text.Data, whiteSpace),
                WhiteSpaceMode.PreserveSpaces => text.Data.Replace('\n', ' '),
                _ => text.Data,
            };
            foreach (var c in data)
            {
                column = c switch
                {
                    '\n' => 0,
                    '\t' => column + TabSize - (column % TabSize),
                    _ => column + 1,
                };
            }

            return column;

            static string CollapseWhitespaceExceptLineBreaks(string data, WhiteSpaceMode whiteSpace)
            {
                if (whiteSpace is WhiteSpaceMode.Collapse)
                    return CollapseWhitespace(data);

                return string.Join('\n', data.Split('\n').Select(CollapseWhitespace));
            }
        }

        public void SetConverted(Node node, string markdown) => _converted[node] = markdown;

        public string GetConverted(Node node) => _converted.TryGetValue(node, out var markdown) ? markdown : "";

        /// <summary>Records that an element is written as raw HTML, with its content.</summary>
        public void SetRawHtml(Element element) => _rawHtml.Add(element);

        public bool IsRawHtml(Node node) => node is Element element && _rawHtml.Contains(element);

        /// <summary>
        /// Gets the white-space mode that applies to the content of an element: the one its style declares, else the one
        /// of its parent, as the property is inherited. Each element is resolved once.
        /// </summary>
        public WhiteSpaceMode GetWhiteSpace(Element? element)
        {
            var mode = WhiteSpaceMode.Collapse;
            List<Element>? unresolved = null;
            for (var current = element; current is not null; current = current.ParentElement)
            {
                if (_whiteSpace.TryGetValue(current, out var cached))
                {
                    mode = cached;
                    break;
                }

                if (GetDeclaredWhiteSpace(current) is { } declared)
                {
                    mode = declared;
                    _whiteSpace[current] = declared;
                    break;
                }

                unresolved ??= [];
                unresolved.Add(current);
            }

            if (unresolved is not null)
            {
                foreach (var item in unresolved)
                {
                    _whiteSpace[item] = mode;
                }
            }

            return mode;
        }
    }

    /// <summary>The handling of the spaces and line breaks of a text, from the CSS white-space properties.</summary>
    private enum WhiteSpaceMode
    {
        Collapse,
        Preserve,
        PreserveBreaks,
        PreserveSpaces,
    }
}
