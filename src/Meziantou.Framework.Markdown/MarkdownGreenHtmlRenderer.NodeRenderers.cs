using System.Runtime.InteropServices;
using Meziantou.Framework.Language;
using GreenNode = Meziantou.Framework.Language.InternalSyntax.GreenNode;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Markdown;

internal static partial class MarkdownGreenHtmlRenderer
{
    // The node renderers of the options. The writer goes down the green nodes and the syntax nodes together, only when there is a node
    // renderer: each block and each inline is offered to the renderers. A renderer can write any node, of this document or not, with
    // MarkdownHtmlWriter: what the writer knows of the nodes around a node, which it computes on its way down, is then read from the
    // ancestors of the node.
    internal sealed partial class GreenWriter : INodeWriter
    {
        // The document of the nodes that are in no document
        private static readonly MarkdownGreenDocument NoDocument = MarkdownSyntaxTree.ParseText("").GetRoot().GreenDocument;

        private readonly bool _hasNodeRenderers;

        // The document that is rendered, and the attributes of its nodes. A node of another document has no attributes.
        private readonly MarkdownGreenDocument _mainDocument;
        private Dictionary<MarkdownGreenDocument.MarkdownGreenNodeKey, NodeAttributes>? _mainNodeAttributes;

        // The writer that the renderers write with, created for the first node they are offered
        private MarkdownHtmlWriter? _nodeWriter;

        // The node that the renderers are offered: what the writer knows of the nodes around it is up to date
        private MarkdownSyntaxNode? _offeredNode;

        // The node that WriteDefault writes: it is not offered to the renderers again. And the last node that it wrote, whose state of
        // the blocks around it is the one of the built-in rendering.
        private MarkdownSyntaxNode? _defaultNode;
        private MarkdownSyntaxNode? _lastDefaultNode;
        private int _lastDefaultEnd;

        // The paragraph that is the only block of a grid cell or of a definition, which is written without <p>: the renderers can
        // write it, and its default rendering is its inlines
        private MarkdownSyntaxNode? _unwrappedParagraph;

        // The fields that the ancestors of a node give
        [StructLayout(LayoutKind.Auto)]
        private readonly record struct Surroundings(MarkdownGreenDocument Document, bool InTightList, bool InFooter, bool IsFirstBlock, int BlockQuoteDepth, bool NodeInTableCell);

        private Surroundings GetSurroundings() => new(_document, _inTightList, _inFooter, _isFirstBlock, _blockQuoteDepth, _nodeInTableCell);

        private void SetSurroundings(Surroundings surroundings)
        {
            SetDocument(surroundings.Document);
            _inTightList = surroundings.InTightList;
            _inFooter = surroundings.InFooter;
            _isFirstBlock = surroundings.IsFirstBlock;
            _blockQuoteDepth = surroundings.BlockQuoteDepth;
            _nodeInTableCell = surroundings.NodeInTableCell;
        }

        private void SetDocument(MarkdownGreenDocument document)
        {
            if (!ReferenceEquals(_document, document))
            {
                _document = document;
                _nodeAttributes = ReferenceEquals(document, _mainDocument) ? _mainNodeAttributes : null;
                _headingIndex = 0;
            }
        }

        private void ReadSurroundings(MarkdownSyntaxNode node)
        {
            if (!ReferenceEquals(node, _offeredNode))
            {
                ReadSurroundingsOfChildren((MarkdownSyntaxNode?)node.Parent);
                if (node is MarkdownBlockSyntax block)
                {
                    // The container whose tightness the paragraphs of a block follow: the paragraphs of a tight list have no <p>, as the
                    // ones of its custom containers. The paragraphs of a definition do not follow the list around it.
                    var container = block.Parent;
                    while (container is MarkdownCustomContainerSyntax or MarkdownFigureSyntax)
                    {
                        container = container.Parent;
                    }

                    _inTightList = container is MarkdownListItemSyntax { Parent: MarkdownListSyntax { IsTight: true } };
                    _inFooter = container is MarkdownFooterSyntax;
                }
            }

            // The blocks that a renderer wrote before the node changed it
            if (node is MarkdownDefinitionListSyntax list)
            {
                _isFirstBlock = IsFirstBlock(list);
            }
        }

