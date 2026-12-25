using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css;

/// <summary>
/// The resources fetched by the rendering of a document (https://drafts.csswg.org/css-values-4/#fetch-an-external-resource):
/// the images of the computed styles and the font faces, and their resource timing (https://w3c.github.io/resource-timing/).
/// </summary>
public sealed class CssResourceFetchingTests : IDisposable
{
    private const string BaseUrl = "https://example.com/dir/page.html";
    private static readonly byte[] FontData = TestFonts.Ahem;

    // A transparent GIF of 1x1 pixel
    private static readonly byte[] GifData = Convert.FromBase64String("R0lGODlhAQABAIAAAP///wAAACH5BAEAAAAALAAAAAABAAEAAAICRAEAOw==");

    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly Loader _loader = new();

    public void Dispose() => _contexts.Dispose();

    private Document Load(string html)
    {
        var context = _contexts.Create(new BrowsingContextOptions { DocumentLoader = _loader, TimeProvider = _clock });
        var document = context.Navigate(BaseUrl, _ => html);
        RenderFrame();
        return document;
    }

    /// <summary>Runs the tasks, then the next rendering opportunity.</summary>
    private void RenderFrame()
    {
        _contexts.EventLoop.RunUntilIdle();
        _clock.Advance(TimeSpan.FromMilliseconds(17));
        _contexts.EventLoop.RunUntilIdle();
    }

    private sealed class Loader : DocumentLoader
    {
        public List<DocumentRequest> Requests { get; } = [];

        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            DocumentResource? resource = request.Url switch
            {
                "https://example.com/dir/redirect.css" => new DocumentResource(ReadOnlyMemory<byte>.Empty) { StatusCode = 302, Headers = [new("Location", "https://example.com/other/redirected.css")] },
                "https://example.com/other/redirected.css" => DocumentResource.Create("@import 'b.css'; #target { background-image: url(a.png) }", "text/css"),
                "https://other.example/policy.css" => new DocumentResource("@import 'b.css'; #target { background-image: url(a.png); font-family: A } @font-face { font-family: A; src: url(a.woff) }")
                {
                    Headers = [new("Content-Type", "text/css"), new("Referrer-Policy", "unsafe-url")],
                },
                _ when request.Url.EndsWith(".css", StringComparison.Ordinal) => DocumentResource.Create("#target { color: green }", "text/css"),
                _ when request.Url.EndsWith(".png", StringComparison.Ordinal) => DocumentResource.Create(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, "image/png"),
                "https://example.com/dir/a.gif" => DocumentResource.Create(GifData, "image/gif"),
                _ when request.Url.EndsWith(".woff", StringComparison.Ordinal) => new DocumentResource(FontData),
                _ when request.Url.EndsWith(".icc", StringComparison.Ordinal) => new DocumentResource(CreateIdentityColorProfile()),
                _ => null,
            };

