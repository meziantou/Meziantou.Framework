using System.Globalization;
using Meziantou.Framework.Markdown.Parsing;
using Meziantou.Framework.Markdown.Syntax.InternalSyntax;
using static Meziantou.Framework.Markdown.MarkdownGreenDocument;
using GreenNode = Meziantou.Framework.Language.InternalSyntax.GreenNode;

namespace Meziantou.Framework.Markdown;

internal static partial class MarkdownGreenHtmlRenderer
{
    internal sealed partial class GreenWriter
    {
        // The footnotes and their numbers, found for the first reference that is written, or for the list of the footnotes
        private Footnotes? _footnotes;

        // The footnote whose blocks are written, and the position of the last one when it is a paragraph, which the links back to the
        // references end, or -1
        private Footnote? _writtenFootnote;
        private int _backLinksPosition = -1;
        private MarkdownGreenDocument? _backLinksDocument;

        // A footnote that a reference refers to, and the numbers of its references
        private sealed class Footnote(GreenNode node, int position, int number)
        {
            public GreenNode Node { get; } = node;

            public int Position { get; } = position;

            /// <summary>Gets the number of the footnote: the footnotes are in the order of their first reference.</summary>
            public int Number { get; } = number;

            public int ReferenceCount { get; set; }

            /// <summary>Gets or sets the number of the first reference: the references are numbered footnote by footnote.</summary>
            public int FirstReferenceNumber { get; set; }
        }

        private sealed class Footnotes(MarkdownGreenDocument document)
        {
            /// <summary>Gets the document of the footnotes.</summary>
            public MarkdownGreenDocument Document => document;

            private readonly Dictionary<int, Footnote> _footnotesByPosition = [];
            private readonly Dictionary<(MarkdownGreenDocument Document, int Position), (Footnote Footnote, int Index)> _references = [];

            /// <summary>Gets the footnotes that are referred to, in the order of their first reference.</summary>
            public List<Footnote> Items { get; } = [];

            public bool Contains(int footnotePosition) => _footnotesByPosition.ContainsKey(footnotePosition);

            public bool TryGetReference(MarkdownGreenDocument document, int position, out (Footnote Footnote, int Index) reference) => _references.TryGetValue((document, position), out reference);

            public void AddReference(MarkdownGreenDocument document, int position, GreenNode footnoteNode, int footnotePosition)
            {
                if (!_footnotesByPosition.TryGetValue(footnotePosition, out var footnote))
                {
                    footnote = new Footnote(footnoteNode, footnotePosition, Items.Count + 1);
                    _footnotesByPosition.Add(footnotePosition, footnote);
                    Items.Add(footnote);
                }

                if (_references.TryAdd((document, position), (footnote, footnote.ReferenceCount)))
                {
                    footnote.ReferenceCount++;
                }
            }

            public void NumberReferences()
            {
                var number = 1;
                foreach (var footnote in Items)
                {
                    footnote.FirstReferenceNumber = number;
                    number += footnote.ReferenceCount;
                }
            }
        }

        // The references of the content of a cell of a grid table are numbered with the ones of the document of the table. The content of
        // a cell rendered alone can be a tree made from an edit of it, whose references are not in the document.
        private Footnotes GetFootnotes()
        {
            if (_footnotes is { } footnotes)
            {
                return footnotes;
            }

            var document = GetOutermostDocument(_document);
            footnotes = new Footnotes(document);
            var definitions = GetFootnoteDefinitions(document);
            if (definitions.Count > 0)
            {
                var nodeInTableCell = _nodeInTableCell;
                _nodeInTableCell = false;
                AddFootnoteReferences(document, definitions, footnotes);
                if (document != _document && _document.Root is { } root)
                {
                    AddFootnoteReferences(_document, root, position: 0, definitions, footnotes);
                }

                _nodeInTableCell = nodeInTableCell;
                footnotes.NumberReferences();
            }

            _footnotes = footnotes;
            return footnotes;
        }

        private static MarkdownGreenDocument GetOutermostDocument(MarkdownGreenDocument document)
        {
            while (document.Container is { } container)
            {
                document = container;
            }

            return document;
        }

