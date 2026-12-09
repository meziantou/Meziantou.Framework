using BenchmarkDotNet.Attributes;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Benchmarks;

/// <summary>
/// Paints the document of <see cref="InvalidationBenchmarks"/> (500 cards and a table of 100 rows with collapsed borders) after a
/// change: the class of a card is toggled, then the display list is requested, which updates the styles and the layout and
/// paints the document again.
/// </summary>
[MemoryDiagnoser]
public class PaintBenchmarks
{
    private BrowsingContext? _context;
    private Document _document = null!;
    private Element _card = null!;

    [GlobalSetup]
    public void Setup()
    {
        _context = new BrowsingContext();
        _document = _context.Navigate("https://example.com/", _ => InvalidationDocument.Create(InvalidationDocumentKind.Static));
        _card = _document.GetElementById("card250")!;
        _ = _document.GetLayoutEngine().GetDisplayList();
    }

    [GlobalCleanup]
    public void Cleanup() => _context?.Dispose();

    /// <summary>Toggles a class of one card, then paints the document.</summary>
    [Benchmark]
    public object? ClassChangePaint()
    {
        _card.ClassList.Toggle("highlight");
        return _document.GetLayoutEngine().GetDisplayList();
    }
}
