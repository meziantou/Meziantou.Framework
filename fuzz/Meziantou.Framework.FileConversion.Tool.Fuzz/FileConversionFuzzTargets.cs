using Meziantou.Framework.Compression;
using Meziantou.Framework.Email;
using Meziantou.Framework.Email.Mapi;
using Meziantou.Framework.Email.Storage;
using Meziantou.Framework.FileConversionTool.Archives;
using Meziantou.Framework.FileConversionTool.Epub;
using Meziantou.Framework.FileConversionTool.Inputs;
using Meziantou.Framework.FileConversionTool.Layout;
using Meziantou.Framework.FileConversionTool.Mobi;
using Meziantou.Framework.FileConversionTool.Outputs;
using Meziantou.Framework.FileConversionTool.Tests;
using Meziantou.Framework.FileConversionTool.Xps;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.WebPlatform.Dom;
using ZipArchive = System.IO.Compression.ZipArchive;
using ZipArchiveMode = System.IO.Compression.ZipArchiveMode;

namespace Meziantou.Framework.FileConversionTool.Fuzz;

/// <summary>
/// The inputs the tool reads besides the image, PDF and archive files (fuzzed in their own projects): the output name
/// templates, the page ranges, the PDF permissions, the conversions between Markdown and HTML, the URLs of the local files of HTML documents, the layout of the HTML documents and of their links, the rendering of the SVG documents, the XPS documents, the EPUB packages, the EPUB documents that are not well-formed, the MOBI and KF8 books and their fonts, the pages of the comic book archives and the copy of the entries of an
/// archive to another format, the detection of the email formats and the conversions between the email message formats.
/// </summary>
public static class FileConversionFuzzTargets
{
    private static readonly string[] TemplateTokens = ["{name}", "{ext}", "{dir}", "{page}", "{index}", "{count}", "{page:000}", "{index:0}", "{{", "}}", "{", "}", ":", "/", "."];

    private static readonly string[] PageRangeTokens = ["1", "10", "-", ",", " ", "0", "2147483647"];

    private static readonly string[] PdfPermissionTokens = ["None", "Print", "PrintHighQuality", "Modify", "CopyContent", "Annotate", "FillForms", "ExtractForAccessibility", "Assemble", "All", ",", " ", "-", "4"];

    private static readonly string[] MarkdownTokens = ["---\n", "title:", "\"", "'", "# ", "=====\n", "-----\n", "| a | b |\n|---|---|\n", "- [x] ", "*", "_", "`", "```\n", "<", ">", "&", "<script>", "[link](", ")", "\n", "\r\n", "> "];

    private static readonly string[] HtmlTokens = ["<!DOCTYPE html>", "<html>", "<head>", "<title>", "</title>", "<body>", "</body>", "<h1>", "<p>", "<b>", "<ul>", "<li>", "<table>", "<tr>", "<td>", "<pre>", "<code>", "&amp;", "&lt;", "\uFEFF"];

    private static readonly string[] HtmlLayoutTokens =
    [
        .. HtmlTokens, "<a href=\"", "other.html", "#target", "page.html", "missing.html", "https://example.com/", "\">", "</a>", " id=\"", "<h2>", "<div style=\"break-before: page\">", "</div>",
        "<img src=\"pixel.png\">", "<link rel=\"stylesheet\" href=\"style.css\">", "<style>", "</style>", "@page { size: 100px 100px }", "<meta http-equiv=\"refresh\" content=\"0; url=other.html\">",
        "%20", "?", "<svg>", "</svg>", "/>", "<title/>", "<?xml version=\"1.0\" encoding=\"windows-1252\"?>", "&nbsp;", "<br>", "<br/>",
    ];

    private static readonly string[] EpubTokens =
    [
        "PK\u0003\u0004", "PK\u0001\u0002", "PK\u0005\u0006", "mimetype", "application/epub+zip", "META-INF/container.xml",
        "<rootfile", "full-path=", "media-type=", "application/oebps-package+xml", "<package", "<metadata", "<manifest", "<spine",
        "<item", "<itemref", " idref=", " href=", " id=", "rendition:layout", "pre-paginated", "<dc:title>", "<dc:creator>",
        "<img", " src=", "<svg", "<image", "xlink:href=", "<body>", "</body>", "<!DOCTYPE", "../", "%2e%2e/", "#", "image/png",
    ];

    private static readonly string[] XpsGeometryTokens = ["F0", "F1", "M", "L", "H", "V", "C", "Q", "S", "A", "Z", "m", "l", "h", "v", "c", "q", "s", "a", "z", "0,0", "10", "-", ".", "e5", ",", " ", "1e9", "0 01"];

    private static readonly string[] XpsGlyphTokens = ["(", ":", ")", ",", ";", "2", "55.5", "-10", "(2:1)", "(1:2)", "\n", "\U0001F600"];

    private static readonly string[] XpsTokens =
    [
        .. XpsGeometryTokens, "<Canvas", "<Canvas.Resources>", "</Canvas>", "<Path", "<Path.Fill>", "</Path.Fill>", "<Path.Data>", "<Path.OpacityMask>", "<Glyphs", "/>", ">", "\"", " Data=\"", " Fill=\"", " Stroke=\"",
        " StrokeThickness=\"", " StrokeDashArray=\"", " StrokeDashOffset=\"", " StrokeMiterLimit=\"", " StrokeDashCap=\"Round\"", " RenderTransform=\"", "1,0,0,1,0,0", "-1,0,0,1,100,0", " Clip=\"", " Opacity=\"0.5\"", "#FF0000", "#80FF0000", "sc#1,0,0,1",
        "ContextColor /a.icc ", "{StaticResource a}", " x:Key=\"a\"", "<ResourceDictionary>", "</ResourceDictionary>", "<PathGeometry", "<PathFigure", "<PolyLineSegment", "<PolyBezierSegment", "<PolyQuadraticBezierSegment", "<ArcSegment",
        " StartPoint=\"", " Points=\"", " IsStroked=\"false\"", " IsFilled=\"false\"", " IsClosed=\"true\"", "<LinearGradientBrush", "<RadialGradientBrush", "<LinearGradientBrush.GradientStops>", "<RadialGradientBrush.GradientStops>", "<GradientStop",
        " Offset=\"", " Color=\"", " EndPoint=\"", " Center=\"", " GradientOrigin=\"", " RadiusX=\"", " RadiusY=\"", " SpreadMethod=\"Repeat\"", " SpreadMethod=\"Reflect\"", " ColorInterpolationMode=\"ScRgbLinearInterpolation\"",
        "<ImageBrush", " ImageSource=\"/Images/a.png\"", "<VisualBrush", "<VisualBrush.Visual>", " Viewbox=\"", " Viewport=\"", " TileMode=\"Tile\"", " TileMode=\"FlipXY\"", " Transform=\"", " FontUri=\"" + TestFiles.XpsFontUri + "\"",
        " FontRenderingEmSize=\"", " UnicodeString=\"", " Indices=\"", " BidiLevel=\"1\"", " IsSideways=\"true\"", " StyleSimulations=\"BoldItalicSimulation\"", " OriginX=\"", " OriginY=\"", " FixedPage.NavigateUri=\"", "#a", " Name=\"a\"",
    ];

    private static readonly string[] XpsPackageTokens = ["_rels/.rels", "FixedDocSeq.fdseq", "/[0].piece", "/[1].last.piece", "Target=", "Source=", "TargetMode=\"External\"", "../", "%2e%2e/", "#", "DocumentReference", "PageContent", "FixedPage", " Width=", " Height=", "PK\u0003\u0004", "PK\u0001\u0002", "PK\u0005\u0006"];

    private static readonly byte[][] MobiHtmlTokens =
    FuzzDictionary.Binary([
        "<mbp:pagebreak/>", "</mbp:pagebreak>", "<MBP:PAGEBREAK />", "<img", " recindex=", " hirecindex=", " lorecindex=", "\"00001\"", "'2'",
        " filepos=", "0000000000", "\"0000000123\"", "<a", "</a>", "<head>", "<guide>", "<reference", "<body>", "<body ", "</body>", ">", "<",
        "é", "Ã©", "â\u0082¬", "\u0080", "¿", "\u0000",
    ]);

    private static readonly byte[][] MobiTokens =
    [
        .. MobiHtmlTokens,
        .. FuzzDictionary.Binary(
            "BOOKMOBI", "MOBI", "EXTH", "HUFF\u0000\u0000\u0000\u0018", "CDIC\u0000\u0000\u0000\u0010", "\u0000\u0001", "\u0000\u0002", "DH",
            "\u0000\u0000\u0000è", "\u0000\u0000ýé", "\u0000\u0000\u0004ä", "\u0000\u0000\u0000\u0006", "\u0000\u0000\u0000\u0008", "\u0000\u0000\u0000d",
            "\u0000\u0000\u0000É", "\u0000\u0000\u0001÷", "\u0000\u0000\u0000P", "ÿÿÿÿ", "\u0000\u0003", "\u0080", "\u0083"),
    ];

