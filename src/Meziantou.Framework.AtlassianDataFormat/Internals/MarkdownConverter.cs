using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework.AtlassianDataFormat;

internal sealed class MarkdownConverter(AdfToMarkdownOptions options)
{
    // Greater than zero while converting blocks written on one line: see ConvertBlocksOnOneLine
    private int _oneLineDepth;

    // Greater than zero while converting the cells of a pipe table
    private int _tableCellDepth;

    // Greater than zero while converting the content of a link: there are no links in links
    private int _linkDepth;

    private bool IsInTableCell => _tableCellDepth > 0;

    private bool IsInLink => _linkDepth > 0;

    public string Convert(AdfDocument document) => ConvertBlocks(document.Content).Markdown.Trim('\n');

    // =========================================================================
    // Blocks
    // =========================================================================

    /// <param name="nodes">The nodes to convert.</param>
    /// <param name="previous">The end of the block written just before the nodes, when nothing separates them.</param>
    private Block ConvertBlocks(IReadOnlyList<AdfNode> nodes, BlockEdge previous = default)
    {
        var blocks = new List<string>(nodes.Count);
        var first = default(BlockEdge);
        var last = previous;
        foreach (var node in nodes)
        {
            var block = ConvertBlock(node, last);
            if (block.Markdown.Length == 0)
                continue;

            if (blocks.Count == 0)
            {
                first = block.First;
            }

            last = block.Last;
            blocks.Add(block.Markdown);
        }

        return blocks.Count switch
        {
            0 => default,
            1 => new Block(blocks[0], first, last),
            _ => new Block(MarkdownHelper.JoinBlocks(blocks), first, last),
        };
    }

    private Block ConvertBlock(AdfNode node, BlockEdge previous)
    {
        return node switch
        {
            AdfParagraph paragraph => new Block(ConvertTextBlock(paragraph.Content), new BlockEdge(BlockKind.Paragraph)),
            AdfHeading heading => ConvertHeading(heading),
            AdfBlockquote blockquote => Quote(ConvertBlocks(blockquote.Content).Markdown),
            AdfCodeBlock codeBlock => ConvertCodeBlock(codeBlock, previous),
            AdfRule => options.ThematicBreak,
            AdfBulletList bulletList => ConvertBulletList(bulletList, previous),
            AdfOrderedList orderedList => ConvertOrderedList(orderedList, previous),
            AdfPanel panel => ConvertPanel(panel),
            AdfTable table => ConvertTable(table),
            AdfExpand expand => ConvertExpand(expand.Title, expand.Content, previous),
            AdfNestedExpand expand => ConvertExpand(expand.Title, expand.Content, previous),
            AdfTaskList taskList => ConvertTaskList(taskList, previous),
            AdfDecisionList decisionList => ConvertDecisionList(decisionList, previous),
            AdfMediaSingle mediaSingle => ConvertMediaSingle(mediaSingle),
            AdfMedia media => TextBlock(ConvertMedia(media, FindLink(media.Marks))),
            AdfCaption caption => ConvertTextBlock(caption.Content),
            AdfBlockCard card => TextBlock(ConvertCard(card.Url, card.Data)),
            AdfEmbedCard card => TextBlock(ConvertCard(card.Url, data: null)),
            AdfExtension extension => extension.Text is { Length: > 0 } text ? TextBlock(MarkdownHelper.Escape(text)) : "",
            AdfSyncBlock => SkipNode(node),
            AdfUnknownNode unknown => ShouldKeepContent(unknown) ? ConvertBlocks(unknown.Content, previous) : default,

            // Nodes that Markdown does not have: their content is written as if it were in their parent
            AdfMediaGroup or AdfLayoutSection or AdfLayoutColumn or AdfBodiedExtension or AdfBodiedSyncBlock => ConvertBlocks(node.Content, previous),

            // Nodes that belong in a table or a list, met somewhere else: their content is kept. They are not inline
            // nodes either, and converting them as such would convert them as blocks again, without end.
            AdfListItem or AdfTableRow or AdfTableCell or AdfTableHeader => ConvertBlocks(node.Content, previous),
            AdfTaskItem or AdfBlockTaskItem or AdfDecisionItem => ConvertItemContent(node.Content, previous),
            _ => ConvertTextBlock([node]),
        };
    }

