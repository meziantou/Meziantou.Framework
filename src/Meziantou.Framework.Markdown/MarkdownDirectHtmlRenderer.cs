using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Meziantou.Framework.Markdown.Parsing;
using Meziantou.Framework.Markdown.Syntax.InternalSyntax;

namespace Meziantou.Framework.Markdown;

/// <summary>
/// Direct HTML renderer that reads parsed <see cref="BuildElement"/> spans from a <see cref="TreeBuffer"/> and the
/// original Markdown source string without allocating green nodes, tokens, trivia, <see cref="SourceText"/>, or red nodes.
/// </summary>
internal static class MarkdownDirectHtmlRenderer
{
    public static bool CanAttempt(MarkdownParseOptions parseOptions, MarkdownHtmlRendererOptions rendererOptions)
    {
        if (!rendererOptions.NodeRenderers.IsEmpty || rendererOptions.PragmaLines)
        {
            return false;
        }

        return (parseOptions.Extensions & (MarkdownExtensions.Bootstrap | MarkdownExtensions.Globalization)) == MarkdownExtensions.None;
    }

    public static bool CanRender(TreeBuffer elements, MarkdownHtmlRendererOptions rendererOptions)
    {
        var disallowed = MarkdownRareKinds.GenericAttributes | MarkdownRareKinds.GridTable | MarkdownRareKinds.Footnote | MarkdownRareKinds.Abbreviation | MarkdownRareKinds.Extension;
        if (rendererOptions.MathRendering != MarkdownMathRendering.Latex)
        {
            disallowed |= MarkdownRareKinds.Math;
        }

        return elements.Count > 0 && (elements.RareKinds & disallowed) == MarkdownRareKinds.None;
    }

    public static string Render(string text, TreeBuffer buffer, MarkdownParseOptions options, MarkdownHtmlRendererOptions rendererOptions)
    {
        var writer = new DirectWriter(text, buffer.AsSpan(), options, rendererOptions);
        try
        {
            writer.WriteBlocks(0);
            return writer.ToString();
        }
        finally
        {
            writer.Dispose();
        }
    }

    private ref struct DirectWriter
    {
        private const long MaximumAutocompletedCells = 0x80000;

        private readonly string _text;
        private readonly ReadOnlySpan<BuildElement> _elements;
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

        private int _trimmedCellStart;
        private int _trimmedCellEnd;

        private Dictionary<string, int>? _definitions;
        private Dictionary<int, (string Destination, string? Title)>? _definitionValues;
        private Dictionary<string, int>? _headingsByLabel;
        private Dictionary<int, string>? _headingIds;
        private HashSet<string>? _usedHeadingIds;
        private Dictionary<string, int>? _lastHeadingSuffixes;

        public DirectWriter(string text, ReadOnlySpan<BuildElement> elements, MarkdownParseOptions options, MarkdownHtmlRendererOptions rendererOptions)
        {
            _text = text;
            _elements = elements;
            _options = options;
            _rendererOptions = rendererOptions;
            _maximumCopiedLength = Math.Max(100_000, text.Length);
            _output = new PooledStringBuilder(text.Length + Math.Min(text.Length, 1 << 20) + 16);

            var extensions = options.Extensions;
            _tagFilter = extensions.HasFlag(MarkdownExtensions.TagFilter);
            _hardLineBreaks = extensions.HasFlag(MarkdownExtensions.HardLineBreaks);
            _diagrams = extensions.HasFlag(MarkdownExtensions.Diagrams);
            _autoIdentifiers = extensions.HasFlag(MarkdownExtensions.AutoIdentifiers);
            _autoLink = _autoIdentifiers && options.AutoIdentifierOptions.HasFlag(MarkdownAutoIdentifierOptions.AutoLink);
            _mediaLinks = extensions.HasFlag(MarkdownExtensions.MediaLinks);
            _genericAttributes = extensions.HasFlag(MarkdownExtensions.GenericAttributes);
            _hasLinkRel = !string.IsNullOrWhiteSpace(rendererOptions.LinkRel);
            _trimmedCellStart = -1;
            _trimmedCellEnd = -1;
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
        private readonly ReadOnlySpan<char> SpanOf(BuildElement el) => _text.AsSpan(el.Start, el.End - el.Start);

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

        public void WriteBlocks(int containerIndex, bool containerIsFirstBlock = true, bool inheritFirstBlock = false)
        {
            var end = containerIndex + 1 + _elements[containerIndex].Value;
            var isFirst = true;
            var i = containerIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                }
                else
                {
                    var next = i + 1 + el.Value;
                    WriteBlock(i, isFirstBlock: inheritFirstBlock ? containerIsFirstBlock : isFirst);
                    isFirst = false;
                    i = next;
                }
            }
        }

        private void WriteBlock(int blockIndex, bool isFirstBlock)
        {
            var block = _elements[blockIndex];
            switch (block.Kind)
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

                    WriteInlines(blockIndex);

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
                    WriteHeading(blockIndex);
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
                    WriteBlocks(blockIndex);
                    _blockQuoteDepth--;
                    _inTightList = prevTight;
                    _inFooter = prevFooter;
                    Cr();
                    _output.Append("</blockquote>");
                    Cr();
                    break;
                }

                case SyntaxKind.List:
                    WriteList(blockIndex);
                    break;

                case SyntaxKind.FencedCodeBlock or SyntaxKind.IndentedCodeBlock:
                    WriteCodeBlock(blockIndex);
                    break;

                case SyntaxKind.HtmlBlock:
                    CrUnlessFirstInContainer();
                    AppendHtmlBlock(blockIndex);
                    Cr();
                    break;

                case SyntaxKind.Table:
                    WriteGfmTable(blockIndex);
                    break;

                case SyntaxKind.PipeTable:
                    WritePipeTable(blockIndex);
                    break;

                case SyntaxKind.Alert:
                    WriteAlert(blockIndex);
                    break;

                case SyntaxKind.CustomContainer:
                    WriteCustomContainer(blockIndex);
                    break;

                case SyntaxKind.DefinitionList:
                    WriteDefinitionList(blockIndex, isFirstBlock);
                    break;

                case SyntaxKind.Figure:
                    Cr();
                    _output.Append("<figure>\n");
                    WriteBlocks(blockIndex);
                    _output.Append("</figure>");
                    Cr();
                    break;

