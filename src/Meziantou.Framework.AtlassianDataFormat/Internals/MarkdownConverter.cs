using System.Globalization;
using System.Text;

namespace Meziantou.Framework.AtlassianDataFormat;

internal sealed class MarkdownConverter(AdfToMarkdownOptions options)
{
    // Greater than zero while converting blocks written on one line: see ConvertBlocksOnOneLine
    private int _oneLineDepth;

    public string Convert(AdfDocument document) => ConvertBlocks(document.Content).Trim('\n');

    // =========================================================================
    // Blocks
    // =========================================================================

    private string ConvertBlocks(IReadOnlyList<AdfNode> nodes)
    {
        var blocks = new List<string>(nodes.Count);
        foreach (var node in nodes)
        {
            blocks.Add(ConvertBlock(node));
        }

        return MarkdownHelper.JoinBlocks(blocks);
    }

    private string ConvertBlock(AdfNode node)
    {
        return node switch
        {
            AdfParagraph paragraph => ConvertTextBlock(paragraph.Content),
            AdfHeading heading => ConvertHeading(heading),
            AdfBlockquote blockquote => Quote(ConvertBlocks(blockquote.Content)),
            AdfCodeBlock codeBlock => ConvertCodeBlock(codeBlock),
            AdfRule => options.ThematicBreak,
            AdfBulletList bulletList => ConvertBulletList(bulletList),
            AdfOrderedList orderedList => ConvertOrderedList(orderedList),
            AdfListItem listItem => ConvertBlocks(listItem.Content),
            AdfPanel panel => ConvertPanel(panel),
            AdfTable table => ConvertTable(table),
            AdfExpand expand => ConvertExpand(expand.Title, expand.Content),
            AdfNestedExpand expand => ConvertExpand(expand.Title, expand.Content),
            AdfTaskList taskList => ConvertTaskList(taskList),
            AdfDecisionList decisionList => ConvertDecisionList(decisionList),
            AdfMediaGroup mediaGroup => MarkdownHelper.JoinBlocks(mediaGroup.Content.Select(ConvertBlock)),
            AdfMediaSingle mediaSingle => ConvertMediaSingle(mediaSingle),
            AdfMedia media => TextBlock(ConvertMedia(media, media.Marks)),
            AdfCaption caption => ConvertTextBlock(caption.Content),
            AdfLayoutSection layout => ConvertBlocks(layout.Content),
            AdfLayoutColumn column => ConvertBlocks(column.Content),
            AdfBlockCard card => TextBlock(ConvertCard(card.Url, card.Data)),
            AdfEmbedCard card => TextBlock(ConvertCard(card.Url, data: null)),
            AdfExtension extension => extension.Text is { Length: > 0 } text ? TextBlock(MarkdownHelper.Escape(text)) : "",
            AdfBodiedExtension extension => ConvertBlocks(extension.Content),
            AdfUnknownNode unknown => ConvertUnknown(unknown),

            // Nodes that belong in a table or a list, met somewhere else: their content is kept. They are not inline
            // nodes either, and converting them as such would convert them as blocks again, without end.
            AdfTableRow or AdfTableCell or AdfTableHeader => ConvertBlocks(node.Content),
            AdfTaskItem or AdfDecisionItem => ConvertItemContent(node.Content),
            _ => ConvertTextBlock([node]),
        };
    }

    /// <summary>Converts the inline nodes of a block, such as a paragraph, so that its lines do not start another block.</summary>
    private string ConvertTextBlock(IReadOnlyList<AdfNode> nodes) => MarkdownHelper.EscapeLineStarts(ConvertInlines(nodes));

    /// <summary>Writes inline Markdown that is not converted by <see cref="ConvertInlines"/> as a block.</summary>
    private static string TextBlock(string markdown) => MarkdownHelper.EscapeLineStarts(MarkdownHelper.EscapeExtendedAutolinks(markdown));