    /// <summary>Converts the inline nodes of a block, such as a paragraph, so that its lines do not start another block.</summary>
    private string ConvertTextBlock(IReadOnlyList<AdfNode> nodes) => MarkdownHelper.EscapeLineStarts(ConvertInlines(nodes));

    /// <summary>Writes inline Markdown that is not converted by <see cref="ConvertInlines"/> as a block.</summary>
    private static string TextBlock(string markdown) => MarkdownHelper.EscapeLineStarts(MarkdownHelper.EscapeExtendedAutolinks(markdown));

    private string ConvertHeading(AdfHeading heading)
    {
        // An ATX heading is a single line, and the parsers do not agree on the hard breaks of a setext heading: the line breaks
        // are written as <br>, and the other line endings, which are read as spaces, as spaces
        var text = ConvertInlines(heading.Content, isHeading: true).Replace('\n', ' ');
        var level = Math.Clamp(heading.Level, 1, 6);

        // Setext headings can only represent the first two levels.
        if (options.HeadingStyle is AdfHeadingStyle.Setext && level <= 2 && text.Length > 0)
        {
            text = MarkdownHelper.EscapeLineStarts(text);
            var underline = new string(level is 1 ? '=' : '-', Math.Max(3, text.Length));
            return text + "\n" + underline;
        }

        return MarkdownHelper.AtxHeading(level, text);
    }

    private Block ConvertCodeBlock(AdfCodeBlock codeBlock, BlockEdge previous)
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

        // After a list, an indented code block is a paragraph of the last item, and after another one, the rest of its code: it
        // is fenced there
        if (options.CodeBlockStyle is AdfCodeBlockStyle.Indented && previous.Kind is not (BlockKind.List or BlockKind.IndentedCode))
            return new Block(MarkdownHelper.PrefixLines(code, "    ", "    ", ""), new BlockEdge(BlockKind.IndentedCode));

        var fence = MarkdownHelper.CreateFence(code, options.CodeBlockFenceCharacter, minimumLength: 3);
        return fence + MarkdownHelper.InfoString(codeBlock.Language) + "\n" + code + "\n" + fence;

        // A code span per line: the line endings become <br> when the result is written on one line. The empty lines are
        // removed, as in a flattened block.
        string CodeSpanLines(string lines)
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

