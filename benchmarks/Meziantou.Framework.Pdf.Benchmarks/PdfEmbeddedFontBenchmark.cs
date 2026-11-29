using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Pdf.Benchmarks;

/// <summary>
/// Creates and saves a report written with an embedded font (Noto Sans, from the fixtures of the repository): each line is
/// shaped with the font, and the font is subset when the document is saved.
/// </summary>
[MemoryDiagnoser]
public class PdfEmbeddedFontBenchmark
{
    private const string Words = "Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. Ut enim ad minim veniam, quis nostrud exercitation ullamco laboris nisi ut aliquip ex ea commodo consequat.";

    private PdfFont _font = null!;

    [Params(1, 20)]
    public int PageCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        // The fixtures are in the repository: the benchmarks run from its build output
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "tests", "Meziantou.Framework.Imaging.Fixtures", "fonts", "noto-sans", "NotoSans-Regular.subset.ttf")))
        {
            directory = directory.Parent;
        }

        if (directory is null)
            throw new InvalidOperationException("The font of the fixtures is not found");

        _font = PdfFont.Load(File.ReadAllBytes(Path.Combine(directory.FullName, "tests", "Meziantou.Framework.Imaging.Fixtures", "fonts", "noto-sans", "NotoSans-Regular.subset.ttf")));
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

        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.Length;
    }
}