    private static readonly byte[][] Kf8Tokens =
    [
        .. MobiTokens,
        .. FuzzDictionary.Binary(
            "kindle:embed:", "kindle:flow:", "kindle:pos:fid:", ":off:", "?mime=text/css", "?mime=image/png", "?mime=image/svg+xml", "0001", "0002",
            "0000000000", "FDST", "INDX", "TAGX", "IDXT", "SKEL0000000000", "BOUNDARY", "FONT", "\u0000\u0000\u0000\u0008", "\u0000\u0000\u0000y",
            "\u0000\u0000\u0000À", "\u0001\u0001\u0003\u0000", "\u0006\u0002\u000c\u0000", "\u0000\u0000\u0000\u0001", "\u0081", "\u0085", "\u008f", " id=\"",
            "<body", "<img src=\"", "<svg", "<?xml"),
    ];

    private static readonly byte[][] EmailTokens =
    FuzzDictionary.Binary([
        "From: ", "To: ", "Subject: ", "Date: ", "MIME-Version: 1.0", "Content-Type: multipart/mixed; boundary=b", "Content-Type: text/plain",
        "Content-Transfer-Encoding: base64", "--b", "--b--", "\r\n", "\n", "\r\n\r\n", "From alice@example.com Thu Jan 15 09:00:00 2026\n", "!BDN", "SM", "SO",
        "\x78\x9F\x3E\x22", "\xD0\xCF\x11\xE0\xA1\xB1\x1A\xE1", "__substg1.0_0037001F", "__properties_version1.0", "123       \n", "<?xml", "<plist",
        "<key>flags</key>",
    ]);

    private static readonly byte[][] ArchiveTokens = FuzzDictionary.Binary("PK\u0003\u0004", "PK\u0001\u0002", "PK\u0005\u0006", "7z\u00bc\u00af\u0027\u001c", "Rar!\u001a\u0007\u0001\u0000", "Rar!\u001a\u0007\u0000", "ustar", "ustar\u000000", "\u001f\u008b", "BZh9", "\u00fd7zXZ\u0000", "LZIP", ".png", ".jpg", "/", "__MACOSX/", "ComicInfo.xml");
    private static readonly byte[][] SvgTokens =
    FuzzDictionary.Binary([
        "<?xml version=\"1.0\"?>", "<!DOCTYPE svg>", "<svg", "</svg>", " xmlns=\"http://www.w3.org/2000/svg\"", " xmlns:xlink=\"http://www.w3.org/1999/xlink\"", " width=\"", " height=\"", " viewBox=\"", "\"",
        "0 0 10 5", "100%", "auto", "px", "em", "in", "mm", "-1", "1e9", "<rect", "<circle", "<text", "<image", " href=\"", "data:image/svg+xml,", " fill=\"red\"", " style=\"", "transform: scale(100)",
        "<style>", "</style>", "<g>", "</g>", "<use", "<filter", "/>", ">", "\u001f\u008b",
    ]);


    private static readonly string[] LocalFileUrlTokens = ["https://local.invalid/", "/", "..", ".", "%2e", "%2F", "%5C", "\\", ":", "C:", "?", "#", "%00", "%"];

    private static readonly string[] EpubPathTokens = ["/", "..", ".", "%2F", "%2e", "#", "?", ":", "\\"];

