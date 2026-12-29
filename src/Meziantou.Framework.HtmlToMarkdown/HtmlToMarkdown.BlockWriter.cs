using System.Runtime.InteropServices;

namespace Meziantou.Framework;

public static partial class HtmlToMarkdown
{
    /// <summary>
    /// Writes the blocks. The prefixes of the open containers are written once, at the start of each line. The recursion is
    /// bounded by the number of containers that <see cref="DocumentBuilder"/> nests.
    /// </summary>
    private sealed class BlockWriter(HtmlToMarkdownOptions options)
    {
        private readonly InlineWriter _inlineWriter = new(options);
        private readonly StringBuilder _sb = new();

        // The markers of the containers that hold the next lines, and the same text on a blank line
        private string _prefix = "";
        private string _blankPrefix = "";

        // The markers of the bullet lists that are on the current line
        private string _lineMarkers = "";

        // The number of characters that the spans of the tables can still duplicate in the document
        private long _remainingDuplicatedTableContentLength = MaximumDuplicatedTableContentLength;

        // The number of positions without a cell that the tables of the document can still have
        private long _remainingAddedTablePositions = MaximumAddedTablePositions;

        public string Write(List<Block> blocks)
        {
            ContainerLimiter.Limit(blocks);
            WriteBlocks(blocks, isListItem: false);
            return _sb.ToString();
        }

        private void WriteBlocks(List<Block> blocks, bool isListItem)
        {
            Block? previous = null;
            var previousMarker = '\0';
            for (var i = 0; i < blocks.Count; i++)
            {
                var block = blocks[i];
                if (block is ListBlock list)
                {
                    // Two lists that have the same marker would be a single list
                    foreach (var part in SplitNumbering(list))
                    {
                        if (previous is not null)
                        {
                            if (isListItem && CanFollowText(previous, part))
                            {
                                WriteLineBreak();
                            }
                            else
                            {
                                WriteBlankLine();
                            }
                        }

                        previousMarker = WriteList(part, previous is ListBlock { } previousList && previousList.IsOrdered == list.IsOrdered ? previousMarker : '\0');
                        previous = part;
                    }

                    continue;
                }

                // The lines of the text of a sublist would be in the HTML block
                var isFollowedBySublist = isListItem && i + 1 < blocks.Count && blocks[i + 1] is ListBlock next && CanFollowText(block, next);
                var text = GetText(block, previous, isFollowedBySublist);
                if (text is "")
                    continue;

                if (previous is not null)
                {
                    if (block is Definition && previous is Term or Definition)
                    {
                        WriteLineBreak();
                    }
                    else
                    {
                        WriteBlankLine();
                    }
                }

                switch (block)
                {
                    case Quote quote:
                        WriteContainer("> ", "> ", quote.Children, isListItem: false);
                        break;

                    case Definition definition:
                        WriteContainer(":   ", "    ", definition.Children, isListItem: false);
                        break;

                    default:
                        WriteText(text!);
                        break;
                }

                previous = block;
            }
        }

        /// <summary>
        /// Gets whether a sublist is read on the line that follows a text: a list interrupts a paragraph only when its first
        /// item is not empty and, for an ordered list, when it starts with 1. The marker before a table row without a text would
        /// be read as the first cell of a table that starts in the text.
        /// </summary>
        private static bool CanFollowText(Block previous, ListBlock list)
            => previous is Paragraph or Heading && list.Items[0].Children.Count > 0 && (!list.IsOrdered || list.Items[0].Number == 1) && !StartsWithEmptyTableRow(list);

        private static bool StartsWithEmptyTableRow(ListBlock list)
        {
            while (list.Items[0].Children is [ListBlock child, ..])
            {
                list = child;
            }

            return list.Items[0].Children is [Table table, ..]
                && table.RowGroups.SelectMany(group => group).First().Cells.TrueForAll(cell => cell.Children.Count == 0);
        }

