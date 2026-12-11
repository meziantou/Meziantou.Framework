using BenchmarkDotNet.Attributes;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging;

namespace Meziantou.Framework.WebPlatform.Benchmarks;

/// <summary>
/// Draws a translucent image with a shadow on a canvas of 300×300 pixels, then reads a pixel, which rasterizes the drawing:
/// the image over its shadow is composited as one image (a layer filtered by a drop shadow).
/// </summary>
[MemoryDiagnoser]
public class CanvasBenchmarks
{
    private BrowsingContext? _context;
    private HtmlCanvasElement? _source;
    private CanvasRenderingContext2D? _target;

    [Params(0, 8)]
    public double ShadowBlur { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _context = new BrowsingContext(new BrowsingContextOptions { RenderingBackend = new ImagingRenderingBackend() });
        var document = _context.Navigate("https://example.com/", _ => "<canvas id=c width=300 height=300></canvas>");
        _source = (HtmlCanvasElement)document.CreateElement("canvas");
        _source.Width = 200;
        _source.Height = 200;
        var source = (CanvasRenderingContext2D)_source.GetContext("2d")!;
        source.FillStyle = "rgba(255, 255, 0, 0.8)";
        source.FillRect(20, 20, 160, 160);
        _target = (CanvasRenderingContext2D)((HtmlCanvasElement)document.GetElementById("c")!).GetContext("2d")!;
    }

    [GlobalCleanup]
    public void Cleanup() => _context?.Dispose();

    [Benchmark]
    public int DrawImageWithShadow()
    {
        var context = _target!;
        context.Reset();
        context.FillStyle = "purple";
        context.FillRect(0, 0, 300, 300);
        context.ShadowColor = "rgba(200, 100, 50, 0.5)";
        context.ShadowOffsetX = 10;
        context.ShadowOffsetY = 10;
        context.ShadowBlur = ShadowBlur;
        context.DrawImage(_source!, 40, 40);
        return context.GetImageData(150, 150, 1, 1).Data.Span[0];
    }
}
