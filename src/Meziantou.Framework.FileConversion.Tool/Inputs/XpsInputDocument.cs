using Meziantou.Framework.FileConversionTool.Xps;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.Pdf.Rendering;

namespace Meziantou.Framework.FileConversionTool.Inputs;

/// <summary>An XPS or OpenXPS document, converted to a PDF document: its pages are imported into a PDF output, and rendered for the other outputs.</summary>
internal sealed class XpsInputDocument : InputDocument
{
    private readonly XpsPackage _package;
    private readonly ConversionSettings _settings;
    private readonly Action<string> _warn;
    private PdfRenderSession? _renderSession;

    private XpsInputDocument(FullPath path, XpsPackage package, ConversionSettings settings, Action<string> warn)
        : base(path, FileFormat.Xps)
    {
        _package = package;
        _settings = settings;
        _warn = warn;
        (Title, Author) = package.ReadProperties();
    }

    public override int? PageCount => null;

    public override string? Title { get; }

    public override string? Author { get; }

    public static XpsInputDocument Open(FullPath path, ConversionSettings settings, TextWriter error)
    {
        var archive = ZipFiles.OpenRead(path);
        try
        {
            return new XpsInputDocument(path, new XpsPackage(archive), settings, message => error.WriteLine($"{path}: {message}"));
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    public override IEnumerable<ConversionPage> GetPages(CancellationToken cancellationToken)
    {
        // The links and the outline go to any page: all the pages are converted first
        var document = XpsConverter.Convert(_package, _settings, _warn, cancellationToken);
        var source = new PdfPageSource(document);
        for (var i = 0; i < document.Pages.Count; i++)
        {
            yield return new XpsPage(this, document, source, i + 1);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _renderSession?.Dispose();
            _package.Dispose();
        }

        base.Dispose(disposing);
    }

    private sealed class XpsPage(XpsInputDocument input, PdfDocument document, PdfPageSource source, int pageNumber) : ConversionPage(pageNumber)
    {
        public override PdfPage? GetPdfPage() => document.Pages[PageNumber - 1];

        public override PdfPageSource? GetPdfSource() => source;

        public override Image RenderImage(CancellationToken cancellationToken)
        {
            input._renderSession ??= new PdfRenderSession(document, new PdfRenderOptions { Dpi = input._settings.Dpi });
            return input._renderSession.RenderPage(document.Pages[PageNumber - 1], cancellationToken);
        }
    }
}
