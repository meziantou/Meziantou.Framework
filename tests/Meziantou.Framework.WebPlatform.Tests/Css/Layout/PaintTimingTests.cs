using System.Globalization;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Layout;

/// <summary>
/// Paint Timing (https://w3c.github.io/paint-timing/), Largest Contentful Paint (https://w3c.github.io/largest-contentful-paint/),
/// Element Timing (https://w3c.github.io/element-timing/) and Container Timing (https://w3c.github.io/container-timing/): the paints
/// are found in the display list painted by the rendering updates once the entries are observed.
/// </summary>
public sealed class PaintTimingTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose() => _contexts.Dispose();

    /// <summary>Parses a no-quirks document whose body has no margin and the 10px/1 Ahem font, in a 800x600 viewport (the images are PNG headers named WxH.png).</summary>
    private Document Parse(string html, WebPlatformFeatures? features = null)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            TimeProvider = _clock,
            Viewport = new ViewportOptions { Width = 800, Height = 600 },
            DocumentLoader = new PngLoader(),
            Features = features,
        });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>body { margin: 0; font: 10px/1 Ahem }</style>" + html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    /// <summary>Runs the rendering steps of the next frames (the virtual clock advances by one frame each time).</summary>
    private void RunFrames(int count = 1)
    {
        for (var i = 0; i < count; i++)
        {
            _clock.Advance(TimeSpan.FromMilliseconds(17));
            _contexts.EventLoop.RunUntilIdle();
        }
    }

    private static List<T> Observe<T>(Document document, string type, bool buffered = false)
        where T : PerformanceEntry
    {
        var entries = new List<T>();
        var observer = new PerformanceObserver(document.DefaultView!, (list, _, _) => entries.AddRange(list.GetEntries().Cast<T>()));
        observer.Observe(new PerformanceObserverInit { Type = type, Buffered = buffered });
        return entries;
    }

    private static HtmlElement Get(Document document, string id) => (HtmlElement)document.GetElementById(id)!;

    [Fact]
    public void Untracked_DocumentIsNotPaintedForThePaintTiming()
    {
        var document = Parse("<p>Text</p>");
        RunFrames(3);

        Assert.Null(document.LayoutEngineOrNull);
    }

    [Fact]
    public void FirstPaint_ThenFirstContentfulPaint()
    {
        var document = Parse("<div id=box style='width: 100px; height: 100px; background: blue'></div>");
        var entries = Observe<PerformancePaintTiming>(document, "paint");
        RunFrames(2);

        var firstPaint = Assert.Single(entries);
        Assert.Equal("first-paint", firstPaint.Name);
        Assert.Equal("paint", firstPaint.EntryType);
        Assert.Equal(0, firstPaint.Duration);
        Assert.Equal(firstPaint.PaintTime, firstPaint.StartTime);
        Assert.Null(firstPaint.PresentationTime);

        Get(document, "box").TextContent = "Text";
        RunFrames(2);

        Assert.Equal(["first-paint", "first-contentful-paint"], entries.Select(entry => entry.Name));
        Assert.True(entries[1].StartTime > firstPaint.StartTime);

        // The paint timing entries are available from the performance timeline
        Assert.Equal(entries, document.DefaultView!.Performance.GetEntriesByType("paint"));
    }

    [Fact]
    public void FirstContentfulPaint_TransparentText()
    {
        var document = Parse("<div style='color: transparent'>Text</div>");
        var entries = Observe<PerformancePaintTiming>(document, "paint");
        var lcp = Observe<LargestContentfulPaint>(document, "largest-contentful-paint");
        RunFrames(2);

        Assert.Equal(["first-paint", "first-contentful-paint"], entries.Select(entry => entry.Name));

        // A transparent text is not a largest contentful paint candidate
        Assert.Empty(lcp);
    }

    [Theory]
    [InlineData("opacity: 0")]
    [InlineData("visibility: hidden")]
    [InlineData("position: relative; left: -1000px")]
    [InlineData("transform: scale(0)")]
    public void FirstContentfulPaint_NotPaintable(string style)
    {
        var document = Parse($"<div id=text style='{style}'>Text</div>");
        var entries = Observe<PerformancePaintTiming>(document, "paint");
        RunFrames(2);

        Assert.DoesNotContain(entries, entry => entry.Name == "first-contentful-paint");

        Get(document, "text").RemoveAttribute("style");
        RunFrames(2);

        Assert.Contains(entries, entry => entry.Name == "first-contentful-paint");
    }

    [Fact]
    public void FirstContentfulPaint_WhiteSpaceIsNotContentful()
    {
        var document = Parse("<div style='white-space: pre; background: blue'>   </div>");
        var entries = Observe<PerformancePaintTiming>(document, "paint");
        RunFrames(2);

        Assert.Equal(["first-paint"], entries.Select(entry => entry.Name));
    }

    [Fact]
    public void LargestContentfulPaint_Text_IsOwnedByItsContainingBlock()
    {
        var document = Parse("<p id=small>ab</p><p id=large>abc <span id=inline>defgh</span></p>");
        var entries = Observe<LargestContentfulPaint>(document, "largest-contentful-paint");
        RunFrames(2);

        var entry = Assert.Single(entries);
        Assert.Same(Get(document, "large"), entry.Element);
        Assert.Equal("large", entry.Id);
        Assert.Equal((uint)(90 * 10), entry.Size);
        Assert.Equal("", entry.Url);
        Assert.Equal(0, entry.LoadTime);
        Assert.Equal(entry.RenderTime, entry.StartTime);
        Assert.Equal("", entry.Name);

        // A larger text is a new candidate; a removed element is not exposed anymore
        var paragraph = document.CreateElement("p");
        paragraph.TextContent = "abcdefghijklmnop";
        document.Body!.AppendChild(paragraph);
        RunFrames(2);

        Assert.Equal(2, entries.Count);
        Assert.Same(paragraph, entries[1].Element);
        paragraph.Remove();
        Assert.Null(entries[1].Element);
    }

    [Fact]
    public void LargestContentfulPaint_Image_UpscaledToItsNaturalSize()
    {
        var document = Parse("<img id=image src='/20x10.png' style='width: 200px; height: 100px'>");
        var entries = Observe<LargestContentfulPaint>(document, "largest-contentful-paint");
        RunFrames(3);

        var entry = Assert.Single(entries);
        Assert.Same(Get(document, "image"), entry.Element);
        Assert.Equal("https://example.com/20x10.png", entry.Url);
        Assert.Equal((uint)(20 * 10), entry.Size);
        Assert.True(entry.LoadTime >= 0 && entry.LoadTime <= entry.RenderTime);
    }

    [Fact]
    public void LargestContentfulPaint_StopsAfterAnInput()
    {
        var document = Parse("<p>ab</p>");
        var entries = Observe<LargestContentfulPaint>(document, "largest-contentful-paint");
        RunFrames(2);
        Assert.Single(entries);

        EventDispatcher.Dispatch(new KeyboardEvent("keydown", new KeyboardEventInit { Key = "a" }) { IsTrusted = true }, document.Body!);
        var paragraph = document.CreateElement("p");
        paragraph.TextContent = "abcdefghijklmnop";
        document.Body!.AppendChild(paragraph);
        RunFrames(2);

        Assert.Single(entries);
    }

    [Fact]
    public void LargestContentfulPaintAndContainerTiming_StopAfterAUserScroll()
    {
        var document = Parse("<div id=root containertiming=main><p>ab</p></div><div style='height: 2000px'></div>");
        var largestContentfulPaints = Observe<LargestContentfulPaint>(document, "largest-contentful-paint");
        var containers = Observe<PerformanceContainerTiming>(document, "container");
        RunFrames(2);
        Assert.Single(largestContentfulPaints);
        Assert.Single(containers);

        // A scroll of a script does not stop them
        _ = document.DefaultView!.ScrollTo(0, 1);
        var paragraph = document.CreateElement("p");
        paragraph.TextContent = "abcdefghijklmnop";
        Get(document, "root").InsertBefore(paragraph, Get(document, "root").FirstChild);
        RunFrames(2);
        Assert.Equal(2, largestContentfulPaints.Count);
        Assert.Equal(2, containers.Count);

        Assert.True(document.BrowsingContext!.Input.Wheel(10, 10, 0, 2));
        paragraph = document.CreateElement("p");
        paragraph.TextContent = "abcdefghijklmnopqrstuvwxyz0123456789";
        Get(document, "root").InsertBefore(paragraph, Get(document, "root").FirstChild);
        RunFrames(2);
        Assert.Equal(2, largestContentfulPaints.Count);
        Assert.Equal(2, containers.Count);
    }

    [Fact]
    public void ElementTiming_ImageAndText()
    {
        var document = Parse("<img id=image elementtiming=picture src='/40x30.png' style='display: block; margin-left: 10px'><p id=text elementtiming=paragraph style='margin: 0'>abc</p><p>no attribute</p>");
        var entries = Observe<PerformanceElementTiming>(document, "element", buffered: true);
        RunFrames(3);

        Assert.Equal(2, entries.Count);
        var image = Assert.Single(entries, entry => entry.Name == "image-paint");
        Assert.Equal("picture", image.Identifier);
        Assert.Equal("image", image.Id);
        Assert.Equal("https://example.com/40x30.png", image.Url);
        Assert.Equal((10, 0, 40, 30), (image.IntersectionRect.X, image.IntersectionRect.Y, image.IntersectionRect.Width, image.IntersectionRect.Height));
        Assert.Equal((40u, 30u), (image.NaturalWidth, image.NaturalHeight));
        Assert.Equal(image.RenderTime, image.StartTime);
        Assert.Equal(image.RenderTime, image.PaintTime);

        var text = Assert.Single(entries, entry => entry.Name == "text-paint");
        Assert.Equal("paragraph", text.Identifier);
        Assert.Same(Get(document, "text"), text.Element);
        Assert.Equal("", text.Url);
        Assert.Equal(0, text.LoadTime);
        Assert.Equal((0, 30, 30, 10), (text.IntersectionRect.X, text.IntersectionRect.Y, text.IntersectionRect.Width, text.IntersectionRect.Height));

        // A text element is reported once
        Get(document, "text").TextContent = "abcdef";
        RunFrames(2);
        Assert.Equal(2, entries.Count);
    }

    [Fact]
    public void ElementTiming_TextOutsideOfTheViewport()
    {
        var document = Parse("<div style='height: 3000px'></div><p id=text elementtiming=a></p>");
        var entries = Observe<PerformanceElementTiming>(document, "element");
        RunFrames(2);
        Assert.Empty(entries);

        // The painting that follows a scroll only has the content of the viewport, the one that follows a change has the text
        _ = document.DefaultView!.ScrollTo(0, 100);
        RunFrames(2);
        Get(document, "text").TextContent = "Text";
        _ = document.GetDisplayList();
        RunFrames(2);
        Assert.Equal("a", Assert.Single(entries).Identifier);
    }

    [Fact]
    public void ElementTiming_Attribute_IsReflected()
    {
        var document = Parse("<div id=a></div>");
        var element = Get(document, "a");
        Assert.Equal("", element.ElementTiming);
        element.ElementTiming = "id";
        Assert.Equal("id", element.GetAttribute("elementtiming"));
    }

    [Fact]
    public void ContainerTiming_RegionOfTheSubtree()
    {
        var document = Parse("<div id=root containertiming=main><img id=a src='/40x30.png' style='position: absolute; left: 0; top: 0'><img id=b src='/40x30.png' style='position: absolute; left: 20px; top: 10px'><p id=text style='position: absolute; left: 100px; top: 0; margin: 0'>abc</p><div containertimingignore><img src='/50x50.png' style='position: absolute; left: 200px; top: 0'></div></div>");
        RunFrames(3);

        // The container root is tracked from its creation: its paints are buffered before they are observed
        var entries = Observe<PerformanceContainerTiming>(document, "container", buffered: true);
        RunFrames(2);

        var entry = Assert.Single(entries);
        Assert.Equal("container", entry.EntryType);
        Assert.Equal("", entry.Name);
        Assert.Equal("main", entry.Identifier);
        Assert.Same(Get(document, "root"), entry.RootElement);
        Assert.Same(Get(document, "a"), entry.LastPaintedElement);
        Assert.Equal((40 * 30) + (40 * 30) - (20 * 20) + (30 * 10), (int)entry.Size);
        Assert.Equal((0, 0, 130, 40), (entry.IntersectionRect.X, entry.IntersectionRect.Y, entry.IntersectionRect.Width, entry.IntersectionRect.Height));
        Assert.Equal(entry.FirstRenderTime, entry.StartTime);
        Assert.Equal(entry.RenderTime, entry.StartTime);
        Assert.Equal(entry.PaintTime, entry.StartTime);

        // A paint that is covered by the region does not report a new entry
        var image = document.CreateElement("img");
        image.SetAttribute("src", "/10x10.png");
        image.SetAttribute("style", "position: absolute; left: 0; top: 0");
        Get(document, "root").AppendChild(image);
        RunFrames(3);
        Assert.Single(entries);
    }

    private static void Click(Document document)
    {
        var mouse = document.BrowsingContext!.Input.Mouse;
        mouse.Move(300, 300);
        mouse.Down();
        mouse.Up();
    }

    private void AppendImage(Document document, string parent, int size, int left)
    {
        var image = document.CreateElement("img");
        image.SetAttribute("src", string.Create(CultureInfo.InvariantCulture, $"/{size}x{size}.png"));
        image.SetAttribute("style", string.Create(CultureInfo.InvariantCulture, $"position: absolute; left: {left}px; top: 0"));
        Get(document, parent).AppendChild(image);
        RunFrames(3);
    }

    [Fact]
    public void ContainerTiming_TheRegionIsResetWhenTheIdentifierChanges()
    {
        var document = Parse("<div id=root containertiming=old></div>");
        var entries = Observe<PerformanceContainerTiming>(document, "container");
        AppendImage(document, "root", 40, 0);
        Get(document, "root").SetAttribute("containertiming", "new");
        AppendImage(document, "root", 20, 100);

        Assert.Equal([("old", 1600), ("new", 400)], entries.Select(entry => (entry.Identifier, (int)entry.Size)));
    }

    [Fact]
    public void ContainerTiming_TheRegionIsResetWhenTheRootIsRemovedAndInserted()
    {
        var document = Parse("<div id=root containertiming=main></div>");
        var entries = Observe<PerformanceContainerTiming>(document, "container");
        AppendImage(document, "root", 40, 0);
        Assert.Single(entries);

        var root = Get(document, "root");
        root.Remove();
        document.Body!.AppendChild(root);
        RunFrames(3);
        Assert.Equal([1600, 1600], entries.Select(entry => (int)entry.Size));
    }

    [Fact]
    public void ContainerTiming_ARootAddedAfterAnInputIsReportedUntilTheNextInput()
    {
        var document = Parse("<div id=root containertiming=before></div><div id=other></div>");
        var entries = Observe<PerformanceContainerTiming>(document, "container");
        AppendImage(document, "root", 10, 0);
        Click(document);
        RunFrames(2);

        Get(document, "other").SetAttribute("containertiming", "after");
        AppendImage(document, "root", 10, 50);
        AppendImage(document, "other", 10, 100);
        Assert.Equal(["before", "after"], entries.Select(entry => entry.Identifier));

        Click(document);
        RunFrames(2);
        AppendImage(document, "other", 10, 150);
        Assert.Equal(2, entries.Count);
    }

    [Fact]
    public void ContainerTiming_TheLastPaintedElementCanBeAnSvgImage()
    {
        var document = Parse("<div id=root containertiming=main><svg width=100 height=100><image id=i href='/40x30.png' width=40 height=30 /></svg></div>");
        RunFrames(3);
        var entries = Observe<PerformanceContainerTiming>(document, "container", buffered: true);
        RunFrames(2);
        Assert.Same(document.GetElementById("i"), Assert.Single(entries).LastPaintedElement);
    }

    [Fact]
    public void ContainerTimingRegion_IsTheUnionOfTheRectangles()
    {
        const int Size = 24;
        var random = new Random(42);
        for (var iteration = 0; iteration < 50; iteration++)
        {
            var region = new ContainerTimingRegion();
            var cells = new bool[Size * Size];
            var (left, top, right, bottom) = (Size, Size, 0, 0);
            for (var i = 0; i < 40; i++)
            {
#pragma warning disable CA5394 // The rectangles are reproducible (seeded), not secret
                var (x, y, width, height) = (random.Next(Size), random.Next(Size), random.Next(8), random.Next(8));
#pragma warning restore CA5394
                width = Math.Min(width, Size - x);
                height = Math.Min(height, Size - y);
                var grows = false;
                for (var cellX = x; cellX < x + width; cellX++)
                {
                    for (var cellY = y; cellY < y + height; cellY++)
                    {
                        grows |= !cells[(cellY * Size) + cellX];
                        cells[(cellY * Size) + cellX] = true;
                    }
                }

                Assert.Equal(grows, region.Add(new PhysicalRect(x, y, width, height)));
                if (grows)
                {
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x + width), Math.Max(bottom, y + height));
                }

                Assert.Equal(cells.Count(cell => cell), region.Area);
                Assert.Equal(right == 0 ? default : new PhysicalRect(left, top, right - left, bottom - top), region.Bounds);
            }
        }
    }

    [Fact]
    public void ContainerTimingRegion_TheBandsOfARegularShapeAreMerged()
    {
        var region = new ContainerTimingRegion();
        for (var y = 0; y < 100; y++)
        {
            for (var x = 0; x < 100; x++)
            {
                Assert.True(region.Add(new PhysicalRect(x, y, 1, 1)));
            }
        }

        Assert.Equal(1, region.BandCount);
        Assert.Equal(10_000, region.Area);
        Assert.False(region.Add(new PhysicalRect(10.5, 20.5, 30, 40)));
        Assert.False(region.Add(new PhysicalRect(0, 0, 0, 10)));
        Assert.False(region.Add(new PhysicalRect(0, 0, double.NaN, 10)));
    }

    [Fact]
    public void ContainerTiming_Attributes_AreReflected()
    {
        var document = Parse("<div id=a></div>");
        var element = Get(document, "a");
        Assert.Equal("", element.ContainerTiming);
        Assert.False(element.ContainerTimingIgnore);
        element.ContainerTiming = "id";
        element.ContainerTimingIgnore = true;
        Assert.Equal("id", element.GetAttribute("containertiming"));
        Assert.Equal("", element.GetAttribute("containertimingignore"));
    }

    [Fact]
    public void DisabledFeatures_AreNotSupportedEntryTypes()
    {
        var document = Parse("<p>Text</p>", new WebPlatformFeatures { PaintTimingEnabled = false, LargestContentfulPaintEnabled = false, ElementTimingEnabled = false, ContainerTimingEnabled = false });
        var entries = Observe<PerformanceEntry>(document, "paint");
        RunFrames(2);

        Assert.Empty(entries);
        Assert.DoesNotContain("paint", document.DefaultView!.Performance.SupportedEntryTypes);
        Assert.Null(document.LayoutEngineOrNull);
    }

    private sealed class PngLoader : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            var name = request.Url[(request.Url.LastIndexOf('/', StringComparison.Ordinal) + 1)..];
            if (name.EndsWith(".png", StringComparison.Ordinal) && name[..^4].Split('x') is [var w, var h])
                return ValueTask.FromResult<DocumentResource?>(new DocumentResource(CreatePng(uint.Parse(w, CultureInfo.InvariantCulture), uint.Parse(h, CultureInfo.InvariantCulture))) { Headers = [new("Content-Type", "image/png")] });

            return ValueTask.FromResult<DocumentResource?>(new DocumentResource("not found") { StatusCode = 404, Headers = [new("Content-Type", "text/plain")] });
        }

        // A PNG header followed by bytes: the image data is large enough not to be a low-content image for the largest contentful paint
        private static byte[] CreatePng(uint width, uint height)
        {
            var png = new byte[29 + (width * height)];
            byte[] header = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 0, 0, 0, 0, 0, 8, 6, 0, 0, 0];
            header.CopyTo(png, 0);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(16), width);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(20), height);
            return png;
        }
    }
}
