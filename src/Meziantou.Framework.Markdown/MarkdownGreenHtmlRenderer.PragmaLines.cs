using System.Globalization;
using Meziantou.Framework.Language;
using static Meziantou.Framework.Markdown.MarkdownGreenDocument;
using GreenNode = Meziantou.Framework.Language.InternalSyntax.GreenNode;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Markdown;

internal static partial class MarkdownGreenHtmlRenderer
{
    internal sealed partial class GreenWriter
    {
        // The id of the pragma line N is pragma-line-N. It goes to the first block of each line, the outermost one, or to an anchor
        // when the block has another id. The ids are found before the document is written.
        private void CollectPragmaLines()
        {
            if (_document.Root is { } root)
            {
                new PragmaLinesCollector(this, _document.Syntax.SyntaxTree!.GetText()).Visit(root, position: 0);
            }
        }

        private static string GetPragmaLineId(int line) => "pragma-line-" + line.ToString(CultureInfo.InvariantCulture);

        private sealed class PragmaLinesCollector(GreenWriter writer, SourceText source)
        {
            private readonly HashSet<int> _lines = [];
            private string? _text;

            public void Visit(GreenNode container, int position)
            {
                if (container.GetSlot(0) is not { } slot)
                {
                    return;
                }

                // The link reference definitions that are on the lines just before the next block
                var definitionsStart = -1;
                var definitionsEnd = -1;
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    var child = GetChild(slot, i);
                    if (!child.IsToken)
                    {
                        var kind = (SyntaxKind)child.RawKind;
                        var start = position + child.GetLeadingTriviaWidth();
                        var isAfterDefinitions = definitionsEnd >= 0 && kind is SyntaxKind.LinkReferenceDefinition or SyntaxKind.Paragraph && AreOnAdjacentLines(definitionsEnd, start);
                        if (kind == SyntaxKind.LinkReferenceDefinition)
                        {
                            definitionsStart = isAfterDefinitions ? definitionsStart : start;
                            definitionsEnd = position + child.FullWidth - child.GetTrailingTriviaWidth();
                        }
                        else
                        {
                            VisitBlock(child, kind, position, isAfterDefinitions ? definitionsStart : GetStart(child, kind, position));
                            definitionsEnd = -1;
                        }
                    }

                    position += child.FullWidth;
                }
            }

            private void VisitBlock(GreenNode block, SyntaxKind kind, int position, int start)
            {
                if (IsBlockSyntax(kind) && kind is not (SyntaxKind.HtmlBlock or SyntaxKind.FootnoteDefinition or SyntaxKind.FrontMatter or SyntaxKind.AbbreviationDefinition))
                {
                    Add(block, position, start);
                }

                if (kind is SyntaxKind.Table or SyntaxKind.PipeTable)
                {
                    AddRows(block, position);
                }
                else if (kind == SyntaxKind.GridTable)
                {
                    AddGridParts(block, position);
                }
                else if (IsBlockContainer(kind))
                {
                    Visit(block, position);
                }
            }

            private void AddRows(GreenNode table, int position)
            {
                if (table.GetSlot(0) is { } slot)
                {
                    var count = slot.IsList ? slot.SlotCount : 1;
                    for (var i = 0; i < count; i++)
                    {
                        var child = GetChild(slot, i);
                        if (child.RawKind is (int)SyntaxKind.TableHeaderRow or (int)SyntaxKind.TableRow)
                        {
                            Add(child, position, position + child.GetLeadingTriviaWidth());
                        }

                        position += child.FullWidth;
                    }
                }
            }

            private void AddGridParts(GreenNode node, int position)
            {
                var table = GetGridTable(writer._document, node, position);
                var firstLine = source.GetLine(table.SpanStart).LineNumber;
                foreach (var row in table.Rows)
                {
                    AddGridPart(row, row.LineIndex);
                    foreach (var cell in row.Cells)
                    {
                        AddGridPart(cell, cell.LineIndex);
                    }
                }

                void AddGridPart(object part, int lineIndex)
                {
                    if (lineIndex >= 0 && _lines.Add(firstLine + lineIndex))
                    {
                        (writer._pragmaGridParts ??= [])[part] = GetPragmaLineId(firstLine + lineIndex);
                    }
                }
            }

            // The start of a setext heading is its underline, and the one of a definition is its marker
            private static int GetStart(GreenNode block, SyntaxKind kind, int position)
            {
                if (kind is not (SyntaxKind.SetextHeading or SyntaxKind.DefinitionItem) || block.GetSlot(0) is not { IsList: true } slot)
                {
                    return position + block.GetLeadingTriviaWidth();
                }

                if (kind == SyntaxKind.SetextHeading)
                {
                    return position + slot.GetSlotOffset(slot.SlotCount - 1) + slot.GetSlot(slot.SlotCount - 1)!.GetLeadingTriviaWidth();
                }

                for (var i = 0; i < slot.SlotCount; i++)
                {
                    if (slot.GetSlot(i) is GreenToken { RawKind: (int)SyntaxKind.DefinitionMarkerToken } marker)
                    {
                        return position + slot.GetSlotOffset(i) + marker.GetLeadingTriviaWidth();
                    }
                }

                return position + block.GetLeadingTriviaWidth();
            }

            private bool AreOnAdjacentLines(int end, int start)
            {
                _text ??= source.ToString();
                return _text.AsSpan(end, start - end).Count('\n') <= 1;
            }

            private void Add(GreenNode node, int position, int start)
            {
                if (writer.GetAttributes(node, position) is { IsAttributesParagraph: true })
                {
                    return;
                }

                var line = source.GetLine(start).LineNumber;
                if (!_lines.Add(line))
                {
                    return;
                }

                var attributes = writer.GetOrAddAttributes(new MarkdownGreenNodeKey(node, position));
                if (attributes.Id is null && !(writer._autoIdentifiers && node.RawKind is (int)SyntaxKind.AtxHeading or (int)SyntaxKind.SetextHeading && writer.GetHeadingId(position) is not null))
                {
                    attributes.PragmaId = GetPragmaLineId(line);
                }
                else
                {
                    attributes.PragmaAnchor = GetPragmaLineId(line);
                }
            }
        }

        // The anchor of a heading that has inlines is at their start, and the one of another block is before it
        private static bool HasPragmaAnchorInside(GreenNode block)
        {
            if (block.RawKind is (int)SyntaxKind.AtxHeading or (int)SyntaxKind.SetextHeading && block.GetSlot(0) is { } slot)
            {
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    if ((SyntaxKind)GetChild(slot, i).RawKind is not (SyntaxKind.AtxHeadingMarkerToken or SyntaxKind.AtxHeadingClosingSequenceToken or SyntaxKind.SetextHeadingUnderlineToken or SyntaxKind.GenericAttributes))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void AppendPragmaAnchor(string id) => _markup.Append("<a id=\"").Append(id).Append("\"></a>");

        // What comes before a block. Returns whether the block is not written.
        private bool TryWriteSpecialBlock(GreenNode block, int position)
        {
            if (GetAttributes(block, position) is not { } attributes)
            {
                return false;
            }

            if (attributes.PragmaAnchor is { } anchor && !HasPragmaAnchorInside(block))
            {
                Cr();
                AppendPragmaAnchor(anchor);
                _markup.Append('\n');
            }

            // The attributes are for the next block
            return attributes.IsAttributesParagraph;
        }
    }
}
