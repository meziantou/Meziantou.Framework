using System.Buffers.Binary;
using System.IO.Compression;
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
