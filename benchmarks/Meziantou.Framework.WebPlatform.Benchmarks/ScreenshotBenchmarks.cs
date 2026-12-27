using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging;

namespace Meziantou.Framework.WebPlatform.Benchmarks;

/// <summary>
/// Takes the screenshot of a page as the reftests of web-platform-tests do: a few boxes in the 800×600 viewport. The page
/// is laid out once (not measured): the rasterization of the 16-bit image and its conversion to 8-bit pixels are measured.
/// </summary>
[MemoryDiagnoser]
public class ScreenshotBenchmarks
{
    private BrowsingContext? _context;
    private BrowsingContext? _longDocumentContext;
    private Dictionary<int, BrowsingContext> _effectsContexts = [];

    [GlobalSetup]
    public void Setup()
    {
        _context = new BrowsingContext(new BrowsingContextOptions { RenderingBackend = new ImagingRenderingBackend() });
        _context.Navigate("https://example.com/", _ => """
            <!DOCTYPE html>
            <style>div { width: 100px; height: 100px; margin: 10px; background: green; border: 2px solid navy; }</style>
            <p>Test passes if there is a filled green square and no red.</p>
            <div></div><div style="background: rgba(0, 0, 255, 0.5)"></div>
            """);
        using var warmup = _context.TakeScreenshot();

        // The viewport in the middle of a long document (about 3,300 elements, 47,000px high): the display list of the
        // whole document is painted once (it is cached), the screenshot rasterizes the part the viewport shows
        _longDocumentContext = new BrowsingContext(new BrowsingContextOptions { RenderingBackend = new ImagingRenderingBackend() });
        var document = _longDocumentContext.Navigate("https://example.com/", _ => CreateLongDocument(sections: 60));
        _ = document.DefaultView!.ScrollTo(0, 20_000);
        using var longDocumentWarmup = _longDocumentContext.TakeScreenshot();

        _effectsContexts = new[] { 1, 4, 8 }.ToDictionary(threads => threads, CreateEffectsContext);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _context?.Dispose();
        _longDocumentContext?.Dispose();
        foreach (var context in _effectsContexts.Values)
        {
            context.Dispose();
        }
    }

    [Benchmark]
    public int TakeScreenshot()
    {
        using var image = _context!.TakeScreenshot();
        return image.Width;
    }

    [Benchmark]
    public int TakeScreenshot_LongDocument()
    {
        using var image = _longDocumentContext!.TakeScreenshot();
        return image.Width;
    }

    [Benchmark]
    public int TakeScreenshotAsPng_LongDocument() => _longDocumentContext!.TakeScreenshotAsPng().Length;

    /// <summary>Draws a 1920x1080 page of large gradients, shadows, blurs and translucent layers with a number of threads.</summary>
    [Benchmark]
    [Arguments(1)]
    [Arguments(4)]
    [Arguments(8)]
    public int TakeScreenshot_LargeEffects(int threads)
    {
        using var image = _effectsContexts[threads].TakeScreenshot();
        return image.Width;
    }

    private static BrowsingContext CreateEffectsContext(int threads)
    {
        var context = new BrowsingContext(new BrowsingContextOptions
        {
            Viewport = new ViewportOptions { Width = 1920, Height = 1080 },
            RenderingBackend = new ImagingRenderingBackend(new ImagingRenderingBackendOptions { MaxDegreeOfParallelism = threads }),
        });
        context.Navigate("https://example.com/", _ => """
            <!DOCTYPE html>
            <style>
              body { margin: 0; height: 100vh; background: linear-gradient(135deg, #1e3a8a, #9333ea) }
              div { position: absolute; width: 800px; height: 420px; border-radius: 32px }
            </style>
            <div style="left: 80px; top: 60px; background: white; box-shadow: 0 24px 60px rgb(0 0 0 / 0.4)"></div>
            <div style="left: 1000px; top: 60px; background: radial-gradient(gold, crimson); filter: blur(12px)"></div>
            <div style="left: 80px; top: 580px; background: teal; opacity: 0.6; transform: rotate(3deg)"></div>
            <div style="left: 900px; top: 400px; backdrop-filter: blur(16px); background: rgb(255 255 255 / 0.2)"></div>
            """);
        using var warmup = context.TakeScreenshot();
        return context;
    }

