using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

/// <summary>The images of the img elements (https://html.spec.whatwg.org/multipage/images.html).</summary>
public sealed class ImageElementTests : IDisposable
{
    // A 2x3 PNG (only the header is read)
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 2, 0, 0, 0, 3, 8, 6, 0, 0, 0];

    private static readonly byte[] RotatedJpeg = [0xFF, 0xD8, 0xFF, 0xE1, 0, 34, .. "Exif\0\0"u8, (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 1, 0, 0x12, 0x01, 3, 0, 1, 0, 0, 0, 8, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xC0, 0, 17, 8, 0, 2, 0, 3, 3];

    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly List<string> _requests = [];
    private readonly List<CancellationToken> _slowRequestTokens = [];
    private readonly List<WeakReference<byte[]>> _largeImages = [];
    private readonly ScriptEngine _engine = TestScriptEngines.Create();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    private Document Load(string html, ViewportOptions? viewport = null)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = new ImageLoader(this),
            Viewport = viewport,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => html);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        return document;
    }

    /// <summary>
    /// Serves a PNG for the URLs ending with .png (with the Content-DPR header of their <c>dpr</c> query parameter) and a text
    /// file for the other ones. The response of slow.png never comes, and an image whose name starts with "large" has 1 MiB.
    /// </summary>
    private sealed class ImageLoader(ImageElementTests test) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            test._requests.Add(request.Destination + " " + request.Url);
            if (request.Url.EndsWith("/slow.png", StringComparison.Ordinal))
            {
                test._slowRequestTokens.Add(cancellationToken);
                return new ValueTask<DocumentResource?>(new TaskCompletionSource<DocumentResource?>().Task);
            }

            // The encoded bytes of an SVG image are kept by the document without rendering backend too (and not by the HTTP cache)
            if (request.Url.Contains("/large", StringComparison.Ordinal))
            {
                var svg = new byte[1024 * 1024];
                svg.AsSpan().Fill((byte)' ');
                "<svg xmlns='http://www.w3.org/2000/svg' width='2' height='3'/>"u8.CopyTo(svg);
                test._largeImages.Add(new WeakReference<byte[]>(svg));
                return ValueTask.FromResult<DocumentResource?>(new DocumentResource(svg) { Headers = [new("Content-Type", "image/svg+xml"), new("Cache-Control", "no-store")] });
            }

            // A JPEG of 3x2 pixels whose EXIF orientation rotates it to 2x3, served by both origins; redirect.jpg redirects to
            // the one of its query string
            if (request.Url.EndsWith("/rotated.jpg", StringComparison.Ordinal) && !request.Url.Contains('?', StringComparison.Ordinal))
                return ValueTask.FromResult<DocumentResource?>(new DocumentResource(RotatedJpeg) { Headers = [new("Content-Type", "image/jpeg")] });

            if (request.Url.Contains("/redirect.jpg?", StringComparison.Ordinal))
                return ValueTask.FromResult<DocumentResource?>(new DocumentResource("") { StatusCode = 302, Headers = [new("Location", request.Url[(request.Url.IndexOf('?', StringComparison.Ordinal) + 1)..])] });

            var dpr = request.Url.IndexOf("?dpr=", StringComparison.Ordinal) is var index and >= 0 ? request.Url[(index + 5)..] : null;
            var resource = request.Url.Contains(".png", StringComparison.Ordinal)
                ? new DocumentResource(Png) { Headers = dpr is null ? [new("Content-Type", "image/png")] : [new("Content-Type", "image/png"), new("Content-DPR", dpr)] }
                : new DocumentResource("not an image") { Headers = [new("Content-Type", "text/plain")] };
            return ValueTask.FromResult<DocumentResource?>(resource);
        }
    }

    private static HtmlImageElement Image(Document document) => (HtmlImageElement)document.QuerySelector("img")!;

    // The source elements without sizes attribute use the one of the img element
    [Fact]
    public void Picture_SourceWithoutSizesUsesTheSizesOfTheImage()
    {
        var document = Load("<picture><source srcset='small.png 100w, large.png 400w'><img sizes=100px></picture>", new ViewportOptions { Width = 400, Height = 300 });
        Assert.Equal("https://example.com/small.png", Image(document).CurrentSrc);

        Image(document).SetAttribute("sizes", "400px");
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/large.png", Image(document).CurrentSrc);
    }

    [Fact]
    public void Src_IsFetchedAndLoaded()
    {
        var document = Load("<img src=a.png onload=\"document.title = 'load ' + this.complete\">");
        var image = Image(document);
        Assert.Equal("load true", document.Title);
        Assert.Equal("https://example.com/a.png", image.CurrentSrc);
        Assert.Equal((2u, 3u), (image.NaturalWidth, image.NaturalHeight));
        Assert.True(image.Complete);
        Assert.Equal(["Image https://example.com/a.png"], _requests);
    }

    [Fact]
    public void WindowStop_CancelsTheDownloadOfAnImage()
    {
        var document = Load("<img src=slow.png>");
        var token = Assert.Single(_slowRequestTokens);
        Assert.False(token.IsCancellationRequested);

        document.DefaultView!.Stop();
        _contexts.EventLoop.RunUntilIdle();
        Assert.True(token.IsCancellationRequested);
        Assert.False(Image(document).Complete);
    }

    [Theory]
    [InlineData("img.src = 'a.png'", "load a.png,document")]
    [InlineData("img.removeAttribute('src')", "document")]
    [InlineData("img.srcset = 'a.png 1x'", "load a.png,document")]
    [InlineData("img.src = ''", "error ,document")]
    public void UpdatingTheImageData_CancelsTheDownloadOfThePreviousImage(string script, string expectedEvents)
    {
        var document = Load("""
            <img src=slow.png>
            <script>
              const events = [];
              const img = document.querySelector('img');
              img.onload = img.onerror = e => events.push(e.type + ' ' + img.currentSrc.replace('https://example.com/', ''));
              onload = () => events.push('document');
            </script>
            """);
        var token = Assert.Single(_slowRequestTokens);
        Assert.False(token.IsCancellationRequested);

        TestScriptEngines.Evaluate(_engine, document.DefaultView!, script);
        _contexts.EventLoop.RunUntilIdle();
        Assert.True(token.IsCancellationRequested);
        Assert.Equal(expectedEvents, TestScriptEngines.Evaluate(_engine, document.DefaultView!, "events.join()"));
    }

    [Fact]
    public void UpdatingTheImageData_CancelsTheDownloadOfThePendingImage()
    {
        // The current image is kept until the pending one is loaded: only the last one is downloaded
        var document = Load("<img src=a.png>");
        var image = Image(document);
        image.Src = "slow.png";
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/a.png", image.CurrentSrc);

        image.Src = "b.png";
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/b.png", image.CurrentSrc);
        Assert.True(Assert.Single(_slowRequestTokens).IsCancellationRequested);
    }

    [Theory]
    [InlineData("<img src=a.png?dpr=0.5>", 4u, 6u)]
    [InlineData("<img src=a.png?dpr=2>", 1u, 2u)]
    [InlineData("<img srcset='a.png?dpr=0.5 2x'>", 4u, 6u)]
    [InlineData("<img src=a.png?dpr=0>", 2u, 3u)]
    [InlineData("<img src=a.png?dpr=-1>", 2u, 3u)]
    [InlineData("<img srcset='a.png?dpr=x 2x'>", 1u, 2u)]
    public void ContentDpr_DividesTheNaturalSize(string html, uint width, uint height)
    {
        // A valid Content-DPR header replaces the density of the srcset candidate; an invalid one is ignored
        var image = Image(Load(html));
        Assert.True(image.Complete);
        Assert.Equal((width, height), (image.NaturalWidth, image.NaturalHeight));
    }

    [Theory]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg'></svg>", 300u, 150u)]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' width='60' viewBox='0 0 600 200'></svg>", 60u, 20u)]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' height='1in'></svg>", 300u, 96u)]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 600 200'></svg>", 300u, 100u, 784u, 261u)]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' width='50%' height='-5'></svg>", 300u, 150u)]
    [InlineData("<svg xmlns='http://www.w3.org/2000/svg' width='0' viewBox='0 0 600 200'></svg>", 0u, 0u)]
    public void Svg_NaturalSizeUsesTheDefaultSizingAlgorithm(string svg, uint width, uint height, uint? renderedWidth = null, uint? renderedHeight = null)
    {
        var document = Load($"<img src=\"data:image/svg+xml,{svg}\">");
        var image = Image(document);
        Assert.True(image.Complete);
        Assert.Equal((width, height), (image.NaturalWidth, image.NaturalHeight));

        // The width and height are the rendered size: an image with only an aspect ratio fills its containing block (the body,
        // 784px wide in a 800px wide viewport)
        Assert.Equal((renderedWidth ?? width, renderedHeight ?? height), (image.Width, image.Height));
    }

    [Fact]
    public void WidthAndHeight_AreTheRenderedSize()
    {
        // The rendered size of the content box (the width attribute maps to the width property, the natural aspect ratio gives
        // the height); a broken image without alt attribute renders a 16x16 icon
        var document = Load("<img id=a src=a.png><img id=b src=a.png width=10><img id=c src=a.txt height=4><img id=d src=a.png width=10 hidden>");
        Assert.Equal((2u, 3u), Size("a"));
        Assert.Equal((10u, 15u), Size("b"));
        Assert.Equal((16u, 4u), Size("c"));

        // Not rendered: the natural size replaced by the attributes
        Assert.Equal((10u, 3u), Size("d"));

        (uint, uint) Size(string id)
        {
            var image = (HtmlImageElement)document.GetElementById(id)!;
            return (image.Width, image.Height);
        }
    }

    [Fact]
    public void ImageOrientationNone_DoesNotApplyToTheImagesRedirectedToAnotherOrigin()
    {
        // "image-orientation: none" applies to the CORS-same-origin images only: the response of a request redirected to
        // another origin is opaque, whatever the URL of the request
        var document = Load("""
            <style>img { image-orientation: none }</style>
            <img id=a src=rotated.jpg><img id=b src="redirect.jpg?https://example.com/rotated.jpg"><img id=c src="redirect.jpg?https://other.example/rotated.jpg">
            """);
        Assert.Equal((3u, 2u), Size("a"));
        Assert.Equal((3u, 2u), Size("b"));
        Assert.Equal((2u, 3u), Size("c"));

        (uint, uint) Size(string id)
        {
            var image = (HtmlImageElement)document.GetElementById(id)!;
            return (image.Width, image.Height);
        }
    }

    [Fact]
    public void NotAnImage_FiresError()
    {
        var document = Load("<img src=a.txt onerror=\"document.title = 'error ' + this.complete\">");
        Assert.Equal("error true", document.Title);
        Assert.Equal("https://example.com/a.txt", Image(document).CurrentSrc);
        Assert.Equal(0u, Image(document).NaturalWidth);
    }

    [Fact]
    public void EmptySrc_FiresError()
    {
        var document = Load("<img src='' onerror=\"document.title = 'error'\"><img id=nosrc>");
        Assert.Equal("error", document.Title);
        Assert.Equal("", Image(document).CurrentSrc);
        Assert.True(((HtmlImageElement)document.GetElementById("nosrc")!).Complete);
        Assert.Empty(_requests);
    }

    [Fact]
    public void Srcset_SelectsTheDensity()
    {
        var document = Load("<img srcset='a.png 1x, b.png 2x'>", new ViewportOptions { DevicePixelRatio = 2 });
        var image = Image(document);
        Assert.Equal("https://example.com/b.png", image.CurrentSrc);

        // The natural size is divided by the density
        Assert.Equal(1u, image.NaturalWidth);
    }

    [Theory]
    [InlineData("2", "https://example.com/b.png")]
    [InlineData("0.5", "https://example.com/c.png")]
    public void Srcset_UsesTheDevicePixelRatioOfTheDocument(string zoom, string expected)
    {
        // The device pixel ratio of the document of an iframe includes the zoom of the iframe
        var document = Load($"<iframe style='zoom: {zoom}' srcdoc=\"<img srcset='c.png 0.5x, a.png 1x, b.png 2x'>\"></iframe>");
        var iframe = (HtmlIFrameElement)document.QuerySelector("iframe")!;
        Assert.Equal(expected, Image(iframe.ContentDocument!).CurrentSrc);
    }

    [Fact]
    public void Srcset_ReactsToAChangeOfTheZoomOfTheIframe()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var context = _contexts.Create(new BrowsingContextOptions { DocumentLoader = new ImageLoader(this), TimeProvider = clock });
        var document = context.Navigate("https://example.com/", _ => "<iframe srcdoc=\"<img srcset='a.png 1x, b.png 2x'>\"></iframe>");
        _contexts.EventLoop.RunUntilIdle();
        var iframe = (HtmlIFrameElement)document.QuerySelector("iframe")!;
        var image = Image(iframe.ContentDocument!);
        Assert.Equal("https://example.com/a.png", image.CurrentSrc);

        // The environment of the nested document is checked at the next rendering opportunity
        iframe.Style.SetProperty("zoom", "2");
        _contexts.EventLoop.RunUntilIdle();
        clock.Advance(TimeSpan.FromMilliseconds(17));
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/b.png", image.CurrentSrc);
    }

    [Theory]
    [InlineData("a.png .5x", "https://example.com/a.png")]
    [InlineData("a.png .5e1x", "https://example.com/a.png")]
    [InlineData("a.png -0x", "https://example.com/a.png")]
    [InlineData("a.png 5.x", "")]
    [InlineData("a.png -.x", "")]
    [InlineData("a.png 1.e1x", "")]
    [InlineData("a.png +1x", "")]
    public void Srcset_DensityIsAValidFloatingPointNumber(string srcset, string expected)
    {
        var document = Load($"<img srcset='{srcset}'>");
        Assert.Equal(expected, Image(document).CurrentSrc);
    }

    [Fact]
    public void Srcset_WidthDescriptorsUseTheSizes()
    {
        var document = Load("<img srcset='small.png 100w, large.png 400w' sizes='(max-width: 500px) 100px, 400px'>", new ViewportOptions { Width = 400 });
        Assert.Equal("https://example.com/small.png", Image(document).CurrentSrc);

        document = Load("<img srcset='small.png 100w, large.png 400w' sizes='(max-width: 500px) 100px, 400px'>", new ViewportOptions { Width = 800 });
        Assert.Equal("https://example.com/large.png", Image(document).CurrentSrc);
    }

    [Theory]
    [InlineData("(max-width: 500px) 100px, 400px", "small")]
    [InlineData("not print 100px, 400px", "large")]
    [InlineData("print 100px, 400px", "large")]
    [InlineData("not (min-width: 1000px) 100px, 400px", "small")]
    [InlineData("calc(1px / 0), 100px", "small")]
    [InlineData("calc(-1px / 0), 100px", "small")]
    [InlineData("calc(-1px), 400px", "small")]
    public void Sizes_SourceSizeHasAMediaCondition(string sizes, string expected)
    {
        var document = Load($"<img srcset='small.png 100w, large.png 400w' sizes='{sizes}'>", new ViewportOptions { Width = 400 });
        Assert.Equal($"https://example.com/{expected}.png", Image(document).CurrentSrc);
    }

    [Theory]
    [InlineData("", "small")]
    [InlineData("sizes='400px'", "large")]
    public void Picture_SourceWithoutSizesUsesTheAutoSizesOfTheImage(string sourceSizes, string expected)
    {
        var document = Load($"<picture><source srcset='small.png 100w, large.png 400w' {sourceSizes}><img loading=lazy sizes=auto width=100></picture>", new ViewportOptions { Width = 400 });
        Assert.Equal($"https://example.com/{expected}.png", Image(document).CurrentSrc);
    }

    [Fact]
    public void Picture_SelectsTheFirstMatchingSource()
    {
        var document = Load("""
            <picture>
              <source srcset="print.png" media="print">
              <source srcset="webp.png" type="image/x-unknown">
              <source srcset="screen.png" media="screen">
              <img src="fallback.png">
            </picture>
            """);
        Assert.Equal("https://example.com/screen.png", Image(document).CurrentSrc);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("image/png")]
    public void Picture_SourceWithAnEmptyTypeIsSelected(string type)
    {
        var document = Load($"<picture><source srcset=source.png type='{type}'><img src=fallback.png></picture>");
        Assert.Equal("https://example.com/source.png", Image(document).CurrentSrc);
    }

    [Fact]
    public void InsertingAPicture_DoesNotUpdateItsImages()
    {
        var document = Load("<div></div><picture><source srcset=source.png><img src=fallback.png></picture>");
        var picture = document.QuerySelector("picture")!;
        document.QuerySelector("div")!.AppendChild(picture);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["Image https://example.com/source.png"], _requests);

        // Inserting an img or a source element into a picture element updates the image data
        var image = Image(document);
        picture.AppendChild(image);
        picture.InsertBefore(document.CreateElement("source"), image);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["Image https://example.com/source.png", "Image https://example.com/source.png"], _requests);
    }

    [Fact]
    public void Picture_ImageOutsideTheDocumentReactsToEnvironmentChanges()
    {
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var context = _contexts.Create(new BrowsingContextOptions
        {
            DocumentLoader = new ImageLoader(this),
            TimeProvider = clock,
            Viewport = new ViewportOptions { Width = 800 },
        });
        var document = context.Navigate("https://example.com/", _ => "<p>");
        var picture = document.CreateElement("picture");
        var source = document.CreateElement("source");
        source.SetAttribute("media", "(min-width: 600px)");
        source.SetAttribute("srcset", "wide.png");
        picture.AppendChild(source);
        var image = (HtmlImageElement)document.CreateElement("img");
        image.Src = "narrow.png";
        picture.AppendChild(image);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/wide.png", image.CurrentSrc);

        // The environment is checked at the next rendering opportunity
        context.Viewport = new ViewportOptions { Width = 400 };
        _contexts.EventLoop.RunUntilIdle();
        clock.Advance(TimeSpan.FromMilliseconds(17));
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/narrow.png", image.CurrentSrc);
    }

    [Theory]
    [InlineData("<img srcset=''>")]
    [InlineData("<picture><img></picture>")]
    public void NoSource_DoesNotFireErrorWithoutSrc(string html)
    {
        var document = Load(html.Replace("<img", "<img onerror=\"document.title = 'error'\"", StringComparison.Ordinal));
        Assert.Equal("", document.Title);
        Assert.Equal("", Image(document).CurrentSrc);
    }

    [Fact]
    public void ChangingSrc_UpdatesTheImageData()
    {
        var document = Load("<img src=a.png>");
        var image = Image(document);
        image.Src = "b.png";
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/b.png", image.CurrentSrc);
    }

    [Fact]
    public void DataUrl_TheNaturalSizeIsKnownAtOnce_AndTheLoadEventIsFiredByATask()
    {
        const string Url = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVR4nGMAAQAABQABDQottAAAAABJRU5ErkJggg==";
        var document = Load("<div id=d></div>");
        var events = new List<string>();
        document.GetElementById("d")!.InnerHtml = $"<img id=a src='{Url}' style='padding: 1px'><img id=lazy loading=lazy src='{Url}#lazy'><img id=broken src='data:image/png,x'>";
        var image = (HtmlImageElement)document.GetElementById("a")!;
        image.AddEventListener("load", _ => events.Add("load"));
        Assert.Equal(1u, image.NaturalWidth);
        Assert.Equal(3, image.OffsetWidth);
        Assert.Equal(0u, ((HtmlImageElement)document.GetElementById("lazy")!).NaturalWidth);
        Assert.Equal(0u, ((HtmlImageElement)document.GetElementById("broken")!).NaturalWidth);
        Assert.Empty(events);

        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["load"], events);
        Assert.Equal(Url, image.CurrentSrc);
    }

    [Fact]
    public void DataUrl_TheContentSecurityPolicyIsChecked()
    {
        var document = Load($"<meta http-equiv=Content-Security-Policy content=\"img-src 'none'\"><img id=a src='data:image/svg+xml,<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"5\" height=\"5\"/>'>");
        Assert.Equal(0u, ((HtmlImageElement)document.GetElementById("a")!).NaturalWidth);
    }

    [Fact]
    public void DataUrl_IsLoaded()
    {
        var document = Load("<img onload=\"document.title = this.naturalWidth\" src='data:image/svg+xml,<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"20\" height=\"10\"/>'>");
        Assert.Equal("20", document.Title);
    }

    [Fact]
    public void Script_ImageConstructorAndDecode()
    {
        var document = Load("""
            <script>
              const image = new Image(5, 6);
              const results = [image.width, image.height, image.localName];
              image.src = 'a.png';
              image.decode().then(() => {
                results.push('decoded', image.naturalWidth);
                return new Image().decode();
              }).catch(e => {
                results.push(e.name);
                document.title = results.join();
              });
            </script>
            """);
        Assert.Equal("5,6,img,decoded,2,EncodingError", document.Title);
    }

    [Fact]
    public void Decode_IsRejectedWhenTheCurrentRequestChanges()
    {
        var document = Load("""
            <script>
              const image = new Image();
              image.src = 'a.png';
              const first = image.decode();
              image.src = 'b.png';
              const second = image.decode();
              Promise.allSettled([first, second]).then(results => document.title = results.map(r => r.status === 'rejected' ? r.reason.name : r.status).join());
            </script>
            """);
        Assert.Equal("EncodingError,fulfilled", document.Title);
    }

    [Fact]
    public void Decode_SvgImageElement()
    {
        var document = Load("""
            <script>
              function create(href) {
                const image = document.createElementNS('http://www.w3.org/2000/svg', 'image');
                if (href) image.setAttribute('href', href);
                return image;
              }

              const image = create('a.png');
              const first = image.decode();
              image.setAttribute('href', 'b.png');
              const second = image.decode();
              const third = second.then(() => image.decode());
              Promise.allSettled([first, second, third, create(null).decode(), create('data:image/png;base64,AAAA').decode()])
                .then(results => document.title = results.map(r => r.status === 'rejected' ? r.reason.name : r.status).join());
            </script>
            """);
        Assert.Equal("EncodingError,fulfilled,fulfilled,EncodingError,EncodingError", document.Title);
    }

    [Fact]
    public void Decode_IsRejectedInADocumentThatIsNotFullyActive()
    {
        var document = Load("""
            <script>
              const image = document.createElement('img');
              image.src = 'a.png';
              const promise = image.decode();
              document.implementation.createHTMLDocument().body.appendChild(image);
              promise.catch(e => document.title = e.name);
            </script>
            """);
        Assert.Equal("EncodingError", document.Title);
    }

    [Fact]
    public void Complete_IsFalseUntilTheImageDataIsUpdated()
    {
        var document = Load("<img src=a.png>");
        var image = Image(document);
        Assert.True(image.Complete);
        image.Src = "b.png";
        Assert.False(image.Complete);
        _contexts.EventLoop.RunUntilIdle();
        Assert.True(image.Complete);
    }

    [Fact]
    public void AvailableImage_IsUsedSynchronously()
    {
        var document = Load("<img src=a.png><img id=second>");
        var image = (HtmlImageElement)document.GetElementById("second")!;
        image.Src = "a.png";

        // The image of the list of available images is not fetched again, and its dimensions are available at once
        Assert.True(image.Complete);
        Assert.Equal(2u, image.NaturalWidth);
        Assert.Equal("", image.CurrentSrc);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("https://example.com/a.png", image.CurrentSrc);
        Assert.Equal(["Image https://example.com/a.png"], _requests);
    }

    [Fact]
    public void AvailableImages_DoNotKeepAllTheLoadedImagesInMemory()
    {
        const int Count = 60;
        var document = Load("<img id=first><img id=second>");
        var first = (HtmlImageElement)document.GetElementById("first")!;
        var second = (HtmlImageElement)document.GetElementById("second")!;
        first.Src = "large0.svg";
        for (var i = 1; i <= Count; i++)
        {
            second.Src = $"large{i}.svg";
            _contexts.EventLoop.RunUntilIdle();
            Assert.True(second.Complete);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.Equal(Count + 1, _largeImages.Count);
        Assert.InRange(_largeImages.Count(image => image.TryGetTarget(out _)), 10, 20);

        // The images that are displayed and the last ones are available synchronously; the other ones are fetched again
        _requests.Clear();
        AssertIsAvailable("large0.svg", expected: true);
        AssertIsAvailable($"large{Count - 5}.svg", expected: true);
        Assert.Empty(_requests);
        AssertIsAvailable("large1.svg", expected: false);
        GC.KeepAlive(document);

        void AssertIsAvailable(string src, bool expected)
        {
            var image = (HtmlImageElement)document.CreateElement("img");
            image.Src = src;
            Assert.Equal(expected, image.Complete);
            Assert.Equal(expected ? 2u : 0u, image.NaturalWidth);
        }
    }

    [Fact]
    public void AvailableImages_DoNotKeepTheDecodedPixelsOfTheImagesThatAreNotDisplayed()
    {
        var document = Load("<img src=large.svg>");
        var image = Image(document);
        var paintImage = GetPaintImage(image);
        image.RemoveAttribute("src");
        _contexts.EventLoop.RunUntilIdle();
        GC.Collect();
        Assert.False(paintImage.TryGetTarget(out _));

        // The encoded image is still available
        image.Src = "large.svg";
        Assert.True(image.Complete);
        Assert.Single(_requests);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference<PaintImage> GetPaintImage(HtmlImageElement image) => new(image.GetPaintImage()!);
    }

    [Fact]
    public void AvailableImages_ABlobUrlIsRemovedWhenItIsRevoked()
    {
        var document = Load("""
            <img onload="step()">
            <script>
              const svg = "<svg xmlns='http://www.w3.org/2000/svg' width='2' height='3'/>";
              const url = URL.createObjectURL(new Blob([svg], { type: 'image/svg+xml' }));
              const results = [];
              function isAvailable(suffix) {
                const image = new Image();
                image.src = url + suffix;
                return image.complete && image.naturalWidth === 2;
              }
              function step() {
                results.push(isAvailable(''));
                URL.revokeObjectURL(url);
                results.push(isAvailable(''), document.images[0].naturalWidth);
                const image = new Image();
                image.onerror = () => document.title = results + ',error';
                image.src = url;
              }
              document.images[0].src = url;
            </script>
            """);
        Assert.Equal("true,false,2,error", document.Title);
    }

    [Fact]
    public void RemovingSrc_ClearsTheImageAtOnce()
    {
        var document = Load("<img src=a.png onerror=\"document.title = 'error'\">");
        var image = Image(document);
        Assert.Equal(2u, image.Width);
        image.RemoveAttribute("src");
        Assert.Equal((0u, ""), (image.Width, image.CurrentSrc));
        Assert.True(image.Complete);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("", document.Title);
    }

    [Fact]
    public void Decode_PictureWithoutSource()
    {
        var document = Load("""
            <script>
              var picture = document.createElement("picture");
              var source = document.createElement("source");
              var img = document.createElement("img");
              picture.appendChild(source);
              picture.appendChild(img);
              img.decode().then(() => document.title = 'resolved', e => document.title = e.name);
            </script>
            """);
        Assert.Equal("EncodingError", document.Title);
    }

    [Fact]
    public void Images_DelayTheLoadEvent()
    {
        var document = Load("<body onload=\"document.title = document.querySelector('img').complete\"><img src=a.png>");
        Assert.Equal("true", document.Title);
    }

    [Fact]
    public void DocumentWithoutBrowsingContext_DoesNotFetch()
    {
        var document = new HtmlDocumentParser().Parse("<img src=a.png>");
        Assert.Equal("", Image(document).CurrentSrc);
        Assert.False(Image(document).Complete);
    }
}
