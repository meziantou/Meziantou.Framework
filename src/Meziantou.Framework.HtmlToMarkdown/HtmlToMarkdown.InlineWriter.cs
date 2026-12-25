using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework;

public static partial class HtmlToMarkdown
{
    /// <summary>
    /// Writes the inline content of a block. The content is first normalized into pieces: the whitespace is collapsed over
    /// the whole content and moved out of the elements, the adjacent elements of the same kind are merged, and the adjacent
    /// texts are escaped together. Then each format gets the first syntax that Markdown reads there: its markers, or its
    /// HTML tags where the markers would be read as text.
    /// </summary>
    private sealed class InlineWriter(HtmlToMarkdownOptions options)
    {
        // After this number of attempts, the formats of a run of text are written with their HTML tags
        private const int MaximumDelimiterAttempts = 8;

        private readonly List<Piece> _pieces = [];
        private readonly List<Span> _spans = [];

        // The spans that are open, from the outermost, and how many of them are outside of each link and wrapper that is open
        private readonly List<int> _openSpans = [];
        private readonly List<int> _barriers = [];

        // The starts of links and wrappers that are not written yet: the whitespace at their start is written before them
        private readonly List<int> _pendingStarts = [];

        // The whitespace that is not written yet: ' ', '\n' for a line break, PreservedSpace, or another whitespace character,
        // and the formats that are around all of it
        private readonly StringBuilder _pendingWhitespace = new();
        private InlineStyle? _pendingWhitespaceStyle;

        // The text of the last piece, not escaped, when it is a text
        private readonly StringBuilder _text = new();

        // The index of the token that ends each format, from the last token where a format starts (see GetFormatEnd)
        private readonly int[] _formatEnds = new int[(int)InlineFormat.Underline + 1];

        private readonly List<DelimiterRun> _delimiters = [];
        private readonly List<RestartPoint> _restartPoints = [];
        private readonly List<(int Start, InlineWrapper Wrapper)> _openWrappers = [];

        // Stands for a space that a style preserves in the pending whitespace, which holds no tab otherwise
        private const char PreservedSpace = '\t';

        /// <param name="isSingleRawHtml">Whether the content is a single element written as raw HTML.</param>
        public string Write(List<InlineToken> tokens, bool isInTableCell, out bool isSingleRawHtml)
        {
            _pieces.Clear();
            _spans.Clear();
            _openSpans.Clear();
            _barriers.Clear();
            _pendingStarts.Clear();
            _pendingWhitespace.Clear();
            _pendingWhitespaceStyle = null;
            _text.Clear();
            Array.Clear(_formatEnds);

            Normalize(tokens, isInTableCell);
            isSingleRawHtml = _pieces is [{ Kind: PieceKind.RawHtml }];
            if (_spans.Count > 0)
            {
                ChooseMarkers();
                CheckDelimiters();
            }

            return Assemble(isInTableCell);
        }

        // =====================================================================
        // Normalization
        // =====================================================================

        private void Normalize(List<InlineToken> tokens, bool isInTableCell)
        {
            for (var i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                switch (token.Kind)
                {
                    case InlineTokenKind.Space:
                        AddWhitespace(' ', token.Style);
                        break;

                    case InlineTokenKind.PreservedSpace:
                        AddWhitespace(PreservedSpace, token.Style);
                        break;

                    case InlineTokenKind.LineBreak:
                        AddWhitespace('\n', token.Style);
                        break;

                    case InlineTokenKind.BlockSeparator:
                        AddBlockSeparator(token.Style);
                        break;

                    case InlineTokenKind.Text:
                        AddText(tokens, i, isInTableCell);
                        break;

                    case InlineTokenKind.Markdown:
                        StartContent(tokens, i, isInTableCell);
                        AddPiece(new Piece(PieceKind.Markdown, token.Text));
                        break;

                    case InlineTokenKind.RawHtml:
                        StartContent(tokens, i, isInTableCell);
                        AddPiece(new Piece(PieceKind.RawHtml, token.Text));
                        break;

                    case InlineTokenKind.LinkStart:
                        // The link holds blocks: it is separated from the content before it
                        if (token.Text is "\n")
                        {
                            AddBlockSeparator(token.Style);
                        }
                        else if (token.Text is " ")
                        {
                            AddWhitespace(' ', token.Style);
                        }

                        _pendingStarts.Add(i);
                        break;

                    case InlineTokenKind.WrapperStart:
                        _pendingStarts.Add(i);
                        break;

                    case InlineTokenKind.LinkEnd:
                        // A link without content is written: its destination is not lost
                        if (_pendingStarts.Count > 0)
                            StartContent(tokens, _pendingStarts[^1], isInTableCell);

                        EndBarrier(new Piece(PieceKind.LinkEnd, token.Text));
                        break;

                    case InlineTokenKind.WrapperEnd:
                        if (_pendingStarts.Count > 0)
                        {
                            _pendingStarts.RemoveAt(_pendingStarts.Count - 1);
                        }
                        else
                        {
                            EndBarrier(new Piece(PieceKind.WrapperEnd, Wrapper: token.Wrapper));
                        }

                        break;
                }
            }

            // The line breaks and the spaces at the end of a block render nothing
            CloseSpans(count: 0);
            TrimPendingWhitespaceEnd();
            WritePendingWhitespace(isInTableCell, isEnd: true);
            EndText();
        }