    /// <summary>A long article: a grid with a navigation column, sections of paragraphs, floats, tables, cards with rounded borders and shadows.</summary>
    private static string CreateLongDocument(int sections)
    {
        var words = "the quick brown fox jumps over lazy dog layout engine renders boxes fragments inline text lines width height margin padding border flexible grid table cell row column paint display list glyph shaping kerning".Split(' ');
        var random = new Random(42);
        string Sentence(int count)
        {
            var sentence = new StringBuilder();
            for (var i = 0; i < count; i++)
            {
                if (i > 0)
                {
                    sentence.Append(' ');
                }

                sentence.Append(words[random.Next(words.Length)]);
            }

            return sentence.ToString();
        }

        var html = new StringBuilder("""
            <!DOCTYPE html><html><head><style>
            body { font: 14px/1.5 sans-serif; margin: 0 }
            header { display: flex; gap: 8px; padding: 8px; background: #eee; position: sticky; top: 0 }
            header a { padding: 2px 6px; border-radius: 3px; color: #06c }
            main { display: grid; grid-template-columns: 200px 1fr; gap: 16px; padding: 8px }
            nav ul { margin: 0; padding-left: 16px }
            section { margin-bottom: 12px }
            h2 { font-size: 20px; border-bottom: 1px solid #aaa; margin: 8px 0 }
            p { margin: 6px 0 }
            code { font-family: monospace; background: #f4f4f4; padding: 0 2px }
            .infobox { float: right; width: 220px; border: 1px solid #ccc; margin: 0 0 8px 8px; padding: 4px; font-size: 12px }
            table { border-collapse: collapse; width: 100% }
            td, th { border: 1px solid #ddd; padding: 2px 4px }
            tr:nth-child(even) td { background: #fafafa }
            .cards { display: flex; flex-wrap: wrap; gap: 6px }
            .card { flex: 1 1 140px; border: 1px solid #ccc; border-radius: 4px; padding: 4px; box-shadow: 0 1px 2px rgba(0,0,0,.2) }
            </style></head><body><header>
            """);
        for (var i = 0; i < 10; i++)
        {
            html.Append("<a href='#s").Append(i).Append("'>Link ").Append(i).Append("</a>");
        }

        html.Append("</header><main><nav><ul>");
        for (var i = 0; i < sections; i++)
        {
            html.Append("<li><a href='#s").Append(i).Append("'>").Append(Sentence(3)).Append("</a></li>");
        }

        html.Append("</ul></nav><article>");
        for (var s = 0; s < sections; s++)
        {
            html.Append("<section id=s").Append(s).Append("><h2>").Append(Sentence(4)).Append("</h2>");
            if (s % 5 == 0)
            {
                html.Append("<div class=infobox><b>Info</b><br>").Append(Sentence(20)).Append("</div>");
            }

            for (var p = 0; p < 4; p++)
            {
                html.Append("<p>");
                for (var k = 0; k < 5; k++)
                {
                    html.Append(Sentence(12)).Append(' ');
                    _ = random.Next(4) switch
                    {
                        0 => html.Append("<a href='#'>").Append(Sentence(2)).Append("</a> "),
                        1 => html.Append("<b>").Append(Sentence(2)).Append("</b> "),
                        2 => html.Append("<code>").Append(Sentence(1)).Append("</code> "),
                        _ => html.Append("<i>").Append(Sentence(3)).Append("</i> "),
                    };
                }

                html.Append("</p>");
            }

            if (s % 3 == 0)
            {
                html.Append("<table><tr><th>A</th><th>B</th><th>C</th></tr>");
                for (var row = 0; row < 10; row++)
                {
                    html.Append("<tr><td>").Append(Sentence(2)).Append("</td><td>").Append(Sentence(4)).Append("</td><td>").Append(random.Next(1000)).Append("</td></tr>");
                }

                html.Append("</table>");
            }

            if (s % 4 == 1)
            {
                html.Append("<div class=cards>");
                for (var c = 0; c < 6; c++)
                {
                    html.Append("<div class=card><b>").Append(Sentence(2)).Append("</b><br>").Append(Sentence(8)).Append("</div>");
                }

                html.Append("</div>");
            }

            html.Append("<ul>");
            for (var li = 0; li < 4; li++)
            {
                html.Append("<li>").Append(Sentence(6)).Append("</li>");
            }

            html.Append("</ul></section>");
        }

        html.Append("</article></main></body></html>");
        return html.ToString();
    }
}
