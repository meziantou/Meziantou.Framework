using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Text;

namespace Meziantou.Framework.Pdf.Fuzz;

/// <summary>The text extraction gives the text that the content shows, whatever the operators that place it and the font that shows it.</summary>
public static partial class PdfFuzzTargets
{
    private const int MaxLineGlyphs = 64;

    /// <summary>
    /// A line of Hebrew letters with their points, which have no width and are painted over their letters: the text is in the
    /// order it is read, whether the content paints the line from right to left or from left to right, and whether a point is
    /// painted before or after its letter. The first byte chooses the order of the content; each next byte is a letter, the
    /// points over it and the space after it.
    /// </summary>
    [FuzzTarget("pdf-right-to-left-order", MaxLength = MaxLineGlyphs + 1)]
    [FuzzSeedSource(nameof(GetRightToLeftOrderSeeds))]
    internal static void RightToLeftOrder(byte mode, ReadOnlySpan<byte> data)
    {
        const double FontSize = 10;
        const double LetterWidth = 6;

        var expected = new StringBuilder();
        var letters = new List<string>();
        var x = 550d;
        foreach (var value in data[..Math.Min(data.Length, MaxLineGlyphs)])
        {
            x -= LetterWidth;
            var letter = value & 3;
            var pointCount = (value >> 2) & 3;
            expected.Append((char)('\u05D0' + letter));
            var letterOperators = Show(x, (char)('a' + letter));
            var pointOperators = "";
            for (var i = 0; i < pointCount; i++)
            {
                // The points keep the order of the content
                var point = (value >> (4 + i)) & 1;
                expected.Append(point == 0 ? '\u05B8' : '\u05C1');
                pointOperators += Show(x + 1 + ((value >> 4) % 5), (char)('e' + point));
            }

            letters.Add((mode & 2) != 0 ? pointOperators + letterOperators : letterOperators + pointOperators);
            if ((value & 0x80) != 0)
            {
                x -= 4;
                expected.Append(' ');
            }
        }

        if ((mode & 1) != 0)
        {
            letters.Reverse();
        }

        // The spacing moves the pen, not the glyphs that a matrix places
        var content = FormattableString.Invariant($"BT {((mode & 4) != 0 ? 20 : 0)} Tc /F1 {FontSize} Tf ") + string.Concat(letters) + "ET";
        var text = ExtractTextWithHebrewLetters(content);
        FuzzAssert.Equal(expected.ToString().TrimEnd(' '), text, $"The text is not in the order it is read (mode {mode & 7})");

        static string Show(double x, char code) => FormattableString.Invariant($"1 0 0 1 {x} 700 Tm ({code}) Tj ");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRightToLeftOrderSeeds()
    {
        byte[] letters = [0x00, 0x05, 0x9A, 0x2B, 0x7C, 0x81, 0x10, 0x3F];
        for (byte mode = 0; mode < 8; mode++)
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
        var ordering = FuzzReader.Pick((string[])["Japan1", "GB1", "CNS1", "Korea1", "Identity"], collection);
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
            FuzzAssert.True(character is null || (character.Length == 1 && !char.IsSurrogate(character[0]) && !char.IsControl(character[0])), $"The text of the CID {cid} is not a character");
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
}