        // The surroundings that do not depend on the kind of the node. The ones of the children of the node that is offered are its own.
        private void ReadSurroundingsOfChildren(MarkdownSyntaxNode? parent)
        {
            if (parent is not null && ReferenceEquals(parent, _offeredNode))
            {
                if (parent is MarkdownBlockQuoteSyntax or MarkdownAlertSyntax)
                {
                    _blockQuoteDepth++;
                }

                return;
            }

            var document = NoDocument;
            var blockQuoteDepth = 0;
            var nodeInTableCell = false;
            for (SyntaxNode? ancestor = parent; ancestor is not null; ancestor = ancestor.Parent)
            {
                switch (ancestor)
                {
                    case MarkdownBlockQuoteSyntax or MarkdownAlertSyntax:
                        blockQuoteDepth++;
                        break;

                    case MarkdownTableCellSyntax { Parent.Parent: MarkdownTableSyntax { IsPipeTable: false } }:
                        nodeInTableCell = true;
                        break;

                    case MarkdownDocumentSyntax syntax:
                        document = syntax.GreenDocument;
                        break;
                }
            }

            SetDocument(document);
            _blockQuoteDepth = blockQuoteDepth;
            _nodeInTableCell = nodeInTableCell;
        }

        // The blocks of a definition are first when the definition list is
        private static bool IsFirstBlock(MarkdownBlockSyntax block) => block.Parent switch
        {
            MarkdownDefinitionItemSyntax { Parent: MarkdownDefinitionListSyntax list } => IsFirstBlock(list),
            { } parent => parent.ChildNodes().FirstOrDefault(node => node is MarkdownBlockSyntax) == block,
            _ => true,
        };

        // What comes before a block, and the renderers. Returns whether the block is written.
        private bool TryWriteSpecialBlock(GreenNode block, int position, MarkdownSyntaxNode? red)
        {
            var attributes = _nodeAttributes is null ? null : GetAttributes(block, position);

            // WriteDefault writes the block that a renderer is writing: its anchor is written, and the renderers declined it
            if (red is not null && ReferenceEquals(_defaultNode, red))
            {
                _defaultNode = null;
            }
            else
            {
                if (attributes?.PragmaAnchor is { } anchor && !HasPragmaAnchorInside(block))
                {
                    Cr();
                    AppendPragmaAnchor(anchor);
                    _markup.Append('\n');
                }

                if (red is not null && attributes is not { IsAttributesParagraph: true } && TryWriteBlockWithNodeRenderers(position, red))
                {
                    return true;
                }
            }

            if (attributes is { IsAttributesParagraph: true })
            {
                // The attributes are for the next block
                return true;
            }

            if (red is not null && ReferenceEquals(_unwrappedParagraph, red))
            {
                WriteInlines(block, position, red);
                return true;
            }

            return false;
        }

        private bool TryWriteBlockWithNodeRenderers(int position, MarkdownSyntaxNode block)
        {
            var start = _output.Length;
            _lastDefaultNode = null;
            if (!TryWriteWithNodeRenderers(block))
            {
                return false;
            }

            // A block that the renderer wrote with WriteDefault, and nothing after, updated the state itself, and a block that wrote
            // nothing leaves the next block first in its container
            if (_output.Length != start && !(ReferenceEquals(_lastDefaultNode, block) && _lastDefaultEnd == _output.Length))
            {
                _firstInContainer = false;
            }

            if (block is MarkdownParagraphSyntax)
            {
                // The checkbox of a task list item starts its first paragraph: it starts what the renderer wrote
                if (_pendingCheckbox is not null)
                {
                    if (start < _output.Length && _output.AsSpan()[start] == '\n')
                    {
                        start++;
                    }

                    _output.Insert(start, _pendingCheckbox);
                    _pendingCheckbox = null;
                }

                // The links back to the references of a footnote end its last paragraph, or a paragraph of their own, unless the
                // renderer wrote the paragraph with WriteDefault, which wrote them
                if (_writtenFootnote is not null && EndsWithBackLinks(position))
                {
                    Cr();
                    _markup.Append("<p>");
                    AppendFootnoteBackLinks();
                    _markup.Append("</p>");
                    Cr();
                }
            }

            return true;
        }

        // Returns whether the inline is written
        private bool TryWriteInlineWithNodeRenderers(MarkdownSyntaxNode inline)
        {
            if (inline is not MarkdownInlineSyntax)
            {
                // The children that a renderer writes as inlines can be blocks
                return true;
            }

            if (ReferenceEquals(_defaultNode, inline))
            {
                _defaultNode = null;
                return false;
            }

            return TryWriteWithNodeRenderers(inline);
        }