    [FuzzTarget("file-conversion-kf8", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetKf8Seeds))]
    [FuzzDictionary(nameof(Kf8Tokens))]
    internal static void FileConversionKf8(ReadOnlySpan<byte> data) => MobiBookTarget(data);

    private static readonly byte[][] MobiFontTokens = FuzzDictionary.Binary("FONT", "OTTO", "wOFF", "wOF2", "\u0000\u0001\u0000\u0000", "x\u009c");

    private static readonly byte[][] DetectFormatTokens = [.. ArchiveTokens, .. EmailTokens, .. FuzzDictionary.Binary("<svg", "<?xml", "<!DOCTYPE svg", "%PDF-", "mimetypeapplication/epub+zip", "\u0089PNG", "GIF89a", "RIFF", "WEBP", "BOOKMOBI")];

    [FuzzTarget("file-conversion-output-template")]
    [FuzzSeedSource(nameof(GetTemplateSeeds))]
    [FuzzDictionary(nameof(TemplateTokens))]
    internal static void OutputTemplate(string text)
    {
        OutputNameTemplate template;
        try
        {
            template = OutputNameTemplate.Parse(text);
        }
        catch (FormatException)
        {
            return;
        }

        var first = template.Format(new OutputNameValues("name", "png", "/dir", Page: 1, PageCount: 12, Index: 1, IndexCount: null));
        var second = template.Format(new OutputNameValues("name", "png", "/dir", Page: 2, PageCount: 12, Index: 2, IndexCount: null));
        FuzzAssert.Equal(first, template.Format(new OutputNameValues("name", "png", "/dir", Page: 1, PageCount: 12, Index: 1, IndexCount: null)), "The format of a template is not deterministic");
        if (template.HasPageNumber)
        {
            FuzzAssert.False(first == second, "A template with {page} or {index} gives the same name to two pages");
        }

        if (!text.Contains("{{", StringComparison.Ordinal) && !text.Contains("}}", StringComparison.Ordinal))
        {
            FuzzAssert.False(first.Contains('{', StringComparison.Ordinal) || first.Contains('}', StringComparison.Ordinal), "A placeholder is left in the formatted name");
        }
    }

    [FuzzTarget("file-conversion-page-range")]
    [FuzzSeedSource(nameof(GetPageRangeSeeds))]
    [FuzzDictionary(nameof(PageRangeTokens))]
    internal static void PageRanges(string text)
    {
        PageRange range;
        try
        {
            range = PageRange.Parse(text);
        }
        catch (FormatException)
        {
            return;
        }

        FuzzAssert.False(range.Contains(0), "A page range contains the page 0");
        var previous = 0;
        for (var pageCount = 1; pageCount <= 64; pageCount++)
        {
            var count = range.Count(pageCount);
            FuzzAssert.True(count >= previous && count <= pageCount && count - previous == (range.Contains(pageCount) ? 1 : 0), "The number of pages of a range does not match the pages it contains");
            previous = count;
        }
    }

    [FuzzTarget("file-conversion-pdf-permissions")]
    [FuzzSeedSource(nameof(GetPdfPermissionsSeeds))]
    [FuzzDictionary(nameof(PdfPermissionTokens))]
    internal static void PdfPermissionsTarget(string text)
    {
        Pdf.PdfPermissions permissions;
        try
        {
            permissions = Program.ParsePermissions(text);
        }
        catch (FormatException)
        {
            return;
        }

        FuzzAssert.Equal(Pdf.PdfPermissions.None, permissions & ~Pdf.PdfPermissions.All, "The permissions have bits that are not permissions");
        FuzzAssert.Equal(permissions, Program.ParsePermissions(permissions.ToString()), "The names of the parsed permissions do not parse to the same permissions");
    }

    [FuzzTarget("file-conversion-markdown-to-html")]
    [FuzzSeedSource(nameof(GetMarkdownSeeds))]
    [FuzzDictionary(nameof(MarkdownTokens))]
    internal static void MarkdownToHtml(string markdown)
    {
        // The constructs nested too deeply are text: the conversion does not fail
        var html = TextDocumentConverter.MarkdownToHtml(markdown, "default <title>", new ConversionSettings(), fragment: false).Html;

        FuzzAssert.True(html.StartsWith("<!DOCTYPE html>\n<html>\n<head>\n", StringComparison.Ordinal), "The HTML document does not start with its head");
        FuzzAssert.True(html.EndsWith("</body>\n</html>\n", StringComparison.Ordinal), "The HTML document does not end with its body");

        // The title is escaped: the head has no element the Markdown document added
        var titleStart = html.IndexOf("<title>", StringComparison.Ordinal) + "<title>".Length;
        var titleEnd = html.IndexOf("</title>", titleStart, StringComparison.Ordinal);
        FuzzAssert.True(titleStart > "<title>".Length && titleEnd >= titleStart, "The HTML document has no title");
        var title = html[titleStart..titleEnd];
        FuzzAssert.False(title.Contains('<', StringComparison.Ordinal) || title.Contains('>', StringComparison.Ordinal) || title.Contains('\n', StringComparison.Ordinal), "The title of the HTML document is not escaped");
        FuzzAssert.True(html.IndexOf("</head>\n<body>\n", StringComparison.Ordinal) > titleEnd, "The head of the HTML document has more than its metadata");

        var fragment = TextDocumentConverter.MarkdownToHtml(markdown, "title", new ConversionSettings(), fragment: true).Html;
        FuzzAssert.True(html.Contains("<body>\n" + fragment, StringComparison.Ordinal), "The body of the HTML document is not the HTML fragment");
    }

    [FuzzTarget("file-conversion-local-file-url")]
    [FuzzSeedSource(nameof(GetLocalFileUrlSeeds))]
    [FuzzDictionary(nameof(LocalFileUrlTokens))]
    internal static void LocalFileUrl(string url)
    {
        var root = FullPath.FromPath(OperatingSystem.IsWindows() ? @"C:\root\site" : "/root/site");
        if (!Layout.LocalFileDocumentLoader.TryResolvePath(root, url, out var path))
            return;

        FuzzAssert.True(path.IsChildOf(root), "The URL resolves to a file outside of the root folder");
        FuzzAssert.True(Layout.LocalFileDocumentLoader.TryResolvePath(root, url, out var again) && again == path, "The resolution of a URL is not deterministic");
    }

    /// <summary>
    /// Lays out an HTML document that can load a few files, merges its pages with the ones of another document, and reads the PDF
    /// document back: its links go to its pages or to the web, and never to the URLs that only exist in the tool.
    /// </summary>
    [FuzzTarget("file-conversion-html-layout", MaxLength = 2 * 1024)]
    [FuzzSeedSource(nameof(GetHtmlLayoutSeeds))]
    [FuzzDictionary(nameof(HtmlLayoutTokens))]
    internal static void HtmlLayout(ReadOnlySpan<byte> data)
    {
        var loader = new InMemorySiteLoader(data.ToArray());
        var links = new DocumentLinks(InMemorySiteLoader.BaseUrl, InMemorySiteLoader.GetDocumentKey);
        var document = new PdfDocument();
        var navigation = new PdfNavigationCopier(document, FullPath.FromPath("out.pdf"));
        try
        {
            foreach (var url in new[] { InMemorySiteLoader.Url, InMemorySiteLoader.OtherUrl })
            {
                foreach (var page in LayoutRenderer.Render(loader, url, new PdfSize(300, 400), new ConversionSettings(), renderToPdf: true, firstPageNumber: 0, links, CancellationToken.None))
                {
                    navigation.AddPage(page, document.Pages.Add(page.GetPdfPage()!));
                }
            }
        }
        catch (InsufficientExecutionStackException)
        {
            // The documented error of elements nested too deeply
            return;
        }

        navigation.Copy(copyAttachments: true);
        var output = PdfDocument.Open(document.ToByteArray());
        FuzzAssert.Equal(document.Pages.Count, output.Pages.Count, "The PDF document does not have the pages of the documents");
        foreach (var link in output.Pages.SelectMany(page => page.Annotations.OfType<PdfLinkAnnotation>()))
        {
            FuzzAssert.False(link.Uri is { } uri && links.IsInternalUrl(uri.OriginalString), "A link goes to a URL that only exists in the tool");
            FuzzAssert.True(link.Destination is null || output.Pages.IndexOf(link.Destination.Page) >= 0, "A link goes to a page that the document does not have");
        }

        CheckOutline(output, output.Outlines);

        static void CheckOutline(PdfDocument output, PdfOutlineCollection items)
        {
            foreach (var item in items)
            {
                FuzzAssert.True(item.Destination is null || output.Pages.IndexOf(item.Destination.Page) >= 0, "A bookmark goes to a page that the document does not have");
                CheckOutline(output, item.Children);
            }
        }
    }

    [FuzzTarget("file-conversion-xhtml-repair")]
    [FuzzSeedSource(nameof(GetXhtmlSeeds))]
    [FuzzDictionary(nameof(HtmlLayoutTokens))]
    internal static void XhtmlRepairTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var error = XhtmlRepair.GetError(bytes);
        FuzzAssert.True(error is null || error.Length > 0, "The error of a document has no message");

        // The encoding is a token that a Content-Type header can contain
        var encoding = XhtmlRepair.GetEncodingName(bytes);
        FuzzAssert.True(encoding.Length > 0 && encoding.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'), "The name of the encoding is not valid");

        var html = XhtmlRepair.ToHtml(bytes);
        FuzzAssert.True(html.AsSpan().SequenceEqual(XhtmlRepair.ToHtml(html)), "An empty element is left in the HTML document");
        FuzzAssert.True(html.AsSpan().Count((byte)'<') >= bytes.AsSpan().Count((byte)'<'), "A tag of the document is lost");
    }

    [FuzzTarget("file-conversion-html-to-markdown")]
    [FuzzSeedSource(nameof(GetHtmlSeeds))]
    [FuzzDictionary(nameof(HtmlTokens))]
    internal static void HtmlToMarkdown(string html)
    {
        string markdown;
        try
        {
            markdown = TextDocumentConverter.HtmlToMarkdown(HtmlInputDocument.Parse(Encoding.UTF8.GetBytes(html)), new ConversionSettings());
        }
        catch (ArgumentException)
        {
            // A document nested too deeply
            return;
        }

        FuzzAssert.True(markdown.Length is 0 || markdown[^1] is '\n', "The Markdown document does not end with a new line");
    }

    [FuzzTarget("file-conversion-natural-order")]
    [FuzzSeedSource(nameof(GetNaturalOrderSeeds))]
    internal static void NaturalOrder(string text)
    {
        var parts = text.Split('\n');
        if (parts.Length < 3)
            return;

        var comparer = NaturalStringComparer.Instance;
        var (a, b, c) = (parts[0], parts[1], parts[2]);
        FuzzAssert.Equal(0, comparer.Compare(a, a), "A string is not equal to itself");
        FuzzAssert.Equal(Math.Sign(comparer.Compare(a, b)), -Math.Sign(comparer.Compare(b, a)), "The comparison is not antisymmetric");
        FuzzAssert.Equal(a == b, comparer.Compare(a, b) == 0, "Different strings are equal");
        if (comparer.Compare(a, b) <= 0 && comparer.Compare(b, c) <= 0)
        {
            FuzzAssert.True(comparer.Compare(a, c) <= 0, "The comparison is not transitive");
        }

        // The files of a folder are together: no file of another folder is between two of them
        var folder = a.Replace('\\', '/').TrimEnd('/') + "/";
        var other = b.Replace('\\', '/');
        if (!other.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
        {
            FuzzAssert.Equal(Math.Sign(comparer.Compare(folder + "1", other)), Math.Sign(comparer.Compare(folder + "2", other)), "A file is between the files of another folder");
        }
    }

    // The paths of the documents of a book: the paths of its archive, which are normalized
    private static readonly string[] EpubBasePaths = ["", "content.opf", "OEBPS/content.opf", "OEBPS/Text/chapter.xhtml", "a/b/c/d.xhtml"];

    [FuzzTarget("file-conversion-epub-path")]
    [FuzzSeedSource(nameof(GetEpubPathSeeds))]
    [FuzzDictionary(nameof(EpubPathTokens))]
    internal static void EpubPath(byte basePathIndex, string reference)
    {
        // The first byte selects the path of the document; the rest is the reference, which is arbitrary
        var basePath = EpubBasePaths[basePathIndex % EpubBasePaths.Length];
        var resolved = EpubPackage.ResolvePath(basePath, reference);
        if (resolved is null)
            return;

        foreach (var segment in resolved.Split('/'))
        {
            FuzzAssert.False(segment is "" or "." or "..", "A resolved path has an empty, '.' or '..' segment");
            FuzzAssert.False(segment.Contains('\\', StringComparison.Ordinal) || segment.Contains('\0', StringComparison.Ordinal), "A resolved path has a backslash or a NUL");
        }

        // A resolved path that contains no character to escape resolves to itself: the whitespace around a reference is not part of it
        if (resolved.AsSpan().IndexOfAny("%#?:") < 0 && !char.IsWhiteSpace(resolved[0]) && !char.IsWhiteSpace(resolved[^1]))
        {
            FuzzAssert.Equal(resolved, EpubPackage.ResolvePath(basePath: "", resolved), "Resolving a resolved path changes it");
        }

        // The escaped segments of a resolved path resolve to it (the escaping replaces the unpaired surrogates)
        if (!resolved.AsSpan().ContainsAnyInRange('\uD800', '\uDFFF'))
        {
            FuzzAssert.Equal(resolved, EpubPackage.ResolvePath(basePath: "", string.Join('/', resolved.Split('/').Select(Uri.EscapeDataString))), "Resolving an escaped resolved path changes it");
        }
    }

    [FuzzTarget("file-conversion-epub-package", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetArchiveSeeds))]
    [FuzzDictionary(nameof(EpubTokens))]
    internal static void EpubPackageTarget(ReadOnlySpan<byte> data)
    {
        using var archive = OpenArchive(data);
        if (archive is null)
            return;

        EpubPackage package;
        try
        {
            package = EpubPackage.Read(archive);
        }
        catch (InvalidDataException)
        {
            return;
        }

        foreach (var item in package.Manifest)
        {
            FuzzAssert.Equal(item.Path, EpubPackage.ResolvePath(basePath: "", string.Join('/', item.Path.Split('/').Select(Uri.EscapeDataString))), "A path of the manifest is not normalized");
        }

        foreach (var item in package.Spine)
        {
            FuzzAssert.True(package.Manifest.Contains(item), "An item of the spine is not in the manifest");
        }

        IReadOnlyList<string>? images;
        try
        {
            images = EpubImagePages.Find(archive, package);
        }
        catch (InvalidDataException)
        {
            return;
        }

        if (images is not null)
        {
            FuzzAssert.Equal(package.Spine.Count, images.Count, "The images of a book are not one per document of the reading order");
            foreach (var image in images)
            {
                FuzzAssert.True(package.Spine.Any(item => item.Path == image) || archive.GetEntry(image) is not null, "An image of a book is not in the archive");
            }
        }
    }

    /// <summary>Parses the abbreviated syntax of a geometry: its points are finite, and it can be drawn.</summary>
    [FuzzTarget("file-conversion-xps-geometry")]
    [FuzzSeedSource(nameof(GetXpsGeometrySeeds))]
    [FuzzDictionary(nameof(XpsGeometryTokens))]
    internal static void XpsGeometryTarget(string text)
    {
        var geometry = XpsGeometry.Parse(text);
        var bounds = geometry.GetBounds();
        FuzzAssert.Equal(geometry.Figures.Count is 0, bounds is null, "A geometry with figures has no bounds, or the reverse");
        if (bounds is not { } rectangle)
            return;

        FuzzAssert.True(double.IsFinite(rectangle.Width) && double.IsFinite(rectangle.Height) && rectangle.Width >= 0 && rectangle.Height >= 0, "The bounds of a geometry are not finite");
        foreach (var figure in geometry.Figures)
        {
            foreach (var segment in figure.Segments)
            {
                FuzzAssert.True(rectangle.Contains(new XpsRect(segment.X, segment.Y, segment.X, segment.Y), tolerance: 0), "A point of a geometry is out of its bounds");
            }
        }

        var moved = geometry.Transform(new PdfMatrix(1, 0, 0, 1, 16, 32)).GetBounds()!.Value;
        var tolerance = 1e-9 * new[] { 1e6, Math.Abs(rectangle.Left), Math.Abs(rectangle.Top) }.Max();
        FuzzAssert.True(Math.Abs(moved.Left - rectangle.Left - 16) <= tolerance && Math.Abs(moved.Top - rectangle.Top - 32) <= tolerance, "A translation does not move the bounds of a geometry");

        var document = new PdfDocument();
        var builder = document.Pages.Add(new PdfSize(100, 100)).CreateContentBuilder();
        if (geometry.AppendFill(builder))
        {
            builder.Fill(geometry.FillRule);
        }

        if (geometry.AppendStroke(builder))
        {
            builder.Stroke();
        }

        builder.Complete();
    }

    /// <summary>Parses the indices of a text (the first line) and its characters (the other lines): each character is shown by one glyph.</summary>
    [FuzzTarget("file-conversion-xps-glyphs")]
    [FuzzSeedSource(nameof(GetXpsGlyphSeeds))]
    [FuzzDictionary(nameof(XpsGlyphTokens))]
    internal static void XpsGlyphsTarget(string data)
    {
        var separator = data.IndexOf('\n', StringComparison.Ordinal);
        var (indices, text) = separator < 0 ? (data, "") : (data[..separator], data[(separator + 1)..]);
        var glyphs = XpsGlyph.Parse(text, indices, codePoint => codePoint % 1000);

        FuzzAssert.Equal(text, string.Concat(glyphs.Select(glyph => glyph.Text)), "The glyphs do not show the characters of the text");
        foreach (var glyph in glyphs)
        {
            FuzzAssert.True(glyph.GlyphId is >= 0 and <= ushort.MaxValue, "A glyph identifier is not valid");
            FuzzAssert.True(glyph.Advance is not { } advance || double.IsFinite(advance), "The advance of a glyph is not finite");
        }
    }

    /// <summary>Converts a page to a PDF document, reads it back, and renders it.</summary>
    [FuzzTarget("file-conversion-xps-page", MaxLength = 4 * 1024)]
    [FuzzSeedSource(nameof(GetXpsPageSeeds))]
    [FuzzDictionary(nameof(XpsTokens))]
    internal static void XpsPageTarget(string content) => ConvertXps(TestFiles.CreateXps([content, TestFiles.CreateXpsGlyphs("Second page", attributes: "Name=\"a\"")]));

    /// <summary>Converts a whole XPS document: its package can be damaged.</summary>
    [FuzzTarget("file-conversion-xps-package", MaxLength = 64 * 1024)]
    [FuzzSeedSource(nameof(GetXpsPackageSeeds))]
    [FuzzDictionary(nameof(XpsPackageTokens))]
    internal static void XpsPackageTarget(ReadOnlySpan<byte> data) => ConvertXps(data.ToArray());

    private static void ConvertXps(byte[] data)
    {
        using var archive = OpenArchive(data);
        if (archive is null)
            return;

        PdfDocument document;
        try
        {
            using var package = new XpsPackage(archive);
            document = XpsConverter.Convert(package, new ConversionSettings(), static _ => { }, CancellationToken.None);
        }
        catch (Exception ex) when (ex is InvalidDataException or InsufficientExecutionStackException)
        {
            return;
        }

        FuzzAssert.True(XpsPackage.IsXpsDocument(new MemoryStream(data)), "An XPS document that is converted is not detected");
        var output = PdfDocument.Open(document.ToByteArray());
        FuzzAssert.Equal(document.Pages.Count, output.Pages.Count, "The PDF document does not have the pages of the XPS document");
        foreach (var page in output.Pages)
        {
            page.ExtractText();
            foreach (var link in page.Annotations.OfType<PdfLinkAnnotation>())
            {
                FuzzAssert.True(link.Destination is null || output.Pages.IndexOf(link.Destination.Page) >= 0, "A link goes to a page that the document does not have");
            }

            if (page.MediaBox is { Width: < 1000, Height: < 1000 })
            {
                using var session = new PdfRenderSession(output, new PdfRenderOptions { Dpi = 24 });
                using var image = session.RenderPage(page, CancellationToken.None);
            }
        }
    }

    [FuzzTarget("file-conversion-comic", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetArchiveSeeds))]
    [FuzzDictionary(nameof(ArchiveTokens))]
    internal static void Comic(ReadOnlySpan<byte> data)
    {
        using var archive = OpenAnyArchive(data);
        if (archive is null)
            return;

        List<ArchiveEntry> entries;
        try
        {
            entries = [.. ArchiveInputDocument.GetPageEntries(archive)];
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArchivePasswordException)
        {
            // An archive with too many entries, or a symbolic link whose target cannot be read (or is encrypted: the archive is
            // opened without password)
            return;
        }

        for (var i = 1; i < entries.Count; i++)
        {
            FuzzAssert.True(NaturalStringComparer.Instance.Compare(entries[i - 1].FullName, entries[i].FullName) <= 0, "The pages of an archive are not sorted");
        }

        foreach (var entry in entries)
        {
            FuzzAssert.False(entry.IsDirectory || entry.LinkTarget is not null, "A page of an archive is a directory or a link");
            FuzzAssert.True(FileFormat.FromExtension(Path.GetExtension(entry.Name)) is { Kind: FileFormatKind.Image }, "A page of an archive is not an image file");
        }
    }

    [FuzzTarget("file-conversion-archive-copy", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetArchiveSeeds))]
    [FuzzDictionary(nameof(ArchiveTokens))]
    internal static void ArchiveCopy(ReadOnlySpan<byte> data)
    {
        using var archive = OpenAnyArchive(data);
        if (archive is null || archive.Entries.Count > 1000)
            return;

        // The content of the files, read once: the copy must give the same content. The copy keeps the entries that have the
        // same name, so the content of such a name depends on the entry a reader picks: these names are not checked
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var duplicatedNames = archive.Entries.GroupBy(entry => entry.FullName.TrimEnd('/'), StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        try
        {
            foreach (var entry in archive.Entries)
            {
                // The copy skips the entries without a name (fuzz regression: a zip entry whose name is empty)
                if (!entry.IsDirectory && entry.LinkTarget is null && entry.HardLinkTarget is null && entry.FullName.TrimEnd('/').Length > 0 && !duplicatedNames.Contains(entry.FullName.TrimEnd('/')))
                {
                    files[entry.FullName] = ArchiveFiles.ReadEntry(entry, maxLength: 1024 * 1024);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
        {
            return;
        }

        foreach (var archiveType in new[] { ArchiveType.Zip, ArchiveType.Tar })
        {
            using var output = new MemoryStream();
            int count;
            try
            {
                using var writer = ArchiveWriter.Create(output, archiveType, new ConversionSettings(), storeByDefault: true);
                count = ArchiveOutputWriter.Copy(archive, writer, _ => { }, CancellationToken.None);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException or ArgumentException or InvalidOperationException)
            {
                // Names the output format cannot store (empty, too long, duplicated...), or content that is not valid
                return;
            }

            // A tar archive without entries has no header: no reader can detect its format
            if (count is 0)
                continue;

            output.Position = 0;
            using var copy = Compression.ArchiveFile.Open(output);
            foreach (var (name, content) in files)
            {
                // A backslash is a separator in the name of a zip entry written by an MS-DOS host, as the copy is: the name is
                // read back with a slash (fuzz regression)
                if (archiveType == ArchiveType.Zip && name.Contains('\\', StringComparison.Ordinal))
                    continue;

                var copied = copy.GetEntry(name.TrimEnd('/'));
                if (copied is null)
                {
                    FuzzAssert.Fail($"A file of the archive is not in the {archiveType} copy: {FuzzAssert.Format(name)} (copy: {string.Join(", ", copy.Entries.Select(entry => FuzzAssert.Format(entry.FullName)))})");
                }

                FuzzAssert.True(content.AsSpan().SequenceEqual(ArchiveFiles.ReadEntry(copied)), "The content of a file of the archive differs in the copy");
            }
        }
    }

    [FuzzTarget("file-conversion-detect-format", MaxLength = 512 * 1024)]
    [FuzzSeedSource(nameof(GetDetectFormatSeeds))]
    [FuzzDictionary(nameof(DetectFormatTokens))]
    internal static void DetectFormat(ReadOnlySpan<byte> data)
    {
        using var stream = new MemoryStream(data.ToArray(), writable: false);
        var format = Converter.DetectFormat(stream, "input.bin");
        if (format is { Kind: FileFormatKind.Image })
        {
            // A TIFF file is a DNG file when its first directory has a DNGVersion tag, and the brands of an AVIF or HEIC file are in
            // its first box: the converter looks for them in the first bytes of the file only (fuzz regressions: a tag and a brand past
            // the first 68 bytes)
            FuzzAssert.Equal(format.ImageFormat, Image.DetectFormat(data[..Math.Min(data.Length, Converter.ImageDetectionLength)]), "The detected format is not the image format of the content");
        }

        if (format is { Kind: FileFormatKind.Archive })
        {
            FuzzAssert.Equal(format, FileFormat.FromArchiveType(format.ArchiveType, comic: false), "The detected archive format is not the format of its container");
        }

        if (format is { Kind: FileFormatKind.Mailbox or FileFormatKind.EmailMessage })
        {
            FuzzAssert.True(EmailFormatDetector.Detect(data) is not EmailFileFormat.Unknown, "An email format is detected from content the email library does not recognize");
        }

        FuzzAssert.Equal(MobiBook.HasSignature(data), format == FileFormat.Mobi, "A file is detected as a MOBI book without its signature, or the reverse");
        if (format == FileFormat.Svg)
        {
            FuzzAssert.True(data.IndexOf("<svg"u8) >= 0 || Encoding.ASCII.GetString(data).Contains("<!DOCTYPE svg", StringComparison.OrdinalIgnoreCase), "A file without an svg element is detected as an SVG document");
        }

        // The extension of a comic book archive makes an archive a comic book archive, whatever its container
        stream.Position = 0;
        var comicFormat = Converter.DetectFormat(stream, "input.cbz");
        if (format is { Kind: FileFormatKind.Archive } && comicFormat is { Kind: FileFormatKind.Comic })
        {
            FuzzAssert.Equal(format.ArchiveType, comicFormat.ArchiveType, "The container of a comic book archive is not the one of the archive");
        }
    }

    /// <summary>
    /// Renders an SVG document (or a gzip-compressed one) to an image that fits in 32x32 pixels: the image has the size of the
    /// document scaled to fit, whatever the document paints out of its box.
    /// </summary>
    [FuzzTarget("file-conversion-svg")]
    [FuzzSeedSource(nameof(GetSvgSeeds))]
    [FuzzDictionary(nameof(SvgTokens))]
    internal static void SvgTarget(ReadOnlySpan<byte> data)
    {
        const int Size = 32;
        byte[] content;
        try
        {
            content = SvgInputDocument.ReadContent(data.ToArray());
        }
        catch (InvalidDataException)
        {
            // A gzip stream that is not valid
            return;
        }

        ConversionPage page;
        try
        {
            page = SvgRenderer.RenderToImage(new InMemorySvgLoader(content), InMemorySvgLoader.Url, "drawing.svg", pageNumber: 1, imageWidth: Size, imageHeight: Size, CancellationToken.None);
        }
        catch (ConversionException)
        {
            // Not an SVG document, or a document with an empty size
            return;
        }

        using var image = page.RenderImage(CancellationToken.None);
        FuzzAssert.True(image.Size.Width is >= 1 and <= Size && image.Size.Height is >= 1 and <= Size, "The image of an SVG document does not fit in --svg-width and --svg-height");
        FuzzAssert.True(image.Size.Width == Size || image.Size.Height == Size, "The image of an SVG document is not scaled to fit --svg-width and --svg-height");
    }

    /// <summary>
    /// Converts a message to EML, MSG, EMLX and twice to one mbox file: an EML output has only CRLF line breaks, and the lines of an EML input are kept;
    /// the MSG, EMLX and mbox outputs are read back.
    /// </summary>
    [FuzzTarget("file-conversion-email-message", MaxLength = 16 * 1024)]
    [FuzzSeedSource(nameof(GetEmailSeeds))]
    [FuzzDictionary(nameof(EmailTokens))]
    internal static void EmailMessage(ReadOnlySpan<byte> data)
    {
        FileFormat? format;
        using (var stream = new MemoryStream(data.ToArray(), writable: false))
        {
            format = Converter.DetectFormat(stream, "input.bin");
        }

        if (format is not { Kind: FileFormatKind.EmailMessage })
            return;

        var directory = FullPath.FromPath(Path.Combine(Path.GetTempPath(), "file-conversion-email-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(directory);
        try
        {
            var input = directory / "input.bin";
            File.WriteAllBytes(input, data.ToArray());
            var eml = directory / "output.eml";
            var msg = directory / "output.msg";
            var emlx = directory / "output.emlx";
            var mbox = directory / "output.mbox";
            try
            {
                EmailOutputWriter.WriteMessage(input, format, eml, FileFormat.Eml, CancellationToken.None);
                EmailOutputWriter.WriteMessage(input, format, msg, FileFormat.Msg, CancellationToken.None);
                EmailOutputWriter.WriteMessage(input, format, emlx, FileFormat.Emlx, CancellationToken.None);
                EmailOutputWriter.WriteMessages([(input, format), (input, format)], mbox, FileFormat.Mbox, new ConversionSettings(), TextWriter.Null, CancellationToken.None);
            }
            catch (EmailException)
            {
                // The documented error of a message that is not valid or uses a feature the library does not support
                return;
            }

            var output = File.ReadAllBytes(eml);
            FuzzAssert.Equal(output.AsSpan().Count((byte)'\n'), output.AsSpan().Count("\r\n"u8), "The EML output has a line break that is not CRLF");
            if (format == FileFormat.Eml)
            {
                FuzzAssert.Equal(ToLines(data), ToLines(output), "The EML output does not have the lines of the EML input");
            }

            MsgFile.Load(msg);
            EmlxFile.Load(emlx);

            // The mbox file has the two messages, and the lines of an EML input (the mbox format escapes the lines that start with "From ",
            // and its lines end with LF: a line that ends with CR before its CRLF line break reads as a line that ends with CRLF)
            var messages = MboxReader.ReadMessages(mbox).ToList();
            FuzzAssert.Equal(2, messages.Count, "The mbox file does not have a message per input");
            if (format == FileFormat.Eml && !Encoding.Latin1.GetString(data).ReplaceLineEndings("\n").Contains("\nFrom ", StringComparison.Ordinal) && !data.StartsWith("From "u8) && data.IndexOf("\r\r\n"u8) < 0)
            {
                FuzzAssert.Equal(ToLines(data), ToLines(messages[0].Content.Span), "The mbox file does not have the lines of the EML input");
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }

        static string ToLines(ReadOnlySpan<byte> value) => Encoding.Latin1.GetString(value).ReplaceLineEndings("\n").TrimEnd('\n');
    }

    [FuzzTarget("file-conversion-mobi", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetMobiSeeds))]
    [FuzzDictionary(nameof(MobiTokens))]
    internal static void MobiBookTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        MobiBook book;
        try
        {
            book = MobiBook.Read(bytes);
        }
        catch (InvalidDataException)
        {
            // The documented error of a file that is not a MOBI book
            return;
        }

        FuzzAssert.True(MobiBook.HasSignature(bytes), "A file without the signature of a MOBI book is read as a book");
        FuzzAssert.True(book.Mobi6 is not null || book.Kf8 is not null, "A book has no version");
        FuzzAssert.True(book.Kf8 is null || book.Kf8.IsKf8, "The KF8 version of a book is not a KF8 header");
        if (book.Mobi6 is { } mobi6)
        {
            CheckMobi6(book, mobi6);
        }

        if (book.Kf8 is { } kf8)
        {
            CheckKf8(book, kf8);
        }
    }

    private static void CheckMobi6(MobiBook book, MobiHeader header)
    {
        byte[] text;
        try
        {
            text = book.ReadText(header);
        }
        catch (InvalidDataException)
        {
            // The documented error of a text that cannot be decompressed
            return;
        }

        FuzzAssert.True(text.Length <= MobiBook.MaxTextLength, "The text of a book is longer than the maximum length");
        FuzzAssert.True(text.AsSpan().SequenceEqual(book.ReadText(header)), "The text of a book is not the same when it is read again");

        var html = CheckMobiHtml(text, header.IsUtf8, out var images);
        var loader = new MobiDocumentLoader(book, html, header.EncodingName, kf8: null);
        FuzzAssert.True(Load(loader, MobiHtml.DocumentUrl) is not null, "The HTML of the book is a network error");
        foreach (var index in images)
        {
            // An image is an image of a supported format, a font, or is not found
            FuzzAssert.True(Load(loader, MobiHtml.GetImageUrl(index)) is not null, "The URL of an image of the book is a network error");
        }

        CheckCover(book, images);
    }

    private static void CheckKf8(MobiBook book, MobiHeader header)
    {
        Kf8Content content;
        try
        {
            content = Kf8Content.Read(book, header);
        }
        catch (InvalidDataException)
        {
            // The documented error of a KF8 version whose text, flows or indexes are not valid
            return;
        }

        FuzzAssert.True(content.Parts.Count > 0, "A KF8 book has no document");
        FuzzAssert.Equal(content.Parts.Count, content.PartsAreXml.Count, "A document of a KF8 book has no media type");
        FuzzAssert.True(content.Flows.Count > 0 && content.Flows[0].Length is 0, "The first flow of a KF8 book is not the documents");
        FuzzAssert.False(content.ResourceIndexes.Any(index => index < 1), "A KF8 book uses a resource whose number is not positive");
        if (content.ImagePages is { } imagePages)
        {
            FuzzAssert.Equal(content.Parts.Count, imagePages.Count, "The images of a KF8 comic are not one per document");
            foreach (var index in imagePages)
            {
                FuzzAssert.True(book.GetImage(index) is { } image && Image.DetectFormat(image.Span) is not (ImageFormat.Unknown or ImageFormat.Custom), "A page of a KF8 comic is not an image");
            }
        }

        var loader = new MobiDocumentLoader(book, html: null, header.EncodingName, content);
        for (var i = 0; i < content.Parts.Count; i++)
        {
            FuzzAssert.Equal(i, Kf8Content.GetPartIndex(Kf8Content.GetPartUrl(i)), "The URL of a document does not give its index back");
            var resource = Load(loader, Kf8Content.GetPartUrl(i) + "#anchor");
            FuzzAssert.True(resource?.ContentBytes is { } bytes && bytes.Span.SequenceEqual(content.Parts[i]), "The URL of a document does not serve the document");
        }

        for (var i = 1; i < content.Flows.Count; i++)
        {
            FuzzAssert.Equal(i, Kf8Content.GetFlowIndex(Kf8Content.GetFlowUrl(i, "text/css"), out _), "The URL of a flow does not give its index back");
            FuzzAssert.True(Load(loader, Kf8Content.GetFlowUrl(i, "text/css")) is not null, "The URL of a flow is a network error");
        }

        foreach (var index in content.ResourceIndexes)
        {
            FuzzAssert.True(Load(loader, MobiHtml.GetImageUrl(index)) is not null, "The URL of a resource of the book is a network error");
        }

        CheckCover(book, content.ResourceIndexes);
    }

    private static void CheckCover(MobiBook book, IReadOnlySet<int> images)
    {
        if (MobiInputDocument.GetCover(book, images) is { } cover)
        {
            FuzzAssert.True(book.CoverImageIndex is { } coverIndex && !images.Contains(coverIndex), "The cover is a page of its own although the text shows it");
            FuzzAssert.Equal(cover.Format, Image.DetectFormat(cover.Data.Span), "The format of the cover is not the format of its data");
        }
    }

    private static WebPlatform.Dom.DocumentResource? Load(MobiDocumentLoader loader, string url)
        => loader.LoadAsync(new WebPlatform.Dom.DocumentRequest(url), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    [FuzzTarget("file-conversion-mobi-font")]
    [FuzzSeedSource(nameof(GetMobiFontSeeds))]
    [FuzzDictionary(nameof(MobiFontTokens))]
    internal static void MobiFontTarget(byte flags, ReadOnlySpan<byte> data)
    {
        // The first byte gives the flags of the record: the rest is the font file
        var font = data.ToArray();
        var record = TestFiles.CreateFontRecord(font, compress: (flags & 1) is not 0, obfuscate: (flags & 2) is not 0);
        FuzzAssert.True(MobiFont.Decode(record).AsSpan().SequenceEqual(font), "A font does not round-trip through a FONT record");

        // Any record decodes, or is reported as not valid
        try
        {
            MobiFont.Decode(data);
        }
        catch (InvalidDataException)
        {
        }
    }

    [FuzzTarget("file-conversion-mobi-html")]
    [FuzzSeedSource(nameof(GetMobiHtmlSeeds))]
    [FuzzDictionary(nameof(MobiHtmlTokens))]
    internal static void MobiHtmlTarget(byte isUtf8Byte, ReadOnlySpan<byte> data)
    {
        // The first byte tells whether the text is UTF-8
        var isUtf8 = (isUtf8Byte & 1) is 0;
        CheckMobiHtml(data, isUtf8, out _);
    }

    private static byte[] CheckMobiHtml(ReadOnlySpan<byte> text, bool isUtf8, out IReadOnlySet<int> images)
    {
        var html = MobiHtml.Convert(text, isUtf8, out images);
        FuzzAssert.True(html.AsSpan().SequenceEqual(MobiHtml.Convert(text, isUtf8, out _)), "The conversion of the text of a book is not deterministic");

        var htmlText = Encoding.Latin1.GetString(html);
        foreach (var index in images)
        {
            FuzzAssert.True(htmlText.Contains($"src=\"{MobiHtml.GetImageUrl(index)}\"", StringComparison.Ordinal), "An image of the text has no URL");
            FuzzAssert.Equal(index, MobiHtml.GetImageIndex(MobiHtml.GetImageUrl(index)), "The URL of an image does not give its index back");
        }

        // The anchors and the attributes go between the characters of a UTF-8 text
        if (isUtf8 && System.Text.Unicode.Utf8.IsValid(text))
        {
            FuzzAssert.True(System.Text.Unicode.Utf8.IsValid(html), "The conversion splits a character of a UTF-8 text");
        }

        return html;
    }

    [FuzzTarget("file-conversion-palmdoc")]
    [FuzzSeedSource(nameof(GetMobiHtmlSeeds))]
    [FuzzDictionary(nameof(MobiHtmlTokens))]
    internal static void PalmDoc(ReadOnlySpan<byte> data)
    {
        // A text record holds 4096 bytes of text
        var text = data[..Math.Min(data.Length, 4096)];
        var output = new MobiBuffer(MobiBook.MaxTextLength);
        PalmDocCompression.Decompress(TestFiles.CompressPalmDoc(text), output);
        FuzzAssert.True(output.WrittenSpan.SequenceEqual(text), "The PalmDOC compression does not round-trip");

        // Any data decompresses, or is reported as not valid
        try
        {
            PalmDocCompression.Decompress(text, new MobiBuffer(MobiBook.MaxTextLength));
        }
        catch (InvalidDataException)
        {
        }
    }

    private static Archive? OpenAnyArchive(ReadOnlySpan<byte> data)
    {
        try
        {
            // The memory of the decoders is limited, as in the Compression targets: the default (2 GB) allows the model of a PPMd
            // entry that the fuzzing process cannot allocate (OutOfMemoryException)
            return Compression.ArchiveFile.Open(new MemoryStream(data.ToArray(), writable: false), new Compression.ArchiveReaderOptions { MaxMemoryUsage = 16 << 20 });
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or NotSupportedException)
        {
            // The documented errors of an archive that is not valid, encrypted or uses a method that is not supported
            return null;
        }
    }

    private static ZipArchive? OpenArchive(ReadOnlySpan<byte> data)
    {
        try
        {
            return new ZipArchive(new MemoryStream(data.ToArray(), writable: false), ZipArchiveMode.Read);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTemplateSeeds()
    {
        string[] templates = ["{name}-{page}.{ext}", "{name}-{page:0000}.{ext}", "{index:0}_{count}", "{{literal}}-{name}", "{dir}/x", "out/page-{page:000}-of-{count}.png", "{dir}/converted/{name}.{ext}"];
        for (var i = 0; i < templates.Length; i++)
        {
            yield return FuzzSeed.FromText($"template-{i}", templates[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPdfPermissionsSeeds()
    {
        string[] values = ["All", "none", "print,PrintHighQuality", "Print, CopyContent", "Print,4", ""];
        for (var i = 0; i < values.Length; i++)
        {
            yield return FuzzSeed.FromText($"permissions-{i}", values[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMarkdownSeeds()
    {
        string[] documents =
        [
            "---\ntitle: \"Front & title\"\n---\n# Heading\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n- [x] done\n",
            "# Tom & *Jerry*\n\nText",
            "Title\n=====\n\nText",
            "Text only",
            "<script>alert(1)</script>\n\n| a | b |\n|---|---|\n| 1 | 2 |\n",
            "# <b>bold</b> heading\n",
            "",
        ];
        for (var i = 0; i < documents.Length; i++)
        {
            yield return FuzzSeed.FromText($"markdown-{i}", documents[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLocalFileUrlSeeds()
    {
        string[] urls =
        [
            "https://local.invalid/a/b.png", "https://local.invalid/a/./b.css?v=1#top", "https://local.invalid/a/../b%20c.png",
            "https://local.invalid/../secret.txt", "https://local.invalid/a/../../secret.txt", "https://local.invalid/%2e%2e/secret.txt",
            "https://local.invalid/a%2F..%2F..%2Fsecret.txt", "https://local.invalid/C:%5Csecret.txt", "https://local.invalid/",
            "https://example.com/a.png", "file:///etc/passwd",
        ];
        for (var i = 0; i < urls.Length; i++)
        {
            yield return FuzzSeed.FromText($"url-{i}", urls[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHtmlSeeds()
    {
        string[] documents =
        [
            "<!DOCTYPE html><html><head><title>Head title</title></head><body><h1>Hello</h1><p>Some <b>bold</b> text</p><ul><li>item</li></ul></body></html>",
            "<p>Fragment</p>",
            "<table><tr><td>a</td><td>b</td></tr></table>",
            "",
        ];
        for (var i = 0; i < documents.Length; i++)
        {
            yield return FuzzSeed.FromText($"html-{i}", documents[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHtmlLayoutSeeds()
    {
        // The documents of the unit tests
        string[] documents =
        [
            """<title>Doc A</title><h1>A</h1><p><a href="other.html#target">B</a></p><p><a href="notes%20c.txt?x#y">C</a></p><p><a href="#end">D</a></p><h2 id="end">End</h2>""",
            """<link rel="stylesheet" href="style.css"><img src="pixel.png"><img src="missing.png"><p>One</p><p style="break-before: page">Two</p>""",
            """<head><meta http-equiv="refresh" content="0; url=other.html"></head><p>First document</p>""",
            """<h1>Contents</h1><a href="https://example.com/a?b#c">Site</a><a href="other.html">Two</a><div><div><div>Nested</div></div></div>""",
            "",
        ];
        for (var i = 0; i < documents.Length; i++)
        {
            yield return FuzzSeed.FromText($"layout-{i}", documents[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetXhtmlSeeds()
    {
        string[] documents =
        [
            """<?xml version="1.0" encoding="UTF-8"?><html xmlns="http://www.w3.org/1999/xhtml"><head><title/><script/></head><body><a id="start"/><p>Second & last<br>chapter</body></html>""",
            """<?xml version='1.0' encoding='windows-1252'?><html xmlns="http://www.w3.org/1999/xhtml"><body><p>Text</p><br/><img src="a.png"/></body></html>""",
            """<!DOCTYPE html PUBLIC "-//W3C//DTD XHTML 1.1//EN" "http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd"><html xmlns="http://www.w3.org/1999/xhtml"><body>&nbsp;</body></html>""",
            "<a x//><b  //>",
        ];
        for (var i = 0; i < documents.Length; i++)
        {
            yield return FuzzSeed.FromText($"xhtml-{i}", documents[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPageRangeSeeds()
    {
        string[] ranges = ["1-3,7,10-", "5", "2-3,5", "1-2", "3-1", "1,,2"];
        for (var i = 0; i < ranges.Length; i++)
        {
            yield return FuzzSeed.FromText($"range-{i}", ranges[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNaturalOrderSeeds()
    {
        yield return FuzzSeed.FromText("pages", "page10.jpg\nPage2.jpg\npage01.jpg");
        yield return FuzzSeed.FromText("numbers", "001\n1\n01");
        yield return FuzzSeed.FromText("folders", "Chapter 1\nChapter 1.5/1.jpg\nChapter 1/2.jpg");
        yield return FuzzSeed.FromText("extensions", "01.jpg\n01-2.jpg\n01");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetEpubPathSeeds()
    {
        yield return FuzzSeed.FromText("relative", "\u0002text/ch1.xhtml");
        yield return FuzzSeed.FromText("parent", "\u0003../images/a%20b.png#frag");
        yield return FuzzSeed.FromText("escape", "\u0002../../escape.xhtml");
        yield return FuzzSeed.FromText("absolute", "\u0002https://example.com/a.png");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetEmailSeeds()
    {
        yield return ("eml", TestFiles.CreateEml("Hello"));
        yield return ("eml-lf", "From: alice@example.com\nSubject: Hello\n\nHello\n"u8.ToArray());
        yield return ("eml-multipart", "From: alice@example.com\r\nSubject: Parts\r\nMIME-Version: 1.0\r\nContent-Type: multipart/mixed; boundary=b\r\n\r\npreamble\r\n--b\r\nContent-Type: text/plain\r\n\r\nHello\r\n--b\r\nContent-Type: application/octet-stream\r\nContent-Transfer-Encoding: base64\r\n\r\nAAEC\r\n--b--\r\n"u8.ToArray());
        yield return ("msg", TestFiles.CreateMsg("Hello"));
        yield return ("tnef", TestFiles.CreateTnef("Hello"));
        using var emlx = new MemoryStream();
        EmlxFile.Save(MimeMessage.Load(TestFiles.CreateEml("Hello")), emlx, EmlxFlags.Read);
        yield return ("emlx", emlx.ToArray());
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMobiSeeds()
    {
        yield return ("mobi-palmdoc", TestFiles.CreateTextMobi());
        yield return ("mobi-huffcdic", TestFiles.CreateTextMobi(TestFiles.MobiCompression.HuffCdic, utf8: false, trailingEntries: true));
        yield return ("mobi-uncompressed", TestFiles.CreateTextMobi(TestFiles.MobiCompression.None, trailingEntries: true));
        yield return ("mobi-drm", TestFiles.CreateMobi("<p>Text</p>", encryption: 2));
        yield return ("mobi-kf8", TestFiles.CreateMobi("<p>Text</p>", fileVersion: 8));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetKf8Seeds()
    {
        yield return ("kf8-text", TestFiles.CreateTextKf8());
        yield return ("kf8-huffcdic", TestFiles.CreateTextKf8(compression: TestFiles.MobiCompression.HuffCdic, trailingEntries: true));
        yield return ("kf8-joint", TestFiles.CreateTextKf8(mobi6Html: "<html><body><p>The MOBI 6 version</p></body></html>"));
        yield return ("kf8-joint-corrupt", TestFiles.CreateTextKf8(mobi6Html: "<p>MOBI 6</p>", corruptFdst: true));
        yield return ("kf8-comic", TestFiles.CreateComicKf8());
        yield return ("kf8-svg-cover", TestFiles.CreateKf8([TestFiles.CreateKf8Xhtml("""<div><img src="kindle:flow:0002?mime=image/svg+xml" alt=""/></div>""")], ["p { margin: 0 }", """<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" viewBox="0 0 30 40"><image width="30" height="40" xlink:href="kindle:embed:0001?mime=image/jpeg"/></svg>"""], [TestFiles.CreateImage(30, 40, ImageFormat.Jpeg)], coverIndex: 1));
        yield return ("kf8-svg-shown-several-times", TestFiles.CreateKf8([TestFiles.CreateKf8Xhtml(string.Concat(Enumerable.Repeat("""<img src="kindle:flow:0002?mime=image/svg+xml" alt=""/>""", 5)))], ["p { margin: 0 }", """<svg xmlns="http://www.w3.org/2000/svg"><g><g><desc>Nested</desc></g></g></svg>"""]));
        yield return ("kf8-font", TestFiles.CreateKf8([TestFiles.CreateKf8Xhtml("<p>Text</p>")], ["@font-face { src: url(kindle:embed:0001?mime=application/x-font-ttf) }"], [TestFiles.CreateFontRecord([0, 1, 0, 0, 1, 2, 3], compress: true, obfuscate: true)]));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMobiFontSeeds()
    {
        byte[] font = [0, 1, 0, 0, .. Enumerable.Range(0, 1200).Select(i => (byte)(i % 251))];
        for (var flags = 0; flags < 4; flags++)
        {
            yield return ($"font-{flags.ToString(CultureInfo.InvariantCulture)}", [(byte)flags, .. font]);
            yield return ($"font-record-{flags.ToString(CultureInfo.InvariantCulture)}", [(byte)flags, .. TestFiles.CreateFontRecord(font, compress: (flags & 1) is not 0, obfuscate: (flags & 2) is not 0)]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMobiHtmlSeeds()
    {
        // The first byte is 0 for a UTF-8 text, 1 for a Windows-1252 text
        string[] documents =
        [
            """<html><head><guide><reference type="toc" filepos=5 /></guide></head><body><p>Hello <a filepos="0000000125">link</a></p><img recindex='3' hirecindex="4" alt=""><mbp:pagebreak/><p>End</p></body></html>""",
            """<html><body><p><a filepos=0000000060>Go</a></p><h1>Chapter one</h1><img recindex="00001" /><mbp:pagebreak/><h1>Chapter two</h1></body></html>""",
            """<p>Le café coûte 3 €.</p><a filepos=13>é</a><a filepos=14>split</a>""",
            "",
        ];
        for (var i = 0; i < documents.Length; i++)
        {
            yield return ($"mobi-html-utf8-{i}", [0, .. Encoding.UTF8.GetBytes(documents[i])]);
            yield return ($"mobi-html-1252-{i}", [1, .. Encoding.Latin1.GetBytes(documents[i])]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSvgSeeds()
    {
        // The documents of the unit tests
        string[] documents =
        [
            """<svg xmlns="http://www.w3.org/2000/svg" width="40" height="20"><rect width="20" height="20" fill="red"/><circle cx="30" cy="10" r="10" fill="blue"/></svg>""",
            """<?xml version="1.0" encoding="UTF-8"?>""" + "\n" + """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 5"><rect width="5" height="5" fill="#00ff00"/></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg" width="100%" height="100%" viewBox="0 0 64 32"><rect width="100%" height="100%" fill="red"/></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg" height="10" viewBox="0,0,10,5"><rect width="100%" height="100%" fill="red"/></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg" width="2em" height="1in"/>""",
            """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 400 200"><rect width="200" height="200" fill="red"/><text x="250" y="100">Hello</text></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="10" height="10"><image width="10" height="10" xlink:href="images/pixel.png"/></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg" width="20" height="10" style="transform: scale(100)"><rect width="20" height="10"/></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg" width="0" height="10"></svg>""",
            """<svg xmlns="http://www.w3.org/2000/svg"><rect""",
            """<svg width="10" height="10"></svg>""",
        ];
        for (var i = 0; i < documents.Length; i++)
        {
            yield return ($"svg-{i}", Encoding.UTF8.GetBytes(documents[i]));
        }

        using var compressed = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(compressed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        {
            gzip.Write(Encoding.UTF8.GetBytes(documents[0]));
        }

        yield return ("svgz", compressed.ToArray());
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDetectFormatSeeds() => GetArchiveSeeds().Concat(GetSvgSeeds()).Concat(GetMobiSeeds()).Concat(GetKf8Seeds()).Concat(GetEmailSeeds()).Append(("pst", TestFiles.CreatePst())).Append(("mbox", TestFiles.CreateMbox("First", "Second"))).Concat(GetXpsPackageSeeds());

    private static IEnumerable<(string Name, string Data)> GetXpsGeometrySeeds()
    {
        string[] seeds = ["M1,2L3,4", "M 1 2 3 4", "m1,2 l2,2", "M1-2L-3.5e1.5", "M0,0 A5,5 0 0110,0", "M5,5 h5 v5 H0 V0", "F1 M10,10 C20,0 60,0 70,40 S90,80 50,70 Q20,60 10,40 A20,15 30 1 1 30,60 H60 V20 Z l5,5"];
        return seeds.Select((seed, index) => ($"geometry-{index.ToString(CultureInfo.InvariantCulture)}", seed));
    }

    private static IEnumerable<(string Name, string Data)> GetXpsGlyphSeeds()
    {
        string[] seeds = ["\nab", "5;6;\nab", "5;6", ";(3:1)20;(1:2)7;8\noffice", ";9;\na\U0001F600b", "(9:9)1\nab", "12,55.5,-10,20\na"];
        return seeds.Select((seed, index) => ($"glyphs-{index.ToString(CultureInfo.InvariantCulture)}", seed));
    }

    private static IEnumerable<(string Name, string Data)> GetXpsPageSeeds()
    {
        yield return ("text", TestFiles.CreateXpsGlyphs("Text", attributes: "Indices=\",100;,200,50,10;\" FixedPage.NavigateUri=\"#a\""));
        yield return ("bold", TestFiles.CreateXpsGlyphs("Bold", attributes: "StyleSimulations=\"BoldItalicSimulation\" Opacity=\"0.5\""));
        yield return ("sideways", TestFiles.CreateXpsGlyphs("Side", attributes: "IsSideways=\"true\"") + TestFiles.CreateXpsGlyphs("RTL", x: 200, attributes: "BidiLevel=\"1\""));
        yield return ("path", """<Path Fill="#80FF0000" Stroke="#0000FF" StrokeThickness="4" StrokeDashArray="2 1 0.5" StrokeDashOffset="-1" StrokeDashCap="Round" Data="F1 M10,10 C20,0 60,0 70,40 S90,80 50,70 Z" RenderTransform="0.9,0.3,-0.3,0.9,140,0"/>""");
        yield return ("path-geometry", """<Path Fill="sc#1,0,0,1" Stroke="#880000"><Path.Data><PathGeometry FillRule="NonZero" Transform="1,0,0,1,20,0"><PathFigure StartPoint="0,0" IsClosed="true"><PolyLineSegment IsStroked="false" Points="60,0 60,60"/><ArcSegment Point="0,60" Size="40,20" RotationAngle="30" SweepDirection="Clockwise" IsLargeArc="true"/></PathFigure></PathGeometry></Path.Data></Path>""");
        yield return ("group", """<Canvas Opacity="0.5" Clip="M0,0 L130,0 130,80 0,80 Z"><Path Fill="#FF0000" Data="M0,0 h80 v50 h-80 z"/><Path Fill="#0000FF" Data="M30,20 h120 v60 h-120 z"/></Canvas>""");
        yield return ("linear", """<Path Data="M0,0 h100 v100 h-100 z"><Path.Fill><LinearGradientBrush StartPoint="10,0" EndPoint="20,5" SpreadMethod="Reflect" ColorInterpolationMode="ScRgbLinearInterpolation"><LinearGradientBrush.GradientStops><GradientStop Color="#FF0000" Offset="0"/><GradientStop Color="#000000FF" Offset="1"/></LinearGradientBrush.GradientStops></LinearGradientBrush></Path.Fill></Path>""");
        yield return ("radial", """<Path Fill="#00FF00" Data="M0,0 h100 v100 h-100 z"><Path.OpacityMask><RadialGradientBrush Center="50,50" GradientOrigin="90,50" RadiusX="30" RadiusY="20" SpreadMethod="Repeat"><RadialGradientBrush.GradientStops><GradientStop Color="#FF0000" Offset="0"/><GradientStop Color="#000000FF" Offset="1"/></RadialGradientBrush.GradientStops></RadialGradientBrush></Path.OpacityMask></Path>""");
        yield return ("image", """<Path Data="M0,0 h100 v100 h-100 z"><Path.Fill><ImageBrush ImageSource="/Images/a.png" Viewbox="0,0,4,2" Viewport="0,0,30,20" TileMode="FlipXY" Opacity="0.5"/></Path.Fill></Path>""");
        yield return ("visual", """<Canvas><Canvas.Resources><ResourceDictionary><VisualBrush x:Key="a" Viewbox="0,0,10,10" Viewport="0,0,20,20" TileMode="Tile"><VisualBrush.Visual><Path Fill="#FF0000" Data="M0,0 h5 v5 z"/></VisualBrush.Visual></VisualBrush></ResourceDictionary></Canvas.Resources><Path Fill="{StaticResource a}" Data="M0,0 h100 v100 h-100 z"/></Canvas>""");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetXpsPackageSeeds()
    {
        yield return ("xps", TestFiles.CreateXps([TestFiles.CreateXpsGlyphs("Text")]));
        yield return ("oxps-interleaved", TestFiles.CreateXps(["<Path Fill=\"#FF0000\" Data=\"M0,0 h100 v100 z\"/>"], openXps: true, outline: """<OutlineEntry OutlineLevel="1" Description="Chapter" OutlineTarget="../FixedDoc.fdoc#Target"/>""", interleaved: true));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetArchiveSeeds()
    {
        yield return ("image-epub", TestFiles.CreateImageEpub());
        yield return ("text-epub", TestFiles.CreateTextEpub());
        yield return ("nested-epub", TestFiles.CreateEpub([("page.xhtml", TestFiles.CreateXhtml("<div><svg><g><title>Title</title><g><desc>Description</desc></g></g></svg><div><div><img src=\"1.png\" alt=\"\"/></div></div></div>"))], [("1.png", TestFiles.CreateImage(1, 1, ImageFormat.Png))]));
        yield return ("encrypted-epub", TestFiles.AddZipEntry(TestFiles.CreateEpub([("a.xhtml", TestFiles.CreateXhtml("<p>Text</p>"))]), "META-INF/encryption.xml", """<encryption><EncryptedData><EncryptionMethod Algorithm="http://www.w3.org/2001/04/xmlenc#aes256-cbc"/><CipherData><CipherReference URI="OEBPS/a.xhtml"/></CipherData></EncryptedData></encryption>"""u8.ToArray()));
        yield return ("cbz", TestFiles.CreateZip(("2.png", TestFiles.CreateImage(2, 2, ImageFormat.Png)), ("10.jpg", TestFiles.CreateImage(2, 2, ImageFormat.Jpeg)), ("__MACOSX/1.png", [1]), ("notes.txt", [1])));
        yield return ("cb7", TestFiles.CreateSevenZip(("dir/", []), ("dir/1.png", TestFiles.CreateImage(2, 2, ImageFormat.Png)), ("a.txt", "A"u8.ToArray())));
        yield return ("cbr", TestFiles.CreateRar(("10.png", TestFiles.CreateImage(2, 2, ImageFormat.Png)), ("2.jpg", TestFiles.CreateImage(2, 2, ImageFormat.Jpeg)), ("ComicInfo.xml", "<ComicInfo/>"u8.ToArray())));
        yield return ("tar", TestFiles.CreateTar(gzip: false, ("dir/", []), ("dir/1.png", TestFiles.CreateImage(2, 2, ImageFormat.Png)), ("link -> dir/1.png", [])));
        yield return ("tar-gz", TestFiles.CreateTar(gzip: true, ("a.txt", "A"u8.ToArray()), ("b/c.txt", "C"u8.ToArray())));
        yield return ("png", TestFiles.CreateImage(1, 1, ImageFormat.Png));
        yield return ("pdf", TestFiles.CreatePdf(1));
    }

    /// <summary>Serves a document, and a few files it can use: another document, a style sheet, and an image.</summary>
    private sealed class InMemorySiteLoader(byte[] content) : DocumentLoader
    {
        public const string BaseUrl = "https://local.invalid/";
        public const string Url = BaseUrl + "page.html";
        public const string OtherUrl = BaseUrl + "other.html";

        private static readonly byte[] Pixel = TestFiles.CreateImage(1, 1, ImageFormat.Png);

        public static string? GetDocumentKey(string url)
        {
            var end = url.AsSpan().IndexOfAny('?', '#');
            var path = end < 0 ? url : url[..end];
            return path is Url or OtherUrl ? path : null;
        }

        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            (byte[] Content, string MediaType)? file = request.Url switch
            {
                Url => (content, "text/html"),
                OtherUrl => ("""<title>Other</title><h1>Other</h1><p><a href="page.html#end">Page</a></p><h2 id="target">Target</h2>"""u8.ToArray(), "text/html"),
                BaseUrl + "style.css" => ("p { color: red; margin: 1cm }"u8.ToArray(), "text/css"),
                BaseUrl + "pixel.png" => (Pixel, "image/png"),
                _ => null,
            };

            return ValueTask.FromResult(file is { } value ? new DocumentResource(value.Content) { Headers = [new("Content-Type", value.MediaType)] } : null);
        }
    }

    /// <summary>Serves an SVG document, and nothing else: the resources it references are network errors.</summary>
    private sealed class InMemorySvgLoader(byte[] content) : DocumentLoader
    {
        public const string Url = "https://local.invalid/drawing.svg";

        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
            => ValueTask.FromResult(request.Url == Url ? new DocumentResource(content) { Headers = [new("Content-Type", "image/svg+xml")] } : null);
    }
}