        /// <summary>
        /// Splits an ordered list where its numbers are not consecutive: Markdown only reads the number of the first item of
        /// a list.
        /// </summary>
        private static List<ListBlock> SplitNumbering(ListBlock list)
        {
            var isConsecutive = true;
            for (var i = 1; i < list.Items.Count && isConsecutive; i++)
            {
                isConsecutive = !IsBreak(list, i);
            }

            if (isConsecutive)
                return [list];

            var parts = new List<ListBlock>();
            for (var i = 0; i < list.Items.Count; i++)
            {
                if (i == 0 || IsBreak(list, i))
                    parts.Add(new ListBlock(isOrdered: true) { IsLoose = list.IsLoose });

                parts[^1].Items.Add(list.Items[i]);
            }

            return parts;

            static bool IsBreak(ListBlock list, int index)
                => list.IsOrdered && list.Items[index].Number != Math.Min(list.Items[index - 1].Number + 1, MaximumListStart);
        }

        /// <summary>Writes a list with a marker that is not the one of the list before it. Returns the marker.</summary>
        private char WriteList(ListBlock list, char previousMarker)
        {
            var marker = list.IsOrdered ? '.' : options.UnorderedListMarker;
            if (marker == previousMarker)
            {
                marker = marker switch
                {
                    '.' => ')',
                    '-' => '*',
                    _ => '-',
                };
            }

            // Three markers without a text, such as - - -, are a thematic break
            if (!list.IsOrdered && _lineMarkers.Length > 1 && _lineMarkers.Contains(marker, StringComparison.Ordinal) && StartsWithEmptyItem(list))
                marker = "-*+".First(c => !_lineMarkers.Contains(c, StringComparison.Ordinal) || c is '+');

            for (var i = 0; i < list.Items.Count; i++)
            {
                if (i > 0)
                {
                    if (list.IsLoose)
                    {
                        WriteBlankLine();
                    }
                    else
                    {
                        WriteLineBreak();
                    }
                }

                var item = list.Items[i];
                var prefix = list.IsOrdered ? string.Create(CultureInfo.InvariantCulture, $"{item.Number}{marker} ") : marker + " ";
                if (!list.IsOrdered)
                    _lineMarkers += marker;

                WriteContainer(prefix, new string(' ', prefix.Length), item.Children, isListItem: true);
            }

            return marker;

            static bool StartsWithEmptyItem(ListBlock list)
            {
                while (true)
                {
                    if (list.Items[0].Children.Count == 0)
                        return true;

                    if (list.Items[0].Children[0] is not ListBlock { IsOrdered: false } child)
                        return false;

                    list = child;
                }
            }
        }

        private void WriteContainer(string firstPrefix, string prefix, List<Block> children, bool isListItem)
        {
            _sb.Append(firstPrefix);
            var (previousPrefix, previousBlankPrefix) = (_prefix, _blankPrefix);
            _prefix += prefix;
            _blankPrefix = _prefix.TrimEnd(' ');
            WriteBlocks(children, isListItem);
            (_prefix, _blankPrefix) = (previousPrefix, previousBlankPrefix);
        }

        private void WriteLineBreak()
        {
            _sb.Append('\n').Append(_prefix);
            _lineMarkers = "";
        }

        private void WriteBlankLine()
        {
            _sb.Append('\n').Append(_blankPrefix);
            WriteLineBreak();
        }

        private void WriteText(string text)
        {
            var start = 0;
            while (true)
            {
                var end = text.IndexOf('\n', start, StringComparison.Ordinal);
                if (end < 0)
                {
                    _sb.Append(text, start, text.Length - start);
                    return;
                }

                _sb.Append(text, start, end - start);
                start = end + 1;
                if (start < text.Length && text[start] is not '\n')
                {
                    WriteLineBreak();
                }
                else
                {
                    _sb.Append('\n').Append(_blankPrefix);
                    _lineMarkers = "";
                }
            }
        }