        private void AddWhitespace(char c, InlineStyle style)
        {
            if (c is ' ')
            {
                if (_pendingWhitespace.Length > 0 && _pendingWhitespace[^1] is ' ' or '\n')
                {
                    AddWhitespaceStyle(style);
                    return;
                }
            }
            else if (c is '\n')
            {
                RemovePendingSpace();
            }

            _pendingWhitespace.Append(c);
            AddWhitespaceStyle(style);
        }

        private void AddBlockSeparator(InlineStyle style)
        {
            RemovePendingSpace();
            if (_pendingWhitespace.Length == 0 || _pendingWhitespace[^1] is not '\n')
                _pendingWhitespace.Append('\n');

            AddWhitespaceStyle(style);
        }

        private void RemovePendingSpace()
        {
            if (_pendingWhitespace.Length > 0 && _pendingWhitespace[^1] is ' ')
                _pendingWhitespace.Length--;
        }

        private void AddWhitespaceStyle(InlineStyle style)
        {
            if (_pendingWhitespaceStyle is { } previous)
            {
                var common = default(InlineStyle);
                for (var i = 0; i < previous.Count; i++)
                {
                    if (style.Contains(previous[i]))
                        common = common.Add(previous[i]);
                }

                style = common;
            }

            _pendingWhitespaceStyle = style;
        }

        private void AddText(List<InlineToken> tokens, int index, bool isInTableCell)
        {
            var (text, style) = (tokens[index].Text, tokens[index].Style);
            var start = 0;
            while (start < text.Length && char.IsWhiteSpace(text[start]))
            {
                AddWhitespace(text[start], style);
                start++;
            }

            if (start == text.Length)
                return;

            var end = text.Length;
            while (char.IsWhiteSpace(text[end - 1]))
                end--;

            StartContent(tokens, index, isInTableCell);
            if (_pieces.Count == 0 || _pieces[^1].Kind is not PieceKind.Text)
                _pieces.Add(new Piece(PieceKind.Text));

            _text.Append(text, start, end - start);
            for (var i = end; i < text.Length; i++)
            {
                AddWhitespace(text[i], style);
            }
        }

        /// <summary>
        /// Writes what is between the previous content and the content of a token: the ends of the formats that do not contain
        /// the token, the whitespace, the starts of the links and of the wrappers, then the starts of the formats.
        /// </summary>
        private void StartContent(List<InlineToken> tokens, int index, bool isInTableCell)
        {
            var style = tokens[index].Style;
            var firstStyle = _pendingStarts.Count > 0 ? tokens[_pendingStarts[0]].Style : style;

            // The blank line that two line breaks write ends the paragraph
            var count = 0;
            if (_pieces.Count > 0)
            {
                TrimPendingWhitespaceStart(isStartOfParagraph: false);
                if (isInTableCell || _barriers.Count > 0 || !EndsParagraph())
                {
                    while (count < _openSpans.Count && IsInside(_spans[_openSpans[count]].Format, firstStyle))
                        count++;
                }
            }
            else
            {
                TrimPendingWhitespaceStart(isStartOfParagraph: true);
            }

            CloseSpans(count);
            WritePendingWhitespace(isInTableCell, isEnd: false);

            foreach (var start in _pendingStarts)
            {
                var token = tokens[start];
                OpenSpans(tokens, start);
                AddPiece(token.Kind is InlineTokenKind.LinkStart ? new Piece(PieceKind.LinkStart) : new Piece(PieceKind.WrapperStart, Wrapper: token.Wrapper));
                _barriers.Add(_openSpans.Count);
            }

            _pendingStarts.Clear();
            OpenSpans(tokens, index);

            bool IsInside(InlineFormat format, InlineStyle style)
                => style.Contains(format) && (_pendingWhitespaceStyle is not { } whitespaceStyle || whitespaceStyle.Contains(format));

            bool EndsParagraph()
            {
                for (var i = 1; i < _pendingWhitespace.Length; i++)
                {
                    if (_pendingWhitespace[i] is '\n' && _pendingWhitespace[i - 1] is '\n')
                        return true;
                }

                return false;
            }
        }

