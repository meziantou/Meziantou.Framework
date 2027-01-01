using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Fonts;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Text;

namespace Meziantou.Framework.Pdf.Fuzz;

/// <summary>The text extraction gives the text that the content shows, whatever the operators that place it and the font that shows it.</summary>
public static partial class PdfFuzzTargets
{
    /// <summary>
    /// The glyphs of a run that show the characters of its text in order have these characters as their text, and the text needs
    /// no replacement; the characters that are not shown (controls, format characters) have no glyph.
    /// </summary>
    [FuzzTarget("pdf-map-glyphs", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetMapGlyphsSeeds))]
    [FuzzDictionary(nameof(InvisibleTextTokens))]
    internal static void MapGlyphs(string text)
    {
        foreach (var font in TextWrappingFonts.Value[^2..].Cast<EmbeddedPdfFont>())
        {
            var expected = text.EnumerateRunes()
                .Where(rune => !IsNotShown(rune))
                .Select(rune => (Glyph: font.Face.MapCodePoint(rune.Value), Text: rune.ToString()))
                .ToArray();
            if (text is "\u00AD")
                return;

            var mappings = font.MapGlyphs(expected.Select(mapping => new ShapedGlyph(mapping.Glyph, 0, 0)).ToArray(), text, out var inOrder);
            FuzzAssert.True(inOrder, "The text of glyphs in its order needs a replacement text");
            FuzzAssert.True(mappings.AsSpan().SequenceEqual(expected), "A glyph does not show its character");
            FuzzAssert.True(font.MapGlyphs(expected.Select(mapping => mapping.Glyph).ToArray(), text, out _).AsSpan().SequenceEqual(expected), "A glyph does not show its character in the general case");
        }

        static bool IsNotShown(Rune rune)
        {
            var isShownFormat = rune.Value is (>= 0x0600 and <= 0x0605) or 0x06DD or 0x070F or 0x0890 or 0x0891 or 0x08E2 or 0x110BD or 0x110CD;
            return Rune.IsControl(rune) || (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format && !isShownFormat) || global::Meziantou.Framework.Pdf.FontFallback.IsVariationSelector(rune.Value);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMapGlyphsSeeds()
    {
        yield return FuzzSeed.FromText("ascii", [], "Hello World");
        yield return FuzzSeed.FromText("latin", [], "Straße é");
        yield return FuzzSeed.FromText("not-shown", [], "a\u00ADb a\tb");
        yield return FuzzSeed.FromText("emoji", [], "\U0001F468\u200D\U0001F468\uFE0F");
        yield return FuzzSeed.FromText("arabic", [], "مرحبا");
    }

    /// <summary>
    /// The input is a list of runs of glyphs: the first byte of a run is its length, and each other one is a letter and
    /// whether its glyph is the one of another letter. The text of each run is extracted from the content, also when a
    /// glyph shows several characters in the document, and a page has the same content whatever the page before it.
    /// </summary>
    [FuzzTarget("pdf-glyph-runs", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetGlyphRunSeeds))]
    internal static void GlyphRuns(ReadOnlySpan<byte> data)
    {
        const int LineHeight = 20;
        const int MaxRuns = 30;

        var font = (EmbeddedPdfFont)TextWrappingFonts.Value[^1];
        var runs = new List<(PdfGlyph[] Glyphs, string Text)>();
        while (data.Length > 1 && runs.Count < MaxRuns)
        {
            var run = data.Slice(1, Math.Min(data.Length - 1, 1 + (data[0] % 90)));
            var glyphs = new PdfGlyph[run.Length];
            var text = new char[run.Length];
            for (var i = 0; i < run.Length; i++)
            {
                text[i] = (char)('a' + (run[i] % 26));
                glyphs[i] = new PdfGlyph(font.Face.MapCodePoint(run[i] >= 250 ? 'a' : text[i]), i * 6, 0);
            }

            runs.Add((glyphs, new string(text)));
            data = data[(1 + run.Length)..];
        }

        var document = new PdfDocument();
        for (var i = 0; i < 2; i++)
        {
            var builder = document.Pages.Add(new PdfSize(600, (MaxRuns + 1) * LineHeight)).CreateContentBuilder();
            for (var j = 0; j < runs.Count; j++)
            {
                builder.BeginText().SetFont(font, 10).SetTextMatrix(PdfMatrix.CreateTranslation(10, (MaxRuns - j) * LineHeight)).ShowGlyphs(runs[j].Glyphs, runs[j].Text).EndText();
            }
        }

        var expected = string.Join('\n', runs.Select(run => run.Text));
        var read = PdfDocument.Open(document.ToByteArray());
        for (var i = 0; i < 2; i++)
        {
            FuzzAssert.Equal(expected, read.Pages[i].ExtractText(), $"The text of the page {i} is not the one of its runs");
            FuzzAssert.True(read.Pages[i].GetContentData().AsSpan().SequenceEqual(document.Pages[i].GetContentData()), "The content changed when it was written");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGlyphRunSeeds()
    {
        yield return ("one", [2, 0, 1, 2]);
        yield return ("long-then-short", [89, .. Enumerable.Range(0, 90).Select(i => (byte)i), 0, 3, 1, 4, 5]);
        yield return ("another-character", [1, 1, 251, 0, 0, 2, 251, 252, 0]);
        yield return ("same-glyph-later", [0, 251, 3, 0, 1, 2, 3]);
    }

    private const int MaxLineGlyphs = 64;

    /// <summary>
    /// A line of Hebrew letters with their points, which have no width and are painted over their letters: the text is in the
    /// order it is read, whether the content paints the line from right to left or from left to right, and whether a point is
    /// painted before or after its letter. A line in the order of the display can also show the points of a letter where it
    /// starts, before it in the same string, the last one first. The first byte chooses the order of the content; each next
    /// byte is a letter, the points over it and the space after it.
    /// </summary>
    [FuzzTarget("pdf-right-to-left-order", MaxLength = MaxLineGlyphs + 1)]
    [FuzzSeedSource(nameof(GetRightToLeftOrderSeeds))]
    internal static void RightToLeftOrder(byte mode, ReadOnlySpan<byte> data)
    {
        const double FontSize = 10;
        const double LetterWidth = 6;

        var isDisplayString = (mode & 8) != 0;
        var expected = new StringBuilder();
        var letters = new List<string>();
        var x = 550d;
        foreach (var value in data[..Math.Min(data.Length, MaxLineGlyphs)])
        {
            x -= LetterWidth;
            var letter = value & 3;
            var pointCount = (value >> 2) & 3;
            expected.Append((char)('\u05D0' + letter));
            var letterCode = (char)('a' + letter);
            var letterOperators = Show(x, letterCode.ToString());
            var pointOperators = "";
            var displayString = letterCode.ToString();
            for (var i = 0; i < pointCount; i++)
            {
                // The points keep the order of the content
                var point = (value >> (4 + i)) & 1;
                expected.Append(point == 0 ? '\u05B8' : '\u05C1');
                var pointCode = (char)('e' + point);
                pointOperators += Show(x + 1 + ((value >> 4) % 5), pointCode.ToString());
                displayString = pointCode + displayString;
            }

            letters.Add(isDisplayString ? Show(x, displayString) : (mode & 2) != 0 ? pointOperators + letterOperators : letterOperators + pointOperators);
            if ((value & 0x80) != 0)
            {
                x -= 4;
                expected.Append(' ');
            }
        }

        if (isDisplayString || (mode & 1) != 0)
        {
            letters.Reverse();
        }

        // The spacing moves the pen, not the glyphs that a matrix places
        var content = FormattableString.Invariant($"BT {(!isDisplayString && (mode & 4) != 0 ? 20 : 0)} Tc /F1 {FontSize} Tf ") + string.Concat(letters) + "ET";
        var text = ExtractTextWithHebrewLetters(content);
        FuzzAssert.Equal(expected.ToString().TrimEnd(' '), text, $"The text is not in the order it is read (mode {mode & 15})");

        static string Show(double x, string codes) => FormattableString.Invariant($"1 0 0 1 {x} 700 Tm ({codes}) Tj ");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRightToLeftOrderSeeds()
    {
        byte[] letters = [0x00, 0x05, 0x9A, 0x2B, 0x7C, 0x81, 0x10, 0x3F];
        for (byte mode = 0; mode < 9; mode++)
        {
            yield return ($"mode-{mode}", [mode, .. letters]);
        }
    }

    private static string ExtractTextWithHebrewLetters(string content)
    {
        var document = new PdfDocument();
        var page = document.Pages.Add(PdfSize.Letter);
        page.CreateContentBuilder().AppendRawContent(Encoding.Latin1.GetBytes(content));
        page.Resources![PdfNames.Font] = new PdfDictionary { [PdfName.Create("F1")] = document.Objects.Add(CreateHebrewFont(document)) };
        return page.ExtractText();
    }

    /// <summary>Creates a font that shows the Hebrew letters alef to dalet for the codes a to d, and the points qamats and shin dot, which have no width, for the codes e and f.</summary>
    private static PdfDictionary CreateHebrewFont(PdfDocument document)
    {
        var toUnicode = new PdfStream();
        toUnicode.SetData("begincmap 1 begincodespacerange <00> <FF> endcodespacerange 1 beginbfrange <61> <64> <05D0> endbfrange 2 beginbfchar <65> <05B8> <66> <05C1> endbfchar endcmap"u8);
        return new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfName.Create("Type1"),
            [PdfNames.BaseFont] = PdfName.Create("Custom"),
            [PdfNames.Encoding] = PdfName.Create("WinAnsiEncoding"),
            [PdfNames.FirstChar] = PdfInteger.Get(32),
            [PdfNames.Widths] = CreateWidths(static code => code is 'e' or 'f' ? 0 : 600),
            [PdfNames.ToUnicode] = document.Objects.Add(toUnicode),
        };
    }

    private static PdfArray CreateWidths(Func<int, double> getWidth)
    {
        var widths = new PdfArray();
        for (var code = 32; code < 127; code++)
        {
            widths.Add(PdfReal.Get(getWidth(code)));
        }

        return widths;
    }

    /// <summary>
    /// The words of a line give the same text whatever the way the content shows them: the font set by <c>Tf</c> or by a
    /// graphics state, a negative font size, condensed text, a character spacing that the matrices of the glyphs cancel, and a
    /// Type 3 font drawn in another size than the font size. Each byte is a letter, and the gap after it.
    /// </summary>
    [FuzzTarget("pdf-text-gaps", MaxLength = MaxLineGlyphs)]
    [FuzzSeedSource(nameof(GetTextGapSeeds))]
    internal static void TextGaps(ReadOnlySpan<byte> data)
    {
        data = data[..Math.Min(data.Length, MaxLineGlyphs)];
        if (data.IsEmpty)
            return;

        // The gaps that are spaces are from 0.25 to 0.6 em; the others, a kerning, are at most 0.1 em on each side
        var expected = new StringBuilder();
        var array = new StringBuilder("[");
        var type3Array = new StringBuilder("[");
        var placed = new StringBuilder();
        var x = 0d;
        foreach (var value in data)
        {
            var letter = (char)('a' + (value % 26));
            var isSpace = value >= 160;
            var gap = isSpace ? 0.25 + ((value - 160) * 0.35 / 95) : ((value % 5) - 2) * 0.05;
            expected.Append(letter).Append(isSpace ? " " : "");
            array.Append(CultureInfo.InvariantCulture, $"({letter}) {-gap * 1000} ");
            type3Array.Append(CultureInfo.InvariantCulture, $"({letter}) {-gap * 5000} ");
            placed.Append(CultureInfo.InvariantCulture, $"1 0 0 1 {50 + (x * 5)} 700 Tm ({letter}) Tj ");
            x += 0.5 + gap;
        }

        var text = expected.ToString().TrimEnd(' ');
        var line = array.Append("] TJ").ToString();
        (string Name, string Content)[] contents =
        [
            ("the operator Tf", $"/F1 5 Tf 50 700 Td {line}"),
            ("the font of a graphics state", $"/G1 gs 50 700 Td {line}"),
            ("a negative font size", $"/F1 -5 Tf -1 0 0 -1 50 700 Tm {line}"),
            ("a condensed text", $"/F1 5 Tf 40 Tz 50 700 Td {line}"),
            ("a matrix that condenses the text", $"/F1 1 Tf 2 0 0 5 50 700 Tm {line}"),
            ("a character spacing", $"/F1 5 Tf 10 Tc {placed}"),
            // The displacements of TJ are thousandths of the font size, not of the em, which is 5 times larger
            ("a Type 3 font", $"/F2 1 Tf 50 700 Td {type3Array.Append("] TJ")}"),
        ];
        foreach (var (name, content) in contents)
        {
            FuzzAssert.Equal(text, Extract(content), $"The text shown with {name} is not the text of the content");
        }

        static string Extract(string content)
        {
            var document = new PdfDocument();
            var page = document.Pages.Add(PdfSize.Letter);
            page.CreateContentBuilder().AppendRawContent(Encoding.Latin1.GetBytes("BT " + content + " ET"));
            var font = document.Objects.Add(new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.Font,
                [PdfNames.Subtype] = PdfName.Create("Type1"),
                [PdfNames.BaseFont] = PdfName.Create("Custom"),
                [PdfNames.Encoding] = PdfName.Create("WinAnsiEncoding"),
                [PdfNames.FirstChar] = PdfInteger.Get(32),
                [PdfNames.Widths] = CreateWidths(static _ => 500),
            });
            var differences = PdfArray.FromNumbers(97);
            for (var letter = 'a'; letter <= 'z'; letter++)
            {
                differences.Add(PdfName.Create(letter.ToString()));
            }

            var type3 = document.Objects.Add(new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.Font,
                [PdfNames.Subtype] = PdfNames.Type3,
                [PdfNames.FontMatrix] = PdfArray.FromNumbers(1, 0, 0, 1, 0, 0),
                [PdfNames.FontBBox] = PdfArray.FromNumbers(0, -1, 3, 4),
                [PdfNames.CharProcs] = new PdfDictionary(),
                [PdfNames.Encoding] = new PdfDictionary { [PdfName.Create("Differences")] = differences },
                [PdfNames.FirstChar] = PdfInteger.Get(32),
                [PdfNames.Widths] = CreateWidths(static _ => 2.5),
            });
            page.Resources![PdfNames.Font] = new PdfDictionary { [PdfName.Create("F1")] = font, [PdfName.Create("F2")] = type3 };
            page.Resources[PdfNames.ExtGState] = new PdfDictionary { [PdfName.Create("G1")] = new PdfDictionary { [PdfNames.Font] = new PdfArray(font, PdfInteger.Get(5)) } };
            return page.ExtractText();
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextGapSeeds()
    {
        yield return ("word", [0, 1, 2, 3, 4, 130]);
        yield return ("words", [10, 11, 160, 45, 78, 255, 99, 200, 1]);
        yield return ("letters", [160, 175, 190, 205, 220, 235, 250]);
    }

    /// <summary>
    /// The codes of a font of a character collection of Adobe are its CIDs: the text of the page is the characters of these
    /// CIDs, an embedded CMap that maps each code to itself gives the same text, and redacting a character leaves the others.
    /// The first byte is the collection.
    /// </summary>
    [FuzzTarget("pdf-character-collections", MaxLength = (MaxLineGlyphs * 2) + 1)]
    [FuzzSeedSource(nameof(GetCharacterCollectionSeeds))]
    internal static void CharacterCollections(byte collection, ReadOnlySpan<byte> data)
    {
        data = data[..Math.Min(data.Length / 2 * 2, MaxLineGlyphs * 2)];
        var ordering = FuzzReader.Pick((string[])["Japan1", "GB1", "CNS1", "Korea1", "Identity", "KR"], collection);
        var cidFont = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfName.Create("CIDFontType0"),
            [PdfNames.BaseFont] = PdfName.Create("Custom"),
            [PdfNames.CIDSystemInfo] = new PdfDictionary { [PdfNames.Registry] = CreateString("Adobe"), [PdfNames.Ordering] = CreateString(ordering), [PdfName.Create("Supplement")] = PdfInteger.Get(0) },
        };

        var characters = CidCollection.TryGet(cidFont);
        FuzzAssert.Equal(ordering != "Identity", characters is not null, "The collection is not known");
        var expected = new StringBuilder();
        for (var i = 0; i < data.Length; i += 2)
        {
            var cid = (data[i] << 8) | data[i + 1];
            var character = characters?.GetText(cid);
            FuzzAssert.True(character is null || (Rune.TryGetRuneAt(character, 0, out var rune) && rune.Utf16SequenceLength == character.Length && !Rune.IsControl(rune)), $"The text of the CID {cid} is not a character");
            expected.Append(character);
        }

        var codes = Convert.ToHexString(data);
        var document = Open(PdfName.Create("Identity-H"));
        var text = document.Pages[0].ExtractText();
        FuzzAssert.Equal(RemoveWhiteSpace(expected.ToString()), RemoveWhiteSpace(text), "The text is not the characters of the CIDs");

        var cmap = new PdfStream();
        cmap.SetData("begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange 1 begincidrange <0000> <FFFF> 0 endcidrange endcmap"u8);
        FuzzAssert.Equal(text, Open(cmap).Pages[0].ExtractText(), "The embedded CMap gives another text");

        // The characters that are letters of these scripts: a match is one glyph
        if (text.FirstOrDefault(IsLetter) is not '\0' and var redacted)
        {
            var result = document.RedactText(redacted.ToString(), redactionOptions: new PdfRedactionOptions { FillColor = null });
            FuzzAssert.Equal(text.Count(c => c == redacted), result.MatchCount, "The redaction does not find the character");

            // The outline of a symbol, such as the division slash, can reach into the box of the character next to it: it is then redacted too
            FuzzAssert.Equal(GetLetters(text.Replace(redacted.ToString(), "", StringComparison.Ordinal)), GetLetters(PdfDocument.Open(document.ToByteArray()).Pages[0].ExtractText()), "The redaction does not remove the character only");
        }

        PdfDocument Open(PdfObject encoding)
        {
            var result = new PdfDocument();
            var page = result.Pages.Add(new PdfSize(2000, 200));
            page.CreateContentBuilder().AppendRawContent(Encoding.Latin1.GetBytes("BT /F1 10 Tf 50 100 Td <" + codes + "> Tj ET"));
            var font = new PdfDictionary
            {
                [PdfNames.Type] = PdfNames.Font,
                [PdfNames.Subtype] = PdfNames.Type0,
                [PdfNames.BaseFont] = PdfName.Create("Custom"),
                [PdfNames.Encoding] = encoding is PdfStream ? result.Objects.Add(encoding) : encoding,
                [PdfNames.DescendantFonts] = new PdfArray(result.Objects.Add(cidFont.CloneShallow())),
            };
            page.Resources![PdfNames.Font] = new PdfDictionary { [PdfName.Create("F1")] = result.Objects.Add(font) };
            return result;
        }

        static bool IsLetter(char c) => c is >= '\u4E00' and <= '\u9FFF' or >= '\uAC00' and <= '\uD7A3';
        static string GetLetters(string value) => string.Concat(value.Where(IsLetter));
        static PdfString CreateString(string value) => new(Encoding.Latin1.GetBytes(value), isHexadecimal: false);
        static string RemoveWhiteSpace(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c)));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCharacterCollectionSeeds()
    {
        yield return ("japanese", [0, 0x00, 0x22, 0x0C, 0xD4, 0x04, 0x65, 0x20, 0xA7]);
        yield return ("simplified-chinese", [1, 0x00, 0x22, 0x05, 0x01, 0x1E, 0x16]);
        yield return ("traditional-chinese", [2, 0x00, 0x22, 0x03, 0x00, 0x35, 0x4D]);
        yield return ("korean", [3, 0x00, 0x22, 0x08, 0x8E, 0x24, 0x75, 0x08, 0x8E]);
        yield return ("korean-9", [5, 0x00, 0x22, 0x0B, 0xBF, 0x10, 0x00]);
        yield return ("supplements", [0, 0x35, 0x8A, 0x21, 0xC6, 0x35, 0x8A]);
        yield return ("unknown", [4, 0x00, 0x22, 0x00, 0x00, 0xFF, 0xFF]);
    }

    /// <summary>
    /// The input is a list of intervals: their union, which is updated for each interval, has a wide gap when the union
    /// computed from the sorted intervals has one.
    /// </summary>
    [FuzzTarget("pdf-interval-set", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetIntervalSeeds))]
    internal static void IntervalUnion(byte gap, ReadOnlySpan<byte> data)
    {
        var minGap = Math.Max(1, gap % 16) / 2.0;
        var set = new IntervalSet(minGap);
        var intervals = new List<(double Start, double End)>();
        for (var i = 0; i + 1 < data.Length; i += 2)
        {
            var start = (data[i] - 128) / 2.0;
            var end = start + (data[i + 1] / 8.0);
            intervals.Add((start, end));
            set.Add(start, end);

            var hasGap = false;
            var last = double.PositiveInfinity;
            foreach (var interval in intervals.Order())
            {
                hasGap |= interval.Start - last >= minGap;
                last = double.IsInfinity(last) ? interval.End : Math.Max(last, interval.End);
            }

            FuzzAssert.Equal(hasGap, set.HasGap, "The gaps of the union are not those of the sorted intervals");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetIntervalSeeds()
    {
        yield return ("staircase", [2, 128, 8, 132, 8, 136, 8, 140, 8, 120, 255]);
        yield return ("bridge", [4, 128, 8, 160, 8, 131, 116]);
        yield return ("touching", [1, 128, 16, 132, 16, 124, 16, 124, 0]);
        yield return ("same-start", [1, 128, 0, 128, 40, 200, 0, 128, 255]);
    }

    /// <summary>The input is a list of ranges of codes: the value of each code is the one of the last range that contains it.</summary>
    [FuzzTarget("pdf-range-map", MaxLength = 128)]
    [FuzzSeedSource(nameof(GetRangeMapSeeds))]
    internal static void RangeMapLookup(ReadOnlySpan<byte> data)
    {
        // The codes are around the first one, the middle and the last one
        uint[] origins = [0, 0x8000_0000 - 32, uint.MaxValue - 63];
        var map = new RangeMap<int>();
        var ranges = new List<(uint Low, uint High)>();
        for (var i = 0; i + 1 < data.Length; i += 2)
        {
            var low = origins[(data[i] >> 6) % 3] + (uint)(data[i] & 63);
            var high = data[i + 1] == 255 ? uint.MaxValue : uint.Max(low, origins[(data[i + 1] >> 6) % 3] + (uint)(data[i + 1] & 63));
            map.Add(low, high, ranges.Count);
            ranges.Add((low, high));
        }

        map.Build();
        foreach (var origin in origins)
        {
            for (var i = 0u; i < 64; i++)
            {
                var code = origin + i;
                var expected = ranges.FindLastIndex(range => code >= range.Low && code <= range.High);
                var found = map.TryFind(code, out var actual, out var low);
                FuzzAssert.Equal(expected >= 0, found, "A code is not in the ranges of the map");
                if (found)
                {
                    FuzzAssert.Equal(expected, actual, "The value of a code is not the one of the last range");
                    FuzzAssert.Equal(ranges[expected].Low, low, "The first code of the range is not the one of the last range");
                }
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRangeMapSeeds()
    {
        yield return ("nested", [0, 63, 10, 20, 12, 14, 12, 12]);
        yield return ("overlapping", [0, 20, 10, 30, 5, 12, 25, 40]);
        yield return ("same", [5, 9, 5, 9, 5, 5, 9, 9]);
        yield return ("adjacent", [0, 4, 5, 9, 10, 14]);
        yield return ("last-code", [0, 255, 128, 191, 191, 255, 64, 128]);
    }

    /// <summary>
    /// The input chooses the color of a rectangle: a spot color, a tiling pattern or a shading pattern, with bytes for its
    /// numbers. The page is equivalent to the page with other names for its resources, and not to the page where the
    /// colorant, the cell, the shading or the place of the pattern changes.
    /// </summary>
    [FuzzTarget("pdf-compare-colors", MaxLength = 32)]
    [FuzzSeedSource(nameof(GetColorSeeds))]
    internal static void CompareColors(ReadOnlySpan<byte> data)
    {
        var kind = FuzzReader.ReadByte(ref data) % 3;
        var isStroke = (FuzzReader.ReadByte(ref data) & 1) != 0;
        var isInForm = (FuzzReader.ReadByte(ref data) & 1) != 0;
        var tint = FuzzReader.ReadByte(ref data) / 255.0;
        var x = FuzzReader.ReadByte(ref data);
        var expected = Create("C1", change: 0, move: 0);
        var renamed = PdfDocumentComparer.Compare(expected, Create("Other", change: 0, move: 0.25));
        FuzzAssert.True(renamed.AreEquivalent, "The names of the resources, or a move closer than the tolerance, change the page: " + renamed);
        var changed = PdfDocumentComparer.Compare(expected, Create("C1", change: 1 + (FuzzReader.ReadByte(ref data) % 100), move: 0));
        FuzzAssert.True(changed.Pages[0].Changes.HasFlag(PdfPageChangeKinds.Paths), "The change of the color is not reported: " + changed);
        if (kind != 0)
        {
            var moved = PdfDocumentComparer.Compare(expected, Create("C1", change: 0, move: 1 + FuzzReader.ReadByte(ref data)));
            FuzzAssert.True(moved.Pages[0].Changes is PdfPageChangeKinds.Paths or PdfPageChangeKinds.Shadings, "The move of the pattern is not reported: " + moved);
        }

        PdfDocument Create(string name, int change, double move)
        {
            var document = new PdfDocument();
            var page = document.Pages.Add(new PdfSize(400, 400));
            var function = new PdfDictionary
            {
                [PdfName.Create("FunctionType")] = PdfInteger.Get(2),
                [PdfName.Create("Domain")] = PdfArray.FromNumbers(0, 1),
                [PdfName.Create("C0")] = PdfArray.FromNumbers(0, 0, 0),
                [PdfName.Create("C1")] = PdfArray.FromNumbers(1, change / 100.0, tint),
                [PdfNames.N] = PdfInteger.Get(1),
            };
            var resources = new PdfDictionary();
            var matrix = PdfArray.FromNumbers(1, 0, 0, 1, x + move, 0);
            PdfObject color;
            switch (kind)
            {
                case 0:
                    color = new PdfArray(PdfName.Create("Separation"), PdfName.Create("Spot"), PdfNames.DeviceRGB, document.Objects.Add(function));
                    break;
                case 1:
                    var cell = new PdfStream();
                    cell.SetData(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"0 0 {5 + change} 5 re f")));
                    cell.Dictionary[PdfName.Create("PatternType")] = PdfInteger.Get(1);
                    cell.Dictionary[PdfName.Create("PaintType")] = PdfInteger.Get(1);
                    cell.Dictionary[PdfName.Create("TilingType")] = PdfInteger.Get(1);
                    cell.Dictionary[PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 10, 10);
                    cell.Dictionary[PdfName.Create("XStep")] = PdfInteger.Get(10);
                    cell.Dictionary[PdfName.Create("YStep")] = PdfInteger.Get(10);
                    cell.Dictionary[PdfNames.Matrix] = matrix;
                    color = cell;
                    break;
                default:
                    var shading = new PdfDictionary
                    {
                        [PdfName.Create("ShadingType")] = PdfInteger.Get(2),
                        [PdfNames.ColorSpace] = PdfNames.DeviceRGB,
                        [PdfName.Create("Coords")] = PdfArray.FromNumbers(0, 0, 100, 0),
                        [PdfName.Create("Function")] = document.Objects.Add(function),
                    };
                    color = new PdfDictionary { [PdfName.Create("PatternType")] = PdfInteger.Get(2), [PdfNames.Shading] = shading, [PdfNames.Matrix] = matrix };
                    break;
            }

            resources[kind == 0 ? PdfNames.ColorSpace : PdfNames.Pattern] = new PdfDictionary { [PdfName.Create(name)] = document.Objects.Add(color) };
            var (cs, scn) = isStroke ? ("CS", "SCN") : ("cs", "scn");
            var content = string.Create(CultureInfo.InvariantCulture, $"{(kind == 0 ? $"/{name} {cs} {tint:0.###} {scn}" : $"/Pattern {cs} /{name} {scn}")} 10 10 {x + 1} 50 re {(isStroke ? "S" : "f")}");
            if (isInForm)
            {
                var form = new PdfStream();
                form.SetData(Encoding.ASCII.GetBytes(content));
                form.Dictionary[PdfNames.Subtype] = PdfNames.Form;
                form.Dictionary[PdfNames.BBox] = PdfArray.FromNumbers(0, 0, 400, 400);
                form.Dictionary[PdfNames.Resources] = resources;
                page.Resources![PdfNames.XObject] = new PdfDictionary { [PdfName.Create("Fm")] = document.Objects.Add(form) };
                content = "/Fm Do";
            }
            else
            {
                foreach (var (key, value) in resources)
                {
                    page.Resources![key] = value;
                }
            }

            page.CreateContentBuilder().AppendRawContent(Encoding.ASCII.GetBytes(content));
            return document;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetColorSeeds()
    {
        yield return ("spot", [0, 0, 0, 128, 40, 3, 9]);
        yield return ("spot-stroke", [0, 1, 1, 255, 40, 3, 9]);
        yield return ("tiling", [1, 0, 1, 0, 60, 7, 0]);
        yield return ("tiling-stroke", [1, 1, 0, 0, 60, 7, 200]);
        yield return ("shading", [2, 0, 0, 90, 100, 99, 30]);
        yield return ("shading-stroke", [2, 1, 1, 90, 100, 0, 0]);
    }
}
