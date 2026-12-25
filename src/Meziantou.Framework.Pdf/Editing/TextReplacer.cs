using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Redaction;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.Structure;
using Meziantou.Framework.Pdf.Text;

namespace Meziantou.Framework.Pdf.Editing;

/// <summary>
/// Replaces the glyphs of text matches in the content of a page: the glyphs of a match are found again by their origin,
/// the replacement is shown where the first glyph of the match was, in the same font when it can show it, and the other
/// glyphs of the match are removed, their displacement kept as a number of a <c>TJ</c> array.
/// </summary>
internal sealed class TextReplacer : ContentEditor, IDisposable
{
    // Two origins closer than this, in points, are the same glyph: the content is read again with the same arithmetic
    private const double OriginTolerance = 0.01;

    private readonly PdfTextReplaceOptions _options;
    private readonly List<MatchEdit> _edits;
    private readonly Dictionary<(long X, long Y), TargetList> _targets = [];
    private readonly Dictionary<EditRun, PdfName> _fallbackNames = new(ReferenceEqualityComparer.Instance);
    private RenderCache? _renderCache;
    private PaintedGlyphBounds? _glyphBounds;
    private bool _probing;

    public TextReplacer(PdfDocument document, IEnumerable<(PdfTextMatch Match, string Replacement)> matches, PdfTextReplaceOptions options, StructureContentBatch structureContent)
        : base(document, structureContent)
    {
        _options = options;
        _edits = [.. matches.Select(item => new MatchEdit(item.Match, item.Replacement))];
        foreach (var edit in _edits)
        {
            if (edit.Match.Glyphs.Any(glyph => glyph.IsVertical))
            {
                edit.Failure = PdfTextReplaceFailureKind.VerticalText;
                continue;
            }

            for (var i = 0; i < edit.Match.Glyphs.Count; i++)
            {
                var origin = edit.Match.Glyphs[i].Origin;
                var key = GetKey(origin.X, origin.Y);
                if (!_targets.TryGetValue(key, out var list))
                {
                    list = new TargetList();
                    _targets.Add(key, list);
                }

                list.Items.Add((edit, i));
            }
        }
    }

    public void Dispose() => _renderCache?.Dispose();

    /// <summary>Replaces the matches of the page.</summary>
    /// <returns>The matches replaced and those left as they are.</returns>
    public (List<PdfTextMatch> Replaced, List<PdfSkippedTextMatch> Skipped) Apply(PdfPage page)
    {
        // A first pass finds the glyphs of each match without changing anything: a match whose glyphs are not all found is
        // left as it is, rather than replaced in part
        if (_edits.Exists(edit => edit.Failure is null))
        {
            _probing = true;
            EditPage(page);
            _probing = false;
        }

        foreach (var edit in _edits)
        {
            Array.Clear(edit.Claimed);
        }

        foreach (var list in _targets.Values)
        {
            list.ClaimedCount = 0;
        }

        foreach (var edit in _edits)
        {
            if (edit.Failure is null && edit.Found.Any(found => !found))
            {
                edit.Failure = PdfTextReplaceFailureKind.GlyphsNotFound;
            }
        }

        if (_edits.Exists(edit => edit.Failure is null))
        {
            EditPage(page);
        }

        var replaced = new List<PdfTextMatch>();
        var skipped = new List<PdfSkippedTextMatch>();
        foreach (var edit in _edits)
        {
            if (edit.Failure is { } failure)
            {
                skipped.Add(new PdfSkippedTextMatch(edit.Match, failure));
            }
            else
            {
                replaced.Add(edit.Match);
            }
        }

        return (replaced, skipped);
    }

    private static (long X, long Y) GetKey(double x, double y) => ((long)Math.Round(x / OriginTolerance, MidpointRounding.AwayFromZero), (long)Math.Round(y / OriginTolerance, MidpointRounding.AwayFromZero));