        /// <summary>Gets the lines of a block, without the prefixes of its containers, or <see langword="null"/> for a container.</summary>
        private string? GetText(Block block, Block? previous, bool isFollowedBySublist)
        {
            switch (block)
            {
                case Paragraph paragraph:
                    var text = _inlineWriter.Write(paragraph.Content, isInTableCell: false, out var isSingleRawHtml);
                    return PostProcessLineStart(text, isSingleRawHtml && !isFollowedBySublist);

                case Heading heading:
                    return GetHeading(heading);

                case Term term:
                    return PostProcessLineStart(_inlineWriter.Write(term.Content, isInTableCell: false, out _), isSingleRawHtmlElement: false);

                case ThematicBreak:
                    return GetThematicBreak(isStartOfItem: previous is null);

                case CodeBlock codeBlock:
                    return GetCodeBlock(codeBlock, previous);

                case RawHtmlBlock rawHtml:
                    return rawHtml.Html;

                case Table table:
                    return GetTable(table);

                default:
                    return null;
            }
        }

        private string GetHeading(Heading heading)
        {
            var content = EscapeAutolinksAndFormulas(_inlineWriter.Write(heading.Content, isInTableCell: false, out _));
            if (content is "")
                return "";

            if (options.HeadingStyle is HeadingStyle.Setext && heading.Level <= 2)
            {
                content = EscapeLineStart(PreventHtmlBlockStarts(content));
                return content + "\n" + new string(heading.Level == 1 ? '=' : '-', content.Length);
            }

            // The # at the end of the line, after a space, close the heading
            var end = content.Length;
            while (end > 0 && content[end - 1] is '#')
                end--;

            if (end < content.Length && (end == 0 || content[end - 1] is ' '))
                content = content.Insert(end, "\\");

            return new string('#', heading.Level) + " " + content;
        }

        /// <summary>
        /// Gets the thematic break of the options, or another one when the line would be read as something else: the marker of
        /// a list item followed by the same characters, such as <c>- ---</c>, is a thematic break that is not in a list, and
        /// <c>+ ---</c> starts a grid table, an extension of Markdown.
        /// </summary>
        private string GetThematicBreak(bool isStartOfItem)
        {
            var text = options.ThematicBreak;
            if (!isStartOfItem || text.Length == 0 || CanFollowLineMarkers(text[0]))
                return text;

            return text.Replace(text[0], "*-_".First(CanFollowLineMarkers));

            bool CanFollowLineMarkers(char c)
                => !_lineMarkers.Contains(c, StringComparison.Ordinal) && (c is not '-' || !_lineMarkers.Contains('+', StringComparison.Ordinal));
        }

        /// <summary>
        /// Gets the lines of a code block. The indented lines of a code block after a list, or a definition, would continue
        /// its last item, as a paragraph or a code block, and the code would be read as Markdown or raw HTML; after an
        /// indented code block, they would extend it. A blank line cannot start an indented code block. A first line made of the
        /// marker of the list before it, such as <c>-     ---</c>, is a thematic break, and <c>+     ---</c>
        /// starts a grid table, an extension of Markdown. The code is fenced in these cases.
        /// </summary>
        private string GetCodeBlock(CodeBlock block, Block? previous)
        {
            var content = block.Content;
            if (options.CodeBlockStyle is not CodeBlockStyle.Indented)
                return FencedCodeBlock(content, block.Language, options.CodeBlockFenceCharacter);

            var firstLine = content.AsSpan();
            if (firstLine.IndexOf('\n') is >= 0 and var firstLineEnd)
                firstLine = firstLine[..firstLineEnd];

            if (previous is ListBlock or Definition or CodeBlock || firstLine.IsWhiteSpace() || (previous is null && IsReadWithLineMarkers(firstLine)))
                return FencedCodeBlock(content, language: null, options.CodeBlockFenceCharacter);

            var sb = new StringBuilder();
            foreach (var line in content.Split('\n'))
            {
                if (sb.Length > 0)
                    sb.Append('\n');

                if (line.Length > 0)
                    sb.Append("    ").Append(line);
            }

            return sb.ToString();
        }

