using System.Globalization;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Fuzz;

/// <summary>
/// The text search finds every string taken from the text it searches, its matches have the text searched under the
/// comparison of the options and finite boxes, and it agrees with a regular expression of the same string. The redaction
/// of a text removes the glyphs of its matches.
/// </summary>
public static partial class PdfFuzzTargets
{
    private const int MaxSearchedPages = 4;

    private static string[] TextSearchTokens =>
    [
        .. PdfTokens, "BT", "ET", "Tf", "Td", "Tm", "Tj", "TJ", "T*", "'", "Tc", "Tw", "Tz", "Ts", "Tr", "cm", "q", "Q", "/F1", "(secret)", "(sec-)", "(ret)", "[(se) -200 (cret)]",
        "/ActualText", "/Span", "BDC", "EMC", "/Rotate 90", "/ToUnicode", "/Encoding", "/WinAnsiEncoding", "/Differences", "/fi", "\\351", " ", "-", "\u00AD",
    ];

    /// <summary>
    /// The input is a document. The words of the text searched, found with each set of options, are found again; each
    /// match has the text of the string under the comparison of the options, glyphs, and finite boxes whose quadrilaterals
    /// contain the rectangles; a regular expression that matches the string literally finds the same matches.
    /// </summary>
    [FuzzTarget("pdf-text-search", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetTextSearchSeeds))]
    [FuzzDictionary(nameof(TextSearchTokens))]
    internal static void TextSearch(ReadOnlySpan<byte> data)
    {
        PdfDocument document;
        int pageCount;
        try
        {
            // The objects are read when they are first used: the page tree can exceed a limit of the read options
            document = PdfDocument.Open(data.ToArray(), ReadOptions);
            pageCount = Math.Min(document.Pages.Count, MaxSearchedPages);
        }
        catch (PdfException)
        {
            return;
        }

        // The options the input gives, and the opposite ones
        foreach (var options in (PdfTextSearchOptions[])[GetTextSearchOptions(data, 0), GetTextSearchOptions(data, 0x3F)])
        {
            for (var i = 0; i < pageCount; i++)
            {
                try
                {
                    var page = document.Pages[i];
                    using var index = TextSearchIndex.Create(page, i, options);
                    CheckSearchedText(page, index.Text, options);
                    foreach (var (needle, isWord) in GetNeedles(index.Text))
                    {
                        CheckSearch(page, i, needle, isWord, options);
                    }
                }
                catch (PdfException)
                {
                }
            }
        }
    }

    /// <summary>The text searched, read from the glyphs, is the text of the layout once normalized.</summary>
    private static void CheckSearchedText(PdfPage page, string text, PdfTextSearchOptions options)
    {
        // The hyphens of the lines are left out, and a diacritic can be cut between two glyphs
        if (options.JoinHyphenatedWords || options.IgnoreDiacritics)
            return;

        var layout = page.ExtractTextLayout(new PdfTextExtractionOptions { ExpandLigatures = options.ExpandLigatures, ReadingOrder = options.ReadingOrder });
        if (layout.Lines.All(line => line.Glyphs.All(IsFinite)))
        {
            FuzzAssert.Equal(TextSearchIndex.Normalize(layout.Text, options).Trim(), text.Trim(), "The text searched is not the text of the page");
        }

        static bool IsFinite(PdfTextGlyph glyph) => double.IsFinite(glyph.Origin.X) && double.IsFinite(glyph.Origin.Y) && double.IsFinite(glyph.End.X) && double.IsFinite(glyph.End.Y)
            && double.IsFinite(glyph.Bounds.Width) && double.IsFinite(glyph.Bounds.Height) && double.IsFinite(glyph.Angle);
    }

    private static void CheckSearch(PdfPage page, int pageIndex, string needle, bool isWord, PdfTextSearchOptions options)
    {
        var matches = page.FindText(needle, options).ToList();
        foreach (var match in matches)
        {
            CheckMatch(match, pageIndex);
            if (!options.IgnoreDiacritics)
            {
                FuzzAssert.True(string.Equals(match.Text, TextSearchIndex.Normalize(needle, options), options.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal), $"The match '{match.Text}' is not the string '{needle}'");
            }
        }

        // The string is a part of the text searched that starts with a glyph: its first occurrence is found, and a word
        // between two spaces is a whole word
        if (isWord || !options.WholeWord)
        {
            FuzzAssert.True(matches.Count > 0, $"The string '{needle}' taken from the text is not found");
        }

        if (!options.IgnoreCase && !options.WholeWord)
        {
            var pattern = new Regex(Regex.Escape(TextSearchIndex.Normalize(needle, options)), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(10));
            var regexMatches = page.FindText(pattern, options).ToList();
            FuzzAssert.Equal(matches.Count, regexMatches.Count, $"The regular expression of '{needle}' does not find the same matches");
            for (var j = 0; j < matches.Count; j++)
            {
                FuzzAssert.Equal(matches[j].Text, regexMatches[j].Text, "The regular expression does not find the same text");
                FuzzAssert.Equal(matches[j].Bounds.Count, regexMatches[j].Bounds.Count, "The regular expression does not find the same boxes");
                FuzzAssert.True(regexMatches[j].GetGroup(0) is not null, "The group 0 of a match is not a match");
            }
        }
    }

    /// <summary>
    /// The input is a document. Redacting a word of the text searched redacts every match found by the search, and the
    /// glyphs of the matches, whose boxes are not empty, are no longer painted where they were.
    /// </summary>
    [FuzzTarget("pdf-text-redaction", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetTextSearchSeeds))]
    [FuzzDictionary(nameof(TextSearchTokens))]
    internal static void TextRedaction(ReadOnlySpan<byte> data)
    {
        PdfDocument document;
        string? needle = null;
        var options = GetTextSearchOptions(data, 0);
        try
        {
            document = PdfDocument.Open(data.ToArray(), ReadOptions);
            for (var i = 0; i < Math.Min(document.Pages.Count, MaxSearchedPages) && needle is null; i++)
            {
                using var index = TextSearchIndex.Create(document.Pages[i], i, options);
                needle = GetNeedles(index.Text).Select(item => item.Value).FirstOrDefault();
            }
        }
        catch (PdfException)
        {
            return;
        }

        if (needle is null || document.Pages.Count > MaxSearchedPages)
            return;

        try
        {
            var expected = document.FindText(needle, options).ToList();
            var result = document.RedactText(needle, options, new PdfRedactionOptions { FillColor = null });
            FuzzAssert.Equal(expected.Count, result.MatchCount, "The redaction does not redact the matches of the search");
            FuzzAssert.True(result.PageResults.Keys.All(key => key >= 0 && key < document.Pages.Count), "The index of a redacted page is not a page");

            var read = PdfDocument.Open(document.ToByteArray(), ReadOptions);

            // A replacement text is a glyph whose box is the union of the boxes of the glyphs it replaces
            if (data.IndexOf("ActualText"u8) >= 0)
                return;

            foreach (var group in result.Matches.GroupBy(match => match.PageIndex))
            {
                var removed = group
                    .SelectMany(match => match.Segments.SelectMany(segment => segment))
                    .Where(glyph => !string.IsNullOrWhiteSpace(glyph.Text) && glyph.Bounds.Width > 0.5 && glyph.Bounds.Height > 0.5)
                    .ToList();
                var left = read.Pages[group.Key].ExtractTextLayout(new PdfTextExtractionOptions { ExpandLigatures = options.ExpandLigatures, ReadingOrder = options.ReadingOrder }).Lines.SelectMany(line => line.Glyphs).ToList();
                foreach (var glyph in removed)
                {
                    // A glyph of the match has the same origin and box: another glyph that starts at the same origin, such
                    // as a smaller text drawn over the match that the search does not find, is not redacted
                    FuzzAssert.False(
                        left.Any(item => item.Text == glyph.Text && item.Bounds.Width > 0.5 && item.Bounds.Height > 0.5 && Math.Abs(item.Origin.X - glyph.Origin.X) < 0.001 && Math.Abs(item.Origin.Y - glyph.Origin.Y) < 0.001 && IsSameBox(item.Bounds, glyph.Bounds)),
                        string.Create(CultureInfo.InvariantCulture, $"The glyph '{glyph.Text}' of a match at {glyph.Origin} is not redacted"));
                }
            }
        }
        catch (PdfException)
        {
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("No object number", StringComparison.Ordinal))
        {
            // The document uses the last object number: the redacted content needs a new object
        }
        catch (ArgumentException ex) when (ex.ParamName == "value" && ex.Message.Contains("finite", StringComparison.Ordinal))
        {
            // A displacement of a removed glyph beyond the numbers of a file
        }
    }

    /// <summary>Compares the boxes of a glyph before and after it is written again, with the rounding of the numbers of a file.</summary>
    private static bool IsSameBox(PdfRectangle a, PdfRectangle b) => Math.Abs(a.Left - b.Left) < 0.01 && Math.Abs(a.Bottom - b.Bottom) < 0.01 && Math.Abs(a.Right - b.Right) < 0.01 && Math.Abs(a.Top - b.Top) < 0.01;

    private static void CheckMatch(PdfTextMatch match, int pageIndex)
    {
        FuzzAssert.Equal(pageIndex, match.PageIndex, "The match is not on the page searched");
        FuzzAssert.True(match.Text.Length > 0, "A match is empty");
        FuzzAssert.True(match.Glyphs.Count > 0, "A match has no glyph");
        FuzzAssert.True(match.Bounds.Count > 0, "A match has no box");
        FuzzAssert.Equal(match.Bounds.Count, match.Quadrilaterals.Count, "A match does not have a quadrilateral per rectangle");
        for (var i = 0; i < match.Bounds.Count; i++)
        {
            var bounds = match.Bounds[i];
            var quadrilateral = match.Quadrilaterals[i];
            FuzzAssert.True(double.IsFinite(bounds.Left) && double.IsFinite(bounds.Right) && double.IsFinite(bounds.Bottom) && double.IsFinite(bounds.Top), "A box of a match is not finite");
            PdfPoint[] corners = [quadrilateral.BottomLeft, quadrilateral.BottomRight, quadrilateral.TopRight, quadrilateral.TopLeft];
            FuzzAssert.True(corners.All(corner => double.IsFinite(corner.X) && double.IsFinite(corner.Y)), "A quadrilateral of a match is not finite");

            // The rectangle contains the boxes of the glyphs, the quadrilateral their boxes along the line: the rectangle of
            // the quadrilateral contains the rectangle
            var outer = quadrilateral.Bounds;
            var tolerance = 1e-6 * Math.Max(1, Math.Max(Math.Max(Math.Abs(outer.Left), Math.Abs(outer.Right)), Math.Max(Math.Abs(outer.Bottom), Math.Abs(outer.Top))));
            if (outer != new PdfRectangle(bounds.Left, bounds.Bottom, bounds.Right, bounds.Top) && double.IsFinite(tolerance))
            {
                FuzzAssert.True(
                    outer.Left <= bounds.Left + tolerance && outer.Right >= bounds.Right - tolerance && outer.Bottom <= bounds.Bottom + tolerance && outer.Top >= bounds.Top - tolerance,
                    string.Create(CultureInfo.InvariantCulture, $"The quadrilateral {outer} of the match '{match.Text}' does not contain its rectangle {bounds}"));
            }
        }
    }

    /// <summary>Gets strings to search: the words of the text searched, and a part of a word, that start with a character of a glyph.</summary>
    private static IEnumerable<(string Value, bool IsWord)> GetNeedles(string text)
    {
        var count = 0;
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (count++ >= 4)
                yield break;

            yield return (word, true);
            if (word.Length > 2 && !char.IsLowSurrogate(word[1]) && !char.IsHighSurrogate(word[^2]))
            {
                yield return (word[1..^1], false);
            }
        }
    }

    private static PdfTextSearchOptions GetTextSearchOptions(ReadOnlySpan<byte> data, int mask)
    {
        var value = (data.Length == 0 ? 0 : data[^1] ^ data.Length) ^ mask;
        return new PdfTextSearchOptions
        {
            IgnoreCase = (value & 1) != 0,
            WholeWord = (value & 2) != 0,
            IgnoreDiacritics = (value & 4) != 0,
            JoinHyphenatedWords = (value & 8) == 0,
            ExpandLigatures = (value & 16) == 0,
            ReadingOrder = (value & 32) != 0 ? PdfTextReadingOrder.Layout : PdfTextReadingOrder.Content,
        };
    }

    /// <summary>The documents of the tests: text in several fonts, on two lines, hyphenated, rotated, with ligatures and replacement texts.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetTextSearchSeeds()
    {
        foreach (var seed in GetSeeds(".pdf"))
        {
            yield return seed;
        }

        var helvetica = PdfFont.GetStandardFont(PdfStandardFont.Helvetica);
        var times = PdfFont.GetStandardFont(PdfStandardFont.TimesBold);

        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A4).CreateContentBuilder()
            .BeginText().MoveTextPosition(72, 720).SetFont(helvetica, 12).ShowText("Hello ").SetFont(times, 14).ShowText("World").EndText()
            .DrawText("The quick brown", helvetica, 12, 72, 700)
            .DrawText("fox jumps over an exam-", helvetica, 12, 72, 686)
            .DrawText("ple of R\u00E9sum\u00E9 text", helvetica, 12, 72, 672)
            .DrawText("Phone: 555-1234 cat concatenate cat_2", helvetica, 12, 72, 658);
        var rotated = document.Pages.Add(PdfSize.A4);
        rotated.Rotation = 90;
        rotated.CreateContentBuilder()
            .SaveGraphicsState().Translate(300, 300).Rotate(30).DrawText("A rotated secret line", helvetica, 20, 0, 0).RestoreGraphicsState()
            .SaveGraphicsState().Transform(new PdfMatrix(0, 1, -1, 0, 100, 100)).DrawText("Upward secret", helvetica, 12, 0, 0).RestoreGraphicsState()
            .DrawText("abcdef top", helvetica, 12, 72, 720)
            .DrawText("abcdef bottom", helvetica, 12, 72, 708);
        yield return ("text-search-builder.pdf", document.ToByteArray());

        // Hand-written content: a ligature, a replacement text, a text array, a text rise, character spacing
        var file = new PdfDocument();
        var font = file.Objects.Add(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfName.Create("Type1"),
            [PdfNames.BaseFont] = PdfName.Create("Times-Roman"),
            [PdfNames.Encoding] = new PdfDictionary { [PdfNames.Differences] = new PdfArray(PdfInteger.Get(1), PdfName.Create("fi")) },
        });
        var page = file.Pages.Add(new PdfSize(300, 300));
        page.Dictionary[PdfNames.Resources] = new PdfDictionary { [PdfNames.Font] = new PdfDictionary { [PdfName.Create("F1")] = font } };
        page.Dictionary[PdfNames.Contents] = file.Objects.Add(new PdfStream(
            new PdfDictionary(),
            "BT /F1 12 Tf 20 250 Td (of\\001ce secret) Tj 0 -20 Td [(se) -200 (cret)] TJ 0 -20 Td 5 Ts (secret) Tj 0 Ts 0 -20 Td 2 Tc (sec-) Tj 0 Tc 0 -14 Td (ret) Tj ET /Span << /ActualText (secret) >> BDC BT /F1 12 Tf 20 100 Td (xyz) Tj ET EMC"u8));
        yield return ("text-search-content.pdf", file.ToByteArray());

        // The fonts of the text: one of a graphics state, and one of a character collection without a ToUnicode CMap
        var cidFont = new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfNames.CIDFontType0,
            [PdfNames.BaseFont] = PdfName.Create("Custom"),
            [PdfNames.CIDSystemInfo] = new PdfDictionary { [PdfNames.Registry] = new PdfString("Adobe"u8.ToArray(), isHexadecimal: false), [PdfNames.Ordering] = new PdfString("Japan1"u8.ToArray(), isHexadecimal: false) },
        };
        var compositeFont = file.Objects.Add(new PdfDictionary
        {
            [PdfNames.Type] = PdfNames.Font,
            [PdfNames.Subtype] = PdfNames.Type0,
            [PdfNames.BaseFont] = PdfName.Create("Custom"),
            [PdfNames.Encoding] = PdfName.Create("Identity-H"),
            [PdfNames.DescendantFonts] = new PdfArray(file.Objects.Add(cidFont)),
        });
        page.Dictionary[PdfNames.Resources] = new PdfDictionary
        {
            [PdfNames.Font] = new PdfDictionary { [PdfName.Create("F1")] = font },
            [PdfNames.ExtGState] = new PdfDictionary { [PdfName.Create("G1")] = new PdfDictionary { [PdfNames.Font] = new PdfArray(compositeFont, PdfInteger.Get(12)) } },
        };
        page.Dictionary[PdfNames.Contents] = file.Objects.Add(new PdfStream(
            new PdfDictionary(),
            "BT /F1 -12 Tf -1 0 0 -1 20 250 Tm (secret) Tj 50 Tz [(se) -20 (cret) -300 (text)] TJ 100 Tz q /G1 gs 1 0 0 1 20 200 Tm <0022002300240CD4> Tj Q ( after) Tj ET"u8));
        yield return ("text-search-fonts.pdf", file.ToByteArray());
    }
}