                case SyntaxKind.FigureCaption:
                    Cr();
                    _output.Append("<figcaption>");
                    WriteInlines(blockIndex);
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
                    WriteBlocks(blockIndex);
                    _firstInContainer = false;
                    _inTightList = prevTight;
                    _inFooter = prevFooter;
                    _output.Append("</footer>");
                    Cr();
                    break;
                }

                case SyntaxKind.MathBlock:
                    WriteMathBlock(blockIndex);
                    break;
            }
        }

        private void WriteHeading(int headingIndex)
        {
            var isSetext = _elements[headingIndex].Kind == SyntaxKind.SetextHeading;
            var level = GetHeadingLevel(headingIndex, isSetext);
            CrUnlessFirstInContainer();
            _output.Append("<h").Append((char)('0' + level));
            if (_autoIdentifiers)
            {
                var id = GetHeadingId(headingIndex);
                _output.Append(" id=\"");
                AppendPrefixedId(id);
                _output.Append('"');
            }

            _output.Append('>');
            WriteInlines(headingIndex, keepTrailingLineBreak: true, skippedKind: SyntaxKind.AtxHeadingMarkerToken, otherSkippedKind: SyntaxKind.AtxHeadingClosingSequenceToken, lastSkippedKind: SyntaxKind.SetextHeadingUnderlineToken);
            _output.Append("</h").Append((char)('0' + level)).Append('>');
            Cr();
        }

        private readonly int GetHeadingLevel(int headingIndex, bool isSetext)
        {
            var end = headingIndex + 1 + _elements[headingIndex].Value;
            if (isSetext)
            {
                for (var i = end - 1; i > headingIndex; i--)
                {
                    var el = _elements[i];
                    if (el.Kind == SyntaxKind.SetextHeadingUnderlineToken)
                    {
                        return _text[el.Start] == '=' ? 1 : 2;
                    }
                }

                return 2;
            }
            else
            {
                var i = headingIndex + 1;
                while (i < end)
                {
                    var el = _elements[i];
                    if (el.Kind == SyntaxKind.AtxHeadingMarkerToken)
                    {
                        return el.End - el.Start;
                    }

                    i += el.IsToken ? 1 : 1 + el.Value;
                }

                return 1;
            }
        }

        private void WriteAlert(int alertIndex)
        {
            var alertKind = ReadOnlySpan<char>.Empty;
            var end = alertIndex + 1 + _elements[alertIndex].Value;
            var i = alertIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                }
                else
                {
                    if (el.Kind == SyntaxKind.Paragraph && el.Value > 0 && _elements[i + 1].Kind == SyntaxKind.AlertKindToken)
                    {
                        var tok = _elements[i + 1];
                        alertKind = _text.AsSpan(tok.Start + 2, tok.End - tok.Start - 3);
                        break;
                    }

                    i += 1 + el.Value;
                }
            }

            Cr();
            _output.Append("<div class=\"markdown-alert markdown-alert-");
            for (var k = 0; k < alertKind.Length; k++)
            {
                _output.Append(char.ToLowerInvariant(alertKind[k]));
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
            WriteBlocks(alertIndex);
            _blockQuoteDepth--;
            _inTightList = prevTight;
            _inFooter = prevFooter;
            Cr();
            _output.Append("</div>");
            Cr();
        }

        private void WriteCustomContainer(int containerIndex)
        {
            Cr();
            var infoIdx = FindDirectToken(containerIndex, SyntaxKind.InfoStringToken);
            if (infoIdx >= 0)
            {
                var name = MarkdownText.Unescape(SpanOf(_elements[infoIdx]), Scratch);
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
            WriteBlocks(containerIndex);
            _firstInContainer = false;
            _output.Append("</div>");
            Cr();
        }

        private void WriteDefinitionList(int listIndex, bool isFirstBlockInContainer)
        {
            Cr();
            _output.Append("<dl>\n");
            var paragraphOnNewLine = !isFirstBlockInContainer;
            var listEnd = listIndex + 1 + _elements[listIndex].Value;
            var i = listIndex + 1;
            while (i < listEnd)
            {
                var item = _elements[i];
                if (item.IsToken)
                {
                    i++;
                    continue;
                }

                var itemEnd = i + 1 + item.Value;
                if (item.Kind == SyntaxKind.DefinitionItem)
                {
                    var blankLineCount = 0;
                    var blockCount = 0;
                    var singleBlockIdx = -1;
                    var j = i + 1;
                    while (j < itemEnd)
                    {
                        var child = _elements[j];
                        if (child.IsToken)
                        {
                            if (child.Kind == SyntaxKind.DefinitionMarkerToken)
                            {
                                blankLineCount = child.Value;
                            }

                            j++;
                        }
                        else
                        {
                            if (child.Kind == SyntaxKind.DefinitionTerm)
                            {
                                _output.Append("<dt>");
                                WriteInlines(j);
                                _output.Append("</dt>");
                                Cr();
                            }
                            else if (child.Kind is not (SyntaxKind.LinkReferenceDefinition or SyntaxKind.AbbreviationDefinition))
                            {
                                blockCount++;
                                singleBlockIdx = j;
                            }

                            j += 1 + child.Value;
                        }
                    }

                    if (blockCount > 0 || blankLineCount != 0)
                    {
                        _output.Append("<dd>");
                        if (blockCount == 1 && _elements[singleBlockIdx].Kind == SyntaxKind.Paragraph && blankLineCount == 0)
                        {
                            WriteInlines(singleBlockIdx);
                            _output.Append("</dd>");
                            Cr();
                        }
                        else
                        {
                            var prevTight = _inTightList;
                            _inTightList = false;
                            _firstInContainer = true;
                            _paragraphOnNewLineInDefinition = paragraphOnNewLine;
                            j = i + 1;
                            while (j < itemEnd)
                            {
                                var child = _elements[j];
                                if (child.IsToken)
                                {
                                    j++;
                                }
                                else
                                {
                                    if (child.Kind is not (SyntaxKind.DefinitionTerm or SyntaxKind.LinkReferenceDefinition or SyntaxKind.AbbreviationDefinition))
                                    {
                                        WriteBlock(j, isFirstBlock: isFirstBlockInContainer);
                                    }

                                    j += 1 + child.Value;
                                }
                            }

                            _inTightList = prevTight;
                            _firstInContainer = false;
                            _paragraphOnNewLineInDefinition = false;
                            Cr();
                            _output.Append("</dd>\n");
                        }
                    }
                }

                i = itemEnd;
            }

            Cr();
            _output.Append("</dl>");
            Cr();
        }

        private void WriteList(int listIndex)
        {
            Cr();
            var listEnd = listIndex + 1 + _elements[listIndex].Value;
            var firstItemIdx = -1;
            var i = listIndex + 1;
            while (i < listEnd)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                }
                else
                {
                    if (el.Kind == SyntaxKind.ListItem)
                    {
                        firstItemIdx = i;
                        break;
                    }

                    i += 1 + el.Value;
                }
            }

            var markerIdx = firstItemIdx >= 0 ? FindDirectToken(firstItemIdx, SyntaxKind.ListMarkerToken) : -1;
            var markerSpan = markerIdx >= 0 ? SpanOf(_elements[markerIdx]) : ReadOnlySpan<char>.Empty;
            var isOrdered = markerSpan.Length > 0 && markerSpan[0] is not ('-' or '+' or '*');
            if (isOrdered)
            {
                var orderedStyle = (MarkdownOrderedListStyle)_elements[markerIdx].Value;
                var prefix = markerSpan[..Math.Max(markerSpan.Length - 1, 0)];
                var startNumber = orderedStyle switch
                {
                    MarkdownOrderedListStyle.LowerAlpha or MarkdownOrderedListStyle.UpperAlpha => (prefix[0] | 0x20) - 'a' + 1,
                    MarkdownOrderedListStyle.LowerRoman or MarkdownOrderedListStyle.UpperRoman => BlockParser.RomanToNumber(prefix),
                    _ => int.Parse(prefix, CultureInfo.InvariantCulture),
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

            var isTight = IsListTight(listIndex, _blockQuoteDepth);
            var prevTight = _inTightList;
            var prevFooter = _inFooter;
            _inTightList = isTight;
            _inFooter = false;

            i = listIndex + 1;
            while (i < listEnd)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                }
                else
                {
                    if (el.Kind == SyntaxKind.ListItem)
                    {
                        WriteListItem(i);
                    }

                    i += 1 + el.Value;
                }
            }

            _inTightList = prevTight;
            _inFooter = prevFooter;
            Cr();
            _output.Append(isOrdered ? "</ol>" : "</ul>");
            Cr();
        }

        private void WriteListItem(int itemIndex)
        {
            _output.Append("<li>");
            var end = itemIndex + 1 + _elements[itemIndex].Value;
            var taskIdx = -1;
            var firstBlockIdx = -1;
            var i = itemIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    if (el.Kind == SyntaxKind.TaskListItemMarkerToken)
                    {
                        taskIdx = i;
                    }

                    i++;
                }
                else
                {
                    firstBlockIdx = i;
                    break;
                }
            }

            if (taskIdx >= 0)
            {
                var taskEl = _elements[taskIdx];
                var checkbox = _text[taskEl.Start + 1] != ' '
                    ? "<input checked=\"\" disabled=\"\" type=\"checkbox\"> "
                    : "<input disabled=\"\" type=\"checkbox\"> ";
                if (firstBlockIdx >= 0 && _elements[firstBlockIdx].Kind == SyntaxKind.Paragraph)
                {
                    _pendingCheckbox = checkbox;
                }
                else
                {
                    _output.Append(checkbox);
                }
            }

            WriteBlocks(itemIndex);
            _output.Append("</li>");
            Cr();
        }

        private void WriteCodeBlock(int codeIndex)
        {
            var isFenced = _elements[codeIndex].Kind == SyntaxKind.FencedCodeBlock;
            var language = ReadOnlySpan<char>.Empty;
            if (isFenced)
            {
                var infoIdx = FindLeadingToken(codeIndex, SyntaxKind.InfoStringToken, stopAt: SyntaxKind.CodeLineToken);
                if (infoIdx >= 0)
                {
                    var rawInfo = SpanOf(_elements[infoIdx]);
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
                AppendCode(codeIndex, soft: true);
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

            AppendCode(codeIndex, soft: false);
            _output.Append("</code></pre>");
            Cr();
        }

        private void AppendCode(int codeIndex, bool soft)
        {
            var end = codeIndex + 1 + _elements[codeIndex].Value;
            for (var i = codeIndex + 1; i < end; i++)
            {
                var el = _elements[i];
                if (el.Kind != SyntaxKind.CodeLineToken)
                {
                    continue;
                }

                if (el.Value > 0)
                {
                    _output.Append(' ', el.Value);
                }

                var line = MarkdownText.TrimLineEnding(SpanOf(el));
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
        }

        private void WriteMathBlock(int mathIndex)
        {
            Cr();
            _output.Append("<div class=\"math\">\n\\[\n");
            var end = mathIndex + 1 + _elements[mathIndex].Value;
            for (var i = mathIndex + 1; i < end; i++)
            {
                var el = _elements[i];
                if (el.Kind != SyntaxKind.MathLineToken)
                {
                    continue;
                }

                if (el.Value > 0)
                {
                    _output.Append(' ', el.Value);
                }

                AppendEscaped(MarkdownText.TrimLineEnding(SpanOf(el)));
                _output.Append('\n');
            }

            _output.Append("\\]</div>");
            Cr();
        }

        private void AppendHtmlBlock(int htmlIndex)
        {
            var end = htmlIndex + 1 + _elements[htmlIndex].Value;
            var first = true;
            for (var i = htmlIndex + 1; i < end; i++)
            {
                var el = _elements[i];
                if (el.Kind == SyntaxKind.HtmlLineToken)
                {
                    if (!first)
                    {
                        _output.Append('\n');
                    }

                    if (el.Value > 0)
                    {
                        _output.Append(' ', el.Value);
                    }

                    AppendHtml(MarkdownText.TrimLineEnding(SpanOf(el)), followedByLineEnding: true);
                    first = false;
                }
            }
        }

        private void WriteGfmTable(int tableIndex)
        {
            var tableEnd = tableIndex + 1 + _elements[tableIndex].Value;
            var headerIdx = -1;
            var delimiterIdx = -1;
            var firstBodyIdx = -1;

            var i = tableIndex + 1;
            while (i < tableEnd)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                }
                else
                {
                    if (el.Kind == SyntaxKind.TableHeaderRow)
                    {
                        headerIdx = i;
                    }
                    else if (el.Kind == SyntaxKind.TableDelimiterRow)
                    {
                        delimiterIdx = i;
                    }
                    else if (el.Kind == SyntaxKind.TableRow && firstBodyIdx < 0)
                    {
                        firstBodyIdx = i;
                    }

                    i += 1 + el.Value;
                }
            }

            var alignments = GetGfmAlignments(delimiterIdx);
            Cr();
            _output.Append("<table>\n<thead>\n");
            if (headerIdx >= 0)
            {
                WriteGfmTableRow(headerIdx, isHeader: true, alignments, alignments.Length);
            }

            _output.Append("</thead>\n");
            if (firstBodyIdx >= 0)
            {
                long missingCells = 0;
                i = firstBodyIdx;
                while (i < tableEnd)
                {
                    var el = _elements[i];
                    if (el.IsToken)
                    {
                        i++;
                    }
                    else
                    {
                        if (el.Kind == SyntaxKind.TableRow)
                        {
                            missingCells += Math.Max(0, alignments.Length - CountCells(i));
                        }

                        i += 1 + el.Value;
                    }
                }

                var completeShortRows = !(missingCells > 0 && _autocompletedCells >= MaximumAutocompletedCells);
                if (completeShortRows)
                {
                    _autocompletedCells += missingCells;
                }

                _output.Append("<tbody>\n");
                i = firstBodyIdx;
                while (i < tableEnd)
                {
                    var el = _elements[i];
                    if (el.IsToken)
                    {
                        i++;
                    }
                    else
                    {
                        if (el.Kind == SyntaxKind.TableRow)
                        {
                            var cellCount = completeShortRows ? alignments.Length : Math.Min(alignments.Length, CountCells(i));
                            WriteGfmTableRow(i, isHeader: false, alignments, cellCount);
                        }

                        i += 1 + el.Value;
                    }
                }

                _output.Append("</tbody>\n");
            }

            _output.Append("</table>\n");
        }

        private readonly MarkdownTableAlignment[] GetGfmAlignments(int delimiterRowIndex)
        {
            if (delimiterRowIndex < 0)
            {
                return [];
            }

            var end = delimiterRowIndex + 1 + _elements[delimiterRowIndex].Value;
            var count = 0;
            for (var i = delimiterRowIndex + 1; i < end; i++)
            {
                if (_elements[i].Kind == SyntaxKind.TableDelimiterToken)
                {
                    count++;
                }
            }

            if (count == 0)
            {
                return [];
            }

            var alignments = new MarkdownTableAlignment[count];
            var idx = 0;
            for (var i = delimiterRowIndex + 1; i < end; i++)
            {
                var el = _elements[i];
                if (el.Kind == SyntaxKind.TableDelimiterToken)
                {
                    alignments[idx++] = (_text[el.Start] == ':', _text[el.End - 1] == ':') switch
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

        private void WriteGfmTableRow(int rowIndex, bool isHeader, MarkdownTableAlignment[] alignments, int cellCount)
        {
            var openTag = isHeader ? "<th" : "<td";
            var closeTag = isHeader ? "</th>\n" : "</td>\n";
            _output.Append("<tr>\n");
            var rowEnd = rowIndex + 1 + _elements[rowIndex].Value;
            var i = rowIndex + 1;
            for (var col = 0; col < cellCount; col++)
            {
                _output.Append(openTag);
                AppendAlignmentAttribute(alignments[col]);
                _output.Append('>');

                var cellIdx = -1;
                while (i < rowEnd)
                {
                    var el = _elements[i];
                    if (el.IsToken)
                    {
                        i++;
                    }
                    else
                    {
                        var next = i + 1 + el.Value;
                        if (el.Kind == SyntaxKind.TableCell)
                        {
                            cellIdx = i;
                            i = next;
                            break;
                        }

                        i = next;
                    }
                }

                if (cellIdx >= 0)
                {
                    _inTableCell = true;
                    WriteInlines(cellIdx);
                    _inTableCell = false;
                }

                _output.Append(closeTag);
            }

            _output.Append("</tr>\n");
        }

        private void WritePipeTable(int tableIndex)
        {
            var tableEnd = tableIndex + 1 + _elements[tableIndex].Value;
            var pipeTableOptions = _options.PipeTableOptions;
            var headerIdx = -1;
            var delimiterIdx = -1;
            var firstBodyIdx = -1;
            var columnCount = 0;

            var i = tableIndex + 1;
            while (i < tableEnd)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                    continue;
                }

                var next = i + 1 + el.Value;
                switch (el.Kind)
                {
                    case SyntaxKind.TableHeaderRow:
                        headerIdx = i;
                        var hCells = CountCells(i);
                        columnCount = pipeTableOptions.UseHeaderForColumnCount ? hCells : Math.Max(columnCount, hCells);
                        break;

                    case SyntaxKind.TableDelimiterRow:
                        delimiterIdx = i;
                        break;

                    case SyntaxKind.TableRow:
                        if (firstBodyIdx < 0)
                        {
                            firstBodyIdx = i;
                            if (pipeTableOptions.UseHeaderForColumnCount && headerIdx < 0)
                            {
                                columnCount = CountCells(i);
                            }
                        }

                        if (!pipeTableOptions.UseHeaderForColumnCount)
                        {
                            columnCount = Math.Max(columnCount, CountCells(i));
                        }

                        break;
                }

                i = next;
            }

            long missingCells = headerIdx >= 0 ? Math.Max(0, columnCount - CountCells(headerIdx)) : 0;
            if (firstBodyIdx >= 0)
            {
                i = firstBodyIdx;
                while (i < tableEnd)
                {
                    var el = _elements[i];
                    if (el.IsToken)
                    {
                        i++;
                    }
                    else
                    {
                        if (el.Kind == SyntaxKind.TableRow)
                        {
                            missingCells += Math.Max(0, columnCount - CountCells(i));
                        }

                        i += 1 + el.Value;
                    }
                }
            }

            var completeShortRows = missingCells <= MaximumAutocompletedCells - _autocompletedCells;
            if (completeShortRows)
            {
                _autocompletedCells += missingCells;
            }

            var columns = delimiterIdx >= 0 ? GetPipeTableColumns(delimiterIdx) : null;

            Cr();
            _output.Append("<table>\n");
            if (pipeTableOptions.InferColumnWidthsFromSeparator && columns is { Count: > 0 })
            {
                WritePipeTableColumnWidths(columns);
            }

            if (headerIdx >= 0)
            {
                _output.Append("<thead>\n");
                var cellCount = completeShortRows ? columnCount : Math.Min(columnCount, CountCells(headerIdx));
                WritePipeTableRow(headerIdx, isHeader: true, cellCount, columns);
                _output.Append("</thead>\n");
            }

            if (firstBodyIdx >= 0)
            {
                _output.Append("<tbody>\n");
                i = firstBodyIdx;
                while (i < tableEnd)
                {
                    var el = _elements[i];
                    if (el.IsToken)
                    {
                        i++;
                    }
                    else
                    {
                        if (el.Kind == SyntaxKind.TableRow)
                        {
                            var cellCount = completeShortRows ? columnCount : Math.Min(columnCount, CountCells(i));
                            WritePipeTableRow(i, isHeader: false, cellCount, columns);
                        }

                        i += 1 + el.Value;
                    }
                }

                _output.Append("</tbody>\n");
            }

            _output.Append("</table>\n");
        }

        private readonly int CountCells(int rowIndex)
        {
            var end = rowIndex + 1 + _elements[rowIndex].Value;
            var cells = 0;
            var i = rowIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                }
                else
                {
                    if (el.Kind == SyntaxKind.TableCell)
                    {
                        cells++;
                    }

                    i += 1 + el.Value;
                }
            }

            return cells;
        }

        private readonly List<(MarkdownTableAlignment Alignment, int DashCount)>? GetPipeTableColumns(int delimiterRowIndex)
        {
            var firstTok = GetFirstTokenIndex(delimiterRowIndex);
            var lastTok = GetLastTokenIndex(delimiterRowIndex);
            if (firstTok < 0 || lastTok < 0)
            {
                return null;
            }

            var rowStart = _elements[firstTok].Start;
            var rowEnd = _elements[lastTok].End;
            var end = delimiterRowIndex + 1 + _elements[delimiterRowIndex].Value;
            var pipes = new List<int>();
            var i = delimiterRowIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    if (el.Kind == SyntaxKind.PipeToken)
                    {
                        pipes.Add(el.Start);
                    }

                    i++;
                }
                else
                {
                    i += 1 + el.Value;
                }
            }

            return PipeTableScanner.ReadColumns(_text, rowStart, rowEnd, pipes, hasLineEnd: true);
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

        private void WritePipeTableRow(int rowIndex, bool isHeader, int columnCount, List<(MarkdownTableAlignment Alignment, int DashCount)>? columns)
        {
            var openTag = isHeader ? "<th" : "<td";
            var closeTag = isHeader ? "</th>\n" : "</td>\n";
            var hasAlignments = columns is { Count: > 0 };
            var alignmentCount = hasAlignments ? columns!.Count : 0;

            _output.Append("<tr>\n");
            var rowEnd = rowIndex + 1 + _elements[rowIndex].Value;
            var i = rowIndex + 1;

            for (var col = 0; col < columnCount; col++)
            {
                _output.Append(openTag);
                if (hasAlignments)
                {
                    AppendAlignmentAttribute(columns![Math.Min(col, alignmentCount - 1)].Alignment);
                }

                _output.Append('>');

                var cellIdx = -1;
                while (i < rowEnd)
                {
                    var el = _elements[i];
                    if (el.IsToken)
                    {
                        i++;
                    }
                    else
                    {
                        var next = i + 1 + el.Value;
                        if (el.Kind == SyntaxKind.TableCell)
                        {
                            cellIdx = i;
                            i = next;
                            break;
                        }

                        i = next;
                    }
                }

                if (cellIdx >= 0)
                {
                    var cellDesc = _elements[cellIdx].Value;
                    if (cellDesc == 1 && _elements[cellIdx + 1].Kind == SyntaxKind.TextToken)
                    {
                        AppendEscaped(SpanOf(_elements[cellIdx + 1]));
                    }
                    else if (cellDesc > 0)
                    {
                        WritePipeTableCellComplex(cellIdx);
                    }
                }

                _output.Append(closeTag);
            }

            _output.Append("</tr>\n");
        }

        private void WritePipeTableCellComplex(int cellIndex)
        {
            var cellEnd = cellIndex + 1 + _elements[cellIndex].Value;
            var startPos = cellIndex + 1;
            var firstDirectChild = cellIndex + 1;
            var lastDirectChild = -1;

            var j = cellIndex + 1;
            while (j < cellEnd)
            {
                var el = _elements[j];
                lastDirectChild = j;
                if (el.IsToken)
                {
                    if (el.Kind == SyntaxKind.HardLineBreakToken)
                    {
                        startPos = j + 1;
                    }

                    j++;
                }
                else
                {
                    j += 1 + el.Value;
                }
            }

            var trimmedStart = -1;
            var trimmedEnd = -1;
            if (firstDirectChild < cellEnd && _elements[firstDirectChild].Kind == SyntaxKind.Link && _elements[firstDirectChild].Value > 1)
            {
                // Child 0 of Link is OpenBracketToken at firstDirectChild + 1, child 1 is at firstDirectChild + 2
                if (_elements[firstDirectChild + 2].Kind == SyntaxKind.TextToken)
                {
                    trimmedStart = firstDirectChild + 2;
                }
            }

            if (lastDirectChild >= 0 && _elements[lastDirectChild].Kind == SyntaxKind.Link)
            {
                var linkEnd = lastDirectChild + 1 + _elements[lastDirectChild].Value;
                var prev = -1;
                var k = lastDirectChild + 1;
                while (k < linkEnd)
                {
                    var el = _elements[k];
                    if (el.Kind == SyntaxKind.CloseBracketToken)
                    {
                        if (prev >= 0 && _elements[prev].Kind == SyntaxKind.TextToken)
                        {
                            trimmedEnd = prev;
                        }

                        break;
                    }

                    prev = k;
                    k += el.IsToken ? 1 : 1 + el.Value;
                }
            }

            _trimmedCellStart = trimmedStart;
            _trimmedCellEnd = trimmedEnd;
            WriteInlinesRange(startPos, cellEnd, keepTrailingLineBreak: false);
            _trimmedCellStart = -1;
            _trimmedCellEnd = -1;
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

        private void WriteInlines(int nodeIndex, bool keepTrailingLineBreak = false, SyntaxKind skippedKind = SyntaxKind.None, SyntaxKind otherSkippedKind = SyntaxKind.None, SyntaxKind lastSkippedKind = SyntaxKind.None)
        {
            var desc = _elements[nodeIndex].Value;
            if (desc == 0)
            {
                return;
            }

            if (desc == 1)
            {
                var singleIdx = nodeIndex + 1;
                var single = _elements[singleIdx];
                if (single.IsToken)
                {
                    if (skippedKind != SyntaxKind.None && (single.Kind == skippedKind || single.Kind == otherSkippedKind || single.Kind == lastSkippedKind))
                    {
                        return;
                    }

                    if (!keepTrailingLineBreak && (single.Kind == SyntaxKind.HardLineBreakToken || (_genericAttributes && single.Kind == SyntaxKind.LineEndingToken)))
                    {
                        return;
                    }

                    WriteToken(singleIdx);
                    return;
                }
            }

            WriteInlinesRange(nodeIndex + 1, nodeIndex + 1 + desc, keepTrailingLineBreak, skippedKind, otherSkippedKind, lastSkippedKind);
        }

        private void WriteInlinesRange(int startIndex, int endIndex, bool keepTrailingLineBreak = false, SyntaxKind skippedKind = SyntaxKind.None, SyntaxKind otherSkippedKind = SyntaxKind.None, SyntaxKind lastSkippedKind = SyntaxKind.None)
        {
            var pendingLineBreakIdx = -1;
            var i = startIndex;
            while (i < endIndex)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    if (skippedKind != SyntaxKind.None && (el.Kind == skippedKind || el.Kind == otherSkippedKind || el.Kind == lastSkippedKind))
                    {
                        i++;
                        continue;
                    }

                    if (pendingLineBreakIdx >= 0)
                    {
                        WriteToken(pendingLineBreakIdx);
                        pendingLineBreakIdx = -1;
                    }

                    if (!keepTrailingLineBreak && (el.Kind == SyntaxKind.HardLineBreakToken || (_genericAttributes && el.Kind == SyntaxKind.LineEndingToken)))
                    {
                        pendingLineBreakIdx = i;
                    }
                    else
                    {
                        WriteToken(i);
                    }

                    i++;
                }
                else
                {
                    if (pendingLineBreakIdx >= 0)
                    {
                        WriteToken(pendingLineBreakIdx);
                        pendingLineBreakIdx = -1;
                    }

                    WriteInline(i);
                    i += 1 + el.Value;
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void WriteToken(int tokenIndex)
        {
            var el = _elements[tokenIndex];
            switch (el.Kind)
            {
                case SyntaxKind.TextToken or SyntaxKind.OpenBracketToken or SyntaxKind.ExclamationOpenBracketToken or SyntaxKind.CloseBracketToken or SyntaxKind.LinkLabelToken or SyntaxKind.ExtendedAutolinkToken or SyntaxKind.ExtensionTextToken:
                    WriteTextToken(tokenIndex, el);
                    break;

                case SyntaxKind.EscapedCharacterToken:
                    WriteEscapedCharacterToken(tokenIndex, el);
                    break;

                case SyntaxKind.EntityToken:
                {
                    Span<char> buffer = stackalloc char[2];
                    AppendEscaped(HtmlEntities.Decode(SpanOf(el), buffer));
                    break;
                }

                case SyntaxKind.EmojiToken:
                {
                    var raw = _text.Substring(el.Start, el.End - el.Start);
                    AppendEscaped(_options.EmojiMapping.TryGetEmoji(raw, out var emoji) ? emoji : raw);
                    break;
                }

                case SyntaxKind.SmartyPantToken:
                {
                    var pant = (MarkdownSmartyPant)el.Value;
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
        private void WriteTextToken(int tokenIndex, BuildElement el)
        {
            var span = SpanOf(el);
            if (_inTableCell && span.Contains("\\|", StringComparison.Ordinal))
            {
                span = UnescapeTablePipes(span, Scratch);
            }

            if (tokenIndex == _trimmedCellStart)
            {
                span = span.TrimStart(MarkdownHtmlRenderer.PipeTableWhitespace);
            }

            if (tokenIndex == _trimmedCellEnd)
            {
                span = span.TrimEnd(MarkdownHtmlRenderer.PipeTableWhitespace);
            }

            AppendEscaped(span);
        }

        private void WriteEscapedCharacterToken(int tokenIndex, BuildElement el)
        {
            var span = SpanOf(el);
            if (_inTableCell && span.Contains("\\|", StringComparison.Ordinal))
            {
                span = UnescapeTablePipes(span, Scratch);
            }

            if (tokenIndex == _trimmedCellStart)
            {
                span = span.TrimStart(MarkdownHtmlRenderer.PipeTableWhitespace);
            }

            if (tokenIndex == _trimmedCellEnd)
            {
                span = span.TrimEnd(MarkdownHtmlRenderer.PipeTableWhitespace);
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

        private void WriteInline(int inlineIndex)
        {
            var inline = _elements[inlineIndex];
            switch (inline.Kind)
            {
                case SyntaxKind.Emphasis:
                    _output.Append("<em>");
                    WriteInlines(inlineIndex, skippedKind: SyntaxKind.EmphasisDelimiterToken);
                    _output.Append("</em>");
                    break;

                case SyntaxKind.StrongEmphasis:
                    _output.Append("<strong>");
                    WriteInlines(inlineIndex, skippedKind: SyntaxKind.EmphasisDelimiterToken);
                    _output.Append("</strong>");
                    break;

                case SyntaxKind.Strikethrough:
                    _output.Append("<del>");
                    WriteInlines(inlineIndex, skippedKind: SyntaxKind.StrikethroughDelimiterToken);
                    _output.Append("</del>");
                    break;

                case SyntaxKind.Subscript or SyntaxKind.Superscript or SyntaxKind.Inserted or SyntaxKind.Marked or SyntaxKind.CustomContainerInline or SyntaxKind.Citation:
                {
                    var (open, close) = inline.Kind switch
                    {
                        SyntaxKind.Subscript => ("<sub>", "</sub>"),
                        SyntaxKind.Superscript => ("<sup>", "</sup>"),
                        SyntaxKind.Inserted => ("<ins>", "</ins>"),
                        SyntaxKind.CustomContainerInline => ("<span>", "</span>"),
                        SyntaxKind.Citation => ("<cite>", "</cite>"),
                        _ => ("<mark>", "</mark>"),
                    };
                    _output.Append(open);
                    // First child is opening delimiter token at inlineIndex + 1, last element is closing delimiter token at end - 1
                    if (inline.Value > 2)
                    {
                        WriteInlinesRange(inlineIndex + 2, inlineIndex + inline.Value);
                    }

                    _output.Append(close);
                    break;
                }

                case SyntaxKind.CodeSpan:
                    WriteCodeSpan(inlineIndex);
                    break;

                case SyntaxKind.Link:
                    WriteLink(inlineIndex, isImage: false);
                    break;

                case SyntaxKind.Image:
                    WriteLink(inlineIndex, isImage: true);
                    break;

                case SyntaxKind.Autolink or SyntaxKind.ExtendedAutolink or SyntaxKind.MarkdigAutolink:
                    WriteAutolink(inlineIndex);
                    break;

                case SyntaxKind.JiraLink:
                    WriteJiraLink(inlineIndex);
                    break;

                case SyntaxKind.RawHtml:
                    WriteRawHtml(inlineIndex);
                    break;

                case SyntaxKind.MathInline:
                    _output.Append("<span class=\"math\">\\(");
                    var mathIdx = FindDirectToken(inlineIndex, SyntaxKind.MathTextToken);
                    if (mathIdx >= 0)
                    {
                        var span = SpanOf(_elements[mathIdx]);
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

        private void WriteCodeSpan(int codeIndex)
        {
            _output.Append("<code>");
            var desc = _elements[codeIndex].Value;
            if (desc == 3)
            {
                var mid = _elements[codeIndex + 2];
                var span = mid.Kind == SyntaxKind.LineEndingToken ? " ".AsSpan() : SpanOf(mid);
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
            else if (desc > 2)
            {
                var sb = Scratch;
                sb.Clear();
                var last = codeIndex + desc;
                for (var i = codeIndex + 2; i < last; i++)
                {
                    var tok = _elements[i];
                    if (tok.Kind == SyntaxKind.LineEndingToken)
                    {
                        sb.Append(' ');
                    }
                    else
                    {
                        AppendTokenSpan(tok, sb);
                    }
                }

                var span = sb.AsSpan();
                if (span.Length >= 2 && span[0] == ' ' && span[^1] == ' ' && span.ContainsAnyExcept(' '))
                {
                    span = span[1..^1];
                }

                AppendEscaped(span);
            }

            _output.Append("</code>");
        }

        private void WriteRawHtml(int htmlIndex)
        {
            var desc = _elements[htmlIndex].Value;
            if (desc == 0)
            {
                return;
            }

            if (desc == 1)
            {
                var tok = _elements[htmlIndex + 1];
                var span = tok.Kind == SyntaxKind.LineEndingToken ? "\n".AsSpan() : SpanOf(tok);
                if (_inTableCell && span.Contains("\\|", StringComparison.Ordinal))
                {
                    span = UnescapeTablePipes(span, Scratch);
                }

                AppendHtml(span);
                return;
            }

            var sb = Scratch;
            sb.Clear();
            var end = htmlIndex + 1 + desc;
            for (var i = htmlIndex + 1; i < end; i++)
            {
                var tok = _elements[i];
                if (tok.Kind == SyntaxKind.LineEndingToken)
                {
                    sb.Append('\n');
                }
                else
                {
                    AppendTokenSpan(tok, sb);
                }
            }

            AppendHtml(sb.AsSpan());
        }

        private void WriteAutolink(int autolinkIndex)
        {
            var el = _elements[autolinkIndex];
            if (el.Value == 0)
            {
                return;
            }

            var firstTokIdx = autolinkIndex + 1;
            var firstTok = _elements[firstTokIdx];

            if (el.Kind == SyntaxKind.Autolink)
            {
                var raw = SpanOf(firstTok);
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

            if (el.Kind == SyntaxKind.MarkdigAutolink)
            {
                var url = SpanOf(firstTok);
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
            AppendPlainTextRange(autolinkIndex + 1, autolinkIndex + 1 + el.Value, textSb);
            var extText = textSb.ToString();
            var extIsEmail = firstTok.Kind != SyntaxKind.ExtendedAutolinkToken && !extText.StartsWith("xmpp:", StringComparison.Ordinal);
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

        private void WriteJiraLink(int jiraIndex)
        {
            if (_elements[jiraIndex].Value == 0)
            {
                return;
            }

            var tok = _elements[jiraIndex + 1];
            var refText = _text.Substring(tok.Start, tok.End - tok.Start);
            var destination = _options.JiraLinks.GetDestination(refText);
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
            AppendEscaped(refText);
            _output.Append("</a>");
        }

        private void WriteLink(int linkIndex, bool isImage)
        {
            var linkEnd = linkIndex + 1 + _elements[linkIndex].Value;
            // Find direct child CloseBracketToken
            var closeIdx = -1;
            var i = linkIndex + 1;
            while (i < linkEnd)
            {
                var el = _elements[i];
                if (el.Kind == SyntaxKind.CloseBracketToken)
                {
                    closeIdx = i;
                    break;
                }

                i += el.IsToken ? 1 : 1 + el.Value;
            }

            if (closeIdx < 0)
            {
                return;
            }

            var isInline = closeIdx + 1 < linkEnd && _elements[closeIdx + 1].Kind == SyntaxKind.OpenParenthesisToken;
            string? destinationStr = null;
            ReadOnlySpan<char> destinationSpan = default;
            var hasDestinationSpan = false;
            string? title = null;

            if (isInline)
            {
                var destIdx = -1;
                var firstTitleIdx = -1;
                PooledStringBuilder? multiTitle = null;
                var prevWasTitle = false;
                try
                {
                    for (var j = closeIdx + 2; j < linkEnd; j++)
                    {
                        var tok = _elements[j];
                        if (tok.Kind == SyntaxKind.LinkDestinationToken && destIdx < 0)
                        {
                            destIdx = j;
                            prevWasTitle = false;
                        }
                        else if (tok.Kind == SyntaxKind.LinkTitleToken)
                        {
                            if (firstTitleIdx < 0)
                            {
                                firstTitleIdx = j;
                            }
                            else
                            {
                                if (multiTitle is null)
                                {
                                    var ft = _elements[firstTitleIdx];
                                    multiTitle = new PooledStringBuilder((ft.End - ft.Start) + (tok.End - tok.Start) + 8);
                                    AppendTokenSpan(ft, multiTitle);
                                }

                                AppendTokenSpan(tok, multiTitle);
                            }

                            prevWasTitle = true;
                        }
                        else if (tok.Kind == SyntaxKind.LineEndingToken && prevWasTitle)
                        {
                            if (multiTitle is null)
                            {
                                var ft = _elements[firstTitleIdx];
                                multiTitle = new PooledStringBuilder((ft.End - ft.Start) + 16);
                                AppendTokenSpan(ft, multiTitle);
                            }

                            multiTitle.Append('\n');
                            prevWasTitle = false;
                        }
                        else
                        {
                            prevWasTitle = false;
                        }
                    }

                    if (destIdx >= 0)
                    {
                        var rawDest = SpanOf(_elements[destIdx]);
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
                    else if (firstTitleIdx >= 0)
                    {
                        var rawTitle = SpanOf(_elements[firstTitleIdx]);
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
                var label = ReadReferenceLabel(linkIndex, closeIdx, linkEnd);
                var normalizedLabel = Scanners.NormalizeLabel(label);
                var defIdx = GetLinkReferenceDefinition(normalizedLabel);
                if (defIdx >= 0)
                {
                    var (dest, defTitle) = GetDefinitionDestinationAndTitle(defIdx);
                    if (!TryAddReference(dest.Length + (defTitle?.Length ?? 0)))
                    {
                        WriteLinkAsText(linkIndex, linkEnd);
                        return;
                    }

                    destinationStr = dest;
                    title = defTitle;
                }
                else if (_autoLink && GetHeadingByLabel(normalizedLabel) is >= 0 and var targetHeadingIdx)
                {
                    var headingId = GetHeadingId(targetHeadingIdx);
                    if (!TryAddReference(headingId.Length))
                    {
                        WriteLinkAsText(linkIndex, linkEnd);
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
                WriteAltTextRange(linkIndex + 2, closeIdx);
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
            // Text is between OpenBracketToken (linkIndex + 1) and CloseBracketToken (closeIdx)
            WriteInlinesRange(linkIndex + 2, closeIdx);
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

        private (string Destination, string? Title) GetDefinitionDestinationAndTitle(int defIndex)
        {
            _definitionValues ??= new Dictionary<int, (string Destination, string? Title)>();
            if (!_definitionValues.TryGetValue(defIndex, out var cached))
            {
                ReadDefinitionDestinationAndTitle(defIndex, out var destination, out var title);
                cached = (destination, title);
                _definitionValues.Add(defIndex, cached);
            }

            return cached;
        }

        private void WriteLinkAsText(int linkIndex, int linkEnd)
        {
            var i = linkIndex + 1;
            while (i < linkEnd)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    WriteToken(i);
                    i++;
                }
                else
                {
                    WriteInline(i);
                    i += 1 + el.Value;
                }
            }
        }

        private string ReadReferenceLabel(int linkIndex, int closeIdx, int linkEnd)
        {
            if (closeIdx + 1 < linkEnd)
            {
                for (var j = closeIdx + 1; j < linkEnd; j++)
                {
                    if (_elements[j].Kind == SyntaxKind.LinkLabelToken)
                    {
                        return GetTokensText(closeIdx + 1, linkEnd, SyntaxKind.LinkLabelToken);
                    }
                }
            }

            // Collapsed or shortcut reference link: all descendant tokens between linkIndex + 2 and closeIdx
            var sb = Scratch;
            sb.Clear();
            for (var j = linkIndex + 2; j < closeIdx; j++)
            {
                var el = _elements[j];
                if (el.IsToken)
                {
                    AppendTokenSpan(el, sb);
                }
            }

            return sb.ToString();
        }

        private readonly void AppendTokenSpan(BuildElement tok, PooledStringBuilder sb)
        {
            var span = SpanOf(tok);
            if (_inTableCell && span.Contains("\\|", StringComparison.Ordinal))
            {
                AppendWithoutTablePipes(span, sb);
            }
            else
            {
                sb.Append(span);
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

        private readonly string GetTokensText(int start, int end, SyntaxKind kind)
        {
            var firstIdx = -1;
            PooledStringBuilder? sb = null;
            var prevIsKind = false;
            try
            {
                for (var i = start; i < end; i++)
                {
                    var el = _elements[i];
                    if (!el.IsToken)
                    {
                        continue;
                    }

                    if (el.Kind == kind)
                    {
                        if (firstIdx < 0)
                        {
                            firstIdx = i;
                        }
                        else
                        {
                            if (sb is null)
                            {
                                var first = _elements[firstIdx];
                                sb = new PooledStringBuilder((first.End - first.Start) + (el.End - el.Start) + 8);
                                AppendTokenSpan(first, sb);
                            }

                            AppendTokenSpan(el, sb);
                        }

                        prevIsKind = true;
                    }
                    else
                    {
                        if (el.Kind == SyntaxKind.LineEndingToken && prevIsKind)
                        {
                            if (sb is null && firstIdx >= 0)
                            {
                                var first = _elements[firstIdx];
                                sb = new PooledStringBuilder((first.End - first.Start) + 16);
                                AppendTokenSpan(first, sb);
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

            if (firstIdx < 0)
            {
                return "";
            }

            var span = SpanOf(_elements[firstIdx]);
            return _inTableCell && span.Contains("\\|", StringComparison.Ordinal)
                ? span.ToString().Replace("\\|", "|", StringComparison.Ordinal)
                : span.ToString();
        }

        private int GetLinkReferenceDefinition(string normalizedLabel)
        {
            if (_definitions is null)
            {
                var defs = new Dictionary<string, int>(StringComparer.Ordinal);
                CollectLinkReferenceDefinitions(0, defs);
                _definitions = defs;
            }

            return _definitions.TryGetValue(normalizedLabel, out var idx) ? idx : -1;
        }

        private readonly void CollectLinkReferenceDefinitions(int containerIndex, Dictionary<string, int> defs)
        {
            var end = containerIndex + 1 + _elements[containerIndex].Value;
            var i = containerIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                    continue;
                }

                var next = i + 1 + el.Value;
                if (el.Kind == SyntaxKind.LinkReferenceDefinition)
                {
                    var rawLabel = GetTokensText(i + 1, next, SyntaxKind.LinkLabelToken);
                    defs.TryAdd(Scanners.NormalizeLabel(rawLabel), i);
                }
                else if (IsBlockContainer(el.Kind))
                {
                    CollectLinkReferenceDefinitions(i, defs);
                }

                i = next;
            }
        }

        private readonly void ReadDefinitionDestinationAndTitle(int defIndex, out string destination, out string? title)
        {
            var end = defIndex + 1 + _elements[defIndex].Value;
            var destIdx = FindDirectToken(defIndex, SyntaxKind.LinkDestinationToken);
            if (destIdx >= 0)
            {
                var raw = SpanOf(_elements[destIdx]);
                if (raw.Length >= 2 && raw[0] == '<' && raw[^1] == '>')
                {
                    raw = raw[1..^1];
                }

                destination = raw.ContainsAny('\\', '&') ? MarkdownText.Unescape(raw.ToString()) : raw.ToString();
            }
            else
            {
                destination = "";
            }

            var rawTitle = GetTokensText(defIndex + 1, end, SyntaxKind.LinkTitleToken);
            title = rawTitle.Length < 2 ? null : MarkdownText.Unescape(rawTitle[1..^1]);
        }

        private string GetHeadingId(int headingIndex)
        {
            if (_headingIds is not null && _headingIds.TryGetValue(headingIndex, out var precomputed))
            {
                return precomputed;
            }

            _usedHeadingIds ??= new HashSet<string>(32, StringComparer.Ordinal);
            return CreateHeadingId(headingIndex, _usedHeadingIds, ref _lastHeadingSuffixes);
        }

        private string CreateHeadingId(int headingIndex, HashSet<string> used, ref Dictionary<string, int>? lastSuffixes)
        {
            var sb = Scratch;
            sb.Clear();
            AppendHeadingIdentifierRange(headingIndex + 1, headingIndex + 1 + _elements[headingIndex].Value, sb, isHeadingRoot: true);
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

        private int GetHeadingByLabel(string normalizedLabel)
        {
            if (_headingsByLabel is null)
            {
                var headings = new Dictionary<string, int>(32, StringComparer.Ordinal);
                var ids = new Dictionary<int, string>(32);
                var used = new HashSet<string>(32, StringComparer.Ordinal);
                Dictionary<string, int>? lastSuffixes = null;
                CollectHeadings(0, headings, ids, used, ref lastSuffixes);
                _headingsByLabel = headings;
                _headingIds = ids;
            }

            return _headingsByLabel.TryGetValue(normalizedLabel, out var idx) ? idx : -1;
        }

        private void CollectHeadings(int containerIndex, Dictionary<string, int> headings, Dictionary<int, string> ids, HashSet<string> used, ref Dictionary<string, int>? lastSuffixes)
        {
            var end = containerIndex + 1 + _elements[containerIndex].Value;
            var i = containerIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                    continue;
                }

                var next = i + 1 + el.Value;
                if (el.Kind is SyntaxKind.AtxHeading or SyntaxKind.SetextHeading)
                {
                    ids[i] = CreateHeadingId(i, used, ref lastSuffixes);
                    var firstLineLabel = GetHeadingFirstLineLabel(i);
                    if (Scanners.NormalizeLabel(firstLineLabel) is { Length: > 0 } normalized)
                    {
                        headings[normalized] = i;
                    }
                }
                else if (IsBlockContainer(el.Kind))
                {
                    CollectHeadings(i, headings, ids, used, ref lastSuffixes);
                }

                i = next;
            }
        }

        private readonly string GetHeadingFirstLineLabel(int headingIndex)
        {
            var end = headingIndex + 1 + _elements[headingIndex].Value;
            var firstStart = -1;
            var lastEnd = -1;
            var i = headingIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    if (el.Kind is not (SyntaxKind.AtxHeadingMarkerToken or SyntaxKind.AtxHeadingClosingSequenceToken or SyntaxKind.SetextHeadingUnderlineToken or SyntaxKind.AttributesTrailingTextToken))
                    {
                        if (firstStart < 0)
                        {
                            firstStart = el.Start;
                        }

                        lastEnd = el.End;
                    }

                    i++;
                }
                else
                {
                    var ft = GetFirstTokenIndex(i);
                    var lt = GetLastTokenIndex(i);
                    if (ft >= 0 && firstStart < 0)
                    {
                        firstStart = _elements[ft].Start;
                    }

                    if (lt >= 0)
                    {
                        lastEnd = _elements[lt].End;
                    }

                    i += 1 + el.Value;
                }
            }

            if (firstStart < 0 || lastEnd <= firstStart)
            {
                return "";
            }

            var span = _text.AsSpan(firstStart, lastEnd - firstStart);
            var lineEnd = span.IndexOfAny('\r', '\n');
            var endPos = lineEnd < 0 ? lastEnd : firstStart + lineEnd;
            return _genericAttributes ? HeadingIdentifier.GetLabelWithoutAttributes(_text, firstStart, endPos) : _text[firstStart..endPos];
        }

        private readonly void AppendHeadingIdentifierRange(int start, int end, PooledStringBuilder sb, bool isHeadingRoot)
        {
            var i = start;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    if (isHeadingRoot)
                    {
                        if (el.Kind is not (SyntaxKind.AtxHeadingMarkerToken or SyntaxKind.AtxHeadingClosingSequenceToken or SyntaxKind.SetextHeadingUnderlineToken or SyntaxKind.SmartyPantToken))
                        {
                            AppendPlainTextToken(el, sb);
                        }
                    }
                    else if (el.Kind is not (SyntaxKind.EmphasisDelimiterToken or SyntaxKind.StrikethroughDelimiterToken or SyntaxKind.SmartyPantToken))
                    {
                        AppendPlainTextToken(el, sb);
                    }

                    i++;
                }
                else
                {
                    var next = i + 1 + el.Value;
                    switch (el.Kind)
                    {
                        case SyntaxKind.Emphasis or SyntaxKind.StrongEmphasis or SyntaxKind.Strikethrough:
                            AppendHeadingIdentifierRange(i + 1, next, sb, isHeadingRoot: false);
                            break;

                        case SyntaxKind.Subscript or SyntaxKind.Superscript or SyntaxKind.Inserted or SyntaxKind.Marked or SyntaxKind.CustomContainerInline or SyntaxKind.Citation:
                            if (el.Value > 2)
                            {
                                AppendHeadingIdentifierRange(i + 2, next - 1, sb, isHeadingRoot: false);
                            }

                            break;

                        case SyntaxKind.Link or SyntaxKind.Image:
                        {
                            var closeIdx = FindCloseBracket(i, next);
                            if (closeIdx > i + 2)
                            {
                                AppendHeadingIdentifierRange(i + 2, closeIdx, sb, isHeadingRoot: false);
                            }

                            break;
                        }

                        case SyntaxKind.CodeSpan:
                            AppendCodeSpanPlainText(i, sb);
                            break;

                        case SyntaxKind.Autolink or SyntaxKind.ExtendedAutolink or SyntaxKind.MarkdigAutolink:
                            AppendAutolinkPlainText(i, sb);
                            break;
                    }

                    i = next;
                }
            }
        }

        private void WriteAltTextRange(int start, int end)
        {
            var i = start;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    if (el.Kind == SyntaxKind.SmartyPantToken)
                    {
                        var pant = (MarkdownSmartyPant)el.Value;
                        var smartyPant = _rendererOptions.SmartyPants.GetValueOrDefault(pant) ?? MarkdownHtmlRendererOptions.DefaultSmartyPants[pant];
                        if (smartyPant.AsSpan().ContainsAny('<', '>', '"'))
                        {
                            AppendEscaped(MarkdownHtmlRenderer.Writer.GetSmartyPantText(smartyPant));
                        }
                        else
                        {
                            _output.Append(smartyPant);
                        }
                    }
                    else
                    {
                        var sb = Scratch;
                        sb.Clear();
                        AppendPlainTextToken(el, sb);
                        AppendEscaped(sb.AsSpan());
                    }

                    i++;
                }
                else
                {
                    var next = i + 1 + el.Value;
                    switch (el.Kind)
                    {
                        case SyntaxKind.RawHtml:
                        {
                            var sb = Scratch;
                            sb.Clear();
                            for (var k = i + 1; k < next; k++)
                            {
                                var tok = _elements[k];
                                if (tok.Kind == SyntaxKind.LineEndingToken)
                                {
                                    sb.Append('\n');
                                }
                                else
                                {
                                    AppendTokenSpan(tok, sb);
                                }
                            }

                            AppendEscaped(sb.AsSpan());
                            break;
                        }

                        case SyntaxKind.Emphasis or SyntaxKind.StrongEmphasis or SyntaxKind.Strikethrough:
                        {
                            var k = i + 1;
                            while (k < next)
                            {
                                var sub = _elements[k];
                                if (sub.Kind is SyntaxKind.EmphasisDelimiterToken or SyntaxKind.StrikethroughDelimiterToken)
                                {
                                    k++;
                                }
                                else
                                {
                                    var subNext = sub.IsToken ? k + 1 : k + 1 + sub.Value;
                                    WriteAltTextRange(k, subNext);
                                    k = subNext;
                                }
                            }

                            break;
                        }

                        case SyntaxKind.Subscript or SyntaxKind.Superscript or SyntaxKind.Inserted or SyntaxKind.Marked or SyntaxKind.CustomContainerInline or SyntaxKind.Citation:
                            if (el.Value > 2)
                            {
                                WriteAltTextRange(i + 2, next - 1);
                            }

                            break;

                        case SyntaxKind.Link or SyntaxKind.Image:
                        {
                            var closeIdx = FindCloseBracket(i, next);
                            if (closeIdx > i + 2)
                            {
                                WriteAltTextRange(i + 2, closeIdx);
                            }

                            break;
                        }

                        default:
                        {
                            var sb = Scratch;
                            sb.Clear();
                            AppendPlainTextNode(i, sb);
                            AppendEscaped(sb.AsSpan());
                            break;
                        }
                    }

                    i = next;
                }
            }
        }

        private readonly void AppendPlainTextRange(int start, int end, PooledStringBuilder sb)
        {
            var i = start;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    AppendPlainTextToken(el, sb);
                    i++;
                }
                else
                {
                    AppendPlainTextNode(i, sb);
                    i += 1 + el.Value;
                }
            }
        }

        private readonly void AppendPlainTextNode(int nodeIndex, PooledStringBuilder sb)
        {
            var el = _elements[nodeIndex];
            var end = nodeIndex + 1 + el.Value;
            switch (el.Kind)
            {
                case SyntaxKind.CodeSpan:
                    AppendCodeSpanPlainText(nodeIndex, sb);
                    break;
                case SyntaxKind.Autolink or SyntaxKind.ExtendedAutolink or SyntaxKind.MarkdigAutolink:
                    AppendAutolinkPlainText(nodeIndex, sb);
                    break;
                case SyntaxKind.JiraLink:
                    if (el.Value > 0)
                    {
                        sb.Append(SpanOf(_elements[nodeIndex + 1]));
                    }

                    break;
                case SyntaxKind.MathInline:
                {
                    var mathIdx = FindDirectToken(nodeIndex, SyntaxKind.MathTextToken);
                    if (mathIdx >= 0)
                    {
                        var span = SpanOf(_elements[mathIdx]);
                        if (_inTableCell && span.Contains("\\|", StringComparison.Ordinal))
                        {
                            sb.Append(span.ToString().Replace("\\|", "|", StringComparison.Ordinal));
                        }
                        else
                        {
                            sb.Append(span);
                        }
                    }

                    break;
                }
                case SyntaxKind.Emphasis or SyntaxKind.StrongEmphasis or SyntaxKind.Strikethrough:
                {
                    var k = nodeIndex + 1;
                    while (k < end)
                    {
                        var sub = _elements[k];
                        if (sub.IsToken)
                        {
                            if (sub.Kind is not (SyntaxKind.EmphasisDelimiterToken or SyntaxKind.StrikethroughDelimiterToken))
                            {
                                AppendPlainTextToken(sub, sb);
                            }

                            k++;
                        }
                        else
                        {
                            AppendPlainTextNode(k, sb);
                            k += 1 + sub.Value;
                        }
                    }

                    break;
                }
                case SyntaxKind.Subscript or SyntaxKind.Superscript or SyntaxKind.Inserted or SyntaxKind.Marked or SyntaxKind.CustomContainerInline or SyntaxKind.Citation:
                    if (el.Value > 2)
                    {
                        AppendPlainTextRange(nodeIndex + 2, end - 1, sb);
                    }

                    break;
                case SyntaxKind.Link or SyntaxKind.Image:
                {
                    var closeIdx = FindCloseBracket(nodeIndex, end);
                    if (closeIdx > nodeIndex + 2)
                    {
                        AppendPlainTextRange(nodeIndex + 2, closeIdx, sb);
                    }

                    break;
                }
            }
        }

        private readonly void AppendPlainTextToken(BuildElement el, PooledStringBuilder sb)
        {
            switch (el.Kind)
            {
                case SyntaxKind.TextToken or SyntaxKind.OpenBracketToken or SyntaxKind.ExclamationOpenBracketToken or SyntaxKind.CloseBracketToken or SyntaxKind.ExtendedAutolinkToken or SyntaxKind.ExtensionTextToken:
                    AppendTokenSpan(el, sb);
                    break;
                case SyntaxKind.EscapedCharacterToken:
                {
                    var span = SpanOf(el);
                    if (_inTableCell && span.Contains("\\|", StringComparison.Ordinal))
                    {
                        var replaced = span.ToString().Replace("\\|", "|", StringComparison.Ordinal);
                        sb.Append(replaced.AsSpan(1));
                    }
                    else
                    {
                        sb.Append(span[1..]);
                    }

                    break;
                }
                case SyntaxKind.EntityToken:
                {
                    Span<char> buf = stackalloc char[2];
                    sb.Append(HtmlEntities.Decode(SpanOf(el), buf));
                    break;
                }
                case SyntaxKind.EmojiToken:
                {
                    var raw = _text.Substring(el.Start, el.End - el.Start);
                    sb.Append(_options.EmojiMapping.TryGetEmoji(raw, out var emoji) ? emoji : raw);
                    break;
                }
                case SyntaxKind.SmartyPantToken:
                    sb.Append((MarkdownSmartyPant)el.Value switch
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
                    sb.Append('\n');
                    break;
            }
        }

        private readonly void AppendCodeSpanPlainText(int codeIndex, PooledStringBuilder sb)
        {
            var desc = _elements[codeIndex].Value;
            if (desc <= 2)
            {
                return;
            }

            var startLen = sb.Length;
            var last = codeIndex + desc;
            for (var i = codeIndex + 2; i < last; i++)
            {
                var tok = _elements[i];
                if (tok.Kind == SyntaxKind.LineEndingToken)
                {
                    sb.Append(' ');
                }
                else
                {
                    AppendTokenSpan(tok, sb);
                }
            }

            var span = sb.AsSpan()[startLen..];
            if (span.Length >= 2 && span[0] == ' ' && span[^1] == ' ' && span.ContainsAnyExcept(' '))
            {
                var trimmed = span[1..^1].ToString();
                var existing = startLen == 0 ? "" : sb.AsSpan()[..startLen].ToString();
                sb.Clear();
                sb.Append(existing);
                sb.Append(trimmed);
            }
        }

        private readonly void AppendAutolinkPlainText(int autolinkIndex, PooledStringBuilder sb)
        {
            var el = _elements[autolinkIndex];
            if (el.Value == 0)
            {
                return;
            }

            var first = _elements[autolinkIndex + 1];
            if (el.Kind == SyntaxKind.Autolink)
            {
                var span = SpanOf(first);
                if (_inTableCell && span.Contains("\\|", StringComparison.Ordinal))
                {
                    var text = span.ToString().Replace("\\|", "|", StringComparison.Ordinal);
                    sb.Append(text.AsSpan(1, text.Length - 2));
                }
                else
                {
                    sb.Append(span[1..^1]);
                }
            }
            else if (el.Kind == SyntaxKind.MarkdigAutolink)
            {
                var span = SpanOf(first);
                if (_inTableCell && span.Contains("\\|", StringComparison.Ordinal))
                {
                    span = span.ToString().Replace("\\|", "|", StringComparison.Ordinal).AsSpan();
                }

                sb.Append(span.StartsWith("mailto:", StringComparison.Ordinal) ? span[7..] : span.StartsWith("tel:", StringComparison.Ordinal) ? span[4..] : span);
            }
            else
            {
                AppendPlainTextRange(autolinkIndex + 1, autolinkIndex + 1 + el.Value, sb);
            }
        }

        private readonly int FindCloseBracket(int linkIndex, int linkEnd)
        {
            var i = linkIndex + 1;
            while (i < linkEnd)
            {
                var el = _elements[i];
                if (el.Kind == SyntaxKind.CloseBracketToken)
                {
                    return i;
                }

                i += el.IsToken ? 1 : 1 + el.Value;
            }

            return -1;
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

        // --- TreeBuffer utility helpers ---

        private static bool IsBlockContainer(SyntaxKind kind) => kind is SyntaxKind.Document or SyntaxKind.BlockQuote or SyntaxKind.Alert or SyntaxKind.List or SyntaxKind.ListItem or SyntaxKind.FootnoteDefinition or SyntaxKind.CustomContainer or SyntaxKind.DefinitionList or SyntaxKind.DefinitionItem or SyntaxKind.Figure or SyntaxKind.Footer or SyntaxKind.ExtensionBlock;

        private readonly int FindDirectToken(int nodeIndex, SyntaxKind kind)
        {
            var end = nodeIndex + 1 + _elements[nodeIndex].Value;
            var i = nodeIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    if (el.Kind == kind)
                    {
                        return i;
                    }

                    i++;
                }
                else
                {
                    i += 1 + el.Value;
                }
            }

            return -1;
        }

        private readonly int FindLeadingToken(int nodeIndex, SyntaxKind kind, SyntaxKind stopAt)
        {
            var end = nodeIndex + 1 + _elements[nodeIndex].Value;
            var i = nodeIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    if (el.Kind == kind)
                    {
                        return i;
                    }

                    if (el.Kind == stopAt)
                    {
                        break;
                    }

                    i++;
                }
                else
                {
                    i += 1 + el.Value;
                }
            }

            return -1;
        }

        private readonly int GetFirstTokenIndex(int nodeIndex)
        {
            var end = nodeIndex + 1 + _elements[nodeIndex].Value;
            for (var i = nodeIndex + 1; i < end; i++)
            {
                if (_elements[i].IsToken)
                {
                    return i;
                }
            }

            return -1;
        }

        private readonly int GetLastTokenIndex(int nodeIndex)
        {
            var end = nodeIndex + 1 + _elements[nodeIndex].Value;
            for (var i = end - 1; i > nodeIndex; i--)
            {
                if (_elements[i].IsToken)
                {
                    return i;
                }
            }

            return -1;
        }

        // --- Tight list detection directly on source text gaps ---

        private readonly bool IsListTight(int listIndex, int quoteDepth)
        {
            var listEnd = listIndex + 1 + _elements[listIndex].Value;
            var prevItem = -1;
            var lastItem = -1;

            var i = listIndex + 1;
            while (i < listEnd)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                    continue;
                }

                if (el.Kind == SyntaxKind.ListItem)
                {
                    if (prevItem >= 0 && IsBlankLineBetweenNodes(prevItem, i, quoteDepth))
                    {
                        return false;
                    }

                    prevItem = i;
                    lastItem = i;
                }

                i += 1 + el.Value;
            }

            i = listIndex + 1;
            while (i < listEnd)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                    continue;
                }

                if (el.Kind == SyntaxKind.ListItem)
                {
                    var lastIsExempt = i == lastItem;
                    if (HasBlankLineBetweenChildBlocks(i, quoteDepth)
                        || HasBlankLineInCustomContainers(i, quoteDepth, lastIsExempt)
                        || HasBlankLineInDefinitionLists(i, quoteDepth, lastIsExempt)
                        || HasHeaderOnlyTable(i, lastIsExempt))
                    {
                        return false;
                    }
                }

                i += 1 + el.Value;
            }

            return true;
        }

        private readonly int FindLastBlockIndex(int parentIndex)
        {
            var end = parentIndex + 1 + _elements[parentIndex].Value;
            var lastBlock = -1;
            var k = parentIndex + 1;
            while (k < end)
            {
                var el = _elements[k];
                if (el.IsToken)
                {
                    k++;
                }
                else
                {
                    lastBlock = k;
                    k += 1 + el.Value;
                }
            }

            return lastBlock;
        }

        private readonly int GetLastBlockOfLastListItem(int listIndex)
        {
            var end = listIndex + 1 + _elements[listIndex].Value;
            var lastItem = -1;
            var i = listIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                }
                else
                {
                    if (el.Kind == SyntaxKind.ListItem)
                    {
                        lastItem = i;
                    }

                    i += 1 + el.Value;
                }
            }

            return lastItem < 0 ? -1 : FindLastBlockIndex(lastItem);
        }

        private readonly bool HasHeaderOnlyTable(int itemIndex, bool lastIsExempt)
        {
            var end = itemIndex + 1 + _elements[itemIndex].Value;
            var lastBlock = lastIsExempt ? FindLastBlockIndex(itemIndex) : -1;
            var i = itemIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                    continue;
                }

                if ((!lastIsExempt || i != lastBlock) && EndsWithHeaderOnlyTable(i))
                {
                    return true;
                }

                i += 1 + el.Value;
            }

            return false;
        }

        private readonly bool EndsWithHeaderOnlyTable(int blockIndex)
        {
            while (_elements[blockIndex].Kind == SyntaxKind.List)
            {
                var lastBlock = GetLastBlockOfLastListItem(blockIndex);
                if (lastBlock < 0)
                {
                    return false;
                }

                blockIndex = lastBlock;
            }

            if (_elements[blockIndex].Kind != SyntaxKind.Table)
            {
                return false;
            }

            var end = blockIndex + 1 + _elements[blockIndex].Value;
            var rowIndex = 0;
            var i = blockIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                    continue;
                }

                if (el.Kind is SyntaxKind.TableHeaderRow or SyntaxKind.TableDelimiterRow or SyntaxKind.TableRow)
                {
                    if ((rowIndex == 0 && el.Kind != SyntaxKind.TableHeaderRow) || (rowIndex == 1 && el.Kind != SyntaxKind.TableDelimiterRow) || rowIndex >= 2)
                    {
                        return false;
                    }

                    rowIndex++;
                }

                i += 1 + el.Value;
            }

            return rowIndex == 2;
        }

        private readonly bool HasBlankLineInDefinitionLists(int parentIndex, int quoteDepth, bool lastIsExempt)
        {
            var end = parentIndex + 1 + _elements[parentIndex].Value;
            var lastBlock = lastIsExempt ? FindLastBlockIndex(parentIndex) : -1;
            var i = parentIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                    continue;
                }

                if (!lastIsExempt || i != lastBlock)
                {
                    var block = i;
                    while (_elements[block].Kind == SyntaxKind.List && GetLastBlockOfLastListItem(block) is >= 0 and var nestedLast)
                    {
                        block = nestedLast;
                    }

                    if (_elements[block].Kind == SyntaxKind.DefinitionList && HasBlankLineInDefinitionList(block, quoteDepth))
                    {
                        return true;
                    }
                }

                i += 1 + el.Value;
            }

            return false;
        }

        private readonly bool HasBlankLineInDefinitionList(int listIndex, int quoteDepth)
        {
            var end = listIndex + 1 + _elements[listIndex].Value;
            var prevItem = -1;
            var i = listIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                    continue;
                }

                if (el.Kind == SyntaxKind.DefinitionItem)
                {
                    if (prevItem >= 0 && !HasDefinitionTerm(i) && IsBlankLineBetweenNodes(prevItem, i, quoteDepth))
                    {
                        return true;
                    }

                    if (HasBlankLineBetweenAllChildren(i, quoteDepth))
                    {
                        return true;
                    }

                    prevItem = i;
                }

                i += 1 + el.Value;
            }

            return false;
        }

        private readonly bool HasDefinitionTerm(int itemIndex)
        {
            var end = itemIndex + 1 + _elements[itemIndex].Value;
            var i = itemIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                }
                else
                {
                    if (el.Kind == SyntaxKind.DefinitionTerm)
                    {
                        return true;
                    }

                    i += 1 + el.Value;
                }
            }

            return false;
        }

        private readonly bool HasBlankLineBetweenAllChildren(int nodeIndex, int quoteDepth)
        {
            var end = nodeIndex + 1 + _elements[nodeIndex].Value;
            var previous = -1;
            var i = nodeIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                int first;
                int last;
                if (el.IsToken)
                {
                    first = i;
                    last = i;
                    i++;
                }
                else
                {
                    first = GetFirstTokenIndex(i);
                    last = GetLastTokenIndex(i);
                    i += 1 + el.Value;
                }

                if (previous >= 0 && first >= 0 && IsBlankLineBetweenTokens(previous, first, quoteDepth))
                {
                    return true;
                }

                if (last >= 0)
                {
                    previous = last;
                }
            }

            return false;
        }

        private readonly bool HasBlankLineBetweenChildBlocks(int containerIndex, int quoteDepth)
        {
            var end = containerIndex + 1 + _elements[containerIndex].Value;
            var prev = -1;
            var i = containerIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                    continue;
                }

                if (prev >= 0 && IsBlankLineBetweenNodes(prev, i, quoteDepth))
                {
                    return true;
                }

                prev = i;
                i += 1 + el.Value;
            }

            return false;
        }

        private readonly bool HasBlankLineInCustomContainers(int parentIndex, int quoteDepth, bool lastIsExempt)
        {
            var end = parentIndex + 1 + _elements[parentIndex].Value;
            var lastBlock = lastIsExempt ? FindLastBlockIndex(parentIndex) : -1;

            var i = parentIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (el.IsToken)
                {
                    i++;
                    continue;
                }

                if (el.Kind == SyntaxKind.CustomContainer && (!lastIsExempt || i != lastBlock) && CustomContainerHasBlankLine(i, quoteDepth))
                {
                    return true;
                }

                i += 1 + el.Value;
            }

            return false;
        }

        private readonly bool CustomContainerHasBlankLine(int containerIndex, int quoteDepth)
        {
            var end = containerIndex + 1 + _elements[containerIndex].Value;
            var openingLineEnd = -1;
            var firstBlock = -1;
            var lastBlock = -1;
            var closing = -1;
            var seenOpeningFence = false;

            var i = containerIndex + 1;
            while (i < end)
            {
                var el = _elements[i];
                if (!el.IsToken)
                {
                    if (firstBlock < 0)
                    {
                        firstBlock = i;
                    }

                    lastBlock = i;
                    i += 1 + el.Value;
                }
                else
                {
                    if (firstBlock < 0)
                    {
                        if (el.Kind == SyntaxKind.CustomContainerFenceToken)
                        {
                            if (!seenOpeningFence)
                            {
                                seenOpeningFence = true;
                                openingLineEnd = i;
                            }
                            else
                            {
                                closing = i;
                            }
                        }
                        else
                        {
                            openingLineEnd = i;
                        }
                    }
                    else if (el.Kind == SyntaxKind.CustomContainerFenceToken)
                    {
                        closing = i;
                    }

                    i++;
                }
            }

            if (openingLineEnd < 0)
            {
                return false;
            }

            if (firstBlock < 0)
            {
                return closing >= 0 && IsBlankLineBetweenTokens(openingLineEnd, closing, quoteDepth);
            }

            var firstTok = GetFirstTokenIndex(firstBlock);
            if (firstTok >= 0 && IsBlankLineBetweenTokens(openingLineEnd, firstTok, quoteDepth))
            {
                return true;
            }

            if (HasBlankLineBetweenChildBlocks(containerIndex, quoteDepth))
            {
                return true;
            }

            if (closing >= 0 && lastBlock >= 0)
            {
                var lastTok = GetLastTokenIndex(lastBlock);
                if (lastTok >= 0 && IsBlankLineBetweenTokens(lastTok, closing, quoteDepth))
                {
                    return true;
                }
            }

            return HasBlankLineInCustomContainers(containerIndex, quoteDepth, lastIsExempt: false) || HasBlankLineInDefinitionLists(containerIndex, quoteDepth, lastIsExempt: false);
        }

        private readonly bool IsBlankLineBetweenNodes(int prevNodeIdx, int nextNodeIdx, int quoteDepth)
        {
            var lastTok = GetLastTokenIndex(prevNodeIdx);
            var firstTok = GetFirstTokenIndex(nextNodeIdx);
            return lastTok >= 0 && firstTok >= 0 && IsBlankLineBetweenTokens(lastTok, firstTok, quoteDepth);
        }

        private readonly bool IsBlankLineBetweenTokens(int lastTokIdx, int firstTokIdx, int quoteDepth)
        {
            var last = _elements[lastTokIdx];
            var first = _elements[firstTokIdx];
            var gapLen = first.Start - last.End;
            if (gapLen <= 0)
            {
                return false;
            }

            var firstLineToCheck = last.End > last.Start && _text[last.End - 1] is '\n' or '\r' ? 0 : 1;
            var gap = _text.AsSpan(last.End, gapLen);
            var line = 0;
            var quoteMarkers = 0;
            var afterCarriageReturn = false;
            foreach (var c in gap)
            {
                var prevCr = afterCarriageReturn;
                afterCarriageReturn = c == '\r';
                if (c is '\r' or '\n')
                {
                    if (c == '\n' && prevCr)
                    {
                        continue;
                    }

                    if (line >= firstLineToCheck && quoteMarkers <= quoteDepth)
                    {
                        return true;
                    }

                    line++;
                    quoteMarkers = 0;
                }
                else if (c == '>')
                {
                    quoteMarkers++;
                }
            }

            return false;
        }
    }
}
