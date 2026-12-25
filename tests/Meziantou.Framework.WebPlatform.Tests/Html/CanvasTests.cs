using System.Buffers.Binary;
using System.IO.Compression;
using Meziantou.Framework.JavaScriptEngine;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.JavaScript;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Meziantou.Framework.WebPlatform.WebGpu;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

/// <summary>
/// The canvas APIs without rendering backend (#379): the 2D context needs a backend (<c>getContext("2d")</c> returns null), the
/// paths, the colors and the PNG serialization are managed. The drawing is tested by the tests of the Imaging backend.
/// </summary>
public sealed class CanvasTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly ScriptEngine _engine = TestScriptEngines.Create();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    private string Run(string script)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => "<canvas id=c width=3 height=2></canvas><script>" + script + "</script>");
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        return document.Title;
    }

    [Fact]
    public void GetContext2D_WithoutBackend_IsNull()
    {
        var result = Run("""
            const canvas = document.getElementById('c');
            const offscreen = new OffscreenCanvas(2, 1);
            const path = new Path2D('M 0 0 L 10 0 L 10 10 Z');
            path.addPath(new Path2D(path), { e: 5 });
            document.title = [canvas.getContext('2d'), offscreen.getContext('2d'), typeof CanvasRenderingContext2D, canvas.toDataURL().slice(0, 22), canvas.toDataURL('image/jpeg').slice(0, 22)].join();
            """);

        Assert.Equal(",,function,data:image/png;base64,,data:image/png;base64,", result);
    }

    [Fact]
    public void ToDataUrl_OfACanvasLargerThanTheBackendsHasNoPixels()
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var result = Run("""
            const canvas = document.getElementById('c');
            canvas.width = 20000;
            canvas.height = 20000;
            document.title = canvas.toDataURL();
            """);

        Assert.Equal("data:,", result);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 256 * 1024 * 1024);
    }

    [Fact]
    public void CanvasLargerThanTheLimit_HasNoPixels()
    {
        // A bitmap larger than the limit of the surfaces is not allocated: the canvas is serialized as a canvas without pixels
        var result = Run("""
            const canvas = document.getElementById('c');
            canvas.width = 30000;
            canvas.height = 30000;
            const offscreen = new OffscreenCanvas(30000, 30000);
            const renderer = new OffscreenCanvas(30000, 30000);
            renderer.getContext('bitmaprenderer');
            const results = [canvas.toDataURL()];
            try {
                renderer.transferToImageBitmap();
            } catch (e) {
                results.push(e.name);
            }

            canvas.toBlob(blob => {
                results.push(blob);
                offscreen.convertToBlob().catch(e => {
                    results.push(e.name);
                    document.title = results.join();
                });
            });
            """);

        Assert.Equal("data:,,UnknownError,,EncodingError", result);
        Assert.Equal(0, BitmapPixels.CreateTransparent(30000, 30000).Width);
    }

    [Fact(DisableParallelization = true)]
    public void TextLayout_SelectionOfManyClustersWithoutAdvance_IsComputedInLinearTime()
    {
        // 100,000 bidi controls and one letter: the cluster after each control is found in constant time
        const int Count = 100_000;
        var clusters = new List<CanvasTextCluster>(Count + 1);
        for (var i = 0; i < Count; i++)
        {
            clusters.Add(new CanvasTextCluster(i, i + 1, Left: 0, Width: 0, IsRightToLeft: false, Run: 0));
        }

        clusters.Add(new CanvasTextCluster(Count, Count + 1, Left: 0, Width: 10, IsRightToLeft: false, Run: 0));
        var layout = new CanvasTextLayout(new string('\u200E', Count) + "a", [], clusters, 10, IsRightToLeft: false, CanvasTextAlign.Start, CanvasTextBaseline.Alphabetic, 8, 2, 8, 2, 8, -2);

        var rects = CpuTimeBudget.Run("Computing the selection of many clusters", TimeSpan.FromSeconds(5), () => layout.GetSelectionRects(0, Count + 1));
        Assert.Equal((0d, 10d), (rects.Single().X, rects.Single().Width));
        Assert.Equal(Count, layout.GetFragmentOwner(clusters[Count - 1]));
        Assert.Equal(-1, layout.GetFragmentOwner(clusters[0]));
        Assert.Equal(-1, layout.GetFragmentOwner(clusters[Count]));
    }

    [Fact]
    public void Path2D_AddPathToItself_IsLimited()
    {
        // Each call doubles the path: the commands that would pass the limit of the implementation are not added
        var path = new Path2D("M 0 0 L 10 0 L 10 10 Z");
        for (var i = 0; i < 40; i++)
        {
            path.AddPath(path);
        }

        Assert.InRange(path.Path.Verbs.Count, CanvasPath.MaxVerbCount / 2, CanvasPath.MaxVerbCount);
    }

    [Fact]
    public void ContentDrawable_LaysOutTheChildren()
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => """
            <body style="margin: 0">
            <canvas id=c content=drawable style="position: absolute; left: 10px; top: 20px; width: 200px; height: 100px">
              <span drawable id=child style="width: 50px; height: 40px; position: absolute"></span>
            </canvas>
            <script>
            const child = document.getElementById('child');
            const before = [child.clientWidth, getComputedStyle(child).display, getComputedStyle(child).position, getComputedStyle(child).isolation, child.getBoundingClientRect().left];
            c.updateElementGeometry(child, { canvasTransform: new DOMMatrix().translate(30, 40).scale(2) });
            const rect = child.getBoundingClientRect();
            c.content = 'fallback';
            document.title = [...before, rect.left, rect.top, rect.width, rect.height, child.clientWidth, c.content].join();
            </script>
            """);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        Assert.Equal("50,block,static,isolate,10,40,60,100,80,0,fallback", document.Title);
    }

    [Fact(DisableParallelization = true)]
    public void ContentDrawable_ManyDrawableElements_AreCollectedInLinearTime()
    {
        // The drawable elements are collected without searching the ones found before, and the snapshot of each one finds its
        // stacking context in the painting order without scanning it
        const int Count = 40_000;
        var html = new System.Text.StringBuilder("<canvas id=c content=drawable style='width: 200px; height: 100px'>");
        html.Insert(html.Length, "<div drawable style='width: 1px; height: 1px'></div>", Count);
        html.Append("</canvas>");
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine });
        var document = context.Navigate("https://example.com/", _ => html.ToString());
        _contexts.EventLoop.RunUntilIdle();
        document.GetLayoutEngine().EnsureLayout();
        var canvasBox = document.GetLayoutEngine().BoxTree!.GetPrincipalBox(document.GetElementById("c")!)!;

        var (boxCount, boxesWithoutStackingContext) = CpuTimeBudget.Run("Collecting many drawable elements", TimeSpan.FromSeconds(5), () =>
        {
            var boxes = Meziantou.Framework.WebPlatform.Css.Layout.CanvasDrawables.GetDrawableBoxes(canvasBox);
            var order = Meziantou.Framework.WebPlatform.Css.Layout.CanvasDrawables.GetPaintOrder(canvasBox)!;
            return (boxes.Count, boxes.Count(box => Meziantou.Framework.WebPlatform.Css.Layout.Painter.FindBeginOfStackingContext(order, (Meziantou.Framework.WebPlatform.Css.Layout.BoxFragment)box.FirstFragment!) < 0));
        });
        Assert.Equal((Count, 0), (boxCount, boxesWithoutStackingContext));
    }

    [Fact(DisableParallelization = true)]
    public void ContentDrawable_TheRectanglesOfAnElementBrokenInManyColumnsAreMappedInLinearTime()
    {
        // The rectangle of each fragment is relative to the union of all of them
        const int Count = 10_000;
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine });
        var document = context.Navigate("https://example.com/", _ => $"""
            <!DOCTYPE html>
            <canvas id=c content=drawable style="position: absolute; left: 10px; top: 20px; width: 200px; height: 100px">
              <div style="width: 20px; height: 1px; columns: 1; column-gap: 0; column-fill: auto; margin-left: 5px"><div drawable id=child style="height: {Count}px"></div></div>
            </canvas>
            """);
        _contexts.EventLoop.RunUntilIdle();
        var child = document.GetElementById("child")!;
        document.GetLayoutEngine().EnsureLayout();

        var rects = CpuTimeBudget.Run("Mapping the fragments of a drawable element", TimeSpan.FromSeconds(1), () => child.GetClientRects());
        Assert.Equal(Count, (int)rects.Length);
        Assert.Equal((10d, 20d, 20d, 1d), (rects[0].X, rects[0].Y, rects[0].Width, rects[0].Height));
        Assert.Equal((10d + ((Count - 1) * 20), 20d, 20d, 1d), (rects[Count - 1].X, rects[Count - 1].Y, rects[Count - 1].Width, rects[Count - 1].Height));
    }

    [Fact]
    public void ContentDrawable_FixedPositionedDrawableElementIsPlacedByItsCanvasTransform()
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        // The element is laid out in the viewport, out of the contents of the canvas: its geometry is still where it is drawn
        var document = context.Navigate("https://example.com/", _ => """
            <body style="margin: 0">
            <canvas id=c content=drawable style="position: absolute; left: 10px; top: 20px; width: 200px; height: 100px">
              <div><div drawable id=child style="position: fixed; top: 0; width: 50px; height: 40px"></div></div>
            </canvas>
            <script>
            c.updateElementGeometry(child, { canvasTransform: new DOMMatrix().translate(30, 40) });
            const rect = child.getBoundingClientRect();
            document.title = [rect.left, rect.top, rect.width, rect.height].join();
            </script>
            """);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        Assert.Equal("40,60,50,40", document.Title);
    }

    [Fact]
    public void ContentDrawable_HitTestClipsThePositionedDescendantsOutsideOfTheContainingBlockChain()
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        // The containing block of the target is the drawable element: the clip-path of its parent is tested with the point mapped by
        // the canvas transform
        var document = context.Navigate("https://example.com/", _ => """
            <body style="margin: 0">
            <canvas id=c content=drawable style="position: absolute; left: 0; top: 0; width: 300px; height: 100px">
              <div drawable id=child style="position: relative; width: 100px; height: 40px"><div style="width: 50px; height: 40px; clip-path: inset(0)"><div id=target style="position: absolute; left: 0; top: 0; width: 100px; height: 40px"></div></div></div>
            </canvas>
            <script>
            c.updateElementGeometry(child, { canvasTransform: new DOMMatrix().translate(100, 0) });
            document.title = [90, 110, 140, 160, 210].map(x => document.elementFromPoint(x, 20).id).join();
            </script>
            """);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        Assert.Equal("c,target,target,child,c", document.Title);
    }

    [Fact]
    public void ContentDrawable_DrawableElementEstablishesAnIndependentFormattingContext()
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => """
            <canvas id=c content=drawable style="width: 200px; height: 100px">
              <div drawable id=child style="height: 50px"><div id=inner style="margin-top: 10px; height: 20px"></div></div>
            </canvas>
            <script>
            document.title = inner.getBoundingClientRect().top - child.getBoundingClientRect().top;
            </script>
            """);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        Assert.Equal("10", document.Title);
    }

    [Fact]
    public void ContentDrawable_ChildrenOfDisplayContentsChildAreStaticallyPositioned()
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => """
            <canvas id=c content=drawable><div id=contents style="display: contents"><span id=child drawable style="position: absolute"></span></div></canvas>
            <script>
            const positions = [getComputedStyle(child).position];
            contents.style.display = 'flex';
            positions.push(getComputedStyle(child).position);
            document.title = positions.join();
            </script>
            """);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        Assert.Equal("static,absolute", document.Title);
    }

    [Fact]
    public void ContentDrawable_HitTestingOfAScaledDownElementExcludesItsBottomAndRightEdges()
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => """
            <body style="margin: 0">
            <canvas id=c content=drawable style="width: 200px; height: 200px"><div drawable id=child style="width: 100px; height: 100px"></div></canvas>
            <script>
            c.updateElementGeometry(child, { canvasTransform: new DOMMatrix().translate(15, 35).scale(0.01) });
            document.title = [[15, 35], [14, 35], [16, 35], [15, 34], [15, 36]].map(([x, y]) => document.elementFromPoint(x, y) === child).join();
            </script>
            """);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        Assert.Equal("true,false,false,false,false", document.Title);
    }

    [Fact]
    public void ContentDrawable_FiresPaintEvents()
    {
        var clock = new FakeTimeProvider();
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            TimeProvider = clock,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => """
            <style>#child { width: 10px; height: 10px; background: blue } #child.changed { background: green }</style>
            <canvas id=c content=drawable><div drawable id=child></div></canvas>
            <script>
            const events = [];
            c.onpaint = e => events.push(e.changedElements.map(element => element.id).join('+') || '-');
            const frame = () => new Promise(resolve => requestAnimationFrame(() => setTimeout(resolve, 0)));
            (async () => {
              await frame();
              events.push('|');
              await frame();
              child.classList.add('changed');
              await frame();
              child.style.backgroundImage = 'linear-gradient(red, blue)';
              await frame();
              child.style.backgroundImage = 'linear-gradient(green, blue)';
              await frame();
              c.requestPaint();
              await frame();
              child.remove();
              await frame();
              await frame();
              document.title = events.join(',');
            })();
            </script>
            """);
        for (var i = 0; i < 20; i++)
        {
            _contexts.EventLoop.RunUntilIdle();
            clock.Advance(TimeSpan.FromMilliseconds(20));
        }

        Assert.Empty(_errors);
        Assert.Equal("child,|,child,child,child,-,-", document.Title);
    }

    [Fact]
    public void PngEncoder_EncodesThePixelsRowByRow()
    {
        byte[] pixels = [255, 0, 0, 255, 0, 255, 0, 128, 0, 0, 255, 0, 10, 20, 30, 40];
        var png = PngEncoder.Encode(2, 2, pixels);
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], png[..4]);

        // IHDR: 2x2, 8 bits, truecolor with alpha
        Assert.Equal("IHDR", System.Text.Encoding.ASCII.GetString(png, 12, 4));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(20)));
        Assert.Equal(6, png[25]);

        // The rows are unfiltered back to the pixels
        var idatLength = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(33));
        Assert.Equal("IDAT", System.Text.Encoding.ASCII.GetString(png, 37, 4));
        using var zlib = new ZLibStream(new MemoryStream(png, 41, idatLength), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        zlib.CopyTo(raw);
        var data = raw.ToArray();
        Assert.Equal(2 * ((2 * 4) + 1), data.Length);
        var decoded = new byte[16];
        for (var y = 0; y < 2; y++)
        {
            var filter = data[y * 9];
            for (var i = 0; i < 8; i++)
            {
                var left = i >= 4 ? decoded[(y * 8) + i - 4] : 0;
                var up = y > 0 ? decoded[((y - 1) * 8) + i] : 0;
                var upperLeft = y > 0 && i >= 4 ? decoded[((y - 1) * 8) + i - 4] : 0;
                var predictor = filter switch
                {
                    1 => left,
                    4 => Paeth(left, up, upperLeft),
                    _ => 0,
                };

                decoded[(y * 8) + i] = (byte)(data[(y * 9) + 1 + i] + predictor);
            }
        }

        Assert.Equal(pixels, decoded);

        static int Paeth(int a, int b, int c)
        {
            var p = a + b - c;
            var (pa, pb, pc) = (Math.Abs(p - a), Math.Abs(p - b), Math.Abs(p - c));
            return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
        }
    }

    [Theory]
    [InlineData(0, 2 * Math.PI, false, 2 * Math.PI)]
    [InlineData(2 * Math.PI, 0, false, 2 * Math.PI)]
    [InlineData(0, 2 * Math.PI, true, -2 * Math.PI)]
    [InlineData(0, Math.PI / 2, false, Math.PI / 2)]
    [InlineData(0, Math.PI / 2, true, -3 * Math.PI / 2)]
    [InlineData(0, 0, false, 0)]
    public void Arc_SweepsLikeTheBrowsers(double startAngle, double endAngle, bool counterclockwise, double expectedSweep)
    {
        // A unit circle: the arc ends at the angle start + sweep, after one cubic Bézier curve per eighth of a turn
        var path = new CanvasPath();
        path.Arc(0, 0, 1, startAngle, endAngle, counterclockwise, DisplayMatrix.Identity);
        var curves = path.Verbs.Count(verb => verb == PathVerb.CubicTo);
        Assert.Equal((int)Math.Ceiling(Math.Round(Math.Abs(expectedSweep) / (Math.PI / 4), 6, MidpointRounding.AwayFromZero)), curves);
        var end = path.LastPoint;
        Assert.Equal(Math.Cos(startAngle + expectedSweep), end.X, 6);
        Assert.Equal(Math.Sin(startAngle + expectedSweep), end.Y, 6);
    }

    [Fact]
    public void RoundRect_ValidatesTheRadii()
    {
        Assert.Equal([(1d, 1d), (2d, 2d), (3d, 3d), (2d, 2d)], CanvasPath.NormalizeRoundRectRadii(new object?[] { 1d, 2d, 3d })!);
        Assert.Equal([(1d, 1d), (2d, 2d), (1d, 1d), (2d, 2d)], CanvasPath.NormalizeRoundRectRadii(new object?[] { 1d, 2d })!);
        Assert.Equal([(4d, 5d), (4d, 5d), (4d, 5d), (4d, 5d)], CanvasPath.NormalizeRoundRectRadii(new DomPointInit { X = 4, Y = 5 })!);
        Assert.Null(CanvasPath.NormalizeRoundRectRadii(new object?[] { 1d, double.NaN }));
        Assert.Throws<RangeErrorException>(() => CanvasPath.NormalizeRoundRectRadii(new object?[] { 1d, -1d }));
        Assert.Throws<RangeErrorException>(() => CanvasPath.NormalizeRoundRectRadii(Array.Empty<object?>()));
    }

    [Theory]
    [InlineData("red", "#ff0000")]
    [InlineData("rgba(255, 0, 255, 0)", "rgba(255, 0, 255, 0)")]
    [InlineData("rgb(none none none)", "#000000")]
    [InlineData("color(srgb 1 0 1)", "color(srgb 1 0 1)")]
    [InlineData("transparent", "rgba(0, 0, 0, 0)")]
    [InlineData("hsl(120 100% 50% / 0.5)", "rgba(0, 255, 0, 0.5)")]
    public void Colors_AreSerializedAsInTheBrowsers(string value, string expected)
    {
        Assert.Equal(expected, CanvasColors.Parse(value, element: null)?.Serialization);
    }

    [Fact]
    public void WebGL_DrawsATriangle()
    {
        var result = Run("""
            const canvas = document.createElement('canvas');
            canvas.width = 4;
            canvas.height = 4;
            const gl = canvas.getContext('webgl');
            const vs = gl.createShader(gl.VERTEX_SHADER);
            gl.shaderSource(vs, 'attribute vec2 p; void main() { gl_Position = vec4(p, 0.0, 1.0); }');
            gl.compileShader(vs);
            const fs = gl.createShader(gl.FRAGMENT_SHADER);
            gl.shaderSource(fs, 'precision mediump float; uniform vec4 color; void main() { gl_FragColor = color; }');
            gl.compileShader(fs);
            const program = gl.createProgram();
            gl.attachShader(program, vs);
            gl.attachShader(program, fs);
            gl.bindAttribLocation(program, 0, 'p');
            gl.linkProgram(program);
            gl.useProgram(program);
            gl.uniform4f(gl.getUniformLocation(program, 'color'), 1, 0, 0, 1);
            gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
            // The lower-left half of the canvas
            gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1]), gl.STATIC_DRAW);
            gl.enableVertexAttribArray(0);
            gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
            gl.clearColor(0, 0, 1, 1);
            gl.clear(gl.COLOR_BUFFER_BIT);
            gl.drawArrays(gl.TRIANGLES, 0, 3);
            const pixels = new Uint8Array(16);
            gl.readPixels(0, 0, 2, 1, gl.RGBA, gl.UNSIGNED_BYTE, pixels);
            gl.readPixels(3, 3, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, pixels.subarray(8));
            document.title = [gl.getProgramParameter(program, gl.LINK_STATUS), gl.getError(), Array.from(pixels.subarray(0, 12)).join(' ')].join();
            """);

        Assert.Equal("true,0,255 0 0 255 255 0 0 255 0 0 255 255", result);
    }

    [Fact]
    public void WebGL_ReportsErrors()
    {
        var result = Run("""
            const gl = document.getElementById('c').getContext('webgl');
            const results = [gl === document.getElementById('c').getContext('webgl'), document.getElementById('c').getContext('2d')];
            gl.bindBuffer(0x1234, null);
            results.push(gl.getError() === gl.INVALID_ENUM, gl.getError() === gl.NO_ERROR);
            const fs = gl.createShader(gl.FRAGMENT_SHADER);
            gl.shaderSource(fs, 'void main() { gl_FragColor = undefinedVariable; }');
            gl.compileShader(fs);
            results.push(gl.getShaderParameter(fs, gl.COMPILE_STATUS), gl.getShaderInfoLog(fs).length > 0);
            const program = gl.createProgram();
            gl.linkProgram(program);
            results.push(gl.getProgramParameter(program, gl.LINK_STATUS));
            gl.useProgram(program);
            results.push(gl.getError() === gl.INVALID_OPERATION);
            gl.deleteProgram(program);
            results.push(gl.isProgram(program));
            document.title = results.join();
            """);

        Assert.Equal("true,,true,true,false,true,false,true,false", result);
    }

    [Fact]
    public void WebGL_LoseContext()
    {
        var result = Run("""
            const canvas = document.getElementById('c');
            const gl = canvas.getContext('webgl', { antialias: false, xrCompatible: true });
            const results = [gl.getContextAttributes().antialias, gl.getContextAttributes().xrCompatible];
            const done = () => document.title = results.join();
            canvas.addEventListener('webglcontextlost', e => { results.push('lost'); e.preventDefault(); done(); });
            const extension = gl.getExtension('WEBGL_lose_context');
            extension.loseContext();
            results.push(gl.isContextLost(), gl.getError() === gl.CONTEXT_LOST_WEBGL, gl.getError() === gl.NO_ERROR, gl.getContextAttributes());
            gl.makeXRCompatible().catch(e => { results.push(e.name); done(); });
            """);

        Assert.Equal("false,true,true,true,true,,InvalidStateError,lost", result);
    }

    [Fact(Timeout = 60_000)]
    public async Task WebGL_LosesTheContextWhenADrawCallRunsTooLong()
    {
        await Task.Yield();

        // The script has no time limit: it is wall-clock time, which the draw call exceeds on a loaded CI runner
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = null });
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        // Each vertex runs the loop until the budget of its invocation is spent: the instances share the budget of the draw call
        var document = context.Navigate("https://example.com/", _ => """
            <canvas id=c width=4 height=4></canvas>
            <script>
              const canvas = document.getElementById('c');
              const gl = canvas.getContext('webgl2');
              const vs = gl.createShader(gl.VERTEX_SHADER);
              gl.shaderSource(vs, '#version 300 es\nvoid main() { gl_Position = vec4(0.0); while (true) { } }');
              gl.compileShader(vs);
              const fs = gl.createShader(gl.FRAGMENT_SHADER);
              gl.shaderSource(fs, '#version 300 es\nprecision mediump float; out vec4 o; void main() { o = vec4(1.0); }');
              gl.compileShader(fs);
              const program = gl.createProgram();
              gl.attachShader(program, vs);
              gl.attachShader(program, fs);
              gl.linkProgram(program);
              gl.useProgram(program);
              const results = [];
              canvas.addEventListener('webglcontextlost', () => { results.push('lost'); document.title = results.join(); });
              setTimeout(() => {
                gl.drawArraysInstanced(gl.POINTS, 0, 1, 1000000);
                results.push(gl.isContextLost(), gl.getError() === gl.CONTEXT_LOST_WEBGL);
              });
            </script>
            """);
        var gl = (WebGL2RenderingContext)((HtmlCanvasElement)document.GetElementById("c")!).GetContext("webgl2")!;
        gl.DrawBudget = 10_000_000;
        await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);

        Assert.Empty(_errors);
        Assert.Equal("true,true,lost", document.Title);
    }

    [Theory(DisableParallelization = true)]
    [InlineData("gl.drawArrays(gl.POINTS, 0, 0x7FFFFFFF)")]
    [InlineData("gl.enable(gl.RASTERIZER_DISCARD); gl.drawArraysInstanced(gl.POINTS, 0, 1, 0x7FFFFFFF)")]
    public void WebGL_DrawWithMoreVerticesThanTheBudget_LosesTheContext(string draw)
    {
        // A program without attributes: no buffer limits the count of vertices or of instances, the budget of the draw does
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });
        var document = context.Navigate("https://example.com/", _ => """
            <canvas id=c width=4 height=4></canvas>
            <script>
              const canvas = document.getElementById('c');
              const gl = canvas.getContext('webgl2');
              const vs = gl.createShader(gl.VERTEX_SHADER);
              gl.shaderSource(vs, '#version 300 es\nvoid main() { gl_Position = vec4(0.0); gl_PointSize = 1.0; }');
              gl.compileShader(vs);
              const fs = gl.createShader(gl.FRAGMENT_SHADER);
              gl.shaderSource(fs, '#version 300 es\nprecision mediump float; out vec4 o; void main() { o = vec4(1.0); }');
              gl.compileShader(fs);
              const program = gl.createProgram();
              gl.attachShader(program, vs);
              gl.attachShader(program, fs);
              gl.linkProgram(program);
              gl.useProgram(program);
              const results = [];
              canvas.addEventListener('webglcontextlost', () => { results.push('lost'); document.title = results.join(); });
              setTimeout(() => {
                DRAW;
                results.push(gl.isContextLost());
              });
            </script>
            """.Replace("DRAW", draw, StringComparison.Ordinal));
        var gl = (WebGL2RenderingContext)((HtmlCanvasElement)document.GetElementById("c")!).GetContext("webgl2")!;
        gl.DrawBudget = 1_000_000;
        var title = CpuTimeBudget.Run("Drawing more vertices than the budget", TimeSpan.FromSeconds(10), () =>
        {
            _contexts.EventLoop.RunUntilIdle();
            return document.Title;
        });

        Assert.Empty(_errors);
        Assert.Equal("true,lost", title);
    }

    [Fact]
    public void WebGL2_RendersToATextureAndCapturesTheVertices()
    {
        var result = Run("""
            const canvas = new OffscreenCanvas(2, 2);
            const gl = canvas.getContext('webgl2');
            const texture = gl.createTexture();
            gl.bindTexture(gl.TEXTURE_2D, texture);
            gl.texStorage2D(gl.TEXTURE_2D, 1, gl.RGBA8, 2, 2);
            const framebuffer = gl.createFramebuffer();
            gl.bindFramebuffer(gl.FRAMEBUFFER, framebuffer);
            gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, texture, 0);
            const results = [gl.checkFramebufferStatus(gl.FRAMEBUFFER) === gl.FRAMEBUFFER_COMPLETE];
            gl.clearBufferfv(gl.COLOR, 0, [0, 1, 0, 1]);
            const pixel = new Uint8Array(4);
            gl.readPixels(1, 1, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, pixel);
            results.push(Array.from(pixel).join(' '));

            const vs = gl.createShader(gl.VERTEX_SHADER);
            gl.shaderSource(vs, `#version 300 es
                in float x;
                out float doubled;
                void main() { doubled = x * 2.0; gl_Position = vec4(0.0); }`);
            gl.compileShader(vs);
            const fs = gl.createShader(gl.FRAGMENT_SHADER);
            gl.shaderSource(fs, `#version 300 es
                precision mediump float;
                out vec4 color;
                void main() { color = vec4(1.0); }`);
            gl.compileShader(fs);
            const program = gl.createProgram();
            gl.attachShader(program, vs);
            gl.attachShader(program, fs);
            gl.transformFeedbackVaryings(program, ['doubled'], gl.SEPARATE_ATTRIBS);
            gl.linkProgram(program);
            gl.useProgram(program);
            gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
            gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([1, 2, 3]), gl.STATIC_DRAW);
            gl.enableVertexAttribArray(0);
            gl.vertexAttribPointer(0, 1, gl.FLOAT, false, 0, 0);
            const output = gl.createBuffer();
            gl.bindBuffer(gl.TRANSFORM_FEEDBACK_BUFFER, output);
            gl.bufferData(gl.TRANSFORM_FEEDBACK_BUFFER, 12, gl.STATIC_READ);
            gl.bindBufferBase(gl.TRANSFORM_FEEDBACK_BUFFER, 0, output);
            gl.enable(gl.RASTERIZER_DISCARD);
            gl.beginTransformFeedback(gl.POINTS);
            gl.drawArrays(gl.POINTS, 0, 3);
            gl.endTransformFeedback();
            const captured = new Float32Array(3);
            gl.getBufferSubData(gl.TRANSFORM_FEEDBACK_BUFFER, 0, captured);
            results.push(Array.from(captured).join(' '), gl.getError());
            document.title = results.join();
            """);

        Assert.Equal("true,0 255 0 255,2 4 6,0", result);
    }

    [Fact(DisableParallelization = true)]
    public void WebGL2_TexSubImage3DFromSource_ValidatesTheDepthFirst()
    {
        // The layers are validated before the source is decoded, once for all of them
        var result = CpuTimeBudget.Run("Validating the depth of texSubImage3D", TimeSpan.FromSeconds(5), () => Run("""
            const gl = new OffscreenCanvas(1, 1).getContext('webgl2');
            const results = [];
            const source = new ImageData(new Uint8ClampedArray([255, 0, 0, 255]), 1, 1);
            gl.bindTexture(gl.TEXTURE_2D_ARRAY, gl.createTexture());
            gl.texStorage3D(gl.TEXTURE_2D_ARRAY, 1, gl.RGBA8, 1, 1, 2);
            gl.texSubImage3D(gl.TEXTURE_2D_ARRAY, 0, 0, 0, 0, 1, 1, 2, gl.RGBA, gl.UNSIGNED_BYTE, source);
            results.push(gl.getError());
            gl.texSubImage3D(gl.TEXTURE_2D_ARRAY, 0, 0, 0, 0, 1, 1, 20000000, gl.RGBA, gl.UNSIGNED_BYTE, source);
            results.push(gl.getError());
            gl.texSubImage3D(gl.TEXTURE_2D_ARRAY, 0, 0, 0, 0, 1, 1, -1, gl.RGBA, gl.UNSIGNED_BYTE, source);
            results.push(gl.getError());
            document.title = results.join();
            """));

        Assert.Equal("0,1281,1281", result);
    }

    [Fact]
    public void WebGL2_LimitsTheStorageOfTheTextures()
    {
        // The texels are stored in 16 bytes, when they are first written
        var result = Run("""
            const gl = new OffscreenCanvas(1, 1).getContext('webgl2');
            const results = [];
            const specify = texture => {
                gl.bindTexture(gl.TEXTURE_2D_ARRAY, texture);
                gl.texImage3D(gl.TEXTURE_2D_ARRAY, 0, gl.RGBA8, 4096, 4096, 4, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
                results.push(gl.getError());
            };

            // An image of 64 GiB is not specified, so an upload of one texel does not store it
            gl.bindTexture(gl.TEXTURE_2D_ARRAY, gl.createTexture());
            gl.texImage3D(gl.TEXTURE_2D_ARRAY, 0, gl.RGBA8, 4096, 4096, 256, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
            results.push(gl.getError() === gl.OUT_OF_MEMORY);
            gl.texSubImage3D(gl.TEXTURE_2D_ARRAY, 0, 0, 0, 0, 1, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array(4));
            results.push(gl.getError() === gl.INVALID_OPERATION);

            // Four images of 1 GiB fill the storage of the context
            const textures = [gl.createTexture(), gl.createTexture(), gl.createTexture(), gl.createTexture(), gl.createTexture()];
            textures.forEach(specify);

            // A replaced image and a deleted texture free their storage
            specify(textures[0]);
            gl.deleteTexture(textures[1]);
            specify(textures[4]);
            gl.bindTexture(gl.TEXTURE_2D_ARRAY, textures[2]);
            gl.texStorage3D(gl.TEXTURE_2D_ARRAY, 1, gl.RGBA8, 4096, 4096, 4);
            results.push(gl.getError());
            gl.bindTexture(gl.TEXTURE_2D_ARRAY, gl.createTexture());
            gl.texStorage3D(gl.TEXTURE_2D_ARRAY, 1, gl.RGBA8, 4096, 4096, 1);
            results.push(gl.getError() === gl.OUT_OF_MEMORY);
            document.title = results.join();
            """);

        Assert.Equal("true,true,0,0,0,0,1285,0,0,0,true", result);
    }

    [Fact]
    public void WebGL2_LimitsTheStorageOfTheRenderbuffers()
    {
        // The renderbuffers and the textures share the storage of the context: an image of 4096 x 4096 texels is 256 MiB
        var result = Run("""
            const gl = new OffscreenCanvas(1, 1).getContext('webgl2');
            const results = [];
            const renderbuffers = [];
            const specify = renderbuffer => {
                gl.bindRenderbuffer(gl.RENDERBUFFER, renderbuffer);
                gl.renderbufferStorage(gl.RENDERBUFFER, gl.RGBA8, 4096, 4096);
                results.push(gl.getError());
            };

            for (let i = 0; i < 17; i++) {
                renderbuffers.push(gl.createRenderbuffer());
                specify(renderbuffers[i]);
            }

            results.push(gl.getRenderbufferParameter(gl.RENDERBUFFER, gl.RENDERBUFFER_WIDTH));
            gl.bindTexture(gl.TEXTURE_2D, gl.createTexture());
            gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, 4096, 4096, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
            results.push(gl.getError());

            // A replaced image and a deleted renderbuffer free their storage
            specify(renderbuffers[0]);
            gl.deleteRenderbuffer(renderbuffers[1]);
            specify(renderbuffers[16]);
            document.title = results.join();
            """);

        Assert.Equal(string.Concat(Enumerable.Repeat("0,", 16)) + "1285,0,1285,0,0", result);
    }

    [Fact(DisableParallelization = true)]
    public void WebGL_TheDeletedObjectsDoNotKeepTheirStorage()
    {
        var before = GC.GetTotalMemory(forceFullCollection: true);
        var result = Run("""
            // The page keeps references to the deleted objects. A framebuffer that is not bound keeps its attachments, and their pixels, until
            // they are detached or until it is deleted
            const gl = document.getElementById('c').getContext('webgl');
            window.objects = [];
            const texels = new Uint8Array(512 * 512 * 4);
            const results = new Set();
            for (let i = 0; i < 16; i++) {
                const texture = gl.createTexture();
                gl.bindTexture(gl.TEXTURE_2D, texture);
                gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 512, 512, 0, gl.RGBA, gl.UNSIGNED_BYTE, texels);
                const renderbuffer = gl.createRenderbuffer();
                gl.bindRenderbuffer(gl.RENDERBUFFER, renderbuffer);
                gl.renderbufferStorage(gl.RENDERBUFFER, gl.RGBA4, 512, 512);
                const framebuffer = gl.createFramebuffer();
                gl.bindFramebuffer(gl.FRAMEBUFFER, framebuffer);
                gl.framebufferRenderbuffer(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.RENDERBUFFER, renderbuffer);
                gl.clear(gl.COLOR_BUFFER_BIT);
                results.add(gl.checkFramebufferStatus(gl.FRAMEBUFFER) === gl.FRAMEBUFFER_COMPLETE);
                gl.bindFramebuffer(gl.FRAMEBUFFER, null);
                gl.deleteTexture(texture);
                gl.deleteRenderbuffer(renderbuffer);
                gl.bindFramebuffer(gl.FRAMEBUFFER, framebuffer);
                results.add(gl.checkFramebufferStatus(gl.FRAMEBUFFER) === gl.FRAMEBUFFER_COMPLETE);
                if (i % 2 === 0) {
                    gl.framebufferRenderbuffer(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.RENDERBUFFER, null);
                    results.add(gl.checkFramebufferStatus(gl.FRAMEBUFFER) === gl.FRAMEBUFFER_INCOMPLETE_MISSING_ATTACHMENT);
                } else {
                    gl.deleteFramebuffer(framebuffer);
                }

                results.add(gl.getError());
                objects.push(texture, renderbuffer, framebuffer);
            }

            document.title = Array.from(results).join();
            """);

        // The texels of each object are 4 MB
        Assert.Equal("true,0", result);
        Assert.InRange(GC.GetTotalMemory(forceFullCollection: true) - before, long.MinValue, 50_000_000);
        GC.KeepAlive(_contexts);
    }

    [Theory]
    [InlineData("webgl", true)]
    [InlineData("webgl", false)]
    [InlineData("webgl2", true)]
    [InlineData("webgl2", false)]
    public void WebGL_TheFramebuffersKeepTheDeletedObjectsTheyReference(string contextType, bool isTexture)
    {
        // https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, D.1.2: only the bound framebuffers detach a deleted object
        var result = Run($$"""
            const gl = new OffscreenCanvas(1, 1).getContext('{{contextType}}');
            const results = [];
            const read = () => {
                const pixel = new Uint8Array(4);
                gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, pixel);
                return Array.from(pixel).join(' ');
            };
            const framebuffers = [gl.createFramebuffer(), gl.createFramebuffer()];
            const value = {{(isTexture ? "gl.createTexture()" : "gl.createRenderbuffer()")}};
            if ({{(isTexture ? "true" : "false")}}) {
                gl.bindTexture(gl.TEXTURE_2D, value);
                gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
            } else {
                gl.bindRenderbuffer(gl.RENDERBUFFER, value);
                gl.renderbufferStorage(gl.RENDERBUFFER, gl.RGBA4, 1, 1);
            }

            for (const framebuffer of framebuffers) {
                gl.bindFramebuffer(gl.FRAMEBUFFER, framebuffer);
                if ({{(isTexture ? "true" : "false")}})
                    gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, value, 0);
                else
                    gl.framebufferRenderbuffer(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.RENDERBUFFER, value);
            }

            gl.clearColor(1, 0, 0, 1);
            gl.clear(gl.COLOR_BUFFER_BIT);

            // The second framebuffer is bound: it loses its attachment, the first one keeps it
            {{(isTexture ? "gl.deleteTexture(value)" : "gl.deleteRenderbuffer(value)")}};
            results.push(gl.checkFramebufferStatus(gl.FRAMEBUFFER) === gl.FRAMEBUFFER_INCOMPLETE_MISSING_ATTACHMENT);
            gl.bindFramebuffer(gl.FRAMEBUFFER, framebuffers[0]);
            results.push(gl.checkFramebufferStatus(gl.FRAMEBUFFER) === gl.FRAMEBUFFER_COMPLETE, read());
            gl.clearColor(0, 1, 0, 1);
            gl.clear(gl.COLOR_BUFFER_BIT);
            results.push(read(), gl.getError());
            document.title = results.join();
            """);

        Assert.Equal("true,true,255 0 0 255,0 255 0 255,0", result);
    }

    [Theory]
    [InlineData("", "0 2 2 2 2")]
    [InlineData("gl.bindBuffer(gl.ARRAY_BUFFER, target)", "1282 0 0 0 0")]
    [InlineData("gl.bindBuffer(gl.COPY_WRITE_BUFFER, target)", "1282 0 0 0 0")]
    [InlineData("gl.bindBufferBase(gl.UNIFORM_BUFFER, 3, target)", "1282 0 0 0 0")]
    [InlineData("gl.bindBuffer(gl.ARRAY_BUFFER, target); gl.vertexAttribPointer(1, 1, gl.FLOAT, false, 0, 0); gl.bindBuffer(gl.ARRAY_BUFFER, null)", "0 2 2 2 2")]
    [InlineData("gl.bindBuffer(gl.ARRAY_BUFFER, target); gl.vertexAttribPointer(1, 1, gl.FLOAT, false, 0, 0); gl.enableVertexAttribArray(1); gl.bindBuffer(gl.ARRAY_BUFFER, null)", "1282 0 0 0 0")]
    public void WebGL2_TransformFeedback_DoesNotWriteToABufferBoundToAnotherTarget(string binding, string expected)
    {
        var result = Run($$"""
            const gl = new OffscreenCanvas(1, 1).getContext('webgl2');
            const program = gl.createProgram();
            const compile = (type, source) => {
                const shader = gl.createShader(type);
                gl.shaderSource(shader, source);
                gl.compileShader(shader);
                gl.attachShader(program, shader);
            };
            compile(gl.VERTEX_SHADER, `#version 300 es
                layout(location = 0) in float a; out float v;
                void main() { v = a + 1.0; gl_Position = vec4(0.0, 0.0, 0.0, 1.0); gl_PointSize = 1.0; }`);
            compile(gl.FRAGMENT_SHADER, `#version 300 es
                precision highp float; out vec4 color; void main() { color = vec4(1.0); }`);
            gl.transformFeedbackVaryings(program, ['v'], gl.SEPARATE_ATTRIBS);
            gl.linkProgram(program);
            gl.useProgram(program);
            const source = gl.createBuffer();
            gl.bindBuffer(gl.ARRAY_BUFFER, source);
            gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([1, 1, 1, 1]), gl.STATIC_DRAW);
            gl.vertexAttribPointer(0, 1, gl.FLOAT, false, 0, 0);
            gl.enableVertexAttribArray(0);
            const target = gl.createBuffer();
            gl.bindBuffer(gl.ARRAY_BUFFER, target);
            gl.bufferData(gl.ARRAY_BUFFER, 16, gl.STATIC_DRAW);
            gl.bindBuffer(gl.ARRAY_BUFFER, null);
            gl.bindBufferBase(gl.TRANSFORM_FEEDBACK_BUFFER, 0, target);
            {{binding}};
            gl.beginTransformFeedback(gl.POINTS);
            gl.drawArrays(gl.POINTS, 0, 4);
            const error = gl.getError();
            gl.endTransformFeedback();
            gl.bindBufferBase(gl.TRANSFORM_FEEDBACK_BUFFER, 0, null);
            gl.bindBuffer(gl.COPY_READ_BUFFER, target);
            const data = new Float32Array(4);
            gl.getBufferSubData(gl.COPY_READ_BUFFER, 0, data);
            document.title = [error, ...data].join(' ');
            """);

        Assert.Equal(expected, result);
    }

    // As in Chromium: the body of a loop is in the scope of the variables that the loop declares
    [Theory]
    [InlineData("while (bool b = n < 3) { float b = 2.0; n++; }", false)]
    [InlineData("for (int i = 0; i < 3; i++) { int i = 2; n += i; }", false)]
    [InlineData("for (int i = 0; i < 3; i++) int i = 2;", false)]
    [InlineData("for (int i = 0; i < 3; i++) { { int i = 2; n += i; } }", true)]
    [InlineData("for (int i = 0; i < 3; i++) { float n = 1.0; }", true)]
    [InlineData("for (int i = 0; i < 3; i++) { n++; } int i = 5;", true)]
    public void WebGL2_TheBodyOfALoopIsInTheScopeOfItsVariables(string statement, bool expected)
    {
        var result = Run($$"""
            const gl = new OffscreenCanvas(1, 1).getContext('webgl2');
            const shader = gl.createShader(gl.FRAGMENT_SHADER);
            gl.shaderSource(shader, `#version 300 es
                precision highp float; out vec4 color; void main() { int n = 0; {{statement}} color = vec4(n); }`);
            gl.compileShader(shader);
            document.title = gl.getShaderParameter(shader, gl.COMPILE_STATUS);
            """);

        Assert.Equal(expected ? "true" : "false", result);
    }

    [Fact]
    public void WebGL2_ValidatesThePixelStoreParametersOfTheUploads()
    {
        // The rows of the data, and the images of the data of a 3D upload, do not overlap
        var result = Run("""
            const gl = new OffscreenCanvas(1, 1).getContext('webgl2');
            const results = [];
            const data = new Uint8Array(4096);
            const upload2D = (rowLength, skipPixels, skipRows, pixels) => {
                gl.pixelStorei(gl.UNPACK_ROW_LENGTH, rowLength);
                gl.pixelStorei(gl.UNPACK_SKIP_PIXELS, skipPixels);
                gl.pixelStorei(gl.UNPACK_SKIP_ROWS, skipRows);
                gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, 4, 4, 0, gl.RGBA, gl.UNSIGNED_BYTE, pixels);
                results.push(gl.getError());
            };
            const upload3D = (imageHeight, skipRows) => {
                gl.pixelStorei(gl.UNPACK_IMAGE_HEIGHT, imageHeight);
                gl.pixelStorei(gl.UNPACK_SKIP_ROWS, skipRows);
                gl.texImage3D(gl.TEXTURE_2D_ARRAY, 0, gl.RGBA8, 4, 4, 2, 0, gl.RGBA, gl.UNSIGNED_BYTE, data);
                results.push(gl.getError());
            };

            gl.bindTexture(gl.TEXTURE_2D, gl.createTexture());
            upload2D(3, 0, 0, data);
            upload2D(4, 1, 0, data);
            upload2D(5, 1, 2, data);
            upload2D(1, 0, 0, null);
            gl.pixelStorei(gl.UNPACK_ROW_LENGTH, 0);
            gl.pixelStorei(gl.UNPACK_SKIP_PIXELS, 0);

            gl.bindTexture(gl.TEXTURE_2D_ARRAY, gl.createTexture());
            upload3D(3, 0);
            upload3D(4, 1);
            upload3D(5, 1);

            // A small array does not describe a large region with overlapping rows and images
            gl.texStorage3D(gl.TEXTURE_2D_ARRAY, 1, gl.R8, 1024, 1024, 4);
            gl.pixelStorei(gl.UNPACK_ROW_LENGTH, 1);
            gl.pixelStorei(gl.UNPACK_IMAGE_HEIGHT, 1);
            gl.pixelStorei(gl.UNPACK_SKIP_ROWS, 0);
            gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
            gl.texSubImage3D(gl.TEXTURE_2D_ARRAY, 0, 0, 0, 0, 1024, 1024, 4, gl.RED, gl.UNSIGNED_BYTE, new Uint8Array(4096));
            results.push(gl.getError());
            document.title = results.join();
            """);

        Assert.Equal("1282,1282,0,0,1282,1282,0,1282", result);
    }

    /// <summary>The functions of the scripts of the WebGL tests: they create a program, a texture, a framebuffer, and read a pixel.</summary>
    private const string WebGLHelpers = """
        const createContext = (version, width = 1, height = 1, attributes = {}) => new OffscreenCanvas(width, height).getContext(version, attributes);
        const createProgram = (gl, vertex, fragment, beforeLink) => {
            const program = gl.createProgram();
            for (const [type, source] of [[gl.VERTEX_SHADER, vertex], [gl.FRAGMENT_SHADER, fragment]]) {
                const shader = gl.createShader(type);
                gl.shaderSource(shader, source);
                gl.compileShader(shader);
                if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(shader));
                gl.attachShader(program, shader);
            }
            beforeLink?.(program);
            gl.linkProgram(program);
            if (!gl.getProgramParameter(program, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(program));
            gl.useProgram(program);
            return program;
        };
        // Draws a point that covers the target
        const pointVertex = 'void main() { gl_Position = vec4(0.0, 0.0, 0.0, 1.0); gl_PointSize = 64.0; }';
        const pointVertex2 = '#version 300 es\n' + pointVertex;
        const fragment2 = body => '#version 300 es\nprecision highp float; precision highp int; precision highp sampler3D; precision highp sampler2DShadow; out vec4 o; ' + body;
        const createTexture = (gl, target, filter) => {
            const texture = gl.createTexture();
            gl.bindTexture(target, texture);
            gl.texParameteri(target, gl.TEXTURE_MIN_FILTER, filter ?? gl.NEAREST);
            gl.texParameteri(target, gl.TEXTURE_MAG_FILTER, filter ?? gl.NEAREST);
            gl.texParameteri(target, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
            gl.texParameteri(target, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
            return texture;
        };
        const createTarget = (gl, format, width = 1, height = 1) => {
            const framebuffer = gl.createFramebuffer();
            gl.bindFramebuffer(gl.FRAMEBUFFER, framebuffer);
            const renderbuffer = gl.createRenderbuffer();
            gl.bindRenderbuffer(gl.RENDERBUFFER, renderbuffer);
            gl.renderbufferStorage(gl.RENDERBUFFER, format, width, height);
            gl.framebufferRenderbuffer(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.RENDERBUFFER, renderbuffer);
            return framebuffer;
        };
        const readPixel = (gl, x = 0, y = 0) => {
            const pixel = new Uint8Array(4);
            gl.readPixels(x, y, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, pixel);
            return Array.from(pixel).join(' ');
        };

        """;

    private string RunWebGL(string script) => Run(WebGLHelpers + script);

    [Fact]
    public void WebGL2_ADrawWithoutVerticesDoesNotReadTheInstancedAttributes()
    {
        var result = RunWebGL("""
            const gl = createContext('webgl2');
            createProgram(gl, '#version 300 es\nin vec4 a; in vec4 b; void main() { gl_Position = a + b; }', fragment2('void main() { o = vec4(1); }'));
            gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
            for (const [index, divisor] of [[0, 0], [1, 2]]) {
                gl.enableVertexAttribArray(index);
                gl.vertexAttribPointer(index, 4, gl.FLOAT, false, 0, 0);
                gl.vertexAttribDivisor(index, divisor);
            }

            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, gl.createBuffer());
            gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, new Uint8Array([255, 255, 0]), gl.STATIC_DRAW);
            const results = [];
            for (const [count, instanceCount] of [[0, 0], [3, 0], [0, 3], [3, 1]]) {
                gl.drawArraysInstanced(gl.TRIANGLES, 0, count, instanceCount);
                results.push(gl.getError());
                gl.drawElementsInstanced(gl.TRIANGLES, count, gl.UNSIGNED_BYTE, 0, instanceCount);
                results.push(gl.getError());
            }

            // The primitive restart index reads nothing
            gl.drawElementsInstanced(gl.TRIANGLES, 2, gl.UNSIGNED_BYTE, 0, 1);
            results.push(gl.getError());
            document.title = results.join();
            """);

        Assert.Equal("0,0,0,0,0,0,1282,1282,0", result);
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(-100, 10)]
    [InlineData(0, 100)]
    [InlineData(-10, -100)]
    public void WebGL_LineToAVertexCloseToTheCameraOnlyVisitsThePixelsOfTheCanvas(float x, float y)
    {
        // With the precision of a float, the line is not clipped before its second vertex, which is far from the viewport
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, UnhandledScriptError = (_, error) => _errors.Add(error) });
        var document = context.Navigate("https://example.com/", _ => "<canvas id=c width=16 height=16></canvas><script>" + WebGLHelpers + """
            const gl = document.getElementById('c').getContext('webgl');
            createProgram(gl, 'attribute vec4 a; void main() { gl_Position = a; }', 'precision mediump float; void main() { gl_FragColor = vec4(1); }');
            gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
            gl.enableVertexAttribArray(0);
            gl.vertexAttribPointer(0, 4, gl.FLOAT, false, 0, 0);
            """ + "</script>");
        Assert.Empty(_errors);
        var gl = Assert.IsType<WebGLRenderingContext>(Assert.IsType<HtmlCanvasElement>(document.GetElementById("c")).GetContext("webgl"));
        float[] values = [0, 0, 0, 1e12f, x, y, 0, 2e-6f];
        var vertices = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(vertices.AsSpan(i * 4), values[i]);
        }

        gl.BufferData(WebGLConstants.ARRAY_BUFFER, vertices, WebGLConstants.STATIC_DRAW);
        gl.DrawBudget = 1000;
        gl.DrawArrays(WebGLConstants.LINES, 0, 2);
        gl.DrawArrays(WebGLConstants.LINE_LOOP, 0, 2);
        Assert.False(gl.IsContextLost());
        Assert.Equal(WebGLConstants.NO_ERROR, gl.GetError());
    }

    [Fact]
    public void WebGL2_TransformFeedbackWithoutPrimitivesNeedsNoSpace()
    {
        var result = RunWebGL("""
            const gl = createContext('webgl2');
            createProgram(gl, '#version 300 es\nout float v; void main() { v = 1.0; gl_Position = vec4(0); gl_PointSize = 1.0; }', fragment2('void main() { o = vec4(1); }'),
                program => gl.transformFeedbackVaryings(program, ['v'], gl.INTERLEAVED_ATTRIBS));
            gl.bindBuffer(gl.TRANSFORM_FEEDBACK_BUFFER, gl.createBuffer());
            gl.bufferData(gl.TRANSFORM_FEEDBACK_BUFFER, 16, gl.STATIC_DRAW);

            // The range starts after the end of the buffer
            gl.bindBufferRange(gl.TRANSFORM_FEEDBACK_BUFFER, 0, gl.getParameter(gl.TRANSFORM_FEEDBACK_BUFFER_BINDING), 32, 16);
            gl.beginTransformFeedback(gl.TRIANGLES);
            const results = [gl.getError()];
            for (const [count, instanceCount] of [[0, 1], [2, 1], [3, 0], [3, 1]]) {
                gl.drawArraysInstanced(gl.TRIANGLES, 0, count, instanceCount);
                results.push(gl.getError());
            }

            document.title = results.join();
            """);

        Assert.Equal("0,0,0,0,1282", result);
    }

    [Fact]
    public void WebGL2_EmptyLevelOfDetailRange_Draws()
    {
        var result = RunWebGL("""
            const gl = createContext('webgl2');
            createProgram(gl, pointVertex2, fragment2('uniform sampler2D s; void main() { o = textureLod(s, vec2(0.5), 0.5); }'));
            createTexture(gl, gl.TEXTURE_2D);
            gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, 2, 2, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array(16).fill(255));
            gl.generateMipmap(gl.TEXTURE_2D);
            const sampler = gl.createSampler();
            const values = [5, 1, -3, NaN, Infinity, -Infinity, 3e38];
            const results = new Set();
            for (const filter of [gl.NEAREST_MIPMAP_NEAREST, gl.LINEAR_MIPMAP_LINEAR, gl.NEAREST]) {
                gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, filter);
                gl.samplerParameteri(sampler, gl.TEXTURE_MIN_FILTER, filter);
                for (const min of values) {
                    for (const max of values) {
                        for (const useSampler of [false, true]) {
                            gl.bindSampler(0, useSampler ? sampler : null);
                            if (useSampler) {
                                gl.samplerParameterf(sampler, gl.TEXTURE_MIN_LOD, min);
                                gl.samplerParameterf(sampler, gl.TEXTURE_MAX_LOD, max);
                            } else {
                                gl.texParameterf(gl.TEXTURE_2D, gl.TEXTURE_MIN_LOD, min);
                                gl.texParameterf(gl.TEXTURE_2D, gl.TEXTURE_MAX_LOD, max);
                            }
                            gl.clear(gl.COLOR_BUFFER_BIT);
                            gl.drawArrays(gl.POINTS, 0, 1);
                            results.add(readPixel(gl));
                        }
                    }
                }
            }
            document.title = [...results, gl.getError()].join();
            """);

        Assert.Equal("255 255 255 255,0", result);
    }

    [Fact]
    public void WebGL2_PackedVertexAttributes_AreElementsOf4Bytes()
    {
        var result = RunWebGL("""
            const gl = createContext('webgl2', 4, 4);
            createProgram(gl, '#version 300 es\nlayout(location = 0) in vec4 p; void main() { gl_Position = vec4(p.xy * SCALE, 0.0, 1.0); }'.replace('SCALE', '4.0 - vec2(1.0)'), fragment2('void main() { o = vec4(1.0); }'));
            const pack = (x, y, z, w) => (x & 1023) | ((y & 1023) << 10) | ((z & 1023) << 20) | (w << 30);
            const results = [];
            // The vertices (0, 0), (1, 0) and (0, 1), in 12 bytes
            for (const [type, one] of [[gl.UNSIGNED_INT_2_10_10_10_REV, 1023], [gl.INT_2_10_10_10_REV, 511]]) {
                for (const stride of [0, 4]) {
                    gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
                    gl.bufferData(gl.ARRAY_BUFFER, new Int32Array([pack(0, 0, 0, 1), pack(one, 0, 0, 1), pack(0, one, 0, 1)]), gl.STATIC_DRAW);
                    gl.enableVertexAttribArray(0);
                    gl.vertexAttribPointer(0, 4, type, true, stride, 0);
                    gl.clear(gl.COLOR_BUFFER_BIT);
                    gl.drawArrays(gl.TRIANGLES, 0, 3);
                    results.push(gl.getError(), readPixel(gl, 0, 0), readPixel(gl, 3, 3));
                    gl.drawArrays(gl.TRIANGLES, 0, 4);
                    results.push(gl.getError());
                }
            }
            document.title = results.join();
            """);

        var expected = string.Join(',', Enumerable.Repeat("0,255 255 255 255,255 255 255 255,1282", 4));
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("DEPTH_COMPONENT16")]
    [InlineData("DEPTH_COMPONENT24")]
    [InlineData("DEPTH_COMPONENT32F")]
    [InlineData("DEPTH24_STENCIL8")]
    [InlineData("default")]
    public void WebGL2_SecondPassWithEqualDepths_DrawsAllThePixels(string format)
    {
        var result = RunWebGL("""
            const gl = createContext('webgl2');
            const programs = ['', 'gl_FragDepth = gl_FragCoord.z * 0.7;'].map(depth => createProgram(gl,
                '#version 300 es\nuniform float z; void main() { gl_Position = vec4(gl_VertexID == 1 ? 3.0 : -1.0, gl_VertexID == 2 ? 3.0 : -1.0, z + float(gl_VertexID) * 0.01, 1.0); }',
                fragment2(`void main() { o = vec4(1.0); ${depth} }`)));
            if ('FORMAT' !== 'default') {
                createTarget(gl, gl.RGBA8);
                gl.bindRenderbuffer(gl.RENDERBUFFER, gl.createRenderbuffer());
                gl.renderbufferStorage(gl.RENDERBUFFER, gl.FORMAT, 1, 1);
                gl.framebufferRenderbuffer(gl.FRAMEBUFFER, 'FORMAT'.includes('STENCIL') ? gl.DEPTH_STENCIL_ATTACHMENT : gl.DEPTH_ATTACHMENT, gl.RENDERBUFFER, gl.getParameter(gl.RENDERBUFFER_BINDING));
            }
            gl.enable(gl.DEPTH_TEST);
            gl.polygonOffset(1.5, 3);
            let missing = 0;
            for (const program of programs) {
                gl.useProgram(program);
                for (const offset of [false, true]) {
                    offset ? gl.enable(gl.POLYGON_OFFSET_FILL) : gl.disable(gl.POLYGON_OFFSET_FILL);
                    for (let i = 0; i < 300; i++) {
                        gl.uniform1f(gl.getUniformLocation(program, 'z'), -0.95 + i * 1.9 / 300);
                        gl.colorMask(true, true, true, true);
                        gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
                        gl.colorMask(false, false, false, false);
                        gl.depthFunc(gl.LESS);
                        gl.drawArrays(gl.TRIANGLES, 0, 3);
                        gl.colorMask(true, true, true, true);
                        gl.depthFunc(gl.EQUAL);
                        gl.drawArrays(gl.TRIANGLES, 0, 3);
                        if (readPixel(gl) !== '255 255 255 255') missing++;
                    }
                }
            }
            document.title = [missing, gl.getError()].join();
            """.Replace("FORMAT", format, StringComparison.Ordinal));

        Assert.Equal("0,0", result);
    }

    [Fact]
    public void WebGL2_PolygonOffsetOfAFloatDepthBuffer_IsProportionalToTheDepth()
    {
        var result = RunWebGL("""
            const gl = createContext('webgl2');
            createProgram(gl, '#version 300 es\nvoid main() { gl_Position = vec4(gl_VertexID == 1 ? 3.0 : -1.0, gl_VertexID == 2 ? 3.0 : -1.0, 0.0, 1.0); }', fragment2('void main() { o = vec4(1.0); }'));
            createTarget(gl, gl.RGBA8);
            const texture = createTexture(gl, gl.TEXTURE_2D);
            gl.texImage2D(gl.TEXTURE_2D, 0, gl.DEPTH_COMPONENT32F, 1, 1, 0, gl.DEPTH_COMPONENT, gl.FLOAT, null);
            gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.DEPTH_ATTACHMENT, gl.TEXTURE_2D, texture, 0);
            gl.enable(gl.DEPTH_TEST);
            gl.enable(gl.POLYGON_OFFSET_FILL);
            gl.polygonOffset(0, 1024);
            gl.clear(gl.DEPTH_BUFFER_BIT);
            gl.drawArrays(gl.TRIANGLES, 0, 3);
            gl.bindFramebuffer(gl.FRAMEBUFFER, null);
            gl.disable(gl.DEPTH_TEST);
            createProgram(gl, pointVertex2, fragment2('uniform sampler2D s; void main() { o = vec4(texelFetch(s, ivec2(0), 0).r == 0.5 + 1024.0 * exp2(-24.0) ? 1.0 : 0.0); }'));
            gl.drawArrays(gl.POINTS, 0, 1);
            document.title = [readPixel(gl), gl.getError()].join();
            """);

        Assert.Equal("255 255 255 255,0", result);
    }

    [Fact]
    public void WebGL2_ShadowSampler_ClampsTheReferenceOfFixedPointDepths()
    {
        var result = RunWebGL("""
            const gl = createContext('webgl2');
            const program = createProgram(gl, pointVertex2, fragment2('uniform sampler2DShadow s; uniform float reference; void main() { o = vec4(texture(s, vec3(0.5, 0.5, reference))); }'));
            const results = [];
            for (const [format, type, one] of [[gl.DEPTH_COMPONENT16, gl.UNSIGNED_SHORT, new Uint16Array([65535])], [gl.DEPTH_COMPONENT24, gl.UNSIGNED_INT, new Uint32Array([0xFFFFFFFF])], [gl.DEPTH_COMPONENT32F, gl.FLOAT, new Float32Array([1])]]) {
                createTexture(gl, gl.TEXTURE_2D);
                gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_COMPARE_MODE, gl.COMPARE_REF_TO_TEXTURE);
                gl.texImage2D(gl.TEXTURE_2D, 0, format, 1, 1, 0, gl.DEPTH_COMPONENT, type, one);
                for (const reference of [1.5, 0.5]) {
                    gl.uniform1f(gl.getUniformLocation(program, 'reference'), reference);
                    gl.drawArrays(gl.POINTS, 0, 1);
                    results.push(readPixel(gl).split(' ')[0]);
                }
            }
            document.title = [...results, gl.getError()].join();
            """);

        // The reference of a float depth texture is not clamped
        Assert.Equal("255,255,255,255,0,255,0", result);
    }

    [Fact]
    public void WebGL_BlendConstant_IsClampedForNormalizedTargets()
    {
        var result = RunWebGL("""
            const gl = createContext('webgl2');
            gl.getExtension('EXT_color_buffer_float');
            createProgram(gl, pointVertex2, fragment2('void main() { o = vec4(0.25); }'));
            gl.enable(gl.BLEND);
            gl.blendColor(2, 2, 2, 2);
            gl.blendFunc(gl.CONSTANT_COLOR, gl.ZERO);
            const results = [];
            createTarget(gl, gl.RGBA8);
            gl.drawArrays(gl.POINTS, 0, 1);
            results.push(readPixel(gl));
            createTarget(gl, gl.RGBA16F);
            gl.drawArrays(gl.POINTS, 0, 1);
            const pixel = new Float32Array(4);
            gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.FLOAT, pixel);
            results.push(Array.from(pixel).join(' '), Array.from(gl.getParameter(gl.BLEND_COLOR)).join(' '));
            document.title = [...results, gl.getError()].join();
            """);

        Assert.Equal("64 64 64 64,0.5 0.5 0.5 0.5,2 2 2 2,0", result);
    }

    [Theory]
    [InlineData("LUMINANCE", "255 255 255 255")]
    [InlineData("LUMINANCE_ALPHA", "255 255 255 51")]
    [InlineData("ALPHA", "0 0 0 51")]
    [InlineData("RGB", "255 128 0 255")]
    [InlineData("RGBA", "255 128 0 51")]
    public void WebGL_CopyTexImage_ConvertsTheColorsToTheFormat(string format, string expected)
    {
        var result = RunWebGL("""
            const results = [];
            for (const version of ['webgl', 'webgl2']) {
                const gl = createContext(version, 1, 1, { premultipliedAlpha: false });
                createProgram(gl, pointVertex, 'precision mediump float; uniform sampler2D s; void main() { gl_FragColor = texture2D(s, vec2(0.5)); }');
                for (const copy of [
                    () => gl.copyTexImage2D(gl.TEXTURE_2D, 0, gl.FORMAT, 0, 0, 1, 1, 0),
                    () => { gl.texImage2D(gl.TEXTURE_2D, 0, gl.FORMAT, 1, 1, 0, gl.FORMAT, gl.UNSIGNED_BYTE, null); gl.copyTexSubImage2D(gl.TEXTURE_2D, 0, 0, 0, 0, 0, 1, 1); }]) {
                    createTexture(gl, gl.TEXTURE_2D);
                    gl.clearColor(1, 128 / 255, 0, 51 / 255);
                    gl.clear(gl.COLOR_BUFFER_BIT);
                    copy();
                    gl.drawArrays(gl.POINTS, 0, 1);
                    results.push(readPixel(gl), gl.getError());
                }
            }
            document.title = results.join();
            """.Replace("FORMAT", format, StringComparison.Ordinal));

        Assert.Equal(string.Join(',', Enumerable.Repeat(expected + ",0", 4)), result);
    }

    [Fact]
    public void WebGL2_ViewsWithABoundPixelBuffer_AreInvalidOperations()
    {
        var result = RunWebGL("""
            const gl = createContext('webgl2');
            const buffer = gl.createBuffer();
            const results = [];
            const check = action => { action(); results.push(gl.getError()); };
            const data = new Uint8Array(64);
            createTexture(gl, gl.TEXTURE_2D);
            gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, data);
            createTexture(gl, gl.TEXTURE_3D);
            gl.texImage3D(gl.TEXTURE_3D, 0, gl.RGBA, 1, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, data);

            gl.bindBuffer(gl.PIXEL_UNPACK_BUFFER, buffer);
            gl.bufferData(gl.PIXEL_UNPACK_BUFFER, 64, gl.STATIC_DRAW);
            check(() => gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, data));
            check(() => gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, data, 0));
            check(() => gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, data));
            check(() => gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, gl.RGBA, gl.UNSIGNED_BYTE, new ImageData(1, 1)));
            check(() => gl.texImage3D(gl.TEXTURE_3D, 0, gl.RGBA, 1, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, data));
            check(() => gl.texSubImage3D(gl.TEXTURE_3D, 0, 0, 0, 0, 1, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, data));
            check(() => gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, 0));
            check(() => gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, 0));
            check(() => gl.texImage3D(gl.TEXTURE_3D, 0, gl.RGBA, 1, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, 0));
            gl.bindBuffer(gl.PIXEL_UNPACK_BUFFER, null);

            gl.bindBuffer(gl.PIXEL_PACK_BUFFER, buffer);
            check(() => gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, data));
            check(() => gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, data, 0));
            check(() => gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, 0));
            gl.bindBuffer(gl.PIXEL_PACK_BUFFER, null);
            check(() => gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, data));
            document.title = results.join();
            """);

        Assert.Equal("1282,1282,1282,1282,1282,1282,0,0,0,1282,1282,0,0", result);
    }

    [Fact]
    public void WebGL2_GenerateMipmap_AveragesTheSlicesOf3DTextures()
    {
        var result = RunWebGL("""
            const gl = createContext('webgl2');
            const program = createProgram(gl, pointVertex2, fragment2('uniform sampler3D s; uniform int level; void main() { o = texelFetch(s, ivec3(0), level); }'));
            createTexture(gl, gl.TEXTURE_3D, gl.NEAREST);
            gl.texParameteri(gl.TEXTURE_3D, gl.TEXTURE_MIN_FILTER, gl.NEAREST_MIPMAP_NEAREST);
            gl.uniform1i(gl.getUniformLocation(program, 'level'), 1);
            const results = [];
            for (const [width, height, depth] of [[1, 1, 2], [2, 2, 2]]) {
                const slice = width * height * 4;
                gl.texImage3D(gl.TEXTURE_3D, 0, gl.RGBA8, width, height, depth, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array(slice * depth).fill(200, slice));
                gl.generateMipmap(gl.TEXTURE_3D);
                gl.drawArrays(gl.POINTS, 0, 1);
                results.push(readPixel(gl));
            }
            document.title = [...results, gl.getError()].join();
            """);

        Assert.Equal("100 100 100 100,100 100 100 100,0", result);
    }

    [Fact]
    public void WebGL2_TransformFeedback_CapturesThePointSize()
    {
        var result = RunWebGL("""
            const gl = createContext('webgl2');
            const results = [];
            for (const mode of [gl.INTERLEAVED_ATTRIBS, gl.SEPARATE_ATTRIBS]) {
                const program = createProgram(gl, '#version 300 es\nvoid main() { gl_Position = vec4(0.5, 0.25, -0.5, 1.0); gl_PointSize = 7.0; }', fragment2('void main() { o = vec4(1.0); }'),
                    program => gl.transformFeedbackVaryings(program, ['gl_Position', 'gl_PointSize'], mode));
                const buffers = [gl.createBuffer(), gl.createBuffer()];
                buffers.forEach((buffer, i) => {
                    gl.bindBuffer(gl.TRANSFORM_FEEDBACK_BUFFER, buffer);
                    gl.bufferData(gl.TRANSFORM_FEEDBACK_BUFFER, 20, gl.STATIC_READ);
                    gl.bindBufferBase(gl.TRANSFORM_FEEDBACK_BUFFER, i, buffer);
                });
                gl.beginTransformFeedback(gl.POINTS);
                gl.drawArrays(gl.POINTS, 0, 1);
                gl.endTransformFeedback();
                for (const buffer of buffers) {
                    const captured = new Float32Array(5);
                    gl.bindBuffer(gl.TRANSFORM_FEEDBACK_BUFFER, buffer);
                    gl.getBufferSubData(gl.TRANSFORM_FEEDBACK_BUFFER, 0, captured);
                    results.push(Array.from(captured).join(' '));
                }
                const info = gl.getTransformFeedbackVarying(program, 1);
                results.push(info.name, info.size, info.type === gl.FLOAT, gl.getError());
            }
            document.title = results.join();
            """);

        Assert.Equal("0.5 0.25 -0.5 1 7,0 0 0 0 0,gl_PointSize,1,true,0,0.5 0.25 -0.5 1 0,7 0 0 0 0,gl_PointSize,1,true,0", result);
    }

    [Fact]
    public void WebGL2_TransformFeedbackVaryings_ApplyAtTheNextLink()
    {
        var result = RunWebGL("""
            const gl = createContext('webgl2');
            const program = createProgram(gl, '#version 300 es\nout float a; out float b; void main() { a = 3.0; b = 4.0; gl_Position = vec4(0.0); }', fragment2('void main() { o = vec4(1.0); }'),
                program => gl.transformFeedbackVaryings(program, ['a'], gl.INTERLEAVED_ATTRIBS));
            const buffer = gl.createBuffer();
            gl.bindBuffer(gl.TRANSFORM_FEEDBACK_BUFFER, buffer);
            gl.bufferData(gl.TRANSFORM_FEEDBACK_BUFFER, 8, gl.STATIC_READ);
            gl.bindBufferBase(gl.TRANSFORM_FEEDBACK_BUFFER, 0, buffer);
            const results = [];
            const capture = () => {
                gl.beginTransformFeedback(gl.POINTS);
                gl.drawArrays(gl.POINTS, 0, 1);
                gl.endTransformFeedback();
                const captured = new Float32Array(2);
                gl.getBufferSubData(gl.TRANSFORM_FEEDBACK_BUFFER, 0, captured);
                results.push(Array.from(captured).join(' '), gl.getTransformFeedbackVarying(program, 0).name, gl.getProgramParameter(program, gl.TRANSFORM_FEEDBACK_VARYINGS),
                    gl.getProgramParameter(program, gl.TRANSFORM_FEEDBACK_BUFFER_MODE) === gl.INTERLEAVED_ATTRIBS, gl.getError());
            };
            gl.transformFeedbackVaryings(program, ['nope', 'a'], gl.SEPARATE_ATTRIBS);
            capture();
            gl.transformFeedbackVaryings(program, ['b', 'a'], gl.INTERLEAVED_ATTRIBS);
            capture();
            gl.linkProgram(program);
            gl.useProgram(program);
            capture();
            document.title = results.join();
            """);

        Assert.Equal("3 0,a,1,true,0,3 0,a,1,true,0,4 3,b,2,true,0", result);
    }

    [Fact]
    public void WebGL2_TransformFeedbackBufferTooSmall_IsAnInvalidOperation()
    {
        var result = RunWebGL("""
            const gl = createContext('webgl2');
            createProgram(gl, '#version 300 es\nout float a; void main() { a = float(gl_VertexID + 1); gl_Position = vec4(0.0); }', fragment2('void main() { o = vec4(1.0); }'),
                program => gl.transformFeedbackVaryings(program, ['a'], gl.INTERLEAVED_ATTRIBS));
            const buffer = gl.createBuffer();
            gl.bindBuffer(gl.TRANSFORM_FEEDBACK_BUFFER, buffer);
            gl.bufferData(gl.TRANSFORM_FEEDBACK_BUFFER, 8, gl.STATIC_READ);
            const results = [];
            const capture = (...counts) => {
                gl.beginTransformFeedback(gl.POINTS);
                for (const count of counts) {
                    gl.drawArrays(gl.POINTS, 0, count);
                    results.push(gl.getError());
                }
                gl.endTransformFeedback();
                const captured = new Float32Array(2);
                gl.getBufferSubData(gl.TRANSFORM_FEEDBACK_BUFFER, 0, captured);
                results.push(Array.from(captured).join(' '));
                gl.bufferSubData(gl.TRANSFORM_FEEDBACK_BUFFER, 0, new Float32Array(2));
            };
            gl.bindBufferRange(gl.TRANSFORM_FEEDBACK_BUFFER, 0, buffer, 0, 64);
            capture(3);
            capture(1, 1, 1);
            gl.bindBufferRange(gl.TRANSFORM_FEEDBACK_BUFFER, 0, buffer, 4, 4);
            capture(1, 1);
            gl.bindBufferRange(gl.TRANSFORM_FEEDBACK_BUFFER, 0, buffer, 64, 64);
            capture(1);
            gl.bindBufferBase(gl.TRANSFORM_FEEDBACK_BUFFER, 0, buffer);
            capture(3);
            capture(2);
            document.title = results.join();
            """);

        Assert.Equal("1282,0 0,0,0,1282,1 1,0,1282,0 1,1282,0 0,1282,0 0,0,1 2", result);
    }

    [Fact]
    public void WebGL2_TransformFeedback_OnlyAcceptsTheDrawsOfItsPrimitiveMode()
    {
        // https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 2.15.2
        var result = RunWebGL("""
            const gl = createContext('webgl2');
            createProgram(gl, '#version 300 es\nout float a; void main() { a = float(gl_VertexID + 1 + 10 * gl_InstanceID); gl_Position = vec4(0.0); }', fragment2('void main() { o = vec4(1.0); }'),
                program => gl.transformFeedbackVaryings(program, ['a'], gl.INTERLEAVED_ATTRIBS));
            const buffer = gl.createBuffer();
            gl.bindBuffer(gl.TRANSFORM_FEEDBACK_BUFFER, buffer);
            gl.bufferData(gl.TRANSFORM_FEEDBACK_BUFFER, 32, gl.STATIC_READ);
            gl.bindBufferBase(gl.TRANSFORM_FEEDBACK_BUFFER, 0, buffer);
            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, gl.createBuffer());
            gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, 8, gl.STATIC_DRAW);
            const results = [];
            const query = gl.createQuery();
            gl.beginQuery(gl.TRANSFORM_FEEDBACK_PRIMITIVES_WRITTEN, query);
            gl.beginTransformFeedback(gl.LINES);
            gl.drawArrays(gl.LINE_STRIP, 0, 4);
            results.push(gl.getError());
            gl.drawArrays(gl.POINTS, 0, 4);
            results.push(gl.getError());
            gl.drawElements(gl.LINES, 2, gl.UNSIGNED_BYTE, 0);
            results.push(gl.getError());
            gl.drawArraysInstanced(gl.LINES, 0, 5, 2);
            results.push(gl.getError());
            gl.pauseTransformFeedback();
            gl.drawArrays(gl.LINE_STRIP, 0, 4);
            gl.drawElements(gl.LINES, 2, gl.UNSIGNED_BYTE, 0);
            results.push(gl.getError());
            gl.resumeTransformFeedback();
            gl.endTransformFeedback();
            gl.endQuery(gl.TRANSFORM_FEEDBACK_PRIMITIVES_WRITTEN);
            const captured = new Float32Array(8);
            gl.getBufferSubData(gl.TRANSFORM_FEEDBACK_BUFFER, 0, captured);
            results.push(Array.from(captured).join(' '), gl.getError());
            setTimeout(() => {
                results.push(gl.getQueryParameter(query, gl.QUERY_RESULT));
                document.title = results.join();
            });
            """);

        Assert.Equal("1282,1282,1282,0,0,1 2 3 4 11 12 13 14,0,4", result);
    }

    [Fact]
    public void WebGL_RestoredContext_HasItsInitialState()
    {
        var result = RunWebGL("""
            const results = [];
            const canvas = document.getElementById('c');
            const gl = canvas.getContext('webgl');
            const extension = gl.getExtension('WEBGL_lose_context');
            const arrays = gl.getExtension('OES_vertex_array_object');
            gl.getExtension('OES_texture_float');
            const program = createProgram(gl, 'attribute vec2 p; uniform float u; void main() { gl_Position = vec4(p, u, 1.0); }', 'precision mediump float; void main() { gl_FragColor = vec4(1.0); }');
            const uniform = gl.getUniformLocation(program, 'u');
            const buffer = gl.createBuffer();
            gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
            gl.bufferData(gl.ARRAY_BUFFER, 64, gl.STATIC_DRAW);
            gl.enableVertexAttribArray(0);
            gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
            const vertexArray = arrays.createVertexArrayOES();
            arrays.bindVertexArrayOES(vertexArray);
            const texture = createTexture(gl, gl.TEXTURE_2D);
            const framebuffer = createTarget(gl, gl.RGBA4);
            gl.clearColor(1, 1, 1, 1);
            gl.enable(gl.BLEND);
            gl.depthFunc(gl.GREATER);
            gl.colorMask(false, false, false, false);
            gl.lineWidth(1);
            gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
            gl.activeTexture(gl.TEXTURE3);
            gl.vertexAttrib4f(1, 5, 6, 7, 8);
            const names = [];
            for (const name in gl) {
                const value = gl[name];
                if (name === name.toUpperCase() && typeof value === 'number') names.push([name, value]);
            }
            const readState = gl => {
                const state = {};
                for (const [name, value] of names) {
                    const parameter = gl.getParameter(value);
                    if (gl.getError() === gl.NO_ERROR) state[name] = parameter instanceof Object && 'length' in parameter ? Array.from(parameter).join(' ') : parameter;
                }
                for (let i = 0; i < 2; i++) {
                    state['attribute' + i] = [gl.getVertexAttrib(i, gl.VERTEX_ATTRIB_ARRAY_ENABLED), gl.getVertexAttrib(i, gl.VERTEX_ATTRIB_ARRAY_BUFFER_BINDING), Array.from(gl.getVertexAttrib(i, gl.CURRENT_VERTEX_ATTRIB)).join(' ')].join();
                }
                return state;
            };
            canvas.addEventListener('webglcontextlost', e => { e.preventDefault(); setTimeout(() => extension.restoreContext()); });
            canvas.addEventListener('webglcontextrestored', () => {
                results.push(gl.getError(), gl.getParameter(gl.CURRENT_PROGRAM), gl.getParameter(gl.ARRAY_BUFFER_BINDING), Array.from(gl.getParameter(gl.COLOR_CLEAR_VALUE)).join(' '), gl.isEnabled(gl.BLEND));

                // The state is the one of a new context
                const other = document.createElement('canvas');
                [other.width, other.height] = [canvas.width, canvas.height];
                const expected = readState(other.getContext('webgl'));
                const actual = readState(gl);
                results.push(Object.keys(expected).length > 60, Object.keys(expected).filter(name => String(expected[name]) !== String(actual[name])).join(' '));

                // The objects are no longer valid
                results.push(gl.isBuffer(buffer), gl.isProgram(program), gl.isTexture(texture), gl.isFramebuffer(framebuffer));
                const uses = [
                    () => gl.bindBuffer(gl.ARRAY_BUFFER, buffer), () => gl.useProgram(program), () => gl.bindTexture(gl.TEXTURE_2D, texture), () => gl.bindFramebuffer(gl.FRAMEBUFFER, framebuffer),
                    () => gl.uniform1f(uniform, 1), () => gl.getProgramParameter(program, gl.LINK_STATUS), () => arrays.bindVertexArrayOES(vertexArray), () => arrays.createVertexArrayOES(), () => gl.deleteBuffer(buffer),
                ];
                results.push(uses.map(use => { use(); return gl.getError(); }).join(' '));

                // The extensions are enabled again by getExtension()
                gl.bindTexture(gl.TEXTURE_2D, gl.createTexture());
                gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.FLOAT, null);
                results.push(gl.getError());
                gl.getExtension('OES_texture_float');
                gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 1, 1, 0, gl.RGBA, gl.FLOAT, null);
                results.push(gl.getError(), gl.getExtension('OES_vertex_array_object') === arrays, gl.getExtension('OES_vertex_array_object').isVertexArrayOES(vertexArray));
                document.title = results.join();
            });
            extension.loseContext();
            """);

        Assert.Equal("0,,,0 0 0 0,false,true,,false,false,false,false,1282 1282 1282 1282 1282 1282 1282 1282 1282,1280,0,false,false", result);
    }

    [Fact]
    public void WebGL2_RestoredContext_HasItsInitialState()
    {
        var result = RunWebGL("""
            const results = [];
            const canvas = document.getElementById('c');
            const gl = canvas.getContext('webgl2');
            const extension = gl.getExtension('WEBGL_lose_context');
            const program = createProgram(gl, '#version 300 es\nout float a; void main() { a = 1.0; gl_Position = vec4(0.0); }', fragment2('void main() { o = vec4(1.0); }'),
                program => gl.transformFeedbackVaryings(program, ['a'], gl.INTERLEAVED_ATTRIBS));
            const buffer = gl.createBuffer();
            gl.bindBufferBase(gl.UNIFORM_BUFFER, 1, buffer);
            const feedbackBuffer = gl.createBuffer();
            gl.bindBufferBase(gl.TRANSFORM_FEEDBACK_BUFFER, 0, feedbackBuffer);
            gl.bufferData(gl.TRANSFORM_FEEDBACK_BUFFER, 8, gl.STATIC_READ);
            const sampler = gl.createSampler();
            gl.bindSampler(0, sampler);
            const query = gl.createQuery();
            gl.beginQuery(gl.ANY_SAMPLES_PASSED, query);
            const vertexArray = gl.createVertexArray();
            gl.bindVertexArray(vertexArray);
            const sync = gl.fenceSync(gl.SYNC_GPU_COMMANDS_COMPLETE, 0);
            gl.drawBuffers([gl.NONE]);
            gl.readBuffer(gl.NONE);
            gl.pixelStorei(gl.UNPACK_ROW_LENGTH, 7);
            gl.enable(gl.RASTERIZER_DISCARD);
            gl.beginTransformFeedback(gl.POINTS);
            canvas.addEventListener('webglcontextlost', e => { e.preventDefault(); setTimeout(() => extension.restoreContext()); });
            canvas.addEventListener('webglcontextrestored', () => {
                results.push(gl.getIndexedParameter(gl.UNIFORM_BUFFER_BINDING, 1), gl.getIndexedParameter(gl.TRANSFORM_FEEDBACK_BUFFER_BINDING, 0), gl.getParameter(gl.SAMPLER_BINDING), gl.getQuery(gl.ANY_SAMPLES_PASSED, gl.CURRENT_QUERY),
                    gl.getParameter(gl.VERTEX_ARRAY_BINDING), gl.getParameter(gl.DRAW_BUFFER0) === gl.BACK, gl.getParameter(gl.READ_BUFFER) === gl.BACK, gl.getParameter(gl.UNPACK_ROW_LENGTH), gl.isEnabled(gl.RASTERIZER_DISCARD), gl.getParameter(gl.TRANSFORM_FEEDBACK_ACTIVE));
                results.push(gl.isSampler(sampler), gl.isQuery(query), gl.isVertexArray(vertexArray), gl.isSync(sync), gl.getError());
                gl.endTransformFeedback();
                results.push(gl.getError());
                gl.bindSampler(0, sampler);
                results.push(gl.getError());

                // The context works again
                createProgram(gl, pointVertex2, fragment2('void main() { o = vec4(1.0); }'));
                gl.drawArrays(gl.POINTS, 0, 1);
                results.push(readPixel(gl), gl.getError());
                document.title = results.join();
            });
            extension.loseContext();
            """);

        Assert.Equal(",,,,,true,true,0,false,false,false,false,false,false,0,1282,1282,255 255 255 255,0", result);
    }

    [Fact]
    public void WebGL2_SRGBTextures_AreDecodedBeforeTheFiltering()
    {
        var result = RunWebGL("""
            const gl = createContext('webgl2', 1, 1, { premultipliedAlpha: false });
            const results = [];
            const program = createProgram(gl, pointVertex2, fragment2('uniform sampler2D s; uniform int mode; void main() { o = mode == 0 ? texture(s, vec2(0.5)) : mode == 1 ? texelFetch(s, ivec2(0), 0) : texelFetch(s, ivec2(0), 1); }'));
            const draw = mode => {
                gl.uniform1i(gl.getUniformLocation(program, 'mode'), mode);
                gl.drawArrays(gl.POINTS, 0, 1);
                results.push(readPixel(gl));
            };
            for (const format of [gl.SRGB8_ALPHA8, gl.SRGB8]) {
                const data = format === gl.SRGB8 ? gl.RGB : gl.RGBA;
                createTexture(gl, gl.TEXTURE_2D);
                gl.texImage2D(gl.TEXTURE_2D, 0, format, 1, 1, 0, data, gl.UNSIGNED_BYTE, new Uint8Array([188, 0, 255, 188]));
                draw(0);
                draw(1);
            }

            // The average of black and white is 0.5 in linear light; the alpha is linear
            createTexture(gl, gl.TEXTURE_2D, gl.LINEAR);
            gl.texImage2D(gl.TEXTURE_2D, 0, gl.SRGB8_ALPHA8, 2, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array([0, 0, 0, 0, 255, 255, 255, 255]));
            draw(0);
            gl.generateMipmap(gl.TEXTURE_2D);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_NEAREST);
            draw(2);
            gl.bindFramebuffer(gl.FRAMEBUFFER, gl.createFramebuffer());
            gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, gl.getParameter(gl.TEXTURE_BINDING_2D), 1);
            results.push(readPixel(gl), gl.getError());
            document.title = results.join();
            """);

        Assert.Equal("128 0 255 188,128 0 255 188,128 0 255 255,128 0 255 255,128 128 128 128,128 128 128 128,188 188 188 128,0", result);
    }

    [Fact]
    public void WebGL2_SRGBTargets_AreEncodedAfterTheBlending()
    {
        var result = RunWebGL("""
            const gl = createContext('webgl2');
            const results = [];
            const program = createProgram(gl, pointVertex2, fragment2('uniform vec4 color; void main() { o = color; }'));
            const draw = (...color) => {
                gl.uniform4f(gl.getUniformLocation(program, 'color'), ...color);
                gl.drawArrays(gl.POINTS, 0, 1);
                results.push(readPixel(gl));
            };
            const target = createTarget(gl, gl.SRGB8_ALPHA8);
            draw(0.5, 0, 1, 0.5);
            gl.clearColor(0.5, 0, 1, 0.5);
            gl.clear(gl.COLOR_BUFFER_BIT);
            results.push(readPixel(gl));
            gl.clearBufferfv(gl.COLOR, 0, [0, 0.5, 0, 1]);
            results.push(readPixel(gl));

            // Half of white and half of black
            gl.clearColor(0, 0, 0, 0);
            gl.clear(gl.COLOR_BUFFER_BIT);
            gl.enable(gl.BLEND);
            gl.blendFunc(gl.CONSTANT_ALPHA, gl.ONE_MINUS_CONSTANT_ALPHA);
            gl.blendColor(0, 0, 0, 0.5);
            draw(1, 1, 1, 1);
            gl.disable(gl.BLEND);

            // The masked components keep their bits
            for (let value = 0; value < 256; value++) {
                gl.disable(gl.SCISSOR_TEST);
                const texture = createTexture(gl, gl.TEXTURE_2D);
                gl.texImage2D(gl.TEXTURE_2D, 0, gl.SRGB8_ALPHA8, 1, 1, 0, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array([value, value, value, value]));
                gl.bindFramebuffer(gl.FRAMEBUFFER, gl.createFramebuffer());
                gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, texture, 0);
                gl.colorMask(false, false, false, true);
                gl.bindTexture(gl.TEXTURE_2D, null);
                gl.uniform4f(gl.getUniformLocation(program, 'color'), 1, 1, 1, 0);
                gl.drawArrays(gl.POINTS, 0, 1);
                gl.colorMask(true, true, true, true);
                if (readPixel(gl) !== `${value} ${value} ${value} 0`) results.push(value + ':' + readPixel(gl));
            }

            // blitFramebuffer() converts between the encodings
            const linear = createTarget(gl, gl.RGBA8);
            const blit = (read, draw, filter, ...source) => {
                gl.bindFramebuffer(gl.READ_FRAMEBUFFER, read);
                gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, draw);
                gl.blitFramebuffer(0, 0, ...source, 0, 0, 1, 1, gl.COLOR_BUFFER_BIT, filter);
                gl.bindFramebuffer(gl.READ_FRAMEBUFFER, draw);
                results.push(readPixel(gl));
            };
            gl.bindFramebuffer(gl.FRAMEBUFFER, target);
            draw(0.5, 0, 1, 0.5);
            blit(target, linear, gl.NEAREST, 1, 1);
            blit(linear, target, gl.NEAREST, 1, 1);
            const wide = createTarget(gl, gl.SRGB8_ALPHA8, 2, 1);
            gl.enable(gl.SCISSOR_TEST);
            gl.scissor(1, 0, 1, 1);
            gl.clearBufferfv(gl.COLOR, 0, [1, 1, 1, 1]);
            gl.disable(gl.SCISSOR_TEST);
            blit(wide, target, gl.LINEAR, 2, 1);
            blit(wide, linear, gl.LINEAR, 2, 1);
            document.title = [...results, gl.getError()].join();
            """);

        Assert.Equal("188 0 255 128,188 0 255 128,0 188 0 255,188 188 188 128,188 0 255 128,128 0 255 128,188 0 255 128,188 188 188 128,128 128 128 128,0", result);
    }

    [Fact]
    public void WebGL2_CopiesBetweenTheColorEncodings_AreInvalidOperations()
    {
        // https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 3.8.5
        var result = RunWebGL("""
            const gl = createContext('webgl2');
            const results = [];
            for (const source of [gl.RGBA8, gl.SRGB8_ALPHA8]) {
                createTarget(gl, source);
                gl.clearColor(0.5, 0.5, 0.5, 0.5);
                gl.clear(gl.COLOR_BUFFER_BIT);
                for (const format of [gl.RGBA8, gl.SRGB8_ALPHA8]) {
                    createTexture(gl, gl.TEXTURE_2D);
                    gl.copyTexImage2D(gl.TEXTURE_2D, 0, format, 0, 0, 1, 1, 0);
                    results.push(gl.getError());
                }
            }
            document.title = results.join();
            """);

        Assert.Equal("0,1282,1282,0", result);
    }

    [Fact]
    public void WebGL_FloatTextures_KeepTheirValues()
    {
        var result = RunWebGL("""
            const gl = createContext('webgl');
            gl.getExtension('OES_texture_float');
            const { HALF_FLOAT_OES } = gl.getExtension('OES_texture_half_float');
            const half = values => new Uint16Array(new Float16Array(values).buffer);
            const results = [];
            const draw = (expression, format, type, data) => {
                createProgram(gl, pointVertex, `precision highp float; uniform sampler2D s; void main() { vec4 t = texture2D(s, vec2(0.5)); gl_FragColor = ${expression}; }`);
                createTexture(gl, gl.TEXTURE_2D);
                gl.texImage2D(gl.TEXTURE_2D, 0, format, 1, 1, 0, format, type, data);
                gl.drawArrays(gl.POINTS, 0, 1);
                results.push(readPixel(gl));
                gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, 1, 1, format, type, type === gl.FLOAT ? new Float32Array(4) : new Uint16Array(4));
                results.push(gl.getError());
                gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, 1, 1, format, gl.UNSIGNED_BYTE, new Uint8Array(4));
                results.push(gl.getError());
            };
            draw('vec4(t.r * 0.25, t.g * -1.0, t.b, 1.0)', gl.RGBA, gl.FLOAT, new Float32Array([2, -1, 0.123456, 4]));
            draw('t * 0.25', gl.RGBA, HALF_FLOAT_OES, half([2, 3, 1, 4]));
            draw('vec4(t.rgb * 0.25, t.a)', gl.RGB, gl.FLOAT, new Float32Array([2, 3, 1]));
            for (const [type, convert] of [[gl.FLOAT, values => new Float32Array(values)], [HALF_FLOAT_OES, half]]) {
                draw('t * 0.25', gl.LUMINANCE, type, convert([2]));
                draw('t * 0.25', gl.LUMINANCE_ALPHA, type, convert([2, 3]));
                draw('t * 0.25', gl.ALPHA, type, convert([2]));
            }
            document.title = results.join();
            """);

        const string Luminances = "128 128 128 64,0,1282,128 128 128 191,0,1282,0 0 0 128,0,1282";
        Assert.Equal("128 255 31 255,0,1282,128 191 64 255,0,1282,128 191 64 255,0,1282," + Luminances + "," + Luminances, result);
    }

    [Fact]
    public void WebGL_FloatTextures_AreFilteredAndRenderedWithTheExtensions()
    {
        var result = RunWebGL("""
            const results = [];
            for (const isHalf of [false, true]) {
                const gl = createContext('webgl');
                gl.getExtension('OES_texture_float');
                const type = isHalf ? gl.getExtension('OES_texture_half_float').HALF_FLOAT_OES : gl.FLOAT;
                createProgram(gl, pointVertex, 'precision highp float; uniform sampler2D s; void main() { gl_FragColor = texture2D(s, vec2(0.5)) * 0.25; }');
                createTexture(gl, gl.TEXTURE_2D, gl.LINEAR);
                gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 2, 1, 0, gl.RGBA, type, isHalf ? new Uint16Array(new Float16Array([0, 0, 0, 0, 4, 4, 4, 4]).buffer) : new Float32Array([0, 0, 0, 0, 4, 4, 4, 4]));

                // Without the extension of the linear filtering, the texture is not complete
                gl.drawArrays(gl.POINTS, 0, 1);
                results.push(readPixel(gl));
                gl.getExtension(isHalf ? 'OES_texture_half_float_linear' : 'OES_texture_float_linear');
                gl.drawArrays(gl.POINTS, 0, 1);
                results.push(readPixel(gl));

                const status = format => {
                    const texture = createTexture(gl, gl.TEXTURE_2D);
                    gl.texImage2D(gl.TEXTURE_2D, 0, format, 1, 1, 0, format, type, null);
                    gl.bindFramebuffer(gl.FRAMEBUFFER, gl.createFramebuffer());
                    gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, texture, 0);
                    results.push(gl.checkFramebufferStatus(gl.FRAMEBUFFER) === gl.FRAMEBUFFER_COMPLETE);
                };

                // The extension of the textures enables the one of the render targets
                [gl.LUMINANCE, gl.LUMINANCE_ALPHA, gl.ALPHA, gl.RGBA].forEach(status);

                // The render target keeps the values out of [0, 1]
                gl.clearColor(3, -2, 0.5, 1);
                gl.clear(gl.COLOR_BUFFER_BIT);
                const pixel = new Float32Array(4);
                gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.FLOAT, pixel);
                results.push(Array.from(pixel).join(' '), gl.getError());
            }
            document.title = results.join();
            """);

        Assert.Equal("0 0 0 64,128 128 128 128,false,false,false,true,3 -2 0.5 1,0,0 0 0 64,128 128 128 128,false,false,false,true,3 -2 0.5 1,0", result);
    }

    /// <summary>Loads a page whose <c>draw</c> function makes the call to check, in a task: the limits of the script apply to it.</summary>
    private Document LoadWebGL(ScriptEngine engine, string script)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        return context.Navigate("https://example.com/", _ => "<canvas id=c width=8 height=8></canvas><script>" + WebGLHelpers + script + "</script>");
    }

    [Theory]
    [InlineData("arrays", 0)]
    [InlineData("arrays", 1)]
    [InlineData("arrays", 2)]
    [InlineData("arrays", 4)]
    [InlineData("arrays", 5)]
    [InlineData("arrays", 6)]
    [InlineData("instanced", 4)]
    [InlineData("elements", 4)]
    [InlineData("elements", 5)]
    public void WebGL2_TheMemoryOfADrawDoesNotGrowWithTheVertices(string method, uint mode)
    {
        const int Small = 3_000;
        const int Large = 300_000;
        var document = LoadWebGL(_engine, """
            const gl = document.getElementById('c').getContext('webgl2');
            createProgram(gl, `#version 300 es
                layout(location = 0) in float a; out vec4 v; flat out vec4 f;
                void main() {
                    int i = gl_VertexID % 97;
                    v = vec4(float(i) + a);
                    f = v;
                    gl_PointSize = 1.0;
                    // Some of the primitives are clipped
                    gl_Position = vec4(float(i % 7) * 0.4 - 1.3, float(i % 5) * 0.3 - 0.9, float(i % 3) - 1.1, 1.0);
                }`, '#version 300 es\nprecision mediump float; in vec4 v; flat in vec4 f; out vec4 o; void main() { o = v + f; }');
            const data = new Uint32Array(300000);
            for (let i = 0; i < data.length; i++) data[i] = i % 50000;
            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, gl.createBuffer());
            gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, data, gl.STATIC_DRAW);
            gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
            gl.bufferData(gl.ARRAY_BUFFER, new Float32Array(300000), gl.STATIC_DRAW);
            gl.enableVertexAttribArray(0);
            gl.vertexAttribPointer(0, 1, gl.FLOAT, false, 0, 0);
            """);
        var gl = (WebGL2RenderingContext)((HtmlCanvasElement)document.GetElementById("c")!).GetContext("webgl2")!;
        Assert.Empty(_errors);

        Measure(Small);
        var small = Measure(Small);
        var large = Measure(Large);
        Assert.Equal(0u, gl.GetError());
        Assert.True(large - small < 1_000_000, $"{small} bytes for {Small} vertices, {large} bytes for {Large} vertices");

        long Measure(int count)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            switch (method)
            {
                case "arrays":
                    gl.DrawArrays(mode, 0, count);
                    break;
                case "instanced":
                    gl.DrawArraysInstanced(mode, 0, 3, count / 3);
                    break;
                default:
                    gl.DrawElements(mode, count, WebGLConstants.UNSIGNED_INT, 0);
                    break;
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WebGL_TheTimeoutAndTheCancellationOfTheScriptStopADraw(bool cancel)
    {
        // Without limit, the draw needs hours: each of its 64,000 fragments runs a million iterations of 100 sines
        using var cancellation = new CancellationTokenSource();
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions
        {
            Timeout = cancel ? null : TimeSpan.FromMilliseconds(300),
            ConfigureEngine = options => options.CancellationToken = cancellation.Token,
        });
        var document = LoadWebGL(engine, """
            const gl = document.getElementById('c').getContext('webgl2');
            createProgram(gl, pointVertex2, fragment2('void main() { float a = 0.5; for (;;) { a = SUM; } o = vec4(a); }'.replace('SUM', Array(100).fill('sin(a)').join(' + '))));
            setTimeout(() => {
                document.title = 'started';
                try {
                    gl.drawArraysInstanced(gl.POINTS, 0, 1, 1000);
                } catch {
                }
                document.title = 'continued';
            });
            """);
        var gl = (WebGL2RenderingContext)((HtmlCanvasElement)document.GetElementById("c")!).GetContext("webgl2")!;
        gl.DrawBudget = long.MaxValue;
        if (cancel)
        {
            cancellation.CancelAfter(TimeSpan.FromMilliseconds(300));
        }

        try
        {
            _contexts.EventLoop.RunUntilIdle();
        }
        catch (JsTerminationException) when (cancel)
        {
        }

        Assert.Equal("started", document.Title);
        Assert.False(gl.IsContextLost());
    }

    [Fact]
    public void WebGL_TheWorkOfATriangleDependsOnItsPixels()
    {
        // The bounding box of each triangle is the canvas: 2,000 triangles would visit 33 billion pixels
        var document = LoadWebGL(_engine, """
            const canvas = document.getElementById('c');
            [canvas.width, canvas.height] = [4096, 4096];
            const gl = canvas.getContext('webgl2', { depth: false });
            createProgram(gl, `#version 300 es
                void main() {
                    float offset = float(gl_VertexID % 3) * 1e-5;
                    gl_Position = vec4(gl_VertexID % 3 == 1 ? vec2(0.99) : vec2(-0.99 + offset, -0.99), 0.0, 1.0);
                }`, fragment2('void main() { o = vec4(1.0); }'));
            """);
        Assert.Empty(_errors);
        var gl = (WebGL2RenderingContext)((HtmlCanvasElement)document.GetElementById("c")!).GetContext("webgl2")!;

        // Two units for each row of the triangle, and a few ones for its vertices
        gl.DrawBudget = 2_000 * ((4096 * 2) + 100);
        gl.DrawArrays(WebGLConstants.TRIANGLES, 0, 3 * 2_000);
        Assert.False(gl.IsContextLost());

        // The rows are work of the draw, even when no pixel is drawn
        gl.DrawBudget = 1_000 * 4096;
        gl.DrawArrays(WebGLConstants.TRIANGLES, 0, 3 * 2_000);
        Assert.True(gl.IsContextLost());
    }

    [Theory]
    [InlineData("gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer()); gl.bufferData(gl.ARRAY_BUFFER, 2 ** 30, gl.STATIC_DRAW);")]
    [InlineData("createTarget(gl, gl.RGBA4, 4096, 4096); gl.clear(gl.COLOR_BUFFER_BIT);")]
    [InlineData("""
        gl.bindFramebuffer(gl.FRAMEBUFFER, gl.createFramebuffer());
        gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, createTexture(gl, gl.TEXTURE_2D), 0);
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, 4096, 4096, 0, gl.RGBA, gl.UNSIGNED_BYTE, null);
        gl.clear(gl.COLOR_BUFFER_BIT);
        """)]
    [InlineData("createTexture(gl, gl.TEXTURE_2D); gl.texImage2D(gl.TEXTURE_2D, 0, gl.LUMINANCE, 4096, 4096, 0, gl.LUMINANCE, gl.UNSIGNED_BYTE, new Uint8Array(4096 * 4096));")]
    [InlineData("[canvas.width, canvas.height] = [4096, 4096];")]
    public void WebGL_AllocationsAboveTheMemoryLimitOfTheScript_AreRefused(string script)
    {
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { MemoryLimit = 32 * 1024 * 1024 });
        var before = GC.GetAllocatedBytesForCurrentThread();
        var document = LoadWebGL(engine, "const canvas = document.getElementById('c'); const gl = canvas.getContext('webgl'); document.title = 'started'; " + script + " document.title = 'continued';");
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal("started", document.Title);
        Assert.True(allocated < 40_000_000, $"{allocated} bytes");
    }

    [Fact]
    public void WebGL_Example()
    {
        #region WebPlatform_WebGL
        using var engine = new JavaScriptScriptEngine();
        using var context = new BrowsingContext(new BrowsingContextOptions { ScriptEngine = engine });
        var document = context.Navigate("https://example.com/", _ => """
            <canvas id="scene" width="64" height="64"></canvas>
            <script>
              const gl = document.getElementById('scene').getContext('webgl');
              gl.clearColor(0, 0.5, 1, 1);
              gl.clear(gl.COLOR_BUFFER_BIT);
            </script>
            """);
        context.EventLoop.RunUntilIdle();

        // The context created by the page, read from .NET
        var canvas = (HtmlCanvasElement)document.GetElementById("scene")!;
        var gl = (WebGLRenderingContext)canvas.GetContext("webgl")!;
        var pixel = new byte[4];
        gl.ReadPixels(0, 0, 1, 1, format: 0x1908 /* RGBA */, type: 0x1401 /* UNSIGNED_BYTE */, pixel);
        Assert.Equal([0, 128, 255, 255], pixel);
        #endregion
    }

    [Fact]
    public void WebGpu_Example()
    {
        #region WebPlatform_WebGpu
        using var engine = new JavaScriptScriptEngine();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            WebGpuBackend = new SoftwareWebGpuBackend { ShaderStepBudget = 10_000_000 },
        });
        var document = context.Navigate("https://example.com/", _ => """
            <script>
              (async () => {
                const device = await (await navigator.gpu.requestAdapter()).requestDevice();
                const module = device.createShaderModule({ code: `
                  @group(0) @binding(0) var<storage, read_write> values: array<u32>;

                  @compute @workgroup_size(4)
                  fn main(@builtin(global_invocation_id) id: vec3u) {
                    values[id.x] = id.x * id.x;
                  }` });
                const pipeline = device.createComputePipeline({ layout: 'auto', compute: { module } });
                const storage = device.createBuffer({ size: 16, usage: GPUBufferUsage.STORAGE | GPUBufferUsage.COPY_SRC });
                const result = device.createBuffer({ size: 16, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
                const encoder = device.createCommandEncoder();
                const pass = encoder.beginComputePass();
                pass.setPipeline(pipeline);
                pass.setBindGroup(0, device.createBindGroup({ layout: pipeline.getBindGroupLayout(0), entries: [{ binding: 0, resource: { buffer: storage } }] }));
                pass.dispatchWorkgroups(1);
                pass.end();
                encoder.copyBufferToBuffer(storage, 0, result, 0, 16);
                device.queue.submit([encoder.finish()]);
                await result.mapAsync(GPUMapMode.READ);
                document.title = new Uint32Array(result.getMappedRange()).join();
              })();
            </script>
            """);
        context.EventLoop.RunUntilIdle();

        Assert.Equal("0,1,4,9", document.Title);
        #endregion
    }
}