        private void EndBarrier(Piece piece)
        {
            CloseSpans(_barriers[^1]);
            _barriers.RemoveAt(_barriers.Count - 1);
            AddPiece(piece);
        }

        private void AddPiece(Piece piece)
        {
            EndText();
            _pieces.Add(piece);
        }

        private void EndText()
        {
            if (_text.Length == 0)
                return;

            var text = EscapeMarkdown(_text.ToString(), options);
            if (options.EmojiShortcodeMode is not EmojiShortcodeMode.None)
                text = ReplaceEmojiWithShortcodes(text, options.EmojiShortcodeMode);

            _pieces[^1] = new Piece(PieceKind.Text, text);
            _text.Clear();
        }

        private void CloseSpans(int count)
        {
            while (_openSpans.Count > count)
            {
                AddPiece(new Piece(PieceKind.SpanEnd, SpanIndex: _openSpans[^1]));
                _openSpans.RemoveAt(_openSpans.Count - 1);
            }
        }

        /// <summary>Opens the formats of a token that are not open. The ones that end last are the outermost, so that they are not split.</summary>
        private void OpenSpans(List<InlineToken> tokens, int index)
        {
            var style = tokens[index].Style;
            var formats = default(InlineStyle);
            for (var i = 0; i < style.Count; i++)
            {
                if (!_openSpans.Exists(span => _spans[span].Format == style[i]))
                    formats = formats.Add(style[i]);
            }

            while (formats.Count > 1)
            {
                // Finds the formats that end last
                var last = default(InlineStyle);
                var lastEnd = 0;
                for (var i = 0; i < formats.Count; i++)
                {
                    var end = GetFormatEnd(tokens, index, formats[i]);
                    if (end > lastEnd)
                    {
                        last = default;
                        lastEnd = end;
                    }

                    if (end == lastEnd)
                        last = last.Add(formats[i]);
                }

                // Markdown reads *** as * then **
                var format = last.Count > 1 && last[0] is InlineFormat.Strong && last[1] is InlineFormat.Emphasis ? InlineFormat.Emphasis : last[0];
                OpenSpan(format);

                var others = default(InlineStyle);
                for (var i = 0; i < formats.Count; i++)
                {
                    if (formats[i] != format)
                        others = others.Add(formats[i]);
                }

                formats = others;
            }

            if (formats.Count > 0)
                OpenSpan(formats[0]);

            void OpenSpan(InlineFormat format)
            {
                _openSpans.Add(_spans.Count);
                AddPiece(new Piece(PieceKind.SpanStart, SpanIndex: _spans.Count));
                _spans.Add(new Span(format, Marker: '\0'));
            }
        }

        /// <summary>
        /// Gets the index of the first token after <paramref name="index"/> that does not have a format of this token. The
        /// indexes are given in increasing order: each token is read once for each format, although the formats are opened
        /// again in each paragraph.
        /// </summary>
        private int GetFormatEnd(List<InlineToken> tokens, int index, InlineFormat format)
        {
            var end = _formatEnds[(int)format];
            if (end <= index)
            {
                end = index + 1;
                while (end < tokens.Count && tokens[end].Style.Contains(format))
                    end++;

                _formatEnds[(int)format] = end;
            }

            return end;
        }

        // The line breaks at the start of a line of a paragraph, and the spaces at the start of a paragraph, render nothing
        private void TrimPendingWhitespaceStart(bool isStartOfParagraph)
        {
            if (!isStartOfParagraph)
                return;

            var count = 0;
            while (count < _pendingWhitespace.Length && _pendingWhitespace[count] is ' ' or '\n')
                count++;

            _pendingWhitespace.Remove(0, count);
        }

        private void TrimPendingWhitespaceEnd()
        {
            while (_pendingWhitespace.Length > 0 && _pendingWhitespace[^1] is ' ' or '\n')
                _pendingWhitespace.Length--;
        }