    /// <summary>
    /// Finds the glyph of a match a glyph of the content is: at the same origin, with the same size and the same text, and
    /// not yet found in this pass (the same text painted twice at the same place is two glyphs).
    /// </summary>
    private (MatchEdit Edit, int Index)? FindTarget(PdfPoint origin, double fontSize, string? text)
    {
        if (!double.IsFinite(origin.X) || !double.IsFinite(origin.Y))
            return null;

        text = ExpandLigatures(text);

        var (keyX, keyY) = GetKey(origin.X, origin.Y);
        for (var dx = -1; dx <= 1; dx++)
        {
            for (var dy = -1; dy <= 1; dy++)
            {
                if (!_targets.TryGetValue((keyX + dx, keyY + dy), out var list))
                    continue;

                // The glyphs are found in the order of the matches: those at the start of the list are not looked at again
                var items = list.Items;
                while (list.ClaimedCount < items.Count && items[list.ClaimedCount] is var claimed && claimed.Edit.Claimed[claimed.Index])
                {
                    list.ClaimedCount++;
                }

                for (var i = list.ClaimedCount; i < items.Count; i++)
                {
                    Charge(1);
                    var target = items[i];
                    var glyph = target.Edit.Match.Glyphs[target.Index];
                    // The glyph of the match is shown by the same operator of the page: the Do of a form for its text
                    if (target.Edit.Claimed[target.Index] || (glyph.OperationIndex >= 0 && glyph.OperationIndex != PageOperation) || !string.Equals(ExpandLigatures(glyph.Text), text, StringComparison.Ordinal))
                        continue;

                    if (Math.Abs(glyph.Origin.X - origin.X) <= OriginTolerance && Math.Abs(glyph.Origin.Y - origin.Y) <= OriginTolerance && Math.Abs(glyph.FontSize - fontSize) <= Math.Max(0.01, fontSize * 0.001))
                    {
                        target.Edit.Claimed[target.Index] = true;
                        return target;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>Replaces the Latin ligatures of the Alphabetic Presentation Forms block by their letters, as the text extraction can.</summary>
    private static string? ExpandLigatures(string? text)
    {
        if (text is null || text.AsSpan().IndexOfAnyInRange('ﬀ', 'ﬆ') < 0)
            return text;

        var builder = new System.Text.StringBuilder(text.Length + 4);
        foreach (var c in text)
        {
            builder.Append(c switch
            {
                'ﬀ' => "ff",
                'ﬁ' => "fi",
                'ﬂ' => "fl",
                'ﬃ' => "ffi",
                'ﬄ' => "ffl",
                'ﬅ' => "ſt",
                'ﬆ' => "st",
                _ => null,
            } ?? c.ToString());
        }

        return builder.ToString();
    }

    protected override bool OnShowText(EditRun run, TextShow show)
    {
        var state = show.Before;
        var font = state.Font!;
        var matrix = state.TextMatrix * state.Ctm;
        var (upX, upY) = matrix.TransformVector(0, state.FontSize);
        var fontSize = Math.Sqrt((upX * upX) + (upY * upY)) * font.EmSize;

        // The glyph of a match each glyph of the operator is, if any
        var targets = new (MatchEdit Edit, int Index)?[show.Glyphs.Count];
        var any = false;
        for (var i = 0; i < show.Glyphs.Count; i++)
        {
            Charge(1);
            if (FindTarget(show.Glyphs[i].Origin, fontSize, font.GetText(show.Glyphs[i].Code)) is not { } target || target.Edit.Failure is not null)
                continue;

            if (_probing)
            {
                target.Edit.Found[target.Index] = true;
                if (run.InReplacementText)
                {
                    // The text of a sequence with a replacement text is its /ActualText, which the glyphs do not change
                    target.Edit.Failure = PdfTextReplaceFailureKind.GlyphsNotFound;
                }
                else if (font.IsVertical)
                {
                    target.Edit.Failure = PdfTextReplaceFailureKind.VerticalText;
                }
                else if (state.FontSize == 0 || state.HorizontalScaling == 0)
                {
                    target.Edit.Failure = PdfTextReplaceFailureKind.DegenerateText;
                }
                else if (target.Index == 0)
                {
                    target.Edit.Failure = Prepare(target.Edit, font, state);
                }

                continue;
            }

            targets[i] = target;
            any = true;
        }

        if (_probing || !any)
            return false;

        TrackTextClip(run, show, targets);
        Write(run, show, targets);
        return true;
    }

    /// <summary>Indicates whether a glyph has an outline: the glyphs without one do not clip.</summary>
    protected override bool HasOutline(EditState state, uint code)
    {
        if (_probing || state.FontDictionary is not { } font)
            return true;

        _renderCache ??= new RenderCache(new PdfRenderOptions());
        _glyphBounds ??= new PaintedGlyphBounds(_renderCache, Charge);
        return !_glyphBounds.TryGet(font, code, lineWidth: 1, miterLimit: 10, out var bounds) || bounds is not null;
    }

    /// <summary>Tells the content which glyphs of an operator that clips are left, and whether some are removed.</summary>
    private static void TrackTextClip(EditRun run, TextShow show, (MatchEdit Edit, int Index)?[] targets)
    {
        var state = show.Before;
        if (state.TextRenderingMode < 4)
            return;

        for (var i = 0; i < targets.Length; i++)
        {
            run.AddClippingGlyph(state, show.Glyphs[i].Code, isRemoved: targets[i] is not null);
            if (targets[i] is not { Index: 0, Edit: { Written: false, Codes: { } codes } edit })
                continue;

            if (edit.UsesFallback)
            {
                run.HasClippingGlyph |= !string.IsNullOrWhiteSpace(edit.Replacement);
                continue;
            }

            var bytes = codes.AsSpan();
            while (bytes.Length > 0 && !run.HasClippingGlyph)
            {
                var (code, length) = state.Font!.ReadCode(bytes);
                run.AddClippingGlyph(state, code, isRemoved: false);
                bytes = bytes[Math.Clamp(length, 1, bytes.Length)..];
            }
        }
    }

    /// <summary>Encodes the replacement of a match with the font of its first glyph, or the fallback font.</summary>
    private PdfTextReplaceFailureKind? Prepare(MatchEdit edit, PdfFontDecoder font, EditState state)
    {
        if (edit.Replacement.Length == 0)
        {
            edit.Codes = [];
            return null;
        }

        if (font.Encode(edit.Replacement) is { } codes)
        {
            edit.Codes = codes;
            return null;
        }

        // The fallback font is selected with Tf, and the font of the text with Tf again after it: a font set by an
        // ExtGState has no name to select it again
        if (_options.FallbackFont is { } fallback && state.FontName is not null && fallback.CanEncode(edit.Replacement))
        {
            edit.Codes = fallback.Encode(edit.Replacement);
            edit.UsesFallback = true;
            return null;
        }

        return PdfTextReplaceFailureKind.CannotEncode;
    }

    /// <summary>Writes the operator again: the glyphs kept, the replacements, and the displacements of the glyphs removed.</summary>
    private void Write(EditRun run, TextShow show, (MatchEdit Edit, int Index)?[] targets)
    {
        var state = show.Before;
        var font = state.Font!;
        var scaling = state.HorizontalScaling;
        var size = state.FontSize;
        run.EmitLineMove(show);

        var items = new List<PdfObject>();
        void Move(double displacement)
        {
            // A displacement along the baseline, in unscaled text space times the scaling, as a number of a TJ array
            var number = -displacement / scaling * 1000 / size;
            if (number == 0)
                return;

            if (items.Count > 0 && items[^1] is PdfNumber last)
            {
                items[^1] = PdfReal.Get(last.DoubleValue + number);
            }
            else
            {
                items.Add(PdfReal.Get(number));
            }
        }

        void Flush()
        {
            if (items.Count > 0)
            {
                run.Emit("TJ", new PdfArray([.. items]));
                items.Clear();
            }
        }

        // The width of the glyphs of each match in this operator: a compressed replacement takes it
        var widths = new Dictionary<MatchEdit, double>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < targets.Length; i++)
        {
            if (targets[i] is { } target)
            {
                widths[target.Edit] = widths.GetValueOrDefault(target.Edit) + show.Glyphs[i].AdvanceX;
            }
        }

        var glyphIndex = 0;
        var moved = 0d;
        var itemCount = show.Operands[^1] is PdfArray array ? array.Count : 1;
        for (var item = 0; item < itemCount; item++)
        {
            if (show.Operands[^1] is PdfArray tj && tj.GetResolved(item) is PdfNumber adjustment)
            {
                if (items.Count > 0 && items[^1] is PdfNumber previous)
                {
                    items[^1] = PdfReal.Get(previous.DoubleValue + adjustment.DoubleValue);
                }
                else
                {
                    items.Add(adjustment);
                }

                continue;
            }

            if (show.GetString(item) is not { } text)
                continue;

            var bytes = text.Bytes.Span;
            var keptStart = 0;
            while (glyphIndex < show.Glyphs.Count && show.Glyphs[glyphIndex].Item == item)
            {
                var glyph = show.Glyphs[glyphIndex];
                if (targets[glyphIndex] is { } target)
                {
                    if (glyph.Start > keptStart)
                    {
                        items.Add(PdfString.FromBytes(bytes[keptStart..glyph.Start], text.IsHexadecimal));
                    }

                    keptStart = glyph.Start + glyph.Length;
                    var edit = target.Edit;
                    var replacementWidth = 0d;
                    var compressed = 1d;
                    if (target.Index == 0 && !edit.Written)
                    {
                        edit.Written = true;
                        replacementWidth = GetReplacementWidth(edit, font, state);
                        var width = widths[edit];
                        if (_options.Fit == PdfTextReplacementFit.Compress && replacementWidth > width && replacementWidth > 0)
                        {
                            compressed = Math.Max(0.5, width / replacementWidth);
                        }

                        WriteReplacement(run, show, edit, text.IsHexadecimal, compressed, items, Flush);
                        replacementWidth *= compressed;
                    }

                    if (_options.Fit != PdfTextReplacementFit.MoveFollowingText)
                    {
                        // The replacement and the removed glyph together move as far as the glyph did
                        Move(glyph.AdvanceX - replacementWidth);
                    }
                    else
                    {
                        moved += glyph.AdvanceX - replacementWidth;
                    }
                }

                glyphIndex++;
            }

            if (keptStart < bytes.Length)
            {
                items.Add(keptStart == 0 ? text : PdfString.FromBytes(bytes[keptStart..], text.IsHexadecimal));
            }
        }

        // The glyphs that follow in the operator moved: the text that follows the operator starts where it did
        Move(moved);
        Flush();
    }

    private void WriteReplacement(EditRun run, TextShow show, MatchEdit edit, bool hexadecimal, double compressed, List<PdfObject> items, Action flush)
    {
        if (edit.Codes is not { Length: > 0 } codes)
            return;

        var state = show.Before;
        var replacement = PdfString.FromBytes(codes, hexadecimal || edit.UsesFallback);
        if (!edit.UsesFallback && compressed == 1)
        {
            items.Add(replacement);
            return;
        }

        flush();
        if (compressed != 1)
        {
            run.Emit("Tz", PdfReal.Get(state.HorizontalScaling * compressed * 100));
        }

        if (edit.UsesFallback)
        {
            if (!_fallbackNames.TryGetValue(run, out var name))
            {
                name = run.AddResource(PdfNames.Font, _options.FallbackFont!.GetReference(Document));
                _fallbackNames.Add(run, name);
            }

            run.Emit("Tf", name, PdfReal.Get(state.FontSize));
        }

        run.Emit("TJ", new PdfArray(replacement));
        if (edit.UsesFallback)
        {
            run.Emit("Tf", state.FontName!, PdfReal.Get(state.FontSize));
        }

        if (compressed != 1)
        {
            run.Emit("Tz", PdfReal.Get(state.HorizontalScaling * 100));
        }
    }

    /// <summary>Gets the horizontal displacement of the replacement shown with the state of the text, the scaling included.</summary>
    private double GetReplacementWidth(MatchEdit edit, PdfFontDecoder font, EditState state)
    {
        if (edit.Codes is not { Length: > 0 } codes)
            return 0;

        if (edit.UsesFallback)
        {
            // The character spacing applies to each glyph, the word spacing to the single-byte code 32 (9.3.3): the spaces of
            // a standard font, whose codes are single bytes; an embedded font is written with two-byte codes
            var glyphs = edit.Replacement.Count(character => !char.IsLowSurrogate(character));
            var spaces = _options.FallbackFont is Fonts.StandardPdfFont ? codes.Count(code => code == 32) : 0;
            return (_options.FallbackFont!.GetTextWidth(edit.Replacement, state.FontSize) + (state.CharacterSpacing * glyphs) + (state.WordSpacing * spaces)) * state.HorizontalScaling;
        }

        var width = 0d;
        var bytes = codes.AsSpan();
        while (bytes.Length > 0)
        {
            var (code, length) = font.ReadCode(bytes);
            length = Math.Clamp(length, 1, bytes.Length);
            var spacing = state.CharacterSpacing + (length == 1 && code == 32 ? state.WordSpacing : 0);
            width += ((font.GetWidth(code) * state.FontSize) + spacing) * state.HorizontalScaling;
            bytes = bytes[length..];
        }

        return width;
    }

    /// <summary>The glyphs of the matches with an origin.</summary>
    private sealed class TargetList
    {
        public List<(MatchEdit Edit, int Index)> Items { get; } = [];

        /// <summary>Gets or sets the number of glyphs at the start of the list found in the current pass.</summary>
        public int ClaimedCount { get; set; }
    }

    private sealed class MatchEdit(PdfTextMatch match, string replacement)
    {
        public PdfTextMatch Match { get; } = match;

        public string Replacement { get; } = replacement;

        public bool[] Found { get; } = new bool[match.Glyphs.Count];

        /// <summary>Gets which glyphs a glyph of the content was found for in the current pass.</summary>
        public bool[] Claimed { get; } = new bool[match.Glyphs.Count];

        public PdfTextReplaceFailureKind? Failure { get; set; }

        public byte[]? Codes { get; set; }

        public bool UsesFallback { get; set; }

        public bool Written { get; set; }
    }
}