        // The first definition of each label: only the blocks of the document can be definitions
        private static Dictionary<string, MarkdownGreenFootnoteDefinition> GetFootnoteDefinitions(MarkdownGreenDocument document)
        {
            if (document.FootnoteDefinitions is { } existing)
            {
                return existing;
            }

            var definitions = new Dictionary<string, MarkdownGreenFootnoteDefinition>(StringComparer.Ordinal);
            if (document.Root is { } root && (root.RareKinds & MarkdownRareKinds.Footnote) != MarkdownRareKinds.None && root.GetSlot(0) is { } slot)
            {
                var position = 0;
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    var child = GetChild(slot, i);
                    if (child.RawKind == (int)SyntaxKind.FootnoteDefinition)
                    {
                        definitions.TryAdd(Scanners.NormalizeLabel(FindDirectToken(child, SyntaxKind.FootnoteLabelToken)?.Text ?? ""), new MarkdownGreenFootnoteDefinition(child, position));
                    }

                    position += child.FullWidth;
                }
            }

            document.FootnoteDefinitions = definitions;
            return definitions;
        }

        // The references of a document, in the order of the text, except that the footnotes are read where the first one is
        private void AddFootnoteReferences(MarkdownGreenDocument document, Dictionary<string, MarkdownGreenFootnoteDefinition> definitions, Footnotes footnotes)
        {
            if (document.Root?.GetSlot(0) is not { } slot)
            {
                return;
            }

            var footnotesRead = false;
            var position = 0;
            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                var child = GetChild(slot, i);
                if (child.RawKind != (int)SyntaxKind.FootnoteDefinition)
                {
                    AddFootnoteReferences(document, child, position, definitions, footnotes);
                }
                else if (!footnotesRead)
                {
                    var footnotePosition = position;
                    for (var j = i; j < count; j++)
                    {
                        var footnote = GetChild(slot, j);
                        if (footnote.RawKind == (int)SyntaxKind.FootnoteDefinition)
                        {
                            AddFootnoteReferences(document, footnote, footnotePosition, definitions, footnotes);
                        }

                        footnotePosition += footnote.FullWidth;
                    }

                    footnotesRead = true;
                }

                position += child.FullWidth;
            }
        }

        private void AddFootnoteReferences(MarkdownGreenDocument document, GreenNode node, int position, Dictionary<string, MarkdownGreenFootnoteDefinition> definitions, Footnotes footnotes)
        {
            // Only the nodes that have footnotes or grid tables, whose cells can have references, are read
            if (node is not MarkdownNode markdownNode || (MarkdownNode.GetRareKindsOfNode(markdownNode) & (MarkdownRareKinds.Footnote | MarkdownRareKinds.GridTable)) == MarkdownRareKinds.None)
            {
                return;
            }

            if (node.RawKind == (int)SyntaxKind.FootnoteReference && definitions.TryGetValue(Scanners.NormalizeLabel(ReadFootnoteLabel(node)), out var definition))
            {
                footnotes.AddReference(document, position, definition.Node, definition.Position);
            }

            if (node.RawKind == (int)SyntaxKind.GridTable)
            {
                // The references in the cells are read where the table is
                foreach (var cell in GetCellDocuments(document, node, position))
                {
                    if (cell.Root is { } root)
                    {
                        AddFootnoteReferences(cell, root, position: 0, definitions, footnotes);
                    }
                }

                return;
            }

            if (node.GetSlot(0) is not { } slot)
            {
                return;
            }

            var nodeInTableCell = _nodeInTableCell;
            _nodeInTableCell |= node.RawKind == (int)SyntaxKind.Table;
            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                var child = GetChild(slot, i);
                AddFootnoteReferences(document, child, position, definitions, footnotes);
                position += child.FullWidth;
            }

            _nodeInTableCell = nodeInTableCell;
        }

        // The label of a reference: its token, or the text between the brackets
        private string ReadFootnoteLabel(GreenNode reference)
        {
            if (reference.GetSlot(0) is not { IsList: true } slot)
            {
                return "";
            }

            if (FindDirectToken(reference, SyntaxKind.LinkLabelToken) is not null)
            {
                return GetTokensText(slot, 0, slot.SlotCount, SyntaxKind.LinkLabelToken);
            }

            var builder = Scratch;
            builder.Clear();
            for (var i = 1; i < slot.SlotCount; i++)
            {
                var child = slot.GetSlot(i)!;
                if (child.RawKind == (int)SyntaxKind.CloseBracketToken)
                {
                    break;
                }

                AppendAllDescendantTokenTexts(child, builder);
            }

            return builder.ToString();
        }

        private void WriteFootnoteReference(int position)
        {
            if (!GetFootnotes().TryGetReference(_document, position, out var reference))
            {
                return;
            }

            _markup.Append("<a id=\"");
            AppendPrefixedId("fnref:", reference.Footnote.FirstReferenceNumber + reference.Index);
            _markup.Append("\" href=\"#");
            AppendPrefixedId("fn:", reference.Footnote.Number);
            _markup.Append("\" class=\"footnote-ref\"><sup>");
            _output.Append(reference.Footnote.Number);
            _markup.Append("</sup></a>");
        }

        private void AppendPrefixedId(string id, int number)
        {
            AppendPrefixedId(id);
            _markup.Append(number);
        }

        // A document with footnotes has the list of the footnotes, even when none is referred to
        private void WriteFootnotes()
        {
            if (_document.Root is not { } root || (root.RareKinds & MarkdownRareKinds.Footnote) == MarkdownRareKinds.None || !_document.Options.Extensions.HasFlag(MarkdownExtensions.Footnotes) || GetFootnoteDefinitions(_document).Count == 0)
            {
                return;
            }

            var footnotes = GetFootnotes();

            // The footnotes are the ones of another document when a node renderer wrote a reference of this document first
            var surroundings = GetSurroundings();
            SetDocument(footnotes.Document);
            Cr();
            _markup.Append("<div class=\"footnotes\">\n<hr />\n<ol>\n");
            foreach (var footnote in footnotes.Items)
            {
                _markup.Append("<li id=\"");
                AppendPrefixedId("fn:", footnote.Number);
                _markup.Append("\">\n");

                // The links back to the references end the last paragraph, or a paragraph of their own
                _writtenFootnote = footnote;
                _backLinksPosition = GetLastBlockIfParagraph(footnote.Node, footnote.Position);
                _backLinksDocument = footnotes.Document;
                WriteBlocks(footnote.Node, footnote.Position, _hasNodeRenderers ? GetRedNode(footnotes.Document, footnote.Node, footnote.Position) : null);
                if (_backLinksPosition < 0)
                {
                    Cr();
                    _markup.Append("<p>");
                    AppendFootnoteBackLinks();
                    _markup.Append("</p>");
                }

                Cr();
                _markup.Append("</li>\n");
            }

            _backLinksPosition = -1;
            _markup.Append("</ol>\n</div>\n");
            SetSurroundings(surroundings);
            if (_writesUnreferencedFootnotes)
            {
                WriteUnreferencedFootnotes(root, footnotes);
            }
        }

        // The content of the footnotes that are not referred to, after the list of the footnotes
        private void WriteUnreferencedFootnotes(GreenNode root, Footnotes footnotes)
        {
            var slot = root.GetSlot(0)!;
            var position = 0;
            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                var child = GetChild(slot, i);
                if (child.RawKind == (int)SyntaxKind.FootnoteDefinition && !footnotes.Contains(position))
                {
                    _markup.Append("<template>\n");
                    WriteBlocks(child, position, _hasNodeRenderers ? GetRedNode(_document, child, position) : null);
                    Cr();
                    _markup.Append("</template>\n");
                }

                position += child.FullWidth;
            }
        }

        // The position of the last block of a footnote when it is a paragraph, or -1
        private static int GetLastBlockIfParagraph(GreenNode footnote, int position)
        {
            if (footnote.GetSlot(0) is { } slot)
            {
                var end = position + footnote.FullWidth;
                for (var i = (slot.IsList ? slot.SlotCount : 1) - 1; i >= 0; i--)
                {
                    var child = GetChild(slot, i);
                    end -= child.FullWidth;
                    if (IsBlock(child))
                    {
                        return child.RawKind == (int)SyntaxKind.Paragraph ? end : -1;
                    }
                }
            }

            return -1;
        }

        private bool EndsWithBackLinks(int position) => position == _backLinksPosition && ReferenceEquals(_document, _backLinksDocument);

        private void AppendFootnoteBackLinks()
        {
            // The links are written once
            if (_writtenFootnote is not { } footnote)
            {
                return;
            }

            _writtenFootnote = null;
            for (var i = 0; i < footnote.ReferenceCount; i++)
            {
                _markup.Append("<a href=\"#");
                AppendPrefixedId("fnref:", footnote.FirstReferenceNumber + i);
                _markup.Append("\" class=\"footnote-back-ref\">&#8617;</a>");
            }
        }
    }
}