        private void WritePendingWhitespace(bool isInTableCell, bool isEnd)
        {
            if (_pendingWhitespace.Length == 0)
            {
                _pendingWhitespaceStyle = null;
                return;
            }

            // The most common case: a space between two texts
            if (_pendingWhitespace.Length == 1 && _pendingWhitespace[0] is ' ' && _pieces is [.., { Kind: PieceKind.Text }] && _pendingStarts.Count == 0 && !isEnd)
            {
                _text.Append(' ');
            }
            else
            {
                var sb = new StringBuilder();
                for (var i = 0; i < _pendingWhitespace.Length; i++)
                {
                    var c = _pendingWhitespace[i];
                    if (c is not '\n')
                    {
                        // Markdown, or an editor, removes the whitespace at the start and at the end of a line
                        var isLineStart = i == 0 ? _pieces.Count == 0 : _pendingWhitespace[i - 1] is '\n';
                        var isLineEnd = i == _pendingWhitespace.Length - 1 ? isEnd : _pendingWhitespace[i + 1] is '\n';
                        AppendSpace(sb, c, isLineStart || isLineEnd);
                        continue;
                    }

                    if (sb.Length > 0)
                    {
                        AddPiece(new Piece(PieceKind.Whitespace, sb.ToString()));
                        sb.Clear();
                    }

                    var count = 1;
                    while (i + 1 < _pendingWhitespace.Length && _pendingWhitespace[i + 1] is '\n')
                    {
                        count++;
                        i++;
                    }

                    if (count > 1 && !isInTableCell)
                    {
                        // A blank line would end the paragraph, which cannot hold the end of the link
                        AddPiece(new Piece(_barriers.Count > 0 ? PieceKind.LineBreak : PieceKind.ParagraphBreak));
                        continue;
                    }

                    for (var j = 0; j < count; j++)
                    {
                        AddPiece(new Piece(PieceKind.LineBreak));
                    }
                }

                if (sb.Length > 0)
                    AddPiece(new Piece(PieceKind.Whitespace, sb.ToString()));
            }

            _pendingWhitespace.Clear();
            _pendingWhitespaceStyle = null;

            static void AppendSpace(StringBuilder sb, char c, bool isAtLineEdge)
            {
                if (c is PreservedSpace || (c is '\u00A0' && isAtLineEdge))
                {
                    sb.Append("&nbsp;");
                }
                else if (c is ' ' || (!isAtLineEdge && c is not ('\u2028' or '\u2029')))
                {
                    sb.Append(c);
                }
                else
                {
                    sb.Append(CultureInfo.InvariantCulture, $"&#x{(int)c:X};");
                }
            }
        }

        // =====================================================================
        // Markers
        // =====================================================================

        /// <summary>
        /// Chooses the markers of the formats from the characters around them: a marker opens or closes a format only when it
        /// is a left-flanking or a right-flanking delimiter run (https://spec.commonmark.org/0.31.2/#emphasis-and-strong-emphasis).
        /// </summary>
        private void ChooseMarkers()
        {
            for (var i = 0; i < _spans.Count; i++)
            {
                _spans[i] = _spans[i] with
                {
                    Marker = _spans[i].Format switch
                    {
                        InlineFormat.Strikethrough => '~',
                        InlineFormat.Underline => '+',
                        _ => options.EmphasisMarker is EmphasisMarker.Underscore ? '_' : '*',
                    },
                };
            }

            // Another marker changes the runs that are next to it
            for (var attempt = 0; ; attempt++)
            {
                var changed = false;
                for (var i = 0; i < _pieces.Count; i++)
                {
                    if (!IsMarker(i, out var marker))
                        continue;

                    var run = ReadRun(i, marker, symbolKind: CharacterKind.Symbol);
                    for (var j = run.Start; j < run.End; j++)
                    {
                        if (_pieces[j].Kind is PieceKind.SpanStart ? run.CanOpen : run.CanClose)
                            continue;

                        var span = _pieces[j].SpanIndex;

                        // A * can be in a word, a _ cannot
                        _spans[span] = _spans[span] with { Marker = marker is '_' && attempt < MaximumDelimiterAttempts ? '*' : '\0' };
                        changed = true;
                    }

                    i = run.End - 1;
                }

                if (!changed)
                    return;
            }
        }

