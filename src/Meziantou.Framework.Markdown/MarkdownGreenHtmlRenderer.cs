using System.Buffers;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Meziantou.Framework.Language.InternalSyntax;
using Meziantou.Framework.Markdown.Parsing;
using Meziantou.Framework.Markdown.Syntax.InternalSyntax;
using GreenNode = Meziantou.Framework.Language.InternalSyntax.GreenNode;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;
using SyntaxList = Meziantou.Framework.Language.InternalSyntax.SyntaxList;

namespace Meziantou.Framework.Markdown;

/// <summary>
/// Fast HTML renderer that walks the immutable <see cref="GreenNode"/> tree directly without materializing red
/// <see cref="SyntaxNode"/> wrappers, <see cref="Language.SyntaxToken"/> structs, or <see cref="ImmutableArray{T}"/> caches.
/// </summary>
internal static class MarkdownGreenHtmlRenderer
{
    public static bool CanRender(MarkdownSyntaxTree tree, MarkdownHtmlRendererOptions rendererOptions, bool plainText, bool unreferencedFootnotes)
    {
        if (plainText || unreferencedFootnotes || !rendererOptions.NodeRenderers.IsEmpty || rendererOptions.PragmaLines || tree.Container is not null)
        {
            return false;
        }

        var extensions = tree.Options.Extensions;
        if ((extensions & (MarkdownExtensions.Bootstrap | MarkdownExtensions.Globalization)) != MarkdownExtensions.None)
        {
            return false;
        }

        if (tree.GetRoot().Green is not MarkdownNode root)
        {
            return false;
        }

        var disallowed = MarkdownRareKinds.GenericAttributes | MarkdownRareKinds.GridTable | MarkdownRareKinds.Footnote | MarkdownRareKinds.Abbreviation | MarkdownRareKinds.Extension;
        if (rendererOptions.MathRendering != MarkdownMathRendering.Latex)
        {
            disallowed |= MarkdownRareKinds.Math;
        }

        return (root.RareKinds & disallowed) == MarkdownRareKinds.None;
    }

    public static string Render(MarkdownSyntaxTree tree, MarkdownHtmlRendererOptions rendererOptions)
    {
        var root = tree.GetRoot().Green;
        var writer = new GreenWriter(tree, root, rendererOptions);
        try
        {
            writer.WriteBlocks(root);
            return writer.ToString();
        }
        finally
        {
            writer.Dispose();
        }
    }

    private ref struct GreenWriter
    {
        private const long MaximumAutocompletedCells = 0x80000;

        private readonly MarkdownSyntaxTree _tree;
        private readonly GreenNode _document;
        private readonly MarkdownParseOptions _options;
        private readonly MarkdownHtmlRendererOptions _rendererOptions;
        private readonly PooledStringBuilder _output;
        private PooledStringBuilder? _scratch;
        private PooledStringBuilder? _urlScratch;

        private readonly bool _tagFilter;
        private readonly bool _hardLineBreaks;
        private readonly bool _diagrams;
        private readonly bool _autoIdentifiers;
        private readonly bool _autoLink;
        private readonly bool _mediaLinks;
        private readonly bool _genericAttributes;
        private readonly bool _hasLinkRel;

        private bool _firstInContainer;
        private bool _paragraphOnNewLineInDefinition;
        private bool _inTightList;
        private bool _inFooter;
        private bool _inTableCell;
        private int _blockQuoteDepth;
        private readonly long _maximumCopiedLength;
        private long _referenceLength;
        private long _autocompletedCells;
        private string? _pendingCheckbox;

        private Dictionary<string, (string Destination, string? Title)>? _definitions;
        private Dictionary<string, string>? _headingsByLabel;
        private string[]? _headingIds;
        private int _headingIndex;

        public GreenWriter(MarkdownSyntaxTree tree, GreenNode document, MarkdownHtmlRendererOptions rendererOptions)
        {
            _tree = tree;
            _document = document;
            var options = tree.Options;
            _options = options;
            _rendererOptions = rendererOptions;
            var sourceLength = tree.GetText().Length;
            _maximumCopiedLength = Math.Max(100_000, sourceLength);
            _output = new PooledStringBuilder(sourceLength + Math.Min(sourceLength, 1 << 20) + 16);

            var extensions = options.Extensions;
            _tagFilter = extensions.HasFlag(MarkdownExtensions.TagFilter);
            _hardLineBreaks = extensions.HasFlag(MarkdownExtensions.HardLineBreaks);
            _diagrams = extensions.HasFlag(MarkdownExtensions.Diagrams);
            _autoIdentifiers = extensions.HasFlag(MarkdownExtensions.AutoIdentifiers);
            _autoLink = _autoIdentifiers && options.AutoIdentifierOptions.HasFlag(MarkdownAutoIdentifierOptions.AutoLink);
            _mediaLinks = extensions.HasFlag(MarkdownExtensions.MediaLinks);
            _genericAttributes = extensions.HasFlag(MarkdownExtensions.GenericAttributes);
            _hasLinkRel = !string.IsNullOrWhiteSpace(rendererOptions.LinkRel);
        }

        private PooledStringBuilder Scratch => _scratch ??= new PooledStringBuilder(128);

        private PooledStringBuilder UrlScratch => _urlScratch ??= new PooledStringBuilder(128);

        public override readonly string ToString() => _output.ToString();

        public void Dispose()
        {
            _output.Dispose();
            _scratch?.Dispose();
            _urlScratch?.Dispose();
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

        public void WriteBlocks(GreenNode container, bool containerIsFirstBlock = true, bool inheritFirstBlock = false)
        {
            var slot = container.GetSlot(0);
            if (slot is null)
            {
                return;
            }

            if (slot is SyntaxList.WithManyChildren many)
            {
                var isFirst = true;
                var children = many.Children;
                for (var i = 0; i < children.Length; i++)
                {
                    var child = children[i];
                    if (!child.IsToken)
                    {
                        WriteBlock(child, isFirstBlock: inheritFirstBlock ? containerIsFirstBlock : isFirst);
                        isFirst = false;
                    }
                }

                return;
            }

            if (!slot.IsList)
            {
                if (!slot.IsToken)
                {
                    WriteBlock(slot, isFirstBlock: inheritFirstBlock ? containerIsFirstBlock : true);
                }

                return;
            }

            {
                var isFirst = true;
                var count = slot.SlotCount;
                for (var i = 0; i < count; i++)
                {
                    var child = slot.GetSlot(i);
                    if (child is not null && !child.IsToken)
                    {
                        WriteBlock(child, isFirstBlock: inheritFirstBlock ? containerIsFirstBlock : isFirst);
                        isFirst = false;
                    }
                }
            }
        }

        private void WriteBlock(GreenNode block, bool isFirstBlock)
        {
            switch ((SyntaxKind)block.RawKind)
            {
                case SyntaxKind.Paragraph:
                {
                    var tight = _inTightList || _inFooter;
                    if (tight)
                    {
                        _firstInContainer = false;
                    }
                    else
                    {
                        CrUnlessFirstInContainer(paragraph: true);
                        _output.Append("<p>");
                    }

                    if (_pendingCheckbox is not null)
                    {
                        _output.Append(_pendingCheckbox);
                        _pendingCheckbox = null;
                    }

                    WriteInlines(block);

                    if (_inFooter)
                    {
                        _firstInContainer = true;
                    }

                    if (!tight)
                    {
                        _output.Append("</p>");
                        Cr();
                    }

                    break;
                }

                case SyntaxKind.AtxHeading or SyntaxKind.SetextHeading:
                    WriteHeading(block);
                    break;

                case SyntaxKind.ThematicBreak:
                    CrUnlessFirstInContainer();
                    _output.Append("<hr />");
                    Cr();
                    break;

                case SyntaxKind.BlockQuote:
                {
                    Cr();
                    _output.Append("<blockquote>");
                    Cr();
                    var prevTight = _inTightList;
                    var prevFooter = _inFooter;
                    _inTightList = false;
                    _inFooter = false;
                    _blockQuoteDepth++;
                    WriteBlocks(block);
                    _blockQuoteDepth--;
                    _inTightList = prevTight;
                    _inFooter = prevFooter;
                    Cr();
                    _output.Append("</blockquote>");
                    Cr();
                    break;
                }

                case SyntaxKind.List:
                    WriteList(block);
                    break;

                case SyntaxKind.FencedCodeBlock or SyntaxKind.IndentedCodeBlock:
                    WriteCodeBlock(block);
                    break;

                case SyntaxKind.HtmlBlock:
                    CrUnlessFirstInContainer();
                    AppendHtmlBlock(block);
                    Cr();
                    break;

                case SyntaxKind.Table:
                    WriteGfmTable(block);
                    break;

                case SyntaxKind.PipeTable:
                    WritePipeTable(block);
                    break;

                case SyntaxKind.Alert:
                    WriteAlert(block);
                    break;

                case SyntaxKind.CustomContainer:
                    WriteCustomContainer(block);
                    break;

                case SyntaxKind.DefinitionList:
                    WriteDefinitionList(block, isFirstBlock);
                    break;

                case SyntaxKind.Figure:
                    Cr();
                    _output.Append("<figure>\n");
                    WriteBlocks(block);
                    _output.Append("</figure>");
                    Cr();
                    break;

                case SyntaxKind.FigureCaption:
                    Cr();
                    _output.Append("<figcaption>");
                    WriteInlines(block);
                    _output.Append("</figcaption>");
                    Cr();
                    break;

                case SyntaxKind.Footer:
                {
                    Cr();
                    _output.Append("<footer>");
                    var prevTight = _inTightList;
                    var prevFooter = _inFooter;
                    _inTightList = false;
                    _inFooter = true;
                    _firstInContainer = true;
                    WriteBlocks(block);
                    _firstInContainer = false;
                    _inTightList = prevTight;
                    _inFooter = prevFooter;
                    _output.Append("</footer>");
                    Cr();
                    break;
                }

                case SyntaxKind.MathBlock:
                    WriteMathBlock(block);
                    break;
            }
        }

        private void WriteHeading(GreenNode heading)
        {
            var isSetext = heading.RawKind == (int)SyntaxKind.SetextHeading;
            var level = GetHeadingLevel(heading, isSetext);
            CrUnlessFirstInContainer();
            _output.Append("<h").Append((char)('0' + level));
            if (_autoIdentifiers)
            {
                var id = GetNextHeadingId();
                _output.Append(" id=\"");
                AppendPrefixedId(id);
                _output.Append('"');
            }

            _output.Append('>');
            WriteInlines(heading, keepTrailingLineBreak: true, skippedKind: SyntaxKind.AtxHeadingMarkerToken, otherSkippedKind: SyntaxKind.AtxHeadingClosingSequenceToken, lastSkippedKind: SyntaxKind.SetextHeadingUnderlineToken);
            _output.Append("</h").Append((char)('0' + level)).Append('>');
            Cr();
        }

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

        private void WriteAlert(GreenNode alert)
        {
            var alertKind = ReadOnlySpan<char>.Empty;
            var slot = alert.GetSlot(0);
            if (slot is not null)
            {
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    var child = slot.IsList ? slot.GetSlot(i) : slot;
                    if (child is { RawKind: (int)SyntaxKind.Paragraph } && GetFirstDirectToken(child) is { RawKind: (int)SyntaxKind.AlertKindToken } token)
                    {
                        alertKind = token.Text.AsSpan(2, token.Text.Length - 3);
                        break;
                    }
                }
            }

            Cr();
            _output.Append("<div class=\"markdown-alert markdown-alert-");
            for (var i = 0; i < alertKind.Length; i++)
            {
                _output.Append(char.ToLowerInvariant(alertKind[i]));
            }

            _output.Append("\">\n");
            if (MarkdownHtmlRenderer.AlertTitlesLookup.TryGetValue(alertKind, out var title))
            {
                _output.Append(title).Append('\n');
            }

            var prevTight = _inTightList;
            var prevFooter = _inFooter;
            _inTightList = false;
            _inFooter = false;
            _blockQuoteDepth++;
            WriteBlocks(alert);
            _blockQuoteDepth--;
            _inTightList = prevTight;
            _inFooter = prevFooter;
            Cr();
            _output.Append("</div>");
            Cr();
        }

        private void WriteCustomContainer(GreenNode container)
        {
            Cr();
            var infoToken = FindDirectToken(container, SyntaxKind.InfoStringToken);
            if (infoToken is not null)
            {
                var name = MarkdownText.Unescape(infoToken.Text.AsSpan(), Scratch);
                if (!name.IsEmpty)
                {
                    _output.Append("<div class=\"");
                    AppendAttributeEscaped(name);
                    _output.Append("\">");
                }
                else
                {
                    _output.Append("<div>");
                }
            }
            else
            {
                _output.Append("<div>");
            }

            _firstInContainer = true;
            WriteBlocks(container);
            _firstInContainer = false;
            _output.Append("</div>");
            Cr();
        }

        private void WriteDefinitionList(GreenNode list, bool isFirstBlockInContainer)
        {
            Cr();
            _output.Append("<dl>\n");
            var paragraphOnNewLine = !isFirstBlockInContainer;
            var listSlot = list.GetSlot(0);
            if (listSlot is not null)
            {
                var itemCount = listSlot.IsList ? listSlot.SlotCount : 1;
                for (var i = 0; i < itemCount; i++)
                {
                    var item = listSlot.IsList ? listSlot.GetSlot(i) : listSlot;
                    if (item is not { RawKind: (int)SyntaxKind.DefinitionItem })
                    {
                        if (_autoIdentifiers && item is { IsToken: false })
                        {
                            _headingIndex += CountHeadings(item);
                        }

                        continue;
                    }

                    var itemSlot = item.GetSlot(0);
                    if (itemSlot is null)
                    {
                        continue;
                    }

                    var blankLineCount = 0;
                    var blockCount = 0;
                    GreenNode? singleBlock = null;
                    var childCount = itemSlot.IsList ? itemSlot.SlotCount : 1;
                    for (var j = 0; j < childCount; j++)
                    {
                        var child = itemSlot.IsList ? itemSlot.GetSlot(j)! : itemSlot;
                        if (child.RawKind == (int)SyntaxKind.DefinitionTerm)
                        {
                            _output.Append("<dt>");
                            WriteInlines(child);
                            _output.Append("</dt>");
                            Cr();
                        }
                        else if (child.RawKind == (int)SyntaxKind.DefinitionMarkerToken)
                        {
                            blankLineCount = child is SyntaxTokenWithValue<int> intToken ? intToken.TypedValue : 0;
                        }
                        else if (!child.IsToken && child.RawKind is not ((int)SyntaxKind.LinkReferenceDefinition or (int)SyntaxKind.AbbreviationDefinition))
                        {
                            blockCount++;
                            singleBlock = child;
                        }
                    }

                    if (blockCount == 0 && blankLineCount == 0)
                    {
                        continue;
                    }

                    _output.Append("<dd>");
                    if (blockCount == 1 && singleBlock!.RawKind == (int)SyntaxKind.Paragraph && blankLineCount == 0)
                    {
                        WriteInlines(singleBlock);
                        _output.Append("</dd>");
                        Cr();
                        continue;
                    }

                    var prevTight = _inTightList;
                    _inTightList = false;
                    _firstInContainer = true;
                    _paragraphOnNewLineInDefinition = paragraphOnNewLine;
                    for (var j = 0; j < childCount; j++)
                    {
                        var child = itemSlot.IsList ? itemSlot.GetSlot(j)! : itemSlot;
                        if (!child.IsToken && child.RawKind is not ((int)SyntaxKind.DefinitionTerm or (int)SyntaxKind.LinkReferenceDefinition or (int)SyntaxKind.AbbreviationDefinition))
                        {
                            WriteBlock(child, isFirstBlock: isFirstBlockInContainer);
                        }
                    }

                    _inTightList = prevTight;
                    _firstInContainer = false;
                    _paragraphOnNewLineInDefinition = false;
                    Cr();
                    _output.Append("</dd>\n");
                }
            }

            Cr();
            _output.Append("</dl>");
            Cr();
        }

        private void WriteList(GreenNode list)
        {
            Cr();
            var listSlot = list.GetSlot(0);
            GreenNode? firstItem = null;
            if (listSlot is not null)
            {
                if (!listSlot.IsList)
                {
                    if (listSlot.RawKind == (int)SyntaxKind.ListItem)
                    {
                        firstItem = listSlot;
                    }
                }
                else
                {
                    for (var i = 0; i < listSlot.SlotCount; i++)
                    {
                        if (listSlot.GetSlot(i) is { RawKind: (int)SyntaxKind.ListItem } candidate)
                        {
                            firstItem = candidate;
                            break;
                        }
                    }
                }
            }

            var markerToken = firstItem is not null ? FindDirectToken(firstItem, SyntaxKind.ListMarkerToken) : null;
            var markerText = markerToken?.Text ?? "";
            var isOrdered = markerText.Length > 0 && markerText[0] is not ('-' or '+' or '*');
            if (isOrdered)
            {
                var orderedStyle = (MarkdownOrderedListStyle)(markerToken is SyntaxTokenWithValue<int> intToken ? intToken.TypedValue : 0);
                var markerSpan = markerText.AsSpan(0, Math.Max(markerText.Length - 1, 0));
                var startNumber = orderedStyle switch
                {
                    MarkdownOrderedListStyle.LowerAlpha or MarkdownOrderedListStyle.UpperAlpha => (markerSpan[0] | 0x20) - 'a' + 1,
                    MarkdownOrderedListStyle.LowerRoman or MarkdownOrderedListStyle.UpperRoman => BlockParser.RomanToNumber(markerSpan),
                    _ => int.Parse(markerSpan, CultureInfo.InvariantCulture),
                };

                _output.Append("<ol");
                switch (orderedStyle)
                {
                    case MarkdownOrderedListStyle.LowerAlpha:
                        _output.Append(" type=\"a\"");
                        break;
                    case MarkdownOrderedListStyle.UpperAlpha:
                        _output.Append(" type=\"A\"");
                        break;
                    case MarkdownOrderedListStyle.LowerRoman:
                        _output.Append(" type=\"i\"");
                        break;
                    case MarkdownOrderedListStyle.UpperRoman:
                        _output.Append(" type=\"I\"");
                        break;
                }

                if (startNumber != 1)
                {
                    _output.Append(" start=\"").Append(startNumber).Append('"');
                }

                _output.Append('>');
            }
            else
            {
                _output.Append("<ul>");
            }

            Cr();

            var isTight = IsListTight(list, _blockQuoteDepth);
            var prevTight = _inTightList;
            var prevFooter = _inFooter;
            _inTightList = isTight;
            _inFooter = false;

            if (listSlot is not null)
            {
                var count = listSlot.IsList ? listSlot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    var item = listSlot.IsList ? listSlot.GetSlot(i) : listSlot;
                    if (item is { RawKind: (int)SyntaxKind.ListItem })
                    {
                        WriteListItem(item);
                    }
                    else if (_autoIdentifiers && item is { IsToken: false })
                    {
                        _headingIndex += CountHeadings(item);
                    }
                }
            }

            _inTightList = prevTight;
            _inFooter = prevFooter;
            Cr();
            _output.Append(isOrdered ? "</ol>" : "</ul>");
            Cr();
        }

