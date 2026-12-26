using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Meziantou.Framework.Language;
using Meziantou.Framework.Markdown.Syntax.InternalSyntax;
using static Meziantou.Framework.Markdown.MarkdownGreenDocument;
using GreenNode = Meziantou.Framework.Language.InternalSyntax.GreenNode;

namespace Meziantou.Framework.Markdown;

internal static partial class MarkdownGreenHtmlRenderer
{
    internal sealed partial class GreenWriter
    {
        // The ids of the pragma lines of the rows and of the cells of the grid tables, which are not nodes
        private Dictionary<object, string>? _pragmaGridParts;

        // The syntax node of a node of a document. The syntax node of a grid table keeps the layout of the table, and the trees of the
        // content of its cells: the renderings and the users of the syntax nodes share them, and the documents without a grid table
        // need no syntax node.
        private static MarkdownSyntaxNode GetRedNode(MarkdownGreenDocument document, GreenNode node, int position)
        {
            return (MarkdownSyntaxNode?)Find(document.Syntax, node, position) ?? throw new InvalidOperationException("The node is not in the document.");

            static SyntaxNode? Find(SyntaxNode parent, GreenNode node, int position)
            {
                if (parent.Position == position && ReferenceEquals(parent.Green, node))
                {
                    return parent;
                }

                if (parent.Green.GetSlot(0) is not { } slot || parent.GetNodeSlot(0) is not { } children)
                {
                    return null;
                }

                if (!slot.IsList)
                {
                    return Find(children, node, position);
                }

                // Nodes without text can be around the position: the node can be in any child that touches it
                var offset = position - parent.Position;
                var index = ((Language.InternalSyntax.SyntaxList)slot).FindSlotIndexContainingOffset(offset);
                for (var i = index; i >= 0 && slot.GetSlotOffset(i) + slot.GetSlot(i)!.FullWidth >= offset; i--)
                {
                    if (children.GetNodeSlot(i) is { } child && Find(child, node, position) is { } found)
                    {
                        return found;
                    }
                }

                for (var i = index + 1; i < slot.SlotCount && slot.GetSlotOffset(i) <= offset; i++)
                {
                    if (children.GetNodeSlot(i) is { } child && Find(child, node, position) is { } found)
                    {
                        return found;
                    }
                }

                return null;
            }
        }

        private static MarkdownGridTableSyntax GetGridTable(MarkdownGreenDocument document, GreenNode table, int position) => (MarkdownGridTableSyntax)GetRedNode(document, table, position);

        // The documents of the content of the cells of the grid tables of a document, in the order of the text
        private static IEnumerable<MarkdownGreenDocument> GetCellDocuments(MarkdownGreenDocument document)
        {
            var tables = new List<(GreenNode Node, int Position)>();
            if (document.Root is { } root)
            {
                CollectGridTables(root, position: 0, tables);
            }

            return tables.SelectMany(table => GetCellDocuments(document, table.Node, table.Position));
        }

        private static IEnumerable<MarkdownGreenDocument> GetCellDocuments(MarkdownGreenDocument document, GreenNode table, int position)
        {
            foreach (var row in GetGridTable(document, table, position).Rows)
            {
                foreach (var cell in row.Cells)
                {
                    yield return cell.Content.GetRoot().GreenDocument;
                }
            }
        }

        private static void CollectGridTables(MarkdownNode container, int position, List<(GreenNode Node, int Position)> tables)
        {
            if ((container.RareKinds & MarkdownRareKinds.GridTable) == MarkdownRareKinds.None || container.GetSlot(0) is not { } slot)
            {
                return;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                var child = GetChild(slot, i);
                if (child.RawKind == (int)SyntaxKind.GridTable)
                {
                    tables.Add((child, position));
                }
                else if (child is MarkdownNode node)
                {
                    CollectGridTables(node, position, tables);
                }

                position += child.FullWidth;
            }
        }