        /// <summary>
        /// Reads the <c>*</c> and the <c>_</c> as a Markdown parser does, and writes with HTML tags the formats that it would
        /// not read. A run that closes a format and opens another one, such as in <c>**a*b****c*</c>, can be read as something
        /// else. CommonMark 0.31 reads the symbols as punctuation, and the previous versions do not: both must read the formats.
        /// </summary>
        private void CheckDelimiters()
        {
            const int MaximumPasses = 8;
            CheckDelimiters(CharacterKind.Punctuation);
            if (!_pieces.Exists(piece => GetFirstCharacterKind(piece) is CharacterKind.Symbol || GetLastCharacterKind(piece) is CharacterKind.Symbol))
                return;

            // The tags written for a version can change what the other one reads
            for (var pass = 0; CheckDelimiters(CharacterKind.Other) && CheckDelimiters(CharacterKind.Punctuation); pass++)
            {
                if (pass == MaximumPasses)
                {
                    WriteTags(0, _pieces.Count, openInMixedRunsOnly: false);
                    return;
                }
            }
        }

        /// <summary>Returns <see langword="true"/> when a format is now written with its HTML tags.</summary>
        private bool CheckDelimiters(CharacterKind symbolKind)
        {
            var changed = false;
            _delimiters.Clear();
            _restartPoints.Clear();
            _restartPoints.Add(new RestartPoint(Start: 0, DelimiterCount: 0, Attempts: 0));
            var i = 0;
            while (i < _pieces.Count)
            {
                switch (_pieces[i].Kind)
                {
                    // The delimiters in a link are read before the ones around it
                    case PieceKind.LinkStart:
                        i++;
                        _restartPoints.Add(new RestartPoint(Start: i, _delimiters.Count, Attempts: 0));
                        continue;

                    case PieceKind.LinkEnd:
                        _restartPoints.RemoveAt(_restartPoints.Count - 1);
                        i++;
                        continue;
                }

                if (!IsMarker(i, out var marker) || marker is not ('*' or '_'))
                {
                    i++;
                    continue;
                }

                var point = _restartPoints[^1];
                var run = ReadRun(i, marker, symbolKind);
                if (ReadDelimiters(run))
                {
                    i = run.End;
                    if (_delimiters.Count == point.DelimiterCount)
                        _restartPoints[^1] = point with { Start = i, Attempts = 0 };

                    continue;
                }

                changed = true;
                if (point.Attempts == MaximumDelimiterAttempts)
                {
                    // No marker is left before the end of the run
                    WriteTags(point.Start, run.End, openInMixedRunsOnly: false);
                    point = point with { Start = run.End, Attempts = 0 };
                }
                else
                {
                    if (!WriteTags(run.Start, run.End, openInMixedRunsOnly: true) && !WriteTags(point.Start, run.End, openInMixedRunsOnly: true))
                        WriteTags(run.Start, run.End, openInMixedRunsOnly: false);

                    point = point with { Attempts = point.Attempts + 1 };
                }

                _restartPoints[^1] = point;
                _delimiters.RemoveRange(point.DelimiterCount, _delimiters.Count - point.DelimiterCount);
                i = point.Start;
            }

            return changed;
        }

        /// <summary>Replaces markers with HTML tags: all of them, or only the ones that open a format just after another one ends.</summary>
        private bool WriteTags(int start, int end, bool openInMixedRunsOnly)
        {
            var changed = false;
            for (var i = start; i < end; i++)
            {
                if (!IsMarker(i, out var marker) || marker is not ('*' or '_'))
                    continue;

                if (openInMixedRunsOnly && !(_pieces[i].Kind is PieceKind.SpanStart && i > 0 && IsMarker(i - 1, out var previousMarker) && previousMarker == marker && IsAfterSpanEnd(i)))
                    continue;

                var span = _pieces[i].SpanIndex;
                _spans[span] = _spans[span] with { Marker = '\0' };
                changed = true;
            }

            return changed;

            bool IsAfterSpanEnd(int index)
            {
                while (index > 0 && _pieces[index - 1].Kind is PieceKind.SpanStart)
                    index--;

                return index > 0 && _pieces[index - 1].Kind is PieceKind.SpanEnd;
            }
        }

