using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Meziantou.Framework.Language.InternalSyntax;
using Meziantou.Framework.Markdown.Mathematics;
using Meziantou.Framework.Markdown.Parsing;
using Meziantou.Framework.Markdown.Syntax.InternalSyntax;
using static Meziantou.Framework.Markdown.MarkdownGreenDocument;
using GreenNode = Meziantou.Framework.Language.InternalSyntax.GreenNode;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;
using SyntaxList = Meziantou.Framework.Language.InternalSyntax.SyntaxList;

namespace Meziantou.Framework.Markdown;

/// <summary>
/// HTML renderer that walks the immutable <see cref="GreenNode"/> tree directly without materializing red
/// <see cref="SyntaxNode"/> wrappers, <see cref="Language.SyntaxToken"/> structs, or <see cref="ImmutableArray{T}"/> caches.
/// The node renderers of the options, and the layout of the grid tables, are the only ones that need the syntax nodes.
/// </summary>
/// <remarks>
/// A green node has no position, and the same instance can be at several places of the document. The writer computes the position
/// of each node as it goes down the tree, and identifies a node by its position, never by its reference alone.
/// </remarks>
internal static partial class MarkdownGreenHtmlRenderer
{
    /// <summary>Returns the HTML, or the plain text: the text of the HTML, without its tags and its HTML, and not escaped.</summary>
    public static string Render(MarkdownSyntaxTree tree, MarkdownHtmlRendererOptions rendererOptions, bool plainText = false, bool unreferencedFootnotes = false)
    {
        using var writer = Write(tree, rendererOptions, plainText, unreferencedFootnotes, tree.GetText().Length);
        return writer.ToString();
    }

    /// <summary>Writes the HTML, or the plain text, into a writer that the caller disposes.</summary>
    /// <param name="tree">The document.</param>
    /// <param name="rendererOptions">How to write the HTML.</param>
    /// <param name="plainText">Whether to write the plain text.</param>
    /// <param name="unreferencedFootnotes">
    /// Whether to also write the content of the footnotes that are not referred to, after the list of the footnotes: two documents
    /// whose footnotes differ only there render as the same HTML otherwise.
    /// </param>
    /// <param name="limitLength">The length of the text that the limits of the rendering are for.</param>
    public static GreenWriter Write(MarkdownSyntaxTree tree, MarkdownHtmlRendererOptions rendererOptions, bool plainText, bool unreferencedFootnotes, int limitLength)
    {
        var writer = new GreenWriter(tree, rendererOptions, new MarkdownRenderingLimits(limitLength), plainText, unreferencedFootnotes);
        try
        {
            writer.WriteDocument();
            return writer;
        }
        catch
        {
            // A callback of the options can throw: the caller does not get the writer to dispose
            writer.Dispose();
            throw;
        }
    }

    internal sealed partial class GreenWriter : IDisposable
    {
        // The characters that end the language of an info string, or that are not written as they are
        private static readonly SearchValues<char> InfoStringSpecialCharacters = SearchValues.Create("\\& \t");

        private readonly MarkdownParseOptions _options;
        private readonly MarkdownHtmlRendererOptions _rendererOptions;
        private readonly MarkdownRenderingLimits _limits;
        private readonly PooledStringBuilder _output;
        private PooledStringBuilder? _scratch;
        private PooledStringBuilder? _urlScratch;

        // Where the text that is not content goes: the tags, the attributes and the HTML. Plain text does not write it.
        private readonly PooledStringBuilder _markup;
        private readonly bool _plainText;

        private readonly bool _tagFilter;
        private readonly bool _hardLineBreaks;
        private readonly bool _diagrams;
        private readonly bool _autoIdentifiers;
        private readonly bool _mediaLinks;
        private readonly bool _genericAttributes;
        private readonly bool _hasLinkRel;

        // Whether the content of the footnotes that are not referred to is written after the list of the footnotes: two documents whose
        // footnotes differ only there render as the same HTML otherwise
        private readonly bool _writesUnreferencedFootnotes;

        // The document of the nodes that are written
        private MarkdownGreenDocument _document;

        // Whether the next block is the first of a custom container, of a footer or of a definition
        private bool _firstInContainer;
        private bool _paragraphOnNewLineInDefinition;

        // Whether the definition list that is written is the first block of its container
        private bool _isFirstBlock;

        // Whether the paragraphs are in a tight list or in a footer, where they have no <p>
        private bool _inTightList;
        private bool _inFooter;
        private int _blockQuoteDepth;

        // The index after the one of the last heading that was written
        private int _headingIndex;

        // In a cell of a table, a pipe escaped by a backslash is a pipe, even in a code span or a link destination: for the text
        // that the table writes, and for the nodes that are in a cell
        private bool _inTableCell;
        private bool _nodeInTableCell;

        // The positions of the text tokens whose whitespace is trimmed at the start and at the end of a cell of a pipe table
        private int _trimmedStart = -1;
        private int _trimmedEnd = -1;
        private MarkdownGreenDocument? _trimmedDocument;

        // Whether a text token is not always written as it is: it is in a cell, or some are trimmed
        private bool _changesText;

        // The checkbox of a task list item, which its first paragraph starts with
        private string? _pendingCheckbox;

        private readonly bool _writesMathML;

        public GreenWriter(MarkdownSyntaxTree tree, MarkdownHtmlRendererOptions rendererOptions, MarkdownRenderingLimits limits, bool plainText, bool writesUnreferencedFootnotes)
        {
            var options = tree.Options;
            _document = tree.GetRoot().GreenDocument;
            _mainDocument = _document;
            _hasNodeRenderers = !rendererOptions.NodeRenderers.IsEmpty;
            _options = options;
            _rendererOptions = rendererOptions;
            _limits = limits;
            _writesUnreferencedFootnotes = writesUnreferencedFootnotes;

            // The HTML is longer than the Markdown: the buffer starts at up to twice its length, so that it is rarely copied
            var sourceLength = tree.GetText().Length;
            _output = new PooledStringBuilder(sourceLength + Math.Min(sourceLength, 1 << 20) + 16);
            _plainText = plainText;
            _markup = plainText ? new PooledStringBuilder(256) : _output;

            var extensions = options.Extensions;
            _tagFilter = extensions.HasFlag(MarkdownExtensions.TagFilter);
            _hardLineBreaks = extensions.HasFlag(MarkdownExtensions.HardLineBreaks);
            _diagrams = extensions.HasFlag(MarkdownExtensions.Diagrams);
            _autoIdentifiers = extensions.HasFlag(MarkdownExtensions.AutoIdentifiers);
            _mediaLinks = extensions.HasFlag(MarkdownExtensions.MediaLinks);
            _genericAttributes = extensions.HasFlag(MarkdownExtensions.GenericAttributes);
            _hasLinkRel = !string.IsNullOrWhiteSpace(rendererOptions.LinkRel);
            _writesMathML = !plainText && rendererOptions.MathRendering is not MarkdownMathRendering.Latex;
        }

        private PooledStringBuilder Scratch => _scratch ??= new PooledStringBuilder(128);

        private PooledStringBuilder UrlScratch => _urlScratch ??= new PooledStringBuilder(128);

        public ReadOnlySpan<char> Written => _output.AsSpan();

        public override string ToString() => _output.ToString();

        public void Dispose()
        {
            _output.Dispose();
            if (_plainText)
            {
                _markup.Dispose();
            }

            _scratch?.Dispose();
            _urlScratch?.Dispose();
        }

        public void WriteDocument()
        {
            CollectAttributes();
            if (_rendererOptions.PragmaLines && !_plainText)
            {
                CollectPragmaLines();
            }

            _mainNodeAttributes = _nodeAttributes;
            WriteBlocks(_document.Root!, position: 0, _hasNodeRenderers ? _document.Syntax : null);
            WriteFootnotes();
            if (_plainText)
            {
                Cr();
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Cr()
        {
            _firstInContainer = false;
            if (_output.Length > 0 && _output.LastChar != '\n')
            {
                _output.Append('\n');
            }
        }

        // The end tag of a block, with the line ending that follows it: nothing else can be between them
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AppendEndTag(string tagWithLineEnding)
        {
            if (_plainText)
            {
                Cr();
                return;
            }

            _firstInContainer = false;
            _output.Append(tagWithLineEnding);
        }

        // Before a block that starts on a new line only when it is not the first block of a custom container, which is written just
        // after the <div>, or of a definition, after the <dd>: a paragraph, a heading, a thematic break, HTML. In a definition, a
        // paragraph starts on a new line when the definition list is not the first block of its container.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void CrUnlessFirstInContainer(bool paragraph = false)
        {
            if (_firstInContainer)
            {
                _firstInContainer = false;
                if (!(paragraph && _paragraphOnNewLineInDefinition))
                {
                    return;
                }
            }

            Cr();
        }

        // The syntax node of a child: only the node renderers need the syntax nodes, and red is null when there is none
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static MarkdownSyntaxNode? GetRedChild(MarkdownSyntaxNode? red, GreenNode slot, int index) => red is null ? null : GetRedChildCore(red, slot, index);

        private static MarkdownSyntaxNode? GetRedChildCore(MarkdownSyntaxNode red, GreenNode slot, int index)
        {
            if (red.GetNodeSlot(0) is not { } redSlot)
            {
                return null;
            }

            return (MarkdownSyntaxNode?)(slot.IsList ? redSlot.GetNodeSlot(index) : redSlot);
        }

        private void WriteBlocks(GreenNode container, int position, MarkdownSyntaxNode? red)
        {
            var slot = container.GetSlot(0);
            if (slot is null)
            {
                return;
            }

            if (!slot.IsList)
            {
                if (IsBlock(slot))
                {
                    _isFirstBlock = true;
                    WriteChildBlock(slot, position, GetRedChild(red, slot, 0));
                }

                return;
            }

            var children = (slot as SyntaxList.WithManyChildren)?.Children;
            var redChildren = red?.GetNodeSlot(0);
            var isFirst = true;
            var count = slot.SlotCount;
            for (var i = 0; i < count; i++)
            {
                var child = children is not null ? children[i] : slot.GetSlot(i)!;
                if (IsBlock(child))
                {
                    _isFirstBlock = isFirst;
                    WriteChildBlock(child, position, (MarkdownSyntaxNode?)redChildren?.GetNodeSlot(i));
                    isFirst = false;
                }

                position += child.FullWidth;
            }
        }

        // The most common blocks are written without going through WriteBlock: a call that is not inlined costs as much as writing a short
        // paragraph, and inlining them in WriteBlock would make the frames of the nested blocks larger
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void WriteChildBlock(GreenNode block, int position, MarkdownSyntaxNode? red)
        {
            if (_nodeAttributes is null && red is null && !_plainText)
            {
                if (block.RawKind == (int)SyntaxKind.Paragraph)
                {
                    WriteParagraph(block, position, red: null);
                    return;
                }

                if (block.RawKind == (int)SyntaxKind.AtxHeading)
                {
                    WriteHeading(block, position, red: null);
                    return;
                }

                if (block.RawKind == (int)SyntaxKind.FencedCodeBlock)
                {
                    WriteCodeBlock(block, position);
                    return;
                }
            }

            WriteBlock(block, position, red);
        }

        private void WriteBlock(GreenNode block, int position, MarkdownSyntaxNode? red)
        {
            DiscardMarkup();

            if ((_nodeAttributes is not null || red is not null) && TryWriteSpecialBlock(block, position, red))
            {
                return;
            }

            switch ((SyntaxKind)block.RawKind)
            {
                case SyntaxKind.Paragraph:
                    WriteParagraph(block, position, red);
                    break;

                case SyntaxKind.AtxHeading or SyntaxKind.SetextHeading:
                    WriteHeading(block, position, red);
                    break;

                case SyntaxKind.ThematicBreak:
                    CrUnlessFirstInContainer();
                    AppendTag("<hr />", block, position);
                    Cr();
                    break;

                case SyntaxKind.BlockQuote:
                    Cr();
                    AppendTag("<blockquote>", block, position);
                    Cr();
                    WriteQuotedBlocks(block, position, red);
                    Cr();
                    AppendEndTag("</blockquote>\n");
                    break;

                case SyntaxKind.List:
                    WriteList(block, position, red);
                    break;

                case SyntaxKind.FencedCodeBlock or SyntaxKind.IndentedCodeBlock:
                    WriteCodeBlock(block, position);
                    break;

                case SyntaxKind.HtmlBlock:
                    CrUnlessFirstInContainer();
                    AppendHtmlBlock(block);
                    Cr();
                    break;

                case SyntaxKind.Table:
                    WriteGfmTable(block, position, red);
                    break;

                case SyntaxKind.GridTable:
                    WriteGridTable(block, position, red);
                    break;

                case SyntaxKind.PipeTable:
                    WritePipeTable(block, position, red);
                    break;

                case SyntaxKind.Alert:
                    WriteAlertStart(block, position);
                    WriteQuotedBlocks(block, position, red);
                    Cr();
                    AppendEndTag("</div>\n");
                    break;

                case SyntaxKind.CustomContainer:
                    // The first block is just after the <div>, and the </div> just after the last block
                    WriteCustomContainerStart(block, position);
                    _firstInContainer = true;
                    WriteBlocks(block, position, red);
                    _firstInContainer = false;
                    AppendEndTag("</div>\n");
                    break;

                case SyntaxKind.DefinitionList:
                    WriteDefinitionList(block, position, red);
                    break;

                case SyntaxKind.Figure:
                    // The </figure> is just after the last block
                    Cr();
                    AppendTag("<figure>", block, position);
                    _markup.Append('\n');
                    WriteBlocks(block, position, red);
                    AppendEndTag("</figure>\n");
                    break;

                case SyntaxKind.FigureCaption:
                    Cr();
                    AppendTag("<figcaption>", block, position);
                    WriteInlines(block, position, red);
                    AppendEndTag("</figcaption>\n");
                    break;

                case SyntaxKind.Footer:
                    WriteFooter(block, position, red);
                    break;

                case SyntaxKind.ExtensionBlock:
                    WriteExtensionBlock(block, position, red);
                    break;

                case SyntaxKind.MathBlock:
                    WriteMathBlock(block, position);
                    break;
            }
        }

        private void WriteParagraph(GreenNode paragraph, int position, MarkdownSyntaxNode? red)
        {
            var tight = _inTightList || _inFooter;
            if (tight)
            {
                _firstInContainer = false;
            }
            else
            {
                CrUnlessFirstInContainer(paragraph: true);
                AppendTag("<p>", paragraph, position);
            }

            if (_pendingCheckbox is not null)
            {
                _output.Append(_pendingCheckbox);
                _pendingCheckbox = null;
            }

            if (EndsWithBackLinks(position))
            {
                // The links back to the references of a footnote come after the line break that ends the paragraph
                WriteInlines(paragraph, position, red, start: 0, end: int.MaxValue, keepTrailingLineBreak: true);
                AppendFootnoteBackLinks();
            }
            else if (paragraph.GetSlot(0) is { RawKind: (int)SyntaxKind.TextToken } text)
            {
                WriteTextToken((GreenToken)text, position);
            }
            else
            {
                WriteInlines(paragraph, position, red);
            }

            // In a footer, a heading, a thematic break or HTML does not start on a new line after a paragraph
            if (_inFooter)
            {
                _firstInContainer = true;
            }

            if (!tight)
            {
                AppendEndTag("</p>\n");
            }
        }

        // The blocks of a block quote or of an alert, whose paragraphs do not follow the list around it
        private void WriteQuotedBlocks(GreenNode quote, int position, MarkdownSyntaxNode? red)
        {
            var inTightList = _inTightList;
            var inFooter = _inFooter;
            _inTightList = false;
            _inFooter = false;
            _blockQuoteDepth++;
            WriteBlocks(quote, position, red);
            _blockQuoteDepth--;
            _inTightList = inTightList;
            _inFooter = inFooter;
        }

        private void WriteFooter(GreenNode footer, int position, MarkdownSyntaxNode? red)
        {
            // The first block is just after the <footer>, and the </footer> just after the last block
            Cr();
            AppendTag("<footer>", footer, position);
            var inTightList = _inTightList;
            var inFooter = _inFooter;
            _inTightList = false;
            _inFooter = true;
            _firstInContainer = true;
            WriteBlocks(footer, position, red);
            _firstInContainer = false;
            _inTightList = inTightList;
            _inFooter = inFooter;
            AppendEndTag("</footer>\n");
        }

        private void WriteHeading(GreenNode heading, int position, MarkdownSyntaxNode? red)
        {
            var level = GetHeadingLevel(heading, isSetext: heading.RawKind == (int)SyntaxKind.SetextHeading);
            CrUnlessFirstInContainer();
            _markup.Append("<h").Append((char)('0' + level));
            var id = _autoIdentifiers ? GetHeadingId(position) : null;
            if (_nodeAttributes is not null)
            {
                AppendAttributes(GetAttributes(heading, position), id: id);
            }
            else if (id is not null)
            {
                _markup.Append(" id=\"");
                AppendPrefixedId(id);
                _markup.Append('"');
            }

            _markup.Append('>');
            if (_nodeAttributes is not null && HasPragmaAnchorInside(heading) && GetAttributes(heading, position)?.PragmaAnchor is { } anchor)
            {
                AppendPragmaAnchor(anchor);
            }

            if (heading.GetSlot(0) is { IsList: true } slot)
            {
                WriteInlineList(slot, position, red, start: 0, slot.SlotCount, keepTrailingLineBreak: true);
            }
            else
            {
                WriteInlines(heading, position, red, start: 0, end: int.MaxValue, keepTrailingLineBreak: true);
            }

            _markup.Append("</h").Append((char)('0' + level));
            AppendEndTag(">\n");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static int GetHeadingLevel(GreenNode heading, bool isSetext)
        {
            var slot = heading.GetSlot(0);
            if (slot is null)
            {
                return 1;
            }

            if (isSetext)
            {
                if (!slot.IsList)
                {
                    return slot is GreenToken { RawKind: (int)SyntaxKind.SetextHeadingUnderlineToken } t && t.Text[0] == '=' ? 1 : 2;
                }

                for (var i = slot.SlotCount - 1; i >= 0; i--)
                {
                    if (slot.GetSlot(i) is GreenToken { RawKind: (int)SyntaxKind.SetextHeadingUnderlineToken } t)
                    {
                        return t.Text[0] == '=' ? 1 : 2;
                    }
                }

                return 2;
            }
            else
            {
                if (!slot.IsList)
                {
                    return slot is GreenToken { RawKind: (int)SyntaxKind.AtxHeadingMarkerToken } t ? t.Text.Length : 1;
                }

                for (var i = 0; i < slot.SlotCount; i++)
                {
                    if (slot.GetSlot(i) is GreenToken { RawKind: (int)SyntaxKind.AtxHeadingMarkerToken } t)
                    {
                        return t.Text.Length;
                    }
                }

                return 1;
            }
        }

        private void WriteAlertStart(GreenNode alert, int position)
        {
            var kind = GetAlertKind(alert);
            Cr();
            _markup.Append("<div");
            AppendAttributes(GetAttributes(alert, position), leadingClasses: "markdown-alert markdown-alert-" + kind.ToString().ToLowerInvariant());
            _markup.Append(">\n");
            if (MarkdownHtmlRenderer.AlertTitlesLookup.TryGetValue(kind, out var title))
            {
                _markup.Append(title).Append('\n');
            }
        }

        private static ReadOnlySpan<char> GetAlertKind(GreenNode alert)
        {
            if (alert.GetSlot(0) is { } slot)
            {
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    var child = slot.IsList ? slot.GetSlot(i) : slot;
                    if (child is { RawKind: (int)SyntaxKind.Paragraph } && GetFirstDirectToken(child) is { RawKind: (int)SyntaxKind.AlertKindToken } token)
                    {
                        return token.Text.AsSpan(2, token.Text.Length - 3);
                    }
                }
            }

            return [];
        }

        private void WriteCustomContainerStart(GreenNode container, int position)
        {
            Cr();
            var name = FindDirectToken(container, SyntaxKind.InfoStringToken) is { } infoToken ? MarkdownText.Unescape(infoToken.Text.AsSpan(), Scratch) : [];
            _markup.Append("<div");
            AppendAttributes(GetAttributes(container, position), trailingClasses: name, hasTrailingClasses: !name.IsEmpty);
            _markup.Append('>');
        }

        // The terms, then the blocks of the definition in <dd>, where a paragraph alone is written without <p>
        private void WriteDefinitionList(GreenNode list, int position, MarkdownSyntaxNode? red)
        {
            var isFirstBlock = _isFirstBlock;
            Cr();
            AppendTag("<dl>", list, position);
            _markup.Append('\n');
            if (list.GetSlot(0) is { } slot)
            {
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    var item = slot.IsList ? slot.GetSlot(i)! : slot;
                    if (item.RawKind == (int)SyntaxKind.DefinitionItem)
                    {
                        WriteDefinitionItem(item, position, GetRedChild(red, slot, i), isFirstBlock);
                    }

                    position += item.FullWidth;
                }
            }

            Cr();
            AppendEndTag("</dl>\n");
        }

        private void WriteDefinitionItem(GreenNode item, int position, MarkdownSyntaxNode? red, bool isFirstBlock)
        {
            if (item.GetSlot(0) is not { } slot)
            {
                return;
            }

            var blankLineCount = 0;
            var blockCount = 0;
            GreenNode? singleBlock = null;
            var singleBlockIndex = 0;
            var singleBlockPosition = 0;
            var childPosition = position;
            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                var child = slot.IsList ? slot.GetSlot(i)! : slot;
                if (child.RawKind == (int)SyntaxKind.DefinitionTerm)
                {
                    AppendTag("<dt>", child, childPosition);
                    WriteInlines(child, childPosition, GetRedChild(red, slot, i));
                    AppendEndTag("</dt>\n");
                }
                else if (child.RawKind == (int)SyntaxKind.DefinitionMarkerToken)
                {
                    blankLineCount = child is SyntaxTokenWithValue<int> intToken ? intToken.TypedValue : 0;
                }
                else if (IsDefinitionBlock(child))
                {
                    blockCount++;
                    singleBlock = child;
                    singleBlockIndex = i;
                    singleBlockPosition = childPosition;
                }

                childPosition += child.FullWidth;
            }

            if (blockCount == 0 && blankLineCount == 0)
            {
                return;
            }

            AppendTag("<dd>", item, position);
            if (blockCount == 1 && blankLineCount == 0 && singleBlock!.RawKind == (int)SyntaxKind.Paragraph)
            {
                WriteUnwrappedParagraph(singleBlock, singleBlockPosition, GetRedChild(red, slot, singleBlockIndex));
                AppendEndTag("</dd>\n");
                return;
            }

            // The paragraphs of a definition do not follow the list around it
            var inTightList = _inTightList;
            var inFooter = _inFooter;
            _inTightList = false;
            _inFooter = false;
            _firstInContainer = true;
            _paragraphOnNewLineInDefinition = !isFirstBlock;
            childPosition = position;
            for (var i = 0; i < count; i++)
            {
                var child = slot.IsList ? slot.GetSlot(i)! : slot;
                if (IsDefinitionBlock(child))
                {
                    _isFirstBlock = isFirstBlock;
                    WriteBlock(child, childPosition, GetRedChild(red, slot, i));
                }

                childPosition += child.FullWidth;
            }

            _inTightList = inTightList;
            _inFooter = inFooter;
            _firstInContainer = false;
            _paragraphOnNewLineInDefinition = false;
            Cr();
            _markup.Append("</dd>\n");

            // The definitions of links and of abbreviations are not in the definition
            static bool IsDefinitionBlock(GreenNode child) => IsBlock(child) && child.RawKind is not ((int)SyntaxKind.DefinitionTerm or (int)SyntaxKind.LinkReferenceDefinition or (int)SyntaxKind.AbbreviationDefinition);
        }