        private bool TryWriteWithNodeRenderers(MarkdownSyntaxNode node)
        {
            var writer = _nodeWriter ??= new MarkdownHtmlWriter(this);
            var previous = _offeredNode;
            _offeredNode = node;
            try
            {
                foreach (var renderer in _rendererOptions.NodeRenderers)
                {
                    if (renderer.TryWrite(node, writer))
                    {
                        return true;
                    }
                }

                return false;
            }
            finally
            {
                _offeredNode = previous;
            }
        }

        // A paragraph that is written without <p>
        private void WriteUnwrappedParagraph(GreenNode paragraph, int position, MarkdownSyntaxNode? red)
        {
            if (red is null || !TryWriteUnwrappedParagraphWithNodeRenderers(red))
            {
                WriteInlines(paragraph, position, red);
            }
        }

        private bool TryWriteUnwrappedParagraphWithNodeRenderers(MarkdownSyntaxNode paragraph)
        {
            var previous = _unwrappedParagraph;
            _unwrappedParagraph = paragraph;
            try
            {
                return TryWriteWithNodeRenderers(paragraph);
            }
            finally
            {
                _unwrappedParagraph = previous;
            }
        }

        MarkdownHtmlRendererOptions INodeWriter.RendererOptions => _rendererOptions;

        bool INodeWriter.PlainText => _plainText;

        void INodeWriter.AppendEscaped(ReadOnlySpan<char> text) => AppendEscaped(text);

        void INodeWriter.AppendMarkup(ReadOnlySpan<char> html) => _markup.Append(html);

        void INodeWriter.AppendAttributeValue(ReadOnlySpan<char> value) => AppendAttributeEscaped(value);

        void INodeWriter.AppendUrl(string url) => AppendNormalizedUrl(url);

        void INodeWriter.EnsureNewLine() => Cr();

        void INodeWriter.AppendNodeAttributes(MarkdownSyntaxNode node, string? classes)
        {
            // The most common node is the one that is offered: its document is known
            var isInMainDocument = ReferenceEquals(node, _offeredNode) ? ReferenceEquals(_document, _mainDocument) : ReferenceEquals(node.FirstAncestorOrSelf<MarkdownDocumentSyntax>()?.GreenDocument, _mainDocument);
            var attributes = isInMainDocument ? _mainNodeAttributes?.GetValueOrDefault(new MarkdownGreenDocument.MarkdownGreenNodeKey(node.Green, node.Position)) : null;
            AppendAttributes(attributes, trailingClasses: classes, hasTrailingClasses: classes is not null);
        }

        void INodeWriter.WriteBlock(MarkdownBlockSyntax block)
        {
            var surroundings = GetSurroundings();
            try
            {
                ReadSurroundings(block);
                WriteBlock(block.Green, block.Position, block);
            }
            finally
            {
                SetSurroundings(surroundings);
            }
        }

        void INodeWriter.WriteDefault(MarkdownSyntaxNode node)
        {
            var surroundings = GetSurroundings();
            var previous = _defaultNode;
            _defaultNode = node;
            try
            {
                ReadSurroundings(node);
                if (node is MarkdownBlockSyntax)
                {
                    WriteBlock(node.Green, node.Position, node);
                }
                else
                {
                    WriteInline(node.Green, node.Position, node);
                }
            }
            finally
            {
                SetSurroundings(surroundings);
                _defaultNode = previous;
                _lastDefaultNode = node;
                _lastDefaultEnd = _output.Length;
            }
        }

        void INodeWriter.WriteInlineSequence(IEnumerable<SyntaxNodeOrToken> inlines)
        {
            var surroundings = GetSurroundings();
            try
            {
                if (inlines is ChildSyntaxList list)
                {
                    if (list.Node is MarkdownSyntaxNode parent)
                    {
                        ReadSurroundingsOfChildren(parent);
                        WriteChildren(parent);
                    }

                    return;
                }

                MarkdownSyntaxNode? currentParent = null;
                foreach (var child in inlines)
                {
                    var parent = (MarkdownSyntaxNode?)child.Parent;
                    if (parent is null || !ReferenceEquals(parent, currentParent))
                    {
                        SetSurroundings(surroundings);
                        ReadSurroundingsOfChildren(parent);
                        currentParent = parent;
                    }

                    if (child.AsNode() is MarkdownInlineSyntax inline)
                    {
                        if (inline is not MarkdownGenericAttributesSyntax)
                        {
                            WriteInline(inline.Green, inline.Position, inline);
                        }
                    }
                    else if (child.AsToken() is { Node: GreenToken token } redToken)
                    {
                        WriteToken(token, redToken.Position);
                    }
                }
            }
            finally
            {
                SetSurroundings(surroundings);
            }
        }