        /// <summary>Gets whether an indented code and the list markers before it on the line are a thematic break, or the start of a grid table.</summary>
        private bool IsReadWithLineMarkers(ReadOnlySpan<char> text)
        {
            if (_lineMarkers is not [.., var marker])
                return false;

            if (marker is '+')
                return !text.ContainsAnyExcept("-=:+ \t");

            var count = _lineMarkers.Length - _lineMarkers.AsSpan().TrimEnd(marker).Length;
            foreach (var c in text)
            {
                if (c == marker)
                {
                    count++;
                }
                else if (c is not (' ' or '\t'))
                {
                    return false;
                }
            }

            return count >= 3;
        }

        // =====================================================================
        // Tables
        // =====================================================================

        private string GetTable(Table table)
        {
            var rows = BuildTableGrid(table.RowGroups);
            var duplicateSpans = options.TableSpanHandling is TableSpanHandling.Duplicate;
            var colCount = rows.Max(r => r.Count);
            var sb = new StringBuilder();

            // Header row (first row)
            var headerRow = rows[0];
            AppendTableRow(sb, headerRow, colCount, duplicateSpans);
            sb.Append('\n');

            // Separator row with alignment
            AppendSeparatorRow(sb, headerRow, colCount);

            // Body rows. They can have fewer cells than the header: they are not completed in a large table, so that a small
            // document with a wide row and many short ones cannot produce a huge Markdown.
            var cellCount = table.RowGroups.Sum(group => group.Sum(row => row.Cells.Count));
            var canCompleteRows = CanAddTablePositions(rows.Count, colCount, cellCount);
            long positionCount = colCount;
            for (var i = 1; i < rows.Count; i++)
            {
                var rowLength = canCompleteRows ? colCount : Math.Max(1, rows[i].Count);
                positionCount += rowLength;
                sb.Append('\n');
                AppendTableRow(sb, rows[i], rowLength, duplicateSpans);
            }

            _remainingAddedTablePositions = Math.Max(0, _remainingAddedTablePositions - Math.Max(0, positionCount - cellCount));
            return sb.ToString();
        }

        /// <summary>
        /// Gets whether a table can have a position for each column in each row: the table is not too large, and neither is the
        /// number of positions without a cell in the document.
        /// </summary>
        private bool CanAddTablePositions(int rowCount, int columnCount, int cellCount)
        {
            var positionCount = (long)rowCount * columnCount;
            return positionCount <= MaximumTableGridSize && positionCount - cellCount <= _remainingAddedTablePositions;
        }