        /// <summary>
        /// Reads a run of delimiters with the algorithm of CommonMark. Returns <see langword="false"/> when the markers of a
        /// format are not the ones that the algorithm matches.
        /// </summary>
        private bool ReadDelimiters(DelimiterRun run)
        {
            var bottom = _restartPoints[^1].DelimiterCount;
            while (run.CanClose && run.Remaining > 0)
            {
                var index = _delimiters.Count - 1;
                while (index >= bottom && !Matches(_delimiters[index], run))
                    index--;

                if (index < bottom)
                    break;

                // The delimiters between the two ones would be text
                if (index != _delimiters.Count - 1)
                    return false;

                var opener = _delimiters[index];
                var length = opener.Remaining >= 2 && run.Remaining >= 2 ? 2 : 1;
                var (openPiece, closePiece) = (_pieces[opener.End - 1], _pieces[run.Start]);
                if (closePiece.Kind is not PieceKind.SpanEnd || openPiece.SpanIndex != closePiece.SpanIndex || GetMarkerLength(closePiece) != length)
                    return false;

                run = run with { Start = run.Start + 1, Remaining = run.Remaining - length };
                opener = opener with { End = opener.End - 1, Remaining = opener.Remaining - length };
                if (opener.Remaining == 0)
                {
                    _delimiters.RemoveAt(index);
                }
                else
                {
                    _delimiters[index] = opener;
                }
            }

            if (run.Remaining == 0)
                return true;

            if (!run.CanOpen || _pieces[run.Start].Kind is not PieceKind.SpanStart)
                return false;

            _delimiters.Add(run);
            return true;

            static bool Matches(DelimiterRun opener, DelimiterRun closer)
            {
                if (opener.Marker != closer.Marker || !opener.CanOpen)
                    return false;

                return !((opener.CanClose || closer.CanOpen) && (opener.Length + closer.Length) % 3 == 0 && !(opener.Length % 3 == 0 && closer.Length % 3 == 0));
            }
        }

        private bool IsMarker(int index, out char marker)
        {
            marker = _pieces[index].Kind is PieceKind.SpanStart or PieceKind.SpanEnd ? _spans[_pieces[index].SpanIndex].Marker : '\0';
            return marker is not '\0';
        }

        private int GetMarkerLength(Piece piece) => _spans[piece.SpanIndex].Format is InlineFormat.Emphasis ? 1 : 2;

        /// <summary>Reads the markers of the same character that touch.</summary>
        /// <param name="symbolKind">How the symbols are read. With <see cref="CharacterKind.Symbol"/>, the run only opens or closes a format when it does with the two other kinds.</param>
        private DelimiterRun ReadRun(int start, char marker, CharacterKind symbolKind)
        {
            var end = start;
            var length = 0;
            while (end < _pieces.Count && IsMarker(end, out var other) && other == marker)
            {
                length += GetMarkerLength(_pieces[end]);
                end++;
            }

            var previous = start == 0 ? CharacterKind.Whitespace : GetLastCharacterKind(_pieces[start - 1]);
            var next = end == _pieces.Count ? CharacterKind.Whitespace : GetFirstCharacterKind(_pieces[end]);
            previous = previous is CharacterKind.Symbol ? symbolKind : previous;
            next = next is CharacterKind.Symbol ? symbolKind : next;

            var isLeftFlanking = next is not CharacterKind.Whitespace && (next is CharacterKind.Other || previous is CharacterKind.Whitespace or CharacterKind.Punctuation);
            var isRightFlanking = previous is not CharacterKind.Whitespace && (previous is CharacterKind.Other || next is CharacterKind.Whitespace or CharacterKind.Punctuation);
            var (canOpen, canClose) = (isLeftFlanking, isRightFlanking);
            if (marker is '_')
            {
                canOpen = isLeftFlanking && (!isRightFlanking || previous is CharacterKind.Punctuation);
                canClose = isRightFlanking && (!isLeftFlanking || next is CharacterKind.Punctuation);
            }

            return new DelimiterRun(marker, start, end, length, length, canOpen, canClose);
        }

        // The first and the last characters of the Markdown of the pieces that are not a text are punctuation
        private static CharacterKind GetFirstCharacterKind(Piece piece)
        {
            switch (piece.Kind)
            {
                case PieceKind.Text:
                    Rune.DecodeFromUtf16(piece.Text, out var rune, out _);
                    return GetCharacterKind(rune);

                case PieceKind.Whitespace:
                    return piece.Text[0] is '&' ? CharacterKind.Punctuation : CharacterKind.Whitespace;

                case PieceKind.LineBreak or PieceKind.ParagraphBreak:
                    return CharacterKind.Whitespace;

                default:
                    return CharacterKind.Punctuation;
            }
        }