                result.Append(MarkdownHelper.CodeSpan(line, IsInTableCell));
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
            return MarkdownHelper.Flatten(ConvertBlocks(nodes).Markdown);
        }
        finally
        {
            _oneLineDepth--;
        }
    }

    private Block ConvertBulletList(AdfBulletList list, BlockEdge previous)
    {
        var marker = GetBulletListMarker(options.UnorderedListMarker, previous);
        var items = new List<string>();
        foreach (var item in list.Content)
        {
            items.Add(MarkdownHelper.PrefixLines(ConvertBlock(item, previous: default).Markdown, marker + " ", "  ", ""));
        }

        return new Block(string.Join('\n', items), new BlockEdge(BlockKind.List, marker));
    }

    /// <summary>
    /// Returns the marker of a bullet list, which is another one than <paramref name="marker"/> when the list follows a list
    /// that uses it: the parser would read the two lists as one.
    /// </summary>
    private char GetBulletListMarker(char marker, BlockEdge previous)
    {
        if (_oneLineDepth > 0 || previous.Kind is not BlockKind.List || previous.ListMarker != marker)
            return marker;

        return marker is '-' ? '*' : '-';
    }

    private Block ConvertOrderedList(AdfOrderedList list, BlockEdge previous)
    {
        // The parsers only read the numbers of 1 to 9 digits as list markers
        const int MaximumNumber = 999_999_999;

        // As in a bullet list, another delimiter starts another list
        var delimiter = _oneLineDepth == 0 && previous is { Kind: BlockKind.List, ListMarker: '.' } ? ')' : '.';
        var number = Math.Clamp(list.Order ?? 1, 0, MaximumNumber);
        var items = new List<string>();
        foreach (var item in list.Content)
        {
            var marker = number.ToString(CultureInfo.InvariantCulture) + delimiter + " ";
            var indent = new string(' ', marker.Length);
            items.Add(MarkdownHelper.PrefixLines(ConvertBlock(item, previous: default).Markdown, marker, indent, ""));

            // The parser only reads the number of the first item
            number = Math.Min(number + 1, MaximumNumber);
        }

        return new Block(string.Join('\n', items), new BlockEdge(BlockKind.List, delimiter));
    }

    private string ConvertPanel(AdfPanel panel)
    {
        var content = ConvertBlocks(panel.Content);
        switch (options.PanelStyle)
        {
            case AdfPanelStyle.PlainText:
                return Quote(content.Markdown);

            case AdfPanelStyle.Html:
                return $"<div data-panel-type=\"{GetPanelTypeName(panel.PanelType)}\">\n\n{content.Markdown}\n\n</div>";

            case AdfPanelStyle.GitHubAlert when GetGitHubAlert(panel.PanelType) is { } alert:
                // The content must follow the marker directly: a blank quote line in between stops
                // GitHub from rendering the alert.
                return Quote($"[!{alert}]\n{content.Markdown}");

            default:
                var marker = GetPanelEmoji(panel.PanelType);
                if (marker is null)
                    return Quote(content.Markdown);

                // Merging the marker into the first line only works when that line is a paragraph;
                // prefixing a list item or a heading with it would change how it parses.
                return content.First.Kind switch
                {
                    BlockKind.None => Quote(marker),
                    BlockKind.Paragraph => Quote(marker + " " + content.Markdown),
                    _ => Quote(marker + "\n\n" + content.Markdown),
                };
        }
    }

    private Block ConvertExpand(string? title, IReadOnlyList<AdfNode> children, BlockEdge previous)
    {
        // The title is one line: a line ending would let the rest of the title start a block
        title = MarkdownHelper.ReplaceLineEndingsWithSpaces(title ?? "");

        switch (options.ExpandStyle)
        {
            case AdfExpandStyle.HtmlDetails:
                // The summary is in an HTML block, where Markdown escapes do not apply. The blank line after <summary> is
                // required for the body to be parsed as Markdown.
                return $"<details>\n<summary>{MarkdownHelper.HtmlText(title)}</summary>\n\n{ConvertBlocks(children).Markdown}\n\n</details>";

            case AdfExpandStyle.Heading when title.Length > 0:
                var heading = MarkdownHelper.AtxHeading(3, MarkdownHelper.EscapeExtendedAutolinks(MarkdownHelper.Escape(title)));
                var content = ConvertBlocks(children);
                return content.Markdown.Length == 0 ? heading : new Block(heading + "\n\n" + content.Markdown, new BlockEdge(BlockKind.Other), content.Last);

            case AdfExpandStyle.Heading:
                return ConvertBlocks(children, previous);

            default:
                var boldTitle = ConvertInlines([new AdfText { Text = title }], new InlineStyle(InlineMarks.Strong));
                return Quote(MarkdownHelper.JoinBlocks([boldTitle, ConvertBlocks(children).Markdown]));
        }
    }

    private Block ConvertTaskList(AdfTaskList list, BlockEdge previous)
    {
        var marker = GetBulletListMarker('-', previous);
        var edge = new BlockEdge(BlockKind.List, marker);
        var first = default(BlockEdge);
        var last = default(BlockEdge);
        var previousNestedList = default(BlockEdge);
        var lines = new List<string>();
        foreach (var child in list.Content)
        {
            switch (child)
            {
                case AdfTaskItem item:
                    AddItem(item.State, item.Content);
                    break;

                case AdfBlockTaskItem item:
                    AddItem(item.State, item.Content);
                    break;

                case AdfTaskList nested:
                    // Without an item before it, the nested list is only the list itself, with an indentation
                    var nestedList = ConvertTaskList(nested, previousNestedList);
                    if (nestedList.Markdown.Length > 0)
                    {
                        previousNestedList = nestedList.Last;
                        Add(MarkdownHelper.PrefixLines(nestedList.Markdown, "  ", "  ", ""), nestedList.First, edge);
                    }

                    break;

                default:
                    var block = ConvertBlock(child, last);
                    Add(block.Markdown, block.First, block.Last);
                    break;
            }
        }

        return new Block(string.Join('\n', lines), first, last);

        void AddItem(AdfTaskState state, IReadOnlyList<AdfNode> content)
        {
            var checkBox = options.TaskListStyle is AdfTaskListStyle.Checkbox ? (state is AdfTaskState.Done ? "[x] " : "[ ] ") : "";

            // The check box is a part of the text of the item: the next blocks are aligned with it, not with the text that
            // follows it, where they would be indented code blocks
            Add(MarkdownHelper.PrefixLines(ConvertItemContent(content, previous: default).Markdown, marker + " " + checkBox, "  ", ""), edge, edge);
            previousNestedList = default;
        }

        void Add(string markdown, BlockEdge firstEdge, BlockEdge lastEdge)
        {
            if (markdown.Length == 0)
                return;

            if (lines.Count == 0)
            {
                first = firstEdge;
            }

            last = lastEdge;
            lines.Add(markdown);
        }
    }

    private Block ConvertDecisionList(AdfDecisionList list, BlockEdge previous)
    {
        // Without the bullets, the decisions are blocks of the parent
        if (options.DecisionListStyle is not AdfDecisionListStyle.BulletList)
            return ConvertBlocks(list.Content, previous);

        var marker = GetBulletListMarker('-', previous);
        var items = new List<string>();
        foreach (var child in list.Content)
        {
            var content = ConvertBlock(child, previous: default).Markdown;
            if (content.Length > 0)
            {
                items.Add(MarkdownHelper.PrefixLines(content, marker + " ", "  ", ""));
            }
        }

        return new Block(string.Join('\n', items), new BlockEdge(BlockKind.List, marker));
    }

    /// <summary>
    /// Converts the content of a task or decision item. The schema says it holds inline nodes, but
    /// documents returned by the APIs wrap it in paragraphs.
    /// </summary>
    private Block ConvertItemContent(IReadOnlyList<AdfNode> content, BlockEdge previous)
    {
        foreach (var child in content)
        {
            if (!IsInline(child))
                return ConvertBlocks(content, previous);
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
                    // A link on the mediaSingle applies to the media it wraps, whatever the other marks of the media.
                    blocks.Add(TextBlock(ConvertMedia(media, FindLink(media.Marks) ?? FindLink(mediaSingle.Marks))));
                    break;

                case AdfCaption caption:
                    blocks.Add(MarkdownHelper.EscapeLineStarts(ConvertInlines(caption.Content, new InlineStyle(InlineMarks.Emphasis))));
                    break;

                default:
                    blocks.Add(ConvertBlock(child, previous: default).Markdown);
                    break;
            }
        }

        return MarkdownHelper.JoinBlocks(blocks);
    }

    private string ConvertMedia(AdfMedia media, AdfLinkMark? link)
    {
        if (options.MediaRendering is AdfMediaRendering.Skip)
            return "";

        var url = options.MediaUrlResolver?.Invoke(media) ?? media.Url;
        var alt = MarkdownHelper.Escape(media.Alt ?? "");

        // The link of the mark is the one the author chose: it replaces the link to the media
        var linkMark = !IsInLink && link is not null && IsAllowedUrl(link.Href) ? link : null;

        string result;
        if (options.MediaRendering is AdfMediaRendering.AltText || url is null or { Length: 0 } || !IsAllowedUrl(url))
        {
            result = alt;
        }
        else if (options.MediaRendering is AdfMediaRendering.Link || media.Type is AdfMediaType.Link)
        {
            result = alt.Length > 0 ? alt : MarkdownHelper.Escape(url);
            if (linkMark is null && !IsInLink)
            {
                result = MarkdownHelper.Link(result, url, title: null, IsInTableCell);
            }
        }
        else
        {
            result = "!" + MarkdownHelper.Link(alt, url, title: null, IsInTableCell);
        }

        if (result.Length > 0 && linkMark is not null)
        {
            result = MarkdownHelper.Link(result, linkMark.Href, linkMark.Title, IsInTableCell);
        }

        return result;
    }

    private string ConvertCard(string? url, System.Text.Json.JsonElement? data)
    {
        var name = TryGetString(data, "name");
        url ??= TryGetString(data, "url");

        if (url is null or { Length: 0 })
            return name is null ? "" : MarkdownHelper.Escape(name);

        if (IsInLink || !IsAllowedUrl(url))
            return MarkdownHelper.Escape(name is { Length: > 0 } ? name : url);

        if (name is { Length: > 0 })
            return MarkdownHelper.Link(MarkdownHelper.Escape(name), url, title: null, IsInTableCell);

        // A URL that is not an absolute URI between angle brackets would be read as raw HTML, such as <img src=x onerror=...>
        return MarkdownHelper.IsAutolink(url)
            ? "<" + (IsInTableCell ? MarkdownHelper.EscapePipes(url) : url) + ">"
            : MarkdownHelper.Link(MarkdownHelper.Escape(url), url, title: null, IsInTableCell);
    }

    /// <summary>Returns whether <see cref="AdfToMarkdownOptions.AllowedUrlSchemes"/> allows a URL.</summary>
    private bool IsAllowedUrl(string url)
    {
        if (options.AllowedUrlSchemes is not { } allowedSchemes)
            return true;

        // A URL has a scheme when a colon precedes the first '/', '?' and '#'. The characters before the colon are not
        // checked: a value that a browser could read as a scheme, for instance because it ignores a tab, is refused.
        var index = url.AsSpan().IndexOfAny(":/?#");
        if (index < 0 || url[index] is not ':')
            return true;

        return allowedSchemes.Contains(url[..index], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Returns whether the content of a node of an unknown type is written.</summary>
    private bool ShouldKeepContent(AdfUnknownNode node)
    {
        switch (options.UnknownNodeHandling)
        {
            case AdfUnknownNodeHandling.KeepContent:
                return true;

            case AdfUnknownNodeHandling.Throw:
                throw new AdfException($"The node type '{node.TypeName}' is not supported");

            default:
                SkipNode(node);
                return false;
        }
    }

    private string SkipNode(AdfNode node)
    {
        options.SkippedNodeCallback?.Invoke(node);
        return "";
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
        var columnCount = rows.Max(r => r.Content.Count);
        if (columnCount == 0)
            return "";

        var cells = new List<List<string>>(rows.Count);
        _tableCellDepth++;
        try
        {
            foreach (var row in rows)
            {
                cells.Add([.. row.Content.Select(c => MarkdownHelper.EscapeTableCellPipes(ConvertBlocksOnOneLine(GetCellContent(c))))]);
            }
        }
        finally
        {
            _tableCellDepth--;
        }

        var sb = new StringBuilder();

        // GitHub pipe tables require a header row. When the document does not mark the first row as
        // a header, an empty one is emitted so no data is lost.
        var hasHeader = rows[0].Content.Count > 0 && rows[0].Content.All(c => c is AdfTableHeader);
        AppendRow(sb, hasHeader ? cells[0] : [], columnCount);

        sb.Append('\n');
        sb.Append('|');
        for (var i = 0; i < columnCount; i++)
        {
            sb.Append(" --- |");
        }

        // The header has as many cells as the delimiter row, but the parser completes the other rows. Padding them would make
        // the Markdown of a table with a wide row and many short ones much larger than the document. A row has at least one
        // cell: a pipe alone would end the table.
        for (var i = hasHeader ? 1 : 0; i < cells.Count; i++)
        {
            sb.Append('\n');
            AppendRow(sb, cells[i], Math.Max(1, cells[i].Count));
        }

        return sb.ToString();

        static void AppendRow(StringBuilder sb, List<string> row, int cellCount)
        {
            sb.Append('|');
            for (var i = 0; i < cellCount; i++)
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

                sb.Append(">\n\n").Append(ConvertBlocks(GetCellContent(cell)).Markdown).Append("\n\n</").Append(tag).Append('>');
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
    /// <param name="nodes">The nodes to convert.</param>
    /// <param name="style">The marks that apply to all the nodes, in addition to their own.</param>
    /// <param name="isHeading">Whether the nodes are the content of a heading, which is written on one line.</param>
    private string ConvertInlines(IReadOnlyList<AdfNode> nodes, InlineStyle style = default, bool isHeading = false)
    {
        var writer = new InlineMarkdownWriter(options.EmphasisMarker is AdfEmphasisMarker.Underscore, isOneLine: _oneLineDepth > 0, IsInTableCell);

        // When the lines are joined with <br>, the backslash of a hard break would escape it
        var lineBreak = isHeading || _oneLineDepth > 0 ? "<br>" : options.LineBreakStyle is AdfLineBreakStyle.Backslash ? "\\\n" : "  \n";
        AppendInlines(writer, nodes, style, lineBreak);

        // The extended autolinks are escaped once the nodes are joined: their start can be split over several nodes
        return MarkdownHelper.EscapeExtendedAutolinks(writer.Write());
    }

    private void AppendInlines(InlineMarkdownWriter writer, IReadOnlyList<AdfNode> nodes, InlineStyle parentStyle, string lineBreak)
    {
        foreach (var node in nodes)
        {
            var style = GetStyle(node.Marks, parentStyle);
            switch (node)
            {
                case AdfText text:
                    writer.AppendText(text.Text, style);
                    break;

                case AdfHardBreak:
                    writer.AppendLineBreak(lineBreak, style);
                    break;

                case AdfUnknownNode unknown:
                    if (ShouldKeepContent(unknown))
                    {
                        AppendInlines(writer, unknown.Content, style, lineBreak);
                    }

                    break;

                default:
                    writer.AppendMarkdown(ConvertInlineContent(node, style), style);
                    break;
            }
        }
    }

    private string ConvertInlineContent(AdfNode node, InlineStyle style)
    {
        if (!style.Has(InlineMarks.Link))
            return ConvertInlineContent(node);

        _linkDepth++;
        try
        {
            return ConvertInlineContent(node);
        }
        finally
        {
            _linkDepth--;
        }
    }

    private string ConvertInlineContent(AdfNode node)
    {
        return node switch
        {
            AdfEmoji emoji => ConvertEmoji(emoji),
            AdfMention mention => ConvertMention(mention),
            AdfDate date => ConvertDate(date),
            AdfStatus status => ConvertStatus(status),
            AdfInlineCard card => ConvertCard(card.Url, card.Data),
            AdfInlineExtension extension => extension.Text is { Length: > 0 } text ? MarkdownHelper.Escape(text) : "",
            AdfPlaceholder => "",
            AdfMediaInline media => ConvertMediaInline(media),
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

        return FormatTemplate(options.MentionFormat, "{text}", MarkdownHelper.Escape(name), "{id}", MarkdownHelper.Escape(mention.Id));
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
            return MarkdownHelper.CodeSpan(status.Text, IsInTableCell);

        // In another format, the values are text. A status is one line, as in a code span: the escaping of the line
        // starts would add a backslash after its line endings.
        return FormatTemplate(
            options.StatusFormat,
            "{text}", MarkdownHelper.Escape(MarkdownHelper.ReplaceLineEndingsWithSpaces(status.Text)),
            "{color}", MarkdownHelper.Escape(MarkdownHelper.ReplaceLineEndingsWithSpaces(status.Color ?? "")));
    }

    /// <summary>Replaces two placeholders in one pass: a value that holds the text of a placeholder is written as it is.</summary>
    private static string FormatTemplate(string template, string placeholder1, string value1, string placeholder2, string value2)
    {
        var sb = new StringBuilder(template.Length + value1.Length + value2.Length);
        var remaining = template.AsSpan();
        while (true)
        {
            var index = remaining.IndexOf('{');
            if (index < 0)
                break;

            sb.Append(remaining[..index]);
            remaining = remaining[index..];
            if (remaining.StartsWith(placeholder1, StringComparison.Ordinal))
            {
                sb.Append(value1);
                remaining = remaining[placeholder1.Length..];
            }
            else if (remaining.StartsWith(placeholder2, StringComparison.Ordinal))
            {
                sb.Append(value2);
                remaining = remaining[placeholder2.Length..];
            }
            else
            {
                sb.Append('{');
                remaining = remaining[1..];
            }
        }

        sb.Append(remaining);
        return sb.ToString();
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

        return ConvertMedia(equivalent, link: null);
    }

    // =========================================================================
    // Marks
    // =========================================================================

    /// <summary>
    /// Returns the marks that are written in Markdown. Underline, colors, annotations, borders, alignment, indentation,
    /// breakout, font size, data consumers and fragments have no Markdown equivalent and are dropped.
    /// </summary>
    private InlineStyle GetStyle(IReadOnlyList<AdfMark> marks, InlineStyle style)
    {
        foreach (var mark in marks)
        {
            style = mark switch
            {
                AdfCodeMark => style.Add(InlineMarks.Code),
                AdfStrongMark => style.Add(InlineMarks.Strong),
                AdfEmphasisMark => style.Add(InlineMarks.Emphasis),
                AdfStrikeMark => style.Add(InlineMarks.Strike),
                AdfSubSupMark subsup => style.Add(subsup.Type is AdfSubSupType.Subscript ? InlineMarks.Subscript : InlineMarks.Superscript),

                // There are no links in links
                AdfLinkMark link when !IsInLink && !style.Has(InlineMarks.Link) && IsAllowedUrl(link.Href) => new InlineStyle(style.Marks | InlineMarks.Link, link.Href, link.Title),
                _ => style,
            };
        }

        return style;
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

    // =========================================================================
    // Helpers
    // =========================================================================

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

    private enum BlockKind
    {
        None,
        Paragraph,
        List,
        IndentedCode,
        Other,
    }

    /// <summary>What the first or the last block of some Markdown is, which decides how a block next to it can be written.</summary>
    /// <param name="Kind">The kind of the block.</param>
    /// <param name="ListMarker">The marker of a bullet list, or the delimiter that follows the numbers of an ordered list.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct BlockEdge(BlockKind Kind, char ListMarker = '\0');

    /// <summary>The Markdown of some blocks, with their edges.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct Block(string markdown, BlockEdge first, BlockEdge last)
    {
        private readonly string? _markdown = markdown;

        public Block(string markdown, BlockEdge edge)
            : this(markdown, edge, edge)
        {
        }

        public string Markdown => _markdown ?? "";

        public BlockEdge First { get; } = first;

        public BlockEdge Last { get; } = last;

        public static implicit operator Block(string markdown) => new(markdown, new BlockEdge(BlockKind.Other));
    }
}