        // The columns, with their widths, then the rows, the ones of the header in <thead>
        private void WriteGridTable(GreenNode node, int position, MarkdownSyntaxNode? red)
        {
            var table = (MarkdownGridTableSyntax?)red ?? GetGridTable(_document, node, position);
            Cr();
            AppendTag("<table>", node, position);
            _markup.Append('\n');
            var columns = table.Columns;
            var hasWidths = false;
            foreach (var column in columns)
            {
                hasWidths |= column.Width is not (0.0f or 1.0f);
            }

            if (hasWidths)
            {
                foreach (var column in columns)
                {
                    AppendColumnWidth(column.Width);
                }
            }

            var hasBody = false;
            var hasHeader = false;
            var isHeaderOpen = false;
            foreach (var row in table.Rows)
            {
                if (row.IsHeader)
                {
                    if (!hasHeader)
                    {
                        _markup.Append("<thead>\n");
                        isHeaderOpen = true;
                    }

                    hasHeader = true;
                }
                else if (!hasBody)
                {
                    if (isHeaderOpen)
                    {
                        _markup.Append("</thead>\n");
                        isHeaderOpen = false;
                    }

                    _markup.Append("<tbody>\n");
                    hasBody = true;
                }

                _markup.Append("<tr");
                AppendGridPartId(row);
                _markup.Append(">\n");
                foreach (var cell in row.Cells)
                {
                    WriteGridTableCell(cell, row.IsHeader, columns[Math.Min(cell.ColumnIndex, columns.Length - 1)].Alignment);
                }

                AppendPlainTextRowSeparator();
                _markup.Append("</tr>\n");
            }

            if (hasBody)
            {
                _markup.Append("</tbody>\n");
            }
            else if (isHeaderOpen)
            {
                _markup.Append("</thead>\n");
            }

            _markup.Append("</table>\n");
        }

        private void AppendColumnWidth(float width)
        {
            var rounded = Math.Round(width * 100, MidpointRounding.ToEven) / 100;
            _markup.Append("<col style=\"width:").Append(rounded.ToString("0.##", CultureInfo.InvariantCulture)).Append("%\" />\n");
        }

        private void AppendGridPartId(object part)
        {
            if (_pragmaGridParts?.GetValueOrDefault(part) is { } id)
            {
                _markup.Append(" id=\"").Append(id).Append('"');
            }
        }

        private void WriteGridTableCell(MarkdownGridTableCell cell, bool isHeader, MarkdownTableAlignment alignment)
        {
            _markup.Append(isHeader ? "<th" : "<td");
            if (cell.ColumnSpan != 1)
            {
                _markup.Append(" colspan=\"").Append(cell.ColumnSpan).Append('"');
            }

            if (cell.RowSpan != 1)
            {
                _markup.Append(" rowspan=\"").Append(cell.RowSpan).Append('"');
            }

            AppendGridPartId(cell);
            AppendAlignmentAttribute(alignment);
            _markup.Append('>');
            WriteCellContent(cell);
            AppendPlainTextCellSeparator();
            _markup.Append(isHeader ? "</th>\n" : "</td>\n");
        }

        // The content of a cell is a document, which another writer writes
        private void WriteCellContent(MarkdownGridTableCell cell)
        {
            using var writer = new GreenWriter(cell.Content, _rendererOptions, _limits, _plainText, writesUnreferencedFootnotes: false) { _footnotes = _footnotes };
            try
            {
                writer.WriteAsCell();
            }
            catch (MarkdownMathException ex) when (ex.Math is not null)
            {
                // The span of the formula is in the text of the cell
                throw new MarkdownMathException(ex.Message, ex.Math, ex.MathPosition, cell.MapSpan(ex.FormulaSpan), ex);
            }
            finally
            {
                // The footnotes of the document, which the references of the cells are numbered with, are found once
                _footnotes ??= writer._footnotes;
            }

            _output.Append(writer.Written);
        }

        // A cell whose content is a paragraph has no <p>. The other blocks start on a new line after <td>, except a paragraph, a heading,
        // a thematic break and HTML.
        private void WriteAsCell()
        {
            CollectAttributes();
            _mainNodeAttributes = _nodeAttributes;
            var root = _document.Root!;
            var red = _hasNodeRenderers ? _document.Syntax : null;
            if (FindFirstBlock(root, out var first, out var index, out var position, out var isOnlyBlock))
            {
                if (isOnlyBlock && first.RawKind == (int)SyntaxKind.Paragraph && GetAttributes(first, position) is not { IsAttributesParagraph: true })
                {
                    WriteUnwrappedParagraph(first, position, GetRedChild(red, root.GetSlot(0)!, index));
                    return;
                }

                if (first.RawKind is not ((int)SyntaxKind.Paragraph or (int)SyntaxKind.AtxHeading or (int)SyntaxKind.SetextHeading or (int)SyntaxKind.ThematicBreak or (int)SyntaxKind.HtmlBlock))
                {
                    _output.Append('\n');
                }
            }

            WriteBlocks(root, position: 0, red);
        }

        private static bool FindFirstBlock(GreenNode container, [NotNullWhen(true)] out GreenNode? first, out int index, out int position, out bool isOnlyBlock)
        {
            first = null;
            index = 0;
            position = 0;
            isOnlyBlock = true;
            if (container.GetSlot(0) is { } slot)
            {
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    var child = GetChild(slot, i);
                    if (IsBlock(child))
                    {
                        if (first is not null)
                        {
                            isOnlyBlock = false;
                            break;
                        }

                        first = child;
                        index = i;
                    }
                    else if (first is null)
                    {
                        position += child.FullWidth;
                    }
                }
            }

            return first is not null;
        }
    }
}