        private static CharacterKind GetLastCharacterKind(Piece piece)
        {
            switch (piece.Kind)
            {
                case PieceKind.Text:
                    Rune.DecodeLastFromUtf16(piece.Text, out var rune, out _);
                    return GetCharacterKind(rune);

                case PieceKind.Whitespace:
                    return piece.Text[^1] is ';' ? CharacterKind.Punctuation : CharacterKind.Whitespace;

                case PieceKind.LineBreak or PieceKind.ParagraphBreak:
                    return CharacterKind.Whitespace;

                default:
                    return CharacterKind.Punctuation;
            }
        }

        private static CharacterKind GetCharacterKind(Rune rune)
        {
            if (Rune.IsWhiteSpace(rune))
                return CharacterKind.Whitespace;

            if (Rune.IsPunctuation(rune) || (rune.IsAscii && Rune.IsSymbol(rune)))
                return CharacterKind.Punctuation;

            return Rune.IsSymbol(rune) ? CharacterKind.Symbol : CharacterKind.Other;
        }

        // =====================================================================
        // Writing
        // =====================================================================

        private string Assemble(bool isInTableCell)
        {
            if (_pieces is [{ Kind: PieceKind.Text or PieceKind.Markdown or PieceKind.RawHtml } singlePiece])
                return singlePiece.Text;

            _openWrappers.Clear();
            var sb = new StringBuilder();
            for (var i = 0; i < _pieces.Count; i++)
            {
                var piece = _pieces[i];
                switch (piece.Kind)
                {
                    case PieceKind.Text or PieceKind.Markdown or PieceKind.RawHtml:
                        AppendInline(sb, piece.Text);
                        break;

                    case PieceKind.LinkStart:
                        AppendInline(sb, "[");
                        break;

                    case PieceKind.Whitespace or PieceKind.LinkEnd:
                        sb.Append(piece.Text);
                        break;

                    case PieceKind.LineBreak:
                        sb.Append(isInTableCell ? "<br>" : GetHardLineBreak(options));
                        break;

                    case PieceKind.ParagraphBreak:
                        sb.Append("\n\n");
                        break;

                    case PieceKind.SpanStart or PieceKind.SpanEnd:
                        AppendMarker(sb, piece);
                        break;

                    case PieceKind.WrapperStart:
                        _openWrappers.Add((sb.Length, piece.Wrapper!));
                        sb.Append('<').Append(piece.Wrapper!.TagName).Append('>');
                        break;

                    case PieceKind.WrapperEnd:
                        var (start, wrapper) = _openWrappers[^1];
                        _openWrappers.RemoveAt(_openWrappers.Count - 1);
                        EndWrapper(sb, start, wrapper, i + 1 < _pieces.Count ? _pieces[i + 1] : null);
                        break;
                }
            }

            return sb.ToString();
        }

        private void AppendMarker(StringBuilder sb, Piece piece)
        {
            var span = _spans[piece.SpanIndex];
            if (span.Marker is not '\0')
            {
                sb.Append(span.Marker, GetMarkerLength(piece));
                return;
            }

            sb.Append(piece.Kind is PieceKind.SpanStart ? "<" : "</");
            sb.Append(span.Format switch
            {
                InlineFormat.Strong => "strong",
                InlineFormat.Emphasis => "em",
                InlineFormat.Strikethrough => "del",
                InlineFormat.Underline => "u",
                _ => throw new UnreachableException(),
            });
            sb.Append('>');
        }