        // The children of a node, whatever they are. As in WriteInlineList, a line break that ends the text is not written.
        private void WriteChildren(MarkdownSyntaxNode parent)
        {
            if (parent.Green.GetSlot(0) is not { } slot)
            {
                return;
            }

            var position = parent.Position;
            GreenToken? pendingLineBreak = null;
            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                var child = GetChild(slot, i);
                if (child.RawKind != (int)SyntaxKind.GenericAttributes)
                {
                    if (pendingLineBreak is not null)
                    {
                        WriteToken(pendingLineBreak, position);
                        pendingLineBreak = null;
                    }

                    if (child is not GreenToken token)
                    {
                        WriteInline(child, position, GetRedChild(parent, slot, i));
                    }
                    else if (IsTrailingLineBreak(token.RawKind))
                    {
                        pendingLineBreak = token;
                    }
                    else
                    {
                        WriteToken(token, position);
                    }
                }

                position += child.FullWidth;
            }
        }

        // The block of a syntax extension that no renderer writes: its lines in <pre><code>, its blocks, or its text and its inlines in
        // <p>, without its markers and its info. The text of a line starts on a new line.
        private void WriteExtensionBlock(GreenNode extension, int position, MarkdownSyntaxNode? red)
        {
            // As a code block, which starts on a new line even as the first block of a container
            if (FindDirectToken(extension, SyntaxKind.ExtensionLineToken) is not null)
            {
                Cr();
                _markup.Append("<pre><code");
                AppendAttributes(GetAttributes(extension, position));
                _markup.Append('>');
                AppendLines(extension, SyntaxKind.ExtensionLineToken);
                _markup.Append("</code></pre>");
                Cr();
                return;
            }

            if (GetFirstDirectToken(extension) is { RawKind: (int)SyntaxKind.ExtensionFenceToken })
            {
                var inTightList = _inTightList;
                var inFooter = _inFooter;
                _inTightList = false;
                _inFooter = false;
                WriteBlocks(extension, position, red);
                _inTightList = inTightList;
                _inFooter = inFooter;
                return;
            }

            // As a paragraph: no <p> in a tight list
            if (_inTightList || _inFooter)
            {
                _firstInContainer = false;
            }
            else
            {
                CrUnlessFirstInContainer(paragraph: true);
                AppendTag("<p>", extension, position);
            }

            WriteExtensionInlines(extension, position, red);
            if (_inFooter)
            {
                _firstInContainer = true;
            }
            else if (!_inTightList)
            {
                _markup.Append("</p>");
                Cr();
            }
        }

        private void WriteExtensionInlines(GreenNode extension, int position, MarkdownSyntaxNode? red)
        {
            if (extension.GetSlot(0) is not { } slot)
            {
                return;
            }

            GreenNode? previous = null;
            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                var child = GetChild(slot, i);
                if (!IsBlockSyntax((SyntaxKind)child.RawKind) && child.RawKind is not ((int)SyntaxKind.ExtensionFenceToken or (int)SyntaxKind.ExtensionMarkerToken or (int)SyntaxKind.InfoStringToken))
                {
                    if (previous is not null && EndsLine(previous))
                    {
                        _output.Append('\n');
                    }

                    if (child is GreenToken token)
                    {
                        WriteToken(token, position);
                    }
                    else if (child.RawKind != (int)SyntaxKind.GenericAttributes)
                    {
                        WriteInline(child, position, GetRedChild(red, slot, i));
                    }

                    previous = child;
                }

                position += child.FullWidth;
            }
        }

        // Whether the trailing trivia of a node ends its line
        private static bool EndsLine(GreenNode node)
        {
            while (node is not GreenToken)
            {
                GreenNode? last = null;
                for (var i = node.SlotCount - 1; i >= 0 && last is null; i--)
                {
                    last = node.GetSlot(i) is { ContainsToken: true } child ? child : null;
                }

                if (last is null)
                {
                    return false;
                }

                node = last;
            }

            return ((GreenToken)node).TrailingTrivia is { } trivia && IsLineEnd(trivia);

            static bool IsLineEnd(GreenNode trivia)
            {
                if (!trivia.IsList)
                {
                    return trivia.RawKind == (int)SyntaxKind.EndOfLineTrivia;
                }

                for (var i = 0; i < trivia.SlotCount; i++)
                {
                    if (trivia.GetSlot(i) is { RawKind: (int)SyntaxKind.EndOfLineTrivia })
                    {
                        return true;
                    }
                }

                return false;
            }
        }
    }
}
