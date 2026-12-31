using Meziantou.Framework.Pdf.TestHarness.ExternalTools;

namespace Meziantou.Framework.Pdf.InteropTests;

/// <summary>Poppler reads the files the library writes: their text, their page count and their metadata.</summary>
public sealed class PopplerInteropTests
{
    public static TheoryData<string, bool> Written => InteropDocuments.Written;

    public static TheoryData<string> ValidFixtures => InteropDocuments.ValidFixtures;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TextIsExtractedByPdftotext(bool objectStreams)
    {
        var poppler = await PopplerTool.LocateAsync(XunitCancellationToken);
        var path = InteropDocuments.Write("text", objectStreams);

        var text = await poppler.ExtractTextAsync(path, XunitCancellationToken);

        Assert.Equal(string.Join("\n\n", InteropDocuments.GetExpectedText("text")), Normalize(text));
    }

    [Theory]
    [InlineData("merged", new[] { "Hello, World", "\u03B1\u03B2\u03B3", "Hello, World" })]
    [InlineData("flattened-form", new[] { "Jane Doe", "Paris" })]
    public async Task TextOfPagesImportedOrFlattenedIsExtractedByPdftotext(string name, string[] expected)
    {
        var poppler = await PopplerTool.LocateAsync(XunitCancellationToken);
        var path = InteropDocuments.Write(name, objectStreams: false);

        var text = Normalize(await poppler.ExtractTextAsync(path, XunitCancellationToken));

        // The texts, in the order of the pages
        var position = 0;
        foreach (var part in expected)
        {
            var index = text.IndexOf(part, position, StringComparison.Ordinal);
            Assert.True(index >= 0, $"'{part}' is not in '{text}' after {position}");
            position = index + part.Length;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmbeddedFontsAreReadByPoppler(bool objectStreams)
    {
        var poppler = await PopplerTool.LocateAsync(XunitCancellationToken);
        var path = InteropDocuments.Write("fonts", objectStreams);

        var fonts = await poppler.GetFontsAsync(path, XunitCancellationToken);
        var text = await poppler.ExtractTextAsync(path, XunitCancellationToken);

        // name, type, encoding, emb, sub, uni, object, generation: each font is an embedded subset with a ToUnicode CMap
        Assert.Equal(InteropDocuments.EmbeddedFonts.Length, fonts.Count);
        Assert.All(fonts, line => Assert.Matches("^[A-Z]{6}\\+\\S+ +CID (TrueType|Type 0C) +Identity-H +yes yes yes ", line));
        var expected = InteropDocuments.GetExpectedText("fonts");
        var pages = Normalize(text).Split("\n\n");
        Assert.HasCount(expected.Length, pages);
        for (var i = 0; i < expected.Length; i++)
        {
            if (expected[i].Any(c => c is >= (char)0x0600 and <= (char)0x06FF))
            {
                // pdftotext writes the right-to-left lines in an order of its own, between directional formatting
                // characters, whether the text is a replacement text or the text of each glyph: only the characters are compared
                Assert.Equal(expected[i].Order(), pages[i].Where(c => char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format).Order());
            }
            else
            {
                Assert.Equal(expected[i], pages[i]);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Written))]
    public async Task PdfinfoReadsTheDocument(string name, bool objectStreams)
    {
        var poppler = await PopplerTool.LocateAsync(XunitCancellationToken);
        var document = InteropDocuments.Create(name);
        var path = InteropDocuments.Write(name, objectStreams);

        var info = await poppler.GetInfoAsync(path, XunitCancellationToken);

        Assert.Equal(document.Pages.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), info["Pages"]);
        if (document.Information.Title is { } title)
        {
            Assert.Equal(title, info["Title"]);
        }
    }

    [Theory]
    [MemberData(nameof(ValidFixtures))]
    public async Task TextOfTheFixturesMatchesPdftotext(string fixture)
    {
        var poppler = await PopplerTool.LocateAsync(XunitCancellationToken);
        var path = InteropDocuments.GetFixturePath(fixture);
        var document = PdfDocument.Open(File.ReadAllBytes(path));

        var expected = Normalize(await poppler.ExtractTextAsync(path, XunitCancellationToken));
        var actual = Normalize(string.Join("\n\n", document.Pages.Select(page => page.ExtractText())));

        // pdftotext writes the ligatures as their letters
        Assert.Equal(expected, actual.Replace("\uFB01", "fi", StringComparison.Ordinal).Replace("\uFB02", "fl", StringComparison.Ordinal));
    }

    /// <summary>
    /// The invisible texts, one text on each line of the clusters with their positions: single emojis and sequences,
    /// other scripts, words with a gap between them, and clusters without width.
    /// </summary>
    public static TheoryData<string, string> InvisibleTexts => new()
    {
        { "emoji", "\U0001F600\U0001F680\u2764\U0001F308" },
        { "sequences", "\U0001F44D\U0001F3FD\U0001F468\u200D\U0001F469\u200D\U0001F467\U0001F1EB\U0001F1F71\uFE0F\u20E3\u2764\uFE0F" },
        { "latin", "a\U0001F600b" },
        { "cjk", "\u65E5\u672C\U0001F600\u8A9E" },
        { "words", "The scanned page" },
        { "hebrew-words", "\u05E9\u05DC\u05D5\u05DD \u05E2\u05D5\u05DC\u05DD" },
        { "narrow", "ab\U0001F600" },
    };

    /// <summary>
    /// The invisible text is read by other readers. Some ignore the texts whose glyphs have no size, which could not be
    /// selected, searched or copied.
    /// </summary>
    [Theory]
    [MemberData(nameof(InvisibleTexts))]
    public async Task InvisibleTextIsExtractedByOtherReaders(string name, string text)
    {
        // The words are clusters of 40 points with a gap of 5, and the other texts have a cluster for each grapheme
        var isRightToLeft = text[0] is >= '\u0590' and <= '\u05FF';
        var parts = text.Contains(' ', StringComparison.Ordinal) ? text.Split(' ') : [.. GetGraphemes(text)];
        var (width, advance) = name switch
        {
            "narrow" => (0d, 0d),
            _ when text.Contains(' ', StringComparison.Ordinal) => (40d, 45d),
            _ => (16d, 16d),
        };
        var clusters = parts.Select((part, index) => new PdfTextCluster(part, (isRightToLeft ? parts.Length - 1 - index : index) * advance, 0, width)).ToArray();
        var document = new PdfDocument();
        document.Pages.Add(PdfSize.A5).CreateContentBuilder().DrawInvisibleText(clusters, name == "narrow" ? 2 : 16, PdfMatrix.CreateTranslation(40, 400));
        var directory = Path.Combine(AppContext.BaseDirectory, "InteropOutput");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "invisible-" + name + ".pdf");
        document.Save(path);

        var pdfium = await PdfiumTool.LocateAsync(XunitCancellationToken);
        var poppler = await PopplerTool.LocateAsync(XunitCancellationToken);

        Assert.Equal(text, await pdfium.ExtractTextAsync(path, 0, XunitCancellationToken));

        // (the right-to-left lines are between directional formatting characters)
        Assert.Equal(text, Normalize(await poppler.ExtractTextAsync(path, XunitCancellationToken)).Trim('\u202B', '\u202C'));
        Assert.Equal(text, PdfDocument.Open(await File.ReadAllBytesAsync(path, XunitCancellationToken)).Pages[0].ExtractText());
    }

    private static IEnumerable<string> GetGraphemes(string text)
    {
        for (var enumerator = System.Globalization.StringInfo.GetTextElementEnumerator(text); enumerator.MoveNext();)
        {
            yield return enumerator.GetTextElement();
        }
    }

    /// <summary>Removes the form feeds, the trailing whitespace of the lines and the empty lines at the end.</summary>
    private static string Normalize(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\f', '\n').Split('\n').Select(line => line.TrimEnd()).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return string.Join('\n', lines).Trim('\n');
    }
}
