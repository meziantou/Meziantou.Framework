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

    // The whitespace that HTML collapses, except ' ', and the control characters that a renderer shows as whitespace. The
    // other whitespace characters, such as the no-break space and the ideographic space, are not collapsed.
    private static readonly SearchValues<char> CollapsibleWhiteSpaceExceptSpace = SearchValues.Create("\t\n\v\f\r\u0085");

    /// <summary>Converts an HTML fragment to Markdown using default options.</summary>
    /// <param name="html">The HTML fragment to convert.</param>
    /// <returns>The converted Markdown text.</returns>
    /// <exception cref="ArgumentException">The fragment is longer than <see cref="HtmlToMarkdownOptions.MaxInputLength"/>, or creates more elements than <see cref="HtmlToMarkdownOptions.MaxElementCount"/>.</exception>
    public static string Convert(string html)
    {
        return Convert(html, new HtmlToMarkdownOptions());
    }

    /// <summary>Converts an HTML fragment to Markdown using the specified options.</summary>
    /// <param name="html">The HTML fragment to convert.</param>
    /// <param name="options">The conversion options.</param>
    /// <returns>The converted Markdown text.</returns>
    /// <exception cref="ArgumentException">The fragment is longer than <see cref="HtmlToMarkdownOptions.MaxInputLength"/>, or creates more elements than <see cref="HtmlToMarkdownOptions.MaxElementCount"/>.</exception>
    public static string Convert(string html, HtmlToMarkdownOptions options)
    {
        if (html is not null && html.Length > options.MaxInputLength)
            throw new ArgumentException($"The fragment is longer than {options.MaxInputLength.ToString(CultureInfo.InvariantCulture)} characters (see {nameof(HtmlToMarkdownOptions)}.{nameof(HtmlToMarkdownOptions.MaxInputLength)})", nameof(html));

        if (string.IsNullOrWhiteSpace(html))
            return "";

        // The head and body elements are not part of the fragment (the parser does not count the html element)
        const int DocumentElementCount = 2;
        var maxElementCount = options.MaxElementCount > int.MaxValue - DocumentElementCount ? int.MaxValue : options.MaxElementCount + DocumentElementCount;
        Document document;
        try
        {
            // The Markdown holds the text of the options once: the selectedcontent elements are not filled with the selected one
            document = new HtmlDocumentParser(new HtmlParserOptions { MaxElementCount = maxElementCount, UpdatesSelectedContent = false }).Parse("<body>" + html + "</body>");
        }
        catch (HtmlParserLimitExceededException ex)
        {
            throw new ArgumentException($"The fragment creates more than {options.MaxElementCount.ToString(CultureInfo.InvariantCulture)} elements (see {nameof(HtmlToMarkdownOptions)}.{nameof(HtmlToMarkdownOptions.MaxElementCount)})", nameof(html), ex);
        }

        return ConvertNode(document, options);
    }

    /// <summary>Converts the content of a node to Markdown using default options.</summary>
    /// <param name="node">The node whose children are converted. The content of a document is the content of its body.</param>
    /// <returns>The converted Markdown text.</returns>
    /// <remarks>The node is not modified. <see cref="HtmlToMarkdownOptions.MaxInputLength"/> and <see cref="HtmlToMarkdownOptions.MaxElementCount"/> do not apply: set the limits of the parser that creates the node.</remarks>
    public static string Convert(Node node)
    {
        return Convert(node, new HtmlToMarkdownOptions());
    }

    /// <summary>Converts the content of a node to Markdown using the specified options.</summary>
    /// <param name="node">The node whose children are converted. The content of a document is the content of its body.</param>
    /// <param name="options">The conversion options.</param>
    /// <returns>The converted Markdown text.</returns>
    /// <remarks>The node is not modified. <see cref="HtmlToMarkdownOptions.MaxInputLength"/> and <see cref="HtmlToMarkdownOptions.MaxElementCount"/> do not apply: set the limits of the parser that creates the node.</remarks>
    public static string Convert(Node node, HtmlToMarkdownOptions options)
    {
        ArgumentNullException.ThrowIfNull(node);
        return ConvertNode(node, options);
    }

    private static string ConvertNode(Node node, HtmlToMarkdownOptions options)
    {
        if (node is Document document)
            node = document.Body ?? node;

        // The other child of the html element is the head, which is not displayed
        if (node is HtmlHtmlElement)
            node = node.ChildNodes.FirstOrDefault(child => child is HtmlBodyElement or HtmlFrameSetElement) ?? node;

        var blocks = new DocumentBuilder(options, node).Build();
        return new BlockWriter(options).Write(blocks).Trim('\n', '\r');
    }

    private const int TabSize = 8;

    private static string GetHardLineBreak(HtmlToMarkdownOptions options)
    {
        return options.LineBreakStyle is LineBreakStyle.Backslash ? "\\\n" : "  \n";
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

    // CommonMark allows an ordered list marker of at most nine digits.
    private const int MaximumListStart = 999_999_999;

    /// <summary>
    /// Parses the number of an ordered list or of one of its items. A value that cannot produce a valid Markdown list
    /// marker is ignored, because emitting it would turn the list into a plain paragraph.
    /// </summary>
    private static int? ParseListNumber(string? value)
    {
        if (!int.TryParse(value, CultureInfo.InvariantCulture, out var number))
            return null;

        return number is < 0 or > MaximumListStart ? null : number;
    }

    /// <summary>
    /// Writes a code span. The block structure is read before the code spans, so a line ending in a code span could end
    /// the paragraph, on a blank line, or start a block, such as an HTML block, and the rest of the code would be read
    /// as Markdown or raw HTML. A code span renders its line endings as spaces, so they are written as spaces. In a table
    /// cell, a pipe ends the cell even in a code span: it is escaped, and the table removes the backslash. A content that ends
    /// with a backslash is padded with spaces, so that the backticks that end a code span are never after a backslash, as an
    /// escaped backtick of the text is (see <see cref="InlineWriter"/>).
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

    /// <summary>Writes a code with its HTML tags, where a code span would be read as something else.</summary>
    private static string CreateCodeElement(string content)
    {
        var sb = new StringBuilder("<code>");
        foreach (var c in ReplaceLineEndingsWithSpaces(content))
        {
            if (char.IsAsciiLetterOrDigit(c) || c is ' ' || !char.IsAscii(c))
            {
                sb.Append(c);
            }
            else
            {
                sb.Append(CultureInfo.InvariantCulture, $"&#{(int)c};");
            }
        }

        return sb.Append("</code>").ToString();
    }

    /// <summary>
    /// Gets the text of a <c>code</c> or <c>pre</c> element as a browser displays it: a <c>br</c> is a line break, a block
    /// starts on a new line, a tab separates the cells of a table, and the elements that are not displayed are skipped.
    /// </summary>
    private static string GetCodeText(Element element)
    {
        var sb = new StringBuilder();
        var isBlockPending = false;
        Node current = element;
        while (true)
        {
            var next = Enter(current) ? current.FirstChild : null;
            while (next is null)
            {
                if (current != element && IsBlockElement(current))
                    isBlockPending = true;

                if (current == element)
                    return sb.ToString();

                next = current.NextSibling;
                if (next is null)
                {
                    current = current.ParentNode!;
                }
            }

            current = next;
        }

        bool Enter(Node node)
        {
            switch (node)
            {
                case Text { ParentElement.LocalName: "table" or "thead" or "tbody" or "tfoot" or "tr" }:
                    return false;

                case Text text:
                    if (text.Data.Length > 0)
                    {
                        StartLine();
                        sb.Append(text.Data);
                    }

                    return false;

                case Element { LocalName: "br" }:
                    StartLine();
                    sb.Append('\n');
                    return false;

                case Element child when child != element:
                    if (IsStrippedElement(child))
                        return false;

                    if (IsBlockElement(child))
                    {
                        isBlockPending = true;
                    }
                    else if (child.LocalName is "td" or "th" && child.PreviousElementSibling is { LocalName: "td" or "th" })
                    {
                        StartLine();
                        sb.Append('\t');
                    }

                    return true;

                default:
                    return node is Element;
            }
        }

        void StartLine()
        {
            if (isBlockPending && sb.Length > 0 && sb[^1] is not '\n')
                sb.Append('\n');

            isBlockPending = false;
        }
    }

    private static string ConvertImage(Element element, bool isInTableCell)
    {
        var src = element.GetAttribute("src");
        if (string.IsNullOrEmpty(src))
            return "";

        var sb = new StringBuilder();
        sb.Append("![");
        AppendImageDescription(sb, element.GetAttribute("alt") ?? "");
        sb.Append("](");
        AppendLinkDestinationAndTitle(sb, src, element.GetAttribute("title"), isInTableCell);
        sb.Append(')');
        return sb.ToString();
    }

    private static string ConvertEmbeddedContentToLink(Element element, HtmlToMarkdownOptions options, bool isInTableCell)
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
        sb.Append(EscapeMarkdown(label, options));
        sb.Append("](");
        AppendLinkDestinationAndTitle(sb, src, title: null, isInTableCell);
        sb.Append(')');
        return sb.ToString();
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

    /// <summary>Where the HTML of an element written as raw HTML is.</summary>
    private enum RawHtmlContext
    {
        /// <summary>In an HTML block, whatever is around the element.</summary>
        HtmlBlock,

        /// <summary>In a paragraph, or in an HTML block when the element is alone in the paragraph.</summary>
        Block,

        /// <summary>In a heading or in a term, where a line break would end the block.</summary>
        SingleLine,

        /// <summary>In a cell of a pipe table, where a line break ends the row and a pipe ends the cell.</summary>
        TableCell,
    }

    private static string GetRawHtml(Element element, RawHtmlContext context) => GetRawHtml(element, context, out _);

    /// <summary>
    /// Gets the HTML written for an element passed through as raw HTML. A blank line ends an HTML block, and a raw HTML
    /// tag cannot span one, so the blank lines are removed from the copy that is written. In text, where a line can be
    /// significant (in a <c>pre</c> element), an empty comment is inserted on the blank line instead: it renders nothing.
    /// The blank lines of comments, <c>textarea</c> and <c>title</c> elements are
    /// removed, because markup there would be read as text. In a heading, a term or a table cell, the HTML is written on one
    /// line.
    /// </summary>
    /// <remarks>
    /// The text between the tags of inline HTML is Markdown, so the characters that Markdown would read there are written as
    /// character references (see <see cref="MarkCharacterReferences"/>), which an HTML block keeps and the browser decodes. The
    /// elements and the attributes that Markdown does not read as inline HTML are removed: see <see cref="RemoveInvalidTags"/>. The
    /// elements whose text cannot have references are replaced: see <see cref="ReplaceRawTextElements"/>.
    /// The line breaks of the attribute values are always written as character references: in inline HTML, the start of a
    /// line of a value would be escaped, or read as the start of a block.
    /// </remarks>
    /// <param name="hasLineBreaks">Whether the line breaks of the text are written as <c>&lt;br&gt;</c>, in a table cell.</param>
    private static string GetRawHtml(Element element, RawHtmlContext context, out bool hasLineBreaks)
    {
        hasLineBreaks = false;
        var html = GetOuterHtmlWithoutStrippedElements(element);
        if (CanWriteHtml())
            return html;

        // The text gets a character that is not in the HTML before the characters to write as references, as the serializer
        // would escape the & of a reference
        var unusedCharacter = '\uE000';
        var referenceMark = GetUnusedCharacter();
        var lineBreak = GetUnusedCharacter();

        var clone = ReplaceRawTextElements(CopyWithoutStrippedElements(element));
        var document = element.OwnerDocument!;
        if (context is not RawHtmlContext.HtmlBlock)
            RemoveInvalidTags(clone);

        foreach (var node in GetNodes(clone))
        {
            switch (node)
            {
                case Element el:
                    foreach (var attribute in el.Attributes)
                    {
                        var value = NormalizeLineEndings(attribute.Value).Replace("\n", referenceMark + "\n", StringComparison.Ordinal);
                        if (context is RawHtmlContext.TableCell)
                            value = value.Replace("|", referenceMark + "|", StringComparison.Ordinal);

                        if (value != attribute.Value)
                            attribute.Value = value;
                    }

                    break;

                case Comment comment:
                    var commentData = NormalizeLineEndings(comment.Data);
                    comment.Data = context is RawHtmlContext.HtmlBlock or RawHtmlContext.Block ? RemoveBlankLines(commentData) : commentData.Replace('\n', ' ');
                    break;

                case Text text:
                    RewriteText(text, ref hasLineBreaks);
                    break;
            }
        }

        html = clone.OuterHtml;
        if (hasLineBreaks)
        {
            var lines = html.Split(lineBreak).Select(line => line.Trim(' ')).Where(line => line.Length > 0);
            html = string.Join("<br>", lines);
        }

        return WriteCharacterReferences(html, referenceMark, context);

        bool CanWriteHtml()
        {
            var specialCharacters = context switch
            {
                RawHtmlContext.HtmlBlock => "`\r",
                RawHtmlContext.Block => "`\r\\[]*_~:.)=+^\"{",
                RawHtmlContext.SingleLine => "`\r\\[]*_~:.=+^\"{\n",
                _ => "`\r\\[]*_~:.=+^\"{\n|",
            };

            if (GetNodes(element).Exists(IsReplacedRawTextElement))
                return false;

            // Most elements have none of these characters. The colons, the dots... of the attributes are not rewritten.
            if (html.AsSpan().IndexOfAny(specialCharacters) >= 0)
            {
                if (context is RawHtmlContext.HtmlBlock || html.AsSpan().IndexOfAny("`\r|\n") >= 0)
                    return false;

                foreach (var node in GetNodes(element))
                {
                    // The texts around an element that is removed are a single text in the copy
                    if (node != element && IsStrippedElement(node))
                        return false;

                    if (node is Text text && !IsStrippedElement(text.ParentNode!) && MarkCharacterReferences(text.Data, mark: '\0', context).Length != text.Data.Length)
                        return false;
                }
            }

            if (context is not RawHtmlContext.HtmlBlock && HasInvalidTag(element))
                return false;

            return !html.Contains('\n', StringComparison.Ordinal)
                || (!ContainsBlankLine(html) && !html.Contains("  \n", StringComparison.Ordinal) && !HasAttributeWithLineBreak(element));
        }

        char GetUnusedCharacter()
        {
            while (html.Contains(unusedCharacter, StringComparison.Ordinal))
                unusedCharacter++;

            return unusedCharacter++;
        }

        void RewriteText(Text text, ref bool hasLineBreaks)
        {
            var parentName = text.ParentElement?.LocalName;
            var isEscapableRawText = parentName is "textarea" or "title";
            var data = NormalizeLineEndings(text.Data);

            // The text that is left in the other raw text elements has no syntax
            if (!IsRawTextElement(text.ParentNode))
                data = MarkCharacterReferences(data, referenceMark, context);

            if (context is RawHtmlContext.HtmlBlock or RawHtmlContext.Block)
            {
                if (!ContainsBlankLine(data))
                {
                    text.Data = data;
                }
                else if (isEscapableRawText || IsRawTextElement(text.ParentNode))
                {
                    text.Data = RemoveBlankLines(data);
                }
                else
                {
                    text.Data = data;
                    InsertCommentsOnBlankLines(text, document);
                }

                return;
            }

            if (IsRawTextElement(text.ParentNode))
            {
                data = data.Replace('\n', ' ');
            }
            else if (isEscapableRawText)
            {
                data = data.Replace("\n", referenceMark + "\n", StringComparison.Ordinal);
            }
            else if (context is RawHtmlContext.SingleLine)
            {
                data = CollapseWhitespace(data);
            }
            else if (data.Contains('\n', StringComparison.Ordinal))
            {
                data = data.Replace('\n', lineBreak);
                hasLineBreaks = true;
            }

            text.Data = data;
        }

        static bool HasAttributeWithLineBreak(Element element)
            => GetNodes(element).OfType<Element>().Any(el => el.Attributes.Any(attribute => attribute.Value.Contains('\n', StringComparison.Ordinal)));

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

    /// <summary>
    /// Replaces the elements whose text the browser does not decode, where a character reference would be displayed as it is. Their
    /// text would be Markdown, or HTML when the renderer escapes their tags, as the tag filter of GitHub Flavored Markdown does. A
    /// <c>pre</c> element displays the same as <c>xmp</c> and <c>plaintext</c>. The browsers do not display the text of
    /// <c>iframe</c>, <c>noembed</c> and <c>noframes</c>: it is removed when it has syntax.
    /// </summary>
    private static Element ReplaceRawTextElements(Element root)
    {
        foreach (var element in GetNodes(root).Where(IsReplacedRawTextElement).Cast<Element>().ToList())
        {
            if (element.LocalName is "iframe" or "noembed" or "noframes")
            {
                element.TextContent = "";
                continue;
            }

            var document = element.OwnerDocument!;
            var pre = document.CreateElement("pre");
            foreach (var attribute in element.Attributes.ToList())
            {
                element.RemoveAttributeNode(attribute);
                pre.SetAttributeNode(attribute);
            }

            // The parser ignores a line break at the start of a pre element
            if (element.FirstChild is Text { Data: ['\n' or '\r', ..] })
                pre.AppendChild(document.CreateComment(""));

            while (element.FirstChild is { } child)
            {
                pre.AppendChild(child);
            }

            if (element == root)
            {
                root = pre;
            }
            else
            {
                element.ParentNode!.ReplaceChild(pre, element);
            }
        }

        return root;
    }

    private static bool IsReplacedRawTextElement(Node node)
        => IsRawTextElement(node) && (((Element)node).LocalName is "xmp" or "plaintext" || MayHaveSyntax(node.TextContent));

    // The text can be rendered in any context: a text that is only made of words is kept
    private static bool MayHaveSyntax(string? text)
        => text is not null && (text.AsSpan().ContainsAny('<', '&', '`') || MarkCharacterReferences(text, mark: '\0', RawHtmlContext.TableCell).Length != text.Length);

    /// <summary>Whether the text of an element is not decoded by the browser, without the elements that are always removed.</summary>
    private static bool IsRawTextElement(Node? node)
        => node is HtmlElement { LocalName: "xmp" or "iframe" or "noembed" or "noframes" or "plaintext" };

    /// <summary>Gets an element and its descendants, with the content of the templates, which is not one of their children.</summary>
    private static List<Node> GetNodes(Element root)
    {
        var nodes = root.DescendantsAndSelf().ToList();
        for (var i = 0; i < nodes.Count; i++)
        {
            if (nodes[i] is HtmlTemplateElement template)
                nodes.AddRange(template.Content.Descendants());
        }

        return nodes;
    }

    /// <summary>
    /// Adds a mark before the characters of a text of an element written as raw HTML that Markdown would read as syntax:
    /// <see cref="WriteCharacterReferences"/> writes them as character references. The characters that cannot start or end
    /// anything are left as they are, so that the text stays readable: a <c>*</c> between two spaces, a <c>_</c> in a word,
    /// a backslash before a letter, a single <c>=</c>. The syntaxes are the ones of CommonMark, of GitHub Flavored Markdown and of
    /// the extensions of Markdig: marked (<c>==</c>), inserted (<c>++</c>) and superscript (<c>^</c>) text, citations (<c>""</c>), custom
    /// containers (<c>::</c>), generic attributes (<c>{#id}</c>) and lists numbered by letters (<c>a.</c>). The start of the lines and the dollars, which depend on the rest of the paragraph, are escaped
    /// with it (see <see cref="PostProcessLineStart"/>), and the serializer writes <c>&amp;</c>, <c>&lt;</c> and <c>&gt;</c>. The email
    /// addresses stay as they are, as in the other texts: GitHub Flavored Markdown links them after it decodes the references.
    /// </summary>
    private static string MarkCharacterReferences(string text, char mark, RawHtmlContext context)
    {
        if (context is RawHtmlContext.HtmlBlock)
            return text.Replace("`", mark + "`", StringComparison.Ordinal);

        if (text.AsSpan().IndexOfAny(RawHtmlTextSpecialCharacters) < 0)
            return text;

        // The spaces around the line breaks of a cell are removed, and the line breaks are tags
        var canKeepDelimiters = context is not RawHtmlContext.TableCell || !text.Contains('\n', StringComparison.Ordinal);
        var runEnd = 0;
        var isSyntaxRun = false;
        var sb = new StringBuilder(text.Length + 16);
        for (var i = 0; i < text.Length; i++)
        {
            if (IsSyntax(i))
                sb.Append(mark);

            sb.Append(text[i]);
        }

        return sb.ToString();

        bool IsSyntax(int index)
        {
            switch (text[index])
            {
                case '`' or '[' or ']':
                    return true;

                case '|':
                    return context is RawHtmlContext.TableCell;

                // An escape, or a hard line break. A tag, or a no-break space written as a reference, can follow the text.
                case '\\':
                    return index + 1 == text.Length || text[index + 1] is '\n' or '\u00A0' || IsAsciiPunctuation(text[index + 1]) || IsBeforeCellLineBreak(index + 1);

                case '*' or '~' or '^':
                    return !IsBetweenSpaces(index, index + 1);

                // These delimiters have two characters or more
                case '=' or '+' or '"':
                    return IsDelimiterRun(index);

                // The start of generic attributes, and of the expressions of the template engines
                case '{':
                    var next = text.AsSpan(index + 1).TrimStart();
                    return next.IsEmpty || char.IsAsciiLetter(next[0]) || next[0] is '#' or '.' or '_' or ':' or '{' or '}';

                case '_':
                    return index == 0 || index + 1 == text.Length || !char.IsAsciiLetterOrDigit(text[index - 1]) || !char.IsAsciiLetterOrDigit(text[index + 1]);

                case ':':
                    return IsDelimiterRun(index) || IsExtendedAutolinkColon(text, index);

                case '.':
                    return IsExtendedAutolinkDot(text, index) || IsAlphabeticListMarker(index);

                case ')':
                    return IsAlphabeticListMarker(index);

                // Two spaces at the end of a line are a hard line break
                case ' ':
                    return context is RawHtmlContext.Block && index > 0 && index + 1 < text.Length && text[index - 1] is ' ' && text[index + 1] is '\n' && !IsBlankLine(index);

                default:
                    return false;
            }
        }

        // The characters are read in order: a run is read once, from its first character
        bool IsDelimiterRun(int index)
        {
            if (index >= runEnd)
            {
                runEnd = index + 1;
                while (runEnd < text.Length && text[runEnd] == text[index])
                    runEnd++;

                isSyntaxRun = runEnd - index > 1 && !IsBetweenSpaces(index, runEnd);
            }

            return isSyntaxRun;
        }

        // Such a delimiter neither opens nor closes anything
        bool IsBetweenSpaces(int start, int end)
            => canKeepDelimiters && start > 0 && end < text.Length && text[start - 1] is ' ' or '\t' or '\n' && text[end] is ' ' or '\t' or '\n';

        // The spaces before a line break of a cell are removed: the character before them is next to the br tag
        bool IsBeforeCellLineBreak(int index)
            => context is RawHtmlContext.TableCell && text.AsSpan(index).TrimStart(' ') is ['\n', ..];

        // The marker of an ordered list numbered by letters or roman numbers, at the start of a line: a. or iv)
        bool IsAlphabeticListMarker(int index)
        {
            if (context is not RawHtmlContext.Block || (index + 1 < text.Length && text[index + 1] is not (' ' or '\t' or '\n')))
                return false;

            var start = index;
            while (start > 0 && char.IsAsciiLetter(text[start - 1]))
                start--;

            if (index - start != 1 && (index == start || text.AsSpan(start, index - start).ContainsAnyExcept("ivxlcdmIVXLCDM")))
                return false;

            while (start > 0 && text[start - 1] is ' ' or '\t')
                start--;

            return start > 0 && text[start - 1] is '\n';
        }

        // The first line of the text follows a tag
        bool IsBlankLine(int index)
        {
            var start = text.AsSpan(0, index + 1).LastIndexOf('\n') + 1;
            return start > 0 && text.AsSpan(start, index - start).IsWhiteSpace();
        }
    }

    // The characters that MarkCharacterReferences may mark
    private static readonly SearchValues<char> RawHtmlTextSpecialCharacters = SearchValues.Create("`[]|\\*~_:.) =+^\"{");

    /// <summary>
    /// Writes the characters that follow a mark as character references. In a heading, a term or a table cell, the other line
    /// breaks are spaces, and in a table cell the other pipes, which are where no reference is decoded, are escaped: the table
    /// removes the backslash.
    /// </summary>
    private static string WriteCharacterReferences(string html, char mark, RawHtmlContext context)
    {
        var sb = new StringBuilder(html.Length + 16);
        for (var i = 0; i < html.Length; i++)
        {
            var c = html[i];
            if (c == mark)
            {
                i++;
                sb.Append(CultureInfo.InvariantCulture, $"&#{(int)html[i]};");
            }
            else if (c is '\n' && context is RawHtmlContext.SingleLine or RawHtmlContext.TableCell)
            {
                sb.Append(' ');
            }
            else if (c is '|' && context is RawHtmlContext.TableCell)
            {
                sb.Append("\\|");
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Removes the tags that Markdown would not read as inline HTML, and their attributes: the parser of HTML accepts almost any
    /// character in a name, and Markdown would read such a tag as text, or as an autolink (<c>&lt;st1:place&gt;</c>). The content of
    /// the elements is kept.
    /// </summary>
    private static void RemoveInvalidTags(Element root)
    {
        var hasRemovedElements = false;
        foreach (var element in GetNodes(root).OfType<Element>())
        {
            if (element != root && !IsRawHtmlTagName(element.TagName))
            {
                while (element.FirstChild is { } child)
                {
                    element.ParentNode!.InsertBefore(child, element);
                }

                element.ParentNode!.RemoveChild(element);
                hasRemovedElements = true;
                continue;
            }

            foreach (var attribute in element.Attributes.Where(attribute => !IsRawHtmlAttributeName(attribute.Name)).ToList())
            {
                element.RemoveAttributeNode(attribute);
            }
        }

        // Two texts can now be side by side
        if (hasRemovedElements)
        {
            foreach (var template in GetNodes(root).OfType<HtmlTemplateElement>())
            {
                template.Content.Normalize();
            }

            root.Normalize();
        }
    }

    private static bool HasInvalidTag(Element root)
        => GetNodes(root).OfType<Element>().Any(element => !IsRawHtmlTagName(element.TagName) || element.Attributes.Any(attribute => !IsRawHtmlAttributeName(attribute.Name)));

    /// <summary>Gets whether Markdown reads a name as the one of a tag (https://spec.commonmark.org/0.31.2/#tag-name).</summary>
    private static bool IsRawHtmlTagName(string name)
        => name.Length > 0 && char.IsAsciiLetter(name[0]) && !name.AsSpan().ContainsAnyExcept(RawHtmlTagNameCharacters);

    /// <summary>Gets whether Markdown reads a name as the one of an attribute (https://spec.commonmark.org/0.31.2/#attribute-name).</summary>
    private static bool IsRawHtmlAttributeName(string name)
        => name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] is '_' or ':') && !name.AsSpan().ContainsAnyExcept(RawHtmlAttributeNameCharacters);

    private static readonly SearchValues<char> RawHtmlTagNameCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-");
    private static readonly SearchValues<char> RawHtmlAttributeNameCharacters = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-_.:");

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

    private const int MaximumTableGridSize = 100_000;
    private const int MaximumDuplicatedTableContentLength = 1_000_000;

    // The empty cells that complete the short rows, and the positions that the spans add, in all the tables of a document
    private const int MaximumAddedTablePositions = 500_000;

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

    /// <summary>Gets the number of columns and of rows that a cell spans.</summary>
    /// <param name="cell">The <c>td</c> or <c>th</c> element.</param>
    /// <param name="remainingRowCount">The number of rows from the one of the cell to the last one of its group.</param>
    private static (int ColSpan, int RowSpan) GetSpans(Element cell, int remainingRowCount)
    {
        // The limits and the meaning of 0 come from the table model of HTML
        var colSpan = Math.Max(1, ParseSpan(cell.GetAttribute("colspan"), defaultValue: 1, maximum: 1000));
        var rowSpan = ParseSpan(cell.GetAttribute("rowspan"), defaultValue: 1, maximum: 65534);
        if (rowSpan == 0 || rowSpan > remainingRowCount)
            rowSpan = remainingRowCount;

        return (colSpan, rowSpan);
    }

    /// <summary>
    /// Gets the alignment of a table cell by checking, in order:
    /// 1. The CSS text-align property from the style attribute
    /// 2. The HTML align attribute
    /// </summary>
    private static string? GetCellAlignment(Element cell)
    {
        var align = GetCssTextAlign(cell.GetAttribute("style")) ?? cell.GetAttribute("align")?.ToLowerInvariant();
        return align is "left" or "center" or "right" ? align : null;
    }

    /// <summary>
    /// Gets the text-align value of an inline CSS style. An important declaration wins over the normal ones; otherwise the
    /// last valid declaration wins.
    /// </summary>
    private static string? GetCssTextAlign(string? style)
    {
        if (string.IsNullOrEmpty(style))
            return null;

        string? result = null;
        var resultIsImportant = false;
        foreach (var (property, value, isImportant) in GetCssDeclarations(style))
        {
            if (!property.Equals("text-align", StringComparison.OrdinalIgnoreCase) || (resultIsImportant && !isImportant))
                continue;

            var align = value.ToLowerInvariant();
            if (align is "left" or "center" or "right" or "start" or "end" or "justify" or "match-parent" or "inherit" or "initial" or "unset" or "revert" or "revert-layer")
            {
                result = align;
                resultIsImportant = isImportant;
            }
        }

        return result;
    }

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

    private static void AppendLinkDestinationAndTitle(StringBuilder sb, string url, string? title, bool isInTableCell)
    {
        // Without a destination, the title would be read as the destination
        if (url.Length == 0 && !string.IsNullOrEmpty(title))
            sb.Append("<>");

        AppendLinkDestination(sb, url, isInTableCell);
        if (!string.IsNullOrEmpty(title))
            AppendLinkTitle(sb, title);
    }

    /// <summary>
    /// Appends a link or image destination, escaping the characters that would otherwise
    /// end it. The spaces, <c>&lt;</c>, <c>&gt;</c> and backticks are percent-encoded, as a
    /// renderer encodes them in the URL it writes. A backslash escape would not be enough:
    /// when the link is not recognized, for instance because its text holds a blank line, the
    /// destination is read as text, where an autolink can end on the backslash and leave the
    /// <c>&lt;</c> to start raw HTML. In a table cell, a pipe would end the cell, so it is
    /// escaped. An entity reference is decoded in a destination, so the <c>&amp;</c> that
    /// could start one is escaped.
    /// </summary>
    private static void AppendLinkDestination(StringBuilder sb, string url, bool isInTableCell)
    {
        var escapeParentheses = !CanWriteParentheses(url);
        for (var i = 0; i < url.Length; i++)
        {
            var c = url[i];
            switch (c)
            {
                case '(' or ')' when escapeParentheses:
                case '|' when isInTableCell:
                case '\\':
                    sb.Append('\\');
                    sb.Append(c);
                    break;

                case '&' when IsEntityReference(url, i):
                    sb.Append("&amp;");
                    break;

                default:
                    AppendUrlCharacter(sb, c);
                    break;
            }
        }

        // The parameters of a query string, such as &b=1, are not entity references: there is no semicolon
        static bool IsEntityReference(string url, int index)
        {
            var end = index + 1;
            if (end < url.Length && url[end] is '#')
                end++;

            var start = end;
            while (end < url.Length && char.IsAsciiLetterOrDigit(url[end]))
                end++;

            return end > start && end < url.Length && url[end] is ';';
        }
    }

    /// <summary>
    /// Determines whether the parentheses in a link destination are balanced. A bare
    /// destination may contain balanced parentheses, so only unbalanced ones need escaping. The
    /// parsers may limit the nesting of the parentheses, to 32 levels at least.
    /// </summary>
    private static bool CanWriteParentheses(string url)
    {
        var depth = 0;
        foreach (var c in url)
        {
            if (c is '(')
            {
                depth++;
                if (depth > 32)
                    return false;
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
            sb.Append(CultureInfo.InvariantCulture, $"%{(int)c:X2}");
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
                case '\\' or '*' or '_' or '`' or '[' or ']' or '|' or '~':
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

                // Escape # (heading) and + (bullet list) only at start of text, and + in sequences of 2+, or next to
                // something else than the text, when it marks underlines
                case '#' or '+':
                    if (i == 0 || (c is '+' && options.UnderlineStyle is UnderlineStyle.PlusSigns && (i + 1 == text.Length || text[i + 1] is '+' || text[i - 1] is '+')))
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


    /// <summary>Replaces each run of collapsible whitespace with a space, as HTML does.</summary>
    private static string CollapseWhitespace(string text)
    {
        // Nothing to collapse when the only white spaces are single ' '
        if (!text.AsSpan().ContainsAny(CollapsibleWhiteSpaceExceptSpace) && !text.Contains("  ", StringComparison.Ordinal))
            return text;

        var sb = new StringBuilder(text.Length);
        var lastWasSpace = false;
        foreach (var c in text)
        {
            if (c is ' ' || CollapsibleWhiteSpaceExceptSpace.Contains(c))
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
    /// Escapes the starts of the extended autolinks and of the formulas of the inline content of a block (see
    /// <see cref="EscapeAutolinksAndFormulas"/>), and the constructs that would start a new block when they appear at the
    /// beginning of a line: list markers such as "1." and "4)", setext heading underlines, delimiter rows of tables,
    /// and the tags that start an HTML block. This runs per line because a line break inside a paragraph
    /// puts text at the start of a line without it being the start of the block. The content made of a single element
    /// written as raw HTML is left as an HTML block, which holds nothing else, and where a backslash is not an escape.
    /// </summary>
    private static string PostProcessLineStart(string text, bool isSingleRawHtmlElement)
    {
        if (isSingleRawHtmlElement && IsHtmlBlockStart(text.AsSpan(0, text.IndexOf('\n', StringComparison.Ordinal) is >= 0 and var end ? end : text.Length), isFirstLine: true))
        {
            return text;
        }

        text = EscapeAutolinksAndFormulas(text);
        text = PreventHtmlBlockStarts(text);
        if (!text.Contains('\n', StringComparison.Ordinal))
            return EscapeLineStart(text);

        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            lines[i] = EscapeLineStart(lines[i]);
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// Prevents the lines of a block of inline content from starting an HTML block. The tags written as raw HTML (the
    /// unknown elements passed through, the tags of <see cref="SubscriptStyle.Html"/>...) can start a line. An HTML
    /// block holds the rest of its line, and often the next lines until a blank line, as raw HTML: the code spans, the
    /// link titles and the other Markdown written there would be read as HTML. Such a line starts with a space written
    /// as a character reference instead: the line is then text, the tag is inline HTML, and the space renders as the
    /// whitespace that starts the paragraph or that follows the line break. The line that follows a blank line starts
    /// another paragraph.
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
            lines[i] = PreventHtmlBlockStart(lines[i], isFirstLine: i == 0 || string.IsNullOrWhiteSpace(lines[i - 1]));
        }

        return string.Join('\n', lines);
    }

    /// <summary>
    /// Writes a line so that it does not start an HTML block, by the start conditions of CommonMark. A tag alone on its
    /// line (start condition 7) cannot interrupt a paragraph, so it starts an HTML block only on the first line of a
    /// paragraph. No other line can start a block after a line that holds an HTML block, because none is left.
    /// </summary>
    private static string PreventHtmlBlockStart(string line, bool isFirstLine)
        => IsHtmlBlockStart(line, isFirstLine) ? "&#32;" + line : line;

    private static bool IsHtmlBlockStart(ReadOnlySpan<char> line, bool isFirstLine)
    {
        line = line.TrimStart(" \t");
        if (line.Length < 2 || line[0] is not '<')
            return false;

        return line[1] is '!' or '?' || HtmlBlockStartCondition1Or6Regex().IsMatch(line) || (isFirstLine && HtmlBlockStartCondition7Regex().IsMatch(line));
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

    /// <summary>
    /// Escapes the character that would start a block at the start of a line, after its indentation. The text of a line is already
    /// escaped, but not for the constructs that depend on the whole line, nor in the elements written as raw HTML.
    /// </summary>
    private static string EscapeLineStart(string line)
    {
        var start = line.AsSpan().IndexOfAnyExcept(' ', '\t');
        if (start < 0)
            return line;

        var text = line.AsSpan(start);
        switch (text[0])
        {
            // Ordered list marker: a run of digits followed by '.' or ')'
            case >= '0' and <= '9':
                var i = 1;
                while (i < text.Length && char.IsAsciiDigit(text[i]))
                    i++;

                return i < text.Length && text[i] is '.' or ')' ? line.Insert(start + i, "\\") : line;

            // Delimiter row of a table. Markdig reads the hyphens and the colons that are escaped: the pipes are escaped too.
            case '-' or ':' or '|' when text.Contains('|') && text.Contains('-') && !text.ContainsAnyExcept("-:| \t"):
                return (text[0] is '|' ? line : line.Insert(start, "\\")).Replace("|", "\\|", StringComparison.Ordinal);

            // Setext heading underline
            case '=' when !text.ContainsAnyExcept("= \t"):

            // Bullet list marker, definition, delimiter row of a table without pipes, setext heading underline and thematic break
            case '-' or '+' or '*' or ':' or '~' when text.Length == 1 || text[1] is ' ' or '\t':
            case '-' or ':' when !text.ContainsAnyExcept("-: \t"):

            // Border of a grid table
            case '+' when !text.ContainsAnyExcept("-=:+ \t"):

            // Custom container, and fence of a code block
            case ':' when text.StartsWith(":::", StringComparison.Ordinal):
            case '~' when text.StartsWith("~~~", StringComparison.Ordinal):
                return line.Insert(start, "\\");

            // Heading
            case '#':
                var level = text.IndexOfAnyExcept('#');
                return level < 0 || text[level] is ' ' or '\t' ? line.Insert(start, "\\") : line;

            default:
                return line;
        }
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

    /// <summary>Whether an element that is not converted is displayed as a block, on lines of its own.</summary>
    private static bool IsUnknownBlockElement(Element element)
    {
        return element.LocalName is "address" or "center" or "dialog" or "dir" or "fieldset" or "form" or "hgroup" or "legend" or "menu" or "search";
    }

    private const string StrippedElementsSelector = "script, style, noscript";

    private static bool IsStrippedElement(Node node)
    {
        return node is Element el && el.LocalName is "script" or "style" or "noscript";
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

    // =========================================================================
    // White space
    // =========================================================================

    /// <summary>Resolves the white-space properties of the texts, which their style attributes declare.</summary>
    private sealed class WhiteSpaceResolver(HtmlToMarkdownOptions options, Node root)
    {
        private readonly Dictionary<Element, WhiteSpaceMode> _whiteSpace = [];
        private Dictionary<Text, int>? _startColumns;

        public WhiteSpaceMode GetMode(Text text) => options.UseCssWhiteSpace ? GetWhiteSpace(text.ParentElement) : WhiteSpaceMode.Collapse;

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
            PushChildren(stack, root);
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
            var whiteSpace = GetMode(text);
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

        /// <summary>
        /// Gets the white-space mode that applies to the content of an element: the one its style declares, else the one
        /// of its parent, as the property is inherited. Each element is resolved once.
        /// </summary>
        private WhiteSpaceMode GetWhiteSpace(Element? element)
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
