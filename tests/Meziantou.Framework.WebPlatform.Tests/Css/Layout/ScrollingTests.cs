using System.Globalization;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Layout;

/// <summary>The overflow, the scroll containers, the scrollbars and the scrolling APIs of CSSOM View, measured with Ahem.</summary>
public sealed class ScrollingTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose() => _contexts.Dispose();

    /// <summary>Parses a no-quirks document whose body has no margin and the 10px/1 Ahem font, in a 800x600 viewport with 15px classic scrollbars.</summary>
    private Document Parse(string html, double scrollbarThickness = 15) => Load("<!DOCTYPE html><style>body { margin: 0; font: 10px/1 Ahem }</style>" + html, scrollbarThickness);

    private Document Load(string html, double scrollbarThickness = 15, string url = "https://example.com/")
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, Viewport = new ViewportOptions { Width = 800, Height = 600, ScrollbarThickness = scrollbarThickness } });
        var document = context.Navigate(url, _ => html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private static Element Get(Document document, string id) => document.GetElementById(id)!;

    private static PhysicalRect GetRect(Document document, string id) => document.GetLayoutEngine().GetBorderBoxRect(Get(document, id)) ?? throw new InvalidOperationException("No box");

    /// <summary>Runs the rendering steps of the next frames (the virtual clock advances by one frame each time).</summary>
    private void RunFrames(int count = 1)
    {
        for (var i = 0; i < count; i++)
        {
            _clock.Advance(TimeSpan.FromMilliseconds(17));
            _contexts.EventLoop.RunUntilIdle();
        }
    }

    [Theory]
    [InlineData("<iframe src='frame.html#t' style='display: block; border: 0'></iframe>")]
    [InlineData("<object data='frame.html#t' type='text/html' style='display: block'></object>")]
    [InlineData("<embed src='frame.html#t' type='text/html' style='display: block'>")]
    public void FragmentOfAFrame_ScrollsTheSameOriginParentDocumentToTheFrame(string frame)
    {
        // https://drafts.csswg.org/cssom-view/#scroll-a-target-into-view: the frame document is laid out by the next rendering
        // update, which scrolls the parent document to the frame even when nothing reads the geometry of the frame document
        var loader = new RecordingLoader();
        loader.Resources["https://example.com/frame.html#t"] = new DocumentResource("<!DOCTYPE html><body style='margin: 0'><div id=t style='height: 10px'></div>");
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, DocumentLoader = loader, Viewport = new ViewportOptions { Width = 800, Height = 600 } });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><body style='margin: 0'><div style='height: 3000px'></div>" + frame + "<div style='height: 3000px'></div>");
        _contexts.EventLoop.RunUntilIdle();
        RunFrames();

        Assert.Equal(3000, document.DefaultView!.ScrollY);
    }

    [Theory]
    [InlineData(1000.4)]
    [InlineData(1000.5)]
    [InlineData(1000.71875)]
    public void ScrollIntoView_ScrollsToTheFractionalPositionOfTheElement(double top)
    {
        var document = Parse(string.Create(CultureInfo.InvariantCulture, $"<div style='height: {top}px'></div><div id=t style='height: 10px'></div><div style='height: 3000px'></div>"));
        var target = Get(document, "t");

        _ = target.ScrollIntoView();

        Assert.Equal(top, document.DefaultView!.ScrollY);
        Assert.Equal(0, target.GetBoundingClientRect().Top);

        _ = document.DefaultView.ScrollBy(0, -80);

        Assert.Equal(80, target.GetBoundingClientRect().Top);
    }

    [Theory]
    [InlineData(3000.4, 3000)]
    [InlineData(3000.5, 3001)]
    [InlineData(3000.71875, 3001)]
    public void FragmentOfAFrameAtAFractionalPosition_ScrollsTheParentDocumentToTheDevicePixels(double top, double expectedScrollY)
    {
        var loader = new RecordingLoader();
        loader.Resources["https://example.com/frame.html#t"] = new DocumentResource("<!DOCTYPE html><body style='margin: 0'><div id=t style='height: 10px'></div>");
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, DocumentLoader = loader, Viewport = new ViewportOptions { Width = 800, Height = 600 } });
        var document = context.Navigate("https://example.com/", _ => string.Create(CultureInfo.InvariantCulture, $"<!DOCTYPE html><body style='margin: 0'><div style='height: {top}px'></div><iframe src='frame.html#t' style='display: block; border: 0'></iframe><div style='height: 3000px'></div>"));
        _contexts.EventLoop.RunUntilIdle();
        RunFrames();

        Assert.Equal(expectedScrollY, document.DefaultView!.ScrollY);
    }

    [Fact]
    public void FragmentOfAFrameInAForeignObject_ScrollsTheSvgDocumentToTheFrame()
    {
        var loader = new RecordingLoader();
        loader.Resources["https://example.com/frame.html#t"] = new DocumentResource("<!DOCTYPE html><body style='margin: 0'><div style='height: 2000px'></div><div id=t style='height: 20px'></div><div style='height: 2000px'></div>");
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, DocumentLoader = loader, Viewport = new ViewportOptions { Width = 400, Height = 300 } });
        var document = context.Navigate("https://example.com/image.svg", _ => new DocumentResource("<svg xmlns='http://www.w3.org/2000/svg' width='400' height='3000'><foreignObject x='0' y='2000' width='400' height='300'><iframe xmlns='http://www.w3.org/1999/xhtml' id='frame' style='border: 0' src='frame.html#t' width='380' height='280'></iframe></foreignObject></svg>") { Headers = [new("Content-Type", "image/svg+xml")] });
        _contexts.EventLoop.RunUntilIdle();
        RunFrames();

        Assert.Equal(2000, ((HtmlIFrameElement)Get(document, "frame")).ContentWindow!.ScrollY);
        Assert.Equal(2000, document.DefaultView!.ScrollY);
    }

    [Fact]
    public void FragmentOfAnSvgDocument_DoesNotScrollTheDocument()
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, Viewport = new ViewportOptions { Width = 400, Height = 300 } });
        var document = context.Navigate("https://example.com/image.svg#far", _ => new DocumentResource("<svg xmlns='http://www.w3.org/2000/svg' width='300' height='3000'><rect id='far' y='2500' width='300' height='50'/></svg>") { Headers = [new("Content-Type", "image/svg+xml")] });
        _contexts.EventLoop.RunUntilIdle();
        RunFrames();

        Assert.Equal(0, document.DefaultView!.ScrollY);
        Assert.Same(Get(document, "far"), document.QuerySelector(":target"));
    }

    [Fact]
    public void Focus_ScrollsEachAxisOnlyWhenNeeded()
    {
        // As in Blink, the target hidden in the block axis is centered in it, and the target partially visible in the inline axis
        // is aligned with the nearest edge (the scrollport is 185px wide with the vertical scrollbar)
        var document = Parse("<div id=s style='position: relative; width: 200px; height: 200px; overflow: scroll'><div style='width: 1000px; height: 1000px'></div>"
            + "<div id=t tabindex=0 style='position: absolute; left: 150px; top: 0; width: 50px; height: 50px'></div></div>");
        var scroller = Get(document, "s");
        scroller.ScrollTop = 150;

        ((HtmlElement)Get(document, "t")).Focus();

        Assert.Equal((15d, 0d), (scroller.ScrollLeft, scroller.ScrollTop));
    }

    [Theory]
    [InlineData(1190, 1190)]
    [InlineData(1100, 1100)]
    [InlineData(550, 850)]
    public void Focus_ScrollsToTheNearestEdgeOfATargetLargerThanTheScrollport(int top, int expected)
    {
        // As in Blink, a target that does not cover the scrollport is scrolled to, even when it is larger than the scrollport
        var document = Parse("<div id=s style='position: relative; width: 200px; height: 200px; overflow: hidden'><div style='height: 3000px'></div>"
            + $"<div id=t tabindex=0 style='position: absolute; top: {top.ToString(CultureInfo.InvariantCulture)}px; width: 50px; height: 500px'></div></div>");
        var scroller = Get(document, "s");
        scroller.ScrollTop = 1000;

        ((HtmlElement)Get(document, "t")).Focus();

        Assert.Equal(expected, scroller.ScrollTop);

        // It covers the scrollport: nothing scrolls
        scroller.ScrollTop = top + 100;
        ((HtmlElement)Get(document, "t")).Blur();
        ((HtmlElement)Get(document, "t")).Focus();

        Assert.Equal(top + 100, scroller.ScrollTop);
    }

    [Fact]
    public void Focus_DoesNotScrollToTheEdgeOfALargeEditingHost()
    {
        // As in Blink, the caret of an editing host is scrolled into view, not its box (WPT contenteditable-near-cursor.tentative.html)
        var document = Parse("<div id=s style='position: relative; width: 200px; height: 200px; overflow: hidden'><div style='height: 3000px'></div>"
            + "<div id=t contenteditable style='position: absolute; top: 100px; width: 50px; height: 500px'>text</div></div>");

        ((HtmlElement)Get(document, "t")).Focus();

        Assert.Equal(0, Get(document, "s").ScrollTop);
    }

    [Fact]
    public void ScrollState_RoundingErrorsOfTheScrollingAreaDoNotScroll()
    {
        // WPT css/css-writing-modes/forms/select-multiple-scrolling.optional.html: the scrolling area of a vertical-rl list box ends
        // 1.4e-14px after its scrollport (the sum of its fractional rows): the scroll position 0 is the largest one
        var state = new ScrollState(element: null)
        {
            ScrollingArea = new PhysicalRect(-100, 0, 200.00000000000003, 50),
            Scrollport = new PhysicalRect(0, 0, 100, 50),
            Overflow = (OverflowKind.Auto, OverflowKind.Auto),
        };
        Assert.True(state.ScrollingArea.Right > state.Scrollport.Right);
        Assert.Equal(new PhysicalOffset(-100, 0), state.MinOffset);
        Assert.Equal(PhysicalOffset.Zero, state.MaxOffset);
        Assert.Equal(PhysicalOffset.Zero, state.Clamp(new PhysicalOffset(100, 0)));
    }

    [Fact]
    public void ContainLayout_ScrollHeightIncludesZeroWidthChildren()
    {
        var document = Parse("<div id=target style='contain: layout; height: 0; width: 0; overflow: hidden'><div style='height: 2000px'></div></div>");
        Assert.Equal(2000, Get(document, "target").ScrollHeight);
    }

    [Fact]
    public void ContainLayout_DynamicOverflow()
    {
        var document = Parse("<style>#target { contain: layout; height: 0; width: 0 }</style><div id=target><div style='height: 2000px'></div></div>");
        var target = (HtmlElement)Get(document, "target");
        target.Style.SetProperty("display", "flex");
        target.Style.SetProperty("border", "0");
        target.Style.SetProperty("padding", "0");
        Assert.Equal(2000, target.ScrollHeight);
        target.Style.SetProperty("overflow", "hidden");
        Assert.Equal(2000, target.ScrollHeight);
    }

    [Fact]
    public void Scrollbars_OverflowScroll_TakeSpaceFromTheContentBox()
    {
        var document = Parse("<div id=a style='overflow: scroll; width: 100px; height: 100px; border: 2px solid; padding: 3px'><div id=b></div></div>");
        var a = Get(document, "a");
        Assert.Equal(new PhysicalRect(0, 0, 110, 110), GetRect(document, "a"));
        Assert.Equal((91, 91), (a.ClientWidth, a.ClientHeight));
        Assert.Equal((2, 2), (a.ClientLeft, a.ClientTop));
        Assert.Equal(85, GetRect(document, "b").Width);
    }

    [Fact]
    public void Scrollbars_OverflowAuto_OnlyWhenOverflowing()
    {
        var document = Parse("""
            <div id=a style='overflow: auto; width: 100px; height: 100px'><div id=b style='height: 300px'></div></div>
            <div id=c style='overflow: auto; width: 100px; height: 100px'><div id=d style='height: 50px'></div></div>
            """);
        Assert.Equal((85, 100), (Get(document, "a").ClientWidth, Get(document, "a").ClientHeight));
        Assert.Equal(85, GetRect(document, "b").Width);
        Assert.Equal((100, 100), (Get(document, "c").ClientWidth, Get(document, "c").ClientHeight));
        Assert.Equal(100, GetRect(document, "d").Width);
    }

    [Fact]
    public void Scrollbars_ShrinkToFitAddsTheScrollbar()
    {
        var document = Parse("<div id=a style='display: inline-block; overflow-y: scroll; height: 50px'><span style='display: inline-block; width: 40px; height: 10px'></span></div>");
        Assert.Equal(55, GetRect(document, "a").Width);
        Assert.Equal(40, Get(document, "a").ClientWidth);
    }

    [Fact]
    public void Scrollbars_AutoScrollbarOfADescendantEnlargesTheBoxesSizedFromItsContents()
    {
        // WPT css/css-flexbox/scrollbars-auto.html, css/css-overflow/inline-block-with-scrollable-descendant.html: the document is
        // laid out again when a pass displays scrollbars that the content-based sizes did not assume
        var document = Parse("""
            <div style='display: flex; align-items: flex-start'>
              <div id=a style='flex: none; overflow: auto; max-height: 50px'><div style='width: 30px; height: 200px'></div></div>
            </div>
            <div id=b style='display: inline-block'>
              <div style='overflow: auto; max-height: 50px'><div style='width: 30px; height: 200px'></div></div>
            </div>
            """);
        Assert.Equal(45, GetRect(document, "a").Width);
        Assert.Equal(45, GetRect(document, "b").Width);
    }

    [Fact(Timeout = 60_000)]
    public async Task Scrollbars_NestedScrollContainers_LaidOutInPolynomialTime()
    {
        await Task.Yield();

        // Each scroll container is 1px taller than the content box of its parent, which needs a vertical scrollbar: the parent is
        // laid out again with the scrollbar, which lays out the nested scroll containers again in a narrower space
        const int Depth = 40;
        var html = "<style>.s { overflow: auto; height: 100%; padding-bottom: 1px }</style><div style='height: 500px'>"
            + string.Concat(Enumerable.Repeat("<div class=s>", Depth)) + "<div id=last class=s></div>" + string.Concat(Enumerable.Repeat("</div>", Depth + 1));
        var document = Parse(html);

        var rect = GetRect(document, "last");
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.Equal(800 - (15 * Depth), rect.Width);
    }

    [Fact]
    public void Scrollbars_RightToLeft_VerticalScrollbarOnTheLeft()
    {
        var document = Parse("<div id=a dir=rtl style='overflow: scroll; width: 100px; height: 100px'><div id=b style='height: 10px'></div></div>");
        Assert.Equal(15, Get(document, "a").ClientLeft);
        Assert.Equal(new PhysicalRect(15, 0, 85, 10), GetRect(document, "b"));
    }

    [Fact]
    public void Scrollbars_GutterStable()
    {
        var document = Parse("""
            <div id=a style='overflow: hidden; scrollbar-gutter: stable; width: 100px; height: 100px'></div>
            <div id=b style='overflow: auto; scrollbar-gutter: stable both-edges; width: 100px; height: 100px'></div>
            <div id=c style='overflow: visible; scrollbar-gutter: stable; width: 100px; height: 100px'></div>
            """);
        Assert.Equal(85, Get(document, "a").ClientWidth);
        Assert.Equal(70, Get(document, "b").ClientWidth);
        Assert.Equal(15, Get(document, "b").ClientLeft);
        Assert.Equal(100, Get(document, "c").ClientWidth);
    }

    [Theory]
    [InlineData("auto", 85)]
    [InlineData("thin", 89)]
    [InlineData("none", 100)]
    public void Scrollbars_ScrollbarWidth(string value, int clientWidth)
    {
        var document = Parse($"<div id=a style='overflow: scroll; scrollbar-width: {value}; width: 100px; height: 100px'></div>");
        Assert.Equal(clientWidth, Get(document, "a").ClientWidth);
    }

    [Fact]
    public void Scrollbars_OverlayScrollbarsTakeNoSpace()
    {
        var document = Parse("<div id=a style='overflow: scroll; width: 100px; height: 100px'></div><div style='height: 2000px'></div>", scrollbarThickness: 0);
        Assert.Equal((100, 100), (Get(document, "a").ClientWidth, Get(document, "a").ClientHeight));
        Assert.Equal(800, document.DocumentElement!.ClientWidth);
    }

    [Fact]
    public void Viewport_ScrollbarWhenTheDocumentOverflows()
    {
        var document = Parse("<div id=a style='height: 2000px'></div>");
        Assert.Equal((785, 600), (document.DocumentElement!.ClientWidth, document.DocumentElement.ClientHeight));
        Assert.Equal(785, GetRect(document, "a").Width);
        Assert.Equal(2000, document.DocumentElement.ScrollHeight);
        Assert.Equal(800, document.DefaultView!.InnerWidth);
    }

    [Fact]
    public void Viewport_FirstLayoutAssumesTheScrollbarOfALongText()
    {
        var document = Parse("<p id=a>" + string.Concat(Enumerable.Repeat("xxxx ", 4000)) + "</p>");
        Assert.Equal((785, 600), (document.DocumentElement!.ClientWidth, document.DocumentElement.ClientHeight));
        Assert.Equal(785, GetRect(document, "a").Width);
        Assert.Equal(1, document.GetLayoutEngine().ViewportLayoutCount);
    }

    [Fact]
    public void Viewport_RemovesTheScrollbarsOfThePreviousLayoutThatNoLayoutNeeds()
    {
        // The scrollbars of the previous layout are the first guess of the next one: without the horizontal scrollbar, the
        // document needs the vertical scrollbar of a layout with the guess, but not of a layout without scrollbars
        var document = Parse("<div id=w style='width: 900px; height: 10px'></div><div style='height: 580px'></div>");
        Assert.Equal((785, 585), (document.DocumentElement!.ClientWidth, document.DocumentElement.ClientHeight));

        Get(document, "w").SetAttribute("style", "width: 100px; height: 10px");
        Assert.Equal((800, 600), (document.DocumentElement.ClientWidth, document.DocumentElement.ClientHeight));
    }

    [Fact]
    public void Viewport_FirstLayoutWithoutScrollbarWhenTheLongTextFits()
    {
        // The text is long enough for the vertical scrollbar to be assumed, but it is on a single line
        var document = Parse("<p id=a style='white-space: nowrap'>" + string.Concat(Enumerable.Repeat("xxxx ", 4000)) + "</p>");
        Assert.Equal((800, 585), (document.DocumentElement!.ClientWidth, document.DocumentElement.ClientHeight));
        Assert.Equal(800, GetRect(document, "a").Width);
    }

    [Fact]
    public void Viewport_OverflowPropagatedFromTheBody()
    {
        var document = Parse("<style>body { overflow: hidden }</style><div style='height: 2000px'></div><div id=a style='overflow: hidden; height: 10px'></div>");
        Assert.Equal(800, document.DocumentElement!.ClientWidth);

        // The body is not a scroll container: its overflow is applied to the viewport
        Assert.False(document.GetLayoutEngine().GetFragments(document.Body!)[0].IsScrollContainer);
        Assert.True(document.GetLayoutEngine().GetFragments(Get(document, "a"))[0].IsScrollContainer);
    }

    [Fact]
    public void ScrollableOverflow_PaddingInflation()
    {
        var document = Parse("""
            <style>.s { display: block; width: 100px; height: 100px; overflow: scroll; padding: 10px 5px; line-height: 0 }</style>
            <div class=s id=a><div style='position: relative; width: 0; height: 200px; margin-bottom: 50px; top: -1000px'></div></div>
            <div class=s id=b><div style='position: relative; width: 200px; height: 0; margin-right: 50px; left: -1000px'></div></div>
            <div class=s id=c><div style='width: 0; margin-bottom: 100px'><div style='height: 200px; margin-bottom: -50px'></div></div></div>
            """);
        Assert.Equal(270, Get(document, "a").ScrollHeight);
        Assert.Equal(260, Get(document, "b").ScrollWidth);
        Assert.Equal(270, Get(document, "c").ScrollHeight);
    }

    [Fact]
    public void ScrollableOverflow_UnreachableRegionIsExcluded()
    {
        var document = Parse("""
            <div id=a style='position: relative; overflow: auto; width: 200px; height: 200px'><div style='position: absolute; width: 1000px; height: 1000px; top: -1000px'></div></div>
            <div id=b dir=rtl style='position: relative; overflow: auto; width: 200px; height: 200px'><div style='position: absolute; width: 1000px; height: 100px; left: -500px'></div></div>
            """);
        Assert.Equal((200, 200), (Get(document, "a").ScrollWidth, Get(document, "a").ScrollHeight));
        Assert.Equal(700, Get(document, "b").ScrollWidth);
    }

    [Fact]
    public void ScrollableOverflow_ClipIsPerAxis()
    {
        var document = Parse("""
            <div id=outer style='overflow: hidden; width: 100px; height: 100px'>
              <div style='overflow-x: clip; width: 50px; height: 50px'><div style='width: 300px; height: 300px'></div></div>
            </div>
            <div id=outer2 style='overflow: hidden; width: 100px; height: 100px'>
              <div style='overflow: clip; overflow-clip-margin: 20px; width: 50px; height: 50px'><div style='width: 300px; height: 300px'></div></div>
            </div>
            """);
        Assert.Equal((100, 300), (Get(document, "outer").ScrollWidth, Get(document, "outer").ScrollHeight));
        Assert.Equal((100, 100), (Get(document, "outer2").ScrollWidth, Get(document, "outer2").ScrollHeight));
    }

    [Theory]
    [InlineData("<div><div style='margin-left: 8px; width: 0; height: 50px'></div></div>", 5, 100)]
    [InlineData("<div><div style='margin-left: 8px; width: 1px; height: 0'></div></div>", 5, 100)]
    [InlineData("<div><div style='margin-left: 8px; width: 1px; height: 50px'></div></div>", 9, 100)]
    [InlineData("<div style='margin-left: 8px; width: 0; height: 50px'></div>", 8, 100)]
    [InlineData("<div style='height: 20px'><div style='position: relative; top: 130px; width: 1px; height: 0'></div></div>", 5, 100)]
    public void ScrollableOverflow_IgnoresTheBoxesWithZeroArea(string contents, int scrollWidth, int scrollHeight)
    {
        // As in Blink, a box with a zero size in one axis does not extend the scrollable overflow of its ancestors; the in-flow
        // children of the scroll container extend it with their margin boxes
        var document = Parse($"<div id=s style='overflow: hidden; width: 5px; height: 100px'>{contents}</div>");
        Assert.Equal((scrollWidth, scrollHeight), (Get(document, "s").ScrollWidth, Get(document, "s").ScrollHeight));
    }

    [Fact]
    public void ScrollTop_ScrollsTheContents()
    {
        var document = Parse("<div id=a style='overflow: hidden; width: 100px; height: 100px'><div id=b style='width: 300px; height: 300px'></div></div>");
        var a = Get(document, "a");
        a.ScrollTop = 50;
        a.ScrollLeft = 1000;
        Assert.Equal(50, a.ScrollTop);
        Assert.Equal(200, a.ScrollLeft);
        Assert.Equal(new PhysicalRect(-200, -50, 300, 300), GetRect(document, "b"));

        a.ScrollTop = -10;
        Assert.Equal(0, a.ScrollTop);
        a.ScrollTop = double.NaN;
        Assert.Equal(0, a.ScrollTop);
    }

    [Fact]
    public void ScrollPosition_SurvivesAndIsClampedOnRelayout()
    {
        var document = Parse("<div id=a style='overflow: hidden; width: 100px; height: 100px'><div id=b style='height: 300px'></div></div>");
        var a = Get(document, "a");
        a.ScrollTop = 150;
        ((HtmlElement)Get(document, "b")).Style.SetProperty("width", "50px");
        Assert.Equal(150, a.ScrollTop);
        ((HtmlElement)Get(document, "b")).Style.SetProperty("height", "150px");
        Assert.Equal(50, a.ScrollTop);
        ((HtmlElement)a).Style.SetProperty("overflow", "visible");
        Assert.Equal(0, a.ScrollTop);

        // As in the browsers, the scroll position of an element that stops being a scroll container is kept
        ((HtmlElement)a).Style.SetProperty("overflow", "hidden");
        Assert.Equal(50, a.ScrollTop);
    }

    [Fact]
    public void ScrollLeft_RightToLeftIsNegative()
    {
        var document = Parse("<div id=a dir=rtl style='overflow: hidden; width: 100px; height: 100px'><div style='width: 300px; height: 10px'></div></div>");
        var a = Get(document, "a");
        Assert.Equal(0, a.ScrollLeft);
        Assert.Equal(300, a.ScrollWidth);
        a.ScrollLeft = 50;
        Assert.Equal(0, a.ScrollLeft);
        a.ScrollLeft = -500;
        Assert.Equal(-200, a.ScrollLeft);
    }

    [Fact]
    public void ScrollLeft_VerticalRlIsNegative()
    {
        var document = Parse("<div id=a style='writing-mode: vertical-rl; overflow: hidden; width: 100px; height: 100px'><div style='width: 300px; height: 10px'></div></div>");
        var a = Get(document, "a");
        a.ScrollLeft = -1000;
        Assert.Equal(-200, a.ScrollLeft);
    }

    [Fact]
    public void SingleAxisScrollContainer_HiddenClip()
    {
        var document = Parse("<div id=a style='overflow: hidden clip; width: 100px; height: 100px'><div style='width: 300px; height: 300px'></div></div>");
        var a = Get(document, "a");
        a.ScrollTop = 50;
        a.ScrollLeft = 50;
        Assert.Equal((50, 0), (a.ScrollLeft, a.ScrollTop));
    }

    [Fact]
    public void ScrollMethods_ScrollToAndScrollBy()
    {
        var document = Parse("<div id=a style='overflow: scroll; width: 100px; height: 100px'><div style='width: 1000px; height: 1000px'></div></div>");
        var a = Get(document, "a");
        Assert.True(a.ScrollTo(25, 50).IsCompleted);
        Assert.Equal((25, 50), (a.ScrollLeft, a.ScrollTop));
        _ = a.ScrollBy(new ScrollToOptions { Left = 10 });
        Assert.Equal((35, 50), (a.ScrollLeft, a.ScrollTop));
        _ = a.Scroll(new ScrollToOptions { Top = 5 });
        Assert.Equal((35, 5), (a.ScrollLeft, a.ScrollTop));
    }

    [Fact]
    public void Window_ScrollsTheViewport()
    {
        var document = Parse("<div style='height: 2000px; width: 2000px'></div><div id=f style='position: fixed; top: 10px; left: 0; width: 10px; height: 10px'></div><div id=a style='position: absolute; top: 100px; width: 10px; height: 10px'></div>");
        var window = document.DefaultView!;
        _ = window.ScrollTo(30, 40);
        Assert.Equal((30, 40), (window.ScrollX, window.ScrollY));
        Assert.Equal((30, 40), (document.DocumentElement!.ScrollLeft, document.DocumentElement.ScrollTop));
        Assert.Equal(new PhysicalRect(0, 10, 10, 10), GetRect(document, "f"));
        Assert.Equal(new PhysicalRect(-30, 60, 10, 10), GetRect(document, "a"));
        _ = window.ScrollBy(0, 100000);
        Assert.Equal(2000 - 585, window.ScrollY);
        document.DocumentElement.ScrollTop = 7;
        Assert.Equal(7, window.ScrollY);
    }

    [Fact]
    public void ScrollEvents_FiredInTheRenderingSteps()
    {
        var document = Parse("<div id=a style='overflow: scroll; width: 100px; height: 100px'><div style='height: 1000px'></div></div><div style='height: 2000px'></div>");
        var events = new List<string>();
        var a = Get(document, "a");
        a.AddEventListener("scroll", e => events.Add("a:" + e.Type + ":" + e.Bubbles));
        a.AddEventListener("scrollend", e => events.Add("a:" + e.Type));
        document.AddEventListener("scroll", e => events.Add("document:" + e.Type + ":" + e.Bubbles));
        document.DefaultView!.AddEventListener("scroll", e => events.Add("window:" + e.Type));
        a.ScrollTop = 10;
        a.ScrollTop = 20;
        _ = document.DefaultView!.ScrollTo(0, 10);
        Assert.Empty(events);
        RunFrames();
        Assert.Equal(["a:scroll:False", "a:scrollend", "document:scroll:True", "window:scroll"], events);

        // No scroll event when the position does not change
        events.Clear();
        a.ScrollTop = 20;
        RunFrames();
        Assert.Empty(events);
    }

    [Fact]
    public void SmoothScroll_AnimatedOverFrames()
    {
        var document = Parse("<div id=a style='overflow: scroll; scroll-behavior: smooth; width: 100px; height: 100px'><div style='height: 1000px'></div></div>");
        var a = Get(document, "a");
        var task = a.ScrollTo(0, 500);
        Assert.False(task.IsCompleted);
        Assert.Equal(0, a.ScrollTop);
        RunFrames();
        Assert.InRange(a.ScrollTop, 0.001, 499);
        RunFrames(30);
        Assert.Equal(500, a.ScrollTop);
        Assert.True(task.IsCompleted);

        // An instant scroll aborts a smooth scroll and resolves its promise
        task = a.Scroll(new ScrollToOptions { Top = 0, Behavior = ScrollBehavior.Smooth });
        RunFrames();
        var instant = a.Scroll(new ScrollToOptions { Top = 100, Behavior = ScrollBehavior.Instant });
        Assert.True(task.IsCompleted);
        Assert.True(instant.IsCompleted);
        Assert.Equal(100, a.ScrollTop);
    }

    [Fact]
    public void Sticky_OffsetFollowsTheScrollPosition()
    {
        var document = Parse("<div id=s style='overflow: scroll; width: 100px; height: 100px'><div style='height: 50px'></div><div id=t style='position: sticky; top: 0; height: 10px'></div><div style='height: 500px'></div></div>");
        var s = Get(document, "s");
        Assert.Equal(50, GetRect(document, "t").Y);
        s.ScrollTop = 30;
        Assert.Equal(20, GetRect(document, "t").Y);
        s.ScrollTop = 200;
        Assert.Equal(0, GetRect(document, "t").Y);
        s.ScrollTop = 0;
        Assert.Equal(50, GetRect(document, "t").Y);
    }

    [Fact]
    public void ScrollIntoViewIfNeeded_OnlyScrollsToAnElementThatIsNotVisible()
    {
#pragma warning disable WEBPLATEXP0034 // scrollIntoViewIfNeeded() is not specified
        var document = Parse("""
            <div id=s style='overflow: hidden; width: 100px; height: 100px'>
              <div style='height: 300px'></div><div id=t style='height: 20px; width: 20px'></div><div style='height: 500px'></div>
            </div>
            """);
        var s = Get(document, "s");
        var t = Get(document, "t");
        t.ScrollIntoViewIfNeeded();
        Assert.Equal(310 - 50, s.ScrollTop);

        // The element is visible
        s.ScrollTop = 290;
        t.ScrollIntoViewIfNeeded();
        Assert.Equal(290, s.ScrollTop);

        // The nearest edge
        s.ScrollTop = 0;
        t.ScrollIntoViewIfNeeded(centerIfNeeded: false);
        Assert.Equal(320 - 100, s.ScrollTop);
#pragma warning restore WEBPLATEXP0034
    }

    [Fact]
    public void ScrollIntoView_AlignsTheElement()
    {
        var document = Parse("""
            <div id=s style='overflow: scroll; width: 100px; height: 100px; scroll-padding-top: 5px'>
              <div style='height: 300px'></div><div id=t style='height: 20px; width: 20px; scroll-margin-top: 3px'></div><div style='height: 500px'></div>
            </div>
            <div style='height: 2000px'></div>
            """);
        var s = Get(document, "s");
        var t = Get(document, "t");
        _ = t.ScrollIntoView();
        Assert.Equal(300 - 5 - 3, s.ScrollTop);
        _ = t.ScrollIntoView(new ScrollIntoViewOptions { Block = ScrollLogicalPosition.End });
        Assert.Equal(320 - 85, s.ScrollTop);

        _ = t.ScrollIntoView(new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Center });
        Assert.Equal(308.5 - 45, s.ScrollTop);
        _ = t.ScrollIntoView(new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Nearest });
        Assert.Equal(308.5 - 45, s.ScrollTop);
        Assert.Equal(0, document.DefaultView!.ScrollY);
    }

    [Fact]
    public void ScrollIntoView_ScrollsTheViewport()
    {
        var document = Parse("<div style='height: 1000px'></div><div id=t style='height: 20px'></div><div style='height: 1000px'></div>");
        _ = Get(document, "t").ScrollIntoView();
        Assert.Equal(1000, document.DefaultView!.ScrollY);
        _ = Get(document, "t").ScrollIntoView(alignToTop: false);
        Assert.Equal(1020 - 600, document.DefaultView!.ScrollY);
    }

    [Fact]
    public void FragmentNavigation_ScrollsTheTargetIntoView()
    {
        var document = Load("<!DOCTYPE html><style>body { margin: 0 }</style><div style='height: 1000px'></div><div id=t style='height: 20px'></div><div style='height: 1000px'></div>", url: "https://example.com/#t");
        Assert.Equal(1000, document.DefaultView!.ScrollY);
    }

    [Fact]
    public void ScrollIntoView_InAFixedBoxDoesNotScrollTheViewport()
    {
        var document = Parse("<style>html { width: 200vw; height: 200vh }</style><div id=f style='position: fixed; top: 0; left: -200px; width: 100px; height: 100px; overflow: scroll'><div id=t style='width: 100px; height: 100px'></div><div style='height: 200vh'></div></div>");
        _ = document.DefaultView!.ScrollTo(0, 10);
        _ = Get(document, "t").ScrollIntoView(new ScrollIntoViewOptions { Behavior = ScrollBehavior.Smooth });
        RunFrames(30);
        Assert.Equal(10, document.DefaultView!.ScrollY);
    }

    [Fact]
    public void ScrollPositionOfAFrame_IsKeptWhileItsContainerIsNotRendered()
    {
        var document = Parse("<div id=w><iframe srcdoc=\"<body style='margin: 0'><div style='height: 2000px'></div>\"></iframe></div>");
        var window = ((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentWindow!;
        _ = window.ScrollTo(0, 500);
        Assert.Equal(500, window.ScrollY);

        var wrapper = (HtmlElement)Get(document, "w");
        wrapper.Style.SetProperty("display", "none");
        Assert.Equal(500, window.ScrollY);
        RunFrames(2);
        Assert.Equal(500, window.ScrollY);
        wrapper.Style.SetProperty("display", "block");
        Assert.Equal(500, window.ScrollY);
    }
}