    private string ConvertHeading(AdfHeading heading)
    {
        var text = ConvertInlines(heading.Content);
        var level = Math.Clamp(heading.Level, 1, 6);

        // Setext headings can only represent the first two levels.
        if (options.HeadingStyle is AdfHeadingStyle.Setext && level <= 2 && text.Length > 0 && !text.Contains('\n', StringComparison.Ordinal))
        {
            text = MarkdownHelper.EscapeLineStarts(text);
            var underline = new string(level is 1 ? '=' : '-', Math.Max(3, text.Length));
            return text + "\n" + underline;
        }

        return MarkdownHelper.AtxHeading(level, text);
    }

    private string ConvertCodeBlock(AdfCodeBlock codeBlock)
    {
        var sb = new StringBuilder();
        foreach (var child in codeBlock.Content)
        {
            if (child is AdfText text)
            {
                sb.Append(text.Text);
            }
        }

        // Markdown reads a CR as a line ending: the prefixes of the container blocks must be written on its line too
        var code = sb.Replace("\r\n", "\n").Replace('\r', '\n').ToString();

        // The closing fence goes on its own line, so a trailing newline in the content would emit a
        // blank line before it.
        if (code.Length > 0 && code[^1] is '\n')
        {
            code = code[..^1];
        }

        // On one line, the fences and the indentation would be lost, and the code read as Markdown or raw HTML
        if (_oneLineDepth > 0)
            return CodeSpanLines(code);

        if (options.CodeBlockStyle is AdfCodeBlockStyle.Indented)
            return MarkdownHelper.PrefixLines(code, "    ", "    ", "");

        var fence = MarkdownHelper.CreateFence(code, options.CodeBlockFenceCharacter, minimumLength: 3);
        return fence + MarkdownHelper.InfoString(codeBlock.Language) + "\n" + code + "\n" + fence;

        // A code span per line: the line endings become <br> when the result is written on one line. The empty lines are
        // removed, as in a flattened block.
        static string CodeSpanLines(string lines)
        {
            var result = new StringBuilder();
            foreach (var line in lines.Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                if (result.Length > 0)
                {
                    result.Append('\n');
                }

                result.Append(MarkdownHelper.CodeSpan(line));
            }

            return result.ToString();
        }
    }

    /// <summary>
    /// Converts blocks written on one line, such as the content of a pipe table cell or a block met among inline nodes:
    /// their lines are joined with <c>&lt;br&gt;</c>, and a code block is written as code spans.
    /// </summary>
    private string ConvertBlocksOnOneLine(IReadOnlyList<AdfNode> nodes)
    {
        _oneLineDepth++;
        try
        {
            return MarkdownHelper.Flatten(ConvertBlocks(nodes));
        }
        finally
        {
            _oneLineDepth--;
        }
    }

    private string ConvertBulletList(AdfBulletList list)
    {
        var marker = options.UnorderedListMarker + " ";
        var indent = new string(' ', marker.Length);
        var items = new List<string>();
        foreach (var item in list.Content)
        {
            var content = ConvertBlock(item);
            if (content.Length == 0)
            {
                content = "";
            }

            items.Add(MarkdownHelper.PrefixLines(content, marker, indent, ""));
        }

        return string.Join('\n', items);
    }

    private string ConvertOrderedList(AdfOrderedList list)
    {
        var number = list.Order ?? 1;
        var items = new List<string>();
        foreach (var item in list.Content)
        {
            var marker = number.ToString(CultureInfo.InvariantCulture) + ". ";
            var indent = new string(' ', marker.Length);
            items.Add(MarkdownHelper.PrefixLines(ConvertBlock(item), marker, indent, ""));
            number++;
        }

        return string.Join('\n', items);
    }

