using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Typography;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>The longest text of <see cref="TextLayoutTarget"/>.</summary>
    private const int MaxTextLayoutText = 1024;

    /// <summary>
    /// The fonts of <see cref="TextLayoutTarget"/>: the subsets of Noto Sans (TrueType and CFF outlines) and of Noto Sans CJK
    /// of the golden corpus, and the synthetic font of boxes.
    /// </summary>
    private static readonly Lazy<Font[]> TextLayoutFonts = new(() => [GlyphMaskFont.Value, LoadFontResource("Fonts/NotoSans-Regular.subset.otf"), LoadFontResource("Fonts/NotoSansCJKjp-Regular.subset.otf"), LoadFontResource("Fonts/boxes.ttf")]);

    private static readonly Lazy<Hyphenator> TextLayoutHyphenator = new(() => Hyphenator.Parse("a1 e1 o1 1b 1f 1t", options: new HyphenatorOptions { LeftHyphenMin = 1, RightHyphenMin = 1 }));

    private static readonly double[] TextLayoutSizes = [6.5, 9, 12, 13.75, 20, 31];

    private static readonly string?[] TextLayoutLanguages = [null, "sr", "tr", "zh-Hant", "und", "ar"];

    /// <summary>
    /// The characters the texts are made of: letters of several scripts and directions, marks, spaces, line breaks, soft
    /// hyphens, joiners, directional controls, ideographs, an emoji and its lone surrogates, and the separator of the parts
    /// of the input.
    /// </summary>
    private static readonly string[] TextLayoutAlphabet =
    [
        "A", "V", "o", "f", "i", "T", ".", ",", "e", "a", " ", "\t", "\n", "\r\n", "\u2028",
        "\u00E9", "e\u0301", "\u0301", "\u0308\u0304", "\u00AD", "\u200B", "\u200C", "\u200D", "\uFE0F", "\u00A0", "\u2003", "-", "\u2010", "1\u20442",
        "\u05D0", "\u05D1", "\u05D2", "\u0627", "\u0628", "\u0644", "\u0661", "(", ")", "[", "\u202E", "\u202C", "\u2067", "\u2069", "\u200F",
        "\u65E5", "\u672C", "\u306E", "\u30C6", "\u3002", "\u300C", "\uFF21", "\U0001F600", "\uD83D", "\uDE00", "\u0E01", "\u0915\u094D\u0937",
    ];

    private static byte[][] TextLayoutTokens => [.. TextLayoutAlphabet.Select(FuzzText.Encode), [0xFF]];

    /// <summary>
    /// The layout of a rich text read from the input, with any options, laid out with the fonts of the corpus and drawn at a
    /// point and along a path. The fonts are valid: nothing may throw. The lines of a layout follow each other and cover
    /// the text, or the layout says it is truncated, within the largest number of lines; every measure is a finite number;
    /// the path of a layout is empty when, and only when, its ink bounds are. A point of a line gives a character of that
    /// line, and a text fits in the width it is measured to have. Keeping the glyphs of the parts of the text cut
    /// into lines gives the layout shaping each part again gives. The input is a byte of width (75%: 0 to 119 pixels,
    /// otherwise unbounded), a byte of height (20%: 0 to 79 pixels), a byte of lines (20%: 1 to 4), a byte of breaking
    /// (bit 0: no wrapping, bits 1 and 2: the word break, bits 3 and 4: the line break, bit 5: the overflow wrap, bit 6:
    /// optimal breaking, bit 7: a line height), a byte of layout (bits 0 and 1: hyphenation, bits 2 and 3: alignment, bits 4
    /// and 5: direction, bits 6 and 7: trimming), a byte of tab size and line height, a byte of first line indent, a byte
    /// of drawing (bit 0: stroked at a point, bit 1: stroked along the path, bits 2 and 3: the alignment on the path, bit 4:
    /// the other side, bit 5: the overflow), a byte of start offset and one of baseline offset on the path, then the parts
    /// separated by 0xFF bytes: the elements of the path (as <see cref="PathTransformTarget"/> reads them), then up to 4
    /// spans: a byte of fonts and size, a byte of style (bits 0 to 2: decorations, bit 3: features, bit 4: hyphenation, bits
    /// 5 and 6: synthesis, bit 7: a brush), a byte of spacing and language, then the text of the span.
    /// </summary>
    [FuzzTarget("imaging-text-layout")]
    [FuzzSeedSource(nameof(GetTextLayoutSeeds))]
    [FuzzDictionary(nameof(TextLayoutTokens))]
    internal static void TextLayoutTarget(ReadOnlySpan<byte> data)
    {
        var maxWidthByte = FuzzReader.ReadByte(ref data);
        var maxHeightByte = FuzzReader.ReadByte(ref data);
        var maxLinesByte = FuzzReader.ReadByte(ref data);
        var breaking = FuzzReader.ReadByte(ref data);
        var layoutFlags = FuzzReader.ReadByte(ref data);
        var tabByte = FuzzReader.ReadByte(ref data);
        var indentByte = FuzzReader.ReadByte(ref data);
        var drawing = FuzzReader.ReadByte(ref data);
        var startOffsetByte = FuzzReader.ReadByte(ref data);
        var baselineOffsetByte = FuzzReader.ReadByte(ref data);
        var guideBytes = FuzzReader.ReadUntil(ref data, 0xFF);
        var guide = ReadFuzzPath(ref guideBytes);

        var fonts = TextLayoutFonts.Value;
        var builder = new RichTextBuilder();
        var length = 0;
        for (var span = 0; span < 4 && !data.IsEmpty && length < MaxTextLayoutText; span++)
        {
            var part = FuzzReader.ReadUntil(ref data, 0xFF);
            var fontByte = FuzzReader.ReadByte(ref part);
            var styleByte = FuzzReader.ReadByte(ref part);
            var spacingByte = FuzzReader.ReadByte(ref part);
            var text = FuzzText.Decode(part);
            if (length + text.Length > MaxTextLayoutText)
            {
                text = text[..(MaxTextLayoutText - length)];
                if (text.Length > 0 && char.IsHighSurrogate(text[^1]))
                {
                    text = text[..^1];
                }
            }

            length += text.Length;
            var stack = (fontByte & 0x80) == 0 ? new FontStack(fonts[fontByte & 3]) : new FontStack(fonts[fontByte & 3], fonts[(fontByte >> 2) & 3], fonts[(fontByte >> 4) & 3]);
            builder.Append(text, new TextStyle(stack, TextLayoutSizes[((fontByte >> 6) + spacingByte) % TextLayoutSizes.Length])
            {
                Brush = (styleByte & 0x80) != 0 ? new SolidBrush(new Rgba32((byte)(spacingByte * 7), (byte)(spacingByte * 13), styleByte, (byte)(spacingByte * 31))) : null,
                Decorations = (TextDecorations)(styleByte & 7),
                LetterSpacing = (spacingByte & 3) == 1 ? ((spacingByte >> 2) % 9) - 3 : 0,
                WordSpacing = (spacingByte & 3) == 2 ? ((spacingByte >> 2) % 12) - 3 : 0,
                Features = (styleByte & 8) != 0 ? [new FontFeature("kern", spacingByte & 1), new FontFeature("liga", (spacingByte >> 1) & 1)] : [],
                Hyphenator = (styleByte & 0x10) != 0 ? TextLayoutHyphenator.Value : null,
                Synthesis = (FontSynthesis)((styleByte >> 5) & 3),
                Language = TextLayoutLanguages[(spacingByte >> 5) % TextLayoutLanguages.Length],
            });
        }

        var rich = builder.Build();
        if (rich.Spans.Count == 0)
            return;

        var options = new TextLayoutOptions
        {
            MaxWidth = maxWidthByte < 192 ? maxWidthByte % 120 : double.PositiveInfinity,
            MaxHeight = maxHeightByte < 52 ? maxHeightByte % 80 : double.PositiveInfinity,
            MaxLines = maxLinesByte < 52 ? 1 + (maxLinesByte % 4) : int.MaxValue,
            Wrapping = (breaking & 1) == 0 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            WordBreak = (TextWordBreak)(((breaking >> 1) & 3) % 3),
            LineBreak = (TextLineBreak)(((breaking >> 3) & 3) % 3),
            OverflowWrap = (TextOverflowWrap)((breaking >> 5) & 1),
            LineBreakStrategy = (TextLineBreakStrategy)((breaking >> 6) & 1),
            LineHeight = (breaking & 0x80) != 0 ? 1 + (tabByte >> 3) : null,
            Hyphenation = (TextHyphenation)((layoutFlags & 3) % 3),
            Alignment = (TextAlignment)((layoutFlags >> 2) & 3),
            Direction = (TextDirection)(((layoutFlags >> 4) & 3) % 3),
            Trimming = (TextTrimming)(((layoutFlags >> 6) & 3) % 3),
            TabSize = 1 + (tabByte & 7),
            FirstLineIndent = indentByte < 52 ? (indentByte % 30) - 10 : 0,
        };

        var layout = TextLayout.Create(rich, options);
        CheckTextLayout(rich, options, layout);
        CheckShapedGlyphs(rich, options);
        CheckTextPositions(rich, layout);
        CheckMeasuredWidth(rich, options);

        using var image = new Image<Rgba32>(96, 64);
        var pen = new Pen(new SolidBrush(new Rgba32(0, 0, 0, 120)), 0.75);
        var origin = new PointD(((startOffsetByte & 15) - 8) + 0.5, ((baselineOffsetByte & 15) - 8) + 0.25);
        image.Draw(
            (layout, pen, origin, withStroke: (drawing & 1) != 0),
            static (canvas, state) =>
            {
                canvas.FillText(new Rgba32(10, 20, 30), state.layout, state.origin);
                if (state.withStroke)
                {
                    canvas.StrokeText(state.pen, state.layout, state.origin);
                }
            });

        // Along a path: lines and curves, several contours, closed or not, points on each other and far away
        var pathOptions = new TextPathOptions
        {
            StartOffset = (sbyte)startOffsetByte / 2.0,
            Alignment = (TextPathAlignment)(((drawing >> 2) & 3) % 3),
            BaselineOffset = (sbyte)baselineOffsetByte / 8.0,
            Side = (TextPathSide)((drawing >> 4) & 1),
            Overflow = (TextPathOverflow)((drawing >> 5) & 1),
        };
        image.Draw(
            (layout, pen, guide, pathOptions, withStroke: (drawing & 2) != 0),
            static (canvas, state) =>
            {
                canvas.FillText(new Rgba32(200, 20, 30, 128), state.layout, state.guide, state.pathOptions);
                if (state.withStroke)
                {
                    canvas.StrokeText(state.pen, state.layout, state.guide, state.pathOptions);
                }
            });

        var path = layout.ToPath(origin);
        FuzzAssert.Equal(layout.InkBounds.IsEmpty, path.IsEmpty, "The path of the layout is empty when its ink bounds are");
    }

    /// <summary>Checks what a layout says about itself.</summary>
    private static void CheckTextLayout(RichText text, TextLayoutOptions options, TextLayout layout)
    {
        FuzzAssert.True(layout.LineCount >= 1 && layout.Lines.Count == layout.LineCount, $"The layout has {layout.LineCount} lines and a list of {layout.Lines.Count}");
        FuzzAssert.True(double.IsFinite(layout.Width) && double.IsFinite(layout.Height) && layout.Width >= 0 && layout.Height >= 0, $"The layout is {layout.Width} by {layout.Height}");
        var ink = layout.InkBounds;
        FuzzAssert.True(ink.IsEmpty || (double.IsFinite(ink.Left) && double.IsFinite(ink.Right) && double.IsFinite(ink.Top) && double.IsFinite(ink.Bottom)), $"The ink bounds are {ink}");

        // The lines follow each other from the start of the text, and reach its end unless the layout is truncated
        var position = 0;
        var y = 0.0;
        for (var i = 0; i < layout.LineCount; i++)
        {
            var line = layout.Lines[i];
            FuzzAssert.True(line.Start == position && line.Length >= 0, $"The line {i} starts at {line.Start} and has {line.Length} characters; the line before ends at {position}");
            FuzzAssert.True(double.IsFinite(line.X) && double.IsFinite(line.Width) && line.Height > 0 && double.IsFinite(line.Baseline) && line.Y == y, $"The line {i} is at {line.X},{line.Y} ({y} expected), {line.Width} by {line.Height}, baseline {line.Baseline}");
            position += line.Length;
            y += line.Height;
        }

        FuzzAssert.True(position <= text.Text.Length && (position == text.Text.Length || layout.IsTruncated), $"The lines end at {position} of {text.Text.Length} characters and the layout is truncated: {layout.IsTruncated}");
        FuzzAssert.True(Math.Abs(y - layout.Height) <= 1e-9, $"The lines are {y} tall and the layout {layout.Height}");
        FuzzAssert.True(layout.LineCount <= options.MaxLines, $"The layout has {layout.LineCount} lines for a maximum of {options.MaxLines}");
    }

    /// <summary>Checks that a point of a line gives a character of that line, also on what the line adds (a hyphen, an ellipsis), and that the rectangles of the text are finite.</summary>
    private static void CheckTextPositions(RichText text, TextLayout layout)
    {
        for (var i = 0; i < layout.LineCount; i++)
        {
            var line = layout.Lines[i];
            for (var step = -1; step <= 9; step++)
            {
                var hit = layout.HitTest(new PointD(line.X + (line.Width * step / 8), line.Y + (line.Height / 2)));
                FuzzAssert.True(hit.LineIndex == i && hit.TextIndex >= line.Start && hit.TextIndex + hit.Length <= line.Start + line.Length, $"A point of the line {i} (from {line.Start}, {line.Length} characters) gives the {hit.Length} characters at {hit.TextIndex} of the line {hit.LineIndex}");
                FuzzAssert.True(hit.CaretIndex >= 0 && hit.CaretIndex <= text.Text.Length, $"The caret of a point is at {hit.CaretIndex} of {text.Text.Length} characters");
            }

            var caret = layout.GetCaretRectangle(line.Start);
            FuzzAssert.True(double.IsFinite(caret.X) && caret.Width == 0, $"The caret of the start of the line {i} is {caret}");
        }

        foreach (var rectangle in layout.GetSelectionRectangles(0, text.Text.Length))
        {
            FuzzAssert.True(double.IsFinite(rectangle.X) && double.IsFinite(rectangle.Width) && rectangle.Width >= 0, $"A rectangle of the selection of the text is {rectangle}");
        }
    }

    /// <summary>Checks that a text fits in the width it is measured to have: laid out again in that width, no line is cut nor trimmed.</summary>
    private static void CheckMeasuredWidth(RichText text, TextLayoutOptions options)
    {
        // With a negative spacing or indent, the start of a line can be wider than the whole of it
        if (options.FirstLineIndent < 0 || options.MaxLines != int.MaxValue || text.Spans.Any(span => span.Style.LetterSpacing < 0 || span.Style.WordSpacing < 0))
            return;

        var spans = text.SpanList.ToArray();
        var measured = TextLayoutEngine.Create(text.Text, spans, options, 1, double.PositiveInfinity, double.PositiveInfinity);
        var fitted = TextLayoutEngine.Create(text.Text, spans, options, 1, measured.Width, double.PositiveInfinity);
        FuzzAssert.False(fitted.IsTruncated, $"A text is trimmed in the width it has ({measured.Width})");
        FuzzAssert.Equal(measured.Lines.Length, fitted.Lines.Length, $"The lines of a text in the width it has ({measured.Width})");
    }

    /// <summary>
    /// Checks that keeping the glyphs of the parts of the text cut where shaping does not depend on the text on the other
    /// side gives the layout shaping each part again gives.
    /// </summary>
    private static void CheckShapedGlyphs(RichText text, TextLayoutOptions options)
    {
        var spans = text.SpanList.ToArray();
        var kept = TextLayoutEngine.Create(text.Text, spans, options, 1, options.MaxWidth, options.MaxHeight);
        var shaped = TextLayoutEngine.Create(text.Text, spans, options, 1, options.MaxWidth, options.MaxHeight, reusesShapedGlyphs: false);
        FuzzAssert.True(kept.Lines.SequenceEqual(shaped.Lines), "Keeping the glyphs of the parts of the text gives other lines than shaping them again");
        FuzzAssert.True(kept.Glyphs.SequenceEqual(shaped.Glyphs), "Keeping the glyphs of the parts of the text gives other glyphs than shaping them again");
        FuzzAssert.True(kept.Positions.SequenceEqual(shaped.Positions) && kept.Anchors.SequenceEqual(shaped.Anchors), "Keeping the glyphs of the parts of the text gives other positions than shaping them again");
        FuzzAssert.True(kept.Runs.SequenceEqual(shaped.Runs) && kept.Decorations.SequenceEqual(shaped.Decorations) && kept.Backgrounds.SequenceEqual(shaped.Backgrounds), "Keeping the glyphs of the parts of the text gives other runs or decorations than shaping them again");
        FuzzAssert.True(kept.HitBoxes.SequenceEqual(shaped.HitBoxes) && kept.CharacterBoundaries.SequenceEqual(shaped.CharacterBoundaries), "Keeping the glyphs of the parts of the text gives other hit boxes than shaping them again");
        FuzzAssert.True(kept.Width == shaped.Width && kept.Height == shaped.Height && kept.IsTruncated == shaped.IsTruncated && kept.HasMissingGlyphs == shaped.HasMissingGlyphs, "Keeping the glyphs of the parts of the text gives another size than shaping them again");
    }

    private static Font LoadFontResource(string name)
    {
        using var stream = FuzzResources.Open(typeof(ImagingFuzzTargets).Assembly, name);
        return Font.Load(stream);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextLayoutSeeds()
    {
        // Texts of the characters of the alphabet, in one to four spans, with each set of options; a long span now and then:
        // of the text after a line, only the start is shaped again for the next one
        for (var i = 0; i < 32; i++)
        {
            var random = CreateDrawingSeedBytes((uint)(3000 + i), 64);
            var guide = i % 4 == 0 ? (byte[])[] : [0, 0xF0, 0x10, 1, 0x40, 0x10, 3, 0x50, 0x30, 0x60, 0xF0, 0x70, 0x20, (byte)(i % 2 == 0 ? 4 : 1), 0x10, 0x60];
            var bytes = new List<byte>(random[..10]);
            bytes.AddRange(guide);
            var spans = 1 + (i % 4);
            for (var span = 0; span < spans; span++)
            {
                bytes.Add(0xFF);
                bytes.AddRange(random.Skip(10 + (span * 3)).Take(3).Select(value => (byte)(value & 0xFE)));
                var characters = i % 8 == 7 && span == 0 ? 200 : 4 + ((i + span) % 20);
                for (var c = 0; c < characters; c++)
                {
                    bytes.AddRange(FuzzText.Encode(TextLayoutAlphabet[((i * 31) + (span * 17) + (c * 7) + (c * c)) % TextLayoutAlphabet.Length]));
                }
            }

            yield return ($"text-{i}", [.. bytes]);
        }
    }
}