        private void WriteList(GreenNode list, int position, MarkdownSyntaxNode? red)
        {
            var isOrdered = WriteListStart(list, position);
            var inTightList = _inTightList;
            var inFooter = _inFooter;
            _inTightList = IsListTight(list, _blockQuoteDepth);
            _inFooter = false;
            if (list.GetSlot(0) is { } slot)
            {
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    var item = slot.IsList ? slot.GetSlot(i)! : slot;
                    if (item.RawKind == (int)SyntaxKind.ListItem)
                    {
                        AppendTag("<li>", item, position);
                        if (FindTaskMarker(item) is { } taskMarker)
                        {
                            WriteCheckbox(item, taskMarker);
                        }

                        WriteBlocks(item, position, GetRedChild(red, slot, i));
                        AppendEndTag("</li>\n");
                    }

                    position += item.FullWidth;
                }
            }

            _inTightList = inTightList;
            _inFooter = inFooter;
            Cr();
            _markup.Append(isOrdered ? "</ol>" : "</ul>");
            Cr();
        }

        private bool WriteListStart(GreenNode list, int position)
        {
            Cr();
            var markerToken = FindChild(list, SyntaxKind.ListItem) is { } firstItem ? FindDirectToken(firstItem, SyntaxKind.ListMarkerToken) : null;
            var markerText = markerToken?.Text ?? "";
            var isOrdered = markerText.Length > 0 && markerText[0] is not ('-' or '+' or '*');
            if (!isOrdered)
            {
                AppendTag("<ul>", list, position);
                Cr();
                return false;
            }

            var orderedStyle = (MarkdownOrderedListStyle)(markerToken is SyntaxTokenWithValue<int> intToken ? intToken.TypedValue : 0);
            var number = markerText.AsSpan(0, Math.Max(markerText.Length - 1, 0));
            var start = orderedStyle switch
            {
                MarkdownOrderedListStyle.LowerAlpha or MarkdownOrderedListStyle.UpperAlpha => (number[0] | 0x20) - 'a' + 1,
                MarkdownOrderedListStyle.LowerRoman or MarkdownOrderedListStyle.UpperRoman => BlockParser.RomanToNumber(number),
                _ => int.Parse(number, CultureInfo.InvariantCulture),
            };

            var type = orderedStyle switch
            {
                MarkdownOrderedListStyle.LowerAlpha => " type=\"a\"",
                MarkdownOrderedListStyle.UpperAlpha => " type=\"A\"",
                MarkdownOrderedListStyle.LowerRoman => " type=\"i\"",
                MarkdownOrderedListStyle.UpperRoman => " type=\"I\"",
                _ => "",
            };

            _markup.Append("<ol").Append(type);
            if (start != 1)
            {
                _markup.Append(" start=\"").Append(start).Append('"');
            }

            if (_nodeAttributes is not null)
            {
                AppendAttributes(GetAttributes(list, position), renderedAttributes: (type.Length > 0, start != 1) switch
                {
                    (true, true) => ListAttributesWithTypeAndStart,
                    (true, false) => ListAttributesWithType,
                    (false, true) => ListAttributesWithStart,
                    _ => [],
                });
            }

            _markup.Append('>');
            Cr();
            return true;
        }

        // The marker of a task is before the blocks of the item
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static GreenToken? FindTaskMarker(GreenNode item)
        {
            if (item.GetSlot(0) is not { IsList: true } slot)
            {
                return null;
            }

            var count = slot.SlotCount;
            for (var i = 0; i < count; i++)
            {
                var child = slot.GetSlot(i)!;
                if (child.RawKind == (int)SyntaxKind.TaskListItemMarkerToken)
                {
                    return (GreenToken)child;
                }

                if (!child.IsToken)
                {
                    break;
                }
            }

            return null;
        }

        private void WriteCheckbox(GreenNode item, GreenToken taskToken)
        {
            // The checkbox starts the first paragraph, or the item when it starts with another block
            var isChecked = taskToken.Text[1] != ' ';
            var checkbox = (_plainText, isChecked) switch
            {
                (true, true) => "[x] ",
                (true, false) => "[ ] ",
                (false, true) => "<input checked=\"\" disabled=\"\" type=\"checkbox\"> ",
                (false, false) => "<input disabled=\"\" type=\"checkbox\"> ",
            };
            if (GetFirstBlock(item) is { RawKind: (int)SyntaxKind.Paragraph })
            {
                _pendingCheckbox = checkbox;
            }
            else
            {
                _output.Append(checkbox);
            }
        }