    private string ConvertPanel(AdfPanel panel)
    {
        var content = ConvertBlocks(panel.Content);
        switch (options.PanelStyle)
        {
            case AdfPanelStyle.PlainText:
                return Quote(content);

            case AdfPanelStyle.Html:
                return $"<div data-panel-type=\"{GetPanelTypeName(panel.PanelType)}\">\n\n{content}\n\n</div>";

            case AdfPanelStyle.GitHubAlert when GetGitHubAlert(panel.PanelType) is { } alert:
                // The content must follow the marker directly: a blank quote line in between stops
                // GitHub from rendering the alert.
                return Quote($"[!{alert}]\n{content}");

            default:
                var marker = GetPanelEmoji(panel.PanelType);
                if (marker is null)
                    return Quote(content);

                // Merging the marker into the first line only works when that line is a paragraph;
                // prefixing a list item or a heading with it would change how it parses.
                return panel.Content is [AdfParagraph, ..]
                    ? Quote(marker + " " + content)
                    : Quote(marker + "\n\n" + content);
        }
    }

    private string ConvertExpand(string? title, IReadOnlyList<AdfNode> children)
    {
        var content = ConvertBlocks(children);

        // The title is one line: a line ending would let the rest of the title start a block
        var escapedTitle = title is { Length: > 0 } ? MarkdownHelper.EscapeExtendedAutolinks(MarkdownHelper.Escape(MarkdownHelper.ReplaceLineEndingsWithSpaces(title))) : null;

        switch (options.ExpandStyle)
        {
            case AdfExpandStyle.HtmlDetails:
                // The summary is in an HTML block, where Markdown escapes do not apply
                var summary = title is { Length: > 0 } ? $"<summary>{MarkdownHelper.HtmlText(title)}</summary>" : "<summary></summary>";

                // The blank line after <summary> is required for the body to be parsed as Markdown.
                return $"<details>\n{summary}\n\n{content}\n\n</details>";

            case AdfExpandStyle.Heading:
                return escapedTitle is null ? content : MarkdownHelper.JoinBlocks([MarkdownHelper.AtxHeading(3, escapedTitle), content]);

            default:
                var body = escapedTitle is null
                    ? content
                    : MarkdownHelper.JoinBlocks([Bold(escapedTitle), content]);
                return Quote(body);
        }
    }

    private string ConvertTaskList(AdfTaskList list)
    {
        var lines = new List<string>();
        foreach (var child in list.Content)
        {
            switch (child)
            {
                case AdfTaskItem item:
                    var marker = options.TaskListStyle is AdfTaskListStyle.Checkbox
                        ? (item.State is AdfTaskState.Done ? "- [x] " : "- [ ] ")
                        : "- ";
                    lines.Add(MarkdownHelper.PrefixLines(ConvertItemContent(item.Content), marker, new string(' ', marker.Length), ""));
                    break;

                case AdfTaskList nested:
                    lines.Add(MarkdownHelper.PrefixLines(ConvertTaskList(nested), "  ", "  ", ""));
                    break;

                default:
                    lines.Add(ConvertBlock(child));
                    break;
            }
        }

        return string.Join('\n', lines.Where(l => l.Length > 0));
    }

    private string ConvertDecisionList(AdfDecisionList list)
    {
        var items = new List<string>();
        foreach (var child in list.Content)
        {
            var content = child is AdfDecisionItem item ? ConvertItemContent(item.Content) : ConvertBlock(child);
            if (content.Length == 0)
                continue;

            items.Add(options.DecisionListStyle is AdfDecisionListStyle.BulletList
                ? MarkdownHelper.PrefixLines(content, "- ", "  ", "")
                : content);
        }

        return options.DecisionListStyle is AdfDecisionListStyle.BulletList
            ? string.Join('\n', items)
            : MarkdownHelper.JoinBlocks(items);
    }

    /// <summary>
    /// Converts the content of a task or decision item. The schema says it holds inline nodes, but
    /// documents returned by the APIs wrap it in paragraphs.
    /// </summary>
    private string ConvertItemContent(IReadOnlyList<AdfNode> content)
    {
        foreach (var child in content)
        {
            if (!IsInline(child))
                return ConvertBlocks(content);
        }

        return ConvertTextBlock(content);
    }

    private static bool IsInline(AdfNode node) => node.Kind is AdfNodeKind.Text or AdfNodeKind.HardBreak
        or AdfNodeKind.Emoji or AdfNodeKind.Mention or AdfNodeKind.Date or AdfNodeKind.Status
        or AdfNodeKind.InlineCard or AdfNodeKind.InlineExtension or AdfNodeKind.Placeholder
        or AdfNodeKind.MediaInline;

