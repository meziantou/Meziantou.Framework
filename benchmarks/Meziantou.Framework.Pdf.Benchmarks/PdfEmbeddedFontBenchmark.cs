using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Pdf.Benchmarks;

/// <summary>
/// Creates and saves a report written with an embedded font: each line is shaped with the font, and the font is subset
/// when the document is saved. Noto Sans (from the fixtures of the repository) has many layout lookups; Liberation Sans
/// (a substitution font of the library) has few.
/// </summary>
[MemoryDiagnoser]
public class PdfEmbeddedFontBenchmark
{
    private const string Words = "Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. Ut enim ad minim veniam, quis nostrud exercitation ullamco laboris nisi ut aliquip ex ea commodo consequat.";

    private static readonly string Paragraphs = string.Join('\n', Enumerable.Repeat(Words + " " + Words + " " + Words, 4));

    private byte[] _fontData = null!;
    private PdfFont _font = null!;

    [Params("NotoSans", "LiberationSans")]
    public string Font { get; set; } = null!;

    [Params(1, 20)]
    public int PageCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _fontData = ReadFont(Font);
        _font = PdfFont.Load(_fontData);
    }

    internal static byte[] ReadFont(string font)
    {
        // The fonts are in the repository: the benchmarks run from its build output
        var relativePath = font switch
        {
            "NotoSans" => Path.Combine("tests", "Meziantou.Framework.Imaging.Fixtures", "fonts", "noto-sans", "NotoSans-Regular.subset.ttf"),
            "LiberationSans" => Path.Combine("src", "Meziantou.Framework.Pdf", "Rendering", "Fonts", "Substitution", "LiberationSans-Regular.woff2"),
            _ => throw new InvalidOperationException("Unknown font: " + font),
        };

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, relativePath)))
        {
            directory = directory.Parent;
        }

        if (directory is null)
            throw new InvalidOperationException("The font is not found: " + relativePath);

        return File.ReadAllBytes(Path.Combine(directory.FullName, relativePath));
    }

    [Benchmark]
    public long Create()
    {
        var document = new PdfDocument();
        var words = Words.Split(' ');
        for (var pageIndex = 0; pageIndex < PageCount; pageIndex++)
        {
            var builder = document.Pages.Add(PdfSize.A4).CreateContentBuilder();
            for (var line = 0; line < 60; line++)
            {
                builder.DrawText(string.Join(' ', words, line % 7, 12), _font, 10, 40, 800 - (line * 12.5));
            }
        }

        return Save(document);
    }

    /// <summary>Lays out paragraphs in a text box on each page with a font shared by the documents.</summary>
    [Benchmark]
    public long DrawTextBox() => DrawTextBoxes(_font);

    /// <summary>Lays out paragraphs in a text box on each page with a font loaded for the document: nothing is cached yet.</summary>
    [Benchmark]
    public long DrawTextBoxWithNewFont() => DrawTextBoxes(PdfFont.Load(_fontData));

    private long DrawTextBoxes(PdfFont font)
    {
        var document = new PdfDocument();
        for (var pageIndex = 0; pageIndex < PageCount; pageIndex++)
        {
            document.Pages.Add(PdfSize.A4).CreateContentBuilder().DrawTextBox(Paragraphs, font, 10, new PdfRectangle(40, 40, 555, 800));
        }

        return Save(document);
    }

    private static long Save(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.Length;
    }
}