            return ValueTask.FromResult(resource);
        }
    }

    /// <summary>
    /// Creates an ICC profile (version 2, RGB display) whose colorants are the axes of CIEXYZ and whose tone curves are the
    /// identity: the components of a color are its CIEXYZ coordinates.
    /// </summary>
    private static byte[] CreateIdentityColorProfile()
    {
        // Header, tag table of 6 entries, 3 XYZType colorants, then a curveType of one entry (a gamma of 1.0) shared by the
        // three tone curves
        const int TableOffset = 128;
        const int DataOffset = TableOffset + 4 + (6 * 12);
        var data = new byte[DataOffset + (3 * 20) + 14];
        var span = data.AsSpan();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(span, (uint)data.Length);
        span[8] = 2;
        "mntr"u8.CopyTo(span[12..]);
        "RGB "u8.CopyTo(span[16..]);
        "XYZ "u8.CopyTo(span[20..]);
        "acsp"u8.CopyTo(span[36..]);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(span[TableOffset..], 6);
        string[] signatures = ["rXYZ", "gXYZ", "bXYZ", "rTRC", "gTRC", "bTRC"];
        var curveOffset = DataOffset + (3 * 20);
        for (var i = 0; i < signatures.Length; i++)
        {
            var entry = span[(TableOffset + 4 + (i * 12))..];
            Encoding.ASCII.GetBytes(signatures[i], entry);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(entry[4..], (uint)(i < 3 ? DataOffset + (i * 20) : curveOffset));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(entry[8..], i < 3 ? 20u : 14u);
        }

        for (var i = 0; i < 3; i++)
        {
            var colorant = span[(DataOffset + (i * 20))..];
            "XYZ "u8.CopyTo(colorant);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(colorant[(8 + (i * 4))..], 0x10000);
        }

        "curv"u8.CopyTo(span[curveOffset..]);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(span[(curveOffset + 8)..], 1);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(span[(curveOffset + 12)..], 0x100);
        return data;
    }

    [Fact]
    public void ColorProfile_ConvertsTheColorsOfItsCustomColorSpace()
    {
        var document = Load("<style>@color-profile --identity { src: url(identity.icc) } #target { color: color(--identity 0.6 0.2 0.1) } #other { color: color(--unknown 0.6 0.2 0.1) }</style><p id=target>a</p><p id=other>b</p>");
        RenderFrame();

        var request = GetRequest("https://example.com/dir/identity.icc");
        Assert.Equal(RequestDestination.Empty, request.Destination);
        var rule = Assert.IsType<CssColorProfileRule>(Assert.IsType<CssStyleSheet>(document.StyleSheets[0]).CssRules[0]);
        Assert.Equal("--identity", rule.Name);
        Assert.Equal("url(\"identity.icc\")", rule.Src);

        // The components of the identity profile are the CIEXYZ coordinates; a color space without profile is kept as specified
        var window = document.DefaultView!;
        Assert.Equal("color(xyz-d50 0.6 0.2 0.1)", window.GetComputedStyle(document.GetElementById("target")!, null).GetPropertyValue("color"));
        Assert.Equal("color(--unknown 0.6 0.2 0.1)", window.GetComputedStyle(document.GetElementById("other")!, null).GetPropertyValue("color"));
    }

    private DocumentRequest GetRequest(string url) => Assert.Single(_loader.Requests, request => request.Url == url);

    [Fact]
    public void BackgroundImage_IsFetchedWithTheNoCorsMode()
    {
        var document = Load("<div id=target style=\"background: url(a.png)\"></div>");

        var request = GetRequest("https://example.com/dir/a.png");
        Assert.Equal(RequestDestination.Image, request.Destination);
        Assert.Equal(RequestMode.NoCors, request.Mode);
        Assert.Equal("https://example.com", request.Origin);
        Assert.Same(document.GetElementById("target"), request.Initiator);
    }

    [Theory]
    [InlineData("shape-outside")]
    [InlineData("mask-image")]
    public void ShapeAndMaskImages_AreFetchedWithTheCorsMode(string property)
    {
        Load($"<style>#target {{ {property}: url(\"a.png\") }}</style><div id=target></div>");

        Assert.Equal(RequestMode.Cors, GetRequest("https://example.com/dir/a.png").Mode);
    }

    [Fact]
    public void BackgroundAttribute_IsFetched()
    {
        Load("<body background=a.png>");

        Assert.Equal(RequestMode.NoCors, GetRequest("https://example.com/dir/a.png").Mode);
    }

    [Fact]
    public void Images_AreFetchedOnce()
    {
        Load("<style>div { background-image: url(a.png), url(b.png) }</style><div></div><div></div><p style=\"list-style-image: url(a.png)\">");

        Assert.Equal(["https://example.com/dir/a.png", "https://example.com/dir/b.png"], _loader.Requests.Select(request => request.Url));
    }

    [Fact]
    public void ImagesOfElementsThatAreNotRendered_AreNotFetched()
    {
        Load("<div hidden><p style=\"background: url(a.png)\"></p></div><template><p style=\"background: url(b.png)\"></p></template><p style=\"background: url(#mask)\">");

        Assert.Empty(_loader.Requests);
    }

    [Fact]
    public void ImagesOfPseudoElements_AreFetched()
    {
        Load("<style>p::before { content: url(a.png) } p::after { background-image: url(b.png) } p::marker { content: url(c.png) }</style><p>");

        Assert.Equal(["https://example.com/dir/a.png"], _loader.Requests.Select(request => request.Url));
    }

    [Fact]
    public void ImageSet_FetchesTheFirstImage()
    {
        Load("<p style=\"background-image: image-set('a.png' 1x, 'b.png' 2x)\">");

        Assert.Equal(["https://example.com/dir/a.png"], _loader.Requests.Select(request => request.Url));
    }

    [Fact]
    public void ImageOfAnInsertedElement_IsFetchedAtTheNextRenderingOpportunity()
    {
        var document = Load("<body>");
        var element = (HtmlElement)document.CreateElement("div");
        element.Style.SetProperty("background-image", "url(a.png)");
        document.Body!.AppendChild(element);
        Assert.Empty(_loader.Requests);

        RenderFrame();
        GetRequest("https://example.com/dir/a.png");
    }

    [Fact]
    public void FontFaceUsedByAnInsertedElement_IsFetchedWithTheCorsMode()
    {
        var document = Load("<body>");
        var style = document.CreateElement("style");
        style.TextContent = "@font-face { font-family: A; src: url(a.woff) }";
        document.Head!.AppendChild(style);
        var element = (HtmlElement)document.CreateElement("p");
        element.TextContent = "text";
        element.Style.SetProperty("font-family", "A");
        document.Body!.AppendChild(element);

        RenderFrame();
        var request = GetRequest("https://example.com/dir/a.woff");
        Assert.Equal(RequestDestination.Font, request.Destination);
        Assert.Equal(RequestMode.Cors, request.Mode);
        Assert.Equal(FontFaceLoadStatus.Loaded, document.Fonts.Single().Status);
    }

    [Fact]
    public void Import_IsFetchedWithTheNoCorsMode()
    {
        Load("<style>@import 'a.css';</style>");

        var request = GetRequest("https://example.com/dir/a.css");
        Assert.Equal(RequestMode.NoCors, request.Mode);
        Assert.Equal("https://example.com", request.Origin);
    }

    [Theory]
    [InlineData("link", "<link rel=stylesheet href=redirect.css>")]
    [InlineData("import", "<style>@import 'redirect.css';</style>")]
    [InlineData("header", "")]
    [InlineData("processing instruction", "<?xml-stylesheet href='redirect.css' type='text/css'?>")]
    public void RedirectedStyleSheet_HrefIsTheRequestedUrlAndTheUrlsAreResolvedAgainstTheResponseUrl(string source, string html)
    {
        // https://drafts.csswg.org/cssom/#dom-stylesheet-href: the location is "the absolute-URL string of the first request"
        var context = _contexts.Create(new BrowsingContextOptions { DocumentLoader = _loader, TimeProvider = _clock });
        var document = context.Navigate(BaseUrl, _ => source switch
        {
            "header" => new DocumentResource("<div id=target>text</div>") { Headers = [new("Content-Type", "text/html"), new("Link", "<redirect.css>; rel=stylesheet")] },
            "processing instruction" => new DocumentResource(html + "<html xmlns='http://www.w3.org/1999/xhtml'><div id='target'>text</div></html>") { Headers = [new("Content-Type", "application/xhtml+xml")] },
            _ => new DocumentResource(html + "<div id=target>text</div>") { Headers = [new("Content-Type", "text/html")] },
        });
        RenderFrame();
        RenderFrame();

        var sheet = Assert.Single(document.StyleSheets);
        if (source == "import")
        {
            sheet = ((CssImportRule)sheet.CssRules[0]!).StyleSheet!;
        }

        Assert.Equal("https://example.com/dir/redirect.css", sheet.Href);
        Assert.Equal("url(\"https://example.com/other/a.png\")", document.DefaultView!.GetComputedStyle(document.QuerySelector("#target")!).BackgroundImage);
        Assert.Contains("https://example.com/other/a.png", _loader.Requests.Select(request => request.Url));
        Assert.Contains("https://example.com/other/b.css", _loader.Requests.Select(request => request.Url));
        Assert.Equal("https://example.com/other/redirected.css", GetRequest("https://example.com/other/b.css").Referrer);
    }

    [Fact]
    public void ResourcesOfAFetchedStyleSheet_AreRequestedWithTheReferrerAndThePolicyOfTheStyleSheet()
    {
        Load("<meta name=referrer content=no-referrer><link rel=stylesheet href='https://other.example/policy.css'><div id=target>text</div><img src=page.png>");
        RenderFrame();

        foreach (var url in new[] { "https://other.example/b.css", "https://other.example/a.png", "https://other.example/a.woff" })
        {
            var request = GetRequest(url);
            Assert.Equal("https://other.example/policy.css", request.Referrer);
            Assert.Equal("unsafe-url", request.ReferrerPolicy);
        }

        var documentRequest = GetRequest("https://example.com/dir/page.png");
        Assert.Null(documentRequest.Referrer);
        Assert.Equal("no-referrer", documentRequest.ReferrerPolicy);
    }

    [Fact]
    public void ImagesOfChangedElements_AreFetchedWithoutExaminingTheOtherElements()
    {
        const int Count = 500;
        var document = Load("<!DOCTYPE html><style>b { background-image: url(a.gif) } .c { background-image: url(c.gif) } .d::before { content: url(d.gif) } .e::first-letter { background-image: url(e.gif) } .h { display: none }</style><b></b><div id=t>text</div><div id=h class=h><p class=hidden>x</p></div>"
            + string.Concat(Enumerable.Repeat("<p>x</p>", Count)));
        var changes = document.GetStyleEngine().ResourceChanges;
        var paragraphs = document.QuerySelectorAll("body > p").Cast<Element>().ToArray();
        Assert.Equal([BaseUrl[..^9] + "a.gif"], GetImages());

        // The change of a text does not change the styles
        for (var i = 0; i < 3; i++)
        {
            var examined = changes.ExaminedElementCount;
            ((Text)document.GetElementById("t")!.FirstChild!).Data = "text " + i;
            RenderFrame();
            Assert.True(changes.ExaminedElementCount - examined < 10, $"{changes.ExaminedElementCount - examined} elements were examined");
        }

        var count = changes.ExaminedElementCount;
        paragraphs[1].SetAttribute("class", "c");
        RenderFrame();
        paragraphs[2].SetAttribute("class", "d");
        RenderFrame();
        paragraphs[3].SetAttribute("class", "e");
        RenderFrame();
        paragraphs[4].SetAttribute("style", "background-image: url(f.gif)");
        RenderFrame();
        paragraphs[5].AppendChild(CreateImageElement("g.gif"));
        RenderFrame();
        document.QuerySelector(".hidden")!.SetAttribute("style", "background-image: url(h.gif)");
        RenderFrame();
        Assert.Equal(["a.gif", "c.gif", "d.gif", "e.gif", "f.gif", "g.gif"], GetImages().Select(static url => url[(url.LastIndexOf('/', StringComparison.Ordinal) + 1)..]));

        document.GetElementById("h")!.RemoveAttribute("class");
        RenderFrame();
        Assert.EndsWith("h.gif", GetImages()[^1], StringComparison.Ordinal);
        Assert.True(changes.ExaminedElementCount - count < Count / 2, $"{changes.ExaminedElementCount - count} elements were examined");

        // A change of the style sheets examines all the elements
        document.QuerySelector("style")!.TextContent = "body > p:last-child { background-image: url(i.gif) }";
        RenderFrame();
        Assert.EndsWith("i.gif", GetImages()[^1], StringComparison.Ordinal);

        List<string> GetImages() => [.. _loader.Requests.Where(static request => request.Url.EndsWith(".gif", StringComparison.Ordinal)).Select(static request => request.Url)];

        Element CreateImageElement(string url)
        {
            var parent = document.CreateElement("div");
            var child = document.CreateElement("i");
            child.SetAttribute("style", $"background-image: url({url})");
            parent.AppendChild(child);
            return parent;
        }
    }

    [Fact]
    public void ImageOfTheOnlyElementThatReferencesOne_IsFetchedWhenItsStyleWasNotComputed()
    {
        var document = Load("<!DOCTYPE html><p id=a>a</p><p id=b>b</p><p id=c>c</p>");
        _ = document.GetStyleEngine().GetStyle(document.GetElementById("a")!);
        RenderFrame();
        document.GetElementById("b")!.SetAttribute("style", "background-image: url(a.gif)");
        RenderFrame();
        Assert.EndsWith("/a.gif", _loader.Requests[^1].Url, StringComparison.Ordinal);
    }

    [Fact]
    public void ImageOfAnElementAssignedToASlot_IsFetched()
    {
        var document = Load("<!DOCTYPE html><style>p { background-image: url(a.gif) }</style><div id=host><p slot=a>a</p></div>");
        var root = document.GetElementById("host")!.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        var slot = document.CreateElement("slot");
        slot.SetAttribute("name", "b");
        root.AppendChild(slot);
        _loader.Requests.Clear();
        document.QuerySelector("style")!.TextContent = "p { background-image: url(b.gif) }";
        RenderFrame();
        Assert.DoesNotContain(_loader.Requests, static request => request.Url.EndsWith("b.gif", StringComparison.Ordinal));

        document.QuerySelector("p")!.SetAttribute("slot", "b");
        RenderFrame();
        Assert.Contains(_loader.Requests, static request => request.Url.EndsWith("b.gif", StringComparison.Ordinal));
    }

    [Fact]
    public void ImagesThatNoElementUses_AreReleased()
    {
        var document = Load("<!DOCTYPE html><p style='background-image: url(a.gif)'>a</p><b>b</b>");
        var element = document.QuerySelector<HtmlElement>("b")!;
        var data = "data:image/gif;base64," + Convert.ToBase64String(GifData);
        var maxCount = 0;
        for (var i = 0; i < 2 * CssImageUsage.MinCount + 100; i++)
        {
            element.Style.SetProperty("background-image", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"url('{data}#{i}')"));
            RenderFrame();
            maxCount = Math.Max(maxCount, document.CssPaintImages!.Count);
        }

        Assert.True(maxCount <= CssImageUsage.MinCount + 2, $"{maxCount} images were kept");
        Assert.True(document.CssImageNaturalSizes!.Count <= CssImageUsage.MinCount + 2);
        Assert.Contains(document.CssPaintImages!.Keys, static key => key.Url.EndsWith("/a.gif", StringComparison.Ordinal));

        // A released image is fetched again
        element.Style.SetProperty("background-image", $"url('{data}#1')");
        RenderFrame();
        Assert.Contains(document.CssPaintImages!.Keys, static key => key.Url.EndsWith("#1", StringComparison.Ordinal));
    }

    [Fact]
    public void RequestUrlModifiers_ApplyToTheRequestOfAnImage()
    {
        Load("<div style=\"background-image: url('https://other.example/a.png' cross-origin(use-credentials) integrity('sha256-abc') referrer-policy(no-referrer))\"></div>");

        var request = GetRequest("https://other.example/a.png");
        Assert.Equal(RequestMode.Cors, request.Mode);
        Assert.True(request.IncludeCredentials);
        Assert.Equal("sha256-abc", request.Integrity);
        Assert.Equal("no-referrer", request.ReferrerPolicy);
        Assert.Null(request.Referrer);
    }

    [Fact]
    public void CrossOriginAnonymous_FetchesAnImageWithoutCredentials()
    {
        Load("<div style=\"background-image: url('https://other.example/a.png' cross-origin(anonymous))\"></div>");

        var request = GetRequest("https://other.example/a.png");
        Assert.Equal(RequestMode.Cors, request.Mode);
        Assert.False(request.IncludeCredentials);
        Assert.Equal("", request.Integrity);
        Assert.Equal("strict-origin-when-cross-origin", request.ReferrerPolicy);
    }

    [Fact]
    public void ImagesWithDifferentModifiers_AreFetchedSeparately()
    {
        Load("<div style=\"background-image: url(a.png), url('a.png' referrer-policy(origin))\"></div>");

        Assert.Equal(["strict-origin-when-cross-origin", "origin"], _loader.Requests.Select(request => request.ReferrerPolicy));
    }

    [Fact]
    public void ImagesWithDifferentModifiers_AreRecordedSeparately()
    {
        // WPT css/css-values/urls/integrity/url-image-integrity-style-image-cache.html: the image of a url() whose integrity() does
        // not match is not the image fetched for the same URL without modifier
        var document = Load("<div style=\"background-image: url(a.gif)\"></div><div style=\"background-image: url('a.gif' integrity('sha256-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA='))\"></div>");

        Assert.Equal(2, _loader.Requests.Count(request => request.Url == "https://example.com/dir/a.gif"));
        Assert.Equal((double?)1, CssImageFetching.GetNaturalSize(document, "url(\"a.gif\")").Width);
        Assert.False(CssImageFetching.IsInvalidImage(document, "url(\"a.gif\")"));
        Assert.True(CssImageFetching.IsInvalidImage(document, "url(\"a.gif\" integrity(\"sha256-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=\"))"));
        Assert.Equal((double?)0, CssImageFetching.GetNaturalSize(document, "url(\"a.gif\" integrity(\"sha256-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=\"))").Width);
    }

    [Fact]
    public void RequestUrlModifiers_ApplyToTheRequestOfAFontFace()
    {
        var document = Load("<style>@font-face { font-family: A; src: url('a.woff' cross-origin(use-credentials) referrer-policy(origin)) } p { font-family: A }</style><p>text");
        RenderFrame();

        var request = GetRequest("https://example.com/dir/a.woff");
        Assert.Equal(RequestMode.Cors, request.Mode);
        Assert.True(request.IncludeCredentials);
        Assert.Equal("origin", request.ReferrerPolicy);
        Assert.Equal("https://example.com/", request.Referrer);
        Assert.Equal(FontFaceLoadStatus.Loaded, document.Fonts.Single().Status);
    }

    [Theory]
    [InlineData(true, FontFaceLoadStatus.Loaded)]
    [InlineData(false, FontFaceLoadStatus.Error)]
    public void Integrity_IsCheckedForAFontFace(bool matching, FontFaceLoadStatus expectedStatus)
    {
        var integrity = matching ? "sha256-" + Convert.ToBase64String(SHA256.HashData(FontData)) : "sha256-AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
        var document = Load($"<style>@font-face {{ font-family: A; src: url('a.woff' integrity('{integrity}')) }} p {{ font-family: A }}</style><p>text");
        RenderFrame();

        Assert.Equal(integrity, GetRequest("https://example.com/dir/a.woff").Integrity);
        Assert.Equal(expectedStatus, document.Fonts.Single().Status);
    }

    [Fact]
    public void RequestUrlModifiers_ApplyToTheRequestOfAnImport()
    {
        var document = Load("<style>@import url('https://other.example/a.css' cross-origin(anonymous) referrer-policy(origin));</style>");

        var request = GetRequest("https://other.example/a.css");
        Assert.Equal(RequestMode.Cors, request.Mode);
        Assert.False(request.IncludeCredentials);
        Assert.Equal("origin", request.ReferrerPolicy);
        Assert.Equal("https://example.com/", request.Referrer);

        // The response has no Access-Control-Allow-Origin header: the CORS check fails
        Assert.Null(((CssImportRule)document.StyleSheets[0].CssRules[0]!).StyleSheet);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Integrity_IsCheckedForAnImport(bool matching)
    {
        var integrity = matching ? "sha384-" + Convert.ToBase64String(SHA384.HashData(Encoding.UTF8.GetBytes("#target { color: green }"))) : "sha384-AAAA";
        var document = Load($"<style>@import url('a.css' integrity('{integrity}'));</style>");

        Assert.Equal(integrity, GetRequest("https://example.com/dir/a.css").Integrity);
        var styleSheet = ((CssImportRule)document.StyleSheets[0].CssRules[0]!).StyleSheet;
        Assert.Equal(matching, styleSheet is not null);
    }

    [Fact]
    public void Integrity_OfACrossOriginNoCorsImport_NeverMatches()
    {
        var integrity = "sha256-" + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("#target { color: green }")));
        var document = Load($"<style>@import url('https://other.example/a.css' integrity('{integrity}'));</style>");

        Assert.Equal(RequestMode.NoCors, GetRequest("https://other.example/a.css").Mode);
        Assert.Null(((CssImportRule)document.StyleSheets[0].CssRules[0]!).StyleSheet);
    }

    [Fact]
    public void ResourceTiming_IsAddedToThePerformanceTimeline()
    {
        var document = Load("<style>@import 'a.css';</style><div style=\"background: url(a.png)\"></div><img src=b.png><div style=\"background: url(missing.gif)\"></div>");
        var performance = document.DefaultView!.Performance;

        var entries = performance.GetEntriesByType("resource").Cast<PerformanceResourceTiming>().ToList();
        Assert.Equal(["https://example.com/dir/a.css", "https://example.com/dir/b.png", "https://example.com/dir/a.png", "https://example.com/dir/missing.gif"], entries.Select(entry => entry.Name));
        Assert.Equal(["css", "img", "css", "css"], entries.Select(entry => entry.InitiatorType));

        var css = entries[0];
        Assert.Equal("text/css", css.ContentType);
        Assert.Equal(200, css.ResponseStatus);
        Assert.Equal(24ul, css.DecodedBodySize);
        Assert.Equal(324ul, css.TransferSize);
        Assert.Equal("http/1.1", css.NextHopProtocol);
        Assert.Equal(css.StartTime, css.FetchStart);

        // A network error: the timing info is opaque
        var missing = entries[3];
        Assert.Equal(0, missing.ResponseStatus);
        Assert.Equal(0ul, missing.TransferSize);
        Assert.Equal("", missing.NextHopProtocol);

        Assert.Same(css, Assert.Single(performance.GetEntriesByName("https://example.com/dir/a.css")));
        Assert.Empty(performance.GetEntriesByName("https://example.com/dir/a.css", "mark"));
        Assert.Equal(entries, performance.GetEntries().Where(entry => entry is not (PerformanceNavigationTiming or VisibilityStateEntry)));

        performance.ClearResourceTimings();
        Assert.IsType<PerformanceNavigationTiming>(Assert.Single(performance.GetEntries(), entry => entry is not VisibilityStateEntry));
    }

    [Fact]
    public void ResourceTiming_OfACrossOriginResource_IsOpaque()
    {
        var document = Load("<div style=\"background: url(https://other.example/a.png)\"></div>");

        var entry = (PerformanceResourceTiming)Assert.Single(document.DefaultView!.Performance.GetEntriesByType("resource"));
        Assert.Equal(0, entry.ResponseStatus);
        Assert.Equal(0ul, entry.DecodedBodySize);
        Assert.Equal(0ul, entry.TransferSize);
        Assert.Equal("", entry.ContentType);
        Assert.Equal(0, entry.RequestStart);
        Assert.Equal(entry.StartTime, entry.FetchStart);
    }

    [Fact]
    public void PerformanceObserver_ReceivesTheEntries()
    {
        var document = Load("<style>@import 'a.css';</style>");
        var window = document.DefaultView!;
        var calls = new List<(string[] Names, ulong? DroppedEntriesCount)>();
        var observer = new PerformanceObserver(window, (entries, _, options) => calls.Add(([.. entries.GetEntries().Select(entry => entry.Name)], options.DroppedEntriesCount)));
        observer.Observe(new PerformanceObserverInit { Type = "resource", Buffered = true });
        _contexts.EventLoop.RunUntilIdle();
        var call = Assert.Single(calls);
        Assert.Equal(["https://example.com/dir/a.css"], call.Names);
        Assert.Equal(0ul, call.DroppedEntriesCount);

        var element = (HtmlElement)document.CreateElement("p");
        element.Style.SetProperty("background", "url(a.png)");
        document.Body!.AppendChild(element);
        RenderFrame();
        Assert.Equal(2, calls.Count);
        Assert.Equal(["https://example.com/dir/a.png"], calls[1].Names);
        Assert.Null(calls[1].DroppedEntriesCount);

        observer.Disconnect();
        element.Style.SetProperty("background", "url(b.png)");
        RenderFrame();
        Assert.Equal(2, calls.Count);
    }

    [Fact]
    public void PerformanceObserver_Observe_ValidatesTheOptions()
    {
        var document = Load("<body>");
        var observer = new PerformanceObserver(document.DefaultView!, (_, _, _) => { });

        Assert.Throws<TypeErrorException>(() => observer.Observe());
        Assert.Throws<TypeErrorException>(() => observer.Observe(new PerformanceObserverInit { EntryTypes = ["resource"], Buffered = false }));
        observer.Observe(new PerformanceObserverInit { EntryTypes = ["resource", "unknown"] });
        var exception = Assert.Throws<DomException>(() => observer.Observe(new PerformanceObserverInit { Type = "resource" }));
        Assert.Equal("InvalidModificationError", exception.Name);
        Assert.Equal(["resource"], PerformanceObserver.SupportedEntryTypes);
    }

    [Fact]
    public void ResourceTimingBuffer_FiresTheBufferFullEvent()
    {
        var document = Load("<body>");
        var performance = document.DefaultView!.Performance;
        performance.SetResourceTimingBufferSize(1);
        var events = 0;
        performance.OnResourceTimingBufferFull = _ => events++;
        foreach (var name in new[] { "a", "b", "c" })
        {
            var element = (HtmlElement)document.CreateElement("p");
            element.Style.SetProperty("background", $"url({name}.png)");
            document.Body!.AppendChild(element);
        }

        RenderFrame();
        Assert.Equal(1, events);
        Assert.Equal(["https://example.com/dir/a.png"], performance.GetEntriesByType("resource").Select(entry => entry.Name));
    }
}