    private string ConvertMediaSingle(AdfMediaSingle mediaSingle)
    {
        var blocks = new List<string>();
        foreach (var child in mediaSingle.Content)
        {
            switch (child)
            {
                case AdfMedia media:
                    // A link on the mediaSingle applies to the media it wraps.
                    var marks = media.Marks.Count > 0 ? media.Marks : mediaSingle.Marks;
                    blocks.Add(TextBlock(ConvertMedia(media, marks)));
                    break;

                case AdfCaption caption:
                    var text = ConvertInlines(caption.Content);
                    if (text.Length > 0)
                    {
                        blocks.Add(MarkdownHelper.EscapeLineStarts(Italic(text)));
                    }

                    break;

                default:
                    blocks.Add(ConvertBlock(child));
                    break;
            }
        }

        return MarkdownHelper.JoinBlocks(blocks);
    }

    private string ConvertMedia(AdfMedia media, IReadOnlyList<AdfMark> marks)
    {
        if (options.MediaRendering is AdfMediaRendering.Skip)
            return "";

        var url = options.MediaUrlResolver?.Invoke(media) ?? media.Url;
        var alt = MarkdownHelper.Escape(media.Alt ?? "");

        string result;
        if (options.MediaRendering is AdfMediaRendering.AltText || url is null or { Length: 0 })
        {
            result = alt;
        }
        else if (options.MediaRendering is AdfMediaRendering.Link || media.Type is AdfMediaType.Link)
        {
            result = MarkdownHelper.Link(alt.Length > 0 ? alt : MarkdownHelper.Escape(url), url, title: null);
        }
        else
        {
            result = "!" + MarkdownHelper.Link(alt, url, title: null);
        }

        if (result.Length > 0 && FindLink(marks) is { } link)
        {
            result = MarkdownHelper.Link(result, link.Href, link.Title);
        }

        return result;
    }

    private static string ConvertCard(string? url, System.Text.Json.JsonElement? data)
    {
        var name = TryGetString(data, "name");
        url ??= TryGetString(data, "url");

        if (url is null or { Length: 0 })
            return name is null ? "" : MarkdownHelper.Escape(name);

        if (name is { Length: > 0 })
            return MarkdownHelper.Link(MarkdownHelper.Escape(name), url, title: null);

        // A URL that is not an absolute URI between angle brackets would be read as raw HTML, such as <img src=x onerror=...>
        return MarkdownHelper.IsAutolink(url)
            ? "<" + url + ">"
            : MarkdownHelper.Link(MarkdownHelper.Escape(url), url, title: null);
    }

    private string ConvertUnknown(AdfUnknownNode node)
    {
        return options.UnknownNodeHandling switch
        {
            AdfUnknownNodeHandling.KeepContent => ConvertBlocks(node.Content),
            AdfUnknownNodeHandling.Throw => throw new AdfException($"The node type '{node.TypeName}' is not supported"),
            _ => "",
        };
    }

    // =========================================================================
    // Tables
    // =========================================================================

    private string ConvertTable(AdfTable table)
    {
        var rows = table.Content.OfType<AdfTableRow>().ToList();
        if (rows.Count == 0)
            return "";

        var style = options.TableStyle;
        if (style is AdfTableStyle.Auto)
        {
            style = CanUsePipeTable(rows) ? AdfTableStyle.PipeTable : AdfTableStyle.Html;
        }

        return style is AdfTableStyle.Html ? ConvertHtmlTable(rows) : ConvertPipeTable(rows);
    }