        private void WriteListItem(GreenNode item)
        {
            _output.Append("<li>");
            var itemSlot = item.GetSlot(0);
            if (itemSlot is not null)
            {
                GreenToken? taskToken = null;
                GreenNode? firstBlock = null;
                var count = itemSlot.IsList ? itemSlot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    var child = itemSlot.IsList ? itemSlot.GetSlot(i)! : itemSlot;
                    if (child.IsToken)
                    {
                        if (child.RawKind == (int)SyntaxKind.TaskListItemMarkerToken)
                        {
                            taskToken = (GreenToken)child;
                        }
                    }
                    else if (firstBlock is null)
                    {
                        firstBlock = child;
                        break;
                    }
                }

                if (taskToken is not null)
                {
                    var checkbox = taskToken.Text[1] != ' '
                        ? "<input checked=\"\" disabled=\"\" type=\"checkbox\"> "
                        : "<input disabled=\"\" type=\"checkbox\"> ";
                    if (firstBlock is { RawKind: (int)SyntaxKind.Paragraph })
                    {
                        _pendingCheckbox = checkbox;
                    }
                    else
                    {
                        _output.Append(checkbox);
                    }
                }

                WriteBlocks(item);
            }

            _output.Append("</li>");
            Cr();
        }

        private void WriteCodeBlock(GreenNode code)
        {
            var isFenced = code.RawKind == (int)SyntaxKind.FencedCodeBlock;
            var language = ReadOnlySpan<char>.Empty;
            if (isFenced)
            {
                var infoToken = FindLeadingToken(code, SyntaxKind.InfoStringToken, stopAt: SyntaxKind.CodeLineToken);
                if (infoToken is not null)
                {
                    var rawInfo = infoToken.Text.AsSpan();
                    var info = rawInfo.ContainsAny('\\', '&') ? MarkdownText.Unescape(rawInfo, Scratch) : rawInfo;
                    var space = info.IndexOfAny(' ', '\t');
                    language = space < 0 ? info : info[..space];
                }
            }

            if (_diagrams && isFenced && (language.SequenceEqual("mermaid") || language.SequenceEqual("nomnoml")))
            {
                var isMermaid = language[0] == 'm';
                Cr();
                _output.Append(isMermaid ? "<pre class=\"mermaid\">" : "<div class=\"nomnoml\">");
                AppendCode(code, soft: true);
                _output.Append(isMermaid ? "</pre>" : "</div>");
                Cr();
                return;
            }

            Cr();
            if (!language.IsEmpty)
            {
                _output.Append("<pre><code class=\"language-");
                AppendAttributeEscaped(language);
                _output.Append("\">");
            }
            else
            {
                _output.Append("<pre><code>");
            }

            AppendCode(code, soft: false);
            _output.Append("</code></pre>");
            Cr();
        }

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
                _output.AppendHtmlEscaped(line);
            }

            _output.Append('\n');
        }

        private void WriteMathBlock(GreenNode math)
        {
            Cr();
            _output.Append("<div class=\"math\">\n\\[\n");
            var slot = math.GetSlot(0);
            if (slot is not null)
            {
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    if ((slot.IsList ? slot.GetSlot(i) : slot) is GreenToken { RawKind: (int)SyntaxKind.MathLineToken } token)
                    {
                        if (token is SyntaxTokenWithValue<int> intToken)
                        {
                            _output.Append(' ', intToken.TypedValue);
                        }

                        AppendEscaped(MarkdownText.TrimLineEnding(token.Text));
                        _output.Append('\n');
                    }
                }
            }

            _output.Append("\\]</div>");
            Cr();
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
                        _output.Append('\n');
                    }

                    if (token is SyntaxTokenWithValue<int> { TypedValue: > 0 } spaced)
                    {
                        _output.Append(' ', spaced.TypedValue);
                    }

                    AppendHtml(MarkdownText.TrimLineEnding(token.Text), followedByLineEnding: true);
                    first = false;
                }
            }
        }

        private void WriteGfmTable(GreenNode table)
        {
            var slot = table.GetSlot(0);
            if (slot is null)
            {
                return;
            }

            GreenNode? headerRow = null;
            GreenNode? delimiterRow = null;
            var rowCount = slot.IsList ? slot.SlotCount : 1;
            var firstBodyIndex = -1;
            var rowIndex = 0;
            for (var i = 0; i < rowCount; i++)
            {
                var child = slot.IsList ? slot.GetSlot(i) : slot;
                if (child is null || child.IsToken)
                {
                    continue;
                }

                if (child.RawKind == (int)SyntaxKind.TableHeaderRow)
                {
                    if (rowIndex == 0)
                    {
                        headerRow = child;
                    }

                    rowIndex++;
                }
                else if (child.RawKind == (int)SyntaxKind.TableDelimiterRow)
                {
                    if (rowIndex == 1)
                    {
                        delimiterRow = child;
                    }

                    rowIndex++;
                }
                else if (child.RawKind == (int)SyntaxKind.TableRow)
                {
                    if (firstBodyIndex < 0)
                    {
                        firstBodyIndex = i;
                    }

                    rowIndex++;
                }
            }

            var alignments = GetGfmAlignments(delimiterRow);
            Cr();
            _output.Append("<table>\n<thead>\n");
            if (headerRow is not null)
            {
                WriteGfmTableRow(headerRow, isHeader: true, alignments, alignments.Length);
            }

            _output.Append("</thead>\n");
            if (firstBodyIndex >= 0)
            {
                long missingCells = 0;
                for (var i = firstBodyIndex; i < rowCount; i++)
                {
                    var child = slot.IsList ? slot.GetSlot(i) : slot;
                    if (child is { RawKind: (int)SyntaxKind.TableRow })
                    {
                        missingCells += Math.Max(0, alignments.Length - CountCells(child));
                    }
                }

                var completeShortRows = !(missingCells > 0 && _autocompletedCells >= MaximumAutocompletedCells);
                if (completeShortRows)
                {
                    _autocompletedCells += missingCells;
                }

                _output.Append("<tbody>\n");
                for (var i = firstBodyIndex; i < rowCount; i++)
                {
                    var child = slot.IsList ? slot.GetSlot(i) : slot;
                    if (child is { RawKind: (int)SyntaxKind.TableRow })
                    {
                        var cellCount = completeShortRows ? alignments.Length : Math.Min(alignments.Length, CountCells(child));
                        WriteGfmTableRow(child, isHeader: false, alignments, cellCount);
                    }
                }

                _output.Append("</tbody>\n");
            }

            _output.Append("</table>\n");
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

        private void WriteGfmTableRow(GreenNode row, bool isHeader, MarkdownTableAlignment[] alignments, int cellCount)
        {
            var openTag = isHeader ? "<th" : "<td";
            var closeTag = isHeader ? "</th>\n" : "</td>\n";
            _output.Append("<tr>\n");
            var rowSlot = row.GetSlot(0);
            var rowChildCount = rowSlot is null ? 0 : (rowSlot.IsList ? rowSlot.SlotCount : 1);
            var childIdx = 0;
            for (var col = 0; col < cellCount; col++)
            {
                _output.Append(openTag);
                AppendAlignmentAttribute(alignments[col]);
                _output.Append('>');

                GreenNode? cell = null;
                while (childIdx < rowChildCount)
                {
                    var candidate = rowSlot!.IsList ? rowSlot.GetSlot(childIdx++) : (childIdx++ == 0 ? rowSlot : null);
                    if (candidate is { RawKind: (int)SyntaxKind.TableCell })
                    {
                        cell = candidate;
                        break;
                    }
                }

                if (cell is not null)
                {
                    _inTableCell = true;
                    WriteInlines(cell);
                    _inTableCell = false;
                }

                _output.Append(closeTag);
            }

            _output.Append("</tr>\n");
        }

        private void WritePipeTable(GreenNode table)
        {
            var slot = table.GetSlot(0);
            if (slot is null)
            {
                return;
            }

            var pipeTableOptions = _options.PipeTableOptions;
            GreenNode? headerRow = null;
            GreenNode? delimiterRow = null;
            var childCount = slot.IsList ? slot.SlotCount : 1;
            var firstBodyIndex = -1;
            var columnCount = 0;

            var rowIndex = 0;
            for (var i = 0; i < childCount; i++)
            {
                var child = slot.IsList ? slot.GetSlot(i) : slot;
                if (child is null || child.IsToken)
                {
                    continue;
                }

                switch ((SyntaxKind)child.RawKind)
                {
                    case SyntaxKind.TableHeaderRow:
                        if (rowIndex == 0)
                        {
                            headerRow = child;
                            if (pipeTableOptions.UseHeaderForColumnCount)
                            {
                                columnCount = CountCells(child);
                            }
                            else
                            {
                                columnCount = Math.Max(columnCount, CountCells(child));
                            }
                        }

                        rowIndex++;
                        break;

                    case SyntaxKind.TableDelimiterRow:
                        if (rowIndex == 1)
                        {
                            delimiterRow = child;
                        }

                        rowIndex++;
                        break;

                    case SyntaxKind.TableRow:
                        if (firstBodyIndex < 0)
                        {
                            firstBodyIndex = i;
                            if (pipeTableOptions.UseHeaderForColumnCount && headerRow is null)
                            {
                                columnCount = CountCells(child);
                            }
                        }

                        if (!pipeTableOptions.UseHeaderForColumnCount)
                        {
                            columnCount = Math.Max(columnCount, CountCells(child));
                        }

                        rowIndex++;
                        break;
                }
            }

            long missingCells = 0;
            if (headerRow is not null)
            {
                missingCells += Math.Max(0, columnCount - CountCells(headerRow));
            }

            if (firstBodyIndex >= 0)
            {
                for (var i = firstBodyIndex; i < childCount; i++)
                {
                    var child = slot.IsList ? slot.GetSlot(i) : slot;
                    if (child is { RawKind: (int)SyntaxKind.TableRow })
                    {
                        missingCells += Math.Max(0, columnCount - CountCells(child));
                    }
                }
            }

            var completeShortRows = missingCells <= MaximumAutocompletedCells - _autocompletedCells;
            if (completeShortRows)
            {
                _autocompletedCells += missingCells;
            }

            var columns = delimiterRow is not null ? GetPipeTableColumns(delimiterRow) : null;

            Cr();
            _output.Append("<table>\n");
            if (pipeTableOptions.InferColumnWidthsFromSeparator && columns is { Count: > 0 })
            {
                WritePipeTableColumnWidths(columns);
            }

            if (headerRow is not null)
            {
                _output.Append("<thead>\n");
                var cellCount = completeShortRows ? columnCount : Math.Min(columnCount, CountCells(headerRow));
                WritePipeTableRow(headerRow, isHeader: true, cellCount, columns);
                _output.Append("</thead>\n");
            }

            if (firstBodyIndex >= 0)
            {
                _output.Append("<tbody>\n");
                for (var i = firstBodyIndex; i < childCount; i++)
                {
                    var child = slot.IsList ? slot.GetSlot(i) : slot;
                    if (child is { RawKind: (int)SyntaxKind.TableRow })
                    {
                        var cellCount = completeShortRows ? columnCount : Math.Min(columnCount, CountCells(child));
                        WritePipeTableRow(child, isHeader: false, cellCount, columns);
                    }
                }

                _output.Append("</tbody>\n");
            }

            _output.Append("</table>\n");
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
            AppendRowSpan(delimiterRow, ref isFirst, ref lastTrailingLength, sb, pipes);
            var text = sb.AsSpan()[..(sb.Length - lastTrailingLength)].ToString();
            return PipeTableScanner.ReadColumns(text, 0, text.Length, pipes, hasLineEnd: true);

            static void AppendRowSpan(GreenNode node, ref bool isFirst, ref int lastTrailingLength, PooledStringBuilder sb, List<int> pipes)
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
                    AppendRowSpan(s, ref isFirst, ref lastTrailingLength, sb, pipes);
                    return;
                }

                for (var i = 0; i < s.SlotCount; i++)
                {
                    if (s.GetSlot(i) is { } child)
                    {
                        AppendRowSpan(child, ref isFirst, ref lastTrailingLength, sb, pipes);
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
                var rounded = Math.Round(width * 100, MidpointRounding.ToEven) / 100;
                _output.Append("<col style=\"width:").Append(rounded.ToString("0.##", CultureInfo.InvariantCulture)).Append("%\" />\n");
            }
        }

        private void WritePipeTableRow(GreenNode row, bool isHeader, int columnCount, List<(MarkdownTableAlignment Alignment, int DashCount)>? columns)
        {
            var openTag = isHeader ? "<th" : "<td";
            var closeTag = isHeader ? "</th>\n" : "</td>\n";
            var hasAlignments = columns is { Count: > 0 };
            var alignmentCount = hasAlignments ? columns!.Count : 0;

            _output.Append("<tr>\n");
            var rowSlot = row.GetSlot(0);
            var rowChildCount = rowSlot is null ? 0 : (rowSlot.IsList ? rowSlot.SlotCount : 1);
            var childIdx = 0;

            for (var col = 0; col < columnCount; col++)
            {
                _output.Append(openTag);
                if (hasAlignments)
                {
                    AppendAlignmentAttribute(columns![Math.Min(col, alignmentCount - 1)].Alignment);
                }

                _output.Append('>');

                GreenNode? cell = null;
                while (childIdx < rowChildCount)
                {
                    var candidate = rowSlot!.IsList ? rowSlot.GetSlot(childIdx++) : (childIdx++ == 0 ? rowSlot : null);
                    if (candidate is { RawKind: (int)SyntaxKind.TableCell })
                    {
                        cell = candidate;
                        break;
                    }
                }

                if (cell is not null)
                {
                    var cellSlot = cell.GetSlot(0);
                    if (cellSlot is not null)
                    {
                        // Fast path: single plain text token cell (the overwhelmingly common case in pipe tables)
                        if (cellSlot is GreenToken { RawKind: (int)SyntaxKind.TextToken } singleText)
                        {
                            AppendEscaped(singleText.Text);
                        }
                        else
                        {
                            WritePipeTableCellComplex(cell, cellSlot);
                        }
                    }
                }

                _output.Append(closeTag);
            }

            _output.Append("</tr>\n");
        }

        private void WritePipeTableCellComplex(GreenNode cell, GreenNode cellSlot)
        {
            var count = cellSlot.IsList ? cellSlot.SlotCount : 1;
            var first = 0;
            for (var j = 0; j < count; j++)
            {
                var child = cellSlot.IsList ? cellSlot.GetSlot(j)! : cellSlot;
                if (child.RawKind == (int)SyntaxKind.HardLineBreakToken)
                {
                    first = j + 1;
                }
            }

            if (first >= count)
            {
                return;
            }

            var firstChild = cellSlot.IsList ? cellSlot.GetSlot(0)! : cellSlot;
            var lastChild = cellSlot.IsList ? cellSlot.GetSlot(count - 1)! : cellSlot;
            var trimFirstLink = first == 0 && firstChild.RawKind == (int)SyntaxKind.Link;
            var trimLastLink = lastChild.RawKind == (int)SyntaxKind.Link;

            if (!trimFirstLink && !trimLastLink)
            {
                WriteInlines(cell, start: first);
                return;
            }

            if (count == 1)
            {
                WriteLink(firstChild, isImage: false, trimStart: true, trimEnd: true);
                return;
            }

            var middleStart = first;
            var middleEnd = count;
            if (trimFirstLink)
            {
                WriteLink(firstChild, isImage: false, trimStart: true, trimEnd: false);
                middleStart = 1;
            }

            if (trimLastLink)
            {
                middleEnd = count - 1;
            }

            if (middleStart < middleEnd)
            {
                WriteInlines(cell, start: middleStart, end: middleEnd, keepTrailingLineBreak: trimLastLink);
            }

            if (trimLastLink)
            {
                WriteLink(lastChild, isImage: false, trimStart: false, trimEnd: true);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AppendAlignmentAttribute(MarkdownTableAlignment alignment)
        {
            switch (alignment)
            {
                case MarkdownTableAlignment.Center:
                    _output.Append(" align=\"center\"");
                    break;
                case MarkdownTableAlignment.Left:
                    _output.Append(" align=\"left\"");
                    break;
                case MarkdownTableAlignment.Right:
                    _output.Append(" align=\"right\"");
                    break;
            }
        }

        private void WriteInlines(GreenNode node, int start = 0, int end = int.MaxValue, bool keepTrailingLineBreak = false, SyntaxKind skippedKind = SyntaxKind.None, SyntaxKind otherSkippedKind = SyntaxKind.None, SyntaxKind lastSkippedKind = SyntaxKind.None)
        {
            var slot = node.GetSlot(0);
            if (slot is null)
            {
                return;
            }

            // Fast path: single child (very common for paragraphs, headings, emphasis, links, table cells)
            if (!slot.IsList)
            {
                if (start > 0 || end <= 0)
                {
                    return;
                }

                if (slot.IsToken)
                {
                    var kind = (SyntaxKind)slot.RawKind;
                    if (skippedKind != SyntaxKind.None && (kind == skippedKind || kind == otherSkippedKind || kind == lastSkippedKind))
                    {
                        return;
                    }

                    if (!keepTrailingLineBreak && (kind == SyntaxKind.HardLineBreakToken || (_genericAttributes && kind == SyntaxKind.LineEndingToken)))
                    {
                        return;
                    }

                    WriteToken((GreenToken)slot);
                }
                else
                {
                    WriteInline(slot);
                }

                return;
            }

            var count = Math.Min(slot.SlotCount, end);
            GreenToken? pendingLineBreak = null;
            if (slot is SyntaxList.WithManyChildren many)
            {
                var children = many.Children;
                for (var i = start; i < count; i++)
                {
                    var child = children[i];
                    if (child.IsToken)
                    {
                        var kind = (SyntaxKind)child.RawKind;
                        if (skippedKind != SyntaxKind.None && (kind == skippedKind || kind == otherSkippedKind || kind == lastSkippedKind))
                        {
                            continue;
                        }

                        if (pendingLineBreak is not null)
                        {
                            WriteToken(pendingLineBreak);
                            pendingLineBreak = null;
                        }

                        if (!keepTrailingLineBreak && (kind == SyntaxKind.HardLineBreakToken || (_genericAttributes && kind == SyntaxKind.LineEndingToken)))
                        {
                            pendingLineBreak = (GreenToken)child;
                        }
                        else
                        {
                            WriteToken((GreenToken)child);
                        }
                    }
                    else
                    {
                        if (pendingLineBreak is not null)
                        {
                            WriteToken(pendingLineBreak);
                            pendingLineBreak = null;
                        }

                        WriteInline(child);
                    }
                }

                return;
            }

            for (var i = start; i < count; i++)
            {
                var child = slot.GetSlot(i)!;
                if (child.IsToken)
                {
                    var kind = (SyntaxKind)child.RawKind;
                    if (skippedKind != SyntaxKind.None && (kind == skippedKind || kind == otherSkippedKind || kind == lastSkippedKind))
                    {
                        continue;
                    }

                    if (pendingLineBreak is not null)
                    {
                        WriteToken(pendingLineBreak);
                        pendingLineBreak = null;
                    }

                    if (!keepTrailingLineBreak && (kind == SyntaxKind.HardLineBreakToken || (_genericAttributes && kind == SyntaxKind.LineEndingToken)))
                    {
                        pendingLineBreak = (GreenToken)child;
                    }
                    else
                    {
                        WriteToken((GreenToken)child);
                    }
                }
                else
                {
                    if (pendingLineBreak is not null)
                    {
                        WriteToken(pendingLineBreak);
                        pendingLineBreak = null;
                    }

                    WriteInline(child);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void WriteToken(GreenToken token)
        {
            switch ((SyntaxKind)token.RawKind)
            {
                case SyntaxKind.TextToken or SyntaxKind.OpenBracketToken or SyntaxKind.ExclamationOpenBracketToken or SyntaxKind.CloseBracketToken or SyntaxKind.LinkLabelToken or SyntaxKind.ExtendedAutolinkToken or SyntaxKind.ExtensionTextToken:
                    WriteTextToken(token);
                    break;

                case SyntaxKind.EscapedCharacterToken:
                    WriteEscapedCharacterToken(token);
                    break;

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
                {
                    var pant = (MarkdownSmartyPant)(token is SyntaxTokenWithValue<int> intToken ? intToken.TypedValue : 0);
                    _output.Append(_rendererOptions.SmartyPants.GetValueOrDefault(pant) ?? MarkdownHtmlRendererOptions.DefaultSmartyPants[pant]);
                    break;
                }

                case SyntaxKind.LineEndingToken when !_hardLineBreaks:
                    if (_output.Length == 0 || _output.LastChar != '\n')
                    {
                        _output.Append('\n');
                    }

                    break;

                case SyntaxKind.HardLineBreakToken or SyntaxKind.LineEndingToken:
                    _output.Append("<br />\n");
                    break;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void WriteTextToken(GreenToken token)
        {
            var span = token.Text.AsSpan();
            if (_inTableCell && span.Contains("\\|", StringComparison.Ordinal))
            {
                span = UnescapeTablePipes(span, Scratch);
            }

            AppendEscaped(span);
        }

        private void WriteEscapedCharacterToken(GreenToken token)
        {
            var span = token.Text.AsSpan();
            if (_inTableCell && span.Contains("\\|", StringComparison.Ordinal))
            {
                span = UnescapeTablePipes(span, Scratch);
            }

            AppendEscaped(span[1..]);
        }

        private static ReadOnlySpan<char> UnescapeTablePipes(ReadOnlySpan<char> span, PooledStringBuilder scratch)
        {
            scratch.Clear();
            while (true)
            {
                var idx = span.IndexOf("\\|", StringComparison.Ordinal);
                if (idx < 0)
                {
                    scratch.Append(span);
                    return scratch.AsSpan();
                }

                scratch.Append(span[..idx]);
                scratch.Append('|');
                span = span[(idx + 2)..];
            }
        }

        private void WriteInline(GreenNode inline)
        {
            switch ((SyntaxKind)inline.RawKind)
            {
                case SyntaxKind.Emphasis:
                    _output.Append("<em>");
                    WriteInlines(inline, skippedKind: SyntaxKind.EmphasisDelimiterToken);
                    _output.Append("</em>");
                    break;

                case SyntaxKind.StrongEmphasis:
                    _output.Append("<strong>");
                    WriteInlines(inline, skippedKind: SyntaxKind.EmphasisDelimiterToken);
                    _output.Append("</strong>");
                    break;

                case SyntaxKind.Strikethrough:
                    _output.Append("<del>");
                    WriteInlines(inline, skippedKind: SyntaxKind.StrikethroughDelimiterToken);
                    _output.Append("</del>");
                    break;

                case SyntaxKind.Subscript or SyntaxKind.Superscript or SyntaxKind.Inserted or SyntaxKind.Marked or SyntaxKind.CustomContainerInline or SyntaxKind.Citation:
                {
                    var (open, close) = (SyntaxKind)inline.RawKind switch
                    {
                        SyntaxKind.Subscript => ("<sub>", "</sub>"),
                        SyntaxKind.Superscript => ("<sup>", "</sup>"),
                        SyntaxKind.Inserted => ("<ins>", "</ins>"),
                        SyntaxKind.CustomContainerInline => ("<span>", "</span>"),
                        SyntaxKind.Citation => ("<cite>", "</cite>"),
                        _ => ("<mark>", "</mark>"),
                    };
                    _output.Append(open);
                    var slot = inline.GetSlot(0);
                    if (slot is { IsList: true } && slot.SlotCount > 2)
                    {
                        WriteInlines(inline, start: 1, end: slot.SlotCount - 1);
                    }

                    _output.Append(close);
                    break;
                }

                case SyntaxKind.CodeSpan:
                    WriteCodeSpan(inline);
                    break;

                case SyntaxKind.Link:
                    WriteLink(inline, isImage: false);
                    break;

                case SyntaxKind.Image:
                    WriteLink(inline, isImage: true);
                    break;

                case SyntaxKind.Autolink or SyntaxKind.ExtendedAutolink or SyntaxKind.MarkdigAutolink:
                    WriteAutolink(inline);
                    break;

                case SyntaxKind.JiraLink:
                    WriteJiraLink(inline);
                    break;

                case SyntaxKind.RawHtml:
                    WriteRawHtml(inline);
                    break;

                case SyntaxKind.MathInline:
                    _output.Append("<span class=\"math\">\\(");
                    if (FindDirectToken(inline, SyntaxKind.MathTextToken) is { } mathToken)
                    {
                        var span = mathToken.Text.AsSpan();
                        if (_inTableCell && span.Contains("\\|", StringComparison.Ordinal))
                        {
                            span = UnescapeTablePipes(span, Scratch);
                        }

                        AppendEscaped(span);
                    }

                    _output.Append("\\)</span>");
                    break;
            }
        }

        private void WriteCodeSpan(GreenNode code)
        {
            _output.Append("<code>");
            var slot = code.GetSlot(0);
            if (slot is { IsList: true })
            {
                var count = slot.SlotCount;
                if (count == 3 && slot.GetSlot(1) is GreenToken middle)
                {
                    var span = middle.RawKind == (int)SyntaxKind.LineEndingToken ? " ".AsSpan() : middle.Text.AsSpan();
                    if (_inTableCell && span.Contains("\\|", StringComparison.Ordinal))
                    {
                        span = UnescapeTablePipes(span, Scratch);
                    }

                    if (span.Length >= 2 && span[0] == ' ' && span[^1] == ' ' && span.ContainsAnyExcept(' '))
                    {
                        span = span[1..^1];
                    }

                    AppendEscaped(span);
                }
                else if (count > 2)
                {
                    var sb = Scratch;
                    sb.Clear();
                    for (var i = 1; i < count - 1; i++)
                    {
                        if (slot.GetSlot(i) is GreenToken token)
                        {
                            if (token.RawKind == (int)SyntaxKind.LineEndingToken)
                            {
                                sb.Append(' ');
                            }
                            else if (_inTableCell && token.Text.Contains("\\|", StringComparison.Ordinal))
                            {
                                AppendWithoutTablePipes(token.Text.AsSpan(), sb);
                            }
                            else
                            {
                                sb.Append(token.Text);
                            }
                        }
                    }

                    var span = sb.AsSpan();
                    if (span.Length >= 2 && span[0] == ' ' && span[^1] == ' ' && span.ContainsAnyExcept(' '))
                    {
                        span = span[1..^1];
                    }

                    AppendEscaped(span);
                }
            }

            _output.Append("</code>");
        }

        private void WriteRawHtml(GreenNode html)
        {
            var slot = html.GetSlot(0);
            if (slot is null)
            {
                return;
            }

            if (!slot.IsList)
            {
                if (slot is GreenToken single)
                {
                    var span = single.RawKind == (int)SyntaxKind.LineEndingToken ? "\n".AsSpan() : single.Text.AsSpan();
                    if (_inTableCell && span.Contains("\\|", StringComparison.Ordinal))
                    {
                        span = UnescapeTablePipes(span, Scratch);
                    }

                    AppendHtml(span);
                }

                return;
            }

            var sb = Scratch;
            sb.Clear();
            var count = slot.SlotCount;
            for (var i = 0; i < count; i++)
            {
                if (slot.GetSlot(i) is GreenToken token)
                {
                    if (token.RawKind == (int)SyntaxKind.LineEndingToken)
                    {
                        sb.Append('\n');
                    }
                    else if (_inTableCell && token.Text.Contains("\\|", StringComparison.Ordinal))
                    {
                        AppendWithoutTablePipes(token.Text.AsSpan(), sb);
                    }
                    else
                    {
                        sb.Append(token.Text);
                    }
                }
            }

            AppendHtml(sb.AsSpan());
        }

        private void WriteAutolink(GreenNode autolink)
        {
            var kind = (SyntaxKind)autolink.RawKind;
            var firstToken = GetFirstDirectToken(autolink);
            if (firstToken is null)
            {
                return;
            }

            if (kind == SyntaxKind.Autolink)
            {
                var raw = firstToken.Text.AsSpan();
                if (_inTableCell && raw.Contains("\\|", StringComparison.Ordinal))
                {
                    raw = UnescapeTablePipes(raw, Scratch);
                }

                var inner = raw[1..^1];
                var isEmail = inner.Contains('@') && !inner.Contains(':');
                _output.Append("<a href=\"");
                if (isEmail)
                {
                    if (inner.StartsWith("mailto:", StringComparison.Ordinal))
                    {
                        AppendNormalizedUrl(inner);
                    }
                    else
                    {
                        var sb = UrlScratch;
                        sb.Clear();
                        sb.Append("mailto:");
                        sb.Append(inner);
                        AppendNormalizedUrlFromScratch(sb);
                    }
                }
                else
                {
                    AppendNormalizedUrl(inner);
                }

                _output.Append('"');
                if (!isEmail && _hasLinkRel)
                {
                    _output.Append(" rel=\"");
                    AppendAttributeEscaped(_rendererOptions.LinkRel);
                    _output.Append('"');
                }

                _output.Append('>');
                AppendEscaped(inner);
                _output.Append("</a>");
                return;
            }

            if (kind == SyntaxKind.MarkdigAutolink)
            {
                var url = firstToken.Text.AsSpan();
                if (_inTableCell && url.Contains("\\|", StringComparison.Ordinal))
                {
                    url = UnescapeTablePipes(url, Scratch);
                }

                var display = url.StartsWith("mailto:", StringComparison.Ordinal)
                    ? url[7..]
                    : url.StartsWith("tel:", StringComparison.Ordinal)
                        ? url[4..]
                        : url;

                _output.Append("<a href=\"");
                if (url.StartsWith("www.", StringComparison.Ordinal))
                {
                    var sb = UrlScratch;
                    sb.Clear();
                    sb.Append(_options.AutolinkOptions.UseHttpsForWwwLinks ? "https://" : "http://");
                    sb.Append(url);
                    AppendNormalizedUrlFromScratch(sb);
                }
                else
                {
                    AppendNormalizedUrl(url);
                }

                _output.Append('"');
                if (_options.AutolinkOptions.OpenInNewWindow)
                {
                    _output.Append(" target=\"_blank\"");
                }

                if (_hasLinkRel)
                {
                    _output.Append(" rel=\"");
                    AppendAttributeEscaped(_rendererOptions.LinkRel);
                    _output.Append('"');
                }

                _output.Append('>');
                AppendEscaped(display);
                _output.Append("</a>");
                return;
            }

            // ExtendedAutolink (GFM)
            var textSb = Scratch;
            textSb.Clear();
            AppendPlainTextChildren(autolink, 0, int.MaxValue, textSb);
            var extText = textSb.ToString();
            var extIsEmail = firstToken.RawKind != (int)SyntaxKind.ExtendedAutolinkToken && !extText.StartsWith("xmpp:", StringComparison.Ordinal);
            var extDest = extIsEmail
                ? (extText.StartsWith("mailto:", StringComparison.Ordinal) ? extText : "mailto:" + extText)
                : (extText.StartsWith("www.", StringComparison.Ordinal) ? "http://" + extText : extText);

            _output.Append("<a href=\"");
            AppendNormalizedUrl(extDest.AsSpan());
            _output.Append('"');
            if (_hasLinkRel)
            {
                _output.Append(" rel=\"");
                AppendAttributeEscaped(_rendererOptions.LinkRel);
                _output.Append('"');
            }

            _output.Append('>');
            AppendEscaped(extText);
            _output.Append("</a>");
        }

        private void WriteJiraLink(GreenNode jira)
        {
            var token = GetFirstDirectToken(jira);
            if (token is null)
            {
                return;
            }

            var destination = _options.JiraLinks.GetDestination(token.Text);
            _output.Append("<a href=\"");
            AppendNormalizedUrl(destination.AsSpan());
            _output.Append('"');
            if (_options.JiraLinks.OpenInNewWindow)
            {
                _output.Append(" target=\"_blank\"");
            }

            if (_hasLinkRel)
            {
                _output.Append(" rel=\"");
                AppendAttributeEscaped(_rendererOptions.LinkRel);
                _output.Append('"');
            }

            _output.Append('>');
            AppendEscaped(token.Text);
            _output.Append("</a>");
        }

        private void WriteLink(GreenNode link, bool isImage, bool trimStart = false, bool trimEnd = false)
        {
            var slot = link.GetSlot(0);
            if (slot is not { IsList: true })
            {
                return;
            }

            var count = slot.SlotCount;
            var closeIndex = 0;
            for (var i = 0; i < count; i++)
            {
                if (slot.GetSlot(i)!.RawKind == (int)SyntaxKind.CloseBracketToken)
                {
                    closeIndex = i;
                    break;
                }
            }

            var isInline = closeIndex + 1 < count && slot.GetSlot(closeIndex + 1)!.RawKind == (int)SyntaxKind.OpenParenthesisToken;
            string? destinationStr = null;
            ReadOnlySpan<char> destinationSpan = default;
            var hasDestinationSpan = false;
            string? title = null;

            if (isInline)
            {
                GreenToken? destToken = null;
                GreenToken? firstTitle = null;
                PooledStringBuilder? multiTitle = null;
                var prevWasTitle = false;
                try
                {
                    for (var j = closeIndex + 2; j < count; j++)
                    {
                        if (slot.GetSlot(j) is not GreenToken tok)
                        {
                            prevWasTitle = false;
                            continue;
                        }

                        if (tok.RawKind == (int)SyntaxKind.LinkDestinationToken && destToken is null)
                        {
                            destToken = tok;
                            prevWasTitle = false;
                        }
                        else if (tok.RawKind == (int)SyntaxKind.LinkTitleToken)
                        {
                            if (firstTitle is null)
                            {
                                firstTitle = tok;
                            }
                            else
                            {
                                if (multiTitle is null)
                                {
                                    multiTitle = new PooledStringBuilder(firstTitle.Text.Length + tok.Text.Length + 8);
                                    AppendTokenText(firstTitle, multiTitle);
                                }

                                AppendTokenText(tok, multiTitle);
                            }

                            prevWasTitle = true;
                        }
                        else if (tok.RawKind == (int)SyntaxKind.LineEndingToken && prevWasTitle)
                        {
                            if (multiTitle is null)
                            {
                                multiTitle = new PooledStringBuilder(firstTitle!.Text.Length + 16);
                                AppendTokenText(firstTitle, multiTitle);
                            }

                            multiTitle.Append('\n');
                            prevWasTitle = false;
                        }
                        else
                        {
                            prevWasTitle = false;
                        }
                    }

                    if (destToken is not null)
                    {
                        var rawDest = destToken.Text.AsSpan();
                        if (_inTableCell && rawDest.Contains("\\|", StringComparison.Ordinal))
                        {
                            rawDest = UnescapeTablePipes(rawDest, Scratch);
                        }

                        if (rawDest.Length >= 2 && rawDest[0] == '<' && rawDest[^1] == '>')
                        {
                            rawDest = rawDest[1..^1];
                        }

                        if (!rawDest.ContainsAny('\\', '&'))
                        {
                            destinationSpan = rawDest;
                            hasDestinationSpan = true;
                        }
                        else
                        {
                            destinationStr = MarkdownText.Unescape(rawDest.ToString());
                        }
                    }
                    else
                    {
                        destinationSpan = ReadOnlySpan<char>.Empty;
                        hasDestinationSpan = true;
                    }

                    if (multiTitle is not null)
                    {
                        var rawTitle = multiTitle.AsSpan();
                        if (rawTitle.Length >= 2)
                        {
                            title = MarkdownText.Unescape(rawTitle[1..^1].ToString());
                        }
                    }
                    else if (firstTitle is not null)
                    {
                        var rawTitle = firstTitle.Text.AsSpan();
                        if (_inTableCell && rawTitle.Contains("\\|", StringComparison.Ordinal))
                        {
                            rawTitle = UnescapeTablePipes(rawTitle, UrlScratch);
                        }

                        if (rawTitle.Length >= 2)
                        {
                            var innerTitle = rawTitle[1..^1];
                            title = innerTitle.ContainsAny('\\', '&') ? MarkdownText.Unescape(innerTitle.ToString()) : innerTitle.ToString();
                        }
                    }
                }
                finally
                {
                    multiTitle?.Dispose();
                }
            }
            else
            {
                // Reference link: full, collapsed, or shortcut
                var label = ReadReferenceLabel(slot, closeIndex, count);
                var normalizedLabel = Scanners.NormalizeLabel(label);
                if (TryGetLinkReferenceDefinition(normalizedLabel, out var def))
                {
                    if (!TryAddReference(def.Destination.Length + (def.Title?.Length ?? 0)))
                    {
                        WriteLinkAsText(slot, closeIndex, count, trimStart, trimEnd);
                        return;
                    }

                    destinationStr = def.Destination;
                    title = def.Title;
                }
                else if (_autoLink && GetHeadingIdByLabel(normalizedLabel) is { } headingId)
                {
                    if (!TryAddReference(headingId.Length))
                    {
                        WriteLinkAsText(slot, closeIndex, count, trimStart, trimEnd);
                        return;
                    }

                    var idPrefix = _rendererOptions.IdPrefix;
                    destinationStr = !isImage && idPrefix is { Length: > 0 }
                        ? "#" + idPrefix + headingId
                        : MarkdownText.Unescape("#" + headingId);
                }
                else
                {
                    destinationSpan = ReadOnlySpan<char>.Empty;
                    hasDestinationSpan = true;
                }
            }

            if (isImage)
            {
                if (_mediaLinks)
                {
                    var urlStr = hasDestinationSpan ? destinationSpan.ToString() : (destinationStr ?? "");
                    if (TryWriteMedia(urlStr))
                    {
                        return;
                    }

                    destinationStr = urlStr;
                    hasDestinationSpan = false;
                }

                _output.Append("<img src=\"");
                AppendNormalizedUrl(hasDestinationSpan ? destinationSpan : destinationStr.AsSpan());
                _output.Append("\" alt=\"");
                WriteAltText(slot, 1, closeIndex);
                _output.Append('"');
                if (!string.IsNullOrEmpty(title))
                {
                    _output.Append(" title=\"");
                    AppendAttributeEscaped(title);
                    _output.Append('"');
                }

                _output.Append(" />");
                return;
            }

            _output.Append("<a href=\"");
            AppendNormalizedUrl(hasDestinationSpan ? destinationSpan : destinationStr.AsSpan());
            _output.Append('"');
            if (!string.IsNullOrEmpty(title))
            {
                _output.Append(" title=\"");
                AppendAttributeEscaped(title);
                _output.Append('"');
            }

            if (_hasLinkRel)
            {
                _output.Append(" rel=\"");
                AppendAttributeEscaped(_rendererOptions.LinkRel);
                _output.Append('"');
            }

            _output.Append('>');
            if (trimStart || trimEnd)
            {
                WriteTrimmedLinkLabel(slot, closeIndex, trimStart, trimEnd);
            }
            else
            {
                WriteInlines(link, start: 1, end: closeIndex);
            }

            _output.Append("</a>");
        }

        private bool TryAddReference(int length)
        {
            if (length > _maximumCopiedLength - _referenceLength)
            {
                return false;
            }

            _referenceLength += length;
            return true;
        }

        private void WriteLinkAsText(GreenNode slot, int closeIndex, int count, bool trimStart, bool trimEnd)
        {
            var startTokenIndex = trimStart && closeIndex > 1 && slot.GetSlot(1)!.RawKind == (int)SyntaxKind.TextToken ? 1 : -1;
            var endTokenIndex = trimEnd && closeIndex > 1 && slot.GetSlot(closeIndex - 1)!.RawKind == (int)SyntaxKind.TextToken ? closeIndex - 1 : -1;
            for (var i = 0; i < count; i++)
            {
                var child = slot.GetSlot(i)!;
                if (child.IsToken)
                {
                    if (i == startTokenIndex || i == endTokenIndex)
                    {
                        WriteTrimmedTextToken((GreenToken)child, trimStart: i == startTokenIndex, trimEnd: i == endTokenIndex);
                    }
                    else
                    {
                        WriteToken((GreenToken)child);
                    }
                }
                else
                {
                    WriteInline(child);
                }
            }
        }

        private void WriteTrimmedLinkLabel(GreenNode slot, int closeIndex, bool trimStart, bool trimEnd)
        {
            var startTokenIndex = trimStart && closeIndex > 1 && slot.GetSlot(1)!.RawKind == (int)SyntaxKind.TextToken ? 1 : -1;
            var endTokenIndex = trimEnd && closeIndex > 1 && slot.GetSlot(closeIndex - 1)!.RawKind == (int)SyntaxKind.TextToken ? closeIndex - 1 : -1;
            GreenToken? pendingLineBreak = null;
            for (var i = 1; i < closeIndex; i++)
            {
                var child = slot.GetSlot(i)!;
                if (child.IsToken)
                {
                    var kind = (SyntaxKind)child.RawKind;
                    if (pendingLineBreak is not null)
                    {
                        WriteToken(pendingLineBreak);
                        pendingLineBreak = null;
                    }

                    if (kind == SyntaxKind.HardLineBreakToken || (_genericAttributes && kind == SyntaxKind.LineEndingToken))
                    {
                        pendingLineBreak = (GreenToken)child;
                    }
                    else if (i == startTokenIndex || i == endTokenIndex)
                    {
                        WriteTrimmedTextToken((GreenToken)child, trimStart: i == startTokenIndex, trimEnd: i == endTokenIndex);
                    }
                    else
                    {
                        WriteToken((GreenToken)child);
                    }
                }
                else
                {
                    if (pendingLineBreak is not null)
                    {
                        WriteToken(pendingLineBreak);
                        pendingLineBreak = null;
                    }

                    WriteInline(child);
                }
            }
        }

        private void WriteTrimmedTextToken(GreenToken token, bool trimStart, bool trimEnd)
        {
            var span = token.Text.AsSpan();
            if (_inTableCell && span.Contains("\\|", StringComparison.Ordinal))
            {
                span = UnescapeTablePipes(span, Scratch);
            }

            if (trimStart)
            {
                span = span.TrimStart(MarkdownHtmlRenderer.PipeTableWhitespace);
            }

            if (trimEnd)
            {
                span = span.TrimEnd(MarkdownHtmlRenderer.PipeTableWhitespace);
            }

            AppendEscaped(span);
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
            if (_inTableCell && token.Text.Contains("\\|", StringComparison.Ordinal))
            {
                AppendWithoutTablePipes(token.Text.AsSpan(), sb);
            }
            else
            {
                sb.Append(token.Text);
            }
        }

        private static void AppendWithoutTablePipes(ReadOnlySpan<char> span, PooledStringBuilder sb)
        {
            while (true)
            {
                var idx = span.IndexOf("\\|", StringComparison.Ordinal);
                if (idx < 0)
                {
                    sb.Append(span);
                    return;
                }

                sb.Append(span[..idx]);
                sb.Append('|');
                span = span[(idx + 2)..];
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
                        var text = _inTableCell && token.Text.Contains("\\|", StringComparison.Ordinal)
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

        private bool TryGetLinkReferenceDefinition(string normalizedLabel, out (string Destination, string? Title) definition)
        {
            if (_definitions is null)
            {
                var cache = _tree.GetOrCreateGreenRenderCache();
                var defs = Volatile.Read(ref cache.Definitions);
                if (defs is null)
                {
                    var prevInTableCell = _inTableCell;
                    _inTableCell = false;
                    defs = new Dictionary<string, (string Destination, string? Title)>(StringComparer.Ordinal);
                    CollectLinkReferenceDefinitions(_document, defs);
                    _inTableCell = prevInTableCell;
                    Volatile.Write(ref cache.Definitions, defs);
                }

                _definitions = defs;
            }

            return _definitions.TryGetValue(normalizedLabel, out definition);
        }

        private void CollectLinkReferenceDefinitions(GreenNode container, Dictionary<string, (string Destination, string? Title)> defs)
        {
            var slot = container.GetSlot(0);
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
                    if (child.IsToken)
                    {
                        continue;
                    }

                    var kind = (SyntaxKind)child.RawKind;
                    if (kind == SyntaxKind.LinkReferenceDefinition)
                    {
                        AddLinkReferenceDefinition(child, defs);
                    }
                    else if (IsBlockContainer(kind))
                    {
                        CollectLinkReferenceDefinitions(child, defs);
                    }
                }

                return;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                var child = slot.IsList ? slot.GetSlot(i)! : slot;
                if (child.IsToken)
                {
                    continue;
                }

                var kind = (SyntaxKind)child.RawKind;
                if (kind == SyntaxKind.LinkReferenceDefinition)
                {
                    AddLinkReferenceDefinition(child, defs);
                }
                else if (IsBlockContainer(kind))
                {
                    CollectLinkReferenceDefinitions(child, defs);
                }
            }
        }

        private void AddLinkReferenceDefinition(GreenNode def, Dictionary<string, (string Destination, string? Title)> defs)
        {
            var defSlot = def.GetSlot(0);
            if (defSlot is { IsList: true })
            {
                var rawLabel = GetTokensText(defSlot, 0, defSlot.SlotCount, SyntaxKind.LinkLabelToken);
                var normalized = Scanners.NormalizeLabel(rawLabel);
                if (!defs.ContainsKey(normalized))
                {
                    ReadDefinitionDestinationAndTitle(def, out var dest, out var title);
                    defs.Add(normalized, (dest, title));
                }
            }
        }

        private void ReadDefinitionDestinationAndTitle(GreenNode def, out string destination, out string? title)
        {
            var slot = def.GetSlot(0);
            if (slot is not { IsList: true })
            {
                destination = "";
                title = null;
                return;
            }

            var destToken = FindDirectToken(def, SyntaxKind.LinkDestinationToken);
            if (destToken is not null)
            {
                var raw = destToken.Text;
                if (raw.Length >= 2 && raw[0] == '<' && raw[^1] == '>')
                {
                    raw = raw[1..^1];
                }

                destination = MarkdownText.Unescape(raw);
            }
            else
            {
                destination = "";
            }

            var rawTitle = GetTokensText(slot, 0, slot.SlotCount, SyntaxKind.LinkTitleToken);
            title = rawTitle.Length < 2 ? null : MarkdownText.Unescape(rawTitle[1..^1]);
        }

        private string GetNextHeadingId()
        {
            if (_headingIds is null)
            {
                EnsureHeadingCache(needLabels: _autoLink);
            }

            var index = _headingIndex++;
            return index < _headingIds!.Length ? _headingIds[index] : "section";
        }

        private string? GetHeadingIdByLabel(string normalizedLabel)
        {
            if (_headingsByLabel is null)
            {
                EnsureHeadingCache(needLabels: true);
            }

            return _headingsByLabel!.GetValueOrDefault(normalizedLabel);
        }

        private void EnsureHeadingCache(bool needLabels)
        {
            var cache = _tree.GetOrCreateGreenRenderCache();
            var existing = Volatile.Read(ref cache.Headings);
            if (existing is not null && (!needLabels || existing.ByLabel is not null))
            {
                _headingIds = existing.Ids;
                _headingsByLabel = existing.ByLabel;
                return;
            }

            var prevInTableCell = _inTableCell;
            _inTableCell = false;
            var ids = new List<string>(32);
            var headings = needLabels ? new Dictionary<string, string>(32, StringComparer.Ordinal) : null;
            var used = new HashSet<string>(32, StringComparer.Ordinal);
            Dictionary<string, int>? lastSuffixes = null;
            CollectHeadings(_document, headings, ids, used, ref lastSuffixes);
            _inTableCell = prevInTableCell;

            var idArray = ids.ToArray();
            var created = new MarkdownSyntaxTree.HeadingCache(idArray, headings);
            Volatile.Write(ref cache.Headings, created);
            _headingIds = idArray;
            _headingsByLabel = headings;
        }

        private string CreateHeadingId(GreenNode heading, HashSet<string> used, ref Dictionary<string, int>? lastSuffixes)
        {
            var sb = Scratch;
            sb.Clear();
            AppendHeadingIdentifierText(heading, sb);
            var baseId = HeadingIdentifier.Create(sb.AsSpan(), _options.AutoIdentifierOptions);
            if (baseId.Length == 0)
            {
                baseId = "section";
            }

            var id = baseId;
            if (!used.Add(id))
            {
                lastSuffixes ??= new Dictionary<string, int>(StringComparer.Ordinal);
                var suffix = lastSuffixes.GetValueOrDefault(baseId);
                do
                {
                    suffix++;
                    id = baseId + "-" + suffix.ToString(CultureInfo.InvariantCulture);
                }
                while (!used.Add(id));

                lastSuffixes[baseId] = suffix;
            }

            return id;
        }

        private void CollectHeadings(GreenNode container, Dictionary<string, string>? headings, List<string> ids, HashSet<string> used, ref Dictionary<string, int>? lastSuffixes)
        {
            var slot = container.GetSlot(0);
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
                    if (child.IsToken)
                    {
                        continue;
                    }

                    var kind = (SyntaxKind)child.RawKind;
                    if (kind is SyntaxKind.AtxHeading or SyntaxKind.SetextHeading)
                    {
                        var id = CreateHeadingId(child, used, ref lastSuffixes);
                        ids.Add(id);
                        if (headings is not null)
                        {
                            var firstLineLabel = GetHeadingFirstLineLabel(child);
                            if (Scanners.NormalizeLabel(firstLineLabel) is { Length: > 0 } normalized)
                            {
                                headings[normalized] = id;
                            }
                        }
                    }
                    else if (IsBlockContainer(kind))
                    {
                        CollectHeadings(child, headings, ids, used, ref lastSuffixes);
                    }
                }

                return;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                var child = slot.IsList ? slot.GetSlot(i)! : slot;
                if (child.IsToken)
                {
                    continue;
                }

                var kind = (SyntaxKind)child.RawKind;
                if (kind is SyntaxKind.AtxHeading or SyntaxKind.SetextHeading)
                {
                    var id = CreateHeadingId(child, used, ref lastSuffixes);
                    ids.Add(id);
                    if (headings is not null)
                    {
                        var firstLineLabel = GetHeadingFirstLineLabel(child);
                        if (Scanners.NormalizeLabel(firstLineLabel) is { Length: > 0 } normalized)
                        {
                            headings[normalized] = id;
                        }
                    }
                }
                else if (IsBlockContainer(kind))
                {
                    CollectHeadings(child, headings, ids, used, ref lastSuffixes);
                }
            }
        }

        private static int CountHeadings(GreenNode node)
        {
            if (node.IsToken)
            {
                return 0;
            }

            var kind = (SyntaxKind)node.RawKind;
            if (kind is SyntaxKind.AtxHeading or SyntaxKind.SetextHeading)
            {
                return 1;
            }

            if (!IsBlockContainer(kind))
            {
                return 0;
            }

            var slot = node.GetSlot(0);
            if (slot is null)
            {
                return 0;
            }

            var total = 0;
            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                total += CountHeadings(slot.IsList ? slot.GetSlot(i)! : slot);
            }

            return total;
        }

        private string GetHeadingFirstLineLabel(GreenNode heading)
        {
            var sb = Scratch;
            sb.Clear();
            var slot = heading.GetSlot(0);
            if (slot is not null)
            {
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    var child = slot.IsList ? slot.GetSlot(i)! : slot;
                    if (child.IsToken && child.RawKind is (int)SyntaxKind.AtxHeadingMarkerToken or (int)SyntaxKind.AtxHeadingClosingSequenceToken or (int)SyntaxKind.SetextHeadingUnderlineToken or (int)SyntaxKind.AttributesTrailingTextToken)
                    {
                        continue;
                    }

                    if (sb.Length == 0)
                    {
                        var skipLeading = true;
                        AppendFullTextSkippingFirstLeadingTrivia(child, ref skipLeading, sb);
                    }
                    else
                    {
                        AppendFullText(child, sb);
                    }
                }
            }

            var span = sb.AsSpan();
            var lineEnd = span.IndexOfAny('\r', '\n');
            var label = lineEnd < 0 ? span.ToString() : span[..lineEnd].ToString();
            return _genericAttributes ? HeadingIdentifier.GetLabelWithoutAttributes(label, 0, label.Length) : label;
        }

        private static void AppendFullTextSkippingFirstLeadingTrivia(GreenNode node, ref bool skipLeading, PooledStringBuilder sb)
        {
            if (node is GreenToken token)
            {
                if (skipLeading)
                {
                    skipLeading = false;
                }
                else if (token.LeadingTrivia is { } leading)
                {
                    AppendTriviaText(leading, sb);
                }

                sb.Append(token.Text);
                if (token.TrailingTrivia is { } trailing)
                {
                    AppendTriviaText(trailing, sb);
                }

                return;
            }

            var slot = node.GetSlot(0);
            if (slot is null)
            {
                return;
            }

            if (!slot.IsList)
            {
                AppendFullTextSkippingFirstLeadingTrivia(slot, ref skipLeading, sb);
                return;
            }

            for (var i = 0; i < slot.SlotCount; i++)
            {
                AppendFullTextSkippingFirstLeadingTrivia(slot.GetSlot(i)!, ref skipLeading, sb);
            }
        }

        private static void AppendFullText(GreenNode node, PooledStringBuilder sb)
        {
            if (node is GreenToken token)
            {
                if (token.LeadingTrivia is { } leading)
                {
                    AppendTriviaText(leading, sb);
                }

                sb.Append(token.Text);
                if (token.TrailingTrivia is { } trailing)
                {
                    AppendTriviaText(trailing, sb);
                }

                return;
            }

            var slot = node.GetSlot(0);
            if (slot is null)
            {
                return;
            }

            if (!slot.IsList)
            {
                AppendFullText(slot, sb);
                return;
            }

            for (var i = 0; i < slot.SlotCount; i++)
            {
                AppendFullText(slot.GetSlot(i)!, sb);
            }
        }

        private void AppendHeadingIdentifierText(GreenNode node, PooledStringBuilder sb)
        {
            var slot = node.GetSlot(0);
            if (slot is null)
            {
                return;
            }

            var count = slot.IsList ? slot.SlotCount : 1;
            for (var i = 0; i < count; i++)
            {
                var child = slot.IsList ? slot.GetSlot(i)! : slot;
                if (child.IsToken)
                {
                    var kind = (SyntaxKind)child.RawKind;
                    if (kind is SyntaxKind.AtxHeadingMarkerToken or SyntaxKind.AtxHeadingClosingSequenceToken or SyntaxKind.SetextHeadingUnderlineToken or SyntaxKind.SmartyPantToken)
                    {
                        continue;
                    }

                    AppendPlainTextToken((GreenToken)child, sb);
                    continue;
                }

                switch ((SyntaxKind)child.RawKind)
                {
                    case SyntaxKind.Emphasis or SyntaxKind.StrongEmphasis or SyntaxKind.Strikethrough:
                        AppendHeadingIdentifierChildren(child, 0, int.MaxValue, sb);
                        break;

                    case SyntaxKind.Subscript or SyntaxKind.Superscript or SyntaxKind.Inserted or SyntaxKind.Marked or SyntaxKind.CustomContainerInline or SyntaxKind.Citation:
                    {
                        var extraSlot = child.GetSlot(0);
                        if (extraSlot is { IsList: true } && extraSlot.SlotCount > 2)
                        {
                            AppendHeadingIdentifierChildren(child, 1, extraSlot.SlotCount - 1, sb);
                        }

                        break;
                    }

                    case SyntaxKind.Link or SyntaxKind.Image:
                    {
                        var linkSlot = child.GetSlot(0);
                        if (linkSlot is { IsList: true })
                        {
                            var closeIdx = 0;
                            for (var j = 0; j < linkSlot.SlotCount; j++)
                            {
                                if (linkSlot.GetSlot(j)!.RawKind == (int)SyntaxKind.CloseBracketToken)
                                {
                                    closeIdx = j;
                                    break;
                                }
                            }

                            AppendHeadingIdentifierChildren(child, 1, closeIdx, sb);
                        }

                        break;
                    }

                    case SyntaxKind.CodeSpan:
                        AppendCodeSpanPlainText(child, sb);
                        break;

                    case SyntaxKind.Autolink or SyntaxKind.ExtendedAutolink or SyntaxKind.MarkdigAutolink:
                        AppendAutolinkPlainText(child, sb);
                        break;
                }
            }
        }

        private void AppendHeadingIdentifierChildren(GreenNode node, int start, int end, PooledStringBuilder sb)
        {
            var slot = node.GetSlot(0);
            if (slot is null)
            {
                return;
            }

            var count = slot.IsList ? Math.Min(slot.SlotCount, end) : (start == 0 && end > 0 ? 1 : 0);
            for (var i = start; i < count; i++)
            {
                var child = slot.IsList ? slot.GetSlot(i)! : slot;
                if (child.IsToken)
                {
                    var kind = (SyntaxKind)child.RawKind;
                    if (kind is SyntaxKind.EmphasisDelimiterToken or SyntaxKind.StrikethroughDelimiterToken or SyntaxKind.SmartyPantToken)
                    {
                        continue;
                    }

                    AppendPlainTextToken((GreenToken)child, sb);
                }
                else
                {
                    AppendHeadingIdentifierNode(child, sb);
                }
            }
        }

        private void AppendHeadingIdentifierNode(GreenNode child, PooledStringBuilder sb)
        {
            switch ((SyntaxKind)child.RawKind)
            {
                case SyntaxKind.Emphasis or SyntaxKind.StrongEmphasis or SyntaxKind.Strikethrough:
                    AppendHeadingIdentifierChildren(child, 0, int.MaxValue, sb);
                    break;

                case SyntaxKind.Subscript or SyntaxKind.Superscript or SyntaxKind.Inserted or SyntaxKind.Marked or SyntaxKind.CustomContainerInline or SyntaxKind.Citation:
                {
                    var extraSlot = child.GetSlot(0);
                    if (extraSlot is { IsList: true } && extraSlot.SlotCount > 2)
                    {
                        AppendHeadingIdentifierChildren(child, 1, extraSlot.SlotCount - 1, sb);
                    }

                    break;
                }

                case SyntaxKind.Link or SyntaxKind.Image:
                {
                    var linkSlot = child.GetSlot(0);
                    if (linkSlot is { IsList: true })
                    {
                        var closeIdx = 0;
                        for (var j = 0; j < linkSlot.SlotCount; j++)
                        {
                            if (linkSlot.GetSlot(j)!.RawKind == (int)SyntaxKind.CloseBracketToken)
                            {
                                closeIdx = j;
                                break;
                            }
                        }

                        AppendHeadingIdentifierChildren(child, 1, closeIdx, sb);
                    }

                    break;
                }

                case SyntaxKind.CodeSpan:
                    AppendCodeSpanPlainText(child, sb);
                    break;

                case SyntaxKind.Autolink or SyntaxKind.ExtendedAutolink or SyntaxKind.MarkdigAutolink:
                    AppendAutolinkPlainText(child, sb);
                    break;
            }
        }

        private void WriteAltText(GreenNode slot, int start, int end)
        {
            for (var i = start; i < end; i++)
            {
                WriteAltTextChild(slot.GetSlot(i)!);
            }
        }

        private void WriteAltTextChild(GreenNode child)
        {
            if (child is GreenToken token)
            {
                if (token.RawKind == (int)SyntaxKind.SmartyPantToken)
                {
                    var pant = (MarkdownSmartyPant)(token is SyntaxTokenWithValue<int> intToken ? intToken.TypedValue : 0);
                    var smartyPant = _rendererOptions.SmartyPants.GetValueOrDefault(pant) ?? MarkdownHtmlRendererOptions.DefaultSmartyPants[pant];
                    if (smartyPant.AsSpan().ContainsAny('<', '>', '"'))
                    {
                        AppendEscaped(MarkdownHtmlRenderer.Writer.GetSmartyPantText(smartyPant));
                    }
                    else
                    {
                        _output.Append(smartyPant);
                    }

                    return;
                }

                var sb = Scratch;
                sb.Clear();
                AppendPlainTextToken(token, sb);
                AppendEscaped(sb.AsSpan());
                return;
            }

            var kind = (SyntaxKind)child.RawKind;
            if (kind == SyntaxKind.RawHtml)
            {
                // Raw HTML in image alt text is escaped
                var sb = Scratch;
                sb.Clear();
                var htmlSlot = child.GetSlot(0);
                if (htmlSlot is not null)
                {
                    var c = htmlSlot.IsList ? htmlSlot.SlotCount : 1;
                    for (var i = 0; i < c; i++)
                    {
                        if ((htmlSlot.IsList ? htmlSlot.GetSlot(i) : htmlSlot) is GreenToken tok)
                        {
                            if (tok.RawKind == (int)SyntaxKind.LineEndingToken)
                            {
                                sb.Append('\n');
                            }
                            else
                            {
                                AppendTokenText(tok, sb);
                            }
                        }
                    }
                }

                AppendEscaped(sb.AsSpan());
                return;
            }

            if (kind is SyntaxKind.Emphasis or SyntaxKind.StrongEmphasis or SyntaxKind.Strikethrough)
            {
                var s = child.GetSlot(0);
                if (s is not null)
                {
                    var c = s.IsList ? s.SlotCount : 1;
                    for (var i = 0; i < c; i++)
                    {
                        var sub = s.IsList ? s.GetSlot(i)! : s;
                        if (sub.RawKind is not ((int)SyntaxKind.EmphasisDelimiterToken or (int)SyntaxKind.StrikethroughDelimiterToken))
                        {
                            WriteAltTextChild(sub);
                        }
                    }
                }

                return;
            }

            if (kind is SyntaxKind.Subscript or SyntaxKind.Superscript or SyntaxKind.Inserted or SyntaxKind.Marked or SyntaxKind.CustomContainerInline or SyntaxKind.Citation)
            {
                var s = child.GetSlot(0);
                if (s is { IsList: true } && s.SlotCount > 2)
                {
                    WriteAltText(s, 1, s.SlotCount - 1);
                }

                return;
            }

            if (kind is SyntaxKind.Link or SyntaxKind.Image)
            {
                var s = child.GetSlot(0);
                if (s is { IsList: true })
                {
                    var closeIdx = 0;
                    for (var i = 0; i < s.SlotCount; i++)
                    {
                        if (s.GetSlot(i)!.RawKind == (int)SyntaxKind.CloseBracketToken)
                        {
                            closeIdx = i;
                            break;
                        }
                    }

                    WriteAltText(s, 1, closeIdx);
                }

                return;
            }

            var textSb = Scratch;
            textSb.Clear();
            AppendPlainTextNode(child, textSb);
            AppendEscaped(textSb.AsSpan());
        }

        private void AppendPlainTextChildren(GreenNode node, int start, int end, PooledStringBuilder sb)
        {
            var slot = node.GetSlot(0);
            if (slot is null)
            {
                return;
            }

            var count = slot.IsList ? Math.Min(slot.SlotCount, end) : (start == 0 && end > 0 ? 1 : 0);
            for (var i = start; i < count; i++)
            {
                var child = slot.IsList ? slot.GetSlot(i)! : slot;
                if (child is GreenToken token)
                {
                    AppendPlainTextToken(token, sb);
                }
                else
                {
                    AppendPlainTextNode(child, sb);
                }
            }
        }

        private void AppendPlainTextNode(GreenNode node, PooledStringBuilder sb)
        {
            switch ((SyntaxKind)node.RawKind)
            {
                case SyntaxKind.CodeSpan:
                    AppendCodeSpanPlainText(node, sb);
                    break;
                case SyntaxKind.Autolink or SyntaxKind.ExtendedAutolink or SyntaxKind.MarkdigAutolink:
                    AppendAutolinkPlainText(node, sb);
                    break;
                case SyntaxKind.JiraLink:
                    if (GetFirstDirectToken(node) is { } jiraTok)
                    {
                        sb.Append(jiraTok.Text);
                    }

                    break;
                case SyntaxKind.MathInline:
                    if (FindDirectToken(node, SyntaxKind.MathTextToken) is { } mathTok)
                    {
                        var text = _inTableCell && mathTok.Text.Contains("\\|", StringComparison.Ordinal)
                            ? mathTok.Text.Replace("\\|", "|", StringComparison.Ordinal)
                            : mathTok.Text;
                        sb.Append(text);
                    }

                    break;
                case SyntaxKind.Emphasis or SyntaxKind.StrongEmphasis or SyntaxKind.Strikethrough:
                {
                    var s = node.GetSlot(0);
                    if (s is not null)
                    {
                        var c = s.IsList ? s.SlotCount : 1;
                        for (var i = 0; i < c; i++)
                        {
                            var sub = s.IsList ? s.GetSlot(i)! : s;
                            if (sub.RawKind is not ((int)SyntaxKind.EmphasisDelimiterToken or (int)SyntaxKind.StrikethroughDelimiterToken))
                            {
                                if (sub is GreenToken tok)
                                {
                                    AppendPlainTextToken(tok, sb);
                                }
                                else
                                {
                                    AppendPlainTextNode(sub, sb);
                                }
                            }
                        }
                    }

                    break;
                }
                case SyntaxKind.Subscript or SyntaxKind.Superscript or SyntaxKind.Inserted or SyntaxKind.Marked or SyntaxKind.CustomContainerInline or SyntaxKind.Citation:
                {
                    var s = node.GetSlot(0);
                    if (s is { IsList: true } && s.SlotCount > 2)
                    {
                        AppendPlainTextChildren(node, 1, s.SlotCount - 1, sb);
                    }

                    break;
                }
                case SyntaxKind.Link or SyntaxKind.Image:
                {
                    var s = node.GetSlot(0);
                    if (s is { IsList: true })
                    {
                        var closeIdx = 0;
                        for (var i = 0; i < s.SlotCount; i++)
                        {
                            if (s.GetSlot(i)!.RawKind == (int)SyntaxKind.CloseBracketToken)
                            {
                                closeIdx = i;
                                break;
                            }
                        }

                        AppendPlainTextChildren(node, 1, closeIdx, sb);
                    }

                    break;
                }
            }
        }

        private void AppendPlainTextToken(GreenToken token, PooledStringBuilder sb)
        {
            switch ((SyntaxKind)token.RawKind)
            {
                case SyntaxKind.TextToken or SyntaxKind.OpenBracketToken or SyntaxKind.ExclamationOpenBracketToken or SyntaxKind.CloseBracketToken or SyntaxKind.ExtendedAutolinkToken or SyntaxKind.ExtensionTextToken:
                    AppendTokenText(token, sb);
                    break;
                case SyntaxKind.EscapedCharacterToken:
                    if (_inTableCell && token.Text.Contains("\\|", StringComparison.Ordinal))
                    {
                        var replaced = token.Text.Replace("\\|", "|", StringComparison.Ordinal);
                        sb.Append(replaced.AsSpan(1));
                    }
                    else
                    {
                        sb.Append(token.Text.AsSpan(1));
                    }

                    break;
                case SyntaxKind.EntityToken:
                {
                    Span<char> buf = stackalloc char[2];
                    sb.Append(HtmlEntities.Decode(token.Text.AsSpan(), buf));
                    break;
                }
                case SyntaxKind.EmojiToken:
                    sb.Append(_options.EmojiMapping.TryGetEmoji(token.Text, out var emoji) ? emoji : token.Text);
                    break;
                case SyntaxKind.SmartyPantToken:
                {
                    var pant = (MarkdownSmartyPant)(token is SyntaxTokenWithValue<int> intToken ? intToken.TypedValue : 0);
                    sb.Append(pant switch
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
                }
                case SyntaxKind.LineEndingToken or SyntaxKind.HardLineBreakToken:
                    sb.Append('\n');
                    break;
            }
        }

        private void AppendCodeSpanPlainText(GreenNode code, PooledStringBuilder sb)
        {
            var slot = code.GetSlot(0);
            if (slot is not { IsList: true } || slot.SlotCount <= 2)
            {
                return;
            }

            var startLen = sb.Length;
            for (var i = 1; i < slot.SlotCount - 1; i++)
            {
                if (slot.GetSlot(i) is GreenToken token)
                {
                    if (token.RawKind == (int)SyntaxKind.LineEndingToken)
                    {
                        sb.Append(' ');
                    }
                    else
                    {
                        AppendTokenText(token, sb);
                    }
                }
            }

            var span = sb.AsSpan()[startLen..];
            if (span.Length >= 2 && span[0] == ' ' && span[^1] == ' ' && span.ContainsAnyExcept(' '))
            {
                var trimmed = span[1..^1].ToString();
                // Rewrite trimmed slice in-place
                var existing = startLen == 0 ? "" : sb.AsSpan()[..startLen].ToString();
                sb.Clear();
                sb.Append(existing);
                sb.Append(trimmed);
            }
        }

        private void AppendAutolinkPlainText(GreenNode autolink, PooledStringBuilder sb)
        {
            var kind = (SyntaxKind)autolink.RawKind;
            var first = GetFirstDirectToken(autolink);
            if (first is null)
            {
                return;
            }

            if (kind == SyntaxKind.Autolink)
            {
                var text = _inTableCell && first.Text.Contains("\\|", StringComparison.Ordinal)
                    ? first.Text.Replace("\\|", "|", StringComparison.Ordinal)
                    : first.Text;
                sb.Append(text.AsSpan(1, text.Length - 2));
            }
            else if (kind == SyntaxKind.MarkdigAutolink)
            {
                var text = _inTableCell && first.Text.Contains("\\|", StringComparison.Ordinal)
                    ? first.Text.Replace("\\|", "|", StringComparison.Ordinal)
                    : first.Text;
                var span = text.AsSpan();
                sb.Append(span.StartsWith("mailto:", StringComparison.Ordinal) ? span[7..] : span.StartsWith("tel:", StringComparison.Ordinal) ? span[4..] : span);
            }
            else
            {
                AppendPlainTextChildren(autolink, 0, int.MaxValue, sb);
            }
        }

        private bool TryWriteMedia(string url)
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

                    _output.Append("<iframe src=\"");
                    AppendNormalizedUrl(iframeUrl.AsSpan());
                    _output.Append('"');
                    AppendMediaClasses(mediaOptions.Class, host.Class);
                    if (!string.IsNullOrEmpty(mediaOptions.Width))
                    {
                        _output.Append(" width=\"");
                        AppendAttributeEscaped(mediaOptions.Width);
                        _output.Append('"');
                    }

                    if (!string.IsNullOrEmpty(mediaOptions.Height))
                    {
                        _output.Append(" height=\"");
                        AppendAttributeEscaped(mediaOptions.Height);
                        _output.Append('"');
                    }

                    _output.Append(" frameborder=\"0\"");
                    if (host.AllowFullScreen)
                    {
                        _output.Append(" allowfullscreen=\"\"");
                    }

                    _output.Append("></iframe>");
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
            _output.Append('<').Append(tag);
            AppendMediaClasses(mediaOptions.Class, null);
            _output.Append(" width=\"");
            AppendAttributeEscaped(mediaOptions.Width ?? "");
            _output.Append('"');
            if (!isAudio)
            {
                _output.Append(" height=\"");
                AppendAttributeEscaped(mediaOptions.Height ?? "");
                _output.Append('"');
            }

            if (mediaOptions.AddControls)
            {
                _output.Append(" controls=\"\"");
            }

            _output.Append("><source type=\"");
            AppendAttributeEscaped(mimeType);
            _output.Append("\" src=\"");
            AppendNormalizedUrl(originalUrl.AsSpan());
            _output.Append("\"></source></").Append(tag).Append('>');
            return true;

            static bool IsHttpOrHttps(Uri uri) => uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps;
        }

        private void AppendMediaClasses(string? class1, string? class2)
        {
            var has1 = !string.IsNullOrEmpty(class1);
            var has2 = !string.IsNullOrEmpty(class2);
            if (!has1 && !has2)
            {
                return;
            }

            _output.Append(" class=\"");
            if (has1)
            {
                AppendAttributeEscaped(class1);
                if (has2)
                {
                    _output.Append(' ');
                }
            }

            if (has2)
            {
                AppendAttributeEscaped(class2);
            }

            _output.Append('"');
        }

        private void AppendNormalizedUrl(ReadOnlySpan<char> uri)
        {
            if (_rendererOptions.BaseUrl is not null || _rendererOptions.LinkRewriter is not null)
            {
                var str = uri.ToString();
                if (_rendererOptions.BaseUrl is { } baseUrl && Uri.TryCreate(str, UriKind.RelativeOrAbsolute, out var relative) && !relative.IsAbsoluteUri && Uri.TryCreate(baseUrl, relative, out var absolute))
                {
                    str = absolute.AbsoluteUri;
                }

                if (_rendererOptions.LinkRewriter is { } rewriter)
                {
                    str = rewriter(str);
                }

                uri = str.AsSpan();
            }

            var escapeNonAscii = _rendererOptions.EscapeNonAsciiUrlCharacters;
            var isSafe = !uri.ContainsAnyExcept(MarkdownHtmlRenderer.UriSafeCharacters) || (!escapeNonAscii && MarkdownHtmlRenderer.IsSafeExceptNonAscii(uri));
            if (isSafe)
            {
                if (_rendererOptions.AllowedUrlSchemes is { } allowedSchemes && !MarkdownHtmlRenderer.Writer.IsAllowedUrl(uri, allowedSchemes))
                {
                    return;
                }

                AppendAttributeEscaped(uri);
                return;
            }

            var sb = UrlScratch;
            sb.Clear();
            AppendPercentEncoded(uri, escapeNonAscii, sb);
            var normalized = sb.AsSpan();
            if (_rendererOptions.AllowedUrlSchemes is { } schemes && !MarkdownHtmlRenderer.Writer.IsAllowedUrl(normalized, schemes))
            {
                return;
            }

            AppendAttributeEscaped(normalized);
        }

        private void AppendNormalizedUrlFromScratch(PooledStringBuilder sb)
        {
            // Copies sb if we need to re-encode into UrlScratch
            if (_rendererOptions.BaseUrl is not null || _rendererOptions.LinkRewriter is not null)
            {
                AppendNormalizedUrl(sb.ToString().AsSpan());
                return;
            }

            var uri = sb.AsSpan();
            var escapeNonAscii = _rendererOptions.EscapeNonAsciiUrlCharacters;
            var isSafe = !uri.ContainsAnyExcept(MarkdownHtmlRenderer.UriSafeCharacters) || (!escapeNonAscii && MarkdownHtmlRenderer.IsSafeExceptNonAscii(uri));
            if (isSafe)
            {
                if (_rendererOptions.AllowedUrlSchemes is { } allowedSchemes && !MarkdownHtmlRenderer.Writer.IsAllowedUrl(uri, allowedSchemes))
                {
                    return;
                }

                AppendAttributeEscaped(uri);
                return;
            }

            var str = uri.ToString();
            sb.Clear();
            AppendPercentEncoded(str.AsSpan(), escapeNonAscii, sb);
            var normalized = sb.AsSpan();
            if (_rendererOptions.AllowedUrlSchemes is { } schemes && !MarkdownHtmlRenderer.Writer.IsAllowedUrl(normalized, schemes))
            {
                return;
            }

            AppendAttributeEscaped(normalized);
        }

        private static void AppendPercentEncoded(ReadOnlySpan<char> uri, bool escapeNonAscii, PooledStringBuilder target)
        {
            const string Hex = "0123456789ABCDEF";
            Span<byte> bytes = stackalloc byte[4];
            for (var i = 0; i < uri.Length; i++)
            {
                var c = uri[i];
                if (c == '%' && i + 2 < uri.Length && char.IsAsciiHexDigit(uri[i + 1]) && char.IsAsciiHexDigit(uri[i + 2]))
                {
                    target.Append(c);
                }
                else if (MarkdownHtmlRenderer.UriSafeCharacters.Contains(c) || (!escapeNonAscii && c >= 128))
                {
                    target.Append(c);
                }
                else
                {
                    if (Rune.DecodeFromUtf16(uri[i..], out var rune, out var consumed) != OperationStatus.Done || c == '\0')
                    {
                        rune = Rune.ReplacementChar;
                        consumed = 1;
                    }

                    var length = rune.EncodeToUtf8(bytes);
                    for (var j = 0; j < length; j++)
                    {
                        var b = bytes[j];
                        target.Append('%');
                        target.Append(Hex[b >> 4]);
                        target.Append(Hex[b & 0xF]);
                    }

                    i += consumed - 1;
                }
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

        private void AppendHtml(ReadOnlySpan<char> html, bool followedByLineEnding = false)
        {
            while (!html.IsEmpty)
            {
                var index = _tagFilter ? html.IndexOfAny('<', '\0') : html.IndexOf('\0');
                if (index < 0)
                {
                    _output.Append(html);
                    return;
                }

                _output.Append(html[..index]);
                if (html[index] == '\0')
                {
                    _output.Append('\uFFFD');
                }
                else
                {
                    _output.Append(MarkdownHtmlRenderer.IsDisallowedTag(html[index..], followedByLineEnding) ? "&lt;" : "<");
                }

                html = html[(index + 1)..];
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AppendEscaped(scoped ReadOnlySpan<char> text) => _output.AppendHtmlEscaped(text);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AppendAttributeEscaped(scoped ReadOnlySpan<char> text) => _output.AppendHtmlEscaped(text);

        private void AppendSoftEscaped(scoped ReadOnlySpan<char> text)
        {
            while (!text.IsEmpty)
            {
                var index = text.IndexOfAny(MarkdownHtmlRenderer.SoftEscapedCharacters);
                if (index < 0)
                {
                    _output.Append(text);
                    return;
                }

                _output.Append(text[..index]);
                _output.Append(text[index] switch
                {
                    '<' => "&lt;",
                    '&' => "&amp;",
                    _ => "\uFFFD",
                });
                text = text[(index + 1)..];
            }
        }

        // --- Green tree utility helpers ---

        private static bool IsBlockContainer(SyntaxKind kind) => kind is SyntaxKind.Document or SyntaxKind.BlockQuote or SyntaxKind.Alert or SyntaxKind.List or SyntaxKind.ListItem or SyntaxKind.FootnoteDefinition or SyntaxKind.CustomContainer or SyntaxKind.DefinitionList or SyntaxKind.DefinitionItem or SyntaxKind.Figure or SyntaxKind.Footer or SyntaxKind.ExtensionBlock;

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
                return slot is GreenToken tok && tok.RawKind == (int)kind ? tok : null;
            }

            for (var i = 0; i < slot.SlotCount; i++)
            {
                if (slot.GetSlot(i) is GreenToken tok && tok.RawKind == (int)kind)
                {
                    return tok;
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
                if (slot.GetSlot(i) is not GreenToken tok)
                {
                    continue;
                }

                if (tok.RawKind == (int)kind)
                {
                    return tok;
                }

                if (tok.RawKind == (int)stopAt)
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
                if (current is GreenToken token)
                {
                    return token;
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
                if (current is GreenToken token)
                {
                    return token;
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
                if (child is not { RawKind: (int)SyntaxKind.ListItem })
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
