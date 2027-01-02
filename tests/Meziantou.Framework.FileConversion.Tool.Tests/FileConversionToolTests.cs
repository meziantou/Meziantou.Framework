using System.Buffers.Binary;
using System.IO.Compression;
using Meziantou.Framework.Email;
using Meziantou.Framework.Email.Mapi;
using Meziantou.Framework.Email.Storage;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf;

namespace Meziantou.Framework.FileConversionTool.Tests;

public sealed class FileConversionToolTests(ITestOutputHelper testOutputHelper)
{
    private async Task<(int ExitCode, ConsoleHelper Console)> RunAsync(params string[] args)
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(args, console.ConfigureConsole);
        return (exitCode, console);
    }

    private static async Task<FullPath> WriteFileAsync(TemporaryDirectory temp, string name, byte[] content)
    {
        var path = temp.GetFullPath(name);
        path.CreateParentDirectory();
        await File.WriteAllBytesAsync(path, content, XunitCancellationToken);
        return path;
    }

    private static ImageInfo Identify(FullPath path) => Image.Identify(File.ReadAllBytes(path));

    /// <summary>Reads the entries of an archive of any format: the content of the files as text, null for the directories, and "-> target" for the links.</summary>
    private static Dictionary<string, string?> ReadArchive(FullPath path, string? password = null)
    {
        using var archive = Compression.ArchiveFile.Open(path, new Compression.ArchiveReaderOptions { Password = password });
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var entry in archive.Entries)
        {
            if (entry.IsDirectory)
            {
                result.Add(entry.FullName.TrimEnd('/'), null);
            }
            else if (entry.LinkTarget is { } target)
            {
                result.Add(entry.FullName, "-> " + target);
            }
            else
            {
                using var stream = entry.Open();
                using var reader = new StreamReader(stream);
                result.Add(entry.FullName, reader.ReadToEnd());
            }
        }

        return result;
    }

    [Fact]
    public async Task PngToJpeg_NextToTheInput()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "photo.png", TestFiles.CreateImage(30, 20, ImageFormat.Png));

        var (exitCode, console) = await RunAsync(input, "--output-format", "jpg");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        var info = Identify(temp.GetFullPath("photo.jpg"));
        Assert.Equal(ImageFormat.Jpeg, info.Format);
        Assert.Equal(new Size(30, 20), info.Size);
    }

    [Fact]
    public async Task JpegQuality_ChangesTheSize()
    {
        await using var temp = TemporaryDirectory.Create();
        using (var image = new Image<Rgba32>(64, 64))
        {
            for (var y = 0; y < 64; y++)
            {
                for (var x = 0; x < 64; x++)
                {
                    image.Frames[0][x, y] = new Rgba32((byte)(x * 4), (byte)(y * 4), (byte)((x * y) % 256));
                }
            }

            image.Save(temp.GetFullPath("gradient.png"));
        }

        var input = temp.GetFullPath("gradient.png");
        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("low.jpg"), "--jpeg-quality", "10")).ExitCode);
        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("high.jpg"), "--jpeg-quality", "100")).ExitCode);

        Assert.True(new FileInfo(temp.GetFullPath("low.jpg")).Length < new FileInfo(temp.GetFullPath("high.jpg")).Length);
    }

    [Fact]
    public async Task TransparentPngToJpeg_UsesTheBackground()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "transparent.png", TestFiles.CreateImage(4, 4, ImageFormat.Png, new Rgba32(0, 0, 0, 0)));

        var (exitCode, _) = await RunAsync(input, "-o", temp.GetFullPath("out.jpg"), "--background", "#00ff00");

        Assert.Equal(0, exitCode);
        using var image = Image.Load(temp.GetFullPath("out.jpg"));
        using var rgba = image.CloneAs<Rgba32>();
        var pixel = rgba.Frames[0][1, 1];
        Assert.True(pixel.G > 200 && pixel.R < 50 && pixel.B < 50);
    }

    [Fact]
    public async Task PngToAvif_WithOptions()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "image.png", TestFiles.CreateImage(16, 16, ImageFormat.Png));

        var (exitCode, _) = await RunAsync(input, "-o", "{dir}/converted/{name}.{ext}", "--output-format", "avif", "--avif-quality", "50", "--avif-effort", "0");

        Assert.Equal(0, exitCode);
        Assert.Equal(ImageFormat.Avif, Identify(temp.GetFullPath("converted/image.avif")).Format);
    }

    [Fact]
    public async Task PngEffort_ChangesTheSize()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "image.bmp", TestFiles.CreateImage(64, 64, ImageFormat.Bmp));

        var (fastestExitCode, _) = await RunAsync(input, "-o", "{dir}/fastest/{name}.{ext}", "--output-format", "png", "--png-effort", "0");
        var (smallestExitCode, _) = await RunAsync(input, "-o", "{dir}/smallest/{name}.{ext}", "--output-format", "png", "--png-effort", "9");
        var (invalidExitCode, _) = await RunAsync(input, "-o", "{dir}/invalid/{name}.{ext}", "--output-format", "png", "--png-effort", "10");

        Assert.Equal(0, fastestExitCode);
        Assert.Equal(0, smallestExitCode);
        Assert.NotEqual(0, invalidExitCode);
        Assert.True(new FileInfo(temp.GetFullPath("smallest/image.png")).Length < new FileInfo(temp.GetFullPath("fastest/image.png")).Length);
    }

    [Fact]
    public async Task MaxWidth_ShrinksKeepingTheAspectRatio()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "large.png", TestFiles.CreateImage(200, 100, ImageFormat.Png));

        var (exitCode, _) = await RunAsync(input, "-o", temp.GetFullPath("small.webp"), "--max-width", "50");

        Assert.Equal(0, exitCode);
        Assert.Equal(new Size(50, 25), Identify(temp.GetFullPath("small.webp")).Size);
    }

    [Fact]
    public async Task PdfToPng_OneFilePerPage()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "doc.pdf", TestFiles.CreatePdf(12));

        var (exitCode, console) = await RunAsync(input, "--output-format", "png", "--dpi", "36");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        Assert.True(File.Exists(temp.GetFullPath("doc-01.png")));
        Assert.True(File.Exists(temp.GetFullPath("doc-12.png")));

        // A5 at 36 DPI
        Assert.Equal(new Size(209, 297), Identify(temp.GetFullPath("doc-01.png")).Size);
    }

    [Fact]
    public async Task PdfToPng_TemplateAndPages()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "doc.pdf", TestFiles.CreatePdf(5));

        var (exitCode, _) = await RunAsync(input, "-o", temp.GetFullPath("out/page-{page:000}-of-{count}.png"), "--pages", "2-3,5", "--dpi", "20");

        Assert.Equal(0, exitCode);
        var files = Directory.GetFiles(temp.GetFullPath("out")).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(["page-002-of-5.png", "page-003-of-5.png", "page-005-of-5.png"], files);
    }

    [Fact]
    public async Task ImagesToPdf_NaturalOrderAndJpegPassthrough()
    {
        await using var temp = TemporaryDirectory.Create();
        var jpeg = TestFiles.CreateImage(96, 48, ImageFormat.Jpeg);
        await WriteFileAsync(temp, "scans/page10.jpg", jpeg);
        await WriteFileAsync(temp, "scans/page2.png", TestFiles.CreateImage(48, 96, ImageFormat.Png));
        await WriteFileAsync(temp, "scans/page1.jpg", jpeg);

        var (exitCode, console) = await RunAsync(temp.GetFullPath("scans") + "/*.*", "-o", temp.GetFullPath("book.pdf"));

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("book.pdf")));
        Assert.HasCount(3, document.Pages);

        // page1, page2, page10: the size of each page is the size of its image at 96 DPI
        Assert.Equal(72, document.Pages[0].MediaBox.Width, 0.01);
        Assert.Equal(36, document.Pages[1].MediaBox.Width, 0.01);
        Assert.Equal(72, document.Pages[2].MediaBox.Width, 0.01);

        // The JPEG file is embedded as it is
        var embedded = document.Pages[0].GetImages().Single();
        Assert.Equal(jpeg, embedded.EncodedData.ToArray());
    }

    [Fact]
    public async Task ImagesToPdf_FixedPageSize()
    {
        await using var temp = TemporaryDirectory.Create();
        var portrait = await WriteFileAsync(temp, "a.png", TestFiles.CreateImage(10, 20, ImageFormat.Png));
        var landscape = await WriteFileAsync(temp, "b.png", TestFiles.CreateImage(20, 10, ImageFormat.Png));

        var (exitCode, _) = await RunAsync(portrait, landscape, "-o", temp.GetFullPath("out.pdf"), "--page-size", "A4", "--page-margin", "10");

        Assert.Equal(0, exitCode);
        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf")));
        Assert.Equal(PdfSize.A4.Width, document.Pages[0].MediaBox.Width, 0.01);
        Assert.Equal(PdfSize.A4.Height, document.Pages[1].MediaBox.Width, 0.01);
    }

    [Fact]
    public async Task PdfMerge_ImportsThePages()
    {
        await using var temp = TemporaryDirectory.Create();
        var first = await WriteFileAsync(temp, "a.pdf", TestFiles.CreatePdf(2));
        var second = await WriteFileAsync(temp, "b.pdf", TestFiles.CreatePdf(3));

        var (exitCode, _) = await RunAsync(first, second, "-o", temp.GetFullPath("merged.pdf"), "--pages", "1-2");

        Assert.Equal(0, exitCode);
        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("merged.pdf")));
        Assert.HasCount(4, document.Pages);
        Assert.Equal(PdfSize.A5.Width, document.Pages[0].MediaBox.Width, 0.01);
    }

    [Fact]
    public async Task PerPage_SplitsAPdf()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "doc.pdf", TestFiles.CreatePdf(3));

        var (exitCode, console) = await RunAsync(input, "--output-format", "pdf", "--per-page", "--pages", "2-");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        Assert.False(File.Exists(temp.GetFullPath("doc-1.pdf")));
        Assert.HasCount(1, PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("doc-2.pdf"))).Pages);
        var last = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("doc-3.pdf")));
        Assert.HasCount(1, last.Pages);

        // The third page of the input: its rectangle is 2 points wider than the one of the first page
        Assert.Contains("102 100 re", System.Text.Encoding.ASCII.GetString(last.Pages[0].GetContentData()));
    }

    [Fact]
    public async Task PdfConformance_SavesAPdfA()
    {
        await using var temp = TemporaryDirectory.Create();
        var image = await WriteFileAsync(temp, "a.png", TestFiles.CreateImage(20, 10, ImageFormat.Png));
        var pdf = await WriteFileAsync(temp, "b.pdf", TestFiles.CreatePdf(1));

        var (exitCode, console) = await RunAsync(image, pdf, "-o", temp.GetFullPath("out.pdf"), "--pdf-conformance", "PdfA2B", "--pdf-linearize");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        var bytes = File.ReadAllBytes(temp.GetFullPath("out.pdf"));
        var text = System.Text.Encoding.Latin1.GetString(bytes);
        Assert.Contains("pdfaid:part", text);
        Assert.Contains("/Linearized", text[..1024]);
        Assert.HasCount(2, PdfDocument.Open(bytes).Pages);
    }

    [Fact]
    public async Task PdfOutputPassword_EncryptsTheOutput()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "doc.pdf", TestFiles.CreatePdf(1));

        var (exitCode, _) = await RunAsync(input, "-o", temp.GetFullPath("out.pdf"), "--pdf-output-password", "user", "--pdf-owner-password", "owner", "--pdf-permissions", "Print, CopyContent");

        Assert.Equal(0, exitCode);
        var bytes = File.ReadAllBytes(temp.GetFullPath("out.pdf"));
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(bytes));
        var document = PdfDocument.Open(bytes, new PdfReadOptions { Password = "user" });
        Assert.True(document.IsEncrypted);
        Assert.Equal(PdfPermissions.Print | PdfPermissions.CopyContent, document.Permissions);
        Assert.Equal(PdfPermissions.All, PdfDocument.Open(bytes, new PdfReadOptions { Password = "owner" }).Permissions);
    }

    [Fact]
    public async Task PdfOwnerPassword_OpensWithoutAPassword()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "doc.pdf", TestFiles.CreatePdf(1));

        var (exitCode, _) = await RunAsync(input, "-o", temp.GetFullPath("out.pdf"), "--pdf-owner-password", "owner", "--pdf-permissions", "none");

        Assert.Equal(0, exitCode);
        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf")));
        Assert.True(document.IsEncrypted);
        Assert.Equal(PdfPermissions.None, document.Permissions);
    }

    [Fact]
    public async Task PdfMaxImageDpi_ResamplesTheImages()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "a.png", TestFiles.CreateImage(400, 400, ImageFormat.Png));

        // 400 pixels on a page of 2 inches: 200 DPI
        var (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("out.pdf"), "--page-size", "2x2in", "--pdf-max-image-dpi", "100", "--pdf-optimize");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        var image = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf"))).Pages[0].GetImages().Single();
        Assert.InRange(image.Width, 150, 250);
    }

    [Fact]
    public async Task PdfFlattenForms_KeepsTheValues()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "form.pdf", TestFiles.CreatePdfForm("Hello form"));

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("plain.pdf"))).ExitCode);
        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("flat.pdf"), "--pdf-flatten-forms")).ExitCode);

        Assert.DoesNotContain("Hello form", PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("plain.pdf"))).Pages[0].ExtractText());
        Assert.Contains("Hello form", PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("flat.pdf"))).Pages[0].ExtractText());
    }

    [Theory]
    [InlineData("--pdf-conformance PdfA2U --pdf-output-password x", "PDF/A does not allow encryption")]
    [InlineData("--pdf-linearize --pdf-owner-password x", "cannot be encrypted")]
    [InlineData("--pdf-output-password x --pdf-permissions Print", "--pdf-owner-password")]
    [InlineData("--pdf-output-intent missing.icc", "--pdf-conformance")]
    [InlineData("--pdf-owner-password x --pdf-permissions Print,4", "'4' is not valid")]
    public async Task Error_InvalidPdfOutputOptions(string options, string expectedError)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "doc.pdf", TestFiles.CreatePdf(1));

        var (exitCode, console) = await RunAsync([input, "-o", temp.GetFullPath("out.pdf"), .. options.Split(' ')]);

        Assert.NotEqual(0, exitCode);
        Assert.Contains(expectedError, console.Error);
        Assert.False(File.Exists(temp.GetFullPath("out.pdf")));
    }

    [Theory]
    [InlineData("All", PdfPermissions.All)]
    [InlineData("none", PdfPermissions.None)]
    [InlineData("print,PrintHighQuality", PdfPermissions.Print | PdfPermissions.PrintHighQuality)]
    public void ParsePermissions(string value, PdfPermissions expected)
    {
        Assert.Equal(expected, Program.ParsePermissions(value));
    }

    [Fact]
    public async Task PerInput_OneOutputPerInput()
    {
        await using var temp = TemporaryDirectory.Create();
        var first = await WriteFileAsync(temp, "a.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));
        var second = await WriteFileAsync(temp, "b.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));

        var (exitCode, _) = await RunAsync(first, second, "--output-format", "pdf", "--per-input");

        Assert.Equal(0, exitCode);
        Assert.True(File.Exists(temp.GetFullPath("a.pdf")));
        Assert.True(File.Exists(temp.GetFullPath("b.pdf")));
    }

    [Fact]
    public async Task ImagesToTiff_MultiPage()
    {
        await using var temp = TemporaryDirectory.Create();
        var first = await WriteFileAsync(temp, "a.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));
        var second = await WriteFileAsync(temp, "b.png", TestFiles.CreateImage(20, 10, ImageFormat.Png));

        Assert.Equal(0, (await RunAsync(first, second, "-o", temp.GetFullPath("pages.tiff"))).ExitCode);
        using (var collection = ImageCollection.Load(temp.GetFullPath("pages.tiff")))
        {
            Assert.HasCount(2, collection.Entries);
        }

        // Each page of a multi-page TIFF file is an image
        Assert.Equal(0, (await RunAsync(temp.GetFullPath("pages.tiff"), "--output-format", "png")).ExitCode);
        Assert.Equal(new Size(20, 10), Identify(temp.GetFullPath("pages-2.png")).Size);
    }

    [Fact]
    public async Task ImagesToCbz_AndBackToPdf()
    {
        await using var temp = TemporaryDirectory.Create();
        var jpeg = TestFiles.CreateImage(30, 40, ImageFormat.Jpeg);
        await WriteFileAsync(temp, "in/1.jpg", jpeg);
        await WriteFileAsync(temp, "in/2.bmp", TestFiles.CreateImage(30, 40, ImageFormat.Bmp));

        Assert.Equal(0, (await RunAsync(temp.GetFullPath("in") + "/*", "-o", temp.GetFullPath("comic.cbz"))).ExitCode);
        using (var archive = ZipFile.OpenRead(temp.GetFullPath("comic.cbz")))
        {
            Assert.Equal(["0001.jpg", "0002.png"], archive.Entries.Select(entry => entry.FullName).ToArray());

            // The JPEG file is copied as it is, the BMP file is written as PNG
            using var stream = archive.Entries[0].Open();
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            Assert.Equal(jpeg, copy.ToArray());
        }

        Assert.Equal(0, (await RunAsync(temp.GetFullPath("comic.cbz"), "--output-format", "pdf")).ExitCode);
        Assert.HasCount(2, PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("comic.pdf"))).Pages);
    }

    [Fact]
    public async Task ComicImageFormat_ConvertsThePages()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "a.png", TestFiles.CreateImage(30, 40, ImageFormat.Png));

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("a.cbz"), "--comic-image-format", "webp")).ExitCode);

        using var archive = ZipFile.OpenRead(temp.GetFullPath("a.cbz"));
        Assert.Equal("0001.webp", archive.Entries.Single().FullName);
    }

    [Fact]
    public async Task ImageEpubToCbz_CopiesTheImages()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "comic.epub", TestFiles.CreateImageEpub());

        var (exitCode, console) = await RunAsync(input, "--output-format", "cbz");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        using var archive = ZipFile.OpenRead(temp.GetFullPath("comic.cbz"));
        Assert.Equal(["0001.png", "0002.png", "0003.png"], archive.Entries.Select(entry => entry.FullName).ToArray());
    }

    [Fact]
    public async Task ImageEpubToPdf_OnePagePerImage()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "comic.epub", TestFiles.CreateImageEpub());

        Assert.Equal(0, (await RunAsync(input, "--output-format", "pdf")).ExitCode);

        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("comic.pdf")));
        Assert.HasCount(3, document.Pages);
        Assert.Equal("Test book", document.Information.Title);
        Assert.Equal("Test author", document.Information.Author);
    }

    [Fact]
    public async Task TextEpubToPdf_RendersTheText()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "book.epub", TestFiles.CreateTextEpub());

        var (exitCode, console) = await RunAsync(input, "--output-format", "pdf", "--layout-page-size", "A6x", "--dpi", "50");
        Assert.Equal(1, exitCode);
        Assert.Contains("A6x", console.Error);

        (exitCode, console) = await RunAsync(input, "--output-format", "pdf", "--layout-font-size", "14");
        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);

        // Each document of the reading order starts a page
        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("book.pdf")));
        Assert.HasCount(2, document.Pages);
        Assert.Equal(PdfSize.A5.Width, document.Pages[0].MediaBox.Width, 0.5);
        Assert.Contains("Chapter one", document.Pages[0].ExtractText());
        Assert.Contains("second chapter", document.Pages[1].ExtractText());
    }

    [Fact]
    public async Task TextEpubToPng_RendersThePages()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "book.epub", TestFiles.CreateTextEpub());

        var (exitCode, _) = await RunAsync(input, "--output-format", "png", "--dpi", "48");

        Assert.Equal(0, exitCode);

        // The number of pages is not known before the rendering: the numbers have 4 digits
        Assert.Equal(new Size(280, 397), Identify(temp.GetFullPath("book-0001.png")).Size);
        Assert.True(File.Exists(temp.GetFullPath("book-0002.png")));
    }

    [Fact]
    public async Task TextEpub_ImagesModeFails()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "book.epub", TestFiles.CreateTextEpub());

        var (exitCode, console) = await RunAsync(input, "--output-format", "cbz", "--epub-mode", "images");

        Assert.Equal(1, exitCode);
        Assert.Contains("--epub-mode render", console.Error);
    }

    [Fact]
    public async Task MobiToPdf_RendersTheText()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "book.mobi", TestFiles.CreateTextMobi());

        var (exitCode, console) = await RunAsync(input, "--output-format", "pdf");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);

        // The cover, which the text does not show, then a page per chapter: the page break of the book starts a page
        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("book.pdf")));
        Assert.HasCount(3, document.Pages);
        Assert.Equal("Test book", document.Information.Title);
        Assert.Equal("Test author", document.Information.Author);
        Assert.Equal(PdfSize.A5.Width, document.Pages[1].MediaBox.Width, 0.5);
        Assert.Contains("Chapter one", document.Pages[1].ExtractText());
        Assert.Contains("second chapter", document.Pages[2].ExtractText());
    }

    [Fact]
    public async Task MobiToCbz_CopiesTheCover()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "book.mobi", TestFiles.CreateTextMobi(TestFiles.MobiCompression.HuffCdic, utf8: false, trailingEntries: true));

        var (exitCode, console) = await RunAsync(input, "--output-format", "cbz", "--dpi", "30");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        using var archive = ZipFile.OpenRead(temp.GetFullPath("book.cbz"));
        Assert.Equal(["0001.jpg", "0002.png", "0003.png"], archive.Entries.Select(entry => entry.FullName).ToArray());
    }

    [Theory]
    [InlineData(6)]
    [InlineData(8)]
    public async Task Mobi_WithDrmFails(int fileVersion)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "book.azw", TestFiles.CreateMobi("<p>Text</p>", encryption: 2, fileVersion: (uint)fileVersion));

        var (exitCode, console) = await RunAsync(input, "--output-format", "pdf");

        Assert.Equal(1, exitCode);
        Assert.Contains("DRM", console.Error);
    }

    [Theory]
    [InlineData(1, true, false)]
    [InlineData(2, true, true)]
    [InlineData(2, false, false)]
    [InlineData(17480, true, true)]
    [InlineData(17480, false, false)]
    public void MobiBook_ReadText(int compression, bool utf8, bool trailingEntries)
    {
        // Several records, and characters of several bytes, which the records can split
        var html = "<html><body>" + string.Concat(Enumerable.Range(0, 800).Select(i => string.Create(CultureInfo.InvariantCulture, $"<p>Paragraph {i}: the café costs 3 €.</p>"))) + "</body></html>";
        var data = TestFiles.CreateMobi(html, compression: (TestFiles.MobiCompression)compression, utf8: utf8, title: "Café", trailingEntries: trailingEntries);

        var book = Mobi.MobiBook.Read(data);

        var encoding = utf8 ? Encoding.UTF8 : CodePagesEncodingProvider.Instance.GetEncoding(1252)!;
        Assert.Equal(html, encoding.GetString(book.ReadText(book.Mobi6!)));
        Assert.Equal("Café", book.Title);
        Assert.Equal("Test author", book.Author);
        Assert.Equal(utf8 ? "utf-8" : "windows-1252", book.Mobi6!.EncodingName);
    }

    [Fact]
    public void MobiHtml_Convert()
    {
        var text = """<html><head><guide><reference type="toc" filepos=5 /></guide></head><body><p>Hello <a filepos="0000000125">link</a></p><img recindex='3' hirecindex="4" alt=""><mbp:pagebreak/><p>End</p></body></html>"""u8;

        var html = Encoding.UTF8.GetString(Mobi.MobiHtml.Convert(text, isUtf8: true, out var images));

        Assert.Equal([3], images.ToArray());
        Assert.Contains("""<img src="https://mobi.invalid/images/3" recindex='3'""", html);
        Assert.Contains("""<div style="break-before: page"></div><p>End</p>""", html);
        Assert.Contains("""<a href="#filepos125">link</a>""", html);

        // A position inside a tag goes before the tag, and a position in the head goes to the start of the body
        Assert.Contains("""<a id="filepos125"></a><img""", html);
        Assert.Contains("""<body><a id="filepos5"></a><p>""", html);
    }

    [Theory]
    [InlineData("book.azw3", 2, false)]
    [InlineData("book.mobi", 17480, true)]
    public async Task Kf8ToPdf_RendersTheDocuments(string fileName, int compression, bool trailingEntries)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, fileName, TestFiles.CreateTextKf8(compression: (TestFiles.MobiCompression)compression, trailingEntries: trailingEntries));

        var (exitCode, console) = await RunAsync(input, "--output-format", "pdf");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);

        // The cover, which the documents do not show, then a page per document
        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("book.pdf")));
        Assert.HasCount(3, document.Pages);
        Assert.Equal("Test book", document.Information.Title);
        Assert.Equal("Test author", document.Information.Author);
        Assert.Equal(PdfSize.A5.Width, document.Pages[1].MediaBox.Width, 0.5);
        Assert.Contains("Chapter one", document.Pages[1].ExtractText());
        Assert.Contains("second chapter", document.Pages[2].ExtractText());
    }

    [Fact]
    public async Task Kf8ComicToCbz_CopiesTheImages()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "comic.azw3", TestFiles.CreateComicKf8());

        var (exitCode, console) = await RunAsync(input, "--output-format", "cbz");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);

        // The cover is the first document
        using var archive = ZipFile.OpenRead(temp.GetFullPath("comic.cbz"));
        Assert.Equal(["0001.png", "0002.png", "0003.png"], archive.Entries.Select(entry => entry.FullName).ToArray());
    }

    [Theory]
    [InlineData(false, "KF8 version")]
    [InlineData(true, "MOBI 6 version")]
    public async Task JointMobi_ReadsTheKf8Version(bool corruptKf8, string expectedText)
    {
        await using var temp = TemporaryDirectory.Create();
        var data = TestFiles.CreateKf8([TestFiles.CreateKf8Xhtml("<p>The KF8 version of the book.</p>")], mobi6Html: "<html><body><p>The MOBI 6 version of the book.</p></body></html>", corruptFdst: corruptKf8);
        var input = await WriteFileAsync(temp, "book.mobi", data);

        var (exitCode, console) = await RunAsync(input, "--output-format", "pdf");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("book.pdf")));
        Assert.Contains(expectedText, string.Concat(document.Pages.Select(page => page.ExtractText())));
    }

    [Fact]
    public void Kf8Content_Read()
    {
        var book = Mobi.MobiBook.Read(TestFiles.CreateTextKf8(mobi6Html: "<p>MOBI 6</p>"));

        var content = Mobi.Kf8Content.Read(book, book.Kf8!);

        Assert.HasCount(2, content.Parts);
        Assert.Equal([true, true], content.PartsAreXml.ToArray());
        Assert.Null(content.ImagePages);
        Assert.Equal([1], content.ResourceIndexes.ToArray());
        Assert.Equal("h1 { color: #036 }", Encoding.UTF8.GetString(content.Flows[1]));

        // The links go to the closest element with an id, in the other document
        var first = Encoding.UTF8.GetString(content.Parts[0]);
        Assert.Contains("""<a href="https://mobi.invalid/parts/1.xhtml#chapter2">Go to chapter two</a>""", first);
        Assert.Contains("""<link rel="stylesheet" type="text/css" href="https://mobi.invalid/flows/1.css"/>""", first);
        Assert.Contains("""<img src="https://mobi.invalid/images/1" alt=""/>""", first);
        Assert.Equal(TestFiles.CreateKf8Xhtml("""<h1 id="chapter2">Chapter two</h1><p>The second chapter of the book.</p>""").Replace("kindle:flow:0001?mime=text/css", "https://mobi.invalid/flows/1.css", StringComparison.Ordinal), Encoding.UTF8.GetString(content.Parts[1]));
    }

    [Fact]
    public void Kf8Content_InlinesTheSvgImages()
    {
        // The cover of a book made by kindlegen or Calibre: an image that is an SVG flow, which shows the image of the cover
        const string Svg = """<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 30 40"><image width="30" height="40" xlink:href="kindle:embed:0001?mime=image/jpeg"/></svg>""";
        var data = TestFiles.CreateKf8([TestFiles.CreateKf8Xhtml("""<div><img src="kindle:flow:0002?mime=image/svg+xml" alt=""/></div>""")], ["p { margin: 0 }", Svg], [TestFiles.CreateImage(30, 40, ImageFormat.Jpeg)], coverIndex: 1);
        var book = Mobi.MobiBook.Read(data);

        var content = Mobi.Kf8Content.Read(book, book.Kf8!);

        Assert.Contains("""<div><svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 30 40"><image width="30" height="40" xlink:href="https://mobi.invalid/images/1"/></svg></div>""", Encoding.UTF8.GetString(content.Parts[0]));
        Assert.Equal([1], content.ResourceIndexes.ToArray());
        Assert.Equal([true], content.PartsAreXml.ToArray());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Kf8_ServesTheFonts(bool compress, bool obfuscate)
    {
        byte[] font = [0, 1, 0, 0, .. Enumerable.Range(0, 3000).Select(i => (byte)(i % 251))];
        var data = TestFiles.CreateKf8([TestFiles.CreateKf8Xhtml("<p>Text</p>")], resources: [TestFiles.CreateImage(2, 2, ImageFormat.Png), TestFiles.CreateFontRecord(font, compress, obfuscate)]);
        var book = Mobi.MobiBook.Read(data);
        var loader = new Mobi.MobiDocumentLoader(book, html: null, "utf-8", Mobi.Kf8Content.Read(book, book.Kf8!));

        var resource = await loader.LoadAsync(new WebPlatform.Dom.DocumentRequest(Mobi.MobiHtml.GetImageUrl(2)), XunitCancellationToken);

        Assert.NotNull(resource);
        Assert.Equal(font, resource.ContentBytes?.ToArray());
        Assert.Contains(resource.Headers, header => header.Value is "font/ttf");
        Assert.Equal(font, Mobi.MobiFont.Decode(TestFiles.CreateFontRecord(font, compress, obfuscate)));
    }

    [Fact]
    public void MobiFont_CompressedFontWithPresetDictionary_IsNotValid()
    {
        // A zlib stream that needs a preset dictionary (FDICT): zlib reports it as its own exception
        byte[] compressed = [0x78, 0x20, 0, 0, 0, 1, 0x63, 0, 0];
        var record = new byte[24 + compressed.Length];
        "FONT"u8.CopyTo(record);
        BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(4), 10);
        BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(12), 24);
        compressed.CopyTo(record, 24);

        Assert.Throws<InvalidDataException>(() => Mobi.MobiFont.Decode(record));
    }

    [Fact]
    public void HuffCdic_NoRecord_IsNotValid()
    {
        Assert.Throws<InvalidDataException>(() => Mobi.HuffCdicDecoder.Create([]));
    }

    [Fact]
    public async Task Error_ExistingOutput()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "a.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));
        await WriteFileAsync(temp, "a.jpg", [1, 2, 3]);

        var (exitCode, console) = await RunAsync(input, "--output-format", "jpg");
        Assert.Equal(1, exitCode);
        Assert.Contains("--overwrite", console.Error);

        Assert.Equal(0, (await RunAsync(input, "--output-format", "jpg", "--overwrite")).ExitCode);
        Assert.Equal(ImageFormat.Jpeg, Identify(temp.GetFullPath("a.jpg")).Format);
    }

    [Fact]
    public async Task Error_SameOutputForSeveralPages()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "doc.pdf", TestFiles.CreatePdf(2));

        var (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("page.png"), "--dpi", "10");

        Assert.Equal(1, exitCode);
        Assert.Contains("{page}", console.Error);
    }

    [Fact]
    public async Task Error_SeveralInputsToOneFileWithoutOutput()
    {
        await using var temp = TemporaryDirectory.Create();
        var first = await WriteFileAsync(temp, "a.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));
        var second = await WriteFileAsync(temp, "b.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));

        var (exitCode, console) = await RunAsync(first, second, "--output-format", "pdf");

        Assert.Equal(1, exitCode);
        Assert.Contains("--per-input", console.Error);
    }

    [Fact]
    public async Task Error_UnknownFormat()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "a.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));

        var (exitCode, console) = await RunAsync(input, "--output-format", "docx");
        Assert.Equal(1, exitCode);
        Assert.Contains("--list-formats", console.Error);

        await WriteFileAsync(temp, "notes.txt", "hello"u8.ToArray());
        (exitCode, console) = await RunAsync(temp.GetFullPath("notes.txt"), "--output-format", "png");
        Assert.Equal(1, exitCode);
        Assert.Contains("is not supported", console.Error);
    }

    [Fact]
    public async Task Error_OutputIsTheInput()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "a.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));

        var (exitCode, console) = await RunAsync(input, "--output-format", "png", "--overwrite");

        Assert.Equal(1, exitCode);
        Assert.Contains("is the input file", console.Error);
    }

    [Fact]
    public async Task ListFormats()
    {
        var (exitCode, console) = await RunAsync("--list-formats");

        Assert.Equal(0, exitCode);
        Assert.Contains("Jpeg (.jpg, .jpeg): read, write", console.Output);
        Assert.Contains("--jpeg-quality", console.Output);
        Assert.Contains("EPUB (.epub): read", console.Output);
        Assert.Contains("MOBI (.mobi, .azw3, .azw, .prc): read", console.Output);
        Assert.Contains("--layout-page-size", console.Output);
        Assert.Contains("TarGz (.tar.gz, .tgz): read, write", console.Output);
        Assert.Contains("CBR (.cbr): read", console.Output);
        Assert.Contains("--7z-password", console.Output);
        Assert.Contains("Markdown (.md, .markdown): read, write", console.Output);
        Assert.Contains("HTML (.html, .htm): read, write", console.Output);
        Assert.Contains("--html-stylesheet", console.Output);
        Assert.Contains("SVG (.svg, .svgz): read", console.Output);
        Assert.Contains("--svg-width", console.Output);
        Assert.Contains("XPS (.xps, .oxps): read", console.Output);
        Assert.Contains("PST (.pst): read, write", console.Output);
        Assert.Contains("OST (.ost): read, write", console.Output);
        Assert.Contains("Mbox (.mbox, .mbx): read, write", console.Output);
        Assert.Contains("MSG (.msg): read, write", console.Output);
        Assert.Contains("--pst-encryption", console.Output);
        Assert.Contains("--mbox-format", console.Output);
        Assert.Contains("--email-include-non-mail-items", console.Output);
    }

    [Fact]
    public async Task PstToMbox_WritesAThunderbirdFolder()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "mail.pst", TestFiles.CreatePst());

        var (exitCode, console) = await RunAsync(input, "--output-format", "mbox");

        Assert.Equal(0, exitCode);
        var output = temp.GetFullPath("mail.mbox");
        Assert.Equal(output.Value, console.Output.Trim());
        Assert.Equal(["Welcome"], MboxReader.ReadMessages(output / "Inbox").Select(message => message.Message.Subject));
        Assert.Equal(["Project plan"], MboxReader.ReadMessages(output / "Inbox.sbd" / "Projects").Select(message => message.Message.Subject));

        // The contact is not an email
        Assert.Contains("skipped the items that are not emails", console.Error);
    }

    [Fact]
    public async Task MboxToOst_ToPst()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "mail.mbox", TestFiles.CreateMbox("First", "Second"));

        Assert.Equal(0, (await RunAsync(input, "--output-format", "ost")).ExitCode);
        using (var ost = PstFile.Open(temp.GetFullPath("mail.ost")))
        {
            Assert.True(ost.IsOfflineFile);
            Assert.Equal(["First", "Second"], ost.GetFolder("mail")!.EnumerateItems().Select(item => item.Subject));
        }

        Assert.Equal(0, (await RunAsync(temp.GetFullPath("mail.ost"), "-o", temp.GetFullPath("copy.pst"), "--pst-encryption", "None")).ExitCode);
        using var pst = PstFile.Open(temp.GetFullPath("copy.pst"));
        Assert.False(pst.IsOfflineFile);
        Assert.Equal(["First", "Second"], pst.GetFolder("mail")!.EnumerateItems().Select(item => item.Subject));
    }

    [Theory]
    [InlineData("ost", "Unicode", "An OST file has the Unicode4K format")]
    [InlineData("pst", "Unicode4K", "use --output-format ost")]
    public async Task PstFormat_MustMatchTheOutput(string outputFormat, string pstFormat, string expectedError)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "mail.mbox", TestFiles.CreateMbox("First"));

        var (exitCode, console) = await RunAsync(input, "--output-format", outputFormat, "--pst-format", pstFormat);

        Assert.Equal(1, exitCode);
        Assert.Contains(expectedError, console.Error);
        Assert.DoesNotContain(Directory.EnumerateFileSystemEntries(temp.FullPath), path => path != input.Value);
    }

    [Fact]
    public async Task MaildirFolderToPst()
    {
        await using var temp = TemporaryDirectory.Create();
        var maildir = MaildirFolder.Create(temp.GetFullPath("mail"));
        maildir.AddMessage(TestFiles.CreateEml("Read"), MaildirFlags.Seen);
        maildir.CreateFolder("Archive").AddMessage(TestFiles.CreateEml("Archived"));

        var (exitCode, _) = await RunAsync(temp.GetFullPath("mail"), "--output-format", "pst");

        Assert.Equal(0, exitCode);
        using var pst = PstFile.Open(temp.GetFullPath("mail.pst"));
        Assert.Equal([("Read", true)], pst.GetFolder("Inbox")!.EnumerateItems().Select(item => (item.Subject!, item.IsRead)));
        Assert.Equal([("Archived", false)], pst.GetFolder("Archive")!.EnumerateItems().Select(item => (item.Subject!, item.IsRead)));
    }

    [Fact]
    public async Task PstToMessageFiles()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "mail.pst", TestFiles.CreatePst());

        Assert.Equal(0, (await RunAsync(input, "--output-format", "eml")).ExitCode);
        Assert.Equal("Welcome", MimeMessage.Load(temp.GetFullPath("mail.eml/Inbox/Welcome.eml")).Subject);
        Assert.Equal("Project plan", MimeMessage.Load(temp.GetFullPath("mail.eml/Inbox/Projects/Project plan.eml")).Subject);
        Assert.Empty(Directory.EnumerateFiles(temp.GetFullPath("mail.eml/Contacts")));

        // An .msg file keeps the contact
        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("items"), "--output-format", "msg")).ExitCode);
        Assert.Equal("Welcome", MsgFile.Load(temp.GetFullPath("items/Inbox/Welcome.msg")).Subject);
        Assert.IsType<MapiContact>(MsgFile.Load(Assert.Single(Directory.EnumerateFiles(temp.GetFullPath("items/Contacts")))));
    }

    [Fact]
    public async Task MailboxOutput_DoesNotReplaceAFolder()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "mail.pst", TestFiles.CreatePst());
        Assert.Equal(0, (await RunAsync(input, "--output-format", "maildir")).ExitCode);

        var (exitCode, console) = await RunAsync(input, "--output-format", "maildir");
        Assert.Equal(1, exitCode);
        Assert.Contains("already exists", console.Error);

        (exitCode, console) = await RunAsync(input, "--output-format", "maildir", "--overwrite");
        Assert.Equal(1, exitCode);
        Assert.Contains("is not empty", console.Error);
        Assert.Equal(["Welcome"], MaildirFolder.Open(temp.GetFullPath("mail.maildir")).EnumerateMessages().Select(message => message.Load().Subject));

        // An empty folder is filled
        Directory.CreateDirectory(temp.GetFullPath("empty"));
        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("empty"), "--output-format", "maildir", "--overwrite")).ExitCode);
        Assert.Equal(MailboxFormat.Maildir, MailboxConverter.DetectFormat(temp.GetFullPath("empty")));

        // An Outlook data file is replaced
        Assert.Equal(0, (await RunAsync(temp.GetFullPath("mail.maildir"), "-o", temp.GetFullPath("copy.pst"))).ExitCode);
        Assert.Equal(0, (await RunAsync(temp.GetFullPath("mail.maildir"), "-o", temp.GetFullPath("copy.pst"), "--overwrite")).ExitCode);
        Assert.Empty(Directory.EnumerateFiles(temp.FullPath, "*.tmp"));
    }

    [Fact]
    public async Task MailboxOutput_InTheInputFolder()
    {
        await using var temp = TemporaryDirectory.Create();
        MaildirFolder.Create(temp.GetFullPath("mail")).AddMessage(TestFiles.CreateEml("Hello"));

        var (exitCode, console) = await RunAsync(temp.GetFullPath("mail"), "-o", temp.GetFullPath("mail/copy.pst"));

        Assert.Equal(1, exitCode);
        Assert.Contains("is in the input folder", console.Error);
    }

    [Fact]
    public async Task MessageFormats_RoundTrip()
    {
        await using var temp = TemporaryDirectory.Create();
        var eml = TestFiles.CreateEml("Hello");
        var input = await WriteFileAsync(temp, "hello.eml", eml);

        Assert.Equal(0, (await RunAsync(input, "--output-format", "msg")).ExitCode);
        var item = MsgFile.Load(temp.GetFullPath("hello.msg"));
        Assert.Equal("Hello", item.Subject);
        Assert.True(item.IsRead);

        Assert.Equal(0, (await RunAsync(temp.GetFullPath("hello.msg"), "-o", temp.GetFullPath("from-msg.eml"))).ExitCode);
        Assert.Equal("Hello", MimeMessage.Load(temp.GetFullPath("from-msg.eml")).Subject);

        Assert.Equal(0, (await RunAsync(temp.GetFullPath("hello.msg"), "--output-format", "oft")).ExitCode);
        Assert.True(MsgFile.IsTemplate(await File.ReadAllBytesAsync(temp.GetFullPath("hello.oft"), XunitCancellationToken)));

        // The bytes of an email message are kept through an Apple Mail message
        Assert.Equal(0, (await RunAsync(input, "--output-format", "emlx")).ExitCode);
        Assert.True(EmlxFile.Load(temp.GetFullPath("hello.emlx")).Flags.HasFlag(EmlxFlags.Read));
        Assert.Equal(0, (await RunAsync(temp.GetFullPath("hello.emlx"), "-o", temp.GetFullPath("from-emlx.eml"))).ExitCode);
        Assert.Equal(eml, await File.ReadAllBytesAsync(temp.GetFullPath("from-emlx.eml"), XunitCancellationToken));
    }

    [Fact]
    public async Task MessageFormats_EmlKeepsTheBytesOfAnEmlInput()
    {
        await using var temp = TemporaryDirectory.Create();

        // A header line without a colon: the reader ends the headers there, so writing the parsed message would add a line
        var eml = "From: alice@example.com\r\nSubject: Hello\r\nMIME-Version: 1.0\r\nContent-Type: text/plain\r\nContent-Transfer-\r\nEncoding: 7bit\r\n\r\nHello\r\n"u8.ToArray();
        var input = await WriteFileAsync(temp, "hello.eml", eml);

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("copy.eml"))).ExitCode);
        Assert.Equal(eml, await File.ReadAllBytesAsync(temp.GetFullPath("copy.eml"), XunitCancellationToken));
    }

    [Fact]
    public async Task WinmailDat_DetectedFromItsContent()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "winmail.dat", TestFiles.CreateTnef("Forwarded"));

        Assert.Equal(0, (await RunAsync(input, "--output-format", "eml")).ExitCode);

        Assert.Equal("Forwarded", MimeMessage.Load(temp.GetFullPath("winmail.eml")).Subject);
    }

    [Fact]
    public async Task MessagesToOneMbox()
    {
        await using var temp = TemporaryDirectory.Create();
        await WriteFileAsync(temp, "inbox/message10.eml", TestFiles.CreateEml("Ten"));
        await WriteFileAsync(temp, "inbox/message2.eml", TestFiles.CreateEml("Two"));
        await WriteFileAsync(temp, "inbox/message1.eml", TestFiles.CreateEml("One"));

        var (exitCode, console) = await RunAsync(temp.GetFullPath("inbox") + "/*.eml", "-o", temp.GetFullPath("all.mbox"));

        Assert.Equal(0, exitCode);
        Assert.Equal(temp.GetFullPath("all.mbox").Value, console.Output.Trim());

        // One mbox file, with the messages in the natural order of the names, as they are (the lines of an mbox file end with LF)
        var messages = MboxReader.ReadMessages(temp.GetFullPath("all.mbox")).ToList();
        Assert.Equal(["One", "Two", "Ten"], messages.Select(message => message.Message.Subject));
        Assert.Equal(Encoding.UTF8.GetString(TestFiles.CreateEml("One")).ReplaceLineEndings("\n"), Encoding.UTF8.GetString(messages[0].Content.Span));
        Assert.Equal("From alice@example.com Thu Jan 15 09:00:00 2026", messages[0].FromLine);

        // The mbox file is a mailbox of one folder
        Assert.Equal(0, (await RunAsync(temp.GetFullPath("all.mbox"), "--output-format", "maildir")).ExitCode);
        Assert.HasCount(3, MaildirFolder.Open(temp.GetFullPath("all.maildir")).EnumerateFolders().Single().Folder.EnumerateMessages());
    }

    [Fact]
    public async Task MessagesToOneMbox_NeedsAnOutput()
    {
        await using var temp = TemporaryDirectory.Create();
        var first = await WriteFileAsync(temp, "a.eml", TestFiles.CreateEml("A"));
        var second = await WriteFileAsync(temp, "b.eml", TestFiles.CreateEml("B"));

        var (exitCode, console) = await RunAsync(first, second, "--output-format", "mbox");
        Assert.Equal(1, exitCode);
        Assert.Contains("set its path with --output", console.Error);

        Assert.Equal(0, (await RunAsync(first, second, "--output-format", "mbox", "--per-input")).ExitCode);
        Assert.Equal("A", MboxReader.ReadMessages(temp.GetFullPath("a.mbox")).Single().Message.Subject);
        Assert.Equal("B", MboxReader.ReadMessages(temp.GetFullPath("b.mbox")).Single().Message.Subject);
    }

    [Fact]
    public async Task MessagesToPstAndMaildir()
    {
        await using var temp = TemporaryDirectory.Create();
        var eml = await WriteFileAsync(temp, "a.eml", TestFiles.CreateEml("From EML"));
        var msg = await WriteFileAsync(temp, "b.msg", TestFiles.CreateMsg("From MSG"));

        Assert.Equal(0, (await RunAsync(eml, msg, "-o", temp.GetFullPath("mail.pst"))).ExitCode);
        using (var pst = PstFile.Open(temp.GetFullPath("mail.pst")))
        {
            Assert.Equal(["From EML", "From MSG"], pst.GetFolder("Inbox")!.EnumerateItems().Select(item => item.Subject));
        }

        Assert.Equal(0, (await RunAsync(eml, msg, "-o", temp.GetFullPath("mail"), "--output-format", "maildir")).ExitCode);
        Assert.Equal(["From EML", "From MSG"], MaildirFolder.Open(temp.GetFullPath("mail")).EnumerateMessages().Select(message => message.Load().Subject).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task MessagesToOneMbox_SkipsTheInvalidMessages()
    {
        await using var temp = TemporaryDirectory.Create();
        var valid = await WriteFileAsync(temp, "valid.eml", TestFiles.CreateEml("Valid"));
        var invalid = await WriteFileAsync(temp, "invalid.msg", "not an Outlook item"u8.ToArray());

        var (exitCode, console) = await RunAsync(valid, invalid, "-o", temp.GetFullPath("all.mbox"));

        Assert.Equal(0, exitCode);
        Assert.Contains(invalid.Value + ": ", console.Error);
        Assert.Equal(["Valid"], MboxReader.ReadMessages(temp.GetFullPath("all.mbox")).Select(message => message.Message.Subject));

        (exitCode, console) = await RunAsync(invalid, "-o", temp.GetFullPath("none.mbox"));
        Assert.Equal(1, exitCode);
        Assert.Contains("No message can be converted", console.Error);
        Assert.False(File.Exists(temp.GetFullPath("none.mbox")));
    }

    [Fact]
    public async Task MessagesAndMailboxToMailbox_IsRejected()
    {
        await using var temp = TemporaryDirectory.Create();
        var message = await WriteFileAsync(temp, "hello.eml", TestFiles.CreateEml("Hello"));
        var mailbox = await WriteFileAsync(temp, "mail.pst", TestFiles.CreatePst());

        var (exitCode, console) = await RunAsync(message, mailbox, "-o", temp.GetFullPath("all.mbox"));

        Assert.Equal(1, exitCode);
        Assert.Contains("convert the mailboxes and the messages separately", console.Error);
    }

    [Fact]
    public async Task FolderToPdf_IsRejected()
    {
        await using var temp = TemporaryDirectory.Create();
        Directory.CreateDirectory(temp.GetFullPath("folder"));

        var (exitCode, console) = await RunAsync(temp.GetFullPath("folder"), "--output-format", "pdf");

        Assert.Equal(1, exitCode);
        Assert.Contains("is a folder", console.Error);
    }

    [Theory]
    [InlineData("PST")]
    [InlineData("MSG")]
    [InlineData("TNEF")]
    [InlineData("EML")]
    [InlineData("Mbox")]
    public void DetectFormat_Email(string expected)
    {
        var content = expected switch
        {
            "PST" => TestFiles.CreatePst(),
            "MSG" => TestFiles.CreateMsg("Hello"),
            "TNEF" => TestFiles.CreateTnef("Hello"),
            "EML" => TestFiles.CreateEml("Hello"),
            _ => TestFiles.CreateMbox("Hello"),
        };
        using var stream = new MemoryStream(content);
        Assert.Equal(expected, Converter.DetectFormat(stream, "file")?.Name);
        Assert.Equal(0, stream.Position);
    }

    [Fact]
    public void DetectFormat_MarkdownThatLooksLikeAMessage()
    {
        using var stream = new MemoryStream("Subject: notes\r\n\r\nSome notes"u8.ToArray());
        Assert.Equal("Markdown", Converter.DetectFormat(stream, "notes.md")?.Name);
    }

    [Theory]
    [InlineData("readme.md", "BM is also the start of a BMP file", "Markdown")]
    [InlineData("notes.markdown", "%PDF- is the start of a PDF file", "Markdown")]
    [InlineData("page.htm", "<p>Hello</p>", "HTML")]
    [InlineData("page", "\uFEFF  <!DOCTYPE html><html></html>", "HTML")]
    [InlineData("page", "<HTML lang=en>", "HTML")]
    [InlineData("page", "<p>Hello</p>", null)]
    [InlineData("drawing.svg", "%PDF- in an SVG document", "SVG")]
    [InlineData("drawing", "<svg xmlns=\"http://www.w3.org/2000/svg\"/>", "SVG")]
    [InlineData("drawing", "\uFEFF<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<svg xmlns=\"http://www.w3.org/2000/svg\"/>", "SVG")]
    [InlineData("drawing", "<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"\">", "SVG")]
    [InlineData("drawing", "<?xml version=\"1.0\"?><root/>", null)]
    public void DetectFormat_TextDocuments(string fileName, string content, string? expected)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(System.Text.RegularExpressions.Regex.Unescape(content)));
        Assert.Equal(expected, Converter.DetectFormat(stream, fileName)?.Name);
    }

    [Fact]
    public async Task MarkdownToHtml_CompleteDocument()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "docs/readme.md", Encoding.UTF8.GetBytes("""
            ---
            title: "Front & title"
            ---
            # Heading

            | a | b |
            |---|---|
            | 1 | 2 |

            - [x] done
            """));

        var (exitCode, console) = await RunAsync(input, "--output-format", "html", "--html-stylesheet", "site.css", "--html-stylesheet", "print.css?a=1&b=2");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        var html = File.ReadAllText(temp.GetFullPath("docs/readme.html"));
        Assert.StartsWith("<!DOCTYPE html>\n<html>\n<head>\n<meta charset=\"utf-8\">", html);
        Assert.Contains("<title>Front &amp; title</title>", html);
        Assert.Contains("<link rel=\"stylesheet\" href=\"site.css\">", html);
        Assert.Contains("<link rel=\"stylesheet\" href=\"print.css?a=1&amp;b=2\">", html);
        Assert.Contains("<table>", html);
        Assert.Contains("type=\"checkbox\"", html);
        Assert.DoesNotContain("title:", html);
        Assert.EndsWith("</body>\n</html>\n", html);
    }

    [Theory]
    [InlineData("# Tom & *Jerry*\n\nText", null, "Tom &amp; Jerry")]
    [InlineData("Title\n=====\n\nText", null, "Title")]
    [InlineData("Text only", null, "notes")]
    [InlineData("# Heading", "Custom <title>", "Custom &lt;title&gt;")]
    public async Task MarkdownToHtml_Title(string markdown, string? title, string expected)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "notes.md", Encoding.UTF8.GetBytes(System.Text.RegularExpressions.Regex.Unescape(markdown)));

        string[] args = title is null ? [input, "-o", temp.GetFullPath("out.html")] : [input, "-o", temp.GetFullPath("out.html"), "--html-title", title];
        Assert.Equal(0, (await RunAsync(args)).ExitCode);

        Assert.Contains("<title>" + expected + "</title>", File.ReadAllText(temp.GetFullPath("out.html")));
    }

    [Fact]
    public async Task MarkdownToHtml_FragmentAndOptions()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "a.md", Encoding.UTF8.GetBytes("<script>alert(1)</script>\n\n| a | b |\n|---|---|\n| 1 | 2 |\n"));

        var (exitCode, _) = await RunAsync(input, "-o", temp.GetFullPath("a.html"), "--html-fragment", "--markdown-disable-html", "--markdown-extensions", "common");

        Assert.Equal(0, exitCode);
        var html = File.ReadAllText(temp.GetFullPath("a.html"));
        Assert.StartsWith("<p>&lt;script&gt;", html);
        Assert.DoesNotContain("<table>", html);
        Assert.DoesNotContain("<html>", html);
    }

    [Fact]
    public async Task MarkdownToPdf_LaysOutTheText()
    {
        await using var temp = TemporaryDirectory.Create();
        await WriteFileAsync(temp, "docs/images/chart.png", TestFiles.CreateImage(40, 20, ImageFormat.Png));
        var input = await WriteFileAsync(temp, "docs/report.md", Encoding.UTF8.GetBytes("# Quarterly report\n\nHello **world**\n\n![chart](images/chart.png)\n"));

        var (exitCode, console) = await RunAsync(input, "--output-format", "pdf", "--layout-margin", "10");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("docs/report.pdf")));
        Assert.Equal(PdfSize.A4.Width, document.Pages[0].MediaBox.Width, 0.5);
        Assert.Equal("Quarterly report", document.Information.Title);
        var text = document.Pages[0].ExtractText();
        Assert.Contains("Quarterly report", text);
        Assert.Contains("Hello world", text);

        // The image of the folder of the document is loaded
        Assert.HasCount(1, document.Pages[0].GetImages());
    }

    [Fact]
    public async Task HtmlToPng_RendersThePages()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "page.html", Encoding.UTF8.GetBytes("<!DOCTYPE html><html><head><title>Page</title><style>p { color: red }</style></head><body><p>Hello</p></body></html>"));

        var (exitCode, console) = await RunAsync(input, "--output-format", "png", "--layout-page-size", "100x50mm", "--dpi", "50");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);

        // The number of pages is known once the document is laid out: the number is padded to 4 digits
        // 100 millimeters at 50 DPI
        var info = Identify(temp.GetFullPath("page-0001.png"));
        Assert.InRange(info.Size.Width, 195, 199);
        Assert.InRange(info.Size.Height, 97, 100);
    }

    [Fact]
    public async Task HtmlRoot_LoadsTheFilesOfTheRoot()
    {
        await using var temp = TemporaryDirectory.Create();
        await WriteFileAsync(temp, "site/logo.png", TestFiles.CreateImage(40, 20, ImageFormat.Png));
        var input = await WriteFileAsync(temp, "site/pages/page.html", Encoding.UTF8.GetBytes("<p>Text</p><img src=\"../logo.png\">"));

        // The files outside of the folder of the document are not loaded by default
        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("default.pdf"))).ExitCode);
        Assert.Empty(PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("default.pdf"))).Pages[0].GetImages());

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("root.pdf"), "--html-root", temp.GetFullPath("site"))).ExitCode);
        Assert.HasCount(1, PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("root.pdf"))).Pages[0].GetImages());

        var (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("error.pdf"), "--html-root", temp.GetFullPath("other"));
        Assert.Equal(1, exitCode);
        Assert.Contains("--html-root", console.Error);
    }

    [Fact]
    public async Task HtmlRoot_DoesNotFollowLinksOutOfTheRoot()
    {
        await using var temp = TemporaryDirectory.Create();
        await WriteFileAsync(temp, "private/secret.png", TestFiles.CreateImage(40, 20, ImageFormat.Png));
        var input = await WriteFileAsync(temp, "site/page.html", Encoding.UTF8.GetBytes("<p>Text</p><img src=\"assets/secret.png\"><img src=\"secret-file.png\">"));
        Directory.CreateSymbolicLink(temp.GetFullPath("site/assets"), temp.GetFullPath("private"));
        File.CreateSymbolicLink(temp.GetFullPath("site/secret-file.png"), temp.GetFullPath("private/secret.png"));

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("out.pdf"))).ExitCode);

        Assert.Empty(PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf"))).Pages[0].GetImages());
    }

    [Fact]
    public async Task HtmlToPdf_TitleUsesTheEncodingOfTheDocument()
    {
        await using var temp = TemporaryDirectory.Create();
        var html = "<!DOCTYPE html><html><head><meta charset=\"windows-1252\"><title>Caf\u00e9 cr\u00e8me</title></head><body><p>Text</p></body></html>";
        var input = await WriteFileAsync(temp, "page.html", Encoding.Latin1.GetBytes(html));

        Assert.Equal(0, (await RunAsync(input, "--output-format", "pdf")).ExitCode);

        Assert.Equal("Caf\u00e9 cr\u00e8me", PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("page.pdf"))).Information.Title);
    }

    [Theory]
    [InlineData("https://local.invalid/a/b.png", "a/b.png")]
    [InlineData("https://local.invalid/a/./b.css?v=1#top", "a/b.css")]
    [InlineData("https://local.invalid/a/../b%20c.png", "b c.png")]
    [InlineData("https://local.invalid/../secret.txt", null)]
    [InlineData("https://local.invalid/a/../../secret.txt", null)]
    [InlineData("https://local.invalid/%2e%2e/secret.txt", null)]
    [InlineData("https://local.invalid/a%2F..%2F..%2Fsecret.txt", null)]
    [InlineData("https://local.invalid/C:%5Csecret.txt", null)]
    [InlineData("https://local.invalid/", null)]
    [InlineData("https://example.com/a.png", null)]
    [InlineData("file:///etc/passwd", null)]
    public void LocalFileDocumentLoader_ResolvesThePathsOfTheRoot(string url, string? expected)
    {
        var root = FullPath.FromPath("/root/site");
        var resolved = Layout.LocalFileDocumentLoader.TryResolvePath(root, url, out var path);

        Assert.Equal(expected is not null, resolved);
        if (expected is not null)
        {
            Assert.Equal(root / expected, path);
        }
    }

    [Theory]
    [InlineData("https://local.invalid/a/b.")]
    [InlineData("https://local.invalid/a/b%20")]
    [InlineData("https://local.invalid/a/..../b.png")]
    [InlineData("https://local.invalid/a/d/a/..\uFFFD../....")]
    public void LocalFileDocumentLoader_NameThatEndsWithADotOrASpace(string url)
    {
        // Windows removes the dots and spaces that end a name: the URL does not name the file it spells
        var root = FullPath.FromPath(OperatingSystem.IsWindows() ? @"C:\root\site" : "/root/site");
        var resolved = Layout.LocalFileDocumentLoader.TryResolvePath(root, url, out var path);

        Assert.Equal(!OperatingSystem.IsWindows(), resolved);
        if (resolved)
        {
            Assert.True(path.IsChildOf(root));
        }
    }

    [Fact]
    public async Task PdfPassword_RemovesTheEncryption()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "doc.pdf", TestFiles.CreatePdf(2));
        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("protected.pdf"), "--pdf-output-password", "secret", "--pdf-owner-password", "owner", "--pdf-permissions", "Print")).ExitCode);

        var (exitCode, console) = await RunAsync(temp.GetFullPath("protected.pdf"), "-o", temp.GetFullPath("plain.pdf"));
        Assert.Equal(1, exitCode);
        Assert.NotEmpty(console.Error);

        Assert.Equal(0, (await RunAsync(temp.GetFullPath("protected.pdf"), "-o", temp.GetFullPath("plain.pdf"), "--pdf-password", "secret")).ExitCode);
        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("plain.pdf")));
        Assert.False(document.IsEncrypted);
        Assert.Equal(PdfPermissions.All, document.Permissions);
        Assert.HasCount(2, document.Pages);
    }

    [Fact]
    public async Task ArchivePassword_RemovesTheEncryption()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "data.zip", TestFiles.CreateZip(("a.txt", "Secret"u8.ToArray())));
        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("protected.7z"), "--7z-password", "pass", "--7z-encrypt-headers")).ExitCode);

        Assert.Equal(0, (await RunAsync(temp.GetFullPath("protected.7z"), "-o", temp.GetFullPath("plain.zip"), "--archive-password", "pass")).ExitCode);
        Assert.Equal("Secret", ReadArchive(temp.GetFullPath("plain.zip"))["a.txt"]);
    }

    [Fact]
    public async Task SvgToPng_RendersTheDocumentAtItsSize()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "drawing.svg", Encoding.UTF8.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg" width="40" height="20"><rect width="20" height="20" fill="red"/><circle cx="30" cy="10" r="10" fill="blue"/></svg>"""));

        var (exitCode, console) = await RunAsync(input, "--output-format", "png");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        using var image = Image.Load(temp.GetFullPath("drawing.png"));
        using var rgba = image.CloneAs<Rgba32>();
        Assert.Equal(40, rgba.Size.Width);
        Assert.Equal(20, rgba.Size.Height);
        Assert.Equal(new Rgba32(255, 0, 0), rgba.Frames[0][5, 10]);
        Assert.Equal(new Rgba32(0, 0, 255), rgba.Frames[0][30, 10]);

        // The document paints nothing in the corner: the pixel is transparent
        Assert.Equal(0, rgba.Frames[0][39, 0].A);
    }

    [Theory]
    [InlineData("""width="40" height="20" """, 40, 20)]
    [InlineData("""viewBox="0 0 10 5" """, 10, 5)]
    [InlineData("""width="20" viewBox="0 0 10 5" """, 20, 10)]
    [InlineData("""height="10" viewBox="0,0,10,5" """, 20, 10)]
    [InlineData("""width="100%" height="100%" viewBox="0 0 64 32" """, 64, 32)]
    [InlineData("""width="1in" height="0.5in" """, 96, 48)]
    [InlineData("""width="2em" height="1em" """, 32, 16)]
    [InlineData("", 300, 150)]
    [InlineData("""width="50" """, 50, 150)]
    [InlineData("""viewBox="0 0 -10 5" """, 300, 150)]
    public async Task SvgToPng_Size(string attributes, int expectedWidth, int expectedHeight)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "drawing.svg", Encoding.UTF8.GetBytes($"""<svg xmlns="http://www.w3.org/2000/svg" {attributes}><rect width="100%" height="100%" fill="red"/></svg>"""));

        var (exitCode, console) = await RunAsync(input, "--output-format", "png");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        var info = Identify(temp.GetFullPath("drawing.png"));
        Assert.Equal(expectedWidth, info.Size.Width);
        Assert.Equal(expectedHeight, info.Size.Height);
    }

    [Theory]
    [InlineData(new[] { "--svg-width", "80" }, 80, 40)]
    [InlineData(new[] { "--svg-height", "10" }, 20, 10)]
    [InlineData(new[] { "--svg-width", "100", "--svg-height", "100" }, 100, 50)]
    [InlineData(new[] { "--svg-width", "1000", "--max-width", "200" }, 200, 100)]
    public async Task SvgToPng_SvgSize(string[] options, int expectedWidth, int expectedHeight)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "drawing.svg", Encoding.UTF8.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 40 20"><rect width="20" height="20" fill="red"/><rect x="20" width="20" height="20" fill="blue"/></svg>"""));

        var (exitCode, console) = await RunAsync([input, "--output-format", "png", .. options]);

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        using var image = Image.Load(temp.GetFullPath("drawing.png"));
        using var rgba = image.CloneAs<Rgba32>();
        Assert.Equal(expectedWidth, rgba.Size.Width);
        Assert.Equal(expectedHeight, rgba.Size.Height);

        // The drawing is scaled, not cropped
        Assert.Equal(new Rgba32(255, 0, 0), rgba.Frames[0][expectedWidth / 4, expectedHeight / 2]);
        Assert.Equal(new Rgba32(0, 0, 255), rgba.Frames[0][expectedWidth * 3 / 4, expectedHeight / 2]);
    }

    [Fact]
    public async Task SvgToJpeg_UsesTheBackground()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "drawing.svg", Encoding.UTF8.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg" width="16" height="16"><rect width="8" height="16" fill="red"/></svg>"""));

        var (exitCode, _) = await RunAsync(input, "-o", temp.GetFullPath("out.jpg"), "--background", "#00ff00");

        Assert.Equal(0, exitCode);
        using var image = Image.Load(temp.GetFullPath("out.jpg"));
        using var rgba = image.CloneAs<Rgba32>();
        var pixel = rgba.Frames[0][13, 8];
        Assert.True(pixel.G > 200 && pixel.R < 50 && pixel.B < 50);
    }

    [Fact]
    public async Task SvgToPdf_WritesAVectorPageOfTheSizeOfTheDocument()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "drawing.svg", Encoding.UTF8.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 400 200"><rect width="200" height="200" fill="red"/><text x="250" y="100">Hello</text></svg>"""));

        var (exitCode, console) = await RunAsync(input, "--output-format", "pdf");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("drawing.pdf")));
        var page = Assert.Single(document.Pages);

        // A CSS pixel is 0.75 point
        Assert.Equal(300, page.MediaBox.Width, 0.01);
        Assert.Equal(150, page.MediaBox.Height, 0.01);
        Assert.Empty(page.GetImages());
        Assert.Contains("Hello", page.ExtractText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SvgzToPng_DecompressesTheDocument()
    {
        await using var temp = TemporaryDirectory.Create();
        using var compressed = new MemoryStream();
        using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write("""<svg xmlns="http://www.w3.org/2000/svg" width="12" height="6"><rect width="12" height="6" fill="red"/></svg>"""u8);
        }

        var input = await WriteFileAsync(temp, "drawing.svgz", compressed.ToArray());

        var (exitCode, console) = await RunAsync(input, "--output-format", "png");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        Assert.Equal(12, Identify(temp.GetFullPath("drawing.png")).Size.Width);
    }

    [Fact]
    public async Task SvgToPng_LoadsTheImagesOfItsFolder()
    {
        await using var temp = TemporaryDirectory.Create();
        await WriteFileAsync(temp, "images/pixel.png", TestFiles.CreateImage(2, 2, ImageFormat.Png, new Rgba32(0, 255, 0)));
        var input = await WriteFileAsync(temp, "drawing.svg", Encoding.UTF8.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="10" height="10"><image width="10" height="10" xlink:href="images/pixel.png"/></svg>"""));

        var (exitCode, console) = await RunAsync(input, "--output-format", "png");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        using var image = Image.Load(temp.GetFullPath("drawing.png"));
        using var rgba = image.CloneAs<Rgba32>();
        Assert.Equal(new Rgba32(0, 255, 0), rgba.Frames[0][5, 5]);
    }

    [Theory]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg"><rect""", "is not an SVG document")]
    [InlineData("""<html xmlns="http://www.w3.org/1999/xhtml"></html>""", "is not an SVG document")]
    [InlineData("""<svg width="10" height="10"></svg>""", "is not an SVG document")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg" width="0" height="10"></svg>""", "has an empty size")]
    [InlineData("""<svg xmlns="http://www.w3.org/2000/svg" width="100000" height="100000"></svg>""", "is too large to be rendered")]
    public async Task SvgToPng_InvalidDocument(string content, string expectedError)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "drawing.svg", Encoding.UTF8.GetBytes(content));

        var (exitCode, console) = await RunAsync(input, "--output-format", "png");

        Assert.Equal(1, exitCode);
        Assert.Contains(expectedError, console.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(temp.GetFullPath("drawing.png")));
    }

    [Theory]
    [InlineData("0 0 10 5", 10.0, 5.0)]
    [InlineData(" -1.5,2e1 , 3.5e0\t4 ", 3.5, 4.0)]
    [InlineData("0 0 10", null, null)]
    [InlineData("0 0 10 5 6", null, null)]
    [InlineData("0 0 0 5", null, null)]
    [InlineData("0 0 a 5", null, null)]
    [InlineData("0 0 NaN 5", null, null)]
    [InlineData("", null, null)]
    public void SvgRenderer_ParseViewBox(string value, double? expectedWidth, double? expectedHeight)
    {
        var result = Layout.SvgRenderer.ParseViewBox(value);
        Assert.Equal(expectedWidth, result?.Width);
        Assert.Equal(expectedHeight, result?.Height);
    }

    [Fact]
    public async Task HtmlToMarkdown_ConvertsTheBody()
    {
        await using var temp = TemporaryDirectory.Create();
        var first = await WriteFileAsync(temp, "pages/a.html", Encoding.UTF8.GetBytes("<!DOCTYPE html><html><head><title>Head title</title></head><body><h1>Hello</h1><p>Some <b>bold</b> text</p><ul><li>item</li></ul></body></html>"));
        await WriteFileAsync(temp, "pages/b.htm", Encoding.UTF8.GetBytes("<p>Fragment</p>"));

        var (exitCode, console) = await RunAsync(temp.GetFullPath("pages") + "/*.htm*", "-o", temp.GetFullPath("out") + "/{name}.{ext}", "--output-format", "md", "--markdown-heading-style", "Setext", "--markdown-list-marker", "*");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        Assert.Equal("Hello\n=====\n\nSome **bold** text\n\n* item\n", File.ReadAllText(temp.GetFullPath("out/a.md")));
        Assert.Equal("Fragment\n", File.ReadAllText(temp.GetFullPath("out/b.md")));
        Assert.True(File.Exists(first));
    }

    [Theory]
    [InlineData("doc.md", "zip", "cannot be converted to an archive")]
    [InlineData("doc.html", "7z", "cannot be converted to an archive")]
    [InlineData("doc.md", "md", "only HTML documents can")]
    [InlineData("doc.png", "html", "only Markdown documents can")]
    public async Task Error_TextDocumentConversions(string inputName, string outputFormat, string expectedError)
    {
        await using var temp = TemporaryDirectory.Create();
        var content = inputName.EndsWith(".png", StringComparison.Ordinal) ? TestFiles.CreateImage(1, 1, ImageFormat.Png) : Encoding.UTF8.GetBytes("# Title");
        var input = await WriteFileAsync(temp, inputName, content);

        var (exitCode, console) = await RunAsync(input, "--output-format", outputFormat, "-o", temp.GetFullPath("out/{name}.{ext}"));

        Assert.Equal(1, exitCode);
        Assert.Contains(expectedError, console.Error);
    }

    [Theory]
    [InlineData("--markdown-extensions", "advanced+unknown")]
    [InlineData("--markdown-list-marker", "#")]
    public async Task Error_InvalidMarkdownOptions(string option, string value)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "doc.md", Encoding.UTF8.GetBytes("# Title"));

        var (exitCode, console) = await RunAsync(input, "--output-format", "html", option, value);

        Assert.NotEqual(0, exitCode);
        Assert.Contains(option, console.Error + (value == "#" ? "--markdown-list-marker" : ""));
        Assert.False(File.Exists(temp.GetFullPath("doc.html")));
    }

    [Theory]
    [InlineData("{name}-{page}.{ext}", "doc-07.png")]
    [InlineData("{name}-{page:0000}.{ext}", "doc-0007.png")]
    [InlineData("{index:0}_{count}", "3_12")]
    [InlineData("{{literal}}-{name}", "{literal}-doc")]
    [InlineData("{dir}/x", "/in/x")]
    public void OutputNameTemplate_Format(string template, string expected)
    {
        var values = new OutputNameValues("doc", "png", "/in", Page: 7, PageCount: 12, Index: 3, IndexCount: 20);

        Assert.Equal(expected, OutputNameTemplate.Parse(template).Format(values));
    }

    [Theory]
    [InlineData("{page")]
    [InlineData("page}")]
    [InlineData("{unknown}")]
    [InlineData("{page:abc}")]
    [InlineData("{name:00}")]
    public void OutputNameTemplate_Invalid(string template)
    {
        Assert.Throws<FormatException>(() => OutputNameTemplate.Parse(template));
    }

    [Theory]
    [InlineData("1-3,7,10-", new[] { 1, 2, 3, 7, 10, 11 }, new[] { 4, 6, 8, 9 })]
    [InlineData("5", new[] { 5 }, new[] { 4, 6 })]
    public void PageRange_Contains(string value, int[] included, int[] excluded)
    {
        var range = PageRange.Parse(value);

        Assert.All(included, page => Assert.True(range.Contains(page)));
        Assert.All(excluded, page => Assert.False(range.Contains(page)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("3-1")]
    [InlineData("a")]
    [InlineData("1,,2")]
    public void PageRange_Invalid(string value)
    {
        Assert.Throws<FormatException>(() => PageRange.Parse(value));
    }

    [Fact]
    public void NaturalStringComparer_SortsNumbers()
    {
        string[] names = ["page10.jpg", "Page2.jpg", "page1.jpg", "page01.jpg", "cover.jpg"];

        Assert.Equal(["cover.jpg", "page1.jpg", "page01.jpg", "Page2.jpg", "page10.jpg"], names.Order(NaturalStringComparer.Instance).ToArray());
    }

    [Fact]
    public void EpubPackage_EncryptedEntry_IsNotValid()
    {
        // The container of an EPUB book cannot use the encryption of the zip format, here the strong encryption (bits 0 and 6)
        var epub = TestFiles.PatchZipEntry(TestFiles.CreateTextEpub(), "META-INF/container.xml", flags: 0x41);
        using var archive = new ZipArchive(new MemoryStream(epub), ZipArchiveMode.Read);

#if NET11_0_OR_GREATER
        Assert.Throws<InvalidDataException>(() => Epub.EpubPackage.Read(archive));
#else
        // ZipArchive of .NET 10 ignores the encryption flags: it reads the content as is
        Assert.NotNull(Epub.EpubPackage.Read(archive));
#endif
    }

    [Fact]
    public void ArchiveInput_LinksThatAreNotPagesAreNotRead()
    {
        // Symbolic links whose content cannot be read: only the link whose name is the name of an image is read
        var image = TestFiles.CreateImage(2, 2, ImageFormat.Png);
        var zip = TestFiles.CreateZip(("page1.png", image), ("notes.txt", "page1.png"u8.ToArray()), ("__MACOSX/page2.png", "page1.png"u8.ToArray()));
        zip = TestFiles.PatchZipEntry(zip, "notes.txt", method: 17496, unixMode: 0xA1FF);
        zip = TestFiles.PatchZipEntry(zip, "__MACOSX/page2.png", method: 17496, unixMode: 0xA1FF);
        using (var archive = Compression.ArchiveFile.Open(new MemoryStream(zip)))
        {
            Assert.Equal(["page1.png"], Inputs.ArchiveInputDocument.GetPageEntries(archive).Select(entry => entry.FullName).ToArray());
        }

        zip = TestFiles.PatchZipEntry(TestFiles.CreateZip(("page1.png", image), ("page2.png", "page1.png"u8.ToArray())), "page2.png", method: 17496, unixMode: 0xA1FF);
        using (var archive = Compression.ArchiveFile.Open(new MemoryStream(zip)))
        {
            Assert.Throws<NotSupportedException>(() => Inputs.ArchiveInputDocument.GetPageEntries(archive).ToArray());
        }
    }

    [Fact]
    public void EpubPackage_ParseXml_InvalidVersion_IsNotValid()
    {
        // The XML reader reads the declaration, XmlDocument rejects its version
        Assert.Throws<InvalidDataException>(() => Epub.EpubPackage.ParseXml("<?xml version=\"1.0x\"?><a/>"u8.ToArray(), "a.xml"));
    }

    [Theory]
    [InlineData("OEBPS/content.opf", "text/ch1.xhtml", "OEBPS/text/ch1.xhtml")]
    [InlineData("OEBPS/text/ch1.xhtml", "../images/a%20b.png#frag", "OEBPS/images/a b.png")]
    [InlineData("content.opf", "./a.xhtml", "a.xhtml")]
    [InlineData("OEBPS/content.opf", "../../escape.xhtml", null)]
    [InlineData("OEBPS/content.opf", "/absolute.xhtml", null)]
    [InlineData("OEBPS/content.opf", "https://example.com/a.png", null)]
    public void EpubPackage_ResolvePath(string basePath, string reference, string? expected)
    {
        Assert.Equal(expected, Epub.EpubPackage.ResolvePath(basePath, reference));
    }

    [Fact]
    public void DetectFormat_DngWhoseVersionTagIsPastTheFirstBytes()
    {
        // The DNGVersion tag of the first directory is past the first 68 bytes: the file is still a DNG file
        var dng = TestFiles.CreateImage(4, 4, ImageFormat.Dng);
        var directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(dng.AsSpan(4));
        var entryCount = BinaryPrimitives.ReadUInt16LittleEndian(dng.AsSpan((int)directoryOffset));
        Assert.True(directoryOffset + 2 + (entryCount * 12) > 68);

        using var stream = new MemoryStream(dng);
        Assert.Equal(ImageFormat.Dng, Converter.DetectFormat(stream, "photo.bin")?.ImageFormat);
        Assert.Equal(0, stream.Position);
    }

    [Theory]
    [InlineData("tiny.png", "PNG")]
    [InlineData("doc.bin", "PDF")]
    [InlineData("book.bin", "EPUB")]
    [InlineData("book.bin", "MOBI")]
    [InlineData("book.prc", "MOBI")]
    [InlineData("archive.zip", "Zip")]
    [InlineData("archive.bin", "Zip")]
    [InlineData("comic.cbz", "CBZ")]
    [InlineData("comic.cb7", "CB7")]
    [InlineData("comic.cbt", "CBT")]
    [InlineData("comic.cbr", "CBR")]
    [InlineData("data.bin", "7z")]
    [InlineData("data.dat", "RAR")]
    [InlineData("data.tar", "Tar")]
    [InlineData("data.tgz", "TarGz")]
    [InlineData("renamed.cbz", "CBR")]
    public void DetectFormat(string fileName, string expected)
    {
        (string, byte[])[] entries = [("a.png", TestFiles.CreateImage(1, 1, ImageFormat.Png))];
        var content = (expected, Path.GetExtension(fileName)) switch
        {
            ("PNG", _) => TestFiles.CreateImage(1, 1, ImageFormat.Png),
            ("PDF", _) => TestFiles.CreatePdf(1),
            ("EPUB", _) => TestFiles.CreateImageEpub(),
            ("MOBI", _) => TestFiles.CreateTextMobi(),
            ("7z" or "CB7", _) => TestFiles.CreateSevenZip(entries),
            ("RAR" or "CBR", _) => TestFiles.CreateRar(entries),
            ("Tar" or "CBT", _) => TestFiles.CreateTar(gzip: false, entries),
            ("TarGz", _) => TestFiles.CreateTar(gzip: true, entries),
            _ => TestFiles.CreateZip(entries),
        };

        using var stream = new MemoryStream(content);
        Assert.Equal(expected, Converter.DetectFormat(stream, fileName)?.Name, StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("book.tar.gz", "book", "TarGz")]
    [InlineData("book.TGZ", "book", "TarGz")]
    [InlineData("book.tar", "book", "Tar")]
    [InlineData("my.book.cb7", "my.book", "CB7")]
    [InlineData("notes.txt", "notes", null)]
    public void FileFormat_FromFileName(string fileName, string expectedName, string? expectedFormat)
    {
        Assert.Equal(expectedFormat, FileFormat.FromFileName(fileName)?.Name);
        Assert.Equal(expectedName, FileFormat.GetNameWithoutExtension(fileName));
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("7z")]
    [InlineData("tar")]
    [InlineData("tar.gz")]
    [InlineData("tar.bz2")]
    [InlineData("tar.xz")]
    [InlineData("tar.lzma")]
    [InlineData("tar.lz")]
    public async Task Archive_CopiesTheEntries(string extension)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "data.zip", TestFiles.CreateZip(("docs/", []), ("docs/readme.txt", "Hello"u8.ToArray()), ("a.txt", "Content of a"u8.ToArray())));

        var (exitCode, console) = await RunAsync(input, "--output-format", extension, "-o", temp.GetFullPath("out/{name}.{ext}"));

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        var output = temp.GetFullPath("out/data." + extension);
        Assert.Equal(output.Value, console.Output.Trim());
        Assert.Equal(new Dictionary<string, string?>(StringComparer.Ordinal) { ["docs"] = null, ["docs/readme.txt"] = "Hello", ["a.txt"] = "Content of a" }, ReadArchive(output));
    }

    [Fact]
    public async Task Archive_KeepsTheTimesAndTheLinks()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "data.tar.gz", TestFiles.CreateTar(gzip: true, ("a.txt", "A"u8.ToArray()), ("link -> a.txt", [])));

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("{name}.zip"))).ExitCode);

        Assert.Equal(new Dictionary<string, string?>(StringComparer.Ordinal) { ["a.txt"] = "A", ["link"] = "-> a.txt" }, ReadArchive(temp.GetFullPath("data.zip")));
        using var archive = Compression.ArchiveFile.Open(temp.GetFullPath("data.zip"));
        Assert.Equal(new DateTimeOffset(2024, 5, 6, 7, 8, 10, TimeSpan.Zero), archive.GetEntry("a.txt")!.LastWriteTime?.ToUniversalTime());
    }

    [Fact]
    public async Task Archive_SkipsTheLinksTheOutputCannotStore()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "data.tar", TestFiles.CreateTar(gzip: false, ("a.txt", "A"u8.ToArray()), ("link -> a.txt", [])));

        var (exitCode, console) = await RunAsync(input, "--output-format", "7z");

        Assert.Equal(0, exitCode);
        Assert.Contains("The symbolic link 'link' is skipped", console.Error);
        Assert.Equal(new Dictionary<string, string?>(StringComparer.Ordinal) { ["a.txt"] = "A" }, ReadArchive(temp.GetFullPath("data.7z")));
    }

    [Theory]
    [InlineData("a\0b")]
    [InlineData("a\nb")]
    public async Task Archive_SkipsTheLinksATarArchiveCannotStore(string target)
    {
        // The target of a link in a zip archive is its content: a tar archive cannot store one with a null character or a line feed
        await using var temp = TemporaryDirectory.Create();
        using var zip = new MemoryStream();
        using (var archive = new Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var stream = archive.CreateEntry("a.txt").Open())
            {
                stream.Write("A"u8);
            }

            archive.CreateSymbolicLinkEntry("link", target);
        }

        var input = await WriteFileAsync(temp, "data.zip", zip.ToArray());

        var (exitCode, console) = await RunAsync(input, "--output-format", "tar");

        Assert.Equal(0, exitCode);
        Assert.Contains("The symbolic link 'link' is skipped", console.Error);
        Assert.Equal(new Dictionary<string, string?>(StringComparer.Ordinal) { ["a.txt"] = "A" }, ReadArchive(temp.GetFullPath("data.tar")));
    }

    [Fact]
    public async Task Archive_ANameWithALineFeedCannotBeConvertedToTar()
    {
        await using var temp = TemporaryDirectory.Create();
        using var zip = new MemoryStream();
        using (var archive = new Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            using var stream = archive.CreateEntry("a\nb.txt").Open();
            stream.Write("A"u8);
        }

        var input = await WriteFileAsync(temp, "data.zip", zip.ToArray());

        var (exitCode, console) = await RunAsync(input, "--output-format", "tar");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("it contains a null character or a line feed", console.Error);
    }

    [Fact]
    public async Task Archive_KeepsTheModeOfTheFolders()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "data.tar", TestFiles.CreateTar(gzip: false, ("dir/", []), ("dir/a.txt", "A"u8.ToArray())));

        foreach (var extension in new[] { "zip", "7z", "tar.gz" })
        {
            Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("out/{name}." + extension))).ExitCode);
            using var archive = Compression.ArchiveFile.Open(temp.GetFullPath("out/data." + extension));
            var directory = archive.Entries.Single(entry => entry.IsDirectory);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, directory.UnixFileMode);
        }
    }

    [Fact]
    public async Task Output_KeepsAnExistingTemporaryFile()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "a.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));
        await WriteFileAsync(temp, "a.pdf.tmp", "user data"u8.ToArray());
        await WriteFileAsync(temp, "a.zip.tmp", "user data"u8.ToArray());

        Assert.Equal(0, (await RunAsync(input, "--output-format", "pdf")).ExitCode);
        Assert.Equal(0, (await RunAsync(temp.GetFullPath("a.pdf"), "-o", temp.GetFullPath("a.cbz"))).ExitCode);

        Assert.Equal("user data", File.ReadAllText(temp.GetFullPath("a.pdf.tmp")));
        Assert.Equal("user data", File.ReadAllText(temp.GetFullPath("a.zip.tmp")));
        Assert.Equal(["a.cbz", "a.pdf", "a.pdf.tmp", "a.png", "a.zip.tmp"], Directory.GetFiles(temp.FullPath).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task Output_KeepsThePermissionsOfTheReplacedFile()
    {
        // Windows has no Unix permissions
        if (OperatingSystem.IsWindows())
            return;

        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "a.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));
        var output = await WriteFileAsync(temp, "a.pdf", "private"u8.ToArray());
        File.SetUnixFileMode(output, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        Assert.Equal(0, (await RunAsync(input, "--output-format", "pdf", "--overwrite")).ExitCode);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(output));
        Assert.HasCount(1, PdfDocument.Open(File.ReadAllBytes(output)).Pages);
    }

    [Fact]
    public async Task Output_LongFileName()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "a.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));

        // 250 characters: the temporary file must not add the name of the output to its own name
        var name = new string('n', 246) + ".pdf";
        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath(name))).ExitCode);
        Assert.True(File.Exists(temp.GetFullPath(name)));
    }

    [Fact]
    public async Task Output_LinkToTheInputIsRejected()
    {
        await using var temp = TemporaryDirectory.Create();
        var content = TestFiles.CreateImage(10, 10, ImageFormat.Png);
        var input = await WriteFileAsync(temp, "in/a.png", content);
        File.CreateSymbolicLink(temp.GetFullPath("out.jpg"), input);
        Directory.CreateSymbolicLink(temp.GetFullPath("linked"), temp.GetFullPath("in"));

        // The link of the output file, and the link of a parent folder of the output file
        var (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("out.jpg"), "--overwrite");
        Assert.Equal(1, exitCode);
        Assert.Contains("is the input file", console.Error);

        (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("linked/a.png"), "--overwrite");
        Assert.Equal(1, exitCode);
        Assert.Contains("is the input file", console.Error);

        Assert.Equal(content, File.ReadAllBytes(input));
    }

    [Fact]
    public async Task Output_ReplacesALinkInsteadOfItsTarget()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "a.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));
        var other = await WriteFileAsync(temp, "other.txt", "other file"u8.ToArray());
        File.CreateSymbolicLink(temp.GetFullPath("a.jpg"), other);

        Assert.Equal(0, (await RunAsync(input, "--output-format", "jpg", "--overwrite")).ExitCode);

        Assert.Equal("other file", File.ReadAllText(other));
        Assert.Null(new FileInfo(temp.GetFullPath("a.jpg")).LinkTarget);
        Assert.Equal(ImageFormat.Jpeg, Identify(temp.GetFullPath("a.jpg")).Format);
    }

    [Fact]
    public async Task ImagesToPdf_AppliesTheOrientation()
    {
        await using var temp = TemporaryDirectory.Create();

        // Stored as 40x20, displayed as 20x40
        var input = await WriteFileAsync(temp, "photo.jpg", TestFiles.CreateOrientedJpeg(40, 20, Imaging.Metadata.ExifOrientation.RightTop));
        Assert.Equal(Imaging.Metadata.ExifOrientation.RightTop, Identify(input).Metadata.Orientation);

        Assert.Equal(0, (await RunAsync(input, "--output-format", "pdf")).ExitCode);

        var page = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("photo.pdf"))).Pages[0];
        Assert.Equal(15, page.MediaBox.Width, 0.01);
        Assert.Equal(30, page.MediaBox.Height, 0.01);
        var image = page.GetImages().Single();
        Assert.Equal(20, image.Width);
        Assert.Equal(40, image.Height);
    }

    [Fact]
    public async Task ComicImageFormat_EncoderOptionsEncodeTheImagesAgain()
    {
        await using var temp = TemporaryDirectory.Create();
        var jpeg = TestFiles.CreateImage(64, 64, ImageFormat.Jpeg);
        var input = await WriteFileAsync(temp, "a.jpg", jpeg);

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("copy.cbz"), "--comic-image-format", "jpeg")).ExitCode);
        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("low.cbz"), "--comic-image-format", "jpeg", "--jpeg-quality", "5")).ExitCode);

        static byte[] ReadPage(FullPath path)
        {
            using var archive = new System.IO.Compression.ZipArchive(File.OpenRead(path));
            using var stream = archive.Entries.Single().Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        Assert.Equal(jpeg, ReadPage(temp.GetFullPath("copy.cbz")));
        Assert.NotEqual(jpeg, ReadPage(temp.GetFullPath("low.cbz")));
    }

    [Fact]
    public async Task SvgEpubToPdf_LaysOutTheSvgPages()
    {
        await using var temp = TemporaryDirectory.Create();
        const string Svg = """<svg xmlns="http://www.w3.org/2000/svg" width="100" height="100"><rect width="100" height="50" fill="red"/></svg>""";
        var svgPage = await WriteFileAsync(temp, "svg-page.epub", TestFiles.CreateEpub([("page.svg", Svg)]));
        var svgImage = await WriteFileAsync(temp, "svg-image.epub", TestFiles.CreateEpub([("page.xhtml", TestFiles.CreateXhtml("""<img src="image.svg" alt=""/>"""))], [("image.svg", Encoding.UTF8.GetBytes(Svg))]));

        var (exitCode, console) = await RunAsync(svgPage, svgImage, "--output-format", "pdf", "--per-input");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        Assert.NotEmpty(PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("svg-page.pdf"))).Pages);
        Assert.NotEmpty(PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("svg-image.pdf"))).Pages);
    }

    [Fact]
    public async Task RarToZip()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "data.rar", TestFiles.CreateRar(("a.txt", "A"u8.ToArray()), ("dir/b.txt", "B"u8.ToArray())));

        Assert.Equal(0, (await RunAsync(input, "--output-format", "zip")).ExitCode);

        Assert.Equal(new Dictionary<string, string?>(StringComparer.Ordinal) { ["a.txt"] = "A", ["dir/b.txt"] = "B" }, ReadArchive(temp.GetFullPath("data.zip")));
    }

    [Fact]
    public async Task Archive_WithPassword()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "data.zip", TestFiles.CreateZip(("a.txt", "Secret"u8.ToArray())));

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("encrypted.zip"), "--zip-password", "pass")).ExitCode);
        Assert.Throws<Compression.ArchivePasswordException>(() => ReadArchive(temp.GetFullPath("encrypted.zip")));
        Assert.Equal("Secret", ReadArchive(temp.GetFullPath("encrypted.zip"), password: "pass")["a.txt"]);

        // The password of the input is needed to read it
        var (exitCode, console) = await RunAsync(temp.GetFullPath("encrypted.zip"), "--output-format", "7z");
        Assert.Equal(1, exitCode);
        Assert.NotEmpty(console.Error);

        Assert.Equal(0, (await RunAsync(temp.GetFullPath("encrypted.zip"), "--output-format", "7z", "--archive-password", "pass", "--7z-password", "other", "--7z-encrypt-headers")).ExitCode);
        Assert.Throws<Compression.ArchivePasswordException>(() => ReadArchive(temp.GetFullPath("encrypted.7z")));
        Assert.Equal("Secret", ReadArchive(temp.GetFullPath("encrypted.7z"), password: "other")["a.txt"]);
    }

    [Fact]
    public async Task Archive_FromAFileThatIsNotAnArchive()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "doc.pdf", TestFiles.CreatePdf(1));

        var (exitCode, console) = await RunAsync(input, "--output-format", "zip");

        Assert.Equal(1, exitCode);
        Assert.Contains("cannot be converted to an archive", console.Error);
    }

    [Fact]
    public async Task CbrToPdfAndCbz()
    {
        await using var temp = TemporaryDirectory.Create();
        var jpeg = TestFiles.CreateImage(30, 40, ImageFormat.Jpeg);
        var input = await WriteFileAsync(temp, "comic.cbr", TestFiles.CreateRar(("page10.jpg", jpeg), ("page2.png", TestFiles.CreateImage(30, 40, ImageFormat.Png)), ("ComicInfo.xml", "<ComicInfo/>"u8.ToArray())));

        Assert.Equal(0, (await RunAsync(input, "--output-format", "pdf")).ExitCode);
        Assert.HasCount(2, PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("comic.pdf"))).Pages);

        Assert.Equal(0, (await RunAsync(input, "--output-format", "cbz")).ExitCode);
        using var archive = ZipFile.OpenRead(temp.GetFullPath("comic.cbz"));
        Assert.Equal(["0001.png", "0002.jpg"], archive.Entries.Select(entry => entry.FullName).ToArray());
    }

    [Theory]
    [InlineData("cb7", Compression.ArchiveFormat.SevenZip)]
    [InlineData("cbt", Compression.ArchiveFormat.Tar)]
    [InlineData("cbz", Compression.ArchiveFormat.Zip)]
    public async Task ImagesToComic(string extension, Compression.ArchiveFormat expectedFormat)
    {
        await using var temp = TemporaryDirectory.Create();
        var jpeg = TestFiles.CreateImage(30, 40, ImageFormat.Jpeg);
        await WriteFileAsync(temp, "in/1.jpg", jpeg);
        await WriteFileAsync(temp, "in/2.jpg", jpeg);

        Assert.Equal(0, (await RunAsync(temp.GetFullPath("in") + "/*", "-o", temp.GetFullPath("comic." + extension))).ExitCode);

        var output = temp.GetFullPath("comic." + extension);
        Assert.Equal(expectedFormat, Compression.ArchiveFile.DetectFormat(output).Format);
        using (var archive = Compression.ArchiveFile.Open(output))
        {
            Assert.Equal(["0001.jpg", "0002.jpg"], archive.Entries.Select(entry => entry.FullName).ToArray());
        }

        // The comic book archive converts back to images
        Assert.Equal(0, (await RunAsync(output, "-o", temp.GetFullPath("out/{page}.png"))).ExitCode);
        Assert.True(File.Exists(temp.GetFullPath("out/1.png")));
        Assert.True(File.Exists(temp.GetFullPath("out/2.png")));
    }

    [Fact]
    public async Task ComicToArchive_CopiesTheEntries()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "comic.cbr", TestFiles.CreateRar(("1.png", TestFiles.CreateImage(2, 2, ImageFormat.Png)), ("ComicInfo.xml", "<ComicInfo/>"u8.ToArray())));

        Assert.Equal(0, (await RunAsync(input, "--output-format", "zip")).ExitCode);

        Assert.Equal(["1.png", "ComicInfo.xml"], ReadArchive(temp.GetFullPath("comic.zip")).Keys.ToArray());
    }

    [Fact]
    public async Task Image_MetadataTheOutputCannotStoreAreLeftOut()
    {
        await using var temp = TemporaryDirectory.Create();
        using (var image = new Image<Rgba32>(10, 5, new Rgba32(200, 30, 30)))
        {
            image.Metadata.Orientation = Imaging.Metadata.ExifOrientation.RightTop;
            image.Metadata.XmpProfile = new Imaging.Metadata.XmpProfile(new Imaging.Metadata.MetadataBlob("""<x:xmpmeta xmlns:x="adobe:ns:meta/"/>"""u8));
            image.Metadata.IccProfile = Imaging.Metadata.IccProfile.DisplayP3;
            image.Metadata.Resolution = new Imaging.Metadata.ImageResolution(300, 300);
            image.Metadata.TextEntries.Add(new Imaging.Metadata.ImageTextEntry(Imaging.Metadata.ImageTextEntry.CommentKeyword, "A comment"));
            image.Save(temp.GetFullPath("photo.png"));
        }

        foreach (var format in FileFormat.All.Where(format => format is { Kind: FileFormatKind.Image, CanWrite: true }))
        {
            var output = temp.GetFullPath("out" + format.DefaultExtension);
            var (exitCode, console) = await RunAsync(temp.GetFullPath("photo.png"), "-o", output, "--output-format", format.Name);

            Assert.True(exitCode is 0, $"{format.Name}: {console.Error}");

            // The image is turned as it is displayed, whether the output stores the orientation or not
            using var converted = Image.Load(output);
            converted.AutoOrient(XunitCancellationToken);
            Assert.True(converted.Size == new Size(5, 10), $"{format.Name}: {converted.Size.Width}x{converted.Size.Height}");
        }
    }

    [Fact]
    public async Task Image_OrientationIsAppliedBeforeTheMaximumSize()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "photo.jpg", TestFiles.CreateOrientedJpeg(200, 100, Imaging.Metadata.ExifOrientation.RightTop));

        foreach (var extension in new[] { ".png", ".jpg", ".tiff", ".bmp" })
        {
            var output = temp.GetFullPath("out" + extension);
            Assert.Equal(0, (await RunAsync(input, "-o", output, "--max-width", "50")).ExitCode);
            Assert.Equal(new Size(50, 100), Identify(output).Size);
        }
    }

    [Fact]
    public async Task AnimatedImage_ToAFormatWithoutAnimation_ConvertsTheFirstFrame()
    {
        await using var temp = TemporaryDirectory.Create();
        using (var image = new Image<Rgba32>(10, 5, new Rgba32(255, 0, 0)))
        using (var second = new Image<Rgba32>(10, 5, new Rgba32(0, 0, 255)))
        {
            image.AppendFrame(second.Frames[0]);
            image.Animation = new Imaging.Metadata.AnimationMetadata();
            image.Save(temp.GetFullPath("animation.gif"));
        }

        foreach (var name in new[] { "out.jpg", "out.pdf", "out.bmp" })
        {
            var (exitCode, console) = await RunAsync(temp.GetFullPath("animation.gif"), "-o", temp.GetFullPath(name));
            Assert.Equal(0, exitCode);
            Assert.Contains("animation.gif: the image is animated", console.Error);
        }

        var (webpExitCode, webpConsole) = await RunAsync(temp.GetFullPath("animation.gif"), "-o", temp.GetFullPath("out.webp"));
        Assert.Equal(0, webpExitCode);
        Assert.Empty(webpConsole.Error);
        using var webp = Image.Load(temp.GetFullPath("out.webp"));
        Assert.Equal(2, webp.Frames.Count);
    }

    [Fact]
    public async Task Epub_StyleSheetsThatAreTooLargeAreNotLoaded()
    {
        await using var temp = TemporaryDirectory.Create();
        var large = new byte[20 * 1024 * 1024];
        large.AsSpan().Fill((byte)' ');
        "h1{display:none}"u8.CopyTo(large);
        const string Head = """<html xmlns="http://www.w3.org/1999/xhtml"><head><title>Page</title>""";
        var input = await WriteFileAsync(temp, "book.epub", TestFiles.CreateEpub(
        [
            ("chapter1.xhtml", Head + """<link rel="stylesheet" href="large1.css"/><link rel="stylesheet" href="large2.css"/><link rel="stylesheet" href="large2.css?1"/><link rel="stylesheet" href="small.css"/></head><body><h1>First</h1><h2>Second</h2><h3>Third</h3></body></html>"""),
            ("chapter2.xhtml", Head + """<link rel="stylesheet" href="large2.css"/></head><body><h1>First</h1><h2>Second</h2></body></html>"""),
        ],
        [("large1.css", large), ("large2.css", [.. "h2{display:none}"u8, .. large.AsSpan(16)]), ("small.css", "h3{display:none}"u8.ToArray())]));

        var (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("out.pdf"));

        // The limit is the one of a document: the second document loads the style sheet that the first one does not
        Assert.Equal(0, exitCode);
        Assert.Contains("the style sheet 'OEBPS/large2.css' is not loaded", console.Error);
        Assert.DoesNotContain("large1.css", console.Error);
        Assert.DoesNotContain("small.css", console.Error);
        var pages = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf"))).Pages.Select(page => page.ExtractText().Trim()).ToList();
        Assert.Equal(["Second", "First"], pages);
    }

    [Fact]
    public async Task Epub_DocumentsThatAreNotWellFormedAreReadAsHtml()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "book.epub", TestFiles.CreateEpub(
        [
            ("valid.xhtml", TestFiles.CreateXhtml("<p>First chapter</p>")),
            ("invalid.xhtml", """<?xml version="1.0" encoding="UTF-8"?><html xmlns="http://www.w3.org/1999/xhtml"><head><title/><script/></head><body><a id="start"/><p>Second & last<br>chapter é</body></html>"""),
        ]));

        var (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("out.pdf"));

        Assert.Equal(0, exitCode);
        Assert.Contains("'OEBPS/invalid.xhtml' is not valid XML", console.Error);
        Assert.DoesNotContain("'OEBPS/valid.xhtml'", console.Error);
        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf")));
        Assert.HasCount(2, document.Pages);
        var text = document.Pages[1].ExtractText();
        Assert.Contains("Second & last", text);
        Assert.Contains("chapter é", text);
    }

    [Theory]
    [InlineData("http://www.w3.org/2001/04/xmlenc#aes256-cbc", "OEBPS/chapter1.xhtml", true)]
    [InlineData("http://www.idpf.org/2008/embedding", "OEBPS/fonts/font.otf", false)]
    [InlineData("http://ns.adobe.com/pdf/enc#RC", "OEBPS/fonts/font.otf", false)]
    [InlineData("http://www.w3.org/2001/04/xmlenc#aes256-cbc", "OEBPS/images/unused.png", false)]
    public async Task Epub_ProtectedByDrm(string algorithm, string path, bool isProtected)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "book.epub", TestFiles.AddZipEntry(TestFiles.CreateEpub([("chapter1.xhtml", TestFiles.CreateXhtml("<p>Text</p>"))]), "META-INF/encryption.xml", Encoding.UTF8.GetBytes($"""
            <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container" xmlns:enc="http://www.w3.org/2001/04/xmlenc#">
              <enc:EncryptedData><enc:EncryptionMethod Algorithm="{algorithm}"/><enc:CipherData><enc:CipherReference URI="{path}"/></enc:CipherData></enc:EncryptedData>
            </encryption>
            """)));

        var (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("out.pdf"));

        Assert.Equal(isProtected ? 1 : 0, exitCode);
        Assert.Equal(isProtected, console.Error.Contains("protected by DRM", StringComparison.Ordinal));
        Assert.Equal(!isProtected, File.Exists(temp.GetFullPath("out.pdf")));
    }

    [Fact]
    public async Task Epub_MissingDocumentsAreReportedAndAllTheAuthorsAreCopied()
    {
        await using var temp = TemporaryDirectory.Create();
        var epub = TestFiles.CreateEpub([("chapter1.xhtml", TestFiles.CreateXhtml("<p>Text</p>"))]);
        epub = TestFiles.ReplaceInZipEntry(epub, "OEBPS/content.opf", text => text
            .Replace("<dc:creator>Test author</dc:creator>", "<dc:creator>Alice</dc:creator><dc:creator>Bob</dc:creator>", StringComparison.Ordinal)
            .Replace("</manifest>", """<item id="lost" href="lost.xhtml" media-type="application/xhtml+xml"/></manifest>""", StringComparison.Ordinal)
            .Replace("</spine>", """<itemref idref="lost"/><itemref idref="unknown"/></spine>""", StringComparison.Ordinal));
        var input = await WriteFileAsync(temp, "book.epub", epub);

        var (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("out.pdf"));

        Assert.Equal(0, exitCode);
        Assert.Contains("'OEBPS/lost.xhtml'", console.Error);
        Assert.Contains("'unknown'", console.Error);
        Assert.Equal("Alice, Bob", PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf"))).Information.Author);
    }

    [Fact]
    public void EpubPackage_ParseXml_NestedTooDeeply()
    {
        var xml = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<a>", 100_000)) + string.Concat(Enumerable.Repeat("</a>", 100_000)));

        Assert.Throws<InvalidDataException>(() => Epub.EpubPackage.ParseXml(xml, "content.opf"));
    }

    [Fact]
    public async Task DeeplyNestedElements_DoNotCrash()
    {
        // The depth that the layout supports depends on the size of the stack frames: smaller in a Release build
        await using var temp = TemporaryDirectory.Create();
        const int Depth = 20_000;
        var html = await WriteFileAsync(temp, "deep.html", Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<div>", Depth)) + "Text"));

        var (exitCode, console) = await RunAsync(html, "-o", temp.GetFullPath("html.pdf"));

        Assert.Equal(exitCode is 0, File.Exists(temp.GetFullPath("html.pdf")));
        if (exitCode is not 0)
        {
            Assert.Equal(1, exitCode);
            Assert.Contains("deep.html: The elements of the document are nested too deeply", console.Error);
        }
    }

    [Fact]
    public void ConversionErrors_ElementsNestedTooDeeply()
    {
        var exception = new InsufficientExecutionStackException();

        Assert.True(ConversionErrors.IsFileError(exception));
        Assert.EndsWith("deep.html: The elements of the document are nested too deeply", ConversionErrors.AddInput(exception, FullPath.FromPath("deep.html")).Message);
    }

    [Fact]
    public async Task Html_RefreshDoesNotReplaceTheDocument()
    {
        await using var temp = TemporaryDirectory.Create();
        await WriteFileAsync(temp, "other.html", "<p>Other document</p>"u8.ToArray());
        var input = await WriteFileAsync(temp, "page.html", """<head><meta http-equiv="refresh" content="0; url=other.html"></head><p>First document</p>"""u8.ToArray());

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("out.pdf"))).ExitCode);

        Assert.Contains("First document", PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf"))).Pages[0].ExtractText());
    }

    [Fact]
    public async Task Cancellation_StopsBetweenTheOutputs()
    {
        await using var temp = TemporaryDirectory.Create();
        var first = await WriteFileAsync(temp, "in/1.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));
        var second = await WriteFileAsync(temp, "in/2.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));
        var console = new ConsoleHelper(testOutputHelper);
        using var cancellation = new CancellationTokenSource();

        // Canceled when the path of the first output is written
        using var output = new CancelingWriter(cancellation);
        var exitCode = await Program.MainImpl([first, second, "-o", temp.GetFullPath("out/{name}.jpg")], configuration =>
        {
            console.ConfigureConsole(configuration);
            configuration.Output = output;
        }, cancellation.Token);

        Assert.Equal(Program.CanceledExitCode, exitCode);
        Assert.Contains(Program.CanceledMessage, console.Error);
        Assert.Equal(["1.jpg"], Directory.GetFiles(temp.GetFullPath("out")).Select(Path.GetFileName).ToArray());
    }

    [Theory]
    [InlineData("out.pdf")]
    [InlineData("out.zip")]
    [InlineData("out.mbox")]
    [InlineData("out.html")]
    [InlineData("out.cbz")]
    public async Task Cancellation_LeavesNoFile(string outputName)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = outputName switch
        {
            "out.zip" => await WriteFileAsync(temp, "in/a.tar", TestFiles.CreateTar(gzip: false, ("a.txt", "text"u8.ToArray()))),
            "out.mbox" => await WriteFileAsync(temp, "in/a.eml", TestFiles.CreateEml("Subject")),
            "out.html" => await WriteFileAsync(temp, "in/a.md", "# Title"u8.ToArray()),
            _ => await WriteFileAsync(temp, "in/a.png", TestFiles.CreateImage(10, 10, ImageFormat.Png)),
        };
        var console = new ConsoleHelper(testOutputHelper);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var exitCode = await Program.MainImpl([input, "-o", temp.GetFullPath("out/" + outputName)], console.ConfigureConsole, cancellation.Token);

        Assert.NotEqual(0, exitCode);
        Assert.False(Directory.Exists(temp.GetFullPath("out")) && Directory.EnumerateFileSystemEntries(temp.GetFullPath("out")).Any());
    }

    [Fact]
    public async Task EpubToPdf_LinksGoToThePages()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "book.epub", TestFiles.CreateEpub(
        [
            ("text/toc.xhtml", TestFiles.CreateXhtml("""<h1>Contents</h1><p><a href="chapter%201.xhtml">One</a></p><p><a href="chapter2.xhtml#s%C3%A9ction">Two</a></p><p><a href="missing.xhtml">Missing</a></p><p><a href="https://example.com/a?b#c">Site</a></p>""")),
            ("text/chapter 1.xhtml", TestFiles.CreateXhtml("<h1>First</h1>")),
            ("text/chapter2.xhtml", TestFiles.CreateXhtml("""<h1>Second</h1><div style="break-before: page"><a id="séction"></a>Section</div>""")),
        ]));

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("out.pdf"))).ExitCode);

        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf")));
        Assert.HasCount(4, document.Pages);
        var links = document.Pages[0].Annotations.OfType<PdfLinkAnnotation>().ToList();
        Assert.Equal([1, 3], links.Where(link => link.Destination is not null).Select(link => document.Pages.IndexOf(link.Destination!.Page)).ToArray());
        Assert.Equal(["https://example.com/a?b#c"], links.Where(link => link.Uri is not null).Select(link => link.Uri!.OriginalString).ToArray());
        Assert.Equal(["Contents", "First", "Second"], document.Outlines.Select(item => item.Title).ToArray());
        Assert.Equal([0, 1, 2], document.Outlines.Select(item => document.Pages.IndexOf(item.Destination!.Page)).ToArray());
    }

    [Fact]
    public async Task Kf8ToPdf_LinksGoToThePages()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "book.azw3", TestFiles.CreateTextKf8());

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("out.pdf"))).ExitCode);

        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf")));
        var links = document.Pages.SelectMany(page => page.Annotations.OfType<PdfLinkAnnotation>()).ToList();
        Assert.NotEmpty(links);
        Assert.All(links, link => Assert.True(link.Destination is not null || !link.Uri!.OriginalString.Contains(".invalid", StringComparison.Ordinal)));
        Assert.Contains(links, link => link.Destination is not null && document.Pages.IndexOf(link.Destination.Page) > 0);
    }

    [Fact]
    public async Task MergedHtmlDocuments_LinksGoToThePagesOrToTheFiles()
    {
        await using var temp = TemporaryDirectory.Create();
        var first = await WriteFileAsync(temp, "docs/a.html", """<title>Doc A</title><h1>A</h1><p><a href="b.html#target">B</a></p><p><a href="notes%20c.txt?x#y">C</a></p><p><a href="missing.txt">D</a></p>"""u8.ToArray());
        var second = await WriteFileAsync(temp, "docs/b.html", """<title>Doc B</title><h1>B</h1><h2 id="target">Target</h2>"""u8.ToArray());
        await WriteFileAsync(temp, "docs/notes c.txt", "text"u8.ToArray());

        Assert.Equal(0, (await RunAsync(first, second, "-o", temp.GetFullPath("out/out.pdf"))).ExitCode);

        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out/out.pdf")));
        var links = document.Pages[0].Annotations.OfType<PdfLinkAnnotation>().ToList();
        Assert.HasCount(2, links);
        Assert.Equal(1, document.Pages.IndexOf(links.Single(link => link.Destination is not null).Destination!.Page));
        Assert.Equal("../docs/notes%20c.txt?x#y", links.Single(link => link.Destination is null).Uri!.OriginalString);

        // Each document has an item with its title
        Assert.Equal(["Doc A", "Doc B"], document.Outlines.Select(item => item.Title).ToArray());
        Assert.Equal(["B"], document.Outlines[1].Children.Select(item => item.Title).ToArray());
        Assert.Equal(["Target"], document.Outlines[1].Children[0].Children.Select(item => item.Title).ToArray());
    }

    private static byte[] CreateRichPdf(string name)
    {
        var document = PdfDocument.Open(TestFiles.CreatePdf(3));
        document.Information.Title = name;
        document.Information.Subject = "Subject of " + name;
        document.Language = "fr";
        document.PageLabels.Set(0, new PdfPageLabel(PdfPageLabelStyle.LowercaseRoman));
        document.PageLabels.Set(1, new PdfPageLabel(PdfPageLabelStyle.Decimal, "A-", 5));
        var part = new PdfOutlineItem("Part " + name, PdfDestination.Fit(document.Pages[0]));
        part.Children.Add(new PdfOutlineItem("Chapter " + name, PdfDestination.Xyz(document.Pages[2], 10, 200, zoom: null)) { IsBold = true });
        document.Outlines.Add(part);
        document.Form.AddTextField(document.Pages[1], "field", new PdfRectangle(20, 300, 300, 330), new PdfTextFieldOptions { Value = "Value" });
        document.EmbeddedFiles.Add("data.txt", Encoding.UTF8.GetBytes(name));
        return document.ToByteArray();
    }

    [Theory]
    [InlineData("--pdf-linearize")]
    [InlineData("--pdf-optimize")]
    [InlineData("--pdf-output-password secret")]
    [InlineData("--pages 1-3")]
    public async Task PdfToPdf_KeepsTheDocument(string options)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "doc.pdf", CreateRichPdf("One"));

        var (exitCode, console) = await RunAsync([input, "-o", temp.GetFullPath("out.pdf"), .. options.Split(' ')]);

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf")), new PdfReadOptions { Password = "secret" });
        Assert.HasCount(3, document.Pages);
        Assert.Equal("One", document.Information.Title);
        Assert.Equal("Subject of One", document.Information.Subject);
        Assert.Equal("fr", document.Language);
        Assert.Equal("Chapter One", document.Outlines[0].Children[0].Title);
        Assert.Equal(2, document.Pages.IndexOf(document.Outlines[0].Children[0].Destination!.Page));
        Assert.Equal("A-5", document.PageLabels.GetLabel(1));
        Assert.HasCount(1, document.Form.GetFields());
        Assert.Equal("One"u8.ToArray(), document.EmbeddedFiles.Single().GetData());
    }

    [Fact]
    public async Task PdfToPdf_SelectedPagesKeepTheirBookmarksAndLabels()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "doc.pdf", CreateRichPdf("One"));

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("out.pdf"), "--pages", "2-3")).ExitCode);

        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf")));
        Assert.HasCount(2, document.Pages);

        // The page of the parent is not in the output: the item is kept for its child
        var part = Assert.Single(document.Outlines);
        Assert.Null(part.Destination);
        var chapter = Assert.Single(part.Children);
        Assert.True(chapter.IsBold);
        Assert.Equal(1, document.Pages.IndexOf(chapter.Destination!.Page));
        Assert.Equal(200, chapter.Destination.Top);
        Assert.Equal(["A-5", "A-6"], new[] { document.PageLabels.GetLabel(0), document.PageLabels.GetLabel(1) });
        Assert.Equal("Subject of One", document.Information.Subject);
        Assert.HasCount(1, document.EmbeddedFiles);
    }

    [Fact]
    public async Task PdfMerge_KeepsTheBookmarksAndTheAttachments()
    {
        await using var temp = TemporaryDirectory.Create();
        var first = await WriteFileAsync(temp, "1.pdf", CreateRichPdf("One"));
        var image = await WriteFileAsync(temp, "2.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));
        var last = await WriteFileAsync(temp, "3.pdf", CreateRichPdf("Two"));

        var (exitCode, console) = await RunAsync(first, image, last, "-o", temp.GetFullPath("out.pdf"));

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf")));
        Assert.HasCount(7, document.Pages);
        Assert.Equal(["One", "Two"], document.Outlines.Select(item => item.Title).ToArray());
        Assert.Equal(6, document.Pages.IndexOf(document.Outlines[1].Children[0].Children[0].Destination!.Page));
        Assert.Equal(["i", "A-5", "A-6", "4", "i", "A-5", "A-6"], Enumerable.Range(0, 7).Select(document.PageLabels.GetLabel).ToArray());
        Assert.Equal(["data (2).txt", "data.txt"], document.EmbeddedFiles.Select(file => file.FileName).Order(StringComparer.Ordinal).ToArray());

        // PDF/A-2 does not allow the attached files
        var (archiveExitCode, _) = await RunAsync(first, "-o", temp.GetFullPath("archive.pdf"), "--pdf-conformance", "PdfA2U");
        Assert.Equal(0, archiveExitCode);
        Assert.Empty(PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("archive.pdf"))).EmbeddedFiles);

        // PDF/A-3 does
        Assert.Equal(0, (await RunAsync(first, "-o", temp.GetFullPath("archive3.pdf"), "--pdf-conformance", "PdfA3U")).ExitCode);
        Assert.HasCount(1, PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("archive3.pdf"))).EmbeddedFiles);
    }

    [Theory]
    [InlineData("--zip-password secret", "out.7z", "--zip-password only encrypts")]
    [InlineData("--7z-password secret", "out.zip", "--7z-password only encrypts")]
    [InlineData("--7z-encrypt-headers", "out.7z", "--7z-encrypt-headers needs --7z-password")]
    [InlineData("--pdf-output-password secret", "out.cbz", "--pdf-output-password only encrypts")]
    [InlineData("--pdf-owner-password secret", "out.zip", "--pdf-owner-password only encrypts")]
    [InlineData("--zip-password ", "out.zip", "is empty")]
    [InlineData("--pdf-output-password ", "out.pdf", "is empty")]
    public async Task Error_PasswordThatDoesNotEncryptTheOutput(string options, string outputName, string expectedError)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "in.cbz", TestFiles.CreateZip(("1.png", TestFiles.CreateImage(10, 10, ImageFormat.Png))));

        var (exitCode, console) = await RunAsync([input, "-o", temp.GetFullPath(outputName), .. options.Split(' ')]);

        Assert.Equal(1, exitCode);
        Assert.Contains(expectedError, console.Error);
        Assert.False(File.Exists(temp.GetFullPath(outputName)));
    }

    [Fact]
    public async Task HtmlToMarkdown_UsesTheEncodingOfTheDocument()
    {
        await using var temp = TemporaryDirectory.Create();
        var documents = new (string Name, byte[] Content, string Expected)[]
        {
            ("meta.html", Encoding.Latin1.GetBytes("""<meta charset="windows-1252"><p>Café</p>"""), "Café"),
            ("shift-jis.html", [.. """<meta charset="shift_jis"><p>"""u8, 0x93, 0xFA, 0x96, 0x7B, .. "</p>"u8], "日本"),
            ("utf-8.html", Encoding.UTF8.GetBytes("""<meta charset="utf-8"><p>Café</p>"""), "Café"),
            ("utf-8-bom.html", [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("<p>Café</p>")], "Café"),
            ("utf-16.html", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<p>Café</p>")], "Café"),
        };

        foreach (var (name, content, expected) in documents)
        {
            var input = await WriteFileAsync(temp, name, content);
            Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("out.md"), "--overwrite")).ExitCode);
            Assert.Equal(expected, (await File.ReadAllTextAsync(temp.GetFullPath("out.md"), XunitCancellationToken)).Trim());
        }
    }

    [Fact]
    public void NaturalStringComparer_KeepsTheFilesOfAFolderTogether()
    {
        string[] names = ["Chapter 1.5/1.jpg", "Chapter 1/2.jpg", "Chapter 1/10.jpg", "Chapter 1 bonus/1.jpg", "01-2.jpg", "01.jpg"];

        Assert.Equal(["01.jpg", "01-2.jpg", "Chapter 1/2.jpg", "Chapter 1/10.jpg", "Chapter 1 bonus/1.jpg", "Chapter 1.5/1.jpg"], names.Order(NaturalStringComparer.Instance).ToArray());
    }

    [Fact]
    public async Task Pages_TheNextPagesAreNotRead()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "in.cbz", TestFiles.CreateZip(("1.png", TestFiles.CreateImage(10, 10, ImageFormat.Png)), ("2.png", "not an image"u8.ToArray())));

        Assert.Equal(0, (await RunAsync(input, "--pages", "1", "-o", temp.GetFullPath("first.pdf"))).ExitCode);

        var (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("all.pdf"));
        Assert.Equal(1, exitCode);
        Assert.Contains("in.cbz", console.Error);
        Assert.Contains("2.png", console.Error);
        Assert.False(File.Exists(temp.GetFullPath("all.pdf")));
    }

    [Fact]
    public void Kf8Content_SvgImageShownManyTimes_IsLimited()
    {
        var svg = $"""<svg xmlns="http://www.w3.org/2000/svg"><desc>{new string('a', 1024 * 1024)}</desc></svg>""";
        var body = string.Concat(Enumerable.Repeat("""<img src="kindle:flow:0002?mime=image/svg+xml" alt=""/>""", 100));
        var book = Mobi.MobiBook.Read(TestFiles.CreateKf8([TestFiles.CreateKf8Xhtml(body)], ["p { margin: 0 }", svg]));

        Assert.Throws<InvalidDataException>(() => Mobi.Kf8Content.Read(book, book.Kf8!));
    }

    [Fact]
    public async Task Error_AnInputThatIsNotValidDoesNotStopTheOthers()
    {
        await using var temp = TemporaryDirectory.Create();
        var image = await WriteFileAsync(temp, "1.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));
        var truncated = await WriteFileAsync(temp, "2.png", TestFiles.CreateImage(10, 10, ImageFormat.Png)[..40]);
        var unknown = await WriteFileAsync(temp, "3.bin", "unknown"u8.ToArray());
        var last = await WriteFileAsync(temp, "4.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));

        foreach (var options in new string[][] { ["-o", temp.GetFullPath("images/{name}.jpg")], ["-o", temp.GetFullPath("documents/{name}.pdf"), "--per-input"] })
        {
            var (exitCode, console) = await RunAsync([image, truncated, unknown, last, .. options]);

            Assert.Equal(1, exitCode);
            Assert.Contains("2.png", console.Error);
            Assert.Contains("3.bin", console.Error);
            Assert.DoesNotContain("1.png", console.Error);
            Assert.HasCount(2, console.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        Assert.Equal(["1.jpg", "4.jpg"], Directory.GetFiles(temp.GetFullPath("images")).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray());

        // An output with several inputs is not written without one of them
        var (mergedExitCode, mergedConsole) = await RunAsync(image, truncated, last, "-o", temp.GetFullPath("merged.pdf"));
        Assert.Equal(1, mergedExitCode);
        Assert.Contains("2.png", mergedConsole.Error);
        Assert.False(File.Exists(temp.GetFullPath("merged.pdf")));
    }

    [Theory]
    [InlineData("--layout-margin 80")]
    [InlineData("--page-margin 80 --page-size A5")]
    public async Task Error_MarginLargerThanThePage(string options)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = options.StartsWith("--layout", StringComparison.Ordinal)
            ? await WriteFileAsync(temp, "a.html", "<p>Text</p>"u8.ToArray())
            : await WriteFileAsync(temp, "a.png", TestFiles.CreateImage(10, 10, ImageFormat.Png));

        var (exitCode, console) = await RunAsync([input, "-o", temp.GetFullPath("out.pdf"), "--layout-page-size", "A5", .. options.Split(' ')]);

        Assert.Equal(1, exitCode);
        Assert.Contains(options.Split(' ')[0], console.Error);
        Assert.False(File.Exists(temp.GetFullPath("out.pdf")));
    }

    [Fact]
    public async Task OutputTemplate_CountOfALaidOutDocument()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "doc.html", """<p>One</p><p style="break-before: page">Two</p>"""u8.ToArray());

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("{name}-{page}-{count}.png"), "--dpi", "20")).ExitCode);
        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("{name}-{count}.pdf"))).ExitCode);

        Assert.True(File.Exists(temp.GetFullPath("doc-1-2.png")));
        Assert.True(File.Exists(temp.GetFullPath("doc-2-2.png")));
        Assert.True(File.Exists(temp.GetFullPath("doc-2.pdf")));
    }

    [Fact]
    public async Task MergedOutput_ReportsTheInputsWithoutPages()
    {
        await using var temp = TemporaryDirectory.Create();
        var first = await WriteFileAsync(temp, "long.pdf", TestFiles.CreatePdf(3));
        var second = await WriteFileAsync(temp, "short.pdf", TestFiles.CreatePdf(1));

        var (exitCode, console) = await RunAsync(first, second, "--pages", "2-", "-o", temp.GetFullPath("out.pdf"));

        Assert.Equal(0, exitCode);
        Assert.Contains("short.pdf: the input has no page to convert", console.Error);
        Assert.DoesNotContain("long.pdf", console.Error);
    }

    [Fact]
    public async Task Password_CanStartWithAnAtSign()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "doc.pdf", TestFiles.CreatePdf(1));

        var (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("out.pdf"), "--pdf-output-password", "@secret");

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        Assert.HasCount(1, PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf")), new PdfReadOptions { Password = "@secret" }).Pages);
    }

    [Fact]
    public async Task Html_ReportsTheFilesThatAreNotLoaded()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "site/page.html", """<img src="missing.png"><img src="missing.png"><img src="https://example.com/a.png"><p>Text</p>"""u8.ToArray());

        var (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("{name}-{count}.pdf"));

        Assert.Equal(0, exitCode);
        var lines = console.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.HasCount(2, lines);
        Assert.Contains(lines, line => line.Contains("missing.png' is not loaded: it does not exist", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("'https://example.com/a.png' is not loaded", StringComparison.Ordinal));
    }

    [Fact]
    public async Task LayoutFontSize_AppliesToTheBody()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "page.html", "<style>body { font-size: 8px }</style><p>Text</p>"u8.ToArray());

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("out.pdf"), "--layout-font-size", "30")).ExitCode);

        var words = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf"))).Pages[0].ExtractTextLayout().Lines[0].Words;
        Assert.Equal(30, words[0].Glyphs[0].FontSize, tolerance: 0.5);
    }

    [Fact]
    public async Task MaildirFolder_KeepsTheEndOfItsName()
    {
        await using var temp = TemporaryDirectory.Create();
        await WriteFileAsync(temp, "john.doe/cur/1.eml", TestFiles.CreateEml("Hello"));
        Directory.CreateDirectory(temp.GetFullPath("john.doe/new"));
        Directory.CreateDirectory(temp.GetFullPath("john.doe/tmp"));

        var (exitCode, console) = await RunAsync(temp.GetFullPath("john.doe"), "-o", temp.GetFullPath("out/{name}.mbox"));

        Assert.Equal(0, exitCode);
        Assert.Contains("john.doe.mbox", console.Output);

        Assert.True(Path.Exists(temp.GetFullPath("out/john.doe.mbox")));
    }

    [Theory]
    [InlineData("document.xps", false, false)]
    [InlineData("document.oxps", true, false)]
    [InlineData("document.zip", false, false)]
    [InlineData("interleaved.oxps", true, true)]
    public async Task XpsToPdf_KeepsTheTextAndTheLinks(string name, bool openXps, bool interleaved)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, name, TestFiles.CreateXps(
            [
                TestFiles.CreateXpsGlyphs("First page", attributes: "FixedPage.NavigateUri=\"../FixedDoc.fdoc#Target\""),
                TestFiles.CreateXpsGlyphs("Second page", attributes: "Name=\"Target\"") + """<Path Fill="#FF0000" FixedPage.NavigateUri="https://example.com/" Data="M100,100 h100 v50 h-100 z"/>""",
            ],
            openXps,
            outline: """<OutlineEntry OutlineLevel="1" Description="Chapter" OutlineTarget="../FixedDoc.fdoc#Target"/><OutlineEntry OutlineLevel="2" Description="Section" OutlineTarget="../Pages/1.fpage"/>""",
            interleaved: interleaved));

        var (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("out.pdf"));

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);
        var document = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf")));
        Assert.HasCount(2, document.Pages);
        Assert.Equal(new PdfSize(300, 150), new PdfSize(document.Pages[0].MediaBox.Width, document.Pages[0].MediaBox.Height));
        Assert.Equal("First page", document.Pages[0].ExtractText().Trim());
        Assert.Equal("Second page", document.Pages[1].ExtractText().Trim());
        Assert.Equal("Test document", document.Information.Title);
        Assert.Equal("Test author", document.Information.Author);

        var internalLink = Assert.Single(document.Pages[0].Annotations.OfType<PdfLinkAnnotation>());
        Assert.Equal(1, document.Pages.IndexOf(internalLink.Destination!.Page));
        var externalLink = Assert.Single(document.Pages[1].Annotations.OfType<PdfLinkAnnotation>());
        Assert.Equal("https://example.com/", externalLink.Uri?.OriginalString);
        Assert.Equal(75, externalLink.Rectangle.Left, tolerance: 0.01);
        Assert.Equal(150 - 112.5, externalLink.Rectangle.Bottom, tolerance: 0.01);

        var chapter = Assert.Single(document.Outlines);
        Assert.Equal("Chapter", chapter.Title);
        Assert.Equal(1, document.Pages.IndexOf(chapter.Destination!.Page));
        var section = Assert.Single(chapter.Children);
        Assert.Equal("Section", section.Title);
        Assert.Equal(0, document.Pages.IndexOf(section.Destination!.Page));
    }

    /// <summary>Converts a page to an image whose pixels are the units of the page, and gets the colors at positions.</summary>
    private async Task<Rgba32[]> GetXpsColorsAsync(string page, (int X, int Y)[] positions, params (string Name, byte[] Content)[] resources)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "page.xps", TestFiles.CreateXps([page], resources: resources));
        var (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("page.png"), "--dpi", "96");
        Assert.Equal(0, exitCode);
        Assert.Empty(console.Error);

        using var image = Image.Load<Rgba32>(File.ReadAllBytes(temp.GetFullPath("page.png")));
        Assert.Equal(400, image.Width);
        Assert.Equal(200, image.Height);
        return [.. positions.Select(position => image.Frames[0][position.X, position.Y])];
    }

    private static void AssertColor(Rgba32 expected, Rgba32 actual, int tolerance = 3)
        => Assert.True(Math.Abs(expected.R - actual.R) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance && Math.Abs(expected.B - actual.B) <= tolerance, $"Expected {expected}, but the color is {actual}");

    [Theory]
    [InlineData("""<Path Fill="#FF0000" Data="M10,10 L110,10 110,110 10,110 Z"/>""", 50, 50, 0xFF0000)]
    [InlineData("""<Path Fill="sc#1,0,0,1" Data="M10,10 L110,10 110,110 10,110 Z"/>""", 50, 50, 0x0000FF)]
    [InlineData("""<Path Fill="ContextColor /profile.icc 1.0,0.0,1.0,1.0,0.0" Data="M10,10 L110,10 110,110 10,110 Z"/>""", 50, 50, 0xFF0000)]
    [InlineData("""<Path Fill="#80FF0000" Data="M10,10 L110,10 110,110 10,110 Z"/>""", 50, 50, 0xFF7F7F)]
    [InlineData("""<Path Fill="#FF0000" Opacity="0.5" Data="M10,10 L110,10 110,110 10,110 Z"/>""", 50, 50, 0xFF7F7F)]
    [InlineData("""<Path Fill="#FF0000" RenderTransform="1,0,0,1,100,0" Data="M10,10 h100 v100 h-100 z"/>""", 50, 50, 0xFFFFFF)]
    [InlineData("""<Path Fill="#FF0000" RenderTransform="1,0,0,1,100,0" Data="M10,10 h100 v100 h-100 z"/>""", 150, 50, 0xFF0000)]
    [InlineData("""<Path Fill="#FF0000" Clip="M0,0 h40 v200 h-40 z" Data="M10,10 h100 v100 h-100 z"/>""", 50, 50, 0xFFFFFF)]
    [InlineData("""<Path Fill="#FF0000" Data="M10,10 h100 v100 h-100 z M30,30 h60 v60 h-60 z"/>""", 50, 50, 0xFFFFFF)]
    [InlineData("""<Path Fill="#FF0000" Data="F1 M10,10 h100 v100 h-100 z M30,30 h60 v60 h-60 z"/>""", 50, 50, 0xFF0000)]
    [InlineData("""<Path Stroke="#00FF00" StrokeThickness="20" Data="M10,50 H110"/>""", 50, 45, 0x00FF00)]
    [InlineData("""<Path Stroke="#00FF00" StrokeThickness="20" StrokeDashArray="1 1" Data="M10,50 H110"/>""", 40, 45, 0xFFFFFF)]
    [InlineData("""<Path Stroke="#00FF00" StrokeThickness="20" StrokeDashArray="1 1" StrokeDashOffset="-1" Data="M10,50 H110"/>""", 40, 45, 0x00FF00)]
    [InlineData("""<Path Fill="#FF0000"><Path.Data><PathGeometry Transform="1,0,0,1,20,0"><PathFigure StartPoint="0,10" IsClosed="true"><PolyLineSegment Points="40,10 40,100 0,100"/></PathFigure></PathGeometry></Path.Data></Path>""", 50, 50, 0xFF0000)]
    [InlineData("""<Path Stroke="#00FF00" StrokeThickness="20"><Path.Data><PathGeometry><PathFigure StartPoint="10,50"><PolyLineSegment IsStroked="false" Points="110,50"/></PathFigure></PathGeometry></Path.Data></Path>""", 50, 50, 0xFFFFFF)]
    [InlineData("""<Path Fill="#FF0000" Data="M10,50 A40,40 0 0 1 90,50 Z"/>""", 50, 20, 0xFF0000)]
    [InlineData("""<Path Fill="#FF0000" Data="M10,50 A40,40 0 0 0 90,50 Z"/>""", 50, 20, 0xFFFFFF)]
    public async Task Xps_Path(string page, int x, int y, int color)
    {
        var colors = await GetXpsColorsAsync(page, [(x, y)]);

        AssertColor(new Rgba32((byte)(color >> 16), (byte)(color >> 8), (byte)color), colors[0]);
    }

    [Fact]
    public async Task Xps_CanvasOpacityAppliesToTheGroup()
    {
        var colors = await GetXpsColorsAsync("""<Canvas Opacity="0.5"><Path Fill="#FF0000" Data="M0,0 h100 v100 h-100 z"/><Path Fill="#0000FF" Data="M50,0 h100 v100 h-100 z"/></Canvas>""", [(25, 50), (75, 50), (125, 50)]);

        AssertColor(new Rgba32(255, 127, 127), colors[0]);

        // The red path is not visible through the blue one
        AssertColor(new Rgba32(127, 127, 255), colors[1]);
        AssertColor(new Rgba32(127, 127, 255), colors[2]);
    }

    [Fact]
    public async Task Xps_Gradients()
    {
        const string Stops = """<GradientStop Color="#FF0000" Offset="0"/><GradientStop Color="#0000FF" Offset="1"/>""";
        static string Linear(int y, string spread) => $"""<Path Data="M0,{y} h400 v20 h-400 z"><Path.Fill><LinearGradientBrush MappingMode="Absolute" StartPoint="100,0" EndPoint="200,0" SpreadMethod="{spread}"><LinearGradientBrush.GradientStops>{Stops}</LinearGradientBrush.GradientStops></LinearGradientBrush></Path.Fill></Path>""";

        var colors = await GetXpsColorsAsync(
            Linear(0, "Pad") + Linear(20, "Reflect") + Linear(40, "Repeat") +
            $"""<Path Data="M0,100 h200 v100 h-200 z"><Path.Fill><RadialGradientBrush MappingMode="Absolute" Center="50,150" GradientOrigin="120,150" RadiusX="40" RadiusY="40"><RadialGradientBrush.GradientStops>{Stops}</RadialGradientBrush.GradientStops></RadialGradientBrush></Path.Fill></Path>""" +
            """<Path Fill="#FF0000" Data="M200,100 h200 v100 h-200 z"><Path.OpacityMask><LinearGradientBrush MappingMode="Absolute" StartPoint="200,0" EndPoint="400,0"><LinearGradientBrush.GradientStops><GradientStop Color="#FF000000" Offset="0"/><GradientStop Color="#00000000" Offset="1"/></LinearGradientBrush.GradientStops></LinearGradientBrush></Path.OpacityMask></Path>""",
            [(50, 10), (150, 10), (350, 10), (50, 30), (225, 30), (50, 50), (225, 50), (20, 110), (110, 150), (300, 150)]);

        AssertColor(new Rgba32(255, 0, 0), colors[0]);
        AssertColor(new Rgba32(127, 0, 127), colors[1]);
        AssertColor(new Rgba32(0, 0, 255), colors[2]);
        AssertColor(new Rgba32(127, 0, 127), colors[3]);
        AssertColor(new Rgba32(64, 0, 191), colors[4]);
        AssertColor(new Rgba32(127, 0, 127), colors[5]);
        AssertColor(new Rgba32(191, 0, 64), colors[6]);

        // The origin is out of the circle: the last color is around the cone, and the first one is at its top
        AssertColor(new Rgba32(0, 0, 255), colors[7]);
        Assert.True(colors[8].R > 200);
        AssertColor(new Rgba32(255, 127, 127), colors[9]);
    }

    [Theory]
    [InlineData("None", 0xFFFFFF, 0xFFFFFF)]
    [InlineData("Tile", 0x0000FF, 0xFF0000)]
    [InlineData("FlipX", 0xFF0000, 0x0000FF)]
    public async Task Xps_Tiles(string tileMode, int left, int right)
    {
        // The left half of the drawing is blue, and the right one is red: the second tile starts at 100
        var colors = await GetXpsColorsAsync(
            $"""
            <FixedPage.Resources><ResourceDictionary Source="/Resources/brushes.dict"/></FixedPage.Resources>
            <Path Data="M0,0 h200 v100 h-200 z"><Path.Fill><VisualBrush TileMode="{tileMode}" Viewbox="0,0,10,10" Viewport="0,0,100,100" ViewboxUnits="Absolute" ViewportUnits="Absolute"><VisualBrush.Visual><Canvas><Path Fill="{"{"}StaticResource blue{"}"}" Data="M0,0 h5 v10 h-5 z"/><Path Fill="#FF0000" Data="M5,0 h5 v10 h-5 z"/></Canvas></VisualBrush.Visual></VisualBrush></Path.Fill></Path>
            """,
            [(25, 50), (75, 50), (125, 50), (175, 50)],
            ("Resources/brushes.dict", """<ResourceDictionary xmlns="http://schemas.microsoft.com/xps/2005/06" xmlns:x="http://schemas.microsoft.com/xps/2005/06/resourcedictionary-key"><SolidColorBrush x:Key="blue" Color="#0000FF"/></ResourceDictionary>"""u8.ToArray()));

        AssertColor(new Rgba32(0, 0, 255), colors[0]);
        AssertColor(new Rgba32(255, 0, 0), colors[1]);
        AssertColor(new Rgba32((byte)(left >> 16), (byte)(left >> 8), (byte)left), colors[2]);
        AssertColor(new Rgba32((byte)(right >> 16), (byte)(right >> 8), (byte)right), colors[3]);
    }

    [Theory]
    [InlineData(ImageFormat.Png)]
    [InlineData(ImageFormat.Jpeg)]
    [InlineData(ImageFormat.Tiff)]
    [InlineData(ImageFormat.JpegXr)]
    public async Task Xps_Images(ImageFormat format)
    {
        var colors = await GetXpsColorsAsync(
            """<Path Data="M100,50 h80 v40 h-80 z"><Path.Fill><ImageBrush ImageSource="/Images/image" Viewbox="0,0,16,8" Viewport="100,50,80,40" ViewboxUnits="Absolute" ViewportUnits="Absolute"/></Path.Fill></Path>""",
            [(95, 70), (105, 55), (175, 85), (185, 70)],
            ("Images/image", TestFiles.CreateImage(16, 8, format)));

        AssertColor(new Rgba32(255, 255, 255), colors[0]);
        AssertColor(new Rgba32(200, 30, 30), colors[1]);
        AssertColor(new Rgba32(200, 30, 30), colors[2]);
        AssertColor(new Rgba32(255, 255, 255), colors[3]);
    }

    [Fact]
    public async Task Xps_GlyphPositions()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "text.xps", TestFiles.CreateXps(
            [
                TestFiles.CreateXpsGlyphs("abcd", attributes: "Indices=\",100;,200,50,10;\"") +
                TestFiles.CreateXpsGlyphs("{}{0}", y: 80) +
                TestFiles.CreateXpsGlyphs("RTL", x: 300, y: 110, attributes: "BidiLevel=\"1\" Indices=\",100;,100;,100\"") +
                TestFiles.CreateXpsGlyphs("bold", y: 140, attributes: "StyleSimulations=\"BoldItalicSimulation\" Opacity=\"0.5\"") +
                TestFiles.CreateXpsGlyphs("side", y: 170, attributes: "IsSideways=\"true\""),
            ]));

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("out.pdf"))).ExitCode);

        var page = PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf"))).Pages[0];

        // The distances between the glyphs are large enough to be spaces
        var text = page.ExtractText().Replace(" ", "", StringComparison.Ordinal);
        Assert.Contains("abcd", text);
        Assert.Contains("{0}", text);
        Assert.Contains("RTL", text);
        Assert.Contains("bold", text);
    }

    [Theory]
    [InlineData("", "", "")]
    [InlineData("ab", "", "0:a 0:b")]
    [InlineData("ab", "5;6", "5:a 6:b")]
    [InlineData("ab", "5;6;", "5:a 6:b")]
    [InlineData("", "5;6", "5: 6:")]
    [InlineData("office", ";(3:1)20;(1:2)7;8", "0:o 20:ffi 7:c 8: 0:e")]
    [InlineData("a\U0001F600b", ";9;", "0:a 9:\U0001F600 0:b")]
    [InlineData("ab", "(9:9)1", "1:ab")]
    public void XpsGlyph_Parse(string text, string indices, string expected)
    {
        var glyphs = Xps.XpsGlyph.Parse(text, indices, _ => 0);

        Assert.Equal(expected, string.Join(' ', glyphs.Select(glyph => glyph.GlyphId.ToString(CultureInfo.InvariantCulture) + ":" + glyph.Text)));
    }

    [Fact]
    public void XpsGlyph_Parse_Metrics()
    {
        var glyph = Assert.Single(Xps.XpsGlyph.Parse("a", "12,55.5,-10,20", _ => 0));

        Assert.Equal(new Xps.XpsGlyph(12, 0.555, -0.1, 0.2, "a"), glyph);
    }

    [Theory]
    [InlineData("M1,2L3,4", 1, 2, 3, 4)]
    [InlineData("M 1 2 3 4", 1, 2, 3, 4)]
    [InlineData("m1,2 l2,2", 1, 2, 3, 4)]
    [InlineData("M1-2L-3.5e1.5", -35, -2, 1, 0.5)]
    [InlineData("M0,0 A5,5 0 0110,0", 0, -5.1, 10, 0)]
    [InlineData("M5,5 h5 v5 H0 V0", 0, 0, 10, 10)]
    [InlineData("M5,5 L10,10 X 90,90", 5, 5, 10, 10)]
    public void XpsGeometry_Parse(string data, double left, double top, double right, double bottom)
    {
        var bounds = Xps.XpsGeometry.Parse(data).GetBounds();

        Assert.NotNull(bounds);
        Assert.Equal(left, bounds.Value.Left, tolerance: 0.2);
        Assert.Equal(top, bounds.Value.Top, tolerance: 0.2);
        Assert.Equal(right, bounds.Value.Right, tolerance: 0.2);
        Assert.Equal(bottom, bounds.Value.Bottom, tolerance: 0.2);
    }

    [Fact]
    public async Task Xps_FontWithoutEmbeddingRights_IsDrawnAsPaths()
    {
        // fsType of the OS/2 table: the font must not be embedded
        var font = TestFiles.GetXpsFont();
        var tableCount = BinaryPrimitives.ReadUInt16BigEndian(font.AsSpan(4));
        for (var i = 0; i < tableCount; i++)
        {
            var record = font.AsSpan(12 + (16 * i), 16);
            if (record.StartsWith("OS/2"u8))
            {
                BinaryPrimitives.WriteUInt16BigEndian(font.AsSpan((int)BinaryPrimitives.ReadUInt32BigEndian(record[8..]) + 8), 2);
            }
        }

        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "text.xps", TestFiles.CreateXps([TestFiles.CreateXpsGlyphs("Hello", fontUri: "/Resources/font.ttf", fill: "#FF0000")], resources: [("Resources/font.ttf", font)]));

        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("out.pdf"))).ExitCode);
        Assert.Equal(0, (await RunAsync(input, "-o", temp.GetFullPath("out.png"), "--dpi", "96")).ExitCode);

        var pdf = File.ReadAllBytes(temp.GetFullPath("out.pdf"));
        Assert.Equal("Hello", PdfDocument.Open(pdf).Pages[0].ExtractText().Trim());
        Assert.Equal(-1, pdf.AsSpan().IndexOf("FontFile"u8));
        using var image = Image.Load<Rgba32>(File.ReadAllBytes(temp.GetFullPath("out.png")));
        var hasText = false;
        for (var y = 30; y < 50; y++)
        {
            for (var x = 20; x < 80; x++)
            {
                hasText |= image.Frames[0][x, y] is { R: 255, G: < 50 };
            }
        }

        Assert.True(hasText);
    }

    [Fact]
    public async Task Xps_MissingResourcesAreReported()
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "page.xps", TestFiles.CreateXps(
            [TestFiles.CreateXpsGlyphs("Missing", fontUri: "/missing.odttf") + TestFiles.CreateXpsGlyphs("Text", y: 100) + """<Path Data="M0,0 h10 v10 z"><Path.Fill><ImageBrush ImageSource="/broken.png" Viewbox="0,0,1,1" Viewport="0,0,10,10"/></Path.Fill></Path>"""],
            resources: [("broken.png", [1, 2, 3])]));

        var (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("out.pdf"));

        Assert.Equal(0, exitCode);
        Assert.Contains("The font '/missing.odttf' cannot be read", console.Error);
        Assert.Contains("The image '/broken.png' cannot be read", console.Error);
        Assert.Equal("Text", PdfDocument.Open(File.ReadAllBytes(temp.GetFullPath("out.pdf"))).Pages[0].ExtractText().Trim());
    }

    [Theory]
    [InlineData("_rels/.rels")]
    [InlineData("FixedDocSeq.fdseq")]
    [InlineData("Documents/1/Pages/1.fpage")]
    public async Task Xps_InvalidDocumentFails(string part)
    {
        await using var temp = TemporaryDirectory.Create();
        var input = await WriteFileAsync(temp, "page.xps", TestFiles.ReplaceInZipEntry(TestFiles.CreateXps(["<Canvas/>"]), part, _ => "<invalid/>"));

        var (exitCode, console) = await RunAsync(input, "-o", temp.GetFullPath("out.pdf"));

        Assert.NotEqual(0, exitCode);
        Assert.NotEmpty(console.Error);
        Assert.False(File.Exists(temp.GetFullPath("out.pdf")));
    }

    [Fact]
    public async Task Xps_VisualBrushThatPaintsItself_IsIgnored()
    {
        var colors = await GetXpsColorsAsync(
            """
            <FixedPage.Resources><ResourceDictionary><VisualBrush x:Key="b" Viewbox="0,0,10,10" Viewport="0,0,10,10" TileMode="Tile"><VisualBrush.Visual><Path Fill="{StaticResource b}" Data="M0,0 h10 v10 h-10 z"/></VisualBrush.Visual></VisualBrush></ResourceDictionary></FixedPage.Resources>
            <Path Fill="{StaticResource b}" Data="M0,0 h100 v100 h-100 z"/><Path Fill="#00FF00" Data="M100,0 h100 v100 h-100 z"/>
            """,
            [(50, 50), (150, 50)]);

        AssertColor(new Rgba32(255, 255, 255), colors[0]);
        AssertColor(new Rgba32(0, 255, 0), colors[1]);
    }

    private sealed class CancelingWriter(CancellationTokenSource cancellation) : StringWriter(CultureInfo.InvariantCulture)
    {
        public override void WriteLine(string? value)
        {
            base.WriteLine(value);
            cancellation.Cancel();
        }
    }
}