        private void WriteCodeBlock(GreenNode code, int position)
        {
            var isFenced = code.RawKind == (int)SyntaxKind.FencedCodeBlock;
            var language = isFenced ? GetCodeLanguage(code) : [];
            Cr();
            if (_diagrams && isFenced && (language.SequenceEqual("mermaid") || language.SequenceEqual("nomnoml")))
            {
                // A diagram is its code, where only < and & are escaped, in the element that its script reads
                var isMermaid = language[0] == 'm';
                _markup.Append(isMermaid ? "<pre" : "<div");
                AppendAttributes(GetAttributes(code, position), trailingClasses: language, hasTrailingClasses: true);
                _markup.Append('>');
                AppendCode(code, soft: true);
                _markup.Append(isMermaid ? "</pre>" : "</div>");
                Cr();
                return;
            }

            if (_nodeAttributes is not null)
            {
                _markup.Append("<pre><code");
                AppendAttributes(GetAttributes(code, position), trailingClasses: language.IsEmpty ? null : string.Concat("language-", language), hasTrailingClasses: !language.IsEmpty);
                _markup.Append('>');
            }
            else if (language.IsEmpty)
            {
                _markup.Append("<pre><code>");
            }
            else
            {
                _markup.Append("<pre><code class=\"language-");
                AppendAttributeEscaped(language);
                _markup.Append("\">");
            }

            AppendCode(code, soft: false);
            AppendEndTag("</code></pre>\n");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private ReadOnlySpan<char> GetCodeLanguage(GreenNode code)
        {
            if (FindLeadingToken(code, SyntaxKind.InfoStringToken, stopAt: SyntaxKind.CodeLineToken) is not { } infoToken)
            {
                return [];
            }

            var info = infoToken.Text.AsSpan();
            if (!info.ContainsAny(InfoStringSpecialCharacters))
            {
                return info;
            }

            if (info.ContainsAny('\\', '&'))
            {
                info = MarkdownText.Unescape(info, Scratch);
            }

            var space = info.IndexOfAny(' ', '\t');
            return space < 0 ? info : info[..space];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AppendCode(GreenNode code, bool soft)
        {
            var slot = code.GetSlot(0);
            if (slot is null)
            {
                return;
            }

            if (slot is SyntaxList.WithManyChildren many)
            {
                var children = many.Children;
                for (var i = 0; i < children.Length; i++)
                {
                    var child = children[i];
                    if (child.RawKind != (int)SyntaxKind.CodeLineToken)
                    {
                        continue;
                    }

                    AppendCodeLineToken((GreenToken)child, soft);
                }

                return;
            }

            if (!slot.IsList)
            {
                if (slot.RawKind == (int)SyntaxKind.CodeLineToken)
                {
                    AppendCodeLineToken((GreenToken)slot, soft);
                }

                return;
            }

            var count = slot.SlotCount;
            for (var i = 0; i < count; i++)
            {
                var child = slot.GetSlot(i);
                if (child is not null && child.RawKind == (int)SyntaxKind.CodeLineToken)
                {
                    AppendCodeLineToken((GreenToken)child, soft);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AppendCodeLineToken(GreenToken token, bool soft)
        {
            if (token.GetType() != typeof(GreenToken) && token is SyntaxTokenWithValue<int> intToken)
            {
                _output.Append(' ', intToken.TypedValue);
            }

            var str = token.Text;
            var len = str.Length;
            if (len > 0)
            {
                var last = str[len - 1];
                if (last == '\n')
                {
                    len--;
                    if (len > 0 && str[len - 1] == '\r')
                    {
                        len--;
                    }
                }
                else if (last == '\r')
                {
                    len--;
                }
            }

            var line = str.AsSpan(0, len);
            if (soft)
            {
                AppendSoftEscaped(line);
            }
            else
            {
                AppendEscaped(line);
            }

            _output.Append('\n');
        }

        private void WriteMathBlock(GreenNode math, int position)
        {
            Cr();
            if (_writesMathML)
            {
                var builder = Scratch;
                builder.Clear();
                AppendMathLines(math, builder);
                WriteMathML(math, position, builder.ToString(), block: true);
                Cr();
                return;
            }

            AppendMathTag("<div class=\"math\">", math, position);
            _markup.Append("\n\\[\n");
            AppendLines(math, SyntaxKind.MathLineToken);
            _markup.Append("\\]</div>");
            Cr();
        }

        // The formula is converted before it is written
        private void WriteMathML(GreenNode node, int position, string math, bool block)
        {
            var span = TextSpan.FromBounds(position + node.GetLeadingTriviaWidth(), position + node.FullWidth - node.GetTrailingTriviaWidth());
            var nodes = LatexMathParser.Parse(math, _rendererOptions.MathRendering is MarkdownMathRendering.MathMLStrict, span, block, _limits.Macros);
            _markup.Append("<math");
            AppendAttributes(GetAttributes(node, position), leadingClasses: "math", renderedAttributes: MathAttributes);
            _markup.Append(block ? " display=\"block\">" : ">");
            foreach (var child in nodes)
            {
                MathMLWriter.Write(_output, child);
            }

            _markup.Append("</math>");
        }

        private static void AppendMathLines(GreenNode math, PooledStringBuilder builder)
        {
            if (math.GetSlot(0) is { } slot)
            {
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    if (GetChild(slot, i) is GreenToken { RawKind: (int)SyntaxKind.MathLineToken } token)
                    {
                        // The columns of a tab that a container took part of are spaces of the line
                        if (token is SyntaxTokenWithValue<int> { TypedValue: var virtualSpaces })
                        {
                            builder.Append(' ', virtualSpaces);
                        }

                        builder.Append(MarkdownText.TrimLineEnding(token.Text));
                        builder.Append('\n');
                    }
                }
            }
        }

        // The lines of a block of math or of a syntax extension
        private void AppendLines(GreenNode block, SyntaxKind lineKind)
        {
            if (block.GetSlot(0) is not { } slot)
            {
                return;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                if ((slot.IsList ? slot.GetSlot(i) : slot) is GreenToken token && token.RawKind == (int)lineKind)
                {
                    // The columns of a tab that a container took part of are spaces of the line
                    if (token is SyntaxTokenWithValue<int> intToken)
                    {
                        _output.Append(' ', intToken.TypedValue);
                    }

                    AppendEscaped(MarkdownText.TrimLineEnding(token.Text));
                    _output.Append('\n');
                }
            }
        }

        private void AppendHtmlBlock(GreenNode html)
        {
            var slot = html.GetSlot(0);
            if (slot is null)
            {
                return;
            }

            var first = true;
            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                if ((slot.IsList ? slot.GetSlot(i) : slot) is GreenToken { RawKind: (int)SyntaxKind.HtmlLineToken } token)
                {
                    if (!first)
                    {
                        _markup.Append('\n');
                    }

                    if (token is SyntaxTokenWithValue<int> { TypedValue: > 0 } spaced)
                    {
                        _markup.Append(' ', spaced.TypedValue);
                    }

                    AppendHtml(MarkdownText.TrimLineEnding(token.Text), followedByLineEnding: true);
                    first = false;
                }
            }
        }

        private void WriteGfmTable(GreenNode table, int position, MarkdownSyntaxNode? red)
        {
            if (table.GetSlot(0) is not { } slot)
            {
                return;
            }

            var (header, delimiter, firstBody) = FindTableRows(slot);
            var alignments = GetGfmAlignments(delimiter >= 0 ? GetChild(slot, delimiter) : null);
            var count = slot.IsList ? slot.SlotCount : 1;
            long missingCells = 0;
            for (var i = Math.Max(firstBody, 0); i < count; i++)
            {
                if (GetChild(slot, i) is { RawKind: (int)SyntaxKind.TableRow } row)
                {
                    missingCells += Math.Max(0, alignments.Length - CountCells(row));
                }
            }

            var completeShortRows = _limits.TryCompleteTable(missingCells);
            Cr();
            AppendTag("<table>", table, position);
            _markup.Append("\n<thead>\n");
            var hasBody = false;
            for (var i = 0; i < count; i++)
            {
                var row = GetChild(slot, i);
                if (i == header)
                {
                    WriteTableRow(row, position, GetRedChild(red, slot, i), isHeader: true, isPipeTable: false, alignments, alignments.Length);
                    _markup.Append("</thead>\n");
                }
                else if (row.RawKind == (int)SyntaxKind.TableRow)
                {
                    if (!hasBody)
                    {
                        _markup.Append("<tbody>\n");
                        hasBody = true;
                    }

                    WriteTableRow(row, position, GetRedChild(red, slot, i), isHeader: false, isPipeTable: false, alignments, completeShortRows ? alignments.Length : Math.Min(alignments.Length, CountCells(row)));
                }

                position += row.FullWidth;
            }

            if (hasBody)
            {
                _markup.Append("</tbody>\n");
            }

            _markup.Append("</table>\n");
        }

        // The indexes of the header row, which is the first row, of the delimiter row, which is the second one, and of the first row
        // of the body, or -1
        private static (int Header, int Delimiter, int FirstBody) FindTableRows(GreenNode slot)
        {
            var header = -1;
            var delimiter = -1;
            var firstBody = -1;
            var rowIndex = 0;
            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count && firstBody < 0; i++)
            {
                switch ((SyntaxKind)GetChild(slot, i).RawKind)
                {
                    case SyntaxKind.TableHeaderRow:
                        header = rowIndex++ == 0 ? i : header;
                        break;

                    case SyntaxKind.TableDelimiterRow:
                        delimiter = rowIndex++ == 1 ? i : delimiter;
                        break;

                    case SyntaxKind.TableRow:
                        firstBody = i;
                        break;
                }
            }

            return (header, delimiter, firstBody);
        }

        private static MarkdownTableAlignment[] GetGfmAlignments(GreenNode? delimiterRow)
        {
            if (delimiterRow?.GetSlot(0) is not { } slot)
            {
                return [];
            }

            var count = 0;
            var childCount = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < childCount; i++)
            {
                var child = slot.IsList ? slot.GetSlot(i) : slot;
                if (child is { RawKind: (int)SyntaxKind.TableDelimiterToken })
                {
                    count++;
                }
            }

            if (count == 0)
            {
                return [];
            }

            var alignments = new MarkdownTableAlignment[count];
            var index = 0;
            for (var i = 0; i < childCount; i++)
            {
                if ((slot.IsList ? slot.GetSlot(i) : slot) is GreenToken { RawKind: (int)SyntaxKind.TableDelimiterToken } token)
                {
                    var text = token.Text;
                    alignments[index++] = (text[0] == ':', text[^1] == ':') switch
                    {
                        (true, true) => MarkdownTableAlignment.Center,
                        (true, false) => MarkdownTableAlignment.Left,
                        (false, true) => MarkdownTableAlignment.Right,
                        _ => MarkdownTableAlignment.None,
                    };
                }
            }

            return alignments;
        }

        // A pipe table that is not one of GFM: as many columns as its longest row has cells, or as its first row with
        // UseHeaderForColumnCount, with the alignments of GFM. A column after the last column of the delimiter row has its alignment.
        // A table without a delimiter row has no <thead>.
        private void WritePipeTable(GreenNode table, int position, MarkdownSyntaxNode? red)
        {
            // A node renderer can write a table in a cell of another one, whose text that is trimmed is not trimmed in this one, nor after it
            _trimmedStart = -1;
            _trimmedEnd = -1;
            _changesText = _inTableCell;

            if (table.GetSlot(0) is not { } slot)
            {
                return;
            }

            var pipeTableOptions = _options.PipeTableOptions;
            var (header, delimiter, firstBody) = FindTableRows(slot);
            var columns = delimiter >= 0 ? GetPipeTableColumns(GetChild(slot, delimiter)) : null;
            var alignments = columns is { Count: > 0 } ? new MarkdownTableAlignment[columns.Count] : [];
            for (var i = 0; i < alignments.Length; i++)
            {
                alignments[i] = columns![i].Alignment;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            var columnCount = header >= 0 ? CountCells(GetChild(slot, header)) : 0;
            if (pipeTableOptions.UseHeaderForColumnCount)
            {
                columnCount = header < 0 && firstBody >= 0 ? CountCells(GetChild(slot, firstBody)) : columnCount;
            }

            // The empty cells that complete the short rows are limited in the document: the rows of a table that would exceed the
            // limit are not completed
            long missingCells = 0;
            if (pipeTableOptions.UseHeaderForColumnCount)
            {
                for (var i = Math.Max(firstBody, 0); i < count; i++)
                {
                    if (GetChild(slot, i) is { RawKind: (int)SyntaxKind.TableRow } row)
                    {
                        missingCells += Math.Max(0, columnCount - CountCells(row));
                    }
                }
            }
            else
            {
                // No row has more cells than the table has columns: the missing cells are the ones of a full table without the ones it has
                long rowCount = header >= 0 ? 1 : 0;
                long cellCount = columnCount;
                for (var i = Math.Max(firstBody, 0); i < count; i++)
                {
                    if (GetChild(slot, i) is { RawKind: (int)SyntaxKind.TableRow } row)
                    {
                        var cells = CountCells(row);
                        columnCount = Math.Max(columnCount, cells);
                        cellCount += cells;
                        rowCount++;
                    }
                }

                missingCells = (columnCount * rowCount) - cellCount;
            }

            var completeShortRows = _limits.TryCompletePipeTable(missingCells);

            Cr();
            AppendTag("<table>", table, position);
            _markup.Append('\n');
            if (pipeTableOptions.InferColumnWidthsFromSeparator && columns is { Count: > 0 })
            {
                WritePipeTableColumnWidths(columns);
            }

            var hasBody = false;
            for (var i = 0; i < count; i++)
            {
                var row = GetChild(slot, i);
                if (i == header || row.RawKind == (int)SyntaxKind.TableRow)
                {
                    var isHeader = i == header;
                    if (isHeader || !hasBody)
                    {
                        _markup.Append(isHeader ? "<thead>\n" : "<tbody>\n");
                        hasBody = !isHeader;
                    }

                    WriteTableRow(row, position, GetRedChild(red, slot, i), isHeader, isPipeTable: true, alignments, completeShortRows ? columnCount : Math.Min(columnCount, CountCells(row)));
                    if (isHeader)
                    {
                        _markup.Append("</thead>\n");
                    }
                }

                position += row.FullWidth;
            }

            if (hasBody)
            {
                _markup.Append("</tbody>\n");
            }

            _markup.Append("</table>\n");
        }

        private void WriteTableRow(GreenNode row, int position, MarkdownSyntaxNode? red, bool isHeader, bool isPipeTable, MarkdownTableAlignment[] alignments, int cellCount)
        {
            if (_nodeAttributes is null)
            {
                _markup.Append("<tr>\n");
            }
            else
            {
                AppendTagWithAttributes("<tr>", row, position);
                _markup.Append('\n');
            }

            var slot = row.GetSlot(0);
            var childCount = slot is null ? 0 : slot.IsList ? slot.SlotCount : 1;
            var childIndex = 0;
            for (var column = 0; column < cellCount; column++)
            {
                AppendCellTag(isHeader, alignments.Length > 0 ? alignments[Math.Min(column, alignments.Length - 1)] : MarkdownTableAlignment.None);
                while (childIndex < childCount)
                {
                    var index = childIndex++;
                    var child = GetChild(slot!, index);
                    var childPosition = position;
                    position += child.FullWidth;
                    if (child.RawKind == (int)SyntaxKind.TableCell)
                    {
                        if (isPipeTable && child.GetSlot(0) is { RawKind: (int)SyntaxKind.TextToken } text)
                        {
                            // The most common cell is a text
                            AppendEscaped(((GreenToken)text).Text);
                        }
                        else if (isPipeTable)
                        {
                            WritePipeTableCell(child, childPosition, GetRedChild(red, slot!, index));
                        }
                        else
                        {
                            WriteGfmTableCell(child, childPosition, GetRedChild(red, slot!, index));
                        }

                        break;
                    }
                }

                AppendPlainTextCellSeparator();
                if (isHeader)
                {
                    _markup.Append("</th>\n");
                }
                else
                {
                    _markup.Append("</td>\n");
                }
            }

            AppendPlainTextRowSeparator();
            _markup.Append("</tr>\n");
        }

        // Each tag is a constant where it is written, so that the JIT writes it without a call
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AppendCellTag(bool isHeader, MarkdownTableAlignment alignment)
        {
            if (isHeader)
            {
                _markup.Append("<th");
                AppendAlignmentAttribute(alignment);
                _markup.Append('>');
                return;
            }

            switch (alignment)
            {
                case MarkdownTableAlignment.Center:
                    _markup.Append("<td align=\"center\">");
                    break;
                case MarkdownTableAlignment.Left:
                    _markup.Append("<td align=\"left\">");
                    break;
                case MarkdownTableAlignment.Right:
                    _markup.Append("<td align=\"right\">");
                    break;
                default:
                    _markup.Append("<td>");
                    break;
            }
        }

        // Plain text has a space after each cell of a table, so that the text of a cell is not merged with the next one, and a line
        // ending after each row
        private void AppendPlainTextCellSeparator()
        {
            if (_plainText)
            {
                _output.Append(' ');
            }
        }

        private void AppendPlainTextRowSeparator()
        {
            DiscardMarkup();
            if (_plainText)
            {
                if (_output.Length > 0 && _output.LastChar != '\n')
                {
                    _output.Append('\n');
                }
            }
        }

        private void WriteGfmTableCell(GreenNode cell, int position, MarkdownSyntaxNode? red)
        {
            _inTableCell = true;
            _nodeInTableCell = true;
            _changesText = true;
            WriteInlines(cell, position, red);
            _inTableCell = false;
            _nodeInTableCell = false;
            _changesText = _trimmedStart >= 0 || _trimmedEnd >= 0;
        }

        // A cell starts after its last hard line break: the inlines before it are not written. The text of a link at the start or at
        // the end of a cell is trimmed, and the text after the generic attributes that start the cell.
        private void WritePipeTableCell(GreenNode cell, int position, MarkdownSyntaxNode? red)
        {
            if (cell.GetSlot(0) is not { } slot)
            {
                return;
            }

            // Only the text of a link is trimmed when the cell has a single inline
            if (!slot.IsList && slot.RawKind != (int)SyntaxKind.Link)
            {
                WriteSingleInline(slot, position, red, keepTrailingLineBreak: false);
                return;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            var start = 0;
            var firstContent = -1;
            var firstContentPosition = position;
            var childPosition = position;
            for (var i = 0; i < count; i++)
            {
                var child = GetChild(slot, i);
                if (child.RawKind == (int)SyntaxKind.HardLineBreakToken)
                {
                    start = i + 1;
                }

                if (firstContent < 0 && child.RawKind != (int)SyntaxKind.GenericAttributes)
                {
                    firstContent = i;
                    firstContentPosition = childPosition;
                }

                if (i < count - 1)
                {
                    childPosition += child.FullWidth;
                }
            }

            if (firstContent >= 0)
            {
                var first = GetChild(slot, firstContent);
                if (firstContent > 0 && first is GreenToken { RawKind: (int)SyntaxKind.TextToken, Text: [var firstCharacter, ..] } && MayBePipeTableWhitespace(firstCharacter))
                {
                    _trimmedStart = firstContentPosition;
                }
                else if (first.RawKind == (int)SyntaxKind.Link && first.GetSlot(0) is { IsList: true } firstLink && firstLink.GetSlot(1) is GreenToken { RawKind: (int)SyntaxKind.TextToken, Text: [var firstLinkCharacter, ..] } && MayBePipeTableWhitespace(firstLinkCharacter))
                {
                    _trimmedStart = firstContentPosition + firstLink.GetSlot(0)!.FullWidth;
                }
            }

            // The position is the one of the last child
            if (GetChild(slot, count - 1) is { RawKind: (int)SyntaxKind.Link } last && last.GetSlot(0) is { IsList: true } lastLink)
            {
                var close = GetCloseIndex(lastLink);
                if (close > 1 && lastLink.GetSlot(close - 1) is GreenToken { RawKind: (int)SyntaxKind.TextToken, Text: [.., var lastCharacter] } && MayBePipeTableWhitespace(lastCharacter))
                {
                    _trimmedEnd = childPosition + lastLink.GetSlotOffset(close - 1);
                }
            }

            _trimmedDocument = _document;
            _changesText = _inTableCell || _trimmedStart >= 0 || _trimmedEnd >= 0;
            if (slot.IsList)
            {
                WriteInlineList(slot, position, red, start, count, keepTrailingLineBreak: false);
            }
            else
            {
                WriteInlines(cell, position, red, start, end: int.MaxValue, keepTrailingLineBreak: false);
            }

            _trimmedStart = -1;
            _trimmedEnd = -1;
            _changesText = _inTableCell;
        }

        // Most texts have nothing to trim
        private static bool MayBePipeTableWhitespace(char c) => c is <= ' ' or >= '\u00A0';

        private static GreenNode GetChild(GreenNode slot, int index) => slot.IsList ? slot.GetSlot(index)! : slot;

        // The index of the bracket that ends the text of a link, or 0
        private static int GetCloseIndex(GreenNode linkSlot)
        {
            if (linkSlot is SyntaxList.WithManyChildren many)
            {
                var children = many.Children;
                for (var i = 0; i < children.Length; i++)
                {
                    if (children[i].RawKind == (int)SyntaxKind.CloseBracketToken)
                    {
                        return i;
                    }
                }

                return 0;
            }

            var count = linkSlot.SlotCount;
            for (var i = 0; i < count; i++)
            {
                if (linkSlot.GetSlot(i)!.RawKind == (int)SyntaxKind.CloseBracketToken)
                {
                    return i;
                }
            }

            return 0;
        }

        private static int CountCells(GreenNode row)
        {
            var slot = row.GetSlot(0);
            if (slot is null)
            {
                return 0;
            }

            if (!slot.IsList)
            {
                return slot.RawKind == (int)SyntaxKind.TableCell ? 1 : 0;
            }

            var cells = 0;
            if (slot is SyntaxList.WithManyChildren many)
            {
                foreach (var child in many.Children)
                {
                    if (child.RawKind == (int)SyntaxKind.TableCell)
                    {
                        cells++;
                    }
                }

                return cells;
            }

            var count = slot.SlotCount;
            for (var i = 0; i < count; i++)
            {
                if (slot.GetSlot(i) is { RawKind: (int)SyntaxKind.TableCell })
                {
                    cells++;
                }
            }

            return cells;
        }

        private List<(MarkdownTableAlignment Alignment, int DashCount)>? GetPipeTableColumns(GreenNode delimiterRow)
        {
            var slot = delimiterRow.GetSlot(0);
            if (slot is null)
            {
                return null;
            }

            // Build row Span text (skipping leading trivia of first token and trailing trivia of last token) and record pipe positions
            var sb = Scratch;
            sb.Clear();
            var pipes = new List<int>();
            var isFirst = true;
            var lastTrailingLength = 0;
            List<(int Start, int End)>? attributes = null;
            AppendRowSpan(delimiterRow, ref isFirst, ref lastTrailingLength, sb, pipes, ref attributes);
            var characters = sb.AsSpan()[..(sb.Length - lastTrailingLength)];
            string text;
            if (attributes is null)
            {
                text = characters.ToString();
            }
            else
            {
                // The generic attributes of the row, and the text before them in their cell, are not part of its cells
                var blanked = characters.ToArray();
                var blanker = new PipeTableScanner.AttributesBlanker();
                foreach (var (start, end) in attributes)
                {
                    blanker.Blank(blanked, start, Math.Min(end, blanked.Length));
                }

                text = new string(blanked);
            }

            return PipeTableScanner.ReadColumns(text, 0, text.Length, pipes, hasLineEnd: true);

            static void AppendRowSpan(GreenNode node, ref bool isFirst, ref int lastTrailingLength, PooledStringBuilder sb, List<int> pipes, ref List<(int Start, int End)>? attributes)
            {
                if (node is GreenToken token)
                {
                    if (isFirst)
                    {
                        isFirst = false;
                    }
                    else if (token.LeadingTrivia is { } leading)
                    {
                        AppendTriviaText(leading, sb);
                    }

                    if (token.RawKind == (int)SyntaxKind.PipeToken)
                    {
                        pipes.Add(sb.Length);
                    }

                    sb.Append(token.Text);

                    if (token.TrailingTrivia is { } trailing)
                    {
                        var beforeTrailing = sb.Length;
                        AppendTriviaText(trailing, sb);
                        lastTrailingLength = sb.Length - beforeTrailing;
                    }
                    else
                    {
                        lastTrailingLength = 0;
                    }

                    return;
                }

                var s = node.GetSlot(0);
                if (s is null)
                {
                    return;
                }

                if (!s.IsList)
                {
                    AppendRowSpan(s, ref isFirst, ref lastTrailingLength, sb, pipes, ref attributes);
                    return;
                }

                for (var i = 0; i < s.SlotCount; i++)
                {
                    if (s.GetSlot(i) is { } child)
                    {
                        // The leading trivia of the first token is not in the text
                        var start = isFirst ? sb.Length : sb.Length + child.GetLeadingTriviaWidth();
                        AppendRowSpan(child, ref isFirst, ref lastTrailingLength, sb, pipes, ref attributes);
                        if (child.RawKind == (int)SyntaxKind.GenericAttributes)
                        {
                            (attributes ??= []).Add((start, sb.Length - lastTrailingLength));
                        }
                    }
                }
            }
        }

        private void WritePipeTableColumnWidths(List<(MarkdownTableAlignment Alignment, int DashCount)> columns)
        {
            var totalDashCount = 0;
            for (var i = 0; i < columns.Count; i++)
            {
                totalDashCount += columns[i].DashCount;
            }

            if (totalDashCount == 0)
            {
                return;
            }

            var widths = new float[columns.Count];
            var allZeroOrOne = true;
            for (var i = 0; i < columns.Count; i++)
            {
                var width = (float)columns[i].DashCount * 100 / totalDashCount;
                widths[i] = width;
                if (width is not (0.0f or 1.0f))
                {
                    allZeroOrOne = false;
                }
            }

            if (allZeroOrOne)
            {
                return;
            }

            foreach (var width in widths)
            {
                AppendColumnWidth(width);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AppendAlignmentAttribute(MarkdownTableAlignment alignment)
        {
            switch (alignment)
            {
                case MarkdownTableAlignment.Center:
                    _markup.Append(" align=\"center\"");
                    break;
                case MarkdownTableAlignment.Left:
                    _markup.Append(" align=\"left\"");
                    break;
                case MarkdownTableAlignment.Right:
                    _markup.Append(" align=\"right\"");
                    break;
            }
        }

        // Writes the inlines from start to end, or to the last one, without the delimiters and the markers of the node.
        // A line break that only attributes follow ends the text, and is not written, as a hard line break that ends the text, such as
        // the one before a pipe table. In a heading, the line endings are text, and the links back to the references of a footnote
        // come after the line break.
        private void WriteInlines(GreenNode node, int position, MarkdownSyntaxNode? red)
        {
            if (node.GetSlot(0) is not { } slot)
            {
                return;
            }

            if (slot.IsList)
            {
                WriteInlineList(slot, position, red, start: 0, slot.SlotCount, keepTrailingLineBreak: false);
            }
            else if (slot.RawKind == (int)SyntaxKind.TextToken)
            {
                WriteTextToken((GreenToken)slot, position);
            }
            else if (slot.IsToken || slot.RawKind == (int)SyntaxKind.GenericAttributes)
            {
                WriteSingleInline(slot, position, red, keepTrailingLineBreak: false);
            }
            else
            {
                WriteInline(slot, position, GetRedChild(red, slot, 0));
            }
        }

        private void WriteInlines(GreenNode node, int position, MarkdownSyntaxNode? red, int start, int end, bool keepTrailingLineBreak)
        {
            if (node.GetSlot(0) is not { } slot)
            {
                return;
            }

            if (slot.IsList)
            {
                WriteInlineList(slot, position, red, start, Math.Min(slot.SlotCount, end), keepTrailingLineBreak);
            }
            else if (start == 0 && end > 0)
            {
                WriteSingleInline(slot, position, red, keepTrailingLineBreak);
            }
        }

        private void WriteSingleInline(GreenNode child, int position, MarkdownSyntaxNode? red, bool keepTrailingLineBreak)
        {
            if (child.IsToken)
            {
                if (keepTrailingLineBreak || !IsTrailingLineBreak(child.RawKind))
                {
                    WriteToken((GreenToken)child, position);
                }
            }
            else if (child.RawKind != (int)SyntaxKind.GenericAttributes)
            {
                WriteInline(child, position, GetRedChild(red, child, 0));
            }
        }

        private void WriteInlineList(GreenNode slot, int position, MarkdownSyntaxNode? red, int start, int count, bool keepTrailingLineBreak)
        {
            var children = (slot as SyntaxList.WithManyChildren)?.Children;
            var redChildren = red?.GetNodeSlot(0);
            GreenToken? pendingLineBreak = null;
            for (var i = 0; i < start && i < count; i++)
            {
                position += (children is not null ? children[i] : slot.GetSlot(i)!).FullWidth;
            }

            for (var i = start; i < count; i++)
            {
                var child = children is not null ? children[i] : slot.GetSlot(i)!;
                var childPosition = position;
                position += child.FullWidth;
                var kind = child.RawKind;

                // Most of the children are text
                if (kind == (int)SyntaxKind.TextToken)
                {
                    if (pendingLineBreak is not null)
                    {
                        WriteOtherToken(pendingLineBreak, childPosition);
                        pendingLineBreak = null;
                    }

                    WriteTextToken((GreenToken)child, childPosition);
                    continue;
                }

                if (!child.IsToken)
                {
                    if (kind == (int)SyntaxKind.GenericAttributes)
                    {
                        continue;
                    }

                    if (pendingLineBreak is not null)
                    {
                        WriteOtherToken(pendingLineBreak, childPosition);
                        pendingLineBreak = null;
                    }

                    WriteInline(child, childPosition, (MarkdownSyntaxNode?)redChildren?.GetNodeSlot(i));
                    continue;
                }

                if (IsDelimiter(kind))
                {
                    continue;
                }

                if (pendingLineBreak is not null)
                {
                    WriteOtherToken(pendingLineBreak, childPosition);
                    pendingLineBreak = null;
                }

                if (!keepTrailingLineBreak && IsTrailingLineBreak(kind))
                {
                    pendingLineBreak = (GreenToken)child;
                }
                else
                {
                    WriteOtherToken((GreenToken)child, childPosition);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool IsTrailingLineBreak(int kind) => kind == (int)SyntaxKind.HardLineBreakToken || (_genericAttributes && kind == (int)SyntaxKind.LineEndingToken);

        // The tokens that delimit the inlines of a node, which are not part of them
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsDelimiter(int kind) => (SyntaxKind)kind is SyntaxKind.EmphasisDelimiterToken or SyntaxKind.StrikethroughDelimiterToken or SyntaxKind.AtxHeadingMarkerToken or SyntaxKind.AtxHeadingClosingSequenceToken or SyntaxKind.SetextHeadingUnderlineToken or SyntaxKind.ExtensionMarkerToken;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void WriteToken(GreenToken token, int position)
        {
            if (token.RawKind == (int)SyntaxKind.TextToken)
            {
                WriteTextToken(token, position);
            }
            else
            {
                WriteOtherToken(token, position);
            }
        }

        private void WriteOtherToken(GreenToken token, int position)
        {
            switch ((SyntaxKind)token.RawKind)
            {
                case SyntaxKind.OpenBracketToken or SyntaxKind.ExclamationOpenBracketToken or SyntaxKind.CloseBracketToken or SyntaxKind.LinkLabelToken or SyntaxKind.ExtendedAutolinkToken or SyntaxKind.ExtensionTextToken:
                    WriteTextToken(token, position);
                    break;

                case SyntaxKind.EscapedCharacterToken:
                {
                    var text = token.Text.AsSpan();
                    AppendEscaped((_inTableCell ? WithoutTablePipes(text, Scratch) : text)[1..]);
                    break;
                }

                case SyntaxKind.EntityToken:
                {
                    Span<char> buffer = stackalloc char[2];
                    AppendEscaped(HtmlEntities.Decode(token.Text.AsSpan(), buffer));
                    break;
                }

                case SyntaxKind.EmojiToken:
                    AppendEscaped(_options.EmojiMapping.TryGetEmoji(token.Text, out var emoji) ? emoji : token.Text);
                    break;

                case SyntaxKind.SmartyPantToken:
                    var smartyPant = GetSmartyPantHtml(token);
                    _output.Append(_plainText ? MarkdownHtmlRenderer.GetSmartyPantText(smartyPant) : smartyPant);
                    break;

                case SyntaxKind.LineEndingToken when !_hardLineBreaks:
                    // A line ending after a line ending, which only generic attributes separate, is not written. Plain text does not start with one.
                    if (_output.Length == 0 ? !_plainText : _output.LastChar != '\n')
                    {
                        _output.Append('\n');
                    }

                    break;

                case SyntaxKind.HardLineBreakToken or SyntaxKind.LineEndingToken:
                    _markup.Append("<br />");
                    if (!_plainText || _output.Length == 0 || _output.LastChar != '\n')
                    {
                        _output.Append('\n');
                    }

                    break;
            }
        }

        private string GetSmartyPantHtml(GreenToken token)
        {
            var pant = (MarkdownSmartyPant)(token is SyntaxTokenWithValue<int> intToken ? intToken.TypedValue : 0);
            return _rendererOptions.SmartyPants.GetValueOrDefault(pant) ?? MarkdownHtmlRendererOptions.DefaultSmartyPants[pant];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void WriteTextToken(GreenToken token, int position)
        {
            if (_changesText)
            {
                WriteChangedTextToken(token, position);
            }
            else
            {
                AppendEscaped(token.Text);
            }
        }

        private void WriteChangedTextToken(GreenToken token, int position)
        {
            var text = token.Text.AsSpan();
            if (_inTableCell)
            {
                text = WithoutTablePipes(text, Scratch);
            }

            if (position == _trimmedStart && ReferenceEquals(_document, _trimmedDocument))
            {
                text = text.TrimStart(MarkdownHtmlRenderer.PipeTableWhitespace);
            }

            if (position == _trimmedEnd && ReferenceEquals(_document, _trimmedDocument))
            {
                text = text.TrimEnd(MarkdownHtmlRenderer.PipeTableWhitespace);
            }

            AppendEscaped(text);
        }

        // The text of a token of a cell, where \| is a pipe
        private static ReadOnlySpan<char> WithoutTablePipes(ReadOnlySpan<char> text, PooledStringBuilder scratch)
        {
            if (!text.Contains("\\|", StringComparison.Ordinal))
            {
                return text;
            }

            scratch.Clear();
            MarkdownHtmlText.AppendWithoutTablePipes(text, scratch);
            return scratch.AsSpan();
        }

        // The text of a token of the node that is written
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private ReadOnlySpan<char> GetTokenText(GreenToken token) => _nodeInTableCell ? WithoutTablePipes(token.Text, Scratch) : token.Text;

        // The methods that write the inlines and the blocks nested in each other are recursive: what they write around their content is
        // in other methods, so that their frames are small and the deepest documents need less than 1 MB of stack
        private void WriteInline(GreenNode inline, int position, MarkdownSyntaxNode? red)
        {
            if (red is not null && TryWriteInlineWithNodeRenderers(red))
            {
                return;
            }

            switch ((SyntaxKind)inline.RawKind)
            {
                case SyntaxKind.Emphasis:
                    AppendTag("<em>", inline, position);
                    WriteInlines(inline, position, red);
                    _markup.Append("</em>");
                    break;

                case SyntaxKind.StrongEmphasis:
                    AppendTag("<strong>", inline, position);
                    WriteInlines(inline, position, red);
                    _markup.Append("</strong>");
                    break;

                case SyntaxKind.Strikethrough:
                    AppendTag("<del>", inline, position);
                    WriteInlines(inline, position, red);
                    _markup.Append("</del>");
                    break;

                case SyntaxKind.Subscript:
                    WriteEmphasisExtra(inline, position, red, "<sub>", "</sub>");
                    break;

                case SyntaxKind.Superscript:
                    WriteEmphasisExtra(inline, position, red, "<sup>", "</sup>");
                    break;

                case SyntaxKind.Inserted:
                    WriteEmphasisExtra(inline, position, red, "<ins>", "</ins>");
                    break;

                case SyntaxKind.CustomContainerInline:
                    WriteEmphasisExtra(inline, position, red, "<span>", "</span>");
                    break;

                case SyntaxKind.Citation:
                    WriteEmphasisExtra(inline, position, red, "<cite>", "</cite>");
                    break;

                case SyntaxKind.Marked:
                    WriteEmphasisExtra(inline, position, red, "<mark>", "</mark>");
                    break;

                case SyntaxKind.CodeSpan:
                    WriteCodeSpan(inline, position);
                    break;

                case SyntaxKind.Link:
                    WriteLink(inline, position, red);
                    break;

                case SyntaxKind.Image:
                    WriteImage(inline, position, red);
                    break;

                case SyntaxKind.Autolink or SyntaxKind.ExtendedAutolink or SyntaxKind.MarkdigAutolink:
                    WriteAutolink(inline, position);
                    break;

                case SyntaxKind.JiraLink:
                    WriteJiraLink(inline, position);
                    break;

                case SyntaxKind.RawHtml:
                    AppendHtml(GetRawHtml(inline));
                    break;

                case SyntaxKind.Abbreviation:
                    WriteAbbreviation(inline);
                    break;

                case SyntaxKind.ExtensionInline:
                    // The construct of a syntax extension that no node renderer writes: its text and its inlines, without its markers
                    WriteInlines(inline, position, red, start: 0, end: int.MaxValue, keepTrailingLineBreak: true);
                    break;

                case SyntaxKind.FootnoteReference:
                    WriteFootnoteReference(position);
                    break;

                case SyntaxKind.MathInline:
                    WriteMathInline(inline, position);
                    break;
            }
        }

        private void WriteAbbreviation(GreenNode abbreviation)
        {
            var builder = Scratch;
            builder.Clear();
            AppendPlainText(abbreviation, 0, int.MaxValue, builder);
            if (_plainText || !GetAbbreviations(_document).GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(builder.AsSpan(), out var title) || !_limits.TryAddAbbreviation(title))
            {
                AppendEscaped(builder.AsSpan());
                return;
            }

            _markup.Append("<abbr title=\"");
            AppendAttributeEscaped(title);
            _markup.Append("\">");
            AppendEscaped(builder.AsSpan());
            _markup.Append("</abbr>");
        }

        // The inlines are between the two delimiters
        private void WriteEmphasisExtra(GreenNode extra, int position, MarkdownSyntaxNode? red, string openTag, string closeTag)
        {
            AppendTag(openTag, extra, position);
            if (extra.GetSlot(0) is { IsList: true } slot)
            {
                WriteInlines(extra, position, red, start: 1, end: slot.SlotCount - 1, keepTrailingLineBreak: false);
            }

            _markup.Append(closeTag);
        }

        // The start tag of the element of a formula, which has the class math
        private void AppendMathTag(string tag, GreenNode math, int position)
        {
            if (_nodeAttributes is null)
            {
                _markup.Append(tag);
                return;
            }

            _markup.Append(tag.AsSpan(0, tag.IndexOf(' ', StringComparison.Ordinal)));
            AppendAttributes(GetAttributes(math, position), leadingClasses: "math");
            _markup.Append('>');
        }

        private void WriteMathInline(GreenNode math, int position)
        {
            if (_writesMathML)
            {
                WriteMathML(math, position, FindDirectToken(math, SyntaxKind.MathTextToken) is { } mathToken ? GetTokenText(mathToken).ToString() : "", block: false);
                return;
            }

            if (_nodeAttributes is null)
            {
                _markup.Append("<span class=\"math\">\\(");
            }
            else
            {
                AppendMathTag("<span class=\"math\">", math, position);
                _markup.Append("\\(");
            }

            if (FindDirectToken(math, SyntaxKind.MathTextToken) is { } token)
            {
                AppendEscaped(GetTokenText(token));
            }

            _markup.Append("\\)</span>");
        }

        private void WriteCodeSpan(GreenNode code, int position)
        {
            AppendTag("<code>", code, position);
            if (!_nodeInTableCell && code.GetSlot(0) is { IsList: true, SlotCount: 3 } slot && slot.GetSlot(1) is { RawKind: not (int)SyntaxKind.LineEndingToken } token && ((GreenToken)token).Text is [not ' ', ..] text)
            {
                // The most common code is on one line and does not start with a space, which could be removed
                AppendEscaped(text);
            }
            else
            {
                AppendEscaped(GetCode(code));
            }

            _markup.Append("</code>");
        }

        // The tokens between the backticks, whose line endings are spaces, without the space at the start and at the end
        private ReadOnlySpan<char> GetCode(GreenNode code)
        {
            if (code.GetSlot(0) is not { IsList: true, SlotCount: > 2 } slot)
            {
                return [];
            }

            ReadOnlySpan<char> text;
            var count = slot.SlotCount;
            if (count == 3)
            {
                var token = (GreenToken)slot.GetSlot(1)!;
                text = token.RawKind == (int)SyntaxKind.LineEndingToken ? " " : GetTokenText(token);
            }
            else
            {
                var builder = Scratch;
                builder.Clear();
                for (var i = 1; i < count - 1; i++)
                {
                    if (slot.GetSlot(i) is GreenToken token)
                    {
                        if (token.RawKind == (int)SyntaxKind.LineEndingToken)
                        {
                            builder.Append(' ');
                        }
                        else
                        {
                            AppendTokenText(token, builder);
                        }
                    }
                }

                text = builder.AsSpan();
            }

            return text.Length >= 2 && text[0] == ' ' && text[^1] == ' ' && text.ContainsAnyExcept(' ') ? text[1..^1] : text;
        }

        private ReadOnlySpan<char> GetRawHtml(GreenNode html)
        {
            var slot = html.GetSlot(0);
            if (slot is null)
            {
                return [];
            }

            if (slot is GreenToken single)
            {
                return single.RawKind == (int)SyntaxKind.LineEndingToken ? "\n" : GetTokenText(single);
            }

            var builder = Scratch;
            builder.Clear();
            var count = slot.SlotCount;
            for (var i = 0; i < count; i++)
            {
                if (slot.GetSlot(i) is GreenToken token)
                {
                    if (token.RawKind == (int)SyntaxKind.LineEndingToken)
                    {
                        builder.Append('\n');
                    }
                    else
                    {
                        AppendTokenText(token, builder);
                    }
                }
            }

            return builder.AsSpan();
        }

        private void WriteAutolink(GreenNode autolink, int position)
        {
            if (GetFirstDirectToken(autolink) is not { } firstToken)
            {
                return;
            }

            var openInNewWindow = false;
            var optionsRel = true;
            ReadOnlySpan<char> text;
            _markup.Append("<a href=\"");
            switch ((SyntaxKind)autolink.RawKind)
            {
                case SyntaxKind.Autolink:
                    text = GetTokenText(firstToken)[1..^1];
                    var isEmail = text.Contains('@') && !text.Contains(':');
                    AppendNormalizedUrl(isEmail ? "mailto:" : "", text);
                    optionsRel = !isEmail;
                    break;

                case SyntaxKind.MarkdigAutolink:
                    // The text is the email address of mailto: and the number of tel:
                    var url = GetTokenText(firstToken);
                    var scheme = !url.StartsWith("www.", StringComparison.Ordinal) ? "" : _document.Options.AutolinkOptions.UseHttpsForWwwLinks ? "https://" : "http://";
                    AppendNormalizedUrl(scheme, url);
                    text = url.StartsWith("mailto:", StringComparison.Ordinal) ? url[7..] : url.StartsWith("tel:", StringComparison.Ordinal) ? url[4..] : url;
                    openInNewWindow = _options.AutolinkOptions.OpenInNewWindow;
                    break;

                default:
                    // An xmpp: address is a Jabber identifier, which is its own destination
                    var builder = Scratch;
                    builder.Clear();
                    AppendPlainText(autolink, 0, int.MaxValue, builder);
                    text = builder.AsSpan();
                    var isExtendedEmail = firstToken.RawKind != (int)SyntaxKind.ExtendedAutolinkToken && !text.StartsWith("xmpp:", StringComparison.Ordinal);
                    AppendNormalizedUrl(isExtendedEmail ? (text.StartsWith("mailto:", StringComparison.Ordinal) ? "" : "mailto:") : text.StartsWith("www.", StringComparison.Ordinal) ? "http://" : "", text);
                    break;
            }

            _markup.Append('"');
            AppendLinkAttributes(autolink, position, title: null, optionsRel, openInNewWindow);
            _markup.Append('>');
            AppendEscaped(text);
            _markup.Append("</a>");
        }

        private void WriteJiraLink(GreenNode jira, int position)
        {
            if (GetFirstDirectToken(jira) is not { } token)
            {
                return;
            }

            if (_plainText)
            {
                AppendEscaped(token.Text);
                return;
            }

            _markup.Append("<a href=\"");
            AppendNormalizedUrl(_document.Options.JiraLinks.GetDestination(token.Text));
            _markup.Append('"');
            AppendLinkAttributes(jira, position, title: null, optionsRel: true, _options.JiraLinks.OpenInNewWindow);
            _markup.Append('>');
            AppendEscaped(token.Text);
            _markup.Append("</a>");
        }

        private void WriteLink(GreenNode link, int position, MarkdownSyntaxNode? red)
        {
            if (link.GetSlot(0) is not { IsList: true } slot)
            {
                return;
            }

            var closeIndex = GetCloseIndex(slot);
            if (!WriteLinkStart(link, slot, closeIndex, position))
            {
                WriteLinkAsText(slot, position, red);
                return;
            }

            // The text is between the opening bracket and the closing one
            WriteInlines(link, position, red, start: 1, end: closeIndex, keepTrailingLineBreak: false);
            _markup.Append("</a>");
        }

        // The start tag of a link, unless it would copy more from its definition than the limits allow
        private bool WriteLinkStart(GreenNode link, GreenNode slot, int closeIndex, int position)
        {
            // Plain text has the text of the link only. Its target is not read, as many references can have the same long one.
            if (_plainText)
            {
                return true;
            }

            if (!TryReadLinkTarget(slot, closeIndex, isImage: false, out var destination, out var title))
            {
                return false;
            }

            _markup.Append("<a href=\"");
            AppendNormalizedUrl(destination);
            _markup.Append('"');
            AppendLinkAttributes(link, position, title, optionsRel: true, openInNewWindow: false);
            _markup.Append('>');
            return true;
        }

        private void WriteImage(GreenNode image, int position, MarkdownSyntaxNode? red)
        {
            if (image.GetSlot(0) is not { IsList: true } slot)
            {
                return;
            }

            var closeIndex = GetCloseIndex(slot);
            if (_plainText)
            {
                // The target is not read, as for a link
                WriteAltText(image, 1, closeIndex);
                return;
            }

            if (!TryReadLinkTarget(slot, closeIndex, isImage: true, out var destination, out var title))
            {
                WriteLinkAsText(slot, position, red);
                return;
            }

            if (_mediaLinks)
            {
                var url = destination.ToString();
                if (TryWriteMedia(url, image, position))
                {
                    return;
                }

                destination = url;
            }

            _markup.Append("<img src=\"");
            AppendNormalizedUrl(destination);
            _markup.Append('"');
            if (_nodeAttributes is not null)
            {
                AppendAttributes(GetAttributes(image, position), renderedAttributes: string.IsNullOrEmpty(title) ? ImageAttributes : ImageAttributesWithTitle);
            }

            _markup.Append(" alt=\"");
            WriteAltText(image, 1, closeIndex);
            _markup.Append('"');
            AppendTitle(title);
            _markup.Append(" />");
        }

        // The markup that plain text does not write does not grow with the document
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void DiscardMarkup()
        {
            if (_plainText)
            {
                _markup.Clear();
            }
        }

        private void AppendTitle(string? title)
        {
            if (!string.IsNullOrEmpty(title))
            {
                _markup.Append(" title=\"");
                AppendAttributeEscaped(title);
                _markup.Append('"');
            }
        }

        // The destination and the title of a link, or false when a reference would copy more from its definition than the limits allow.
        // The destination can be in the scratch buffer.
        private bool TryReadLinkTarget(GreenNode slot, int closeIndex, bool isImage, out ReadOnlySpan<char> destination, out string? title)
        {
            var count = slot.SlotCount;
            if (closeIndex + 1 < count && slot.GetSlot(closeIndex + 1)!.RawKind == (int)SyntaxKind.OpenParenthesisToken)
            {
                destination = [];
                title = null;
                for (var i = closeIndex + 2; i < count; i++)
                {
                    var child = slot.GetSlot(i)!;
                    if (child.RawKind == (int)SyntaxKind.LinkTitleToken)
                    {
                        title = ReadTitle(GetTokensText(slot, i, count, SyntaxKind.LinkTitleToken));
                        break;
                    }

                    if (child.RawKind == (int)SyntaxKind.LinkDestinationToken)
                    {
                        destination = ReadDestination((GreenToken)child);
                    }
                }

                return true;
            }

            // Reference link: full, collapsed, or shortcut
            var label = Scanners.NormalizeLabel(ReadReferenceLabel(slot, closeIndex, count));
            if (TryGetLinkReferenceDefinition(label, out var definition))
            {
                destination = definition.Destination;
                title = definition.Title;
                return _limits.TryAddReference(definition.Destination.Length + (definition.Title?.Length ?? 0));
            }

            title = null;
            if (GetHeadingIdByLabel(label) is { } headingId)
            {
                destination = !isImage && _rendererOptions.IdPrefix is { Length: > 0 } idPrefix ? "#" + idPrefix + headingId : MarkdownText.Unescape("#" + headingId);
                return _limits.TryAddReference(headingId.Length);
            }

            destination = [];
            return true;
        }

        private ReadOnlySpan<char> ReadDestination(GreenToken token)
        {
            var destination = _nodeInTableCell && token.Text.Contains("\\|", StringComparison.Ordinal) ? token.Text.Replace("\\|", "|", StringComparison.Ordinal) : token.Text;
            if (destination is ['<', .., '>'])
            {
                destination = destination[1..^1];
            }

            return destination.AsSpan().ContainsAny('\\', '&') ? MarkdownText.Unescape(destination) : destination;
        }

        private static string? ReadTitle(string title) => title.Length < 2 ? null : MarkdownText.Unescape(title[1..^1]);

        // A reference that would copy more from its definition than the limits allow: the brackets, the text and the label
        private void WriteLinkAsText(GreenNode slot, int position, MarkdownSyntaxNode? red)
        {
            for (var i = 0; i < slot.SlotCount; i++)
            {
                var child = slot.GetSlot(i)!;
                if (child is GreenToken token)
                {
                    WriteToken(token, position);
                }
                else
                {
                    WriteInline(child, position, GetRedChild(red, slot, i));
                }

                position += child.FullWidth;
            }
        }

        // A URL that starts with a scheme
        private void AppendNormalizedUrl(string prefix, ReadOnlySpan<char> uri)
        {
            if (_plainText)
            {
                return;
            }

            if (prefix.Length == 0)
            {
                AppendNormalizedUrl(uri);
                return;
            }

            var builder = UrlScratch;
            builder.Clear();
            builder.Append(prefix).Append(uri);
            AppendNormalizedUrlFromScratch(builder);
        }

        private string ReadReferenceLabel(GreenNode slot, int closeIndex, int count)
        {
            // Check for full reference link ([text][label])
            if (closeIndex + 1 < count)
            {
                var hasLabelToken = false;
                for (var i = closeIndex + 1; i < count; i++)
                {
                    if (slot.GetSlot(i)!.RawKind == (int)SyntaxKind.LinkLabelToken)
                    {
                        hasLabelToken = true;
                        break;
                    }
                }

                if (hasLabelToken)
                {
                    return GetTokensText(slot, closeIndex + 1, count, SyntaxKind.LinkLabelToken);
                }
            }

            // Collapsed or shortcut reference link: all descendant tokens between 1 and closeIndex
            var sb = Scratch;
            sb.Clear();
            for (var i = 1; i < closeIndex; i++)
            {
                AppendAllDescendantTokenTexts(slot.GetSlot(i)!, sb);
            }

            return sb.ToString();
        }

        private void AppendAllDescendantTokenTexts(GreenNode node, PooledStringBuilder sb)
        {
            if (node is GreenToken token)
            {
                AppendTokenText(token, sb);
                return;
            }

            var s = node.GetSlot(0);
            if (s is null)
            {
                return;
            }

            if (!s.IsList)
            {
                AppendAllDescendantTokenTexts(s, sb);
                return;
            }

            for (var i = 0; i < s.SlotCount; i++)
            {
                AppendAllDescendantTokenTexts(s.GetSlot(i)!, sb);
            }
        }

        private void AppendTokenText(GreenToken token, PooledStringBuilder sb)
        {
            if (_nodeInTableCell && token.Text.Contains("\\|", StringComparison.Ordinal))
            {
                MarkdownHtmlText.AppendWithoutTablePipes(token.Text.AsSpan(), sb);
            }
            else
            {
                sb.Append(token.Text);
            }
        }

        private string GetTokensText(GreenNode slot, int start, int end, SyntaxKind kind)
        {
            string? first = null;
            PooledStringBuilder? sb = null;
            var prevIsKind = false;
            try
            {
                for (var i = start; i < end; i++)
                {
                    if (slot.GetSlot(i) is not GreenToken token)
                    {
                        continue;
                    }

                    if (token.RawKind == (int)kind)
                    {
                        var text = _nodeInTableCell && token.Text.Contains("\\|", StringComparison.Ordinal)
                            ? token.Text.Replace("\\|", "|", StringComparison.Ordinal)
                            : token.Text;
                        if (first is null)
                        {
                            first = text;
                        }
                        else
                        {
                            if (sb is null)
                            {
                                sb = new PooledStringBuilder(first.Length + text.Length + 8);
                                sb.Append(first);
                            }

                            sb.Append(text);
                        }

                        prevIsKind = true;
                    }
                    else
                    {
                        if (token.RawKind == (int)SyntaxKind.LineEndingToken && prevIsKind)
                        {
                            if (sb is null && first is not null)
                            {
                                sb = new PooledStringBuilder(first.Length + 16);
                                sb.Append(first);
                            }

                            sb?.Append('\n');
                        }

                        prevIsKind = false;
                    }
                }

                if (sb is not null)
                {
                    return sb.ToString();
                }
            }
            finally
            {
                sb?.Dispose();
            }

            return first ?? "";
        }

        private bool TryGetLinkReferenceDefinition(string normalizedLabel, out MarkdownGreenLinkDefinition definition)
        {
            // The content of a cell of a grid table can use the definitions of the document of the table
            for (var document = _document; document is not null; document = document.Container)
            {
                if (GetLinkReferenceDefinitions(document).TryGetValue(normalizedLabel, out definition))
                {
                    return true;
                }
            }

            definition = default;
            return false;
        }

        private Dictionary<string, MarkdownGreenLinkDefinition> GetLinkReferenceDefinitions(MarkdownGreenDocument document)
        {
            if (document.LinkReferenceDefinitions is { } existing)
            {
                return existing;
            }

            // The definitions are in no cell of a table
            var nodeInTableCell = _nodeInTableCell;
            _nodeInTableCell = false;
            var definitions = new Dictionary<string, MarkdownGreenLinkDefinition>(StringComparer.Ordinal);
            if (document.Root is { } root)
            {
                CollectLinkReferenceDefinitions(root, definitions);
            }

            _nodeInTableCell = nodeInTableCell;
            document.LinkReferenceDefinitions = definitions;
            return definitions;
        }

        private void CollectLinkReferenceDefinitions(GreenNode container, Dictionary<string, MarkdownGreenLinkDefinition> definitions)
        {
            if (container.GetSlot(0) is not { } slot)
            {
                return;
            }

            var children = (slot as SyntaxList.WithManyChildren)?.Children;
            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                var child = children is not null ? children[i] : GetChild(slot, i);
                var kind = (SyntaxKind)child.RawKind;
                if (kind == SyntaxKind.LinkReferenceDefinition)
                {
                    AddLinkReferenceDefinition(child, definitions);
                }
                else if (IsBlockContainer(kind))
                {
                    CollectLinkReferenceDefinitions(child, definitions);
                }
            }
        }

        private void AddLinkReferenceDefinition(GreenNode definition, Dictionary<string, MarkdownGreenLinkDefinition> definitions)
        {
            if (definition.GetSlot(0) is not { IsList: true } slot)
            {
                return;
            }

            var label = Scanners.NormalizeLabel(GetTokensText(slot, 0, slot.SlotCount, SyntaxKind.LinkLabelToken));
            if (definitions.ContainsKey(label))
            {
                return;
            }

            var destination = FindDirectToken(definition, SyntaxKind.LinkDestinationToken)?.Text ?? "";
            if (destination is ['<', .., '>'])
            {
                destination = destination[1..^1];
            }

            definitions.Add(label, new MarkdownGreenLinkDefinition(MarkdownText.Unescape(destination), ReadTitle(GetTokensText(slot, 0, slot.SlotCount, SyntaxKind.LinkTitleToken))));
        }

        // The title of each abbreviation of a document: the last definition of a label wins. The content of a cell of a grid table does
        // not use the definitions of the document of the table.
        private static Dictionary<string, string> GetAbbreviations(MarkdownGreenDocument document)
        {
            if (document.Abbreviations is { } existing)
            {
                return existing;
            }

            var abbreviations = new Dictionary<string, string>(StringComparer.Ordinal);
            if (document.Root is { } root)
            {
                CollectAbbreviations(root, abbreviations);
            }

            document.Abbreviations = abbreviations;
            return abbreviations;
        }

        private static void CollectAbbreviations(MarkdownNode container, Dictionary<string, string> abbreviations)
        {
            if ((container.RareKinds & MarkdownRareKinds.Abbreviation) == MarkdownRareKinds.None || container.GetSlot(0) is not { } slot)
            {
                return;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                if (GetChild(slot, i) is not MarkdownNode child)
                {
                    continue;
                }

                if (child.RawKind == (int)SyntaxKind.AbbreviationDefinition)
                {
                    var label = Scanners.NormalizeAbbreviationLabel(FindDirectToken(child, SyntaxKind.AbbreviationLabelToken)?.Text ?? "");
                    abbreviations[label] = FindDirectToken(child, SyntaxKind.AbbreviationTextToken)?.Text ?? "";
                }
                else if (IsBlockContainer((SyntaxKind)child.RawKind))
                {
                    CollectAbbreviations(child, abbreviations);
                }
            }
        }

        // The identifier of a heading of the document, or null when it has none. The headings are most often written in the order of
        // the text: the one after the last heading is searched first.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private string? GetHeadingId(int position)
        {
            // The headings are most often written in order
            var index = _headingIndex;
            if (_document.Headings is { } headings && (uint)index < (uint)headings.Length && headings[index].Position == position)
            {
                _headingIndex = index + 1;
                return headings[index].Id;
            }

            return FindHeadingId(position);
        }

        private string? FindHeadingId(int position)
        {
            var headings = GetHeadings(_document);
            var index = _headingIndex;
            if (index >= headings.Length || headings[index].Position != position)
            {
                index = FindHeading(headings, position);
                if (index < 0)
                {
                    return null;
                }
            }

            _headingIndex = index + 1;
            return headings[index].Id;
        }

        private static int FindHeading(MarkdownGreenHeading[] headings, int position)
        {
            var low = 0;
            var high = headings.Length - 1;
            while (low <= high)
            {
                var middle = (low + high) >> 1;
                if (headings[middle].Position == position)
                {
                    return middle;
                }

                if (headings[middle].Position < position)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }

            return -1;
        }

        // The identifier of the heading that a reference link without definition links to: the last one whose first line has the label
        private string? GetHeadingIdByLabel(string normalizedLabel)
        {
            var document = _document;
            var options = document.Options;
            if (!options.Extensions.HasFlag(MarkdownExtensions.AutoIdentifiers) || !options.AutoIdentifierOptions.HasFlag(MarkdownAutoIdentifierOptions.AutoLink))
            {
                return null;
            }

            if (document.HeadingsByLabel is not { } headings)
            {
                headings = new Dictionary<string, string>(StringComparer.Ordinal);
                var genericAttributes = options.Extensions.HasFlag(MarkdownExtensions.GenericAttributes);
                foreach (var heading in GetHeadings(document))
                {
                    // A label has a character that is not whitespace
                    if (Scanners.NormalizeLabel(GetHeadingFirstLineLabel(heading.Node, genericAttributes)) is { Length: > 0 } label)
                    {
                        headings[label] = heading.Id;
                    }
                }

                document.HeadingsByLabel = headings;
            }

            return headings.GetValueOrDefault(normalizedLabel);
        }

        // The headings of a document and their identifiers, sorted by position. The headings of the content of the cells of the grid
        // tables get their identifiers with the ones of the document of the table, which they are unique with.
        private MarkdownGreenHeading[] GetHeadings(MarkdownGreenDocument document)
        {
            if (document.Headings is { } existing)
            {
                return existing;
            }

            var outermost = GetOutermostDocument(document);
            if (outermost.Headings is null)
            {
                CollectHeadings(outermost);
            }

            if (document.Headings is null)
            {
                // The document is made from the content of a cell, such as an edit of it: it is not in the document of the table
                CollectHeadings(document);
            }

            return document.Headings!;
        }

        private void CollectHeadings(MarkdownGreenDocument document)
        {
            var collector = new HeadingCollector();
            var headings = new List<MarkdownGreenHeading>();
            if (document.Root is { } root)
            {
                collector.AddExplicitIds(document);
                CollectHeadings(document, root, position: 0, headings, collector);
                if (collector.HasFootnotes)
                {
                    headings.Sort((left, right) => left.Position.CompareTo(right.Position));
                }
            }

            // The headings of the cells of an edited cell are read again when they are written alone
            if (document.Container is null)
            {
                foreach (var (cell, cellHeadings) in collector.CellHeadings)
                {
                    cell.Headings = cellHeadings;
                }
            }

            document.Headings = headings.ToArray();
        }

        private sealed class HeadingCollector
        {
            private readonly HashSet<string> _used = new(StringComparer.Ordinal);
            private Dictionary<string, int>? _lastSuffixes;
            private Dictionary<(MarkdownGreenDocument Document, MarkdownGreenNodeKey Heading), string>? _explicitIds;

            /// <summary>Gets or sets a value indicating whether the footnotes are read, where the first one is.</summary>
            public bool HasFootnotes { get; set; }

            /// <summary>Gets the headings of the content of the cells of the grid tables.</summary>
            public List<(MarkdownGreenDocument Document, MarkdownGreenHeading[] Headings)> CellHeadings { get; } = [];

            // The ids of the generic attributes of the elements, which the generated identifiers are unique with. The id of the last
            // attributes of an element wins.
            public void AddExplicitIds(MarkdownGreenDocument document)
            {
                AddExplicitIdsOf(document);
                if (_explicitIds is not null)
                {
                    _used.UnionWith(_explicitIds.Values);
                }
            }

            private void AddExplicitIdsOf(MarkdownGreenDocument document)
            {
                if (document.Root is not { } root || !document.Options.Extensions.HasFlag(MarkdownExtensions.GenericAttributes))
                {
                    return;
                }

                if ((root.RareKinds & MarkdownRareKinds.GenericAttributes) != MarkdownRareKinds.None)
                {
                    foreach (var item in GetGenericAttributes(document).Items)
                    {
                        if (item.Attributes.Id is { } id)
                        {
                            (_explicitIds ??= [])[(document, item.Target)] = id;
                        }
                    }
                }

                foreach (var cell in GetCellDocuments(document))
                {
                    AddExplicitIdsOf(cell);
                }
            }

            public string? GetExplicitId(MarkdownGreenDocument document, GreenNode heading, int position) => _explicitIds?.GetValueOrDefault((document, new MarkdownGreenNodeKey(heading, position)));

            // An identifier that no other heading has: the suffixes below the last one used for the same text are all taken
            public string CreateUniqueId(string id)
            {
                if (_used.Add(id))
                {
                    return id;
                }

                _lastSuffixes ??= new Dictionary<string, int>(StringComparer.Ordinal);
                var suffix = _lastSuffixes.GetValueOrDefault(id);
                string uniqueId;
                do
                {
                    suffix++;
                    uniqueId = id + "-" + suffix.ToString(CultureInfo.InvariantCulture);
                }
                while (!_used.Add(uniqueId));

                _lastSuffixes[id] = suffix;
                return uniqueId;
            }
        }

        private void CollectHeadings(MarkdownGreenDocument document, GreenNode container, int position, List<MarkdownGreenHeading> headings, HeadingCollector collector)
        {
            if (container.GetSlot(0) is not { } slot)
            {
                return;
            }

            var children = (slot as SyntaxList.WithManyChildren)?.Children;
            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                var child = children is not null ? children[i] : GetChild(slot, i);
                var kind = (SyntaxKind)child.RawKind;
                if (kind is SyntaxKind.AtxHeading or SyntaxKind.SetextHeading)
                {
                    var id = collector.GetExplicitId(document, child, position) ?? (document.Options.Extensions.HasFlag(MarkdownExtensions.AutoIdentifiers) ? CreateHeadingId(document, child, collector) : null);
                    if (id is not null)
                    {
                        headings.Add(new MarkdownGreenHeading(child, position, id));
                    }
                }
                else if (kind == SyntaxKind.FootnoteDefinition)
                {
                    if (!collector.HasFootnotes)
                    {
                        collector.HasFootnotes = true;
                        var footnotePosition = position;
                        for (var j = i; j < count; j++)
                        {
                            var footnote = GetChild(slot, j);
                            if (footnote.RawKind == (int)SyntaxKind.FootnoteDefinition)
                            {
                                CollectHeadings(document, footnote, footnotePosition, headings, collector);
                            }

                            footnotePosition += footnote.FullWidth;
                        }
                    }
                }
                else if (kind == SyntaxKind.GridTable)
                {
                    foreach (var cell in GetCellDocuments(document, child, position))
                    {
                        var cellHeadings = new List<MarkdownGreenHeading>();
                        if (cell.Root is { } root)
                        {
                            CollectHeadings(cell, root, position: 0, cellHeadings, collector);
                        }

                        collector.CellHeadings.Add((cell, cellHeadings.ToArray()));
                    }
                }
                else if (IsBlockContainer(kind))
                {
                    CollectHeadings(document, child, position, headings, collector);
                }

                position += child.FullWidth;
            }
        }

        private string CreateHeadingId(MarkdownGreenDocument document, GreenNode heading, HeadingCollector collector)
        {
            // The text of a heading is read with the options of its document, and it is in no cell of a table of GFM
            var currentDocument = _document;
            var nodeInTableCell = _nodeInTableCell;
            _document = document;
            _nodeInTableCell = false;
            var builder = Scratch;
            builder.Clear();
            AppendIdentifierText(heading, 0, int.MaxValue, builder);
            var id = HeadingIdentifier.Create(builder.AsSpan(), document.Options.AutoIdentifierOptions);
            _document = currentDocument;
            _nodeInTableCell = nodeInTableCell;
            return collector.CreateUniqueId(id.Length == 0 ? "section" : id);
        }

        // The text of the first line of a heading, without its markers and its generic attributes
        private string GetHeadingFirstLineLabel(GreenNode heading, bool genericAttributes)
        {
            var builder = Scratch;
            builder.Clear();
            if (heading.GetSlot(0) is { } slot)
            {
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    var child = GetChild(slot, i);
                    if (IsDelimiter(child.RawKind) || child.RawKind == (int)SyntaxKind.AttributesTrailingTextToken || IsBlockLineAttributes(child))
                    {
                        continue;
                    }

                    // The trivia before the heading, such as a blank line, is not part of its first line
                    var skipLeadingTrivia = builder.Length == 0;
                    AppendFullText(child, ref skipLeadingTrivia, builder);
                }
            }

            // Attributes can end with the line ending
            var text = builder.AsSpan();
            var lineEnd = text.IndexOfAny('\r', '\n');
            var label = (lineEnd < 0 ? text : text[..lineEnd]).ToString();
            return genericAttributes ? HeadingIdentifier.GetLabelWithoutAttributes(label, 0, label.Length) : label;
        }

        // Whether a node is the generic attributes of the first line of a block, which their first token says
        private static bool IsBlockLineAttributes(GreenNode node) => node.RawKind == (int)SyntaxKind.GenericAttributes && GetFirstDirectToken(node) is SyntaxTokenWithValue<int> { TypedValue: 3 };

        private static void AppendFullText(GreenNode node, ref bool skipLeadingTrivia, PooledStringBuilder builder)
        {
            if (node is GreenToken token)
            {
                if (skipLeadingTrivia)
                {
                    skipLeadingTrivia = false;
                }
                else if (token.LeadingTrivia is { } leading)
                {
                    AppendTriviaText(leading, builder);
                }

                builder.Append(token.Text);
                if (token.TrailingTrivia is { } trailing)
                {
                    AppendTriviaText(trailing, builder);
                }

                return;
            }

            if (node.GetSlot(0) is not { } slot)
            {
                return;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                AppendFullText(GetChild(slot, i), ref skipLeadingTrivia, builder);
            }
        }

        // The text that the identifier of a heading is made from: its plain text, without the characters of SmartyPants and the inlines
        // of some extensions, such as math and footnote references
        private void AppendIdentifierText(GreenNode node, int start, int end, PooledStringBuilder builder)
        {
            if (node.GetSlot(0) is not { } slot)
            {
                return;
            }

            var count = Math.Min(slot.IsList ? slot.SlotCount : 1, end);
            for (var i = start; i < count; i++)
            {
                var child = GetChild(slot, i);
                if (child is GreenToken token)
                {
                    if (token.RawKind != (int)SyntaxKind.SmartyPantToken)
                    {
                        AppendPlainTextToken(token, builder);
                    }

                    continue;
                }

                if (HasInlines(child, out var firstInline, out var endInline))
                {
                    AppendIdentifierText(child, firstInline, endInline, builder);
                }
                else if (child.RawKind is not ((int)SyntaxKind.MathInline or (int)SyntaxKind.JiraLink))
                {
                    AppendPlainTextNode(child, builder);
                }
            }
        }

        // Whether the text of an inline is the one of inlines, and where they are: the delimiters around them have no text
        private static bool HasInlines(GreenNode inline, out int start, out int end)
        {
            start = 0;
            end = int.MaxValue;
            switch ((SyntaxKind)inline.RawKind)
            {
                case SyntaxKind.Emphasis or SyntaxKind.StrongEmphasis or SyntaxKind.Strikethrough or SyntaxKind.ExtensionInline:
                    return true;

                case SyntaxKind.Subscript or SyntaxKind.Superscript or SyntaxKind.Inserted or SyntaxKind.Marked or SyntaxKind.CustomContainerInline or SyntaxKind.Citation:
                    start = 1;
                    end = inline.GetSlot(0) is { IsList: true } extraSlot ? extraSlot.SlotCount - 1 : 0;
                    return true;

                case SyntaxKind.Link or SyntaxKind.Image:
                    start = 1;
                    end = inline.GetSlot(0) is { IsList: true } linkSlot ? GetCloseIndex(linkSlot) : 0;
                    return true;

                default:
                    return false;
            }
        }

        // The text of the description of an image, where the characters of SmartyPants are written as they are rendered, and raw HTML
        // as text, except in plain text, which has no HTML
        private void WriteAltText(GreenNode node, int start, int end)
        {
            if (node.GetSlot(0) is not { } slot)
            {
                return;
            }

            var count = Math.Min(slot.IsList ? slot.SlotCount : 1, end);
            for (var i = start; i < count; i++)
            {
                var child = GetChild(slot, i);
                if (child.RawKind == (int)SyntaxKind.SmartyPantToken)
                {
                    // The default replacements are entities, which an attribute can have as they are
                    var smartyPant = GetSmartyPantHtml((GreenToken)child);
                    if (_plainText || smartyPant.AsSpan().ContainsAny('<', '>', '"'))
                    {
                        AppendEscaped(MarkdownHtmlRenderer.GetSmartyPantText(smartyPant));
                    }
                    else
                    {
                        _output.Append(smartyPant);
                    }
                }
                else if (child is GreenToken token)
                {
                    var builder = Scratch;
                    builder.Clear();
                    AppendPlainTextToken(token, builder);
                    AppendEscaped(builder.AsSpan());
                }
                else if (HasInlines(child, out var firstInline, out var endInline))
                {
                    WriteAltText(child, firstInline, endInline);
                }
                else if (child.RawKind == (int)SyntaxKind.RawHtml)
                {
                    // Plain text has no HTML, even in the text of an image
                    if (!_plainText)
                    {
                        AppendEscaped(GetRawHtml(child));
                    }
                }
                else
                {
                    var builder = Scratch;
                    builder.Clear();
                    AppendPlainTextNode(child, builder);
                    AppendEscaped(builder.AsSpan());
                }
            }
        }

        private void AppendPlainText(GreenNode node, int start, int end, PooledStringBuilder builder)
        {
            if (node.GetSlot(0) is not { } slot)
            {
                return;
            }

            var count = Math.Min(slot.IsList ? slot.SlotCount : 1, end);
            for (var i = start; i < count; i++)
            {
                var child = GetChild(slot, i);
                if (child is GreenToken token)
                {
                    AppendPlainTextToken(token, builder);
                }
                else
                {
                    AppendPlainTextNode(child, builder);
                }
            }
        }

        private void AppendPlainTextNode(GreenNode node, PooledStringBuilder builder)
        {
            if (HasInlines(node, out var start, out var end))
            {
                AppendPlainText(node, start, end, builder);
                return;
            }

            switch ((SyntaxKind)node.RawKind)
            {
                case SyntaxKind.CodeSpan:
                    AppendCodeSpanPlainText(node, builder);
                    break;

                case SyntaxKind.Autolink or SyntaxKind.MarkdigAutolink:
                    AppendAutolinkPlainText(node, builder);
                    break;

                case SyntaxKind.ExtendedAutolink or SyntaxKind.Abbreviation:
                    AppendPlainText(node, 0, int.MaxValue, builder);
                    break;

                case SyntaxKind.JiraLink:
                    builder.Append(GetFirstDirectToken(node)?.Text);
                    break;

                case SyntaxKind.MathInline:
                    if (FindDirectToken(node, SyntaxKind.MathTextToken) is { } mathToken)
                    {
                        AppendTokenText(mathToken, builder);
                    }

                    break;
            }
        }

        private void AppendPlainTextToken(GreenToken token, PooledStringBuilder builder)
        {
            switch ((SyntaxKind)token.RawKind)
            {
                case SyntaxKind.TextToken or SyntaxKind.OpenBracketToken or SyntaxKind.ExclamationOpenBracketToken or SyntaxKind.CloseBracketToken or SyntaxKind.ExtendedAutolinkToken or SyntaxKind.ExtensionTextToken:
                    AppendTokenText(token, builder);
                    break;

                case SyntaxKind.EscapedCharacterToken:
                    // In a cell, the text of \| is a pipe, whose first character is removed too
                    if (!_nodeInTableCell || !token.Text.StartsWith("\\|", StringComparison.Ordinal))
                    {
                        builder.Append(token.Text.AsSpan(1));
                    }

                    break;

                case SyntaxKind.EntityToken:
                {
                    Span<char> buffer = stackalloc char[2];
                    builder.Append(HtmlEntities.Decode(token.Text.AsSpan(), buffer));
                    break;
                }

                case SyntaxKind.EmojiToken:
                    builder.Append(_document.Options.EmojiMapping.TryGetEmoji(token.Text, out var emoji) ? emoji : token.Text);
                    break;

                case SyntaxKind.SmartyPantToken:
                    builder.Append((MarkdownSmartyPant)(token is SyntaxTokenWithValue<int> intToken ? intToken.TypedValue : 0) switch
                    {
                        MarkdownSmartyPant.LeftQuote => '\u2018',
                        MarkdownSmartyPant.RightQuote => '\u2019',
                        MarkdownSmartyPant.LeftDoubleQuote => '\u201C',
                        MarkdownSmartyPant.RightDoubleQuote => '\u201D',
                        MarkdownSmartyPant.LeftAngleQuote => '\u00AB',
                        MarkdownSmartyPant.RightAngleQuote => '\u00BB',
                        MarkdownSmartyPant.Ellipsis => '\u2026',
                        MarkdownSmartyPant.EnDash => '\u2013',
                        _ => '\u2014',
                    });
                    break;

                case SyntaxKind.LineEndingToken or SyntaxKind.HardLineBreakToken:
                    builder.Append('\n');
                    break;
            }
        }

        private void AppendCodeSpanPlainText(GreenNode code, PooledStringBuilder builder)
        {
            if (code.GetSlot(0) is not { IsList: true, SlotCount: > 2 } slot)
            {
                return;
            }

            var start = builder.Length;
            for (var i = 1; i < slot.SlotCount - 1; i++)
            {
                if (slot.GetSlot(i) is GreenToken token)
                {
                    if (token.RawKind == (int)SyntaxKind.LineEndingToken)
                    {
                        builder.Append(' ');
                    }
                    else
                    {
                        AppendTokenText(token, builder);
                    }
                }
            }

            var text = builder.AsSpan()[start..];
            if (text.Length >= 2 && text[0] == ' ' && text[^1] == ' ' && text.ContainsAnyExcept(' '))
            {
                builder.Remove(builder.Length - 1, 1);
                builder.Remove(start, 1);
            }
        }

        private void AppendAutolinkPlainText(GreenNode autolink, PooledStringBuilder builder)
        {
            if (GetFirstDirectToken(autolink) is not { } token)
            {
                return;
            }

            var start = builder.Length;
            AppendTokenText(token, builder);
            var text = builder.AsSpan()[start..];
            if (autolink.RawKind == (int)SyntaxKind.Autolink)
            {
                builder.Remove(builder.Length - 1, 1);
                builder.Remove(start, 1);
            }
            else
            {
                builder.Remove(start, text.StartsWith("mailto:", StringComparison.Ordinal) ? 7 : text.StartsWith("tel:", StringComparison.Ordinal) ? 4 : 0);
            }
        }

        private bool TryWriteMedia(string url, GreenNode image, int position)
        {
            var originalUrl = url;
            var isSchemaRelative = url.StartsWith("//", StringComparison.Ordinal);
            if (isSchemaRelative)
            {
                url = "https:" + url;
            }

            if (!Uri.TryCreate(url, UriKind.RelativeOrAbsolute, out var uri))
            {
                return false;
            }

            var mediaOptions = _rendererOptions.MediaLinks;
            if (uri.IsAbsoluteUri && IsHttpOrHttps(uri))
            {
                string? uriHost = null;
                foreach (var host in mediaOptions.Hosts)
                {
                    var handled = host is MarkdownMediaHost.MediaHost knownHost
                        ? knownHost.TryHandle(uri, uriHost ??= uri.Host, out var iframeUrl)
                        : host.TryHandle(uri, isSchemaRelative, out iframeUrl);
                    if (!handled)
                    {
                        continue;
                    }

                    if (!Uri.TryCreate(iframeUrl, UriKind.Absolute, out var iframeUri) || !IsHttpOrHttps(iframeUri))
                    {
                        return false;
                    }

                    _markup.Append("<iframe src=\"");
                    AppendNormalizedUrl(iframeUrl);
                    _markup.Append('"');
                    var frameAttributes = GetAttributes(image, position)?.Clone() ?? new NodeAttributes();
                    frameAttributes.AddProperty("width", mediaOptions.Width, ifNotEmpty: true);
                    frameAttributes.AddProperty("height", mediaOptions.Height, ifNotEmpty: true);
                    frameAttributes.AddClass(mediaOptions.Class);
                    frameAttributes.AddClass(host.Class);
                    frameAttributes.AddProperty("frameborder", "0");
                    if (host.AllowFullScreen)
                    {
                        frameAttributes.AddProperty("allowfullscreen", value: null);
                    }

                    AppendAttributes(frameAttributes, renderedAttributes: FrameAttributes);
                    _markup.Append("></iframe>");
                    return true;
                }
            }

            var path = uri.IsAbsoluteUri ? uri.GetComponents(UriComponents.Path, UriFormat.Unescaped) : uri.ToString();
            var lastDot = path.AsSpan().LastIndexOf('.');
            if (lastDot < 0 || !MarkdownHtmlRenderer.TryGetMimeType(mediaOptions.ExtensionToMimeType, path.AsSpan(lastDot), out var mimeType))
            {
                return false;
            }

            var isAudio = mimeType.StartsWith("audio", StringComparison.Ordinal);
            var tag = isAudio ? "audio" : "video";
            _markup.Append('<').Append(tag);
            var mediaAttributes = GetAttributes(image, position)?.Clone() ?? new NodeAttributes();
            mediaAttributes.AddProperty("width", mediaOptions.Width);
            if (!isAudio)
            {
                mediaAttributes.AddProperty("height", mediaOptions.Height);
            }

            if (mediaOptions.AddControls)
            {
                mediaAttributes.AddProperty("controls", value: null);
            }

            mediaAttributes.AddClass(mediaOptions.Class);
            AppendAttributes(mediaAttributes);
            _markup.Append("><source type=\"");
            AppendAttributeEscaped(mimeType);
            _markup.Append("\" src=\"");
            AppendNormalizedUrl(originalUrl.AsSpan());
            _markup.Append("\"></source></").Append(tag).Append('>');
            return true;

            static bool IsHttpOrHttps(Uri uri) => uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
        }

        private void AppendNormalizedUrl(ReadOnlySpan<char> uri) => MarkdownHtmlText.AppendUrl(_markup, uri, _rendererOptions, ref _urlScratch);

        private void AppendNormalizedUrlFromScratch(PooledStringBuilder sb) => MarkdownHtmlText.AppendUrlFromScratch(_markup, sb, _rendererOptions, ref _urlScratch);

        private void AppendHtml(ReadOnlySpan<char> html, bool followedByLineEnding = false) => MarkdownHtmlText.AppendHtml(_markup, html, _tagFilter, followedByLineEnding);

        private void AppendSoftEscaped(scoped ReadOnlySpan<char> text)
        {
            if (_plainText)
            {
                AppendWithoutNullCharacters(text);
            }
            else
            {
                MarkdownHtmlText.AppendSoftEscaped(_output, text);
            }
        }

        private void AppendPrefixedId(string id)
        {
            if (_rendererOptions.IdPrefix is { Length: > 0 } prefix)
            {
                AppendAttributeEscaped(prefix);
            }

            AppendAttributeEscaped(id);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void AppendEscaped(scoped ReadOnlySpan<char> text)
        {
            if (_plainText)
            {
                AppendWithoutNullCharacters(text);
            }
            else
            {
                _output.AppendHtmlEscaped(text);
            }
        }

        // Plain text is written as it is
        private void AppendWithoutNullCharacters(scoped ReadOnlySpan<char> text)
        {
            while (text.IndexOf('\0') is >= 0 and var index)
            {
                _output.Append(text[..index]);
                _output.Append('\uFFFD');
                text = text[(index + 1)..];
            }

            _output.Append(text);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AppendAttributeEscaped(scoped ReadOnlySpan<char> text) => _markup.AppendHtmlEscaped(text);

        // --- Green tree utility helpers ---

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool IsBlock(GreenNode node) => node.RawKind is >= (int)SyntaxKind.Document and <= (int)SyntaxKind.ExtensionBlock;

        // Whether the syntax nodes of a kind are blocks: the document and the parts of the tables are not
        private static bool IsBlockSyntax(SyntaxKind kind) => kind is > SyntaxKind.Document and <= SyntaxKind.ExtensionBlock and not (SyntaxKind.TableHeaderRow or SyntaxKind.TableDelimiterRow or SyntaxKind.TableRow or SyntaxKind.TableCell);

        private static bool IsBlockContainer(SyntaxKind kind) => kind is SyntaxKind.Document or SyntaxKind.BlockQuote or SyntaxKind.Alert or SyntaxKind.List or SyntaxKind.ListItem or SyntaxKind.FootnoteDefinition or SyntaxKind.CustomContainer or SyntaxKind.DefinitionList or SyntaxKind.DefinitionItem or SyntaxKind.Figure or SyntaxKind.Footer or SyntaxKind.ExtensionBlock;

        private static GreenNode? GetFirstBlock(GreenNode node)
        {
            if (node.GetSlot(0) is { } slot)
            {
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    if (GetChild(slot, i) is var child && IsBlock(child))
                    {
                        return child;
                    }
                }
            }

            return null;
        }

        private static GreenNode? FindChild(GreenNode node, SyntaxKind kind)
        {
            if (node.GetSlot(0) is { } slot)
            {
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    if (GetChild(slot, i) is var child && child.RawKind == (int)kind)
                    {
                        return child;
                    }
                }
            }

            return null;
        }

        private static GreenToken? GetFirstDirectToken(GreenNode node)
        {
            var slot = node.GetSlot(0);
            if (slot is null)
            {
                return null;
            }

            if (!slot.IsList)
            {
                return slot as GreenToken;
            }

            for (var i = 0; i < slot.SlotCount; i++)
            {
                if (slot.GetSlot(i) is GreenToken token)
                {
                    return token;
                }
            }

            return null;
        }

        private static GreenToken? FindDirectToken(GreenNode node, SyntaxKind kind)
        {
            var slot = node.GetSlot(0);
            if (slot is null)
            {
                return null;
            }

            if (!slot.IsList)
            {
                return slot.RawKind == (int)kind ? (GreenToken)slot : null;
            }

            for (var i = 0; i < slot.SlotCount; i++)
            {
                if (slot.GetSlot(i) is { } child && child.RawKind == (int)kind)
                {
                    return (GreenToken)child;
                }
            }

            return null;
        }

        private static GreenToken? FindLeadingToken(GreenNode node, SyntaxKind kind, SyntaxKind stopAt)
        {
            var slot = node.GetSlot(0);
            if (slot is null)
            {
                return null;
            }

            if (!slot.IsList)
            {
                return slot is GreenToken tok && tok.RawKind == (int)kind ? tok : null;
            }

            for (var i = 0; i < slot.SlotCount; i++)
            {
                var child = slot.GetSlot(i)!;
                if (child.RawKind == (int)kind)
                {
                    return (GreenToken)child;
                }

                if (child.RawKind == (int)stopAt)
                {
                    break;
                }
            }

            return null;
        }

        private static GreenToken? GetFirstGreenToken(GreenNode node)
        {
            var current = node;
            while (current is not null)
            {
                if (current.IsToken)
                {
                    return (GreenToken)current;
                }

                if (current.IsList)
                {
                    GreenNode? found = null;
                    for (var i = 0; i < current.SlotCount; i++)
                    {
                        if (current.GetSlot(i) is { ContainsToken: true } child)
                        {
                            found = child;
                            break;
                        }
                    }

                    current = found;
                }
                else
                {
                    current = current.GetSlot(0);
                }
            }

            return null;
        }

        private static GreenToken? GetLastGreenToken(GreenNode node)
        {
            var current = node;
            while (current is not null)
            {
                if (current.IsToken)
                {
                    return (GreenToken)current;
                }

                if (current.IsList)
                {
                    GreenNode? found = null;
                    for (var i = current.SlotCount - 1; i >= 0; i--)
                    {
                        if (current.GetSlot(i) is { ContainsToken: true } child)
                        {
                            found = child;
                            break;
                        }
                    }

                    current = found;
                }
                else
                {
                    current = current.GetSlot(0);
                }
            }

            return null;
        }

        private static void AppendTriviaText(GreenNode trivia, PooledStringBuilder sb)
        {
            if (trivia.IsList)
            {
                for (var i = 0; i < trivia.SlotCount; i++)
                {
                    if (trivia.GetSlot(i) is Language.InternalSyntax.SyntaxTrivia item)
                    {
                        sb.Append(item.Text);
                    }
                }
            }
            else if (trivia is Language.InternalSyntax.SyntaxTrivia single)
            {
                sb.Append(single.Text);
            }
        }

        // --- Tight list detection directly on GreenNode ---

        private static bool IsListTight(GreenNode list, int quoteDepth)
        {
            var slot = list.GetSlot(0);
            if (slot is null)
            {
                return true;
            }

            if (!slot.IsList)
            {
                return slot.RawKind != (int)SyntaxKind.ListItem
                    || (!HasBlankLineBetweenChildBlocks(slot, quoteDepth)
                        && !HasBlankLineInCustomContainers(slot, quoteDepth, lastIsExempt: true)
                        && !HasBlankLineInDefinitionLists(slot, quoteDepth, lastIsExempt: true)
                        && !HasHeaderOnlyTable(slot, lastIsExempt: true));
            }

            var count = slot.SlotCount;
            GreenNode? prevItem = null;
            var lastItemIndex = -1;
            for (var i = count - 1; i >= 0; i--)
            {
                if (slot.GetSlot(i) is { RawKind: (int)SyntaxKind.ListItem })
                {
                    lastItemIndex = i;
                    break;
                }
            }

            for (var i = 0; i < count; i++)
            {
                var child = slot.GetSlot(i);
                if (child is not { RawKind: (int)SyntaxKind.ListItem })
                {
                    continue;
                }

                if (prevItem is not null && IsBlankLineBetweenNodes(prevItem, child, quoteDepth))
                {
                    return false;
                }

                prevItem = child;
            }

            for (var i = 0; i < count; i++)
            {
                var child = slot.GetSlot(i);
                if (child is not { RawKind: (int)SyntaxKind.ListItem } || HasOnlyParagraph(child))
                {
                    continue;
                }

                var lastIsExempt = i == lastItemIndex;
                if (HasBlankLineBetweenChildBlocks(child, quoteDepth)
                    || HasBlankLineInCustomContainers(child, quoteDepth, lastIsExempt)
                    || HasBlankLineInDefinitionLists(child, quoteDepth, lastIsExempt)
                    || HasHeaderOnlyTable(child, lastIsExempt))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool HasHeaderOnlyTable(GreenNode item, bool lastIsExempt)
        {
            var slot = item.GetSlot(0);
            if (slot is null)
            {
                return false;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            var lastBlockIndex = lastIsExempt ? FindLastBlockIndex(slot, count) : -1;
            for (var i = 0; i < count; i++)
            {
                var child = slot.IsList ? slot.GetSlot(i)! : slot;
                if (child.IsToken || (lastIsExempt && i == lastBlockIndex))
                {
                    continue;
                }

                if (EndsWithHeaderOnlyTable(child))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool EndsWithHeaderOnlyTable(GreenNode block)
        {
            while (block.RawKind == (int)SyntaxKind.List)
            {
                if (GetLastBlockOfLastListItem(block) is not { } lastBlock)
                {
                    return false;
                }

                block = lastBlock;
            }

            if (block.RawKind != (int)SyntaxKind.Table)
            {
                return false;
            }

            var slot = block.GetSlot(0);
            if (slot is null)
            {
                return false;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            var rowIndex = 0;
            for (var i = 0; i < count; i++)
            {
                var child = slot.IsList ? slot.GetSlot(i)! : slot;
                if (child.IsToken)
                {
                    continue;
                }

                var kind = (SyntaxKind)child.RawKind;
                if (kind is SyntaxKind.TableHeaderRow or SyntaxKind.TableDelimiterRow or SyntaxKind.TableRow)
                {
                    if ((rowIndex == 0 && kind != SyntaxKind.TableHeaderRow) || (rowIndex == 1 && kind != SyntaxKind.TableDelimiterRow) || rowIndex >= 2)
                    {
                        return false;
                    }

                    rowIndex++;
                }
            }

            return rowIndex == 2;
        }

        private static GreenNode? GetLastBlockOfLastListItem(GreenNode list)
        {
            var slot = list.GetSlot(0);
            if (slot is null)
            {
                return null;
            }

            GreenNode? lastItem = null;
            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = count - 1; i >= 0; i--)
            {
                var child = slot.IsList ? slot.GetSlot(i)! : slot;
                if (child.RawKind == (int)SyntaxKind.ListItem)
                {
                    lastItem = child;
                    break;
                }
            }

            if (lastItem?.GetSlot(0) is not { } itemSlot)
            {
                return null;
            }

            var itemCount = itemSlot.IsList ? itemSlot.SlotCount : 1;
            for (var i = itemCount - 1; i >= 0; i--)
            {
                var child = itemSlot.IsList ? itemSlot.GetSlot(i)! : itemSlot;
                if (!child.IsToken)
                {
                    return child;
                }
            }

            return null;
        }

        private static int FindLastBlockIndex(GreenNode slot, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                var child = slot.IsList ? slot.GetSlot(i)! : slot;
                if (!child.IsToken)
                {
                    return i;
                }
            }

            return -1;
        }

        private static bool HasBlankLineInDefinitionLists(GreenNode parent, int quoteDepth, bool lastIsExempt)
        {
            var slot = parent.GetSlot(0);
            if (slot is null)
            {
                return false;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            var lastBlockIndex = lastIsExempt ? FindLastBlockIndex(slot, count) : -1;
            for (var i = 0; i < count; i++)
            {
                var block = slot.IsList ? slot.GetSlot(i)! : slot;
                if (block.IsToken || (lastIsExempt && i == lastBlockIndex))
                {
                    continue;
                }

                while (block.RawKind == (int)SyntaxKind.List && GetLastBlockOfLastListItem(block) is { } lastBlock)
                {
                    block = lastBlock;
                }

                if (block.RawKind == (int)SyntaxKind.DefinitionList && HasBlankLineInDefinitionList(block, quoteDepth))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasBlankLineInDefinitionList(GreenNode list, int quoteDepth)
        {
            var slot = list.GetSlot(0);
            if (slot is null)
            {
                return false;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            GreenNode? prevItem = null;
            for (var i = 0; i < count; i++)
            {
                var item = slot.IsList ? slot.GetSlot(i)! : slot;
                if (item.RawKind != (int)SyntaxKind.DefinitionItem)
                {
                    continue;
                }

                if (prevItem is not null && !HasDefinitionTerm(item) && IsBlankLineBetweenNodes(prevItem, item, quoteDepth))
                {
                    return true;
                }

                if (HasBlankLineBetweenAllChildren(item, quoteDepth))
                {
                    return true;
                }

                prevItem = item;
            }

            return false;
        }

        private static bool HasDefinitionTerm(GreenNode item)
        {
            var slot = item.GetSlot(0);
            if (slot is null)
            {
                return false;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                var child = slot.IsList ? slot.GetSlot(i)! : slot;
                if (child.RawKind == (int)SyntaxKind.DefinitionTerm)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasBlankLineBetweenAllChildren(GreenNode node, int quoteDepth)
        {
            var slot = node.GetSlot(0);
            if (slot is not { IsList: true })
            {
                return false;
            }

            GreenToken? previous = null;
            var count = slot.SlotCount;
            for (var i = 0; i < count; i++)
            {
                var child = slot.GetSlot(i)!;
                var first = child is GreenToken tok ? tok : GetFirstGreenToken(child);
                if (previous is not null && first is not null && IsBlankLineBetweenTokens(previous, first, quoteDepth))
                {
                    return true;
                }

                previous = child is GreenToken lastTok ? lastTok : GetLastGreenToken(child);
            }

            return false;
        }

        private static bool HasBlankLineBetweenChildBlocks(GreenNode container, int quoteDepth)
        {
            var slot = container.GetSlot(0);
            if (slot is not { IsList: true })
            {
                return false;
            }

            GreenNode? prev = null;
            var count = slot.SlotCount;
            for (var i = 0; i < count; i++)
            {
                var child = slot.GetSlot(i)!;
                if (child.IsToken)
                {
                    continue;
                }

                if (prev is not null && IsBlankLineBetweenNodes(prev, child, quoteDepth))
                {
                    return true;
                }

                prev = child;
            }

            return false;
        }

        private static bool HasBlankLineInCustomContainers(GreenNode parent, int quoteDepth, bool lastIsExempt)
        {
            var slot = parent.GetSlot(0);
            if (slot is null)
            {
                return false;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            var lastBlockIndex = lastIsExempt ? FindLastBlockIndex(slot, count) : -1;

            for (var i = 0; i < count; i++)
            {
                var child = slot.IsList ? slot.GetSlot(i)! : slot;
                if (child.RawKind != (int)SyntaxKind.CustomContainer)
                {
                    continue;
                }

                if (lastIsExempt && i == lastBlockIndex)
                {
                    continue;
                }

                if (CustomContainerHasBlankLine(child, quoteDepth))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool CustomContainerHasBlankLine(GreenNode container, int quoteDepth)
        {
            var slot = container.GetSlot(0);
            if (slot is null)
            {
                return false;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            GreenToken? openingLineEnd = null;
            GreenNode? firstBlock = null;
            GreenNode? lastBlock = null;
            GreenToken? closing = null;
            var seenOpeningFence = false;

            for (var i = 0; i < count; i++)
            {
                var child = slot.IsList ? slot.GetSlot(i)! : slot;
                if (!child.IsToken)
                {
                    if (firstBlock is null)
                    {
                        firstBlock = child;
                    }

                    lastBlock = child;
                }
                else
                {
                    var tok = (GreenToken)child;
                    if (firstBlock is null)
                    {
                        if (tok.RawKind == (int)SyntaxKind.CustomContainerFenceToken)
                        {
                            if (!seenOpeningFence)
                            {
                                seenOpeningFence = true;
                                openingLineEnd = tok;
                            }
                            else
                            {
                                closing = tok;
                            }
                        }
                        else
                        {
                            openingLineEnd = tok;
                        }
                    }
                    else if (tok.RawKind == (int)SyntaxKind.CustomContainerFenceToken)
                    {
                        closing = tok;
                    }
                }
            }

            if (openingLineEnd is null)
            {
                return false;
            }

            if (firstBlock is null)
            {
                return closing is not null && IsBlankLineBetweenTokens(openingLineEnd, closing, quoteDepth);
            }

            var firstTok = GetFirstGreenToken(firstBlock);
            if (firstTok is not null && IsBlankLineBetweenTokens(openingLineEnd, firstTok, quoteDepth))
            {
                return true;
            }

            if (HasBlankLineBetweenChildBlocks(container, quoteDepth))
            {
                return true;
            }

            if (closing is not null && lastBlock is not null)
            {
                var lastTok = GetLastGreenToken(lastBlock);
                if (lastTok is not null && IsBlankLineBetweenTokens(lastTok, closing, quoteDepth))
                {
                    return true;
                }
            }

            return HasBlankLineInCustomContainers(container, quoteDepth, lastIsExempt: false) || HasBlankLineInDefinitionLists(container, quoteDepth, lastIsExempt: false);
        }

        // Most items are a paragraph, which has none of the blank lines that make a list loose
        private static bool HasOnlyParagraph(GreenNode item)
        {
            if (item.GetSlot(0) is not { IsList: true } slot)
            {
                return false;
            }

            var hasParagraph = false;
            var count = slot.SlotCount;
            for (var i = 0; i < count; i++)
            {
                var child = slot.GetSlot(i)!;
                if (child.IsToken)
                {
                    continue;
                }

                if (hasParagraph || child.RawKind != (int)SyntaxKind.Paragraph)
                {
                    return false;
                }

                hasParagraph = true;
            }

            return hasParagraph;
        }

        private static bool IsBlankLineBetweenNodes(GreenNode previous, GreenNode next, int quoteDepth)
        {
            var last = GetLastGreenToken(previous);
            var first = GetFirstGreenToken(next);
            return last is not null && first is not null && IsBlankLineBetweenTokens(last, first, quoteDepth);
        }

        private static bool IsBlankLineBetweenTokens(GreenToken last, GreenToken first, int quoteDepth)
        {
            var state = new GapState(firstLineToCheck: last.Text is [.., '\n' or '\r'] ? 0 : 1, quoteDepth);
            if (last.TrailingTrivia is { } trailing && HasBlankLineInTrivia(trailing, ref state))
            {
                return true;
            }

            if (first.LeadingTrivia is { } leading && HasBlankLineInTrivia(leading, ref state))
            {
                return true;
            }

            return false;
        }

        private static bool HasBlankLineInTrivia(GreenNode trivia, ref GapState state)
        {
            if (trivia.IsList)
            {
                for (var i = 0; i < trivia.SlotCount; i++)
                {
                    if (trivia.GetSlot(i) is Language.InternalSyntax.SyntaxTrivia item && state.HasBlankLine(item.Text))
                    {
                        return true;
                    }
                }

                return false;
            }

            return trivia is Language.InternalSyntax.SyntaxTrivia single && state.HasBlankLine(single.Text);
        }

        private struct GapState(int firstLineToCheck, int quoteDepth)
        {
            private int _line;
            private int _quoteMarkers;
            private bool _afterCarriageReturn;

            public bool HasBlankLine(string text)
            {
                foreach (var c in text)
                {
                    var afterCarriageReturn = _afterCarriageReturn;
                    _afterCarriageReturn = c == '\r';
                    if (c is '\r' or '\n')
                    {
                        if (c == '\n' && afterCarriageReturn)
                        {
                            continue;
                        }

                        if (_line >= firstLineToCheck && _quoteMarkers <= quoteDepth)
                        {
                            return true;
                        }

                        _line++;
                        _quoteMarkers = 0;
                    }
                    else if (c == '>')
                    {
                        _quoteMarkers++;
                    }
                }

                return false;
            }
        }
    }
}