        /// <summary>
        /// Places the cells of the rows in a grid. When <see cref="HtmlToMarkdownOptions.TableSpanHandling"/> honors the spans,
        /// a cell fills every position it spans, and the following cells of a row skip the positions that a cell of a
        /// previous row spans, as the table model of HTML does. A position that no cell fills is <see langword="null"/>.
        /// A span that would make the grid larger than <see cref="MaximumTableGridSize"/> (100,000) positions is ignored: the
        /// cell takes a single position, so that a small document cannot allocate a huge grid and produce a huge Markdown. So
        /// is a span when the tables of the document have more than <see cref="MaximumAddedTablePositions"/> positions without a cell.
        /// When <see cref="TableSpanHandling.Duplicate"/> would copy more than <see cref="MaximumDuplicatedTableContentLength"/>
        /// characters in the document, the other positions of the following spans are empty, so that a small document
        /// cannot produce a huge Markdown by duplicating large cells.
        /// </summary>
        private List<List<TableCell?>> BuildTableGrid(List<List<TableRow>> groups)
        {
            var honorSpans = options.TableSpanHandling is not TableSpanHandling.Ignore;
            var duplicateSpans = options.TableSpanHandling is TableSpanHandling.Duplicate;
            var rowCount = groups.Sum(group => group.Count);
            var cellCount = groups.Sum(group => group.Sum(row => row.Cells.Count));
            var width = 0;
            long spannedPositions = 0;
            var rows = new List<List<TableCell?>>(rowCount);
            foreach (var group in groups)
            {
                var groupStart = rows.Count;
                for (var i = 0; i < group.Count; i++)
                {
                    rows.Add([]);
                }

                for (var i = 0; i < group.Count; i++)
                {
                    var rowIndex = groupStart + i;
                    var row = rows[rowIndex];
                    var column = 0;
                    foreach (var cell in group[i].Cells)
                    {
                        var content = GetTableCellContent(cell);
                        var align = GetCellAlignment(cell.Element);
                        var (colSpan, rowSpan) = GetSpans(cell.Element, group.Count - i);
                        while (column < row.Count && row[column] is not null)
                            column++;

                        // The grid is written with as many columns as its widest row, in every row
                        if (!honorSpans
                            || !CanAddTablePositions(rowCount, Math.Max(width, column + colSpan), cellCount)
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
                                if (duplicatedLength > _remainingDuplicatedTableContentLength)
                                {
                                    spannedContent = "";
                                }
                                else
                                {
                                    _remainingDuplicatedTableContentLength -= duplicatedLength;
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

        /// <summary>
        /// Gets the content of a table cell. A row of a pipe table is a single line, so its blocks are separated by
        /// <c>&lt;br&gt;</c>. The cell is inline content, where the elements written as raw HTML are inline HTML: the starts
        /// of the extended autolinks of its text are escaped. A formula can hold the pipe that ends the cell: the dollars are escaped
        /// with the whole row.
        /// </summary>
        private string GetTableCellContent(TableRowCell cell)
        {
            var sb = new StringBuilder();
            AppendBlocks(cell.Children, prefix: "");
            return EscapeAutolinksAndFormulas(sb.ToString(), escapeFormulas: false);

            // Only the paragraphs and the lists are written in a cell: DocumentBuilder reads the text of the other blocks
            void AppendBlocks(List<Block> blocks, string prefix)
            {
                foreach (var block in blocks)
                {
                    if (block is ListBlock list)
                    {
                        foreach (var item in list.Items)
                        {
                            var marker = list.IsOrdered ? string.Create(CultureInfo.InvariantCulture, $"{item.Number}. ") : options.UnorderedListMarker + " ";
                            if (item.Children.Count == 0)
                            {
                                AppendLine((prefix + marker).TrimEnd(' '));
                            }
                            else
                            {
                                AppendBlocks(item.Children, prefix + marker);
                            }

                            prefix = "";
                        }
                    }
                    else if (block is Paragraph paragraph)
                    {
                        var text = _inlineWriter.Write(paragraph.Content, isInTableCell: true, out _);
                        if (text.Length == 0)
                            continue;

                        AppendLine(prefix + EscapeLineStart(PreventHtmlBlockStarts(text)));
                        prefix = "";
                    }
                }
            }

            void AppendLine(string line)
            {
                if (sb.Length > 0)
                    sb.Append("<br>");

                sb.Append(line);
            }
        }

        private static void AppendTableRow(StringBuilder sb, List<TableCell?> row, int colCount, bool duplicateSpans)
        {
            var start = sb.Length;
            var hasDollar = false;
            sb.Append('|');
            for (var i = 0; i < colCount; i++)
            {
                sb.Append(' ');
                if (i < row.Count && row[i] is { } cell && (!cell.IsSpanned || duplicateSpans))
                {
                    sb.Append(cell.Content);
                    hasDollar = hasDollar || cell.Content.Contains('$', StringComparison.Ordinal);
                }

                sb.Append(" |");
            }

            if (hasDollar)
            {
                var text = EscapeAutolinksAndFormulas(sb.ToString(start, sb.Length - start), escapeUrls: false);
                sb.Length = start;
                sb.Append(text);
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
        [StructLayout(LayoutKind.Auto)]
        private readonly record struct TableCell(string Content, string? Align, bool IsSpanned);
    }
}