    private static bool CanUsePipeTable(List<AdfTableRow> rows)
    {
        foreach (var row in rows)
        {
            foreach (var cell in row.Content)
            {
                if (GetSpan(cell, "col") > 1 || GetSpan(cell, "row") > 1)
                    return false;

                // More than one block, or anything that is not a plain paragraph, cannot be
                // represented in a pipe table cell without flattening it.
                if (GetCellContent(cell) is not ([] or [AdfParagraph]))
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Returns the blocks of a cell. Another node met in a row, such as a paragraph, is the content of its cell: its own
    /// content would be converted as blocks, each text node as a paragraph.
    /// </summary>
    private static IReadOnlyList<AdfNode> GetCellContent(AdfNode cell) => cell is AdfTableCell or AdfTableHeader ? cell.Content : [cell];

    private static int GetSpan(AdfNode cell, string kind) => cell switch
    {
        AdfTableCell c => (kind is "col" ? c.ColSpan : c.RowSpan) ?? 1,
        AdfTableHeader h => (kind is "col" ? h.ColSpan : h.RowSpan) ?? 1,
        _ => 1,
    };

    private string ConvertPipeTable(List<AdfTableRow> rows)
    {
        var cells = rows.Select(r => r.Content.Select(c => MarkdownHelper.EscapeTableCellPipes(ConvertBlocksOnOneLine(GetCellContent(c)))).ToList()).ToList();
        var columnCount = cells.Max(r => r.Count);

        var sb = new StringBuilder();

        // GitHub pipe tables require a header row. When the document does not mark the first row as
        // a header, an empty one is emitted so no data is lost.
        var hasHeader = rows[0].Content.Count > 0 && rows[0].Content.All(c => c is AdfTableHeader);
        var firstBodyRow = 0;
        if (hasHeader)
        {
            AppendRow(sb, cells[0], columnCount);
            firstBodyRow = 1;
        }
        else
        {
            AppendRow(sb, [], columnCount);
        }

        sb.Append('\n');
        sb.Append('|');
        for (var i = 0; i < columnCount; i++)
        {
            sb.Append(" --- |");
        }

        for (var i = firstBodyRow; i < cells.Count; i++)
        {
            sb.Append('\n');
            AppendRow(sb, cells[i], columnCount);
        }

        return sb.ToString();

        static void AppendRow(StringBuilder sb, List<string> row, int columnCount)
        {
            sb.Append('|');
            for (var i = 0; i < columnCount; i++)
            {
                sb.Append(' ');
                sb.Append(i < row.Count ? row[i] : "");
                sb.Append(" |");
            }
        }
    }

    private string ConvertHtmlTable(List<AdfTableRow> rows)
    {
        var sb = new StringBuilder();
        sb.Append("<table>");
        foreach (var row in rows)
        {
            sb.Append("\n<tr>");
            foreach (var cell in row.Content)
            {
                var tag = cell is AdfTableHeader ? "th" : "td";
                sb.Append("\n<").Append(tag);

                var colspan = GetSpan(cell, "col");
                if (colspan > 1)
                {
                    sb.Append(" colspan=\"").Append(colspan.ToString(CultureInfo.InvariantCulture)).Append('"');
                }

                var rowspan = GetSpan(cell, "row");
                if (rowspan > 1)
                {
                    sb.Append(" rowspan=\"").Append(rowspan.ToString(CultureInfo.InvariantCulture)).Append('"');
                }

                sb.Append(">\n\n").Append(ConvertBlocks(GetCellContent(cell))).Append("\n\n</").Append(tag).Append('>');
            }

            sb.Append("\n</tr>");
        }

        sb.Append("\n</table>");
        return sb.ToString();
    }

    // =========================================================================
    // Inlines
    // =========================================================================

    /// <summary>
    /// Converts inline nodes. The lines it returns are not escaped as the start of a block: see
    /// <see cref="ConvertTextBlock"/>.
    /// </summary>
    private string ConvertInlines(IReadOnlyList<AdfNode> nodes)
    {
        // Consecutive nodes carrying the same marks are merged so a single run of bold text does not
        // become several adjacent emphasis spans.
        // A hard break at the very end of a block has nothing to break to.
        var count = nodes.Count;
        while (count > 0 && nodes[count - 1] is AdfHardBreak)
        {
            count--;
        }

        // The Markdown of the current run, written with its marks once the run ends. Most runs hold a single node, so the
        // values are kept as strings until a second one is appended.
        IReadOnlyList<AdfMark>? runMarks = null;
        var run = new StringAccumulator();
        var result = new StringAccumulator();

        // The text of consecutive text nodes is escaped at once: a construct can be split over two nodes, such as an
        // entity reference ("&amp" and ";") or a strikethrough ("~" and "~").
        var text = new StringAccumulator();
        for (var i = 0; i < count; i++)
        {
            var node = nodes[i];
            var content = node is AdfText textNode ? textNode.Text : ConvertInlineContent(node);
            if (content.Length == 0)
                continue;

            if (runMarks is null || !MarksEqual(runMarks, node.Marks))
            {
                FlushRun();
                runMarks = node.Marks;
            }

            if (node is AdfText)
            {
                text.Append(content);
            }
            else
            {
                FlushText();
                AppendSeparated(ref run, content);
            }
        }

        FlushRun();

        // Trailing whitespace is meaningless at the end of a block, and two trailing spaces would
        // be read as a hard break. The extended autolinks are escaped once the nodes are joined: their start can be split
        // over several nodes.
        return MarkdownHelper.EscapeExtendedAutolinks(result.ToStringTrimEnd());

        void FlushText()
        {
            if (text.IsEmpty)
                return;

            // Text carrying a code mark is emitted verbatim: escaping does not apply inside a code span.
            var value = text.ToStringAndClear();
            run.Append(HasCodeMark(runMarks) ? value : MarkdownHelper.Escape(value));
        }

        void FlushRun()
        {
            if (runMarks is null)
                return;

            FlushText();
            AppendSeparated(ref result, ApplyMarks(run.ToStringAndClear(), runMarks));
        }

        // Two code spans written one after the other, such as two statuses, would join their backticks into a longer run,
        // which ends neither of them: the first one would end at a backtick in the second one, whose content would be read
        // as Markdown or raw HTML. A space keeps them apart. Only a code span starts with a backtick that is not escaped.
        // An escaped backtick ("\`") is not a code span: the parser reads a code span that follows it as such, and a space
        // would be read as text. A code span never ends with "\`" (see MarkdownHelper.CodeSpan).
        static void AppendSeparated(ref StringAccumulator target, string value)
        {
            if (value is ['`', ..] && target.EndsWith('`') && !target.EndsWith("\\`"))
            {
                target.Append(" ");
            }

            target.Append(value);
        }
    }

    private string ConvertInlineContent(AdfNode node)
    {
        return node switch
        {
            AdfHardBreak => options.LineBreakStyle is AdfLineBreakStyle.Backslash ? "\\\n" : "  \n",
            AdfEmoji emoji => ConvertEmoji(emoji),
            AdfMention mention => ConvertMention(mention),
            AdfDate date => ConvertDate(date),
            AdfStatus status => ConvertStatus(status),
            AdfInlineCard card => ConvertCard(card.Url, card.Data),
            AdfInlineExtension extension => extension.Text is { Length: > 0 } text ? MarkdownHelper.Escape(text) : "",
            AdfPlaceholder => "",
            AdfMediaInline media => ConvertMediaInline(media),
            AdfUnknownNode unknown => options.UnknownNodeHandling switch
            {
                AdfUnknownNodeHandling.KeepContent => ConvertInlines(unknown.Content),
                AdfUnknownNodeHandling.Throw => throw new AdfException($"The node type '{unknown.TypeName}' is not supported"),
                _ => "",
            },
            _ => ConvertBlocksOnOneLine([node]),
        };
    }

    private string ConvertEmoji(AdfEmoji emoji)
    {
        var literal = emoji.Text is { Length: > 0 } text ? text : emoji.Fallback;
        var value = options.EmojiRendering is AdfEmojiRendering.ShortName
            ? (emoji.ShortName is { Length: > 0 } ? emoji.ShortName : literal ?? "")
            : (literal is { Length: > 0 } ? literal : emoji.ShortName);

        return MarkdownHelper.Escape(value);
    }

    private string ConvertMention(AdfMention mention)
    {
        var name = options.MentionResolver?.Invoke(mention) ?? mention.Text ?? mention.Id;

        // The text stored in the document usually already carries the '@' prefix.
        name = name.TrimStart('@');

        return options.MentionFormat
            .Replace("{text}", MarkdownHelper.Escape(name), StringComparison.Ordinal)
            .Replace("{id}", MarkdownHelper.Escape(mention.Id), StringComparison.Ordinal);
    }

    private string ConvertDate(AdfDate date)
    {
        var value = date.GetDateTimeOffset();
        return value is null
            ? MarkdownHelper.Escape(date.Timestamp)
            : value.Value.ToString(options.DateFormat, CultureInfo.InvariantCulture);
    }

    private string ConvertStatus(AdfStatus status)
    {
        // The default format puts the text in a code span, where escaping would show the backslashes: its fence is longer
        // than the runs of backticks of the text, which would otherwise end it and let the rest be read as raw HTML.
        if (string.Equals(options.StatusFormat, AdfToMarkdownOptions.DefaultStatusFormat, StringComparison.Ordinal))
            return MarkdownHelper.CodeSpan(status.Text);

        // In another format, the values are text. A status is one line, as in a code span: the escaping of the line
        // starts would add a backslash after its line endings.
        return options.StatusFormat
            .Replace("{text}", MarkdownHelper.Escape(MarkdownHelper.ReplaceLineEndingsWithSpaces(status.Text)), StringComparison.Ordinal)
            .Replace("{color}", MarkdownHelper.Escape(MarkdownHelper.ReplaceLineEndingsWithSpaces(status.Color ?? "")), StringComparison.Ordinal);
    }

    private string ConvertMediaInline(AdfMediaInline media)
    {
        var equivalent = new AdfMedia
        {
            Type = media.Type,
            Id = media.Id,
            Collection = media.Collection,
            Alt = media.Alt,
            Width = media.Width,
            Height = media.Height,
            OccurrenceKey = media.OccurrenceKey,
            LocalId = media.LocalId,
        };

        return ConvertMedia(equivalent, marks: []);
    }

    // =========================================================================
    // Marks
    // =========================================================================

    private string ApplyMarks(string text, IReadOnlyList<AdfMark> marks)
    {
        if (marks.Count == 0)
            return text;

        if (marks.Count == 1)
            return ApplyMark(text, marks[0]);

        // ADF stores marks as an unordered set; Markdown needs nested delimiters, so they are
        // applied in the order the schema ranks them, the first one ending up outermost.
        var ordered = marks.OrderBy(GetMarkRank).ToList();
        for (var i = ordered.Count - 1; i >= 0; i--)
        {
            text = ApplyMark(text, ordered[i]);
        }

        return text;
    }

    private string ApplyMark(string text, AdfMark mark)
    {
        return mark switch
        {
            AdfCodeMark => MarkdownHelper.CodeSpan(text),
            AdfStrongMark => Bold(text),
            AdfEmphasisMark => Italic(text),
            AdfStrikeMark => MarkdownHelper.Delimit(text, "~~"),
            AdfSubSupMark subsup => subsup.Type is AdfSubSupType.Subscript
                ? MarkdownHelper.Delimit(text, "<sub>", "</sub>")
                : MarkdownHelper.Delimit(text, "<sup>", "</sup>"),
            AdfLinkMark link => MarkdownHelper.Link(text, link.Href, link.Title),

            // Underline, colors, annotations, borders, alignment, indentation and breakout have no
            // Markdown equivalent and are dropped.
            _ => text,
        };
    }

    private static int GetMarkRank(AdfMark mark) => mark.Kind switch
    {
        AdfMarkKind.Link => 0,
        AdfMarkKind.Emphasis => 1,
        AdfMarkKind.Strong => 2,
        AdfMarkKind.Strike => 3,
        AdfMarkKind.SubSup => 4,
        AdfMarkKind.Underline => 5,
        AdfMarkKind.TextColor => 6,
        AdfMarkKind.Annotation => 7,
        AdfMarkKind.BackgroundColor => 8,
        AdfMarkKind.Code => 9,
        _ => 10,
    };

    private static bool HasCodeMark(IReadOnlyList<AdfMark> marks)
    {
        foreach (var mark in marks)
        {
            if (mark is AdfCodeMark)
                return true;
        }

        return false;
    }

    private static AdfLinkMark? FindLink(IReadOnlyList<AdfMark> marks)
    {
        foreach (var mark in marks)
        {
            if (mark is AdfLinkMark link)
                return link;
        }

        return null;
    }

    /// <summary>
    /// Returns whether two nodes are written with the same Markdown marks. The marks that <see cref="ApplyMark"/> drops do
    /// not count: the text of nodes that differ only by them is written side by side anyway.
    /// </summary>
    private static bool MarksEqual(IReadOnlyList<AdfMark> left, IReadOnlyList<AdfMark> right)
    {
        if (left.Count == 0 && right.Count == 0)
            return true;

        // Most nodes have at most one mark
        if (left.Count <= 1 && right.Count <= 1)
            return string.Equals(GetWrittenMarkKey(left), GetWrittenMarkKey(right), StringComparison.Ordinal);

        var leftKeys = left.Where(IsWritten).Select(GetMarkKey).Order(StringComparer.Ordinal);
        var rightKeys = right.Where(IsWritten).Select(GetMarkKey).Order(StringComparer.Ordinal);
        return leftKeys.SequenceEqual(rightKeys, StringComparer.Ordinal);

        static bool IsWritten(AdfMark mark) => mark is AdfCodeMark or AdfStrongMark or AdfEmphasisMark or AdfStrikeMark or AdfSubSupMark or AdfLinkMark;

        static string? GetWrittenMarkKey(IReadOnlyList<AdfMark> marks) => marks is [var mark] && IsWritten(mark) ? GetMarkKey(mark) : null;
    }

    private static string GetMarkKey(AdfMark mark) => mark switch
    {
        AdfLinkMark link => $"link|{link.Href}|{link.Title}",
        AdfSubSupMark subsup => $"subsup|{subsup.Type}",
        _ => mark.Kind.ToString(),
    };

    // =========================================================================
    // Helpers
    // =========================================================================

    private string Bold(string text) => MarkdownHelper.Delimit(text, options.EmphasisMarker is AdfEmphasisMarker.Underscore ? "__" : "**");

    private string Italic(string text) => MarkdownHelper.Delimit(text, options.EmphasisMarker is AdfEmphasisMarker.Underscore ? "_" : "*");

    private static string Quote(string content)
        => content.Length == 0 ? "" : MarkdownHelper.PrefixLines(content, "> ", "> ", ">");

    private static string? TryGetString(System.Text.Json.JsonElement? element, string name)
    {
        if (element is { } value && value.ValueKind is System.Text.Json.JsonValueKind.Object
            && value.TryGetProperty(name, out var property)
            && property.ValueKind is System.Text.Json.JsonValueKind.String)
        {
            return property.GetString();
        }

        return null;
    }

    private static string GetPanelTypeName(AdfPanelType type) => type switch
    {
        AdfPanelType.Info => "info",
        AdfPanelType.Note => "note",
        AdfPanelType.Tip => "tip",
        AdfPanelType.Warning => "warning",
        AdfPanelType.Error => "error",
        AdfPanelType.Success => "success",
        AdfPanelType.Custom => "custom",
        _ => "info",
    };

    private static string? GetPanelEmoji(AdfPanelType type) => type switch
    {
        AdfPanelType.Info => "ℹ️",
        AdfPanelType.Note => "📝",
        AdfPanelType.Tip => "💡",
        AdfPanelType.Warning => "⚠️",
        AdfPanelType.Error => "❌",
        AdfPanelType.Success => "✅",
        _ => null,
    };

    private static string? GetGitHubAlert(AdfPanelType type) => type switch
    {
        AdfPanelType.Info or AdfPanelType.Note => "NOTE",
        AdfPanelType.Tip or AdfPanelType.Success => "TIP",
        AdfPanelType.Warning => "WARNING",
        AdfPanelType.Error => "CAUTION",
        _ => null,
    };
}