        /// <summary>
        /// Ends an element written between two tags, or between two markers that do not allow spaces, as the subscript
        /// (<c>~</c>) and superscript (<c>^</c>) extensions of Pandoc and markdown-it: the spaces of the content are escaped.
        /// Content that the markers cannot hold, such as a line break, a code span or a nested marker, is written as inline HTML.
        /// </summary>
        private void EndWrapper(StringBuilder sb, int start, InlineWrapper wrapper, Piece? next)
        {
            var contentStart = start + wrapper.TagName.Length + 2;
            if (wrapper.Marker is { } marker)
            {
                var content = sb.ToString(contentStart, sb.Length - contentStart);
                if (CanBeBetweenMarkers(content, marker) && !(start > 0 && sb[start - 1] == marker && !IsEscaped(sb, start - 1)) && !StartsWithMarker(next, marker))
                {
                    sb.Length = start;
                    sb.Append(marker).Append(content.Replace(" ", "\\ ", StringComparison.Ordinal)).Append(marker);
                    return;
                }
            }

            sb.Append("</").Append(wrapper.TagName).Append('>');

            static bool CanBeBetweenMarkers(string content, char marker)
            {
                return !content.Contains('`', StringComparison.Ordinal)
                    && !content.Contains('\n', StringComparison.Ordinal)
                    && !content.Contains('<', StringComparison.Ordinal)
                    && !content.Contains("](", StringComparison.Ordinal)
                    && !ContainsUnescaped(content, marker)
                    && !content.EndsWith('\\', StringComparison.Ordinal);
            }

            bool StartsWithMarker(Piece? piece, char marker)
            {
                return piece switch
                {
                    { Kind: PieceKind.SpanStart or PieceKind.SpanEnd } => _spans[piece.Value.SpanIndex].Marker == marker,
                    { Kind: PieceKind.WrapperStart } => piece.Value.Wrapper!.Marker == marker,
                    _ => false,
                };
            }

            static bool ContainsUnescaped(string text, char c)
            {
                for (var i = 0; i < text.Length; i++)
                {
                    if (text[i] is '\\')
                    {
                        i++;
                    }
                    else if (text[i] == c)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        /// <summary>
        /// Appends the Markdown of an inline node to the Markdown of the nodes before it. Two code spans cannot touch: their
        /// backticks would make a single run, which closes neither, and the code would be read as Markdown or raw HTML. A space
        /// separates them. A <c>!</c> of the text before a link would make it an image: it is escaped.
        /// </summary>
        private static void AppendInline(StringBuilder sb, string markdown)
        {
            if (sb.Length > 0)
            {
                // A code span never ends with an escaped backtick (see CreateCodeSpan): this one is the end of a code span
                if (markdown[0] is '`' && sb[^1] is '`' && !IsEscaped(sb, sb.Length - 1))
                {
                    sb.Append(' ');
                }
                else if (markdown[0] is '[' && sb[^1] is '!' && !IsEscaped(sb, sb.Length - 1))
                {
                    sb.Insert(sb.Length - 1, '\\');
                }
            }

            sb.Append(markdown);
        }

        // Whether the character at index is escaped by the backslashes before it
        private static bool IsEscaped(StringBuilder sb, int index)
        {
            var backslashes = 0;
            while (index - backslashes > 0 && sb[index - backslashes - 1] is '\\')
                backslashes++;

            return backslashes % 2 == 1;
        }

        private enum PieceKind
        {
            Text,
            Whitespace,
            LineBreak,

            /// <summary>A blank line, which ends the paragraph and starts another one.</summary>
            ParagraphBreak,
            Markdown,
            RawHtml,
            LinkStart,
            LinkEnd,
            WrapperStart,
            WrapperEnd,
            SpanStart,
            SpanEnd,
        }

        private enum CharacterKind
        {
            Whitespace,
            Punctuation,
            Symbol,
            Other,
        }

        /// <param name="SpanIndex">The index of the span that the piece starts or ends.</param>
        [StructLayout(LayoutKind.Auto)]
        private readonly record struct Piece(PieceKind Kind, string Text = "", int SpanIndex = -1, InlineWrapper? Wrapper = null);

        /// <summary>A part of the content that has a format.</summary>
        /// <param name="Marker">The character of the markers, or <c>\0</c> when the format is written with HTML tags.</param>
        [StructLayout(LayoutKind.Auto)]
        private readonly record struct Span(InlineFormat Format, char Marker);

        /// <summary>The markers of the pieces from <paramref name="Start"/> to <paramref name="End"/> (excluded).</summary>
        [StructLayout(LayoutKind.Auto)]
        private readonly record struct DelimiterRun(char Marker, int Start, int End, int Length, int Remaining, bool CanOpen, bool CanClose);

        /// <summary>
        /// Where the delimiters are read again when a format is written with its HTML tags. There is one for the content of
        /// the block, and one for the content of the link that is open.
        /// </summary>
        /// <param name="Start">The first piece to read: the delimiters before it are all read, and the ones after it do not depend on them.</param>
        /// <param name="DelimiterCount">The number of delimiters that are open around the content.</param>
        /// <param name="Attempts">The number of times the delimiters were read again from <paramref name="Start"/>.</param>
        [StructLayout(LayoutKind.Auto)]
        private readonly record struct RestartPoint(int Start, int DelimiterCount, int Attempts);
    }
}
