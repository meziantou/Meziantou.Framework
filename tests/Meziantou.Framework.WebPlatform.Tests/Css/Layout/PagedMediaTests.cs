using System.Globalization;
using System.Text.RegularExpressions;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;
using Microsoft.Extensions.Time.Testing;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Layout;

/// <summary>The paginated layout of the printed documents (https://drafts.csswg.org/css-page-3/, see <see cref="PrintSession"/>).</summary>
public sealed class PagedMediaTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    /// <summary>Pages of 400x300 with margins of 50px: the page areas are 300x200.</summary>
    private static readonly PrintOptions Options = new() { PageWidth = 400, PageHeight = 300, MarginTop = 50, MarginRight = 50, MarginBottom = 50, MarginLeft = 50 };

    public void Dispose() => _contexts.Dispose();

    /// <summary>Parses a document whose body has no margin and the 10px/1 Ahem font.</summary>
    private Document Parse(string html)
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, Viewport = new ViewportOptions { Width = 800, Height = 600 } });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>body { margin: 0; font: 10px/1 Ahem }</style>" + html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    /// <summary>Returns the rectangles of the fragments of an element in the pages: the page index and the rectangle in the page area.</summary>
    private static List<(int Page, PhysicalRect Rect)> GetPageRects(IReadOnlyList<LayoutPage> pages, Element element)
    {
        var result = new List<(int, PhysicalRect)>();
        foreach (var page in pages)
        {
            Collect(page.Content, PhysicalOffset.Zero, page.Index);
        }

        return result;

        void Collect(Fragment fragment, PhysicalOffset origin, int index)
        {
            var offset = origin + fragment.Offset;
            if (fragment is BoxFragment { Box: { Element: var owner, PseudoElement: null } } && ReferenceEquals(owner, element))
            {
                result.Add((index, new PhysicalRect(offset, fragment.Size)));
            }

            foreach (var child in fragment.ChildrenSpan)
            {
                Collect(child, offset, index);
            }
        }
    }

    [Fact]
    public void Paint_Canceled_Stops()
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><body style='margin: 0'><div style='height: 3000px'></div>");
        using var session = document.BeginPrint(PrintOptions.Default);

        // The pages are laid out before the operation is canceled: the painting of the pages checks it by itself
        Assert.True(session.GetPages().Count > 1);
        using var source = new CancellationTokenSource();
        using (RunningScript.EnterHostOperation(source.Token))
        {
            source.Cancel();
            Assert.Throws<OperationCanceledException>(() => session.Paint());
        }

        Assert.Equal(session.GetPages().Count, session.Paint().Count);
    }

    [Fact]
    public void Pages_MoreBreaksThanABlockHas()
    {
        // (the page area is 200px tall: 10 lines, and every 7th paragraph has a forced break before it)
        var document = Parse("<style>body { margin: 0 } p { margin: 0; height: 20px } .break { break-before: page }</style>"
            + string.Concat(Enumerable.Range(0, 1000).Select(i => $"<p{(i % 7 == 0 ? " class=break" : "")}>{i}</p>")));
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(143, pages.Count);
        foreach (var index in (ReadOnlySpan<int>)[0, 1, 127, 128, 129, 256, 500, 998, 999])
        {
            var (page, rect) = Assert.Single(GetPageRects(pages, document.QuerySelectorAll("p").OfType<Element>().ElementAt(index)));
            Assert.Equal(index / 7, page);
            Assert.Equal(index % 7 * 20, rect.Y);
        }

        document = Parse("<style>body { margin: 0 } p { margin: 0; height: 20px }</style>" + string.Concat(Enumerable.Range(0, 1000).Select(i => $"<p>{i}</p>")));
        using var unforcedSession = document.BeginPrint(Options);
        pages = unforcedSession.GetPages();
        Assert.Equal(100, pages.Count);
        var (lastPage, lastRect) = Assert.Single(GetPageRects(pages, document.QuerySelectorAll("p").OfType<Element>().Last()));
        Assert.Equal(99, lastPage);
        Assert.Equal(180, lastRect.Y);
    }

    [Fact]
    public void Pages_ContentIsFragmentedIntoPageAreas()
    {
        var document = Parse("<div id=a style='height: 500px'></div>");
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(3, pages.Count);
        Assert.Equal(new PhysicalRect(50, 50, 300, 200), pages[0].Geometry.PageArea);
        Assert.Equal([(0, new PhysicalRect(0, 0, 300, 200)), (1, new PhysicalRect(0, 0, 300, 200)), (2, new PhysicalRect(0, 0, 300, 100))], GetPageRects(pages, document.GetElementById("a")!));
    }

    [Fact]
    public void MarginBoxes_LongGeneratedText_IsCut()
    {
        var text = new string('a', 100_000);
        var document = Parse($$"""<style>@page { @top-left { font-size: 1px; content: '{{text}}' '{{text}}' } }</style><div style='height: 7600px'></div>""");
        using var session = document.BeginPrint(Options);
        var lengths = session.GetPages().Select(page => GetTextLength(Assert.Single(page.MarginBoxes!))).ToArray();
        Assert.Equal(38, lengths.Length);
        Assert.Equal(GeneratedTextBudget.MaxLength, lengths[0]);
        Assert.Equal(GeneratedTextBudget.FreeLength, lengths[^1]);
        Assert.Equal(GeneratedTextBudget.MaxTotalLength, lengths.Sum(length => length - GeneratedTextBudget.FreeLength));

        static int GetTextLength(BoxFragment fragment)
        {
            var length = 0;
            foreach (var child in fragment.Box.Children)
            {
                length += Assert.IsType<TextRun>(child).Text.Length;
            }

            return length;
        }
    }

    [Fact]
    public void MarginBoxes_GeneratedTextCutBeforeASurrogatePair_HasNoOtherText()
    {
        var text = new string('a', GeneratedTextBudget.MaxLength - 1);
        var document = Parse($$"""<style>@page { @top-left { font-size: 1px; content: '{{text}}😀' 'b' } }</style>""");
        using var session = document.BeginPrint(Options);
        var box = Assert.Single(Assert.Single(session.GetPages()).MarginBoxes!).Box;
        var generated = "";
        foreach (var child in box.Children)
        {
            generated += Assert.IsType<TextRun>(child).Text.ToString();
        }

        Assert.Equal(text, generated);
    }

    [Theory]
    // The margin at the end of the document, also collapsed with the margins of its ancestors
    [InlineData("<p id=a style='margin-bottom: 200px'>", 1)]
    [InlineData("<div><div style='margin-bottom: 200px'><p id=a></div></div>", 1)]
    [InlineData("<div><div><p id=a style='margin-bottom: 200px'></div></div>", 1)]
    [InlineData("<p id=a style='margin-bottom: 900px'>", 1)]
    [InlineData("<style>body { margin-bottom: 200px }</style><p id=a>", 1)]
    [InlineData("<div style='display: flow-root'><div><p id=a style='margin-bottom: 200px'></div></div>", 1)]
    // The margins between two boxes
    [InlineData("<div><p id=a style='margin-bottom: 40px'></div><p id=b>", 2)]
    [InlineData("<div><p id=a style='margin-bottom: 900px'></div><p id=b>", 2)]
    [InlineData("<p id=a><div><p id=b style='margin-top: 40px'></div>", 2)]
    // As in Chromium, the minimum height and the margin in a flex item are not truncated at the end of the document
    [InlineData("<style>body { min-height: 250px }</style><p id=a style='margin-bottom: 200px'>", 2)]
    [InlineData("<div style='display: flex'><div><p id=a style='margin-bottom: 200px'></div></div>", 2)]
    public void Pages_MarginsAreTruncatedAtUnforcedBreaks(string content, int expectedPageCount)
    {
        // https://drafts.csswg.org/css-break-3/#break-margins: the expected pages are the ones of Chromium
        var document = Parse("<style>p { margin: 0; width: 100px; height: 20px }</style><div style='height: 150px'></div>" + content);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(expectedPageCount, pages.Count);
        Assert.Equal([(0, new PhysicalRect(0, 150, 100, 20))], GetPageRects(pages, document.GetElementById("a")!));
        if (document.GetElementById("b") is { } next)
        {
            Assert.Equal([(1, new PhysicalRect(0, 0, 100, 20))], GetPageRects(pages, next));
        }
    }

    [Fact]
    public void Pages_PrintMediaTypeAndViewportUnits()
    {
        // The media queries match print; the viewport-relative lengths refer to the page area of the first page
        var document = Parse("<style>@media print { #a { width: 50vw; height: 25vh } }</style><div id=a></div>");
        using (var session = document.BeginPrint(Options))
        {
            var pages = session.GetPages();
            Assert.Equal([(0, new PhysicalRect(0, 0, 150, 50))], GetPageRects(pages, document.GetElementById("a")!));
        }

        // The screen is not styled again: the element has no size
        Assert.Equal(0, document.GetElementById("a")!.GetBoundingClientRect().Height);
    }

    [Fact]
    public void Pages_ForcedBreaksAndPageRules()
    {
        // @page size and margins, :first; break-before: page
        var document = Parse("""
            <style>
              @page { size: 200px 100px; margin: 10px }
              @page :first { margin-top: 20px; margin-bottom: 20px }
            </style>
            <div id=a style='height: 10px'></div>
            <div id=b style='height: 10px; break-before: page'></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal(new PhysicalSize(200, 100), pages[0].Geometry.PageSize);
        Assert.Equal(new PhysicalRect(10, 20, 180, 60), pages[0].Geometry.PageArea);
        Assert.Equal(new PhysicalRect(10, 10, 180, 80), pages[1].Geometry.PageArea);
        Assert.Equal([(1, new PhysicalRect(0, 0, 180, 10))], GetPageRects(pages, document.GetElementById("b")!));
    }

    [Fact]
    public void Pages_NamedPagesForceBreaks()
    {
        // https://drafts.csswg.org/css-page-3/#using-named-pages: a change of page name forces a page break
        var document = Parse("""
            <style>@page wide { size: 400px 200px }</style>
            <div style='height: 10px'></div>
            <div id=a style='page: wide; height: 10px'></div>
            <div style='page: wide; height: 10px'></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(["", "wide"], pages.Select(page => page.Name));
        Assert.Equal(new PhysicalSize(400, 200), pages[1].Geometry.PageSize);
        Assert.Equal(1, Assert.Single(GetPageRects(pages, document.GetElementById("a")!)).Page);
    }

    [Fact]
    public void Pages_ForcedBreaksAtTheStartOfAPageAreIgnored()
    {
        // As in Gecko, the forced breaks after boxes without block size at the start of a page do not start another page (the
        // page would only contain these boxes)
        var document = Parse("""
            <div style='height: 10px'></div>
            <div style='page: b; height: 0'></div>
            <div style='page: c; height: 0; break-after: page'></div>
            <div id=a style='page: d; height: 10px'></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(1, new PhysicalRect(0, 0, 300, 10))], GetPageRects(pages, document.GetElementById("a")!));
    }

    [Fact]
    public void Pages_FloatBeforeForcedBreakStaysInItsPage()
    {
        // As in Blink, a float whose margin box crosses a forced break stays in the page of its position in the content, and the
        // content after the break is not laid out beside it
        var document = Parse("""
            <div id=a style='float: right; width: 10px; height: 10px; margin-top: 100px'></div>
            <div style='height: 10px'></div>
            <div style='break-before: page'><div id=b style='float: right; width: 10px; height: 10px'></div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(0, new PhysicalRect(290, 100, 10, 10))], GetPageRects(pages, document.GetElementById("a")!));
        Assert.Equal([(1, new PhysicalRect(290, 0, 10, 10))], GetPageRects(pages, document.GetElementById("b")!));
    }

    [Fact]
    public void Pages_StaticPositionBeforeForcedBreak()
    {
        // As in Blink, an absolutely positioned box whose static position is in the block-start margin preserved after a forced
        // break, before the box after the break in the content, is in the page before the break
        var document = Parse("""
            <div style='height: 10px; margin-bottom: 20px'></div>
            <div id=a style='position: absolute; width: 10px; height: 10px'></div>
            <div style='break-before: page; margin-top: 20px; height: 10px'></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(0, new PhysicalRect(0, 30, 10, 10))], GetPageRects(pages, document.GetElementById("a")!));
    }

    [Fact]
    public void Pages_PageMarginSafety()
    {
        // https://drafts.csswg.org/css-page-3/#page-margin-safety: clamp keeps the margins at least the safe printable inset,
        // add adds the inset to them; without the descriptor, the inset does not change the margins
        var document = Parse("""
            <style>
              @page { margin: 10px 30px 0 0 }
              @page :first { page-margin-safety: clamp }
              @page wide { page-margin-safety: add }
            </style>
            <div style='height: 10px'></div>
            <div style='page: wide; height: 10px'></div>
            <div style='page: plain; height: 10px'></div>
            """);
        using var session = document.BeginPrint(Options with { SafePrintableInset = 20 });
        var pages = session.GetPages();
        Assert.Equal(new PhysicalRect(20, 20, 350, 260), pages[0].Geometry.PageArea);
        Assert.Equal(new PhysicalRect(20, 30, 330, 250), pages[1].Geometry.PageArea);
        Assert.Equal(new PhysicalRect(0, 10, 370, 290), pages[2].Geometry.PageArea);
    }

    [Fact]
    public void Pages_BreakToRightPageInsertsBlankPage()
    {
        // The first page is a right page: a break to a right page after it inserts a blank left page
        var document = Parse("<div style='height: 10px'></div><div id=a style='height: 10px; break-before: right'></div>");
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([false, true, false], pages.Select(page => page.IsBlank));
        Assert.Equal([false, true, false], pages.Select(page => page.IsLeft));
        Assert.Equal(2, Assert.Single(GetPageRects(pages, document.GetElementById("a")!)).Page);
    }

    [Fact]
    public void Pages_FixedPositionedBoxesAreRepeated()
    {
        var document = Parse("<div style='height: 300px'></div><div id=a style='position: fixed; right: 0; bottom: 0; width: 10px; height: 10px'></div>");
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(0, new PhysicalRect(290, 190, 10, 10)), (1, new PhysicalRect(290, 190, 10, 10))], GetPageRects(pages, document.GetElementById("a")!));
    }

    [Fact]
    public void Pages_MonolithicContentIsSliced()
    {
        // A monolithic box taller than a page is sliced: the next page shows the rest of it, and the content after it follows it
        var document = Parse("<div id=a style='contain: size; height: 300px'></div><div id=b style='height: 10px'></div>");
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(0, new PhysicalRect(0, 0, 300, 300)), (1, new PhysicalRect(0, -200, 300, 300))], GetPageRects(pages, document.GetElementById("a")!));
        Assert.Equal([(1, new PhysicalRect(0, 100, 300, 10))], GetPageRects(pages, document.GetElementById("b")!));
    }

    [Fact]
    public void Pages_MonolithicContentAfterBordersIsSliced()
    {
        // As in Blink, the break after the block-start border of a box that starts the page is not a possible break: the
        // monolithic content that does not fit stays in the page and is sliced
        var document = Parse("<div style='border-top: 5px solid'><div id=a style='contain: size; height: 300px'></div></div>");
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(0, new PhysicalRect(0, 5, 300, 300)), (1, new PhysicalRect(0, -195, 300, 300))], GetPageRects(pages, document.GetElementById("a")!));
    }

    [Fact]
    public void Pages_GridLanesItemsArePlacedAgainInTheNextPage()
    {
        // The third item cannot be broken and does not fit in the first page: it is pushed, and its track is closed (the fourth
        // item is placed in the other track); the pushed item is placed again in the next page, in its first track
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-columns: 25px 25px'>
              <div id=a style='height: 150px'></div>
              <div id=b style='height: 120px'></div>
              <div id=c style='height: 100px; break-inside: avoid-page'></div>
              <div id=d style='height: 20px'></div>
            </div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(0, new PhysicalRect(0, 150, 25, 20))], GetPageRects(pages, document.GetElementById("d")!));
        Assert.Equal([(1, new PhysicalRect(0, 0, 25, 100))], GetPageRects(pages, document.GetElementById("c")!));
    }

    [Fact]
    public void Pages_GridLanesItemsHaveThePageBreaks()
    {
        // In the pages, break-before: page forces a break before an item of a grid lanes container and break-before: column does not
        var document = Parse("""
            <div style='display: grid-lanes; grid-template-columns: 25px'>
              <div style='height: 150px'></div>
              <div id=b style='height: 30px; break-before: column'></div>
              <div id=c style='height: 30px; break-before: page'></div>
            </div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(0, new PhysicalRect(0, 150, 25, 30))], GetPageRects(pages, document.GetElementById("b")!));
        Assert.Equal([(1, new PhysicalRect(0, 0, 25, 30))], GetPageRects(pages, document.GetElementById("c")!));
    }

    [Fact]
    public void Pages_MarginBoxesWithPageCounters()
    {
        var document = Parse("""
            <style>@page { @bottom-center { content: "Page " counter(page) " of " counter(pages) } }</style>
            <div style='height: 10px'></div><div style='height: 10px; break-before: page'></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        var box = Assert.Single(pages[1].MarginBoxes!);
        var text = Assert.IsType<TextRun>(box.Box.FirstChild);
        Assert.Equal("Page 2 of 2", text.Data);

        // The bottom-center box is the only box of the bottom edge: it fills the edge between the corners, in the bottom margin
        Assert.Equal(new PhysicalRect(50, 250, 300, 50), new PhysicalRect(box.Offset, box.Size));
    }

    [Fact]
    public void Pages_PageBoxSizedByWidthAndHeight()
    {
        // The automatic margins center the page box in the page sheet; without automatic margin, the page sheet is resized to
        // contain the page box and its margins
        var document = Parse("""
            <style>
              @page { size: 400px 300px; width: 200px; height: 100px; margin: auto }
              @page small { width: 200px; height: 100px; margin: 10px }
            </style>
            <div style='height: 10px'></div><div style='height: 10px; page: small'></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal(new PhysicalSize(400, 300), pages[0].Geometry.PageSize);
        Assert.Equal(new PhysicalRect(100, 100, 200, 100), pages[0].Geometry.PageArea);
        Assert.Equal(new PhysicalSize(220, 120), pages[1].Geometry.PageSize);
        Assert.Equal(new PhysicalRect(10, 10, 200, 100), pages[1].Geometry.PageArea);
    }

    [Fact]
    public void Pages_PageContextCounters()
    {
        // The page context inherits the counters of the root element; a counter reset by a page is a counter of that page only
        var document = Parse("""
            <style>
              html { counter-reset: foo 10 }
              @page { counter-increment: foo; @top-center { content: counter(foo) "/" counter(page) } }
              @page :first { counter-reset: foo 1 }
            </style>
            <div style='height: 10px'></div><div style='height: 10px; break-before: page'></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(["2/1", "11/2"], pages.Select(page => Assert.IsType<TextRun>(Assert.Single(page.MarginBoxes!).Box.FirstChild).Data));
    }

    [Fact]
    public void Pages_PageOrientationRotatesThePrintedPage()
    {
        var document = Parse("<style>@page { size: 400px 300px; page-orientation: rotate-right }</style><div style='height: 10px'></div>");
        using var session = document.BeginPrint(Options);
        var page = Assert.Single(session.Paint());
        Assert.Equal(new PhysicalSize(300, 400), page.Size);
    }

    [Theory]
    [InlineData("", 30)]
    [InlineData("height: 600px", 80)]
    public void Pages_ClonedBoxStartsAnotherFragmentAfterSlicedMonolithicContent(string style, double lastBlockSize)
    {
        // The monolithic content ends at 60px in the second page: the box ends there, and starts again in the rest of the page.
        // The edges repeated there do not consume its specified height
        var document = Parse($"""
            <div id=b style='box-decoration-break: clone; border: solid; border-width: 10px 0; {style}'>
              <div id=m style='contain: size; height: 250px'></div>
              <div id=a style='height: 300px'></div>
            </div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(
            [(0, new PhysicalRect(0, 0, 300, 200)), (1, new PhysicalRect(0, 0, 300, 200)), (2, new PhysicalRect(0, 0, 300, 200)), (3, new PhysicalRect(0, 0, 300, lastBlockSize))],
            GetPageRects(pages, document.GetElementById("b")!));
        Assert.Equal(
            [(1, new PhysicalRect(0, 80, 300, 110)), (2, new PhysicalRect(0, 10, 300, 180)), (3, new PhysicalRect(0, 10, 300, 10))],
            GetPageRects(pages, document.GetElementById("a")!));

        var parts = Find(pages[1].Content)!.DecorationParts!;
        Assert.Equal(2, parts.Length);
        Assert.Equal((0, 70, 0, 10), (parts[0].Offset.Y, parts[0].Fragment.Size.Height, parts[0].Fragment.Border.Top, parts[0].Fragment.Border.Bottom));
        Assert.Equal((70, 130, 10, 10), (parts[1].Offset.Y, parts[1].Fragment.Size.Height, parts[1].Fragment.Border.Top, parts[1].Fragment.Border.Bottom));
        Assert.Null(Find(pages[0].Content)!.DecorationParts);
        Assert.Null(Find(pages[2].Content)!.DecorationParts);

        BoxFragment? Find(Fragment fragment)
        {
            if (fragment is BoxFragment box && box.Box.Element?.Id == "b")
                return box;

            foreach (var child in fragment.ChildrenSpan)
            {
                if (Find(child) is { } result)
                    return result;
            }

            return null;
        }
    }

    [Fact]
    public void Pages_ContentOverflowingMonolithicBoxAddsPages()
    {
        // The content that overflows a monolithic box continues in new pages
        var document = Parse("<div id=a style='contain: size; height: 100px'><div style='height: 500px'></div></div>");
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(3, pages.Count);
        Assert.Equal([(0, new PhysicalRect(0, 0, 300, 100)), (1, new PhysicalRect(0, -200, 300, 100)), (2, new PhysicalRect(0, -400, 300, 100))], GetPageRects(pages, document.GetElementById("a")!));
    }

    [Fact]
    public void Pages_CopiesOfMonolithicBoxInNextPagesAreLimited()
    {
        // A monolithic box of 5,001 fragments whose content overflows into 500 pages is copied in each page where its content is:
        // the copies stop when they reach the limit of the copied fragments, the next pages are printed without it
        var children = string.Concat(Enumerable.Repeat("<div style='height: 20px'></div>", 5000));
        var document = Parse($"<div id=a style='contain: size; height: 100px'>{children}</div>");
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(500, pages.Count);
        var rects = GetPageRects(pages, document.GetElementById("a")!);
        var copies = FragmentSlicer.MaxClonedFragments / 5001;
        Assert.Equal(copies + 1, rects.Count);
        Assert.Equal((copies, new PhysicalRect(0, -200 * copies, 300, 100)), rects[^1]);
    }

    [Fact]
    public void Pages_ContentOfPagesOfAnotherInlineSizeIsLaidOutInThem()
    {
        // The content of the named page is laid out in its page area (500px wide): its percentages and automatic widths resolve
        // against it; the content after it, in the default page area again
        var document = Parse("""
            <style>@page { size: 400px 300px; margin: 0 } @page wide { size: 500px 300px }</style>
            <div id=a style='width: 50%; height: 10px'></div>
            <div id=b style='page: wide; width: 50%; height: 10px'></div>
            <div id=c style='height: 10px'></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(3, pages.Count);
        Assert.Equal([(0, new PhysicalRect(0, 0, 200, 10))], GetPageRects(pages, document.GetElementById("a")!));
        Assert.Equal([(1, new PhysicalRect(0, 0, 250, 10))], GetPageRects(pages, document.GetElementById("b")!));
        Assert.Equal([(2, new PhysicalRect(0, 0, 400, 10))], GetPageRects(pages, document.GetElementById("c")!));
    }

    [Fact]
    public void Pages_ManyPagesOfAlternatingInlineSizes_AreLaidOutABoundedNumberOfTimes()
    {
        // Each page of another inline size starts a segment, which lays out the whole document again: past a number of segments,
        // the next pages are laid out in the inline size of the last segment (the page area of the page b, 500px wide)
        const int Count = 400;
        var html = new System.Text.StringBuilder("<style>@page a { size: 400px 300px; margin: 0 } @page b { size: 500px 300px; margin: 0 }</style>");
        for (var i = 0; i < Count; i++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<div id=d{i} style='page: {(i % 2 == 0 ? "a" : "b")}; width: 50%; height: 10px'></div>");
        }

        var document = Parse(html.ToString());
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.InRange(document.GetLayoutEngine().ViewportLayoutCount, 1, LayoutEngine.MaxPageSegmentLayouts);
        Assert.Equal(Count, pages.Count);
        Assert.Equal([(0, new PhysicalRect(0, 0, 200, 10))], GetPageRects(pages, document.GetElementById("d0")!));
        Assert.Equal([(1, new PhysicalRect(0, 0, 250, 10))], GetPageRects(pages, document.GetElementById("d1")!));
        Assert.Equal([(Count - 2, new PhysicalRect(0, 0, 250, 10))], GetPageRects(pages, document.GetElementById("d" + (Count - 2).ToString(CultureInfo.InvariantCulture))!));
        Assert.Equal([(Count - 1, new PhysicalRect(0, 0, 250, 10))], GetPageRects(pages, document.GetElementById("d" + (Count - 1).ToString(CultureInfo.InvariantCulture))!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("html { height: 100% }")]
    [InlineData("html, body { height: 100% }")]
    [InlineData("html { min-height: 100% }")]
    public void Pages_ContentOverflowingTheRootIsLaidOutInTheWidthOfTheNextPages(string style)
    {
        // The first page has no margin (its page area is 400px wide), the next ones have 50px margins (300px wide): the
        // paragraphs that overflow a root element as tall as the first page area are laid out again in the page areas of the
        // next pages (https://github.com/meziantou/Meziantou.Framework/issues/6565)
        var words = string.Join(' ', Enumerable.Repeat("XXXXXXXXX", 80));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 50px } @page :first { margin: 0 } {{style}}</style>
            <p id=p0 style='margin: 0'>{{words}}</p><p id=p1 style='margin: 0'>{{words}}</p><p id=p2 style='margin: 0'>{{words}}</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.True(pages.Count > 1);
        foreach (var id in (string[])["p0", "p1", "p2"])
        {
            foreach (var (page, rect) in GetPageRects(pages, document.GetElementById(id)!))
            {
                Assert.Equal(page == 0 ? 400 : 300, rect.Width);
            }
        }

        Assert.Equal(240, pages.Sum(page => CountWords(page.Content)));
    }

    [Theory]
    [InlineData("", "", false)]
    [InlineData("html { height: 100% }", "", false)]
    [InlineData("html, body { height: 100% }", "", false)]
    [InlineData("", "break-before: page", false)]
    [InlineData("html { height: 100% }", "break-before: page", false)]
    [InlineData("html, body { height: 100% }", "break-before: page", false)]
    [InlineData("html { min-height: 100% }", "break-before: page", false)]
    [InlineData("", "break-before: page", true)]
    [InlineData("html { height: 100% }", "break-before: page", true)]
    [InlineData("html, body { height: 100% }", "break-before: page", true)]
    [InlineData("html, body { height: 100% } body { margin: 8px 0 }", "break-before: page", false)]
    [InlineData("html, body { height: 100% } body { margin: 8px 0 }", "break-before: page", true)]
    public void Pages_ContentOverflowingTheRootAfterAForcedBreakIsLaidOutInTheWidthOfItsPage(string style, string paragraphStyle, bool isInBlock)
    {
        // The left pages have a 100px left margin (their page areas are 250px wide), the right ones 50px margins (300px wide):
        // the paragraph that starts the second page (a left page) is laid out in its page area, also when it overflows a root
        // element as tall as the first page area and starts after a forced break
        var words = string.Join(' ', Enumerable.Repeat("XXXXXXXXX", 40));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 50px } @page :left { margin-left: 100px } {{style}}</style>
            <p id=p0 style='margin: 0'>XXXXXXXXX</p>{{(isInBlock ? "<div>" : "")}}<p id=p1 style='margin: 0; {{paragraphStyle}}'>{{words}}</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        foreach (var (page, rect) in GetPageRects(pages, document.GetElementById("p1")!))
        {
            Assert.Equal(page % 2 == 0 ? 300 : 250, rect.Width);
        }

        Assert.Equal(41, pages.Sum(page => CountWords(page.Content)));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(10)]
    [InlineData(25)]
    [InlineData(75)]
    [InlineData(80)]
    [InlineData(95)]
    [InlineData(145)]
    [InlineData(150)]
    [InlineData(165)]
    public void Pages_FloatPrintedBeforeAPageOfAnotherWidthIsNotPrintedAgain(int leadHeight)
    {
        // The left pages have a 100px left margin (their page areas are 250px wide), the right ones 50px margins (300px wide):
        // the content of each page of another width is laid out again in its page area, where a float that precedes it and is
        // printed in the previous page is not placed again (it is printed once, and the lines after the break are not beside it)
        var words = string.Join(' ', Enumerable.Repeat("XXXXXXXXX", 12));
        var content = string.Concat(Enumerable.Range(0, 6).Select(i => $"<div id=f{i} style='float: right; width: 80px; height: 60px; break-inside: avoid'></div><p style='margin: 0 0 10px'>{words}</p>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 50px } @page :left { margin-left: 100px }</style>
            <div style='height: {{leadHeight}}px'></div>{{content}}
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.True(pages.Count > 2);
        for (var i = 0; i < 6; i++)
        {
            Assert.Single(GetPageRects(pages, document.GetElementById($"f{i}")!));
        }

        Assert.Equal(72, pages.Sum(page => CountWords(page.Content)));
    }

    [Fact]
    public void Pages_ParagraphResumedAtTheTopOfAPageOfAnotherWidthIsNotPrintedAgain()
    {
        // The pages are 383px wide (the first one), 349px (the left ones) and 400px (the others). The second page has the rest of
        // the float f2, broken by its break: it keeps the layout of the first page until the first line of p3, and p3 continues
        // after that line in its width. The page breaks before the rest of p3 (its orphans), at its top: the third page continues
        // p3 after the same line, and does not print it from its start again
        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
        var document = Parse($$"""
            <style>@page { size: 400px 132px; margin: 0 } @page :first { margin-right: 17px } @page :left { margin-left: 51px }</style>
            <div id=f0 style='float: left; width: 110px; height: 67px; break-inside: avoid'></div><p id=p0 style='margin: 0 0 14px'>{{Words(20)}}</p>
            <div id=f1 style='float: left; width: 40px; height: 67px'></div><p id=p1 style='margin: 0 0 2px'>{{Words(15)}}</p>
            <div id=f2 style='float: left; width: 110px; height: 67px; break-inside: avoid'></div><p id=p2 style='margin: 0 0 14px'>{{Words(15)}}</p>
            <div id=f3 style='float: left; width: 110px; height: 67px; break-inside: avoid'></div><p id=p3 style='margin: 0 0 14px'>{{Words(29)}}</p>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 400, PageHeight = 132 });
        var pages = session.GetPages();
        Assert.Equal(3, pages.Count);
        Assert.Single(GetPageRects(pages, document.GetElementById("f3")!));
        Assert.Equal(79, pages.Sum(page => CountWords(page.Content)));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("html { height: 100% }", "")]
    [InlineData("html, body { height: 100% }", "")]
    [InlineData("html, body { height: 100% }", "break-after: page")]
    [InlineData("html, body { height: 100% }", "height: 100vh")]
    [InlineData("html, body { height: 100% }", "height: 100vh; break-after: page")]
    public void Pages_ContentAfterACoverPageOfAnotherWidthIsPrinted(string style, string coverStyle)
    {
        // A cover page without margin (a page area of 400x300), then pages with 50px margins (300x200): the paragraphs that
        // overflow a root as tall as the first page area are all printed, in the page areas of the next pages
        var words = string.Join(' ', Enumerable.Repeat("XXXXXXXXX", 30));
        var paragraphs = string.Concat(Enumerable.Range(0, 12).Select(i => $"<p id=p{i} style='margin: 0 0 10px'>{words}</p>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 50px } @page :first { margin: 0 } {{style}}</style>
            <section style='{{coverStyle}}'>XXXXXXXXX</section>{{paragraphs}}
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(361, pages.Sum(page => CountWords(page.Content)));
        for (var i = 0; i < 12; i++)
        {
            foreach (var (page, rect) in GetPageRects(pages, document.GetElementById("p" + i.ToString(CultureInfo.InvariantCulture))!))
            {
                Assert.Equal(page == 0 ? 400 : 300, rect.Width);
                Assert.True(rect.Bottom <= (page == 0 ? 300 : 200) + 0.01, $"The paragraph {i} overflows the page {page}: {rect}");
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("html { height: 100% }")]
    [InlineData("html { height: 100vh }")]
    [InlineData("html, body { height: 100% }")]
    public void Pages_ContentOverflowingTheRootIsLaidOutInTheWidthOfEachPage(string style)
    {
        // The first page has no margin and is shorter than the next pages (its page area is 400x150), the left pages have a
        // 100px left margin (250x200), the right ones 50px margins (300x200): the paragraph that overflows a root element as
        // tall as the first page area is laid out again in the page area of each page (each page after the second one starts
        // after the end of the root in the strip of the previous page)
        var words = string.Join(' ', Enumerable.Repeat("XXXXXXXXX", 400));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 50px } @page :first { size: 400px 150px; margin: 0 } @page :left { margin-left: 100px } {{style}}</style>
            <p id=p style='margin: 0'>{{words}}</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        var rects = GetPageRects(pages, document.GetElementById("p")!);
        Assert.True(rects.Count > 3);
        foreach (var (page, rect) in rects)
        {
            Assert.Equal(page == 0 ? 400 : page % 2 == 1 ? 250 : 300, rect.Width);
            Assert.True(rect.Bottom <= (page == 0 ? 150 : 200) + 0.01, $"The paragraph overflows the page {page}: {rect}");
        }

        Assert.Equal(400, pages.Sum(page => CountWords(page.Content)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("html, body { height: 100% }")]
    public void Pages_ColumnFlexItemBrokenBeforeTheEndOfAPageIsLaidOutInTheWidthOfTheNextPages(string style)
    {
        // The paragraph is an item of a column flex container, after a box of 5px: its lines break 5px before the end of the
        // first page (400px wide, without margin), and the lines after the break are laid out in the page areas of the next
        // pages (300px wide), without repeating or skipping a word
        var words = string.Join(' ', Enumerable.Repeat("XXXXXXXXX", 160));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 50px } @page :first { margin: 0 } body { display: flex; flex-direction: column } {{style}}</style>
            <div style='height: 5px; flex: none'></div><p id=p style='margin: 0; flex: none'>{{words}}</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        var rects = GetPageRects(pages, document.GetElementById("p")!);
        Assert.True(rects.Count > 1);
        foreach (var (page, rect) in rects)
        {
            Assert.Equal(page == 0 ? 400 : 300, rect.Width);
        }

        Assert.Equal(160, pages.Sum(page => CountWords(page.Content)));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("", "<p></p><p></p>")]
    [InlineData("html, body { height: 100% }", "")]
    [InlineData("html, body { height: 100% }", "<p></p><p></p>")]
    [InlineData("body { height: 300px }", "<p></p>")]
    public void Pages_BlockEndMarginOfTheLastParagraphIsTruncatedAtTheEndOfTheLastPage(string style, string after)
    {
        // The second paragraph fills the second page (300px), and its block-end margin, collapsed with the margins of the empty
        // paragraphs after it, ends after the page: the margin is truncated at the end of the last page (also when it overflows a
        // body as tall as the first page), so the last line stays on the second page
        var lines = string.Concat(Enumerable.Repeat("<i></i>", 29));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } body { margin: 0 } p { margin: 0 0 20px } i { display: inline-block; vertical-align: top; width: 390px; height: 10px } {{style}}</style>
            <p style='height: 280px'></p><p>{{lines}}<i id=last></i></p>{{after}}
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(1, new PhysicalRect(0, 290, 390, 10))], GetPageRects(pages, document.GetElementById("last")!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("html, body { height: 100% }")]
    public void Pages_LastLineOfABlockOverlappedByTheMarginOfTheLastBlockIsNotTruncated(string style)
    {
        // The last block is pulled up by a negative margin: the end of its block-end margin is the end of the content, but the
        // first block ends in that margin, so it is not a margin that the end of the last page truncates
        var lines = string.Concat(Enumerable.Repeat("<i></i>", 61));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } body { margin: 0 } i { display: inline-block; vertical-align: top; width: 390px; height: 10px } {{style}}</style>
            <div>{{lines}}<i id=last></i></div><div style='height: 20px; margin: -40px 0 20px'></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(3, pages.Count);
        Assert.Equal([(2, new PhysicalRect(0, 10, 390, 10))], GetPageRects(pages, document.GetElementById("last")!));
    }

    [Theory]
    [InlineData("", "<div style='height: 290px; flex: none'></div>", "")]
    [InlineData("html, body { height: 100% }", "<div style='height: 290px; flex: none'></div>", "")]
    [InlineData("html { height: 100% } body { min-height: 100% }", "<div style='height: 290px; flex: none'></div>", "")]
    [InlineData("html, body { height: 100vh }", "<div style='height: 290px; flex: none'></div>", "")]
    [InlineData("", "<div style='height: 50px; flex: none'></div>", "break-before: page")]
    [InlineData("html, body { height: 100% }", "<div style='height: 50px; flex: none'></div>", "break-before: page")]
    [InlineData("", "<div style='flex: none'><p style='margin: 0; height: 290px'></p></div>", "")]
    [InlineData("html, body { height: 100% }", "<div style='flex: none'><p style='margin: 0; height: 290px'></p></div>", "")]
    [InlineData("html, body { height: 100% } body { margin: 8px 0 }", "<div style='height: 290px; flex: none'></div>", "")]
    [InlineData("html, body { height: 100% } body { margin: 8px 0 }", "<div style='height: 280px; flex: none'></div>", "")]
    [InlineData("html, body { height: 100% } body { margin: 8px 0 }", "<div style='height: 296px; flex: none'></div>", "")]
    [InlineData("body { margin: 8px 0 }", "<div style='height: 296px; flex: none'></div>", "")]
    [InlineData("html { height: 100% } body { margin: 8px 0 }", "<div style='height: 296px; flex: none'></div>", "")]
    [InlineData("body { margin: 8px 0; height: 300px }", "<div style='height: 296px; flex: none'></div>", "")]
    [InlineData("body { margin: 8px 0; display: block }", "<div style='height: 296px'></div>", "")]
    [InlineData("html, body { height: 100% } body { margin: 8px 0; display: block }", "<div style='height: 296px'></div>", "")]
    [InlineData("body { margin: 8px 0; display: block }", "<div style='display: flow-root'><p style='margin: 0 0 10px; height: 288px'></p></div>", "")]
    [InlineData("html, body { height: 100% } body { margin: 8px 0 }", "<div style='flex: none'><p style='margin: 0 0 10px; height: 280px'></p></div>", "")]
    [InlineData("html { height: 100% } body { margin: 8px 0; height: 100% }", "<div style='height: 290px; flex: none'></div>", "")]
    public void Pages_ParagraphAfterTheBreakOfAPageIsLaidOutInTheWidthOfTheNextPages(string style, string before, string paragraphStyle)
    {
        // The body is a column flex container (or a block container), and the page breaks between two of its items, or in the
        // empty rest of the item before the paragraph (a box taller than its content, or that contains the block-end margin of its
        // last child): the paragraph after the break is laid out in the page areas of the next pages (300px wide, the first page
        // is 400px wide), without repeating or skipping a word, and its lines stay in the page areas
        var words = string.Join(' ', Enumerable.Repeat("XXXXXXXXX", 160));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 50px } @page :first { margin: 0 } body { margin: 0; display: flex; flex-direction: column } {{style}}</style>
            {{before}}<p id=p style='margin: 0; flex: none; {{paragraphStyle}}'>{{words}}</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        var rects = GetPageRects(pages, document.GetElementById("p")!);
        Assert.True(rects.Count > 1);
        foreach (var (page, rect) in rects)
        {
            Assert.Equal(page == 0 ? 400 : 300, rect.Width);
            Assert.True(rect.Bottom <= (page == 0 ? 300 : 200) + 0.01, $"The paragraph overflows the page {page}: {rect}");
        }

        Assert.Equal(160, pages.Sum(page => CountWords(page.Content)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("body { min-height: 100vh }")]
    [InlineData("body { min-height: 100% } html { height: 100% }")]
    [InlineData("body { min-height: 300px }")]
    [InlineData("html { min-height: 100vh }")]
    public void Pages_BoxBeforeAForcedBreakAfterThePageAreaStaysInThePage(string style)
    {
        // The second box ends 2px before the end of the page area, its block-end margin after it: the forced break before the
        // third box is the break between them, where the margin is truncated. The body is as tall as the page area (or taller,
        // with its margins): the second box stays in the first page, the third one starts the second page
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } body { margin: 8px 0 } div { margin: 0 0 10px } {{style}}</style>
            <div id=a style='height: 200px'></div><div id=b style='height: 80px'></div><div id=c style='height: 20px; break-before: page'></div>
            """);
        using var session = document.BeginPrint(Options with { MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        var pages = session.GetPages();
        Assert.Equal([(0, new PhysicalRect(0, 218, 400, 80))], GetPageRects(pages, document.GetElementById("b")!));
        Assert.Equal(1, GetPageRects(pages, document.GetElementById("c")!).Single().Page);
    }

    [Theory]
    [InlineData("")]
    [InlineData("html, body { height: 100% }")]
    public void Pages_ContentAfterAForcedBreakAfterAnEmptyBlockFillsItsPage(string style)
    {
        // The paragraphs are taller in the narrower first page: in the second page, laid out again in its width, they all fit
        var words = string.Concat(Enumerable.Repeat("<i></i>", 300));
        var lastWords = string.Concat(Enumerable.Repeat("<i></i>", 40));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { margin-right: 100px } body { margin: 8px } p { margin: 0 0 10px; line-height: 0 } i { display: inline-block; vertical-align: top; width: 16px; height: 10px } {{style}}</style>
            <p></p><section style='break-before: page'><p id=a style='height: 50px'></p><p id=b>{{words}}</p><p id=c>{{lastWords}}</p></section>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(1, 200d, 384d)], GetPageRects(pages, document.GetElementById("c")!).Select(r => (r.Page, r.Rect.Y, r.Rect.Width)));
    }

    [Theory]
    [InlineData("", "<div><div><p style='break-before: page'></p></div></div><div><div><p id=p style='break-before: page'></p></div></div>")]
    [InlineData("html, body { height: 100% }", "<div><div><p style='break-before: page'></p></div></div><div><div><p id=p style='break-before: page'></p></div></div>")]
    [InlineData("html, body { height: 100% }", "<p style='break-before: page'></p><p id=p style='break-before: page'></p>")]
    [InlineData("html, body { height: 100% }", "<p></p><p id=p style='break-before: page'></p>")]
    [InlineData("html, body { height: 100% }", "<div><p></p></div><div><p id=p style='break-before: page'></p></div>")]
    [InlineData("html { height: 100% }", "<p></p><p id=p style='break-before: page'></p>")]
    [InlineData("body { height: 100% }", "<p></p><p id=p style='break-before: page'></p>")]
    public void Pages_ForcedBreakAfterAnEmptyBlockStartsANewPage(string style, string html)
    {
        // As in Chromium, a forced break after an empty block (whose margins collapse through it) is honored: the first page
        // (300px wide) contains only the empty block, and the block after the break starts the second page, in its width (400px)
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { margin-right: 100px } body { margin: 8px } p { margin: 0 0 10px; height: auto } #p { height: 20px } {{style}}</style>
            {{html}}
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        var (page, rect) = GetPageRects(pages, document.GetElementById("p")!).Single();
        Assert.Equal(1, page);
        Assert.Equal(384, rect.Width);
    }

    [Theory]
    [InlineData("<div id=a></div><div id=b></div>")]
    [InlineData("<div id=a></div><div id=b></div><div id=c style='height: 20px'></div>")]
    [InlineData("<div id=a></div><div id=b></div><div id=c></div>")]
    public void Pages_EmptyBlocksAfterTheRestOfABlockOnAPageOfAnotherWidthArePrinted(string html)
    {
        // The break crosses the 400px block: its rest (100px) starts the second page, laid out in its width (400px), followed by the
        // empty blocks. Only an empty block at the break stays in the previous page: these ones are after the rest of the block.
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { margin-right: 100px } body { margin: 0 }</style>
            <div><div id=tall style='height: 400px'></div>{{html}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        var tall = GetPageRects(pages, document.GetElementById("tall")!);
        Assert.Equal(2, tall.Count);
        Assert.Equal((1, 100d, 400d), (tall[1].Page, tall[1].Rect.Height, tall[1].Rect.Width));
        foreach (var id in (string[])["a", "b", "c"])
        {
            if (document.GetElementById(id) is { } element)
            {
                var (page, rect) = GetPageRects(pages, element).Single();
                Assert.Equal((1, 100d, 400d), (page, rect.Y, rect.Width));
            }
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("html, body { height: 100% }")]
    [InlineData("html, body { height: 100% } p { margin: 10px 0 }")]
    public void Pages_ForcedBreakBeforeTheFirstBlockDoesNotAddABlankPage(string style)
    {
        // The forced break before the first block of the document is not taken (there is no content before it): the block stays on
        // the first page (a body as tall as the page area overflows it by its margins, on a second page)
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } body { margin: 8px } {{style}}</style>
            <p id=p style='break-before: page; height: 20px'></p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(0, GetPageRects(pages, document.GetElementById("p")!).Single().Page);
    }

    [Theory]
    [InlineData("")]
    [InlineData("body { height: 100vh }")]
    [InlineData("body { min-height: 100vh }")]
    [InlineData("html, body { height: 100% }")]
    public void Pages_ParagraphsAfterSuccessiveForcedBreaksAreLaidOutInTheWidthOfTheirPage(string style)
    {
        // Each paragraph starts a page: the first page is 300px wide, the left pages 380px and the right pages 360px
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 20px 0 20px } @page :first { margin-right: 80px } @page :left { margin-right: 0 } body { margin: 8px } p { margin: 0 0 10px; height: 20px } {{style}}</style>
            <p id=a></p><p id=b style='break-before: page'></p><p id=c style='break-before: page'></p><p id=d style='break-before: page'></p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(0, 284d)], GetPageRects(pages, document.GetElementById("a")!).Select(r => (r.Page, r.Rect.Width)));
        Assert.Equal([(1, 364d)], GetPageRects(pages, document.GetElementById("b")!).Select(r => (r.Page, r.Rect.Width)));
        Assert.Equal([(2, 344d)], GetPageRects(pages, document.GetElementById("c")!).Select(r => (r.Page, r.Rect.Width)));
        Assert.Equal([(3, 364d)], GetPageRects(pages, document.GetElementById("d")!).Select(r => (r.Page, r.Rect.Width)));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("html { display: flex; flex-direction: column }", "")]
    [InlineData("html { display: flex; flex-direction: column } body { flex: 1 }", "")]
    [InlineData("body { display: flex; flex-direction: column }", "div")]
    public void Pages_ParagraphAfterAForcedBreakInAnItemOfAColumnFlexContainerIsLaidOutInTheWidthOfItsPage(string style, string wrapper)
    {
        // The first page is 360px wide, the next ones 300px: the item breaks at the forced break, before its end, and the flow of
        // the container after the item
        var open = wrapper.Length > 0 ? $"<{wrapper}>" : "";
        var close = wrapper.Length > 0 ? $"</{wrapper}>" : "";
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 50px } @page :first { margin: 0 20px } body { margin: 8px } p { margin: 0 0 10px; font-size: 10px; line-height: 10px } {{style}}</style>
            {{open}}<p id=a>a</p><p id=b style='break-before: page'>b<br>c</p>{{close}}
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(0, 344d)], GetPageRects(pages, document.GetElementById("a")!).Select(r => (r.Page, r.Rect.Width)));
        Assert.Equal([(1, 284d)], GetPageRects(pages, document.GetElementById("b")!).Select(r => (r.Page, r.Rect.Width)));
    }

    [Theory]
    [InlineData("html, body { height: 100% }", "")]
    [InlineData("html, body { height: 100% }", "<p></p>")]
    [InlineData("html, body { height: 100% }", "<p></p><div></div>")]
    [InlineData("body { height: 100px }", "<p></p>")]
    [InlineData("", "<p></p>")]
    public void Pages_LinesBeforeTheMarginOfEmptyBlocksAtTheEndOfABodyOfAFixedHeightStayInThePage(string style, string end)
    {
        // The last line ends 2px before the end of the page: the bottom margin of the paragraph and the empty blocks after it,
        // at the end of the body, are after it
        var document = Parse($$"""
            <style>@page { size: 200px 100px; margin: 0 } body { margin: 8px; font-size: 10px; line-height: 10px } p { margin: 0 0 10px } {{style}}</style>
            <p id=a>1<br>2<br>3<br>4<br>5<br>6<br>7<br>8<br>9</p>{{end}}
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(0, 8d, 90d)], GetPageRects(pages, document.GetElementById("a")!).Select(r => (r.Page, r.Rect.Y, r.Rect.Height)));
    }

    [Theory]
    [InlineData("", "<div></div>")]
    [InlineData("", "<div><div></div></div>")]
    [InlineData("html { display: flex; flex-direction: column } body { flex: 1 }", "<div></div>")]
    [InlineData("html { display: flex; flex-direction: column } body { flex: 1 }", "<div><div></div></div>")]
    [InlineData("html { display: flex; flex-direction: column } body { flex: 1 }", "<div style='margin: 5px 0'></div>")]
    [InlineData("html, body { height: 100% }", "<div><div></div></div>")]
    [InlineData("body { min-height: 100vh }", "<div><div></div></div>")]
    public void Pages_BlockAfterEmptyBlocksAtABreakIsLaidOutInTheWidthOfItsPage(string style, string empty)
    {
        // The first page is 300px wide, the next ones 360px: the two lines of the paragraph after the empty blocks do not fit in the
        // first page, and are not separated (orphans)
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 20px } @page :first { margin-right: 80px } body { margin: 8px } p { margin: 0 0 10px; font-size: 10px; line-height: 10px } {{style}}</style>
            <p id=a style='height: 270px'></p>{{empty}}<p id=b>a<br>b</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(0, 284d)], GetPageRects(pages, document.GetElementById("a")!).Select(r => (r.Page, r.Rect.Width)));
        Assert.Equal([(1, 344d)], GetPageRects(pages, document.GetElementById("b")!).Select(r => (r.Page, r.Rect.Width)));
    }

    [Theory]
    [InlineData("", 292)]
    [InlineData("", 286)]
    [InlineData("html { display: flex; flex-direction: column } body { flex: 1 }", 292)]
    [InlineData("html { display: flex; flex-direction: column } body { flex: 1 }", 286)]
    [InlineData("html, body { height: 100% }", 292)]
    [InlineData("body { display: flex; flex-direction: column }", 292)]
    public void Pages_BlockAfterAMarginTruncatedAtABreakIsLaidOutInTheWidthOfItsPage(string style, int height)
    {
        // The first paragraph ends at the end of the first page, or in it, and its block-end margin after it
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 20px } @page :first { margin-right: 80px } body { margin: 8px } p { margin: 0 0 10px } {{style}}</style>
            <p id=a style='height: {{height}}px'></p><p id=b style='height: 20px'></p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(0, 284d)], GetPageRects(pages, document.GetElementById("a")!).Select(r => (r.Page, r.Rect.Width)));
        Assert.Equal([(1, 344d)], GetPageRects(pages, document.GetElementById("b")!).Select(r => (r.Page, r.Rect.Width)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("html { height: 100% } body { height: 100% }")]
    [InlineData("body { height: 50px }")]
    [InlineData("body { height: 300px }")]
    public void Pages_ItemAfterAnItemPushedByABreakInAColumnFlexContainerFollowsIt(string style)
    {
        // The line of the first paragraph that the break crosses is pushed to the second page: the paragraph after it follows it
        var document = Parse($$"""
            <style>@page { size: 200px 100px; margin: 0 } body { margin: 5px; display: flex; flex-direction: column; font-size: 10px; line-height: 10px } p { margin: 0 0 10px } {{style}}</style>
            <p id=a>1<br>2<br>3<br>4<br>5<br>6<br>7<br>8<br>9<br>10<br>11<br>12</p><p id=b>after</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(0, 5d, 95d), (1, 0d, 30d)], GetPageRects(pages, document.GetElementById("a")!).Select(r => (r.Page, r.Rect.Y, r.Rect.Height)));
        Assert.Equal([(1, 40d, 10d)], GetPageRects(pages, document.GetElementById("b")!).Select(r => (r.Page, r.Rect.Y, r.Rect.Height)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("body { display: flex; flex-direction: column }")]
    [InlineData("html { height: 100% } body { display: flex; flex-direction: column; height: 100% }")]
    public void Pages_ParagraphAfterTwoForcedBreaksAroundAnEmptyParagraphIsLaidOutInTheWidthOfItsPage(string style)
    {
        // The first page is 360px wide, the next ones 300px: the empty paragraph between the two forced breaks is in the second
        // page, with the paragraph after it
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 50px } @page :first { margin: 0 20px } body { margin: 8px } p { margin: 0 0 10px; font-size: 10px; line-height: 10px } {{style}}</style>
            <p id=a>a</p><p style='break-before: page'></p><p id=b style='break-before: page'>b<br>c</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(0, 344d)], GetPageRects(pages, document.GetElementById("a")!).Select(r => (r.Page, r.Rect.Width)));
        Assert.Equal([(1, 284d)], GetPageRects(pages, document.GetElementById("b")!).Select(r => (r.Page, r.Rect.Width)));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("body { display: flex; flex-direction: column }", false)]
    [InlineData("body { display: flex; flex-direction: column; min-height: 100vh }", false)]
    [InlineData("", true)]
    [InlineData("body { display: flex; flex-direction: column }", true)]
    [InlineData("body { display: flex; flex-direction: column; min-height: 100vh }", true)]
    public void Pages_ParagraphAfterAnEmptyBlockAtTheEndOfAPageIsLaidOutInTheWidthOfItsPage(string style, bool forcedBreak)
    {
        // The right pages are 284px wide, the left ones 344px: the empty paragraph in the nested blocks is placed after its margin,
        // which crosses the end of the page (in a column flex container, the item contains it), the paragraph after it starts the
        // next page (https://github.com/meziantou/Meziantou.Framework/issues/6682)
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 50px } @page :left { margin: 0 20px } body { margin: 8px } p { margin: 0 0 10px; font-size: 10px; line-height: 10px } {{style}}</style>
            {{(forcedBreak ? "<p>x</p>" : "")}}<p style='height: 275px{{(forcedBreak ? "; break-before: page" : "")}}'></p><div><div><p></p></div></div><div><p id=b>b<br>c</p></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(forcedBreak ? 2 : 1, forcedBreak ? 284d : 344d)], GetPageRects(pages, document.GetElementById("b")!).Select(r => (r.Page, r.Rect.Width)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("html, body { height: 100% }")]
    public void Pages_ContentAfterAForcedBreakAtTheStartOfAPageThatFitsInItIsNotBroken(string style)
    {
        // The forced break before the third paragraph is at the start of the third page, after the empty paragraph: it is not taken,
        // and the rest of the content (90px with the empty paragraph after it) fits in the 136px page
        var document = Parse($$"""
            <style>@page { size: 200px 150px; margin: 7px 0 } body { margin: 8px } p { margin: 0 0 10px; font-size: 10px; line-height: 10px } {{style}}</style>
            <p>a</p><p style='break-before: page'>b</p><p style='break-before: page'></p><p style='break-before: page'>c<br>c<br>c<br>c</p><p id=d>d<br>d<br>d<br>d</p><p></p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(3, pages.Count);
        Assert.Equal([2], GetPageRects(pages, document.GetElementById("d")!).Select(r => r.Page));
    }

    [Theory]
    [InlineData("")]
    [InlineData("body { min-height: 100vh }")]
    [InlineData("html { display: flex; flex-direction: column } body { flex: 1 }")]
    [InlineData("html, body { height: 100% }")]
    [InlineData("html { height: 100% } body { display: flex; flex-direction: column; height: 100% }")]
    public void Pages_ParagraphAfterAForcedBreakInTheMarginOfTheEndOfAPageIsLaidOutInTheWidthOfItsPage(string style)
    {
        // The block-end margin of the first box ends after the first page (400px wide): the forced break after it is in the
        // truncated margin, after the end of the first page, and the paragraph after the break is laid out in the width of the
        // second page (300px)
        var words = string.Join(' ', Enumerable.Repeat("XXXXXXXXX", 60));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :left { margin-left: 100px } body { margin: 0 } {{style}}</style>
            <div style='height: 290px; margin-bottom: 20px'></div><p id=p style='break-before: page; margin: 0'>{{words}}</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        var rects = GetPageRects(pages, document.GetElementById("p")!);
        Assert.Equal(1, rects[0].Page);
        foreach (var (page, rect) in rects)
        {
            Assert.Equal(page % 2 == 1 ? 300 : 400, rect.Width);
        }

        Assert.Equal(60, pages.Sum(page => CountWords(page.Content)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("body { display: flex; flex-direction: column }")]
    [InlineData("html { height: 100% } body { display: flex; flex-direction: column; height: 100% }")]
    public void Pages_ForcedBreakAfterABoxThatFillsAPageDoesNotAddABlankPage(string style)
    {
        // As in Chromium, the block-end margin of the first box, after the end of the first page, is truncated at the forced break
        // (also between the items of a column flex container): the paragraph after the break starts the second page
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } body { margin: 0 } div, p { flex: none } {{style}}</style>
            <div style='height: 300px; margin-bottom: 20px'></div><p id=p style='break-before: page; margin: 0; height: 20px'></p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(1, new PhysicalRect(0, 0, 400, 20))], GetPageRects(pages, document.GetElementById("p")!));
    }

    [Theory]
    [InlineData("html { height: 100% } body { display: flex; flex-direction: column; height: 100% }", 46)]
    [InlineData("html { height: 100% } body { display: flex; flex-direction: column; height: 100% }", 60)]
    [InlineData("", 46)]
    public void Pages_LinesAfterAForcedBreakAfterAParagraphThatFillsAPageAreLaidOutInTheWidthOfTheirPage(string style, int firstWords)
    {
        // The first paragraph fills the first page (a right page, 15 words per line) and its block-end margin starts at the end of
        // the page; the paragraphs after the forced break are on pages of both widths (12 words per line on the left pages)
        var document = Parse($$"""
            <style>@page { size: 150px 100px; margin: 28px 32px 24px 15px } @page :right { margin-right: 11px } body { margin: 8px; font: 10px/1 Ahem } p { margin: 0 0 10px } i { display: inline-block; vertical-align: top; width: 7px; height: 10px } {{style}}</style>
            <p>{{Words(0, firstWords)}}</p><p style='break-before: page'>{{Words(firstWords, 1)}}</p><p>{{Words(firstWords + 1, 43)}}</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        var lines = new Dictionary<(int Page, double Top), int>();
        for (var i = 0; i < firstWords + 44; i++)
        {
            var (page, rect) = GetPageRects(pages, document.GetElementById("w" + i.ToString(CultureInfo.InvariantCulture))!).Single();
            lines[(page, rect.Y)] = lines.GetValueOrDefault((page, rect.Y)) + 1;
        }

        foreach (var ((page, top), count) in lines)
        {
            Assert.True(count <= (page % 2 == 0 ? 15 : 12), $"the line at {top} of the page {page} has {count} words");
        }

        static string Words(int start, int count) => string.Concat(Enumerable.Range(start, count).Select(i => "<i id=w" + i.ToString(CultureInfo.InvariantCulture) + "></i>"));
    }

    [Theory]
    [InlineData("<table id=c style='width: 100%; border-spacing: 0'><tr id=r0 style='height: 100px'><td></td></tr><tr id=r1 style='height: 100px'><td></td></tr><tr id=r2 style='height: 100px'><td></td></tr><tr id=r3 style='height: 100px'><td></td></tr><tr id=r4 style='height: 100px'><td></td></tr></table>")]
    [InlineData("<div id=c style='display: flex; flex-direction: column'><div id=r0 style='height: 100px'></div><div id=r1 style='height: 100px'></div><div id=r2 style='height: 100px'></div><div id=r3 style='height: 100px'></div><div id=r4 style='height: 100px'></div></div>")]
    [InlineData("<div id=c style='display: grid; grid-auto-rows: 100px'><div id=r0></div><div id=r1></div><div id=r2></div><div id=r3></div><div id=r4></div></div>")]
    public void Pages_ContainerContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt(string html)
    {
        // The first page is 200px wide, the next ones 400px wide: the rows (table rows, flex items, grid items) after the break
        // are laid out again in the page area of the second page, and none is repeated or skipped
        var document = Parse($"<style>@page {{ size: 400px 300px; margin: 0 }} @page :first {{ size: 200px 300px }}</style>{html}");
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal([(0, new PhysicalRect(0, i * 100, 200, 100))], GetPageRects(pages, document.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture))!));
        }

        for (var i = 3; i < 5; i++)
        {
            Assert.Equal([(1, new PhysicalRect(0, (i - 3) * 100, 400, 100))], GetPageRects(pages, document.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture))!));
        }
    }

    [Fact]
    public void Pages_TableWithRepeatedHeaderContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt()
    {
        // The header is repeated on the second page, in the table laid out again in its page area (the rows are not broken: the
        // break is between two rows)
        var document = Parse("""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px } tr { break-inside: avoid }</style>
            <table style='width: 100%; border-spacing: 0'>
              <thead><tr id=h style='height: 20px'><td></td></tr></thead>
              <tbody><tr id=r0 style='height: 100px'><td></td></tr><tr id=r1 style='height: 100px'><td></td></tr><tr id=r2 style='height: 100px'><td></td></tr><tr id=r3 style='height: 100px'><td></td></tr></tbody>
            </table>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(0, new PhysicalRect(0, 0, 200, 20)), (1, new PhysicalRect(0, 0, 400, 20))], GetPageRects(pages, document.GetElementById("h")!));
        Assert.Equal([(0, new PhysicalRect(0, 120, 200, 100))], GetPageRects(pages, document.GetElementById("r1")!));
        Assert.Equal([(1, new PhysicalRect(0, 20, 400, 100))], GetPageRects(pages, document.GetElementById("r2")!));
        Assert.Equal([(1, new PhysicalRect(0, 120, 400, 100))], GetPageRects(pages, document.GetElementById("r3")!));
    }

    [Fact]
    public void Pages_TableWithOversizedHeaderContinuedOnAPageOfAnotherInlineSizeDoesNotRepeatIt()
    {
        // The header avoids breaks (it can be repeated) but is taller than a quarter of the page where the table starts: it is not
        // repeated, also in the pages laid out again in another inline size
        var document = Parse("""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px } tr { break-inside: avoid }</style>
            <table style='width: 100%; border-spacing: 0'>
              <thead style='break-inside: avoid'><tr id=h style='height: 100px'><td></td></tr></thead>
              <tbody><tr id=r0 style='height: 100px'><td></td></tr><tr id=r1 style='height: 100px'><td></td></tr><tr id=r2 style='height: 100px'><td></td></tr><tr id=r3 style='height: 100px'><td></td></tr><tr id=r4 style='height: 100px'><td></td></tr><tr id=r5 style='height: 100px'><td></td></tr><tr id=r6 style='height: 100px'><td></td></tr><tr id=r7 style='height: 100px'><td></td></tr></tbody>
            </table>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(3, pages.Count);
        Assert.Equal([(0, new PhysicalRect(0, 0, 200, 100))], GetPageRects(pages, document.GetElementById("h")!));
        Assert.Equal([(0, new PhysicalRect(0, 200, 200, 100))], GetPageRects(pages, document.GetElementById("r1")!));
        Assert.Equal([(1, new PhysicalRect(0, 0, 400, 100))], GetPageRects(pages, document.GetElementById("r2")!));
        Assert.Equal([(1, new PhysicalRect(0, 200, 400, 100))], GetPageRects(pages, document.GetElementById("r4")!));
        Assert.Equal([(2, new PhysicalRect(0, 0, 400, 100))], GetPageRects(pages, document.GetElementById("r5")!));
        Assert.Equal([(2, new PhysicalRect(0, 200, 400, 100))], GetPageRects(pages, document.GetElementById("r7")!));
    }

    [Fact]
    public void Pages_FlexItemContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt()
    {
        // The break is inside the only item of a column flex container: its line boxes after the break are laid out again in
        // the page area of the second page (2 words of 90px per line on the first page, 4 on the second one), without repeating
        // or skipping a word
        var words = string.Join(' ', Enumerable.Repeat("XXXXXXXXX", 100));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div style='display: flex; flex-direction: column'><div id=before style='height: 100px'></div><p id=p style='margin: 0'>{{words}}</p></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(0, new PhysicalRect(0, 100, 200, 200)), (1, new PhysicalRect(0, 0, 400, 150))], GetPageRects(pages, document.GetElementById("p")!));

        Assert.Equal(40, CountWords(pages[0].Content));
        Assert.Equal(60, CountWords(pages[1].Content));
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("border-top: 10px solid; padding-top: 5px; padding-bottom: 7px", 15)]
    public void Pages_MultiColumnContainerContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt(string style, double edges)
    {
        // The first page is 200px wide, the next one 400px wide: the columns of the container in the second page are 200px wide,
        // and continue with the content after the first page (balanced), without repeating or skipping a box
        var items = string.Concat(Enumerable.Range(0, 10).Select(i => $"<div id=r{i} style='height: 100px; break-inside: avoid'></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px {{300 + edges}}px }</style>
            <div id=m style='columns: 2; column-gap: 0; {{style}}'>{{items}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal([(0, new PhysicalRect(i / 3 * 100, edges + (i % 3 * 100), 100, 100))], GetPageRects(pages, document.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture))!));
        }

        for (var i = 6; i < 10; i++)
        {
            Assert.Equal([(1, new PhysicalRect((i - 6) / 2 * 200, (i - 6) % 2 * 100, 200, 100))], GetPageRects(pages, document.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture))!));
        }

        Assert.Equal(400, GetPageRects(pages, document.GetElementById("m")!)[1].Rect.Width);
    }

    [Theory]
    [InlineData(0, 10, 4, 0)] // the break is in the row of columns after the spanner
    [InlineData(4, 6, 0, 0)] // the break is after the spanner
    [InlineData(6, 4, 0, 50)] // the break is before the spanner
    public void Pages_MultiColumnContainerWithAColumnSpannerContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt(int before, int after, int firstOnSecondPage, double secondPageTop)
    {
        // The first page is 200px wide, the next one 400px wide: the columns after the column spanner in the second page are
        // 200px wide, and continue with the content after the first page (balanced)
        static string Items(string prefix, int count) => string.Concat(Enumerable.Range(0, count).Select(i => $"<div id={prefix}{i} style='height: 100px; break-inside: avoid'></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div style='columns: 2; column-gap: 0'>{{Items("b", before)}}<div id=s style='column-span: all; height: 50px'></div>{{Items("a", after)}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal(secondPageTop == 0 ? 0 : 1, GetPageRects(pages, document.GetElementById("s")!).Single().Page);
        var perColumn = (after - firstOnSecondPage) / 2;
        for (var i = firstOnSecondPage; i < after; i++)
        {
            var index = i - firstOnSecondPage;
            Assert.Equal([(1, new PhysicalRect(index / perColumn * 200, secondPageTop + (index % perColumn * 100), 200, 100))], GetPageRects(pages, document.GetElementById("a" + i.ToString(CultureInfo.InvariantCulture))!));
        }

        if (secondPageTop > 0)
        {
            Assert.Equal([(1, new PhysicalRect(0, 0, 400, 50))], GetPageRects(pages, document.GetElementById("s")!));
        }
    }

    [Theory]
    [InlineData(400)]
    [InlineData(200)]
    public void Pages_EmptyColumnsBeforeAColumnSpannerWithoutBlockSizeAreInThePageOfTheSpanner(int firstPageWidth)
    {
        // The columns between two column spanners have no content with a block size and the second spanner has no block size:
        // they end the first page with it, before the content that does not fit there (also when it continues on a page of
        // another inline size)
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: {{firstPageWidth}}px 300px }</style>
            <div style='columns: 2'><div style='column-span: all; height: 201px'></div><div id=e></div><div id=s style='column-span: all'></div><div id=a style='height: 100px; break-inside: avoid'></div><div style='height: 100px; break-inside: avoid'></div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([0], GetPageRects(pages, document.GetElementById("e")!).Select(rect => rect.Page));
        Assert.Equal([0], GetPageRects(pages, document.GetElementById("s")!).Select(rect => rect.Page));
        Assert.Equal([1], GetPageRects(pages, document.GetElementById("a")!).Select(rect => rect.Page));
    }

    [Theory]
    [InlineData("<table style='width: 100%; border-spacing: 0'>", "<tr id={0} style='height: 100px'><td></td></tr>", "</table>")]
    [InlineData("<div style='display: flex; flex-direction: column'>", "<div id={0} style='height: 100px'></div>", "</div>")]
    [InlineData("<div style='display: grid; grid-template-columns: 1fr 1fr; grid-auto-rows: 100px'>", "<div id={0}></div><div></div>", "</div>")]
    public void Pages_RowsInAMultiColumnContainerContinuedOnAPageOfAnotherInlineSizeAreLaidOutInIt(string start, string row, string end)
    {
        // The break at the end of the last column of the first page is between two rows (table rows, flex items, grid rows): the
        // rows after it are laid out again in the columns of the second page (200px wide instead of 100px), balanced
        var rows = string.Concat(Enumerable.Range(0, 10).Select(i => string.Format(CultureInfo.InvariantCulture, row, "r" + i.ToString(CultureInfo.InvariantCulture))));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div style='columns: 2; column-gap: 0'>{{start}}{{rows}}{{end}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        var width = row.Contains("<div></div>", StringComparison.Ordinal) ? 0.5 : 1;
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal([(0, new PhysicalRect(i / 3 * 100, i % 3 * 100, 100 * width, 100))], GetPageRects(pages, document.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture))!));
        }

        for (var i = 6; i < 10; i++)
        {
            Assert.Equal([(1, new PhysicalRect((i - 6) / 2 * 200, (i - 6) % 2 * 100, 200 * width, 100))], GetPageRects(pages, document.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture))!));
        }
    }

    [Theory]
    [InlineData("<div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'><div>{0}</div><div>{1}</div></div>")]
    [InlineData("<table style='width: 100%; border-spacing: 0'><tr><td style='padding: 0; vertical-align: top'>{0}</td><td style='padding: 0; vertical-align: top'>{1}</td></tr></table>")]
    [InlineData("<div style='display: flex; align-items: flex-start'><div style='flex: 1 1 0'>{0}</div><div style='flex: 1 1 0'>{1}</div></div>")]
    public void Pages_RowBrokenInAMultiColumnContainerContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt(string format)
    {
        // The break at the end of the last column of the first page is inside a row of two items side by side (a grid row, a
        // table row, a flex line): the content of both items continues in the columns of the second page, laid out in their
        // inline size, without repeating or skipping a word
        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div id=m style='columns: 2; column-gap: 0'><div style='height: 300px'></div>{{string.Format(CultureInfo.InvariantCulture, format, Words(60), Words(45))}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal(400, GetPageRects(pages, document.GetElementById("m")!)[1].Rect.Width);
        Assert.Equal(105, pages.Sum(page => CountWords(page.Content)));
    }

    [Theory]
    [InlineData("display: grid; grid-template-columns: 1fr 1fr", "")]
    [InlineData("display: flex; flex-wrap: wrap", "flex: none; width: 100px; box-sizing: border-box")]
    [InlineData("display: table; width: 100%; table-layout: fixed", "")]
    [InlineData("display: grid; grid-template-columns: 1fr 1fr", "nested")]
    public void Pages_RowBrokenInBalancedColumns_HasTheBlockSizeOfItsRestOnTheNextPage(string container, string itemStyle)
    {
        // Each column of the first page ends with 10px without a line: the rows (40px and 4 lines of 30px) have more content on the second
        // page than the strip after 600px. The second page has 2 lines of the fourth row, and the fifth row: columns of 130px (2 lines,
        // 40px and a line; 3 lines), as in Chromium for the table and the flex container
        var text = string.Join(' ', Enumerable.Repeat("XXXX", 8));
        var isTable = container.StartsWith("display: table", StringComparison.Ordinal);
        var row = itemStyle == "nested"
            ? $"<div style='display: grid'><div class=item>{text}</div></div><div></div>"
            : $"<div class=item style='{itemStyle}'>{text}</div><div style='{itemStyle}'></div>";
        if (isTable)
        {
            row = $"<div style='display: table-row'><div class=item style='display: table-cell'>{text}</div><div style='display: table-cell'></div></div>";
        }

        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } body { orphans: 1; widows: 1 } .item { padding-top: 40px; line-height: 30px }</style>
            <div style="columns: 2; column-gap: 0"><div style="{{container}}">{{string.Concat(Enumerable.Repeat(row, 5))}}</div></div>
            <p id=after style="margin: 0">XXXX</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal(41, pages.Sum(page => CountWords(page.Content)));
        Assert.Equal([(1, new PhysicalRect(0, 130, 400, 10))], GetPageRects(pages, document.GetElementById("after")!));
    }

    [Theory]
    [InlineData(300, 3, 14, 1)]
    [InlineData(310, 1, 82, 2)]
    public void Pages_LastLinesOfAnItemInBalancedColumns_AreKeptTogetherOnTheNextPage(int pageHeight, int rows, int words, int lastPage)
    {
        // Two lines of 30px remain for the last page: they are not in two columns (the orphans), and the paragraph follows them. In the
        // second case, each column has 10 lines and 10px without a line: the lines that remain are after the end of the strip
        var row = $"<div class=item>{string.Join(' ', Enumerable.Repeat("XXXX", words))}</div><div></div>";
        var document = Parse($$"""
            <style>@page { size: 400px {{pageHeight}}px; margin: 0 } .item { line-height: 30px }</style>
            <div style="columns: 2; column-gap: 0"><div style="display: grid; grid-template-columns: 1fr 1fr">{{string.Concat(Enumerable.Repeat(row, rows))}}</div></div>
            <p id=after style="margin: 0">XXXX</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(lastPage + 1, pages.Count);
        Assert.Equal((rows * words) + 1, pages.Sum(page => CountWords(page.Content)));
        Assert.Equal([(lastPage, new PhysicalRect(0, 60, 400, 10))], GetPageRects(pages, document.GetElementById("after")!));
    }

    // The lines of the item that remain for the second page (the line that is broken by the end of the page, and the widows) are in its
    // first column. The forced break after them is in the content of the page (18 and 20 lines), or at its start (17 and 22 lines)
    [Theory]
    [InlineData(18, 7, 140)]
    [InlineData(20, 6, 120)]
    [InlineData(17, 7, 140)]
    [InlineData(22, 4, 120)]
    public void Pages_ForcedBreakAfterAnItemContinuedInBalancedColumns_StartsAColumnAsTallAsItsContent(int itemLines, int nextLines, int after)
    {
        static string Lines(int count) => string.Join("<br>", Enumerable.Repeat("XXXX", count));
        foreach (var style in new[] { "display: block", "display: grid", "display: flex", "display: table" })
        {
            var document = Parse($$"""
                <style>@page { size: 300px 179px; margin: 0 } .columns { columns: 2; column-gap: 0; line-height: 20px }</style>
                <div class=columns><div style="{{style}}"><div>{{Lines(itemLines)}}</div></div><div style="break-before: column">{{Lines(nextLines)}}</div></div>
                <p id=after style="margin: 0">XXXX</p>
                """);
            using var session = document.BeginPrint(Options);
            var pages = session.GetPages();
            Assert.Equal(2, pages.Count);

            // (the line breaks between the lines are counted too)
            Assert.Equal((2 * (itemLines + nextLines)) - 1, pages.Sum(page => CountWords(page.Content)));
            Assert.Equal([(1, new PhysicalRect(0, after, 300, 10))], GetPageRects(pages, document.GetElementById("after")!));
        }
    }

    [Theory]
    // A block that does not fit in the last columns of the box overflows them beside the lines before it, as on the screen
    [InlineData("columns: 2; height: 100px", "XXXX<div class=whole>#6</div>", 1, 600)]
    // An item taller than the columns of the next page starts in the first one after the previous item
    [InlineData("columns: 3; height: 300px", "<div style='display: flex; flex-direction: column'><div>#27</div><div class=whole>#8</div></div>", 2, 500)]
    [InlineData("columns: 2; max-height: 240px", "<div style='display: flex; flex-direction: column'><div class=whole>#19</div><div class=whole>#6</div></div>", 3, 900)]
    // The box is not moved to the next page, where its columns would not be taller
    [InlineData("columns: 3; height: 100px; margin-bottom: 100px", "<div>#4</div><div class=whole>#6</div>", 1, 600)]
    public void Pages_UnbreakableContentInTheLastColumnsOfADefiniteHeight_StaysNearThePage(string columns, string content, int pageCount, int maxRight)
    {
        content = Regex.Replace(content, "#(?<count>[0-9]+)", match => string.Join("<br>", Enumerable.Repeat("XXXX", int.Parse(match.Groups["count"].Value, CultureInfo.InvariantCulture))), RegexOptions.None, TimeSpan.FromSeconds(10));
        var document = Parse($$"""
            <style>@page { size: 300px 179px; margin: 0 } .columns { column-gap: 0; line-height: 20px; {{columns}} } .whole { break-inside: avoid }</style>
            <div style="line-height: 20px">XXXX</div><div class=columns>{{content}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(pageCount, pages.Count);
        Assert.True(pages.SelectMany(page => GetLineRects(page.Content)).Max(rect => rect.X + rect.Width) <= maxRight);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(205)]
    public void Pages_ContentAfterANestedGridInBalancedColumns_FollowsTheEndOfItsRowInThePage(int width)
    {
        // The last page starts with 22 lines of 20px of the nested grid: columns of 220px, although 190px of the strip remain. When the
        // pages have another inline size than the first one, the last one is split after the columns
        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
        var row = $"<div style='padding-top: 40px; line-height: 30px'>{Words(8)}</div><div style='display: grid'><div style='line-height: 20px'>{Words(39)}</div></div>";
        var document = Parse($$"""
            <style>@page { size: {{width}}px 295px; margin: 0 } @page :first { size: 200px 295px }</style>
            <div style="columns: 2; column-gap: 0"><div style="display: grid; grid-template-columns: 50px 50px">{{row}}{{row}}</div></div>
            <p id=after style="margin: 0">XXXX</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(3, pages.Count);
        Assert.Equal(95, pages.Sum(page => CountWords(page.Content)));
        Assert.Equal([(2, new PhysicalRect(0, 220, width, 10))], GetPageRects(pages, document.GetElementById("after")!));
    }

    [Theory]
    [InlineData("display: flex; flex-wrap: wrap", "flex: none; width: 50%")]
    [InlineData("display: grid; grid-template-columns: 1fr 1fr", "")]
    [InlineData("display: table; width: 100%; table-layout: fixed", "display: table-cell")]
    public void Pages_RowThatAvoidsBreaksTallerThanAColumn_EndsInTheNextPages(string container, string cellStyle)
    {
        // The second row (300px) does not fit in a column: it is pushed alone from the start of the second column, whose block size is
        // taken from its track. The end of its box is after the end of the track, in a next page: the rows after it are placed there
        // (the pages did not end)
        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
        string Row(string style, int words)
        {
            var cells = $"<div style='{cellStyle}; {style}'>{Words(words)}</div><div style='{cellStyle}'></div>";
            return cellStyle.StartsWith("display: table-cell", StringComparison.Ordinal) ? $"<div style='display: table-row'>{cells}</div>" : cells;
        }

        var document = Parse($$"""
            <style>@page { size: 400px 275px; margin: 0 }</style>
            <div style="columns: 2; column-gap: 0; line-height: 30px"><div style="{{container}}">{{Row("height: 114px", 0)}}{{Row("break-inside: avoid", 19)}}{{Row("", 5)}}{{Row("", 9)}}</div></div>
            <p id=after style="margin: 0">XXXX</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.InRange(pages.Count, 2, 4);
        Assert.Equal(34, pages.Sum(page => CountWords(page.Content)));
        Assert.Equal(pages.Count - 1, Assert.Single(GetPageRects(pages, document.GetElementById("after")!)).Page);
    }

    [Theory]
    [InlineData("<table style='border-spacing: 0; width: 100%'><thead><tr><td style='padding: 0; height: 40px'></thead><tr><td style='padding: 0'>", "</table>", "", 40, 0)]
    [InlineData("<table style='border-spacing: 0; width: 100%'><thead><tr><td style='padding: 0; height: 40px'></thead><tfoot><tr><td style='padding: 0; height: 20px'></tfoot><tr><td style='padding: 0'>", "</table>", "", 40, 20)]
    [InlineData("<div style='box-decoration-break: clone; padding: 40px 0 20px'>", "</div>", "", 40, 20)]
    [InlineData("<table style='border-spacing: 0; width: 100%'><thead><tr><td style='padding: 0; height: 40px'></thead><tr><td style='padding: 0'>", "</table>", "; box-decoration-break: clone; padding: 10px 0 30px", 50, 30)]
    public void Pages_ColumnsInABoxThatRepeatsItsEdges_ContinueAfterThem(string start, string end, string style, double startEdges, double endEdges)
    {
        // The columns of the next pages start after the header of the table (or the edges of the box) that is repeated in them, and end
        // before the footer. The lines before a column spanner, and the ones of a column spanner, too
        static string Lines(int start, int count) => string.Concat(Enumerable.Range(start, count).Select(i => $"<div>w{i}</div>"));
        foreach (var content in new[] { Lines(0, 60), Lines(0, 30) + "<div style='column-span: all'>" + Lines(30, 30) + "</div>" })
        {
            var document = Parse($$"""
                <style>@page { size: 400px 300px; margin: 0 }</style>
                {{start}}<div style="columns: 2; line-height: 20px{{style}}">{{content}}</div>{{end}}
                """);
            using var session = document.BeginPrint(Options);
            var pages = session.GetPages();
            Assert.True(pages.Count > 1);
            Assert.Equal(60, pages.Sum(page => CountWords(page.Content)));
            foreach (var page in pages)
            {
                var lines = GetLineRects(page.Content);
                Assert.NotEmpty(lines);
                Assert.Equal(startEdges, lines.Min(line => line.Y), 0.5);
                Assert.InRange(lines.Max(line => line.Bottom), 0, 300 - endEdges + 0.5);
            }
        }
    }

    [Fact]
    public void Pages_NestedGridBrokenInAMultiColumnContainerContinuedOnAPageOfAnotherInlineSize_HasTheBlockSizeOfItsRest()
    {
        // The strip of the columns is laid out twice for the second page: the padding of the first item is before its content after the
        // break, so the content of the nested grid is moved down to the same position. The nested grid is measured again with the
        // space added before its content. On the first page, the second item has 15 words (lines of 20px); on the second page, two
        // words per line: 23 lines remain
        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div style="columns: 2; column-gap: 0"><div style="height: 300px"></div>
            <div style="display: grid; grid-template-columns: 1fr 1fr"><div style="padding-top: 40px; line-height: 30px">{{Words(20)}}</div><div style="display: grid"><div id=b style="line-height: 20px">{{Words(60)}}</div></div></div>
            <div id=after style="height: 10px"></div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(0, new PhysicalRect(150, 0, 50, 300)), (1, new PhysicalRect(100, 0, 100, 240)), (1, new PhysicalRect(300, 0, 100, 220))], GetPageRects(pages, document.GetElementById("b")!));
        Assert.Equal([(1, new PhysicalRect(200, 220, 200, 10))], GetPageRects(pages, document.GetElementById("after")!));
    }

    [Theory]
    [InlineData("height: 400px")]
    [InlineData("max-height: 400px")]
    public void Pages_MultiColumnContainerWithABlockSizeContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt(string style)
    {
        // The content box is 400px tall: 300px in the first page, the rest (100px) in the second one, whose columns are 200px wide;
        // the content that does not fit in its columns overflows them in the inline direction, in more columns
        var items = string.Concat(Enumerable.Range(0, 10).Select(i => $"<div id=r{i} style='height: 100px; break-inside: avoid'></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div id=m style='columns: 2; column-gap: 0; {{style}}'>{{items}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(0, new PhysicalRect(0, 0, 200, 300)), (1, new PhysicalRect(0, 0, 400, 100))], GetPageRects(pages, document.GetElementById("m")!));
        for (var i = 6; i < 10; i++)
        {
            Assert.Equal([(1, new PhysicalRect((i - 6) * 200, 0, 200, 100))], GetPageRects(pages, document.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture))!));
        }
    }

    [Fact]
    public void Pages_MultiColumnContainerNestedInAMultiColumnContainerEndsInTheLastPage()
    {
        // The nested container fills the columns of the outer one in the first two pages: its last item is in the second page,
        // without an empty row of columns (with a sliver of the item) in more pages
        var items = string.Concat(Enumerable.Range(0, 31).Select(i => $"<div id=r{i} style='height: 50px; break-inside: avoid'></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 }</style>
            <div style='columns: 2; column-gap: 0'><div style='height: 120px'></div><div style='columns: 2; column-gap: 0'>{{items}}</div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        for (var i = 0; i < 31; i++)
        {
            var rects = GetPageRects(pages, document.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture))!);
            Assert.Equal(i < 18 ? 0 : 1, Assert.Single(rects).Page);
            Assert.Equal(new PhysicalSize(100, 50), rects[0].Rect.Size);
        }
    }

    [Fact]
    public void Pages_FlexItemPushedFromTheStartOfAColumnOfANestedMultiColumnContainerContinuesInTheNextPage()
    {
        // The paragraph of 30 lines (300px) avoids breaks and does not fit in a column of the first page (294px): it is pushed
        // from the start of the second column to the next page, whose column holds it, and the last item is in the next column.
        // The second column of the first page does not break inside the pushed paragraph (fuzz regression: the next pages laid
        // out the paragraph again from its start, one line per column, until the limit of 10,000 pages)
        var document = Parse($$"""
            <style>@page { size: 200px 300px; margin: 0 }</style>
            <div style='padding: 5px; border: 1px solid'><div style='columns: 2'><div style='display: flex; flex-direction: column'>
            <div id=a style='height: 1px; break-inside: avoid'></div><div id=b style='break-inside: avoid'>{{string.Join(' ', Enumerable.Repeat("XXXX", 30))}}</div><div id=c style='break-inside: avoid'>XXXX</div>
            </div></div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(3, pages.Count);
        Assert.Equal(0, Assert.Single(GetPageRects(pages, document.GetElementById("a")!)).Page);
        var b = Assert.Single(GetPageRects(pages, document.GetElementById("b")!));
        Assert.Equal((1, 300d), (b.Page, b.Rect.Height));
        var c = Assert.Single(GetPageRects(pages, document.GetElementById("c")!));
        Assert.Equal(1, c.Page);
        Assert.True(c.Rect.X > b.Rect.X, "the last item is in the next column");
    }

    [Theory]
    [InlineData("<div style='padding-top: 10px'><div style='columns: 2; column-gap: 0'>{0}</div></div>")]
    [InlineData("<div style='columns: 2; column-gap: 0'><div style='columns: 1; column-gap: 0'>{0}</div></div>")]
    [InlineData("<div style='display: flex'><div style='flex: 1; columns: 2; column-gap: 0'>{0}</div></div>")]
    public void Pages_MultiColumnContainerNestedDeeplyInAMultiColumnContainerIsNotSlicedInEmptyRows(string format)
    {
        // The rows of columns of the outer container after the end of its strip, where the nested containers continue, are as
        // tall as the page: each item is in a single fragment in the page, not in slivers of 1px in more pages, nor in a column
        // after the last one of the page
        var items = string.Concat(Enumerable.Range(0, 31).Select(i => $"<div id=r{i} style='height: 50px; break-inside: avoid'></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 }</style>
            <div style='columns: 2; column-gap: 0'><div style='height: 120px'></div>{{string.Format(CultureInfo.InvariantCulture, format, items)}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.True(pages.Count <= 3);
        for (var i = 0; i < 31; i++)
        {
            var rects = GetPageRects(pages, document.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture))!);
            Assert.Equal(new PhysicalSize(100, 50), Assert.Single(rects).Rect.Size);
            Assert.True(rects[0].Rect.X + rects[0].Rect.Width <= 400, $"r{i} is in the page: {rects[0]}");
        }
    }

    // An item that ends after the end of its row or of its container continues in the next pages: each page takes its block size
    // from the item, and the last page is the one where its content ends, as in Blink
    [Theory]
    [InlineData("<div style='height: 100px; display: flex; align-items: flex-start'><div>{0}</div></div>", 14, 2)]
    [InlineData("<div style='height: 100px; display: flex; align-items: flex-start'><div>{0}</div></div>after", 40, 4)]
    [InlineData("<div style='height: 100px; display: flex; align-items: flex-start'><div>{0}</div><div>{0}</div></div>after", 40, 4)]
    [InlineData("<div style='height: 100vh; display: flex; align-items: center'><main>{0}</main></div>", 30, 2)]
    [InlineData("<div style='max-height: 50px; display: flex; align-items: start'><div style='border: 3px solid'>{0}</div></div>after<p>end", 30, 3)]
    [InlineData("<div style='display: grid; grid-template-rows: 60px; align-items: start'><div>{0}</div></div>after<p>end", 30, 3)]
    [InlineData("<div style='display: flex; height: 100px'><table><tr><td>{0}</table></div>after", 30, 3)]
    [InlineData("<div style='display: grid; grid-auto-rows: 40px'><table><tr><td>{0}</table></div>after", 30, 3)]
    [InlineData("<div style='display: grid; grid-template-rows: 200px'><table><tr><td>{0}</table></div>", 40, 4)]
    [InlineData("<div style='float: left'>a<br>a<br>a<br>a</div><div style='display: grid; grid-template-rows: 70px'><table><tr><td>{0}</table></div>", 20, 3)]
    public void Pages_ItemThatEndsAfterItsRowEndsWithItsContent(string format, int lineCount, int pageCount)
    {
        var lines = string.Join("<br>", Enumerable.Repeat("XXXX", lineCount));
        var document = Parse($"<style>@page {{ size: 400px 275px; margin: 0 }} body {{ line-height: 20px }}</style>{string.Format(CultureInfo.InvariantCulture, format, lines)}");
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(pageCount, pages.Count);
        Assert.NotEmpty(GetLineRects(pages[^1].Content));
    }

    [Fact]
    public void Pages_PaddingAfterAnItemThatEndsAfterItsRowIsNotCut()
    {
        // The content of the item ends on the third page, and the 800px of padding after its row of 60px need the next ones
        var lines = string.Join("<br>", Enumerable.Repeat("XXXX", 30));
        var document = Parse($"<style>@page {{ size: 400px 275px; margin: 0 }} body {{ line-height: 20px }}</style><div style='padding-bottom: 800px; background: red'><div style='display: grid; grid-template-rows: 60px; align-items: start'><div>{lines}</div></div></div>");
        using var session = document.BeginPrint(Options);
        Assert.InRange(session.GetPages().Count, 5, 6);
    }

    [Fact]
    public void Pages_RowsThatAvoidBreaksInAMultiColumnContainerNestedInAMultiColumnContainerAreNotBroken()
    {
        // The paragraphs of the nested container need more columns than its block size in the strip of the outer container: the
        // last row of outer columns is balanced from where the nested container continues, and is tall enough for the rows
        // that avoid breaks (they are not broken in columns of 18px, nor in halves)
        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
        var document = Parse($$"""
            <style>@page { size: 285px 260px; margin: 0 }</style>
            <div style='columns: 2'><div style='height: 40px'></div><div style='columns: 2; column-gap: 0'>
            <div style='break-inside: avoid'>{{Words(31)}}</div><div>{{Words(24)}}</div><div style='height: 38px; break-inside: avoid'></div>
            <div style='break-inside: avoid'>{{Words(21)}}</div><div style='height: 165px'></div><div style='height: 63px'></div><div style='height: 31px'></div>
            <div style='height: 55px'></div><div style='height: 29px; break-inside: avoid'></div><div>{{Words(18)}}</div>
            <div id=a style='height: 73px; break-inside: avoid'></div><div id=b style='height: 163px; break-inside: avoid'></div></div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(73, Assert.Single(GetPageRects(pages, document.GetElementById("a")!)).Rect.Height);
        Assert.Equal(163, Assert.Single(GetPageRects(pages, document.GetElementById("b")!)).Rect.Height);
    }

    [Fact]
    public void Pages_StretchedMultiColumnContainerNestedInAMultiColumnContainerKeepsItsBlockSize()
    {
        // The nested container is stretched to the block size of its flex line (the 1500px of its sibling): its block size is a
        // minimum, the fragments of the container follow the ones of its sibling, and its items are in the columns of the pages
        var items = string.Concat(Enumerable.Range(0, 31).Select(i => $"<div id=r{i} style='height: 50px; break-inside: avoid'></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 }</style>
            <div style='columns: 2; column-gap: 0'><div style='height: 120px'></div><div style='display: flex'><div id=m style='flex: 1; columns: 2; column-gap: 0'>{{items}}</div><div id=s style='width: 10px; height: 1500px'></div></div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(3, pages.Count);
        Assert.Equal(GetPageRects(pages, document.GetElementById("s")!).Select(rect => (rect.Page, rect.Rect.Y, rect.Rect.Height)), GetPageRects(pages, document.GetElementById("m")!).Select(rect => (rect.Page, rect.Rect.Y, rect.Rect.Height)));
        for (var i = 0; i < 31; i++)
        {
            var rects = GetPageRects(pages, document.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture))!);
            Assert.Equal(new PhysicalSize(95, 50), Assert.Single(rects).Rect.Size);
            Assert.True(rects[0].Rect.X + rects[0].Rect.Width <= 400, $"r{i} is in the page: {rects[0]}");
        }
    }

    [Theory]
    [InlineData("<div style='position: relative; height: 100px; break-inside: avoid'><div id=p style='position: absolute; top: 10px; left: 0; right: 0; height: 20px'></div></div>", "(1, (200, 10, 200x20))")]
    [InlineData("<div style='columns: 2; column-gap: 0; break-inside: avoid'><div id=p style='height: 200px'></div></div>", "(1, (200, 0, 100x100)) (1, (300, 0, 100x100))")]
    public void Pages_MultiColumnContainerWithPositionedOrMultiColumnContentContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt(string last, string expected)
    {
        // The columns of the second page (200px wide) continue after the first page; the last box of the container (a box with an
        // absolutely positioned child, a multi-column container whose columns are 100px wide) is in them, laid out in their inline
        // size; the absolutely positioned box at the start of the container is in the first page
        var items = string.Concat(Enumerable.Range(0, 8).Select(i => $"<div id=r{i} style='height: 100px; break-inside: avoid'></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div style='columns: 2; column-gap: 0'><div style='position: relative'><div style='position: absolute; top: 0; width: 10px; height: 10px'></div></div>{{items}}{{last}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(1, new PhysicalRect(0, 0, 200, 100))], GetPageRects(pages, document.GetElementById("r6")!));
        Assert.Equal([(1, new PhysicalRect(0, 100, 200, 100))], GetPageRects(pages, document.GetElementById("r7")!));
        Assert.Equal(expected, string.Join(' ', GetPageRects(pages, document.GetElementById("p")!)));
    }

    [Theory]
    [InlineData(250, "(0, (0, 250, 20x50)) (1, (0, 0, 20x50))")]
    [InlineData(850, "(2, (0, 250, 20x50)) (3, (0, 0, 20x50))")]
    public void Pages_MultiColumnContainerWithAnAbsolutelyPositionedChildContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt(int top, string expected)
    {
        // The absolutely positioned child of the container is placed in the pages from its offset in the container, as with pages
        // of the same inline size (the content box of the container is 300px tall in the first page): the columns of the second
        // page are laid out again in its inline size
        var items = string.Concat(Enumerable.Range(0, 10).Select(i => $"<div id=r{i} style='height: 100px; break-inside: avoid'></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div style='columns: 2; column-gap: 0; position: relative'><div id=p style='position: absolute; top: {{top}}px; width: 20px; height: 100px'></div>{{items}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(expected, string.Join(' ', GetPageRects(pages, document.GetElementById("p")!)));
        Assert.Equal([(1, new PhysicalRect(0, 0, 200, 100))], GetPageRects(pages, document.GetElementById("r6")!));
    }

    [Theory]
    [InlineData("", "", 1, "(0, (0, 200, 20x20))")]
    [InlineData("", "", 7, "(1, (200, 0, 20x20))")]
    [InlineData("<div style='position: relative'>", "</div>", 4, "(0, (100, 200, 20x20))")]
    [InlineData("<div style='position: relative'>", "</div>", 9, "(1, (200, 200, 20x20))")]
    [InlineData("", "", 6, "(1, (0, 100, 20x20))", "position: relative")]
    [InlineData("", "", 4, "(0, (100, 200, 20x20))", "position: relative")]
    public void Pages_MultiColumnContainerWithAnAbsolutelyPositionedBoxAtItsStaticPositionContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt(string wrapperStart, string wrapperEnd, int after, string expected, string containerStyle = "")
    {
        // The absolutely positioned box (whose containing block is the initial containing block, a positioned ancestor, or the
        // container) is at its static position in the columns, after the given box: in the columns of the first page (once), or in
        // the columns of the second page, laid out again in its inline size
        var items = string.Concat(Enumerable.Range(0, 10).Select(i => $"<div id=r{i} style='height: 100px; break-inside: avoid'></div>" + (i == after ? "<div id=p style='position: absolute; width: 20px; height: 20px'></div>" : "")));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            {{wrapperStart}}<div style='columns: 2; column-gap: 0; {{containerStyle}}'>{{items}}</div>{{wrapperEnd}}
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(expected, string.Join(' ', GetPageRects(pages, document.GetElementById("p")!)));
        Assert.Equal([(1, new PhysicalRect(0, 0, 200, 100))], GetPageRects(pages, document.GetElementById("r6")!));
    }

    [Theory]
    [InlineData("<div style='columns: 2; column-gap: 0; position: relative'>", "</div>")]
    [InlineData("<div style='columns: 2; column-gap: 0'>", "</div>")]
    public void Pages_MultiColumnContainerWithAnAbsolutelyPositionedBoxBrokenByThePageKeepsTheInlineSizeOfThePreviousPage(string start, string end)
    {
        // The absolutely positioned box at its static position (its containing block is the container, or the initial containing
        // block) is broken by the end of the first page: the part of it in the first page is not known in the columns laid out
        // again, so the columns of the second page keep the inline size of the first one, and the box continues there
        var items = string.Concat(Enumerable.Range(0, 10).Select(i => $"<div id=r{i} style='height: 100px; break-inside: avoid'></div>" + (i == 1 ? "<div id=p style='position: absolute; width: 20px; height: 150px'></div>" : "")));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            {{start}}{{items}}{{end}}
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(0, new PhysicalRect(0, 200, 20, 100)), (1, new PhysicalRect(0, 0, 20, 50))], GetPageRects(pages, document.GetElementById("p")!));
        Assert.Equal([(1, new PhysicalRect(0, 0, 100, 100))], GetPageRects(pages, document.GetElementById("r6")!));
    }

    [Theory]
    [InlineData("column-height: 100px", 50)]
    [InlineData("column-height: 100px; column-wrap: wrap", 50)]
    [InlineData("column-height: 130px; column-wrap: wrap; row-gap: 10px", 100)]
    [InlineData("column-height: 130px; column-wrap: wrap; column-fill: auto", 50)]
    [InlineData("column-height: 400px; column-wrap: wrap", 100)]
    public void Pages_MultiColumnContainerWithAColumnHeightContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt(string style, int itemHeight)
    {
        // The rows of columns of a fixed block size continue in the second page (400px wide) as when the first page is 400px wide
        // too: the first page has the same boxes (their block sizes do not depend on the inline size), and a row broken by the end
        // of the first page continues with the rest of its block size
        var items = string.Concat(Enumerable.Range(0, 24).Select(i => $"<div id=r{i} style='height: {itemHeight}px; break-inside: avoid'></div>"));
        var rects = new List<string>();
        foreach (var firstWidth in new[] { 200, 400 })
        {
            var document = Parse($$"""
                <style>@page { size: 400px 300px; margin: 0 } @page :first { size: {{firstWidth}}px 300px }</style>
                <div style='columns: 2; column-gap: 0; {{style}}'>{{items}}</div>
                """);
            using var session = document.BeginPrint(Options);
            var pages = session.GetPages();
            rects.Add(string.Join(' ', Enumerable.Range(0, 24).Select(i => string.Join(' ', GetPageRects(pages, document.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture))!).Where(rect => rect.Page > 0)))));
        }

        Assert.Equal(rects[1], rects[0]);
        Assert.Contains("200x", rects[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Pages_MultiColumnContainerWithMonolithicContentTallerThanAColumnContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt()
    {
        // The monolithic box taller than a column is not sliced by the columns: it overflows its column, and the next column
        // starts after it. The column of the second page continues after the last column of the first page, 200px wide
        var items = string.Concat(Enumerable.Range(0, 4).Select(i => $"<div id=r{i} style='height: 100px; break-inside: avoid'></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div style='columns: 2; column-gap: 0'><div id=image style='contain: size; height: 400px'></div>{{items}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(0, new PhysicalRect(0, 0, 100, 400))], GetPageRects(pages, document.GetElementById("image")!));
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal([(0, new PhysicalRect(100, i * 100, 100, 100))], GetPageRects(pages, document.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture))!));
        }

        Assert.Equal([(1, new PhysicalRect(0, 0, 200, 100))], GetPageRects(pages, document.GetElementById("r3")!));
    }

    [Fact]
    public void Pages_MultiColumnContainerContinuedOnPagesOfSeveralInlineSizesIsLaidOutInThem()
    {
        // The pages are 200px, 300px and 400px wide: the columns of each page continue the columns of the previous one in its
        // own inline size, and the content after the container follows its last row of columns
        var items = string.Concat(Enumerable.Range(0, 14).Select(i => $"<div id=r{i} style='height: 100px; break-inside: avoid'></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :left { size: 300px 300px } @page :first { size: 200px 300px }</style>
            <div style='height: 100px'></div>
            <div id=m style='columns: 2; column-gap: 0'>{{items}}</div>
            <div id=after style='height: 20px'></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(3, pages.Count);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal([(0, new PhysicalRect(i / 2 * 100, 100 + (i % 2 * 100), 100, 100))], GetPageRects(pages, document.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture))!));
        }

        for (var i = 4; i < 10; i++)
        {
            Assert.Equal([(1, new PhysicalRect((i - 4) / 3 * 150, (i - 4) % 3 * 100, 150, 100))], GetPageRects(pages, document.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture))!));
        }

        for (var i = 10; i < 14; i++)
        {
            Assert.Equal([(2, new PhysicalRect((i - 10) / 2 * 200, (i - 10) % 2 * 100, 200, 100))], GetPageRects(pages, document.GetElementById("r" + i.ToString(CultureInfo.InvariantCulture))!));
        }

        Assert.Equal([(2, new PhysicalRect(0, 200, 400, 20))], GetPageRects(pages, document.GetElementById("after")!));
    }

    [Fact]
    public void Pages_TextOfAMultiColumnContainerContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt()
    {
        // The break is between two line boxes of the columns: the line boxes after it are laid out again in the columns of the
        // second page (190px wide instead of 90px, balanced), without repeating or skipping a word
        var words = string.Join(' ', Enumerable.Repeat("XXXXXXXXX", 120));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div id=m style='columns: 2; column-gap: 20px'><p style='margin: 0'>{{words}}</p></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(0, new PhysicalRect(0, 0, 200, 300)), (1, new PhysicalRect(0, 0, 400, 150))], GetPageRects(pages, document.GetElementById("m")!));
        Assert.Equal(60, CountWords(pages[0].Content));
        Assert.Equal(60, CountWords(pages[1].Content));
    }

    [Theory]
    [InlineData("<div style='display: grid; grid-template-columns: 1fr 1fr'><div style='break-inside: avoid'>{0}</div><div>{1}</div><div>{2}</div><div style='height: 42px'></div></div>", 36, 3, 37)] // the first item continues after the end of its row
    [InlineData("<div style='display: flex; flex-direction: column'><div>{0}</div><div>{1}</div><div style='break-inside: avoid'>{2}</div></div>", 19, 34, 7)] // the break of the second item is before the break of the page
    [InlineData("<table style='width: 100%; border-spacing: 0'><thead><tr style='height: 15px'><td></td></tr></thead><tbody><tr><td>{0}</td></tr><tr style='height: 56px'><td></td></tr><tr><td>{1}</td></tr><tr style='height: 171px'><td></td></tr><tr><td>{2}</td></tr></tbody></table>", 20, 26, 5)] // the cell of the third row continues after the end of its row
    public void Pages_RowsContinuedAfterTheBreakAreNotLaidOutAgain(string format, int words0, int words1, int words2)
    {
        // The content of a row continues in the page after the break (a parallel flow breaks apart from the flow of its
        // container): the page is laid out in the inline size of the strip, until a page that starts with the content after the
        // break. No word is lost or repeated.
        var html = string.Format(CultureInfo.InvariantCulture, format, Words(words0), Words(words1), Words(words2));
        var document = Parse($"<style>@page {{ size: 400px 75px; margin: 0 }} @page :first {{ size: 115px 75px }}</style>{html}");
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(words0 + words1 + words2, pages.Sum(page => CountWords(page.Content)));

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Fact]
    public void Pages_CellSpanningTheBrokenRowFromARowBeforeItIsNotLaidOutAgain()
    {
        // The first cell spans the first two rows, and its lines end before the break, which crosses the second row: in the wider
        // page, its lines would end below the start of the rest of the second cell. The rest of the second cell starts after
        // them, and the first cell is not laid out again in the page. No word is lost or repeated.
        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
        var document = Parse($$"""
            <style>@page { size: 285px 220px; margin: 0 } @page :first { size: 200px 220px }</style>
            <table style='width: 100%; border-spacing: 0'>
              <tr><td rowspan=2>{{Words(39)}}</td><td></td></tr>
              <tr><td rowspan=2>{{Words(24)}}</td><td></td></tr>
              <tr><td rowspan=2>{{Words(4)}}</td><td></td></tr>
            </table>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal(60, CountWords(pages[0].Content));
        Assert.Equal(7, CountWords(pages[1].Content));
    }

    [Theory]
    [InlineData("top")]
    [InlineData("middle")]
    [InlineData("bottom")]
    public void Pages_CellTallerThanAPageDoesNotCutTheRowsBesideIt(string alignment)
    {
        // The first cell spans all the rows, which take several pages: the pages break between the rows, wherever its line is
        // (the gap before the line is a possible break)
        for (var height = 90; height < 190; height += 7)
        {
            var rows = string.Concat(Enumerable.Range(0, 30).Select(i => $"<tr>{(i == 0 ? $"<td rowspan=30 style='vertical-align: {alignment}'>S</td>" : "")}<td id=r{i}>R</td></tr>"));
            var document = Parse($"<style>@page {{ size: 300px {height}px; margin: 0 }}</style><table>{rows}</table>");
            using var session = document.BeginPrint(Options);
            var pages = session.GetPages();
            Assert.True(pages.Count > 2);
            Assert.Equal(31, pages.Sum(page => CountWords(page.Content)));
            for (var i = 0; i < 30; i++)
            {
                Assert.Single(GetPageRects(pages, document.GetElementById($"r{i}")!));
            }
        }
    }

    [Fact]
    public void Pages_ShortCellDoesNotCutTheLinesOfTheCellBesideIt()
    {
        // The line of the second cell is aligned in the middle of a row that takes several pages
        var document = Parse($"<style>@page {{ size: 300px 150px; margin: 0 }} td {{ width: 50% }}</style><table style='width: 100%'><tr><td>{string.Concat(Enumerable.Repeat("<div>XXXX</div>", 30))}</td><td>S</td></tr></table>");
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.True(pages.Count > 2);
        Assert.Equal(31, pages.Sum(page => CountWords(page.Content)));
    }

    [Fact]
    public void Pages_RowWithOnlyCellsThatSpanTheNextRowsIsNotCut()
    {
        // The row has no block size: the break after it is at the same position as the break before it, but it is after the start
        // of its cell, whose line does not fit in the page
        for (var height = 100; height < 160; height += 5)
        {
            var document = Parse($$"""
                <style>@page { size: 300px {{height}}px; margin: 0 } td { padding: 12px 2px }</style>
                <table style='border-collapse: collapse'>
                  <tr><td>A</td></tr><tr><td>B</td></tr>
                  <tr><td rowspan=3>C</td></tr><tr></tr><tr></tr>
                  <tr><td rowspan=3 style='padding: 0'>D</td><td rowspan=3>E</td></tr><tr></tr><tr></tr>
                  <tr><td>F</td></tr>
                </table>
                """);
            using var session = document.BeginPrint(Options);
            Assert.Equal(6, session.GetPages().Sum(page => CountWords(page.Content)));
        }
    }

    /// <summary>Returns the number of words of the text fragments of a fragment and of its descendants.</summary>
    /// <summary>Returns the rectangles of the line boxes that have text, in the page area.</summary>
    private static List<PhysicalRect> GetLineRects(Fragment content)
    {
        var result = new List<PhysicalRect>();
        Collect(content, PhysicalOffset.Zero);
        return result;

        void Collect(Fragment fragment, PhysicalOffset origin)
        {
            var offset = origin + fragment.Offset;
            if (fragment is LineBoxFragment && CountWords(fragment) > 0)
            {
                result.Add(new PhysicalRect(offset, fragment.Size));
            }

            foreach (var child in fragment.ChildrenSpan)
            {
                Collect(child, offset);
            }
        }
    }

    private static int CountWords(Fragment fragment)
    {
        var count = fragment is TextFragment text ? text.Run.Data[text.Start..text.End].Split(' ', StringSplitOptions.RemoveEmptyEntries).Length : 0;
        foreach (var child in fragment.ChildrenSpan)
        {
            count += CountWords(child);
        }

        return count;
    }

    [Fact]
    public void Pages_GridWhoseColumnsDependOnItsInlineSizeKeepsItsLayout()
    {
        // The number of columns of the grid depends on its inline size: its items would not be in the same rows in the page area
        // of the second page, so the grid keeps the layout of the first page
        var items = string.Concat(Enumerable.Range(0, 8).Select(i => $"<div id=i{i}></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div style='display: grid; grid-template-columns: repeat(auto-fill, 100px); grid-auto-rows: 100px'>{{items}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(0, new PhysicalRect(100, 200, 100, 100))], GetPageRects(pages, document.GetElementById("i5")!));
        Assert.Equal([(1, new PhysicalRect(0, 0, 100, 100))], GetPageRects(pages, document.GetElementById("i6")!));
        Assert.Equal([(1, new PhysicalRect(100, 0, 100, 100))], GetPageRects(pages, document.GetElementById("i7")!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("flex-direction: row-reverse")]
    [InlineData("justify-content: center")]
    public void Pages_WrappingFlexContainerContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt(string style)
    {
        // The first page is 200px wide (2 items per flex line), the next ones 400px wide: the items after the break between two
        // flex lines start a new flex line in the page area of the second page, where 4 items fit per line; none is repeated or
        // skipped
        var items = string.Concat(Enumerable.Range(0, 10).Select(i => $"<div id=i{i}></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px } #c > div { flex: 0 0 100px; height: 100px }</style>
            <div id=c style='display: flex; flex-wrap: wrap; {{style}}'>{{items}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal(0, Assert.Single(GetPageRects(pages, document.GetElementById("i" + i.ToString(CultureInfo.InvariantCulture))!)).Page);
        }

        var rects = Enumerable.Range(6, 4).Select(i => Assert.Single(GetPageRects(pages, document.GetElementById("i" + i.ToString(CultureInfo.InvariantCulture))!))).ToList();
        Assert.All(rects, rect => Assert.Equal((1, 0d, 100d, 100d), (rect.Page, rect.Rect.Y, rect.Rect.Width, rect.Rect.Height)));
        Assert.Equal([0d, 100d, 200d, 300d], rects.Select(rect => rect.Rect.X).Order());
    }

    [Fact]
    public void Pages_WrappingFlexContainerBrokenInsideALineKeepsItsLayout()
    {
        // The break is inside a flex line (its items are side by side): the items after it would not be in the same lines in the
        // page area of the second page, so the flex container keeps the layout of the first page
        var items = string.Concat(Enumerable.Range(0, 4).Select(i => $"<div id=i{i}></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px } #c > div { flex: 0 0 100px; height: 200px }</style>
            <div id=c style='display: flex; flex-wrap: wrap'>{{items}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(0, new PhysicalRect(0, 200, 100, 100)), (1, new PhysicalRect(0, 0, 100, 100))], GetPageRects(pages, document.GetElementById("i2")!));
    }

    [Theory]
    [InlineData("flex: 0 1 100px", 50)]
    [InlineData("flex: 0 0 100px", 100)]
    public void Pages_WrappingFlexContainerBrokenInsideALineThatNoLongerFitsKeepsTheLineInAPageOfAnotherInlineSize(string itemStyle, double secondPageItemWidth)
    {
        // The break crosses a flex line of 4 items (80 words each, 2 words of 40px per line, 60 on the first page) in the 400px
        // wide first page: the items do not fit in one line of the 200px wide page area of the second page. As the content of
        // each item continues beside the others, they stay in one line there, shrunk (or overflowing the container)
        var items = string.Concat(Enumerable.Range(0, 4).Select(i => $"<div id=i{i}>{string.Join(' ', Enumerable.Repeat("XXXX", 80))}</div>"));
        var document = Parse($$"""
            <style>@page { size: 200px 300px; margin: 0 } @page :first { size: 400px 300px } #c > div { {{itemStyle}} }</style>
            <div id=c style='display: flex; flex-wrap: wrap'>{{items}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        for (var i = 0; i < 4; i++)
        {
            var rects = GetPageRects(pages, document.GetElementById("i" + i.ToString(CultureInfo.InvariantCulture))!);
            Assert.Equal((0, new PhysicalRect(i * 100, 0, 100, 300)), rects[0]);
            Assert.Equal((1, i * secondPageItemWidth, 0d, secondPageItemWidth), (rects[1].Page, rects[1].Rect.X, rects[1].Rect.Y, rects[1].Rect.Width));
        }

        Assert.Equal(240, CountWords(pages[0].Content));
        Assert.Equal(320, pages.Sum(page => CountWords(page.Content)));
    }

    [Theory]
    [InlineData("auto-fill")]
    [InlineData("auto-fit")]
    public void Pages_AutoRepeatGridContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt(string repeat)
    {
        // The first page is 200px wide (2 columns), the next ones 400px wide (4 columns): the items after the break between two
        // rows start a new row in the page area of the second page; none is repeated or skipped
        var items = string.Concat(Enumerable.Range(0, 10).Select(i => $"<div id=i{i}></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px } #c > div { height: 100px }</style>
            <div id=c style='display: grid; grid-template-columns: repeat({{repeat}}, 100px)'>{{items}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal(0, Assert.Single(GetPageRects(pages, document.GetElementById("i" + i.ToString(CultureInfo.InvariantCulture))!)).Page);
        }

        var rects = Enumerable.Range(6, 4).Select(i => Assert.Single(GetPageRects(pages, document.GetElementById("i" + i.ToString(CultureInfo.InvariantCulture))!))).ToList();
        Assert.All(rects, rect => Assert.Equal((1, 0d, 100d, 100d), (rect.Page, rect.Rect.Y, rect.Rect.Width, rect.Rect.Height)));
        Assert.Equal([0d, 100d, 200d, 300d], rects.Select(rect => rect.Rect.X));
    }

    [Theory]
    [InlineData("", "<div id=h style='grid-row: 1; grid-column: 1 / -1'></div>", "", 2)]
    [InlineData("grid-auto-flow: row dense", "", " style='grid-column: span 2'", 1)]
    public void Pages_AutoRepeatGridPlacedAroundTheBreakContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt(string gridStyle, string header, string secondItemStyle, int lastRowItems)
    {
        // The columns are repeated (2 columns of 100px in the 200px wide first page, 4 in the 400px wide second page). A header in
        // the first row (a definite row), or the dense packing of an item that spans the two columns (the third item fills the
        // hole before it), places the items before the break out of their order: the items after the break start a new row in the
        // page area of the second page, after the rows of the items before the break, without filling the holes before it
        var items = string.Concat(Enumerable.Range(0, 10).Select(i => $"<div id=i{i}{(i == 1 ? secondItemStyle : "")}></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px } #c > div { height: 100px }</style>
            <div id=c style='display: grid; grid-template-columns: repeat(auto-fill, 100px); {{gridStyle}}'>{{header}}{{items}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        var firstPageItems = 10 - 4 - lastRowItems;
        for (var i = 0; i < firstPageItems; i++)
        {
            Assert.Equal(0, Assert.Single(GetPageRects(pages, document.GetElementById("i" + i.ToString(CultureInfo.InvariantCulture))!)).Page);
        }

        var rects = Enumerable.Range(firstPageItems, 10 - firstPageItems).Select(i => Assert.Single(GetPageRects(pages, document.GetElementById("i" + i.ToString(CultureInfo.InvariantCulture))!))).ToList();
        Assert.Equal([.. Enumerable.Range(0, 10 - firstPageItems).Select(i => (1, new PhysicalRect(i % 4 * 100, i / 4 * 100, 100, 100)))], rects);
    }

    [Fact]
    public void Pages_AutoRepeatGridWithAnItemInADefiniteColumnContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt()
    {
        // The ninth item is in the second column: it is placed by the auto-placement cursor, so the items after the break between
        // two rows start a new row in the page area of the 400px wide second page (4 columns of 100px, 2 in the 200px wide first
        // page). The ninth item, before the cursor after the eighth one, starts the next row, and the tenth one follows it
        var items = string.Concat(Enumerable.Range(0, 10).Select(i => $"<div id=i{i}{(i == 8 ? " style='grid-column: 2'" : "")}></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px } #c > div { height: 100px }</style>
            <div id=c style='display: grid; grid-template-columns: repeat(auto-fill, 100px)'>{{items}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        for (var i = 0; i < 6; i++)
        {
            Assert.Equal(0, Assert.Single(GetPageRects(pages, document.GetElementById("i" + i.ToString(CultureInfo.InvariantCulture))!)).Page);
        }

        var rects = Enumerable.Range(6, 4).Select(i => Assert.Single(GetPageRects(pages, document.GetElementById("i" + i.ToString(CultureInfo.InvariantCulture))!))).ToList();
        Assert.Equal([(1, new PhysicalRect(0, 0, 100, 100)), (1, new PhysicalRect(100, 0, 100, 100)), (1, new PhysicalRect(100, 100, 100, 100)), (1, new PhysicalRect(200, 100, 100, 100))], rects);
    }

    [Theory]
    [InlineData("<table style='width: 100%; border-spacing: 0; table-layout: fixed'><tr>", "<td id={0} style='padding: 0'>{1}</td>", "</tr></table>", 120)]
    [InlineData("<table style='width: 100%; border-spacing: 0; table-layout: fixed'><tr>", "<td id={0} style='padding: 0; vertical-align: bottom'>{1}</td>", "</tr></table>", 120)]
    [InlineData("<div style='display: grid; grid-template-columns: 1fr 1fr'>", "<div id={0}>{1}</div>", "</div>", 120)]
    [InlineData("<div style='display: flex'>", "<div id={0} style='flex: 1 1 0'>{1}</div>", "</div>", 120)]
    [InlineData("<div style='display: flex; flex-wrap: wrap'>", "<div id={0} style='width: 50%'>{1}</div>", "</div>", 120)]
    public void Pages_RowContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt(string start, string item, string end, int firstPageWords)
    {
        // The first page is 200px wide (2 words of 40px per line in each item), the next ones 400px wide (4 words per line): the
        // break crosses the row, and the line boxes of each item after the break start again from the first word that is not on
        // the first page, at the same position. The first item has 80 words (60 on the first page, 5 lines of 4 words after
        // it), the second one 70 (10 words after it, in 3 lines). The cells of a table are broken: they are not aligned
        // (vertical-align: middle or bottom), in the first page nor in the second one
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            {{start}}{{string.Format(CultureInfo.InvariantCulture, item, "a", Words(80))}}{{string.Format(CultureInfo.InvariantCulture, item, "b", Words(70))}}{{end}}
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(0, new PhysicalRect(0, 0, 100, 300)), (1, new PhysicalRect(0, 0, 200, 50))], GetPageRects(pages, document.GetElementById("a")!));
        Assert.Equal([(0, new PhysicalRect(100, 0, 100, 300)), (1, new PhysicalRect(200, 0, 200, 50))], GetPageRects(pages, document.GetElementById("b")!));
        Assert.Equal([firstPageWords, 150 - firstPageWords], pages.Select(page => CountWords(page.Content)));

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Fact]
    public void Pages_RowWithAnItemThatEndsBeforeTheBreakStartsAfterItsContent()
    {
        // The second item ends before the break (20 words: 10 lines in the first page), its content takes 5 lines in the 400px
        // wide page area of the second page: the content of the first item after the break starts after it
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px } #c > div { flex: 1 1 0 }</style>
            <div id=c style='display: flex'><div id=a>{{Words(80)}}</div><div id=b>{{Words(20)}}</div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(0, new PhysicalRect(0, 0, 100, 300)), (1, new PhysicalRect(0, 0, 200, 50))], GetPageRects(pages, document.GetElementById("a")!));
        Assert.Equal([80, 20], pages.Select(page => CountWords(page.Content)));

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Fact]
    public void Pages_RowBrokenBetweenTheBoxesOfItsItemsIsLaidOutInAPageOfAnotherInlineSize()
    {
        // The break is before a box in each item: a2 stays 300px lower than the start of the row, b2 moves up to 150px in the
        // 400px wide page area of the second page (the paragraph before it takes 15 lines instead of 30): b2 is moved down to
        // a2, and both start the second page
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div style='display: grid; grid-template-columns: 1fr 1fr'>
              <div><div style='height: 300px'></div><div id=a2 style='height: 50px'></div></div>
              <div><p style='margin: 0'>{{string.Join(' ', Enumerable.Repeat("XXXX", 60))}}</p><div id=b2 style='height: 50px'></div></div>
            </div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(1, new PhysicalRect(0, 0, 200, 50))], GetPageRects(pages, document.GetElementById("a2")!));
        Assert.Equal([(1, new PhysicalRect(200, 0, 200, 50))], GetPageRects(pages, document.GetElementById("b2")!));
        Assert.Equal([60, 0], pages.Select(page => CountWords(page.Content)));
    }

    [Theory]
    [InlineData("display: flex", "center", 110, 30)]
    [InlineData("display: flex", "end", 100, 50)]
    [InlineData("display: flex; flex-wrap: wrap", "flex-end", 100, 50)]
    [InlineData("display: grid; grid-template-columns: 1fr 1fr", "center", 110, 30)]
    [InlineData("display: grid; grid-template-columns: 1fr 1fr", "end", 100, 50)]
    public void Pages_RowWithAnItemAlignedInItIsLaidOutInAPageOfAnotherInlineSize(string display, string alignment, int firstPageWords, double secondItemHeight)
    {
        // The second item (60 words, 30 lines in the 200px wide first page) is aligned in the row of 40 lines: it starts 5 or 10
        // lines lower, and the break crosses it. In the 400px wide page area of the second page, its content after the break
        // continues at the start of the page, as the one of the first item: as the cells of a table, the items of such a row are
        // not aligned in the next page
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px } #c > div { flex: 1 1 0; min-width: 0 }</style>
            <div id=c style='{{display}}'><div id=a>{{Words(80)}}</div><div id=b style='align-self: {{alignment}}'>{{Words(60)}}</div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal((1, new PhysicalRect(0, 0, 200, 50)), GetPageRects(pages, document.GetElementById("a")!)[^1]);
        Assert.Equal((1, new PhysicalRect(200, 0, 200, secondItemHeight)), GetPageRects(pages, document.GetElementById("b")!)[^1]);
        Assert.Equal([firstPageWords, 140 - firstPageWords], pages.Select(page => CountWords(page.Content)));

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Theory]
    [InlineData("display: grid; grid-template-columns: 1fr 1fr; align-items: start", "")]
    [InlineData("display: flex; flex-wrap: wrap; align-items: flex-start", "width: 50%")]
    public void Pages_RowWithAnItemThatEndsBeforeTheBreakIsPrintedOnce(string display, string itemStyle)
    {
        // The second item is not stretched and ends before the break (10 words, 5 lines): it is an item of the row that the break
        // crosses, whose content is in the first page, not a row before the break. In the 400px wide page area of the second
        // page, the content of the first item after the break starts after the end of the second item
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px } #c > div { {{itemStyle}} }</style>
            <div id=c style='{{display}}'><div id=a>{{string.Join(' ', Enumerable.Repeat("XXXX", 80))}}</div><div id=b>{{string.Join(' ', Enumerable.Repeat("XXXX", 10))}}</div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal((1, 200d), GetPageRects(pages, document.GetElementById("a")!) is [_, var (page, rect)] ? (page, rect.Width) : default);
        Assert.Equal([(0, new PhysicalRect(100, 0, 100, 50))], GetPageRects(pages, document.GetElementById("b")!));
        Assert.Equal([70, 20], pages.Select(page => CountWords(page.Content)));
    }

    [Fact]
    public void Pages_RowWithAnAlignedItemPushedToTheNextPageKeepsItsLayout()
    {
        // The second item is centered in the row and avoids breaks: it does not fit in the rest of the first page, and is pushed to
        // the second one, so the row keeps the layout of the first page
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px } #c > div { flex: 1 1 0; min-width: 0 }</style>
            <div id=c style='display: flex'><div id=a>{{string.Join(' ', Enumerable.Repeat("XXXX", 80))}}</div><div id=b style='align-self: center; height: 250px; break-inside: avoid'></div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal((1, 100d), GetPageRects(pages, document.GetElementById("a")!) is [_, var (page, rect)] ? (page, rect.Width) : default);
        Assert.Equal([(1, new PhysicalRect(100, 0, 100, 250))], GetPageRects(pages, document.GetElementById("b")!));
        Assert.Equal(80, pages.Sum(page => CountWords(page.Content)));
    }

    [Fact]
    public void Pages_GridItemAlignedAfterThePageInTheNextRowItSpansDoesNotPushTheNextRow()
    {
        // The first item spans the two rows and is aligned at their end, after the first page: it is placed in the second page,
        // while the item of the second row, which starts in the first page, starts there (each word is on its own line)
        var document = Parse($$"""
            <style>@page { size: 145px 155px; margin: 0 }</style>
            <div style='display: grid; grid-template-columns: 1fr 1fr'>
              <div id=a style='align-self: end; grid-area: 1 / 1 / span 2'>{{Words(13)}}</div>
              <div id=b style='grid-area: 1 / 2'>{{Words(3)}}</div>
              <div id=c style='grid-area: 2 / 2'>{{Words(39)}}</div>
            </div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(3, pages.Count);
        Assert.Equal((0, new PhysicalRect(72.5, 30, 72.5, 125)), GetPageRects(pages, document.GetElementById("c")!)[0]);
        Assert.Equal((1, new PhysicalRect(0, 135, 72.5, 20)), GetPageRects(pages, document.GetElementById("a")!)[0]);
        Assert.Equal([15, 17, 23], pages.Select(page => CountWords(page.Content)));

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Fact]
    public void Pages_GridRowWithAnItemThatSpansTheNextRowIsLaidOutInAPageOfAnotherInlineSize()
    {
        // The second item spans the two rows (100 words, 50 lines in the 200px wide first page), the break crosses the first row
        // (40 lines): in the 400px wide page area of the second page, the content after the break of both items starts at the
        // start of the page (5 and 10 lines), and the item of the second row follows the first row
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'>
              <div id=a>{{Words(80)}}</div><div id=b style='grid-row: span 2'>{{Words(100)}}</div><div id=c>{{Words(4)}}</div>
            </div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal((1, new PhysicalRect(0, 0, 200, 50)), GetPageRects(pages, document.GetElementById("a")!)[^1]);
        Assert.Equal((1, new PhysicalRect(200, 0, 200, 100)), GetPageRects(pages, document.GetElementById("b")!)[^1]);
        var c = Assert.Single(GetPageRects(pages, document.GetElementById("c")!));
        Assert.Equal((1, 0d, 200d, 10d), (c.Page, c.Rect.X, c.Rect.Width, c.Rect.Height));
        Assert.True(c.Rect.Y >= 50);
        Assert.Equal([120, 64], pages.Select(page => CountWords(page.Content)));

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Fact]
    public void Pages_AutoRepeatGridRowWithAnItemThatSpansTheNextRowIsLaidOutInAPageOfAnotherInlineSize()
    {
        // The columns are repeated (2 in the 200px wide first page, 4 in the 400px wide page area of the second page): the second
        // item spans the two rows (100 words, 50 lines), the break crosses the first row (40 lines). In the second page, the
        // content after the break of both items starts at the start of the page (10 and 20 lines in the 100px wide columns), and
        // the items after the row start the row after it, beside the second item (in the first and the third columns)
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div style='display: grid; grid-template-columns: repeat(auto-fill, 100px); align-items: start'>
              <div id=a>{{Words(80)}}</div><div id=b style='grid-row: span 2'>{{Words(100)}}</div><div id=c>{{Words(4)}}</div><div id=d>{{Words(4)}}</div>
            </div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal((1, new PhysicalRect(0, 0, 100, 100)), GetPageRects(pages, document.GetElementById("a")!)[^1]);
        Assert.Equal((1, new PhysicalRect(100, 0, 100, 200)), GetPageRects(pages, document.GetElementById("b")!)[^1]);
        var c = Assert.Single(GetPageRects(pages, document.GetElementById("c")!));
        var d = Assert.Single(GetPageRects(pages, document.GetElementById("d")!));
        Assert.Equal((1, 0d, 100d, 20d), (c.Page, c.Rect.X, c.Rect.Width, c.Rect.Height));
        Assert.Equal((1, 200d, c.Rect.Y), (d.Page, d.Rect.X, d.Rect.Y));
        Assert.True(c.Rect.Y >= 100);
        Assert.Equal([120, 68], pages.Select(page => CountWords(page.Content)));

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Fact]
    public void Pages_ContentBeforeTheEmptyRestThatTheBreakOfAPageOfAnotherInlineSizeCrossesIsNotRepeated()
    {
        // The break at the end of the 400px wide first page crosses the empty rest of a box that reserves 120px, whose content
        // (44 words, 6 lines) ends before it. In the 200px wide page area of the second page, that content (11 lines) ends
        // after the break offset from the box after it: the second page starts after that content, its last line is not laid
        // out again
        var document = Parse($$"""
            <style>@page { size: 200px 100px; margin: 0 } @page :first { size: 400px 100px }</style>
            <div id=a style='min-height: 120px'>{{Words(44)}}</div><div id=b>{{Words(4)}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([44, 4], pages.Select(page => CountWords(page.Content)));
        Assert.Equal([(1, new PhysicalRect(0, 10, 200, 10))], GetPageRects(pages, document.GetElementById("b")!));

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Fact]
    public void Pages_BoxAfterTheEmptyRestThatTheBreakOfAPageOfAnotherInlineSizeCrossesIsNotSkippedWhenTheContentBeforeItOverflows()
    {
        // As above, with a box of a fixed height: in the 200px wide page area of the second page, its content (13 lines)
        // overflows the box (120px) into the box after it. The second page starts at the box after it, not after that content
        var document = Parse($$"""
            <style>@page { size: 200px 100px; margin: 0 } @page :first { size: 400px 100px }</style>
            <div id=a style='height: 120px'>{{Words(52)}}</div><div id=b>{{Words(4)}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(1, new PhysicalRect(0, 0, 200, 10))], GetPageRects(pages, document.GetElementById("b")!));

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Theory]
    [InlineData("<div style='display: grid'><div id=b style='display: grid'><div>{0}</div></div></div>")]
    [InlineData("<div style='display: grid'><div id=b style='display: flex'><div>{0}</div></div></div>")]
    [InlineData("<div style='display: flex'><div id=b style='display: grid'><div>{0}</div></div></div>")]
    [InlineData("<div style='display: flex; flex-direction: column'><div id=b style='display: flex; flex-direction: column'><div>{0}</div></div></div>")]
    [InlineData("<div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'><div>XXXX</div><div>XXXX</div><div id=b style='grid-row: span 2; display: grid; grid-template-rows: subgrid'><div>{0}</div></div><div></div></div>")]
    public void Pages_ItemThatIsAFlexOrGridContainerGrowsWithItsContent(string html)
    {
        // The item is a flex or grid container (a subgrid of the rows of its grid): the lines of its item that the breaks push
        // make it grow, and its container with it, so that the paragraph after the container follows it
        var markup = string.Format(CultureInfo.InvariantCulture, html, string.Join(' ', Enumerable.Repeat("XXXX", 21))) + "<p id=p style='margin: 0'>XXXX</p>";
        var document = Parse("<style>@page { size: 100px 25px; margin: 0 }</style>" + markup);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();

        var b = GetPageRects(pages, document.GetElementById("b")!)[^1];
        var p = GetPageRects(pages, document.GetElementById("p")!)[0];
        Assert.True(p.Page > b.Page || (p.Page == b.Page && p.Rect.Y >= b.Rect.Bottom - 0.01), $"{p} is before the end of {b}");

        // (each word once, in the page where its line starts: a line that starts at the end of a page is sliced by the break)
        Assert.Equal(markup.Split("XXXX").Length - 1, pages.Sum(page => CountWordsStartingInPage(page.Content, 0, 25)));

        static int CountWordsStartingInPage(Fragment fragment, double y, double pageHeight)
        {
            y += fragment.Offset.Y;
            var count = fragment is TextFragment text && y >= -0.01 && y < pageHeight - 0.01 ? text.Run.Data[text.Start..text.End].Split(' ', StringSplitOptions.RemoveEmptyEntries).Length : 0;
            foreach (var child in fragment.ChildrenSpan)
            {
                count += CountWordsStartingInPage(child, y, pageHeight);
            }

            return count;
        }
    }

    [Fact]
    public void Pages_EmptyFlexContainerAtABreakIsBeforeTheBreak()
    {
        // The flex container without block size is at the position of the break before the paragraph pushed by its orphans and
        // widows: it is before the break with its items, as the paragraph without block size after it
        var document = Parse("""
            <style>@page { size: 400px 30px; margin: 0 }</style>
            <p style='margin: 0'>XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX</p>
            <div id=c style='display: flex; align-items: flex-start'><div id=a style='flex: 1 1 0; min-width: 0'></div><div id=b style='flex: none; contain: size; width: 0; height: 0'></div></div>
            <p id=e style='margin: 0'></p>
            <p id=p style='margin: 0'>XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();

        Assert.Equal((0, new PhysicalRect(0, 20, 400, 0)), Assert.Single(GetPageRects(pages, document.GetElementById("c")!)));
        Assert.Equal((0, new PhysicalRect(0, 20, 400, 0)), Assert.Single(GetPageRects(pages, document.GetElementById("a")!)));
        Assert.Equal((0, new PhysicalRect(400, 20, 0, 0)), Assert.Single(GetPageRects(pages, document.GetElementById("b")!)));
        Assert.Equal((0, new PhysicalRect(0, 20, 400, 0)), Assert.Single(GetPageRects(pages, document.GetElementById("e")!)));
        Assert.Equal((1, new PhysicalRect(0, 0, 400, 20)), Assert.Single(GetPageRects(pages, document.GetElementById("p")!)));
    }

    [Fact]
    public void Pages_ParagraphAfterASlicedLineBoxThatKeepsItsLayoutFollowsItsRest()
    {
        // The inline-block taller than the page is sliced by the break; in the 400px wide page area of the second page, the line
        // would hold words beside it: its rest keeps the layout of the first page (15px), and the lines of the paragraph after it
        // in the line, which start the strip of the new inline size, follow it. Its two lines do not fit in the rest of the page
        // (orphans and widows): they are pushed to the third page, with the empty paragraph after them
        var document = Parse("""
            <style>@page { size: 400px 30px; margin: 0 } @page :first { size: 200px 30px }</style>
            <p id=p style='margin: 0'><span style='display: inline-block; width: 250px; height: 45px; vertical-align: top'></span>XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX XXXX</p>
            <p id=e style='margin: 0'></p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();

        Assert.Equal(3, pages.Count);
        Assert.Equal([0, 0, 12], pages.Select(page => CountWords(page.Content)));
        Assert.Equal((2, new PhysicalRect(0, 20, 400, 0)), Assert.Single(GetPageRects(pages, document.GetElementById("e")!)));
    }

    [Fact]
    public void Pages_GridRowWithASubgridIsLaidOutInAPageOfAnotherInlineSize()
    {
        // The second item of the grid is a subgrid of its two rows: its items are in the rows of the grid. The break crosses the
        // first row (40 lines of the first item, 35 of the first item of the subgrid in the 100px wide columns of the 200px wide
        // first page): in the 400px wide page area of the second page, the content after the break of both items starts at the
        // start of the page (5 and 3 lines), and the item of the second row of the subgrid follows the first row
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'>
              <div id=a>{{Words(80)}}</div>
              <div style='grid-row: span 2; display: grid; grid-template-rows: subgrid; align-items: start'><div id=b>{{Words(70)}}</div><div id=c>{{Words(4)}}</div></div>
            </div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal((1, new PhysicalRect(0, 0, 200, 50)), GetPageRects(pages, document.GetElementById("a")!)[^1]);
        Assert.Equal((1, new PhysicalRect(200, 0, 200, 30)), GetPageRects(pages, document.GetElementById("b")!)[^1]);
        var c = Assert.Single(GetPageRects(pages, document.GetElementById("c")!));
        Assert.Equal((1, 200d, 200d, 10d), (c.Page, c.Rect.X, c.Rect.Width, c.Rect.Height));
        Assert.True(c.Rect.Y >= 50);
        Assert.Equal([120, 34], pages.Select(page => CountWords(page.Content)));

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Theory]
    [InlineData("<div style='display: grid'><div id=a>{0}</div><div id=b>{1}</div></div>")]
    [InlineData("<div style='display: grid'><div id=a style='grid-row: span 2; display: grid; grid-template-rows: subgrid'>{0}</div><div id=b>{1}</div></div>")]
    [InlineData("<table style='border-spacing: 0'><tr><td id=a style='padding: 0'>{0}</td></tr><tr><td id=b style='padding: 0'>{1}</td></tr></table>")]
    [InlineData("<div style='display: flex; flex-wrap: wrap'><div id=a style='width: 100%'>{0}</div><div id=b style='width: 100%'>{1}</div></div>")]
    [InlineData("<div style='display: grid'><div id=a>{0}</div></div><div style='display: grid'><div id=b>{1}</div></div>")]
    [InlineData("<div style='display: grid'><div id=a>{0}</div></div><div id=b>{1}</div>")]
    [InlineData("<div style='display: grid'><div><div style='display: grid'><div id=a>{0}</div></div></div><div id=b>{1}</div></div>")]
    public void Pages_ContentAfterARowWhoseItemEndsInAPageAfterTheEndOfTheRowInTheStripIsNotSliced(string content)
    {
        // Each page of 25px has two lines of the item, and 5px that no line fits in: its 10 lines (100px, the first four pages
        // hold 100px of the strip) end in the fifth page, which the flow of the rows starts at the end of the row too. The
        // content after the row follows the item in that page, its first line does not fit in the 5px left: it starts the next page
        var document = Parse($$"""
            <style>@page { size: 40px 25px; margin: 0 } body { orphans: 1; widows: 1 }</style>
            {{string.Format(CultureInfo.InvariantCulture, content, Words(10), Words(3))}}
            <p id=c style='margin: 0'>{{Words(1)}}</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal((4, new PhysicalRect(0, 0, 40, 20)), GetPageRects(pages, document.GetElementById("a")!)[^1]);
        Assert.Equal([(5, new PhysicalRect(0, 0, 40, 25)), (6, new PhysicalRect(0, 0, 40, 10))], GetPageRects(pages, document.GetElementById("b")!));
        Assert.Equal([(6, new PhysicalRect(0, 10, 40, 10))], GetPageRects(pages, document.GetElementById("c")!));

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Fact]
    public void Pages_RowsAfterARowWhoseItemEndsAtTheEndOfAPageAfterTheEndOfTheRowInTheStripStartTheNextPage()
    {
        // The item fills the page that its last lines are in, which the flow of the rows starts at the end of the row (its 20 lines
        // take 10 pages of 25px, with the 5px block at the end of the last one, instead of 205px in the strip): the next row would
        // be after the end of that page, and the last one above the start of the next page
        var document = Parse($$"""
            <style>@page { size: 40px 25px; margin: 0 }</style>
            <div style='display: grid'>
              <div id=a>{{Words(20)}}<div style='height: 5px'></div></div>
              <div id=b>{{Words(2)}}</div>
              <div id=c>{{Words(1)}}</div>
            </div>
            <p id=d style='margin: 0'>{{Words(1)}}</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal((9, new PhysicalRect(0, 0, 40, 25)), GetPageRects(pages, document.GetElementById("a")!)[^1]);
        Assert.Equal([(10, new PhysicalRect(0, 0, 40, 20))], GetPageRects(pages, document.GetElementById("b")!));
        Assert.Equal([(11, new PhysicalRect(0, 0, 40, 10))], GetPageRects(pages, document.GetElementById("c")!));
        Assert.Equal([(11, new PhysicalRect(0, 10, 40, 10))], GetPageRects(pages, document.GetElementById("d")!));

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Theory]
    [InlineData("<div id=b style='break-before: page'>XXXX</div></div>")]
    [InlineData("</div><div id=b style='break-before: page'>XXXX</div>")]
    public void Pages_ForcedBreakAfterARowWhoseItemEndsInAPageAfterTheEndOfTheRowInTheStripIsTaken(string content)
    {
        // The flow of the rows starts the last page of the item at the end of the row, where the forced break is (see
        // Pages_ContentAfterARowWhoseItemEndsInAPageAfterTheEndOfTheRowInTheStripIsNotSliced): it is taken after the item, although
        // the content after it fits in the 15px left in the page
        var document = Parse($$"""
            <style>@page { size: 40px 25px; margin: 0 }</style>
            <div style='display: grid'><div id=a>{{string.Join(' ', Enumerable.Repeat("XXXX", 20))}}<br>X</div>{{content}}
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal((10, new PhysicalRect(0, 0, 40, 10)), GetPageRects(pages, document.GetElementById("a")!)[^1]);
        Assert.Equal([(11, new PhysicalRect(0, 0, 40, 10))], GetPageRects(pages, document.GetElementById("b")!));
        Assert.Equal(12, pages.Count);
    }

    [Theory]
    [InlineData("50px 50px", "<div id=a style='height: 80px'></div><div id=b style='break-before: page'></div>", 0, 80, 50)]
    [InlineData("100px 100px", "<div id=a style='grid-area: 1 / 1; margin-top: 100px; height: 100px'></div><div style='grid-area: 1 / 1; height: 100px'></div><div id=b style='grid-area: 2 / 1; height: 20px'></div>", 1, 100, 20)]
    [InlineData("100px 100px", "<div id=a style='grid-area: 1 / 1; margin-top: 100px; height: 50px'></div><div style='grid-area: 1 / 1; height: 100px'></div><div id=b style='grid-area: 2 / 1; break-inside: avoid'></div>", 1, 50, 100)]
    public void Pages_ItemThatOverflowsItsRowIsNotInThePageOfTheNextRow(string rows, string items, int page, double blockSize, double nextBlockSize)
    {
        // The item overflows its row of a fixed block size: in the strip, its block-end edge is at a position of the next row, which
        // is shifted after it and starts the next page. The item ends in its page
        var document = Parse($$"""
            <style>@page { size: 50px 100px; margin: 0 }</style>
            <div style='display: grid; grid-template-rows: {{rows}}'>{{items}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(page, new PhysicalRect(0, 0, 50, blockSize))], GetPageRects(pages, document.GetElementById("a")!));
        Assert.Equal([(page + 1, new PhysicalRect(0, 0, 50, nextBlockSize))], GetPageRects(pages, document.GetElementById("b")!));
    }

    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 4)]
    public void Pages_StretchedItemOfASubgridContinuedOnAPageOfAnotherInlineSizeGrowsWithItsLinesPushedByTheBreaks(int orphans, int page)
    {
        // The third item of the grid is a subgrid of its last two rows, whose item (its text, 7 lines in the 40px wide first
        // column of the 25px wide first page) is stretched in its first row (70px). The pages of 25px push its third, fifth and
        // seventh lines (5px at the end of each page): as the stretched items of a grid whose rows are automatic, the item grows
        // with them, and the subgrid with it: its last line is in the fourth page (the grid keeps the layout of the first page in
        // the 200px wide next ones), before the paragraph after the grid, which is laid out in their inline size from there. Only
        // one line of the paragraph fits below the item: with two orphans, the paragraph starts the next page
        var document = Parse($$"""
            <style>@page { size: 200px 25px; margin: 0 } @page :first { size: 25px 25px }</style>
            <div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'>
              <div></div><div></div>
              <div id=a style='grid-row: span 2; display: grid; grid-template-rows: subgrid'>{{Words(7)}}</div>
              <div style='height: 55px'></div>
            </div>
            <p id=b style='margin: 0; orphans: {{orphans}}'>{{Words(15)}}</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(22, pages.Sum(page => CountWords(page.Content)));
        Assert.Equal([25, 25, 25, 10], GetPageRects(pages, document.GetElementById("a")!).Select(rect => rect.Rect.Height));
        Assert.Equal((3, new PhysicalRect(0, 0, 40, 10)), GetPageRects(pages, document.GetElementById("a")!)[^1]);
        Assert.Equal(page, GetPageRects(pages, document.GetElementById("b")!)[0].Page);

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Theory]
    [InlineData("", new double[] { 25, 25, 25, 10 })]
    [InlineData("grid-template-rows: 0 70px 0", new double[] { 25, 25, 20, 0 })]
    public void Pages_StretchedItemOfASubgridGrowsWithItsContentsPushedByTheBreaksUnlessTheRowsOfItsGridAreFixed(string rows, double[] blockSizes)
    {
        // The rows of a subgrid are sized by its grid: as the stretched items of a grid, an item stretched in the rows of the
        // subgrid (its text) grows with its lines pushed by the breaks when they are automatic, and the subgrid with it, not when
        // they are fixed (as in Blink, its last line overflows it, in the fourth page)
        var document = Parse($$"""
            <style>@page { size: 25px 25px; margin: 0 }</style>
            <div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start; {{rows}}'>
              <div></div><div></div>
              <div id=a style='grid-row: span 2; display: grid; grid-template-rows: subgrid'>{{Words(7)}}</div>
              <div style='height: 55px'></div>
            </div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(blockSizes, GetPageRects(pages, document.GetElementById("a")!).Select(rect => rect.Rect.Height));
        Assert.Equal(7, pages.Sum(page => CountWords(page.Content)));

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Theory]
    [InlineData("<table style='width: 100%; border-spacing: 0'><tr style='height: 100px'><td></td></tr><tr style='height: 100px'><td></td></tr><tr style='height: 100px'><td></td></tr><tr id=r style='height: 100px'><td></td></tr></table>")]
    [InlineData("<table style='width: 100%; border-spacing: 0'><tbody><tr style='height: 300px'><td></td></tr></tbody><tbody id=r><tr style='height: 100px'><td></td></tr></tbody></table>")]
    [InlineData("<div style='display: flex; flex-direction: column'><div style='height: 100px'></div><div style='height: 100px'></div><div style='height: 100px'></div><div id=r style='height: 100px'></div></div>")]
    [InlineData("<div style='display: grid; grid-template-columns: 1fr 1fr; grid-auto-rows: 100px'><div></div><div></div><div></div><div></div><div></div><div></div><div id=r></div><div id=m></div></div>")]
    [InlineData("<div style='display: grid; grid-template-columns: subgrid; grid-auto-rows: 100px'><div></div><div></div><div></div><div id=r></div></div>")]
    public void Pages_GridRowWithAnItemBrokenBetweenItsRowsIsLaidOutInAPageOfAnotherInlineSize(string rows)
    {
        // The break is between the rows of the table (or the items of the column flex container, the rows of a grid, of a subgrid
        // of the columns) of the second item, and crosses the paragraph of the first one (160 words, 4 per line in the 200px wide
        // columns of the 400px wide first page, 120 on it). In the 100px wide columns of the 200px wide second page, the first 120
        // words take 60 lines: the rows after the break are moved down to the content after the break of the paragraph (all the
        // items of the first row of a grid), and both start at the start of the page
        var document = Parse($$"""
            <style>@page { size: 200px 300px; margin: 0 } @page :first { size: 400px 300px }</style>
            <div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'><div id=a>{{string.Join(' ', Enumerable.Repeat("XXXX", 160))}}</div><div>{{rows}}</div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal((1, new PhysicalRect(0, 0, 100, 200)), GetPageRects(pages, document.GetElementById("a")!)[^1]);
        var mate = document.GetElementById("m");
        Assert.Equal([(1, new PhysicalRect(100, 0, mate is null ? 100 : 50, 100))], GetPageRects(pages, document.GetElementById("r")!));
        if (mate is not null)
        {
            Assert.Equal([(1, new PhysicalRect(150, 0, 50, 100))], GetPageRects(pages, mate));
        }

        Assert.Equal([120, 40], pages.Select(page => CountWords(page.Content)));
    }

    [Theory]
    [InlineData("<div style='display: grid; grid-template-columns: 1fr 1fr'><div id=b1>{0}</div><div id=b2>{0}</div></div>")]
    [InlineData("<table style='width: 100%; border-spacing: 0; table-layout: fixed'><tr><td id=b1 style='padding: 0'>{0}</td><td id=b2 style='padding: 0'>{0}</td></tr></table>")]
    [InlineData("<div style='display: flex'><div id=b1 style='flex: 1 1 0'>{0}</div><div id=b2 style='flex: 1 1 0'>{0}</div></div>")]
    public void Pages_GridRowWithARowBrokenInAnItemIsLaidOutInAPageOfAnotherInlineSize(string nestedRow)
    {
        // The second item of the grid row has a row of its own (a grid, a table row, a flex line), which the break crosses: its
        // items are items of the row. In the 400px wide first page, the paragraph of the first item has 4 words per line (120 of
        // 160 words on it), the ones of the nested row 2 (60 of 80); in the 200px wide second page, 2 and 1: the content after
        // the break of all of them starts at the start of the page, in the new inline size
        var words = string.Join(' ', Enumerable.Repeat("XXXX", 80));
        var document = Parse($$"""
            <style>@page { size: 200px 300px; margin: 0 } @page :first { size: 400px 300px }</style>
            <div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'><div id=a>{{words}} {{words}}</div><div>{{string.Format(CultureInfo.InvariantCulture, nestedRow, words)}}</div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal((1, new PhysicalRect(0, 0, 100, 200)), GetPageRects(pages, document.GetElementById("a")!)[^1]);
        Assert.Equal((1, new PhysicalRect(100, 0, 50, 200)), GetPageRects(pages, document.GetElementById("b1")!)[^1]);
        Assert.Equal((1, new PhysicalRect(150, 0, 50, 200)), GetPageRects(pages, document.GetElementById("b2")!)[^1]);
        Assert.Equal([240, 80], pages.Select(page => CountWords(page.Content)));
    }

    [Fact]
    public void Pages_GridRowWithAParagraphOfAColumnFlexItemMovedDownIsLaidOutInAPageOfAnotherInlineSize()
    {
        // The paragraphs of the items are items of column flex containers, after two boxes of 40px: in the 200px wide columns of
        // the 400px wide first page (4 words per line), the break crosses the third line of the first paragraph (9 words), and
        // the second one (8 words, which avoids breaks) ends at it. In the 100px wide columns of the 200px wide second page, the
        // content after the break of the first paragraph is moved down to the end of the second one: the flex item grows with
        // its line boxes (its block size measured in another layout of the strip is not used), and its last word starts the page
        var document = Parse($$"""
            <style>@page { size: 200px 100px; margin: 0 } @page :first { size: 400px 100px }</style>
            <div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'>
              <div style='display: flex; flex-direction: column'><div style='height: 40px'></div><div style='height: 40px'></div><div id=a>{{Words(9)}}</div></div>
              <div style='display: flex; flex-direction: column; break-inside: avoid'><div style='height: 40px'></div><div style='height: 40px'></div><div>{{Words(8)}}</div></div>
            </div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal((1, new PhysicalRect(0, 0, 100, 10)), GetPageRects(pages, document.GetElementById("a")!)[^1]);
        Assert.Equal([16, 1], pages.Select(page => CountWords(page.Content)));

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Fact]
    public void Pages_ParagraphsOfNestedGridItemsGrowTheirGridItemsBeforeAPageOfAnotherInlineSize()
    {
        // The grid is broken inside its first row (the first item avoids breaks), so the row keeps the layout of the 400px wide
        // strip of the first page in the 300px wide pages. In the pages of 25px (two lines and 5px), the paragraph of the nested
        // grid of the second item (20 lines, 200px in the strip) grows its grid item and the row, up to the page 9. The second row
        // does not fit in the 5px left in that page: the page after the break between the rows is laid out again in its inline
        // size (one word per line in the 75px wide columns of the nested grid), and the paragraph after the grid follows the
        // paragraph of the nested grid of the last item
        var document = Parse($$"""
            <style>@page { size: 300px 25px; margin: 0 } @page :first { size: 400px 25px }</style>
            <div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'>
              <div style='height: 100px; break-inside: avoid'><div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'><div></div><div style='height: 50px'></div></div></div>
              <div><div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'><div id=c>{{Words(39)}}</div><div style='height: 50px'></div></div></div>
              <div><div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'><div id=a>{{Words(39)}}</div><div style='height: 50px'></div></div></div>
            </div>
            <p id=b style='margin: 0'>{{Words(2)}}</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(80, pages.Sum(page => CountWords(page.Content)));
        Assert.Equal((9, new PhysicalRect(200, 0, 100, 20)), GetPageRects(pages, document.GetElementById("c")!)[^1]);
        Assert.Equal((10, new PhysicalRect(0, 0, 75, 25)), GetPageRects(pages, document.GetElementById("a")!)[0]);
        Assert.Equal((29, new PhysicalRect(0, 0, 75, 10)), GetPageRects(pages, document.GetElementById("a")!)[^1]);
        Assert.Equal((29, new PhysicalRect(0, 10, 300, 10)), Assert.Single(GetPageRects(pages, document.GetElementById("b")!)));

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Theory]
    [InlineData(15, "<div style='display: grid; grid-template-columns: 1fr 1fr'><div></div><div id=i style='contain: size; width: 0; height: 0'></div></div>")]
    [InlineData(5, "<div style='display: grid'><div style='height: 10px'></div><div id=i style='height: 0'></div></div>")]
    public void Pages_GridItemsWithoutBlockSizeAtABreakAfterTheGridAreBeforeIt(int offset, string grid)
    {
        // The second page, 100px wide, starts the content laid out again in its inline size. The first line of the paragraph
        // after the grid fits in it, not its second one: the break is before the paragraph (orphans: 2), after the grid and the
        // empty paragraph that follows it. The items of the grid at the position of the break, without block size (the items of
        // a grid without block size, an item in the last row of a grid), are before it: they are in the second page with their
        // grid and the empty paragraph
        var document = Parse($$"""
            <style>@page { size: 100px 25px; margin: 0 } @page :first { size: 200px 25px }</style>
            <div style='height: 25px'></div>
            <div style='height: {{offset}}px'></div>
            {{grid}}
            <p id=e style='margin: 0'></p>
            <p id=p style='margin: 0'>XXXX XXXX XXXX</p>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(1, 15d, 0d)], GetPageRects(pages, document.GetElementById("i")!).Select(rect => (rect.Page, rect.Rect.Y, rect.Rect.Height)));
        Assert.Equal([(1, new PhysicalRect(0, 15, 100, 0))], GetPageRects(pages, document.GetElementById("e")!));
        Assert.Equal(2, GetPageRects(pages, document.GetElementById("p")!)[0].Page);
        Assert.Equal(3, pages.Sum(page => CountWords(page.Content)));
    }

    [Theory]
    [InlineData("<div style='display: grid; grid-template-columns: 1fr 1fr'><div></div><div id=i style='contain: size; width: 0; height: 0'></div></div>")]
    [InlineData("<div style='display: flex'><div></div><div id=i style='contain: size; width: 0; height: 0'></div></div>")]
    public void Pages_ItemsWithoutBlockSizeAtTheEndOfAPageStayInItWithTheirContainer(string container)
    {
        // The monolithic box fills 3 pages: the container, its items and the paragraph without block size are at the end of the
        // third page, before the break that the next box needs. The items are in that page with their container and the paragraph
        // that follows it (they were in the next page, after the paragraph, fuzz regression)
        var document = Parse($$"""
            <style>@page { size: 100px 25px; margin: 0 }</style>
            <div style='contain: size; height: 75px'></div>
            {{container}}
            <p id=e style='margin: 0'></p>
            <div id=n style='contain: size; height: 50px'></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(2, 25d, 0d)], GetPageRects(pages, document.GetElementById("i")!).Select(rect => (rect.Page, rect.Rect.Y, rect.Rect.Height)));
        Assert.Equal([(2, 25d)], GetPageRects(pages, document.GetElementById("e")!).Select(rect => (rect.Page, rect.Rect.Y)));
        Assert.Equal(3, GetPageRects(pages, document.GetElementById("n")!)[0].Page);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(300)]
    public void Pages_GridItemThatSpansTheRowBeforeTheBreakIsLaidOutInAPageOfAnotherInlineSize(int firstRowHeight)
    {
        // The paragraph of the first item spans the two rows of the grid (400px tall in the 100px wide columns of the first
        // page): the break crosses its second row (or, after a first row of 300px, is between the rows). It continues beside the
        // second row in the 400px wide page area of the second page (200px wide columns)
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'><div id=a style='grid-row: span 2'>{{string.Join(' ', Enumerable.Repeat("XXXX", 80))}}</div><div style='height: {{firstRowHeight}}px'></div><div id=b style='height: 100px'></div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal((1, 200d), GetPageRects(pages, document.GetElementById("a")!) is [_, var (page, rect)] ? (page, rect.Width) : default);
        Assert.Equal(80, pages.Sum(page => CountWords(page.Content)));
        Assert.Equal(200, GetPageRects(pages, document.GetElementById("b")!)[^1].Rect.Width);
    }

    [Fact]
    public void Pages_RowWithACellThatSpansTheNextRowIsLaidOutInAPageOfAnotherInlineSize()
    {
        // The second cell spans the two rows (100 words, 50 lines in the 200px wide first page), the break crosses the first row
        // (40 lines): in the 400px wide page area of the second page, the content after the break of both cells starts at the
        // start of the page (5 and 10 lines), and the second row follows the first one. The rows share the block size of the
        // second cell (25 lines), which ends with the second row
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px } td { padding: 0; vertical-align: top }</style>
            <table style='width: 100%; border-spacing: 0; table-layout: fixed'>
              <tr><td id=a>{{Words(80)}}</td><td id=b rowspan=2>{{Words(100)}}</td></tr>
              <tr><td id=c>{{Words(4)}}</td></tr>
            </table>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        var a = GetPageRects(pages, document.GetElementById("a")!)[^1];
        var b = GetPageRects(pages, document.GetElementById("b")!)[^1];
        var c = Assert.Single(GetPageRects(pages, document.GetElementById("c")!));
        Assert.Equal((1, 0d, 0d, 200d), (a.Page, a.Rect.X, a.Rect.Y, a.Rect.Width));
        Assert.Equal((1, 200d, 0d, 200d, 100d), (b.Page, b.Rect.X, b.Rect.Y, b.Rect.Width, Round(b.Rect.Height)));
        Assert.Equal((1, 0d, 200d, 100d), (c.Page, c.Rect.X, c.Rect.Width, Round(c.Rect.Bottom)));
        Assert.Equal(Round(a.Rect.Bottom), Round(c.Rect.Y));
        Assert.Equal([120, 64], pages.Select(page => CountWords(page.Content)));

        static double Round(double value) => Math.Round(value, 6, MidpointRounding.AwayFromZero);

        static string Words(int count) => string.Join(' ', Enumerable.Repeat("XXXX", count));
    }

    [Theory]
    [InlineData("display: flex", "")]
    [InlineData("display: grid; grid-template-columns: 1fr 1fr", "")]
    [InlineData("display: flex", "padding-top: 20px")]
    [InlineData("display: grid; grid-template-columns: 1fr 1fr", "padding-top: 20px")]
    public void Pages_RowWithAnItemAlignedAfterTheBreakIsLaidOutInAPageOfAnotherInlineSize(string display, string firstItemStyle)
    {
        // The second item is aligned at the end of the row, after the break (the paragraph of the first item is 400px tall in the
        // first page, 100px wide): it starts the second page whole, beside the rest of the paragraph, which continues in the
        // 400px wide page area (200px wide columns); the items are not aligned there (with a padding before the paragraph, the
        // second item is moved down to its content, see LayoutContext.AnchorPushes)
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px } #c > div { flex: 1 1 0; min-width: 0 }</style>
            <div id=c style='{{display}}'><div id=a style='{{firstItemStyle}}'>{{string.Join(' ', Enumerable.Repeat("XXXX", 80))}}</div><div id=b style='align-self: end; height: 100px'></div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal((1, 200d), GetPageRects(pages, document.GetElementById("a")!) is [_, var (page, rect)] ? (page, rect.Width) : default);
        Assert.Equal([(1, new PhysicalRect(200, 0, 200, 100))], GetPageRects(pages, document.GetElementById("b")!));
        Assert.Equal(80, pages.Sum(page => CountWords(page.Content)));
    }

    [Theory]
    [InlineData(400, 100)]
    [InlineData(100, 200)]
    public void Pages_RowWithAMonolithicItemIsLaidOutInAPageOfAnotherInlineSizeWhenItEndsBeforeTheBreak(int height, double secondPageWidth)
    {
        // The second item is monolithic (size containment, as an image): when the break crosses it, it is sliced, and as wide as
        // its column it is not the same in another inline size, so the row keeps the layout of the first page; when it ends
        // before the break, the paragraph of the first item continues in the 400px wide page area of the second page
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'><div id=a>{{string.Join(' ', Enumerable.Repeat("XXXX", 80))}}</div><div id=b style='contain: size; height: {{height}}px'></div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal((1, secondPageWidth), GetPageRects(pages, document.GetElementById("a")!) is [_, var (page, rect)] ? (page, rect.Width) : default);
        Assert.Equal(80, pages.Sum(page => CountWords(page.Content)));
    }

    [Theory]
    [InlineData("<div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'>", "<div id=m style='contain: size; width: 80px; height: 400px'></div>", "</div>", 200)]
    [InlineData("<div style='display: flex; align-items: flex-start'>", "<div id=m style='flex: none; contain: size; width: 80px; height: 400px'></div>", "</div>", 320)]
    [InlineData("<div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'>", "<div style='padding-top: 20px'><div id=m style='contain: size; width: 80px; height: 400px'></div><div style='height: 20px'></div></div>", "</div>", 200)]
    [InlineData("<table style='width: 100%; border-spacing: 0'><tr>", "<td style='padding: 0; width: 80px'><div id=m style='contain: size; width: 80px; height: 400px'></div></td>", "</tr></table>", 320)]
    [InlineData("<div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'>", "<div id=m style='contain: size; width: 80%; height: 400px'></div>", "</div>", 100)]
    [InlineData("<div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'>", "<div style='line-height: 0'><span id=m style='display: inline-block; width: 80px; height: 400px; vertical-align: top'></span></div>", "</div>", 200)]
    [InlineData("<div style='display: flex; align-items: flex-start'>", "<div style='flex: none; width: 80px; line-height: 0'><span id=m style='display: inline-block; width: 80px; height: 400px; vertical-align: top'></span></div>", "</div>", 320)]
    [InlineData("<table style='width: 100%; border-spacing: 0'><tr>", "<td style='padding: 0; width: 80px; line-height: 0'><span id=m style='display: inline-block; width: 80px; height: 400px; vertical-align: top'></span></td>", "</tr></table>", 320)]
    [InlineData("<div style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'>", "<div style='line-height: 0'><span id=m style='display: inline-block; width: 80px; height: 400px; vertical-align: top'></span> XXXX</div>", "</div>", 100)]
    public void Pages_RowWithAMonolithicItemSlicedByTheBreakIsLaidOutInAPageOfAnotherInlineSize(string start, string item, string end, double secondPageWidth)
    {
        // The monolithic content of the second item (a box with size containment, as an image, or a line box with an
        // inline-block) is taller than the 300px tall pages: the break slices it. When it has the same size and content in the
        // 400px wide page area of the second page, its rest continues there, the paragraph of the first item continues beside it
        // in that inline size, from the same position; else (80% of its column, a line that holds a word in a wider column) the
        // rest of the row keeps the layout of the first page. The content after the row is laid out in that inline size (50%: 200px)
        var tag = start.StartsWith("<table", StringComparison.Ordinal) ? "td style='padding: 0'" : "div";
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            {{start}}<{{tag}} id=a>{{string.Join(' ', Enumerable.Repeat("XXXX", 80))}}</{{tag.Split(' ')[0]}}>{{item}}{{end}}
            <div id=after style='width: 50%; height: 10px'></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal((1, secondPageWidth), GetPageRects(pages, document.GetElementById("a")!) is [_, var (page, rect), ..] ? (page, rect.Width) : default);
        Assert.Equal((1, 200d), GetPageRects(pages, document.GetElementById("after")!) is [var (afterPage, afterRect)] ? (afterPage, afterRect.Width) : default);
        Assert.Equal(item.Contains("XXXX", StringComparison.Ordinal) ? 81 : 80, pages.Sum(page => CountWords(page.Content)));
        var sliced = GetPageRects(pages, document.GetElementById("m")!);
        Assert.Equal(2, sliced.Count);
        Assert.Equal((1, sliced[0].Rect.Y - 300, sliced[0].Rect.Width, sliced[0].Rect.Height), (sliced[1].Page, sliced[1].Rect.Y, sliced[1].Rect.Width, sliced[1].Rect.Height));
    }

    [Fact]
    public void Pages_AutoRepeatGridWithAPlacedItemKeepsItsLayout()
    {
        // An item with a definite column is not placed in the order of the items: the grid keeps the layout of the first page
        var items = string.Concat(Enumerable.Range(0, 10).Select(i => $"<div id=i{i}></div>"));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px } #c > div { height: 100px } #i9 { grid-column: 1 }</style>
            <div id=c style='display: grid; grid-template-columns: repeat(auto-fill, 100px)'>{{items}}</div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal([(1, new PhysicalRect(0, 0, 100, 100))], GetPageRects(pages, document.GetElementById("i6")!));
        Assert.Equal([(1, new PhysicalRect(100, 0, 100, 100))], GetPageRects(pages, document.GetElementById("i7")!));
    }

    [Theory]
    [InlineData("<div id=m style='contain: size; width: 150px; height: 400px'></div>", 200)]
    [InlineData("<div id=m style='contain: size; width: 150px; height: 700px'></div>", 200)]
    [InlineData("<svg id=m width=150 height=400 style='display: block'></svg>", 200)]
    [InlineData("<p style='margin: 0; line-height: 0'><span id=m style='display: inline-block; width: 150px; height: 400px; vertical-align: top'></span></p>", 200)]
    [InlineData("<div id=m style='contain: size; width: 50%; height: 400px'></div>", 200)]
    [InlineData("<div id=m style='contain: size; width: 50%; height: 700px'></div>", 200)]
    [InlineData("<div id=m style='contain: size; width: 150px; height: 400px; margin: 0 auto'></div>", 200)]
    [InlineData("<p style='margin: 0; line-height: 0; text-align: center'><span id=m style='display: inline-block; width: 150px; height: 400px; vertical-align: top'></span></p>", 200)]
    [InlineData("<p style='margin: 0; line-height: 0'><span id=m style='display: inline-block; width: 170px; height: 400px; vertical-align: top'></span> XXXX XXXX</p>", 100)]
    [InlineData("<p style='margin: 0; line-height: 0'><span id=m style='display: inline-block; width: 25%; height: 400px; vertical-align: top'></span><span style='display: inline-block; width: calc(150px - 25%); height: 400px; vertical-align: top'></span></p>", 200)]
    [InlineData("<div id=m style='contain: size; box-sizing: border-box; width: 150px; height: 400px; padding-left: 10%'><div style='height: 10px'></div></div>", 200)]
    public void Pages_ContentSlicedByTheBreakContinuesInAPageOfAnotherInlineSize(string content, double width)
    {
        // The monolithic content (a box with size containment, an SVG image, an inline-block in a line box) is taller than the 300px
        // tall pages: the break slices it. The rest of it continues in the 400px wide pages after the first one when it is laid
        // out the same way in them (the same size and inline position, the same line box); else (another size or position, also
        // when only the content of the line box or of the box changes: inline-blocks whose widths change, a child moved by a
        // percentage padding) the rest of it keeps the layout of the first page. The content after it is laid out in them (50%:
        // 200px), unless it starts beside the content before it: the lines of the words after the inline-block have no height,
        // at the end of the sliced line, so the pages keep the layout of the first page (100px)
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            {{content}}
            <div id=b style='width: 50%; height: 10px'></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        var sliced = GetPageRects(pages, document.GetElementById("m")!);
        Assert.Equal((0, 0d), (sliced[0].Page, sliced[0].Rect.Y));
        Assert.Equal((pages.Count - 1, width), GetPageRects(pages, document.GetElementById("b")!) is [var (page, rect)] ? (page, rect.Width) : default);
        for (var i = 1; i < sliced.Count; i++)
        {
            // (the rest of the content continues where the previous page ends)
            Assert.Equal(i, sliced[i].Page);
            Assert.Equal(sliced[0].Rect.Height, sliced[i].Rect.Height);
            Assert.Equal(sliced[0].Rect.X, sliced[i].Rect.X);
            Assert.Equal(-300 * i, sliced[i].Rect.Y);
        }

        Assert.Equal(content.Contains("XXXX", StringComparison.Ordinal) ? 2 : 0, pages.Sum(page => CountWords(page.Content)));
    }

    [Theory]
    [InlineData("columns: 2; column-gap: 0", "height: 100px; break-inside: avoid", "<div id=p style='position: absolute; width: 20px; height: 150px'></div>", 10, "(1, (100, 100, 100x100))", "(1, (0, 200, 200x10))")]
    [InlineData("columns: 2; column-gap: 0; position: relative", "height: 100px; break-inside: avoid", "<div style='anchor-name: --k'></div><div id=p style='position: absolute; position-anchor: --k; top: anchor(bottom); width: 20px; height: 10px'></div>", 10, "(1, (100, 100, 100x100))", "(1, (0, 200, 200x10))")]
    [InlineData("columns: 2; column-gap: 0", "height: 100px; break-inside: avoid", "<div style='columns: 2; column-gap: 0'><div style='height: 1000px'></div></div>", 4, "(1, (100, 0, 100x100))", "(1, (0, 200, 200x10))")]
    [InlineData("display: grid; grid-template-columns: repeat(auto-fill, 100px); grid-auto-rows: 100px", "", "<div style='grid-column: 1'></div>", 10, "(1, (0, 100, 100x100))", "(1, (0, 200, 200x10))")]
    [InlineData("display: grid; grid-template-columns: repeat(auto-fill, 100px); grid-template-rows: repeat(5, 100px); grid-auto-flow: column", "", "", 10, "(1, (100, 100, 100x100))", "(1, (0, 200, 200x10))")]
    [InlineData("display: flex; flex-wrap: wrap", "flex: 0 0 100px; height: 200px", "", 4, "(0, (100, 200, 100x100)) (1, (100, 0, 100x100))", "(1, (0, 100, 200x10))")]
    public void Pages_ContentAfterAContainerThatCannotContinueIsLaidOutInAPageOfAnotherInlineSize(string containerStyle, string itemStyle, string extra, int count, string expected, string afterExpected)
    {
        // The first page is 200px wide, the second one 400px wide. The container cannot continue in the second page in its
        // inline size (a multi-column container with an absolutely positioned box broken by the first page, an anchored
        // absolutely positioned box, or a nested multi-column container broken by it; a grid whose columns depend on its width
        // and whose items are not placed in their order; a flex line broken by the page): the rest of it keeps the layout of the
        // first page (its last item is 100px wide), and the content after it is laid out in the page area of the second page
        // (50%: 200px)
        var items = string.Concat(Enumerable.Range(0, count).Select(i => (i == count - 1 ? $"<div id=last style='{itemStyle}'></div>" : $"<div style='{itemStyle}'></div>") + (i == 1 ? extra : "")));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <div style='{{containerStyle}}'>{{items}}</div>
            <div id=after style='width: 50%; height: 10px'></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal((expected, afterExpected), (string.Join(' ', GetPageRects(pages, document.GetElementById("last")!)), string.Join(' ', GetPageRects(pages, document.GetElementById("after")!))));
    }

    [Fact]
    public void Pages_ParagraphContinuedOnAPageOfAnotherInlineSizeIsLaidOutInIt()
    {
        // The first page is 200px wide (2 words of 90px per line: 29 lines after the border and the padding), the next ones 400px
        // wide: the line boxes of the paragraph after the break start again from the first word that is not on the first page,
        // in lines of 4 words (the 42 words left make 11 lines; the fragment has no block-start edges)
        var words = string.Join(' ', Enumerable.Repeat("XXXXXXXXX", 100));
        var document = Parse($$"""
            <style>@page { size: 400px 300px; margin: 0 } @page :first { size: 200px 300px }</style>
            <p id=p style='margin: 0; border-top: 5px solid; padding-top: 5px'>{{words}}</p>
            <div id=after style='height: 10px'></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(0, new PhysicalRect(0, 0, 200, 300)), (1, new PhysicalRect(0, 0, 400, 110))], GetPageRects(pages, document.GetElementById("p")!));
        Assert.Equal([(1, new PhysicalRect(0, 110, 400, 10))], GetPageRects(pages, document.GetElementById("after")!));

        // (no word is repeated or skipped at the break: the text fragments of the pages follow each other in the text)
        var ranges = new List<(int Page, int Start, int End)>();
        foreach (var page in pages)
        {
            CollectText(page.Content, page.Index);
        }

        Assert.Equal(58, ranges.Count(range => range.Page == 0));
        Assert.Equal(42, ranges.Count(range => range.Page == 1));
        for (var i = 0; i < ranges.Count; i++)
        {
            Assert.Equal(i * 10, ranges[i].Start);
            Assert.Equal((i * 10) + 9, ranges[i].End);
        }

        void CollectText(Fragment fragment, int page)
        {
            if (fragment is TextFragment text)
            {
                // (one fragment per word: the spaces of the lines are collapsed or hang at their end)
                foreach (var (start, end) in SplitWords(text))
                {
                    ranges.Add((page, start, end));
                }
            }

            foreach (var child in fragment.ChildrenSpan)
            {
                CollectText(child, page);
            }
        }

        static IEnumerable<(int Start, int End)> SplitWords(TextFragment text)
        {
            var data = text.Run.Data;
            for (var start = text.Start; start < text.End;)
            {
                while (start < text.End && data[start] == ' ')
                {
                    start++;
                }

                var end = start;
                while (end < text.End && data[end] != ' ')
                {
                    end++;
                }

                if (end > start)
                {
                    yield return (start, end);
                }

                start = end;
            }
        }
    }

    [Fact]
    public void Pages_TableHeaderAndFooterAreRepeated()
    {
        // https://drafts.csswg.org/css-tables-3/#repeated-headers: in the pages, the header and the footer groups are repeated
        // whatever their break-inside (as in Gecko) when they are not taller than a quarter of the page area
        var document = Parse("""
            <table style='border-spacing: 0'>
              <thead><tr><td style='padding: 0'><div style='width: 100px; height: 20px'></div></td></tr></thead>
              <tfoot><tr><td style='padding: 0'><div style='height: 20px'></div></td></tr></tfoot>
              <tbody><tr><td style='padding: 0'><div id=cell style='height: 320px'></div></td></tr></tbody>
            </table>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2, pages.Count);
        Assert.Equal([(0, new PhysicalRect(0, 20, 100, 160)), (1, new PhysicalRect(0, 20, 100, 160))], GetPageRects(pages, document.GetElementById("cell")!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("border-collapse: collapse")]
    public void Paint_AllocationsAreProportionalToTheRowsOfATable(string tableStyle)
    {
        Measure(100);
        var allocated = Measure(1000);
        Assert.InRange(Measure(4000), allocated, allocated * 5);

        long Measure(int rows)
        {
            var document = Parse($$"""
                <style>td { border: 1px solid; padding: 0 }</style>
                <table style='{{tableStyle}}'><col style='background: silver'><thead><tr><td>A</thead>{{string.Concat(Enumerable.Repeat("<tr><td>X<td>Y<td>Z", rows))}}</table>
                """);
            using var session = document.BeginPrint(Options);
            Assert.True(session.GetPages().Count > rows / 20);
            var before = GC.GetAllocatedBytesForCurrentThread();
            session.Paint();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    public void Paint_CollapsedBordersOfAPageAreTheOnesOfItsRows()
    {
        // 18 rows of 11px in each page of 200px, some cells span 3 rows, and a row is not rendered
        var rows = string.Concat(Enumerable.Range(0, 60).Select(i => $"<tr{(i == 21 ? " style='visibility: collapse'" : "")}>{(i % 3 == 0 ? "<td rowspan=3>X" : "")}<td>Y"));
        var document = Parse($"<style>table {{ border-collapse: collapse }} td {{ border: 1px solid; padding: 0 }}</style><table>{rows}</table>");
        using var session = document.BeginPrint(Options);
        var pages = session.Paint();
        Assert.Equal(4, pages.Count);

        // The row lines of each page, 11px apart
        Assert.Equal([19, 19, 19, 6], pages.Select(page => GetRowLines(page).Count));
        foreach (var page in pages)
        {
            var lines = GetRowLines(page);
            Assert.Equal(Enumerable.Range(0, lines.Count).Select(i => 50d + (i * 11)), lines);
        }

        static List<double> GetRowLines(PrintedPage page)
            => [.. page.DisplayList.Items.ToArray().OfType<DrawRectItem>().Where(item => item.Rect is { Width: > 1, Height: <= 1 }).Select(item => item.Rect.Top).Distinct().Order()];
    }

    // The effects of an inline box apply to its blocks and to its floats on the pages that have no fragment of the inline box
    [Theory]
    [InlineData("opacity: 0.4", "<div>a<br>a<br>a<br>a<br>a<br>a<br>a<br>a<br>a<br>a<br>a<br>a</div>", 3)]
    [InlineData("opacity: 0.4", "text<div style='break-before: page'>a<br>a</div><div style='break-before: page'>a</div>text", 3)]
    [InlineData("opacity: 0.4", "text<b style='float: right'>a<br>a<br>a<br>a<br>a</b>", 2)]
    [InlineData("opacity: 0.4", "<i>text<div>a<br>a<br>a<br>a<br>a<br>a<br>a<b style='position: relative'>a</b></div></i>", 2)]
    [InlineData("filter: blur(1px)", "<div>a<br>a<br>a<br>a<br>a<br>a</div>", 2)]
    public void Paint_EffectsOfAnInlineBoxApplyOnEveryPage(string style, string content, int pageCount)
    {
        var document = Parse($$"""
            <style>@page { size: 200px 200px; margin: 0 } body { margin: 0; font: 20px/50px Ahem } a { {{style}} }</style>
            <a>{{content}}</a>
            """);
        using var session = document.BeginPrint(new PrintOptions());

        // (each page can be painted several times)
        for (var painting = 0; painting < 2; painting++)
        {
            var pages = session.Paint();
            Assert.Equal(pageCount, pages.Count);
            foreach (var page in pages)
            {
                var saves = new Stack<bool>();
                var texts = 0;
                foreach (var item in page.DisplayList.Items)
                {
                    switch (item)
                    {
                        case SaveItem:
                            saves.Push(false);
                            break;

                        case SaveLayerItem layer:
                            Assert.Equal("a", (layer.Source as Element)?.LocalName);
                            saves.Push(true);
                            break;

                        case RestoreItem:
                            saves.Pop();
                            break;

                        case DrawGlyphsItem:
                            texts++;
                            Assert.Equal(1, saves.Count(isLayer => isLayer));
                            break;
                    }
                }

                Assert.True(texts > 0);
            }
        }
    }

    [Fact]
    public void Paint_BlocksOfAnInlineStackingContextArePaintedOnTheirPages()
    {
        // The first fragment of the inline box is on the first page: its blocks on the next pages, layers or not, are painted there
        // with the opacity of the inline box
        var document = Parse("""
            <style>body { margin: 0 } a { opacity: 0.4 } div { height: 150px }</style>
            <a href="#">text<div id=a style="background: red"></div><div id=b style="background: lime"></div><div id=c style="background: blue; position: relative"></div>after</a>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.Paint();
        Assert.Equal(["a b", "b c", "c"], pages.Select(GetTranslucentBoxes));

        static string GetTranslucentBoxes(PrintedPage page)
        {
            var layers = 0;
            var result = new List<string>();
            foreach (var item in page.DisplayList.Items)
            {
                layers += item is SaveLayerItem or SaveItem ? 1 : item is RestoreItem ? -1 : 0;
                if (item is DrawRectItem { Source: Element { LocalName: "div" } source })
                {
                    Assert.True(layers > 0);
                    result.Add(source.Id);
                }
            }

            return string.Join(' ', result);
        }
    }

    [Theory]
    [InlineData("position: fixed; bottom: 0")]
    [InlineData("position: absolute; top: 0")]
    [InlineData("position: absolute; top: 250px")]
    [InlineData("position: absolute; top: 450px")]
    public void Paint_PositionedBoxInAnInlineStackingContextIsPaintedOnThePagesWithoutTheInlineBox(string style)
    {
        // The inline box is on the first page, and the fragments of the box positioned in the page are on others: the pages without
        // fragment of the inline box paint them in the stacking context of the page
        var document = Parse($"<span style='opacity: 0.9'>x<div>Title<div id=box style='{style}; width: 20px; height: 10px; background: red'></div></div></span><div style='height: 500px'></div>");
        using var session = document.BeginPrint(Options);
        var expected = GetPageRects(session.GetPages(), document.GetElementById("box")!).ConvertAll(rect => rect.Page);
        Assert.NotEmpty(expected);

        var first = session.Paint();
        Assert.Equal(expected, GetPages(first));

        // A second painting is the same
        Assert.Equal(first.Select(page => page.DisplayList.Dump()), session.Paint().Select(page => page.DisplayList.Dump()));

        static List<int> GetPages(IReadOnlyList<PrintedPage> pages)
            => [.. Enumerable.Range(0, pages.Count).Where(i => pages[i].DisplayList.Items.ToArray().Any(item => item is DrawRectItem { Source: Element { Id: "box" } }))];
    }

    [Fact]
    public void Paint_TreeOrderOfTheBoxesIsComputedOnceForAllThePages()
    {
        // The fixed positioned boxes are repeated in each page, whose painting order sorts them in tree order
        var document = Parse($"<div style='position: fixed'>A</div><div style='position: fixed; opacity: 0.5'>B</div>{string.Concat(Enumerable.Repeat("<p style='break-after: page'>X</p>", 20))}");
        using var session = document.BeginPrint(Options);
        var pages = session.Paint();
        Assert.True(pages.Count >= 20);
        Assert.Equal(1, document.GetLayoutEngine().BoxTreeIndex.ComputeCount);
    }

    [Theory]
    [InlineData(91, "", 1, false)]
    [InlineData(91, "columns: 2; column-gap: 0", 1, false)]
    [InlineData(100, "columns: 2; column-gap: 0", 13, true)]
    public void Pages_RowAfterARowThatEndsWithThePageStartsAfterTheRepeatedHeader(int pageHeight, string style, int padding, bool hasFooter)
    {
        // The page ends in the border spacing between the two rows, or in the padding of the first row, before the repeated footer:
        // the spacing disappears, and the second row starts after the header of the next page
        for (var lines = 4; lines < 40; lines++)
        {
            var document = Parse($$"""
                <style>@page { size: 320px {{pageHeight}}px; margin: 0 } td { padding: 1px 0; line-height: 18px } .long { padding: {{padding}}px 0 }</style>
                <table style='border-spacing: 2px'>
                  <thead id=header><tr style='height: 15px'><td></td></tr></thead>
                  {{(hasFooter ? "<tfoot id=footer><tr style='height: 15px'><td></td></tr></tfoot>" : "")}}
                  <tbody><tr id=r0><td class=long><div style='{{style}}'>{{string.Join("<br>", Enumerable.Repeat("XX", lines))}}</div></td></tr><tr id=r1><td>XX</td></tr></tbody>
                </table>
                """);
            using var session = document.BeginPrint(new PrintOptions { PageWidth = 320, PageHeight = pageHeight });
            var pages = session.GetPages();
            var rows = GetPageRects(pages, document.GetElementById("r1")!);
            Assert.True(rows.Count == 1, $"{lines} lines: the row is in {rows.Count} pages");
            var (page, row) = rows[0];
            var headerBottom = GetPageRects(pages, document.GetElementById("header")!).Single(rect => rect.Page == page).Rect.Bottom;
            Assert.True(row.Top >= headerBottom - 0.01, $"{lines} lines: the row starts at {row.Top}, before the end of the header at {headerBottom}");
            if (hasFooter)
            {
                var footerTop = GetPageRects(pages, document.GetElementById("footer")!).Single(rect => rect.Page == page).Rect.Top;
                Assert.True(row.Bottom <= footerTop + 0.01, $"{lines} lines: the row ends at {row.Bottom}, after the start of the footer at {footerTop}");
            }
        }
    }

    [Fact]
    public void Pages_RepeatedFooterFollowsTheLastRowAfterACellThatSpansRows()
    {
        // The cells that span 12 rows are broken between their rows: the footer repeated on each page follows the last row of the
        // page (as in Blink), on the pages after the first one too
        var rows = string.Concat(Enumerable.Range(0, 30).Select(i => $"<tr id=r{i}>{(i % 12 == 0 ? "<td rowspan=12>Group</td>" : "")}<td>Row</td></tr>"));
        var document = Parse($$"""
            <style>td { padding: 0; line-height: 20px }</style>
            <div style='height: 50px'></div>
            <table style='border-spacing: 0'>
              <thead><tr><td>Day</td><td>Talk</td></tr></thead>
              <tfoot><tr><td id=footer colspan=2>Footer</td></tr></tfoot>
              <tbody>{{rows}}</tbody>
            </table>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 300, PageHeight = 260, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        var pages = session.GetPages();
        Assert.True(pages.Count > 2);
        var footers = GetPageRects(pages, document.GetElementById("footer")!);
        Assert.Equal(pages.Count, footers.Count);
        foreach (var (page, footer) in footers)
        {
            var lastRowBottom = Enumerable.Range(0, 30).SelectMany(i => GetPageRects(pages, document.GetElementById($"r{i}")!)).Where(rect => rect.Page == page).Max(rect => rect.Rect.Bottom);
            Assert.Equal(lastRowBottom, footer.Top);
        }
    }

    [Theory]
    [InlineData(100, "", 4, 20)]
    [InlineData(150, "", 4, 20)]
    [InlineData(324, "break-inside: avoid", 30, 8)]
    [InlineData(260, "break-inside: avoid", 30, 8)]
    public void Pages_RepeatedFooterDoesNotCoverTheRowsThatACellSpans(int pageHeight, string rowStyle, int rowCount, int rowSpan)
    {
        // Cells that span the next rows are broken by the pages: the rows after the break are in the next page, before the footer
        // repeated at the end of the page, and the footer of the table follows the last row (it is not broken before the end of
        // the body). In the first scenarios, the three cells of the first row span the next rows, which have no cell of their own
        var text = string.Join(' ', Enumerable.Repeat("XXXXXX", 12));
        var rows = string.Concat(Enumerable.Range(0, rowCount).Select(i => (rowSpan > rowCount, i % rowSpan) switch
        {
            (true, 0) => $"<tr id=r{i} style='height: 40px'>{string.Concat(Enumerable.Repeat($"<td rowspan={rowSpan} style='vertical-align: baseline; padding: 12px 2px 0'>{text}</td>", 3))}</tr>",
            (true, _) => $"<tr id=r{i}></tr>",
            (false, 0) => $"<tr id=r{i}><td rowspan={rowSpan} style='vertical-align: bottom; padding: 12px 2px 0'>XXXXXX XXXXXX</td><td>XX</td><td>XX</td></tr>",
            (false, _) => $"<tr id=r{i}><td>XX</td><td>XX</td></tr>",
        }));
        var document = Parse($$"""
            <style>@page { size: 320px {{pageHeight}}px; margin: 0 } td { border: 1px solid; width: 90px } tr { {{rowStyle}} }</style>
            <table style='border-spacing: 6px'>
              <thead><tr style='height: 15px'><td></td></tr></thead>
              <tfoot id=footer><tr style='height: 15px'><td></td></tr></tfoot>
              <tbody>{{rows}}</tbody>
            </table>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 320, PageHeight = pageHeight });
        var pages = session.GetPages();
        Assert.True(pages.Count > 1);
        var footers = GetPageRects(pages, document.GetElementById("footer")!);
        Assert.Equal(pages.Count, footers.Count);
        foreach (var (page, footer) in footers)
        {
            Assert.Equal(15, footer.Height);
            var rowsBottom = Enumerable.Range(0, rowCount).SelectMany(i => GetPageRects(pages, document.GetElementById($"r{i}")!)).Where(rect => rect.Page == page).Max(rect => rect.Rect.Bottom);
            Assert.True(footer.Top >= rowsBottom - 0.01, $"The footer at {footer.Top} covers a row that ends at {rowsBottom} in the page {page}");
        }
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public void Pages_BreakBeforeTheFooterLeavesRoomForItsRepeatedCopy(int wordCount)
    {
        // The rows that the cells of a row with break-inside: avoid span end in the page, but not before the footer: the break
        // before the footer leaves room for the copy of the footer repeated at the end of the page, as a break between the rows,
        // and the page does not end inside the footer of the table (a break that violates break-inside: avoid between the rows
        // is better)
        var text = string.Join(' ', Enumerable.Repeat("XXXXXX", wordCount));
        var document = Parse($$"""
            <style>@page { size: 320px 100px; margin: 0 } td { border: 1px solid; width: 90px }</style>
            <table style='border-spacing: 2px'>
              <tfoot id=footer><tr style='height: 15px'><td></td></tr></tfoot>
              <tr id=r0 style='break-inside: avoid'><td rowspan=20 style='padding: 12px 2px 0'>{{text}}</td><td rowspan=2>XX</td><td rowspan=8>XX</td></tr>
              <tr id=r1></tr><tr id=r2><td rowspan=2>XX</td></tr><tr id=r3></tr>
            </table>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 320, PageHeight = 100 });
        var pages = session.GetPages();
        Assert.True(pages.Count > 1);
        var footers = GetPageRects(pages, document.GetElementById("footer")!);
        Assert.Equal(pages.Count, footers.Count);
        foreach (var (page, footer) in footers)
        {
            Assert.Equal(15, footer.Height);
            var rowsBottom = Enumerable.Range(0, 4).SelectMany(i => GetPageRects(pages, document.GetElementById($"r{i}")!)).Where(rect => rect.Page == page).Select(rect => rect.Rect.Bottom).DefaultIfEmpty(0).Max();
            Assert.True(footer.Top >= rowsBottom - 0.01, $"The footer at {footer.Top} covers a row that ends at {rowsBottom} in the page {page}");
        }
    }

    [Theory]
    [InlineData("top")]
    [InlineData("middle")]
    public void Pages_RowWithBreakInsideAvoidKeepsTheRowsItsCellsSpan(string alignment)
    {
        // https://drafts.csswg.org/css-break-3/#break-within: a break between the rows that a cell spans breaks the cell, which is
        // in the first of these rows: the row avoids it (as in Blink), and the rows of each group are on the same page, also when
        // the line of the cell is in the first row
        var rows = string.Concat(Enumerable.Range(0, 30).Select(i => $"<tr id=r{i}>{(i % 3 == 0 ? "<td rowspan=3>Room</td>" : "")}<td>Talk</td></tr>"));
        for (var leadHeight = 0; leadHeight < 260; leadHeight += 10)
        {
            var document = Parse($$"""
                <style>td { padding: 0; line-height: 20px; vertical-align: {{alignment}} } tr { break-inside: avoid }</style>
                <div style='height: {{leadHeight}}px'></div>
                <table style='border-spacing: 0'>{{rows}}</table>
                """);
            using var session = document.BeginPrint(new PrintOptions { PageWidth = 400, PageHeight = 260, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
            var pages = session.GetPages();
            Assert.True(pages.Count > 2);
            for (var i = 0; i < 30; i++)
            {
                var rects = GetPageRects(pages, document.GetElementById($"r{i}")!);
                Assert.Single(rects);
                Assert.Equal(GetPageRects(pages, document.GetElementById($"r{i - (i % 3)}")!)[0].Page, rects[0].Page);
            }
        }
    }

    [Theory]
    [InlineData(60)]
    [InlineData(15)]
    public void Pages_AvoidBreakRowAfterTallHeaderIsNotSliced(int headerHeight)
    {
        // A header that is not repeated (taller than a quarter of the page) and leaves 5px at the bottom of the page is separated
        // from the row after it: the row, which avoids breaks and does not fit, is pushed whole to the next page, instead of placing
        // a slice of it there that the next page repeats. A repeated header is not separated from the row: the row is broken.
        // Either way, each word is printed once
        var words = string.Join(' ', Enumerable.Repeat("XXXX", 28));
        var document = Parse($$"""
            <table style='width: 100%; border-spacing: 0'>
              <thead style='break-inside: avoid'><tr style='height: {{headerHeight}}px'><td></td></tr></thead>
              <tbody><tr id=r0 style='break-inside: avoid'><td>{{words}}</td></tr><tr id=r1><td>XXXX XXXX</td></tr></tbody>
            </table>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 300, PageHeight = 65, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        var pages = session.GetPages();
        if (headerHeight * 4 > 65)
        {
            Assert.Equal([(1, new PhysicalRect(0, 0, 300, 52))], GetPageRects(pages, document.GetElementById("r0")!));
        }

        var count = 0;
        foreach (var page in pages)
        {
            Count(page.Content);
        }

        Assert.Equal(30, count);

        void Count(Fragment fragment)
        {
            if (fragment is TextFragment text)
            {
                count += text.Run.Data[text.Start..text.End].Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            }

            foreach (var child in fragment.ChildrenSpan)
            {
                Count(child);
            }
        }
    }

    /// <summary>Returns the words of each page, sorted, separated by spaces (the pages are separated by <c> | </c>).</summary>
    private static string GetPageWords(IReadOnlyList<LayoutPage> pages)
    {
        return string.Join(" | ", pages.Select(page =>
        {
            var words = new List<string>();
            Collect(page.Content, words);
            words.Sort(StringComparer.Ordinal);
            return string.Join(' ', words);
        }));

        static void Collect(Fragment fragment, List<string> words)
        {
            if (fragment is TextFragment text)
            {
                words.AddRange(text.Run.Data[text.Start..text.End].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            }

            foreach (var child in fragment.ChildrenSpan)
            {
                Collect(child, words);
            }
        }
    }

    [Theory]
    [InlineData("<div class=h>a</div><div class=abs>NOTE</div><h1>b</h1>", "NOTE a | b")]
    [InlineData("<div class=page>a</div><div class=abs>NOTE</div><p class=m>b</p>", "a | NOTE b")]
    [InlineData("<div class=page>a</div><div class=abs style='bottom: -10px'>NOTE</div><p class=m>b</p>", "a | NOTE b")]
    [InlineData("<p>LINES</p><div class=abs style='top: 10px'>NOTE</div>", "0 1 2 3 4 NOTE | 5 6 7 8 9 | 10 11")]
    [InlineData("<p>LINES</p><div class=abs style='top: 80px'>NOTE</div>", "0 1 2 3 4 | 5 6 7 8 9 NOTE | 10 11")]
    [InlineData("<p>LINES</p><div class=abs style='top: 30px'>A<br>B<br>C<br>D</div>", "0 1 2 3 4 A B | 5 6 7 8 9 C D | 10 11")]
    [InlineData("<div class=page>a</div><p class=m>LINES</p><div class=abs style='top: 30px'>A<br>B<br>C<br>D</div>", "A B a | 0 1 2 3 4 C D | 5 6 7 8 9 | 10 11")]
    [InlineData("<div class=h>a<div class=abs>NOTE<div class=abs style='top: 110px'>IN</div></div></div><p>LINES</p>", "0 1 NOTE a | 2 3 4 5 6 | 10 11 7 8 9 IN")]
    public void Pages_AbsolutelyPositionedBoxIsPrintedOnceAroundABreakToAnotherInlineSize(string body, string expected)
    {
        // The document is laid out again from the start of the second page, which is wider: an absolutely positioned box is in the
        // page of its position, whatever the position in the new layout of the content that was before the break. In the initial
        // containing block, then in a relatively positioned one
        body = body.Replace("LINES", string.Join("<br>", Enumerable.Range(0, 12)), StringComparison.Ordinal);
        foreach (var container in (ReadOnlySpan<string>)["static", "relative"])
        {
            var document = Parse($$"""
                <style>
                  @page { size: 400px 50px; margin: 0 } @page :first { size: 200px 50px }
                  p, h1 { margin: 0; font: inherit } h1 { break-before: page } .m { margin-top: 8px } .h { height: 30px } .page { height: 50px } .abs { position: absolute; left: 50px }
                </style>
                <div style='position: {{container}}'>{{body}}</div>
                """);
            using var session = document.BeginPrint(Options);
            var words = GetPageWords(session.GetPages());

            // (a box placed from the block-end edge of a relatively positioned container is not in the same page)
            if (container == "static" || !body.Contains("bottom", StringComparison.Ordinal))
            {
                Assert.Equal(expected, words);
            }
        }
    }

    [Theory]
    [InlineData("<p><span class=f>A<br>B<br>C<br>D<br>E<br>F<br>G</span>LINES</p>", "A B C D E a b c d e | F G f g h i j | k l")]
    [InlineData("<p>a<br>b<br>c<br>d<br><span class=f>A<br>B<br>C</span>REST</p>", "A a b c d e | B C f g h i j | k l")]
    [InlineData("<p><span class=f>A<br>B</span>LINES</p>", "A B a b c d e | f g h i j | k l")]
    [InlineData("<p>a<br>b<br>c<br>d<br><span class='f u'>A<br>B<br>C</span>REST</p>", "a b c d e | A B C f g h i j | k l")]
    [InlineData("<div>a<br>b<br>c<br>d<br><b><div class='f u'>A<br>B<br>C</div></b>REST</div>", "a b c d e | A B C f g h i j | k l")]
    [InlineData("<p>LINES<br><span class=f>A<br>B</span>m<br>n</p>", "a b c d e | f g h i j | A B k l m n")]
    [InlineData("<div style='height: 20px'><p>LINES</p></div><div class=f>A<br>B</div>", "A B a b c d e | f g h i j | k l")]
    [InlineData("<div style='height: 20px'><p>LINES</p></div><p>N<span class=f>A<br>B</span></p>", "A B N a b c d e | f g h i j | k l")]
    [InlineData("<div style='height: 20px'><p>LINES</p></div><div class=f>A<br>B<br>C<br>D<br>E</div>", "A B C a b c d e | D E f g h i j | k l")]
    [InlineData("<p>M<br>N<br>O<br>P</p><div class=f>A<br>B<br>C</div><div style='height: 20px; orphans: 1'>LINES</div><div class=f style='clear: both'>D<br>E</div>", "A M N O P a | B C D E b c d e f | g h i j | k l")]
    public void Pages_FloatOfAParagraphBrokenBetweenPagesOfOtherInlineSizesIsPrintedOnce(string body, string expected)
    {
        // The lines after the break are laid out again in the width of the second page, from the line that starts it: the floats
        // before that line that continue in the page, or that are pushed to it, are printed too, and the ones printed before are not
        // printed again (also a float after the box that the lines overflow)
        body = body.Replace("LINES", "a<br>b<br>c<br>d<br>e<br>f<br>g<br>h<br>i<br>j<br>k<br>l", StringComparison.Ordinal)
            .Replace("REST", "e<br>f<br>g<br>h<br>i<br>j<br>k<br>l", StringComparison.Ordinal);
        var document = Parse($$"""
            <style>
              @page { size: 400px 50px; margin: 0 } @page :first { size: 200px 50px }
              p { margin: 0 } b { font: inherit } .f { float: left; width: 50px } .u { break-inside: avoid }
            </style>
            {{body}}
            """);
        using var session = document.BeginPrint(Options);
        Assert.Equal(expected, GetPageWords(session.GetPages()));
    }

    [Fact]
    public void Pages_FloatAfterABoxWhoseContentIsLongerInTheNextPageIsPrinted()
    {
        // In the width of the second page, the first paragraph is taller than its box: the float after the box would be before the
        // start of that page, and would be lost. The page keeps the width of the first page
        var document = Parse($$"""
            <style>
              @page { size: 100px 50px; margin: 0 } @page :first { size: 400px 50px }
              p { margin: 0; orphans: 1; widows: 1 }
            </style>
            <div style='height: 60px'>
              <p>{{string.Join(' ', Enumerable.Repeat("mmmmmmmm", 12))}}</p>
              <p style='break-before: page'>a<br>b<br>c<br>d<br>e<br>f</p>
            </div>
            <div style='float: left; width: 50px'>N</div>
            """);
        using var session = document.BeginPrint(Options);
        Assert.EndsWith("mmmmmmmm | N a b c d e | f", GetPageWords(session.GetPages()), StringComparison.Ordinal);
    }

    [Fact]
    public void Pages_AbsolutelyPositionedBoxOfAParagraphBrokenBetweenPagesOfOtherInlineSizesIsPrintedOnce()
    {
        // The box is in the first lines of the paragraph, and its inset places it in the second page, where the lines start after it
        var document = Parse("""
            <style>
              @page { size: 400px 50px; margin: 0 } @page :first { size: 200px 50px }
              p { margin: 0 } span { position: absolute; left: 50px; top: 70px }
            </style>
            <p>a<br>b<span>NOTE</span><br>c<br>d<br>e<br>f<br>g<br>h<br>i<br>j<br>k<br>l</p>
            """);
        using var session = document.BeginPrint(Options);
        Assert.Equal("a b c d e | NOTE f g h i j | k l", GetPageWords(session.GetPages()));
    }

    [Theory]
    [InlineData("<div style='height: 0'>LINES</div>", "a b c d e | f g h i j | k l")]
    [InlineData("<div style='height: 30px'><p id=t>LINES</p></div><p>N</p>", "N a b c d e | f g h i j | k l", 400)]
    [InlineData("<section><div style='height: 30px'><p id=t>LINES</p></div><p>N</p></section><p>M</p>", "M N a b c d e | f g h i j | k l", 400)]
    [InlineData("<div style='height: 30px'><p id=t>LINES</p></div><p style='break-before: page'>N</p>", "a b c d e | N f g h i j | k l")]
    [InlineData("<div style='height: 20px'><p>LINES</p></div><div style='height: 20px'><p>A<br>B<br>C<br>D<br>E<br>F</p></div>", "A B C a b c d e | D E F f g h i j | k l")]
    [InlineData("<div style='height: 20px'><p>LINES</p></div><p>A<br>B<br>C<br>D<br>E<br>F</p>", "A B C a b c d e | D E F f g h i j | k l")]
    [InlineData("<div style='height: 30px'><p>LINES</p></div><p style='position: relative'>N<span style='position: absolute; top: 40px'>O</span></p>", "N a b c d e | O f g h i j | k l")]
    [InlineData("<div style='height: 60px'><div style='width: 50%; aspect-ratio: 2'></div><p style='break-before: page'>b</p></div><p>N</p>", " | N b")]
    [InlineData("<div style='display: grid; grid-auto-rows: 20px'><div style='height: 40px'>a<br>b<p style='break-before: page'>c<br>d</p></div><p>N</p></div>", "N a b | c d")]
    [InlineData("<div style='display: flex'><div><div style='height: 20px'><p>LINES</p></div><p>N</p></div></div>", "N a b c d e | f g h i j | k l")]
    [InlineData("<div style='display: flex'><div style='width: 50%'><div style='height: 20px'><p>LINES</p></div><p>N</p></div><div style='width: 50%'><p>A<br>B<br>C<br>D<br>E<br>F</p></div></div>", "A B C D E N a b c d e | F f g h i j | k l")]
    [InlineData("<div style='display: flex'><div><div style='display: grid'><div><div style='height: 20px'><p>LINES</p></div><p>N</p></div></div><p>M</p></div></div>", "M N a b c d e | f g h i j | k l")]
    [InlineData("<div style='display: grid'><div><div style='height: 20px'><p>LINES</p></div><p>N</p></div></div><p>M</p>", "M N a b c d e | f g h i j | k l")]
    [InlineData("<table style='border-spacing: 0'><td style='padding: 0'><div style='height: 20px'><p>LINES</p></div><p>N</p></table>", "N a b c d e | f g h i j | k l")]
    [InlineData("<div style='columns: 2'><div style='height: 20px'><p>LINES</p></div><p>N</p></div>", "N a b c d e f g h i j | k l")]
    [InlineData("<p>A<br>B</p><div style='display: flex'><div><div style='height: 10px'><p>a</p><p>b<br>c<br>d<br>e<br>f<br>g<br>h<br>i<br>j<br>k<br>l</p></div></div></div>", "A B a b c | d e f g h | i j k l")]
    [InlineData("<p>A<br>B<br>C<br>D</p><div style='display: flex'><div><div style='height: 10px'><p>a</p><p>b<br>c<br>d<br>e<br>f<br>g<br>h<br>i<br>j<br>k<br>l</p></div></div></div>", "A B C D a | b c d e f | g h i j k | l")]
    [InlineData("<p>A<br>B<br>C<br>D</p><div style='display: flex'><div style='height: 10px'><p>a</p><p>b<br>c<br>d<br>e<br>f<br>g<br>h<br>i<br>j<br>k<br>l</p></div></div>", "A B C D a | b c d e f | g h i j k | l")]
    [InlineData("<p>A<br>B<br>C<br>D</p><div style='display: grid'><div style='height: 10px'><p>a</p><p>b<br>c<br>d<br>e<br>f<br>g<br>h<br>i<br>j<br>k<br>l</p></div></div>", "A B C D a | b c d e f | g h i j k | l")]
    [InlineData("<p>A</p><div style='display: flex'><div><div style='height: 0'><p>LINES</p></div></div></div>", "A a b c d | e f g h i | j k l")]
    [InlineData("<p>A</p><div style='display: grid'><div style='height: 0'><p>LINES</p></div></div>", "A a b c d | e f g h i | j k l")]
    [InlineData("<div style='height: 10px'><p>X<br>Y<br>Z</p></div><div style='height: 10px'><p>a<br>b</p><div style='height: 20px'><p>c<br>d<br>e<br>f<br>g<br>h<br>i<br>j<br>k<br>l<br>m<br>n<br>o</p></div></div>", "X Y Z a b c d | e f g h i | j k l m n | o")]
    [InlineData("<p>A</p><div><div style='height: 0'><p>LINES<br>LINES</p></div><p>M<br>N</p></div><p>X<br>Y<br>Z</p>", "A M N X Y a b c d | Z e f g h i | a b j k l | c d e f g | h i j k l")]
    [InlineData("<div style='columns: 2'><div style='height: 20px'><p>LINES</p></div></div>", "a b c d e f g h i j | k l")]
    public void Pages_ContentThatOverflowsABoxAcrossABreakToAnotherInlineSizeIsPrintedOnce(string body, string expected, double width = 0)
    {
        // The box ends before the break, its content continues after it: the second page starts with that content, and the boxes after
        // the box, printed in the first page, are not printed again. When these boxes continue in the page too, or start in it, the
        // page has several contents side by side, which keep the layout of the first page (also when the content of the box before the
        // break is taller in the second page than the box: the box after it would be before the start of the page)
        body = body.Replace("LINES", "a<br>b<br>c<br>d<br>e<br>f<br>g<br>h<br>i<br>j<br>k<br>l", StringComparison.Ordinal);
        var document = Parse($$"""
            <style>
              @page { size: 400px 50px; margin: 0 } @page :first { size: 200px 50px }
              p { margin: 0; orphans: 1; widows: 1 }
            </style>
            {{body}}
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(expected, GetPageWords(pages));
        if (width != 0)
        {
            var rects = GetPageRects(pages, document.GetElementById("t")!);
            Assert.Equal([(0, 200d), (1, width), (2, width)], rects.Select(rect => (rect.Page, rect.Rect.Width)));
        }
    }

    [Theory]
    [InlineData("<div style='display: grid'><div style='height: 30px'>WORDS</div><div style='height: 20px'>N</div><div>LINES</div></div>")]
    [InlineData("<div style='display: flex; flex-direction: column'><div style='height: 30px; flex: none'>WORDS</div><div style='height: 20px; flex: none'>N</div><div>LINES</div></div>")]
    [InlineData("<table style='border-spacing: 0'><tr><td style='padding: 0'><div style='height: 30px'>WORDS</div><tr><td style='padding: 0'><div style='height: 20px'>N</div><tr><td style='padding: 0'>LINES</table>")]
    [InlineData("<div style='display: flex'><div style='width: 100%'><div style='height: 30px'>WORDS</div><div style='height: 20px'>N</div><p>LINES</p></div></div>")]
    public void Pages_ContentLongerInTheNextPagesThanItsBoxBeforeTheBreakIsNotPrintedAgain(string body)
    {
        // The words fill their box in the first page, and overflow it past the break in the width of the second page: the row is
        // printed in the first page
        body = body.Replace("LINES", "a<br>b<br>c<br>d<br>e<br>f<br>g", StringComparison.Ordinal)
            .Replace("WORDS", string.Join(' ', Enumerable.Repeat("mmmmmmmm", 12)), StringComparison.Ordinal);
        var document = Parse($$"""
            <style>
              @page { size: 100px 50px; margin: 0 } @page :first { size: 400px 50px }
              p { margin: 0; orphans: 1; widows: 1 }
            </style>
            {{body}}
            """);
        using var session = document.BeginPrint(Options);
        var pages = GetPageWords(session.GetPages()).Split(" | ");
        Assert.Contains("mmmmmmmm", pages[0], StringComparison.Ordinal);
        Assert.Equal(["a b c d e", "f g"], pages[1..]);
    }

    [Fact]
    public void Pages_ContentThatOverflowsABoxBeforeTheColumnsOfAPageOfAnotherInlineSizeIsNotPrintedAgain()
    {
        // The columns of the third page start after the end of the content that overflows the first box, printed in the previous pages
        var document = Parse($$"""
            <style>
              @page { size: 400px 50px; margin: 0 } @page :first { size: 200px 50px }
              p { margin: 0; orphans: 1; widows: 1 }
            </style>
            <p>{{Lines(0, 2)}}</p>
            <div style='columns: 2; column-gap: 0'>
              <div style='height: 10px'><p>{{Lines(2, 10)}}</p></div>
              <div style='height: 60px'><p>{{Lines(12, 9)}}</p><p>{{Lines(21, 31)}}</p></div>
            </div>
            """);
        using var session = document.BeginPrint(Options);
        var words = GetPageWords(session.GetPages()).Split([' ', '|'], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(Enumerable.Range(0, 52).Select(GetLine), words.Order(StringComparer.Ordinal));

        static string GetLine(int index) => string.Create(CultureInfo.InvariantCulture, $"L{index:00}");
        static string Lines(int start, int count) => string.Join("<br>", Enumerable.Range(start, count).Select(GetLine));
    }

    [Fact]
    public void Pages_FragmentedBoxAtItsStaticPositionFollowsTheBreaksOfTheContent()
    {
        // The absolutely positioned box overflows its page (its descendant is in the next one): it is fragmented apart, from its
        // static position after the forced break, which is not at its distance from the start of the first page
        var document = Parse("""
            <div style='height: 100px'></div>
            <div style='break-before: page; height: 20px'></div>
            <div id=box style='position: absolute; width: 10px; height: 10px'><div id=in style='position: absolute; top: 210px; width: 10px; height: 10px'></div></div>
            """);
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal((1, new PhysicalRect(0, 20, 10, 10)), GetPageRects(pages, document.GetElementById("box")!)[0]);
        Assert.Equal([(2, new PhysicalRect(0, 30, 10, 10))], GetPageRects(pages, document.GetElementById("in")!));
    }

    [Theory]
    [InlineData("columns: 2; column-fill: auto", "<div class=l>f0-11</div>t0-39", "f0-8@0:0,5 f9-11@0:150,0 t0-9@0:50,0 t10-12@0:200,0 t13-19@0:150,30 t20-29@1:0,0 t30-39@1:150,0")]
    [InlineData("columns: 2", "<div class=l>f0-11</div>t0-69", "f0-8@0:0,5 f9-11@0:150,0 t0-9@0:50,0 t10-12@0:200,0 t13-19@0:150,30 t20-29@1:0,0 t30-39@1:150,0 t40-49@2:0,0 t50-59@2:150,0 t60-64@3:0,0 t65-69@3:150,0")]
    [InlineData("columns: 2; column-fill: auto", "<div class=l>f0-11</div><div class=r>g0-24</div>t0-39", "f0-8@0:0,5 f9-11@0:150,0 g0-8@0:100,3 g9-18@0:250,0 g19-24@1:100,0 t0-9@0:50,0 t10-12@0:200,0 t13-19@0:150,30 t20-29@1:0,0 t30-39@1:150,0")]
    [InlineData("columns: 2; column-fill: auto", "<div style='padding-top: 2px'><div class=l>f0-29</div>t0-39</div>", "f0-8@0:0,7 f9-18@0:150,0 f19-28@1:0,0 f29-29@1:150,0 t0-8@0:50,2 t9-18@0:200,0 t19-28@1:50,0 t29-29@1:200,0 t30-38@1:150,10 t39-39@2:0,0")]
    [InlineData("columns: 2; column-fill: auto; height: 250px", "<div class=l>f0-29</div>t0-49", "f0-8@0:0,5 f9-18@0:150,0 f19-28@1:0,0 f29-29@1:150,0 t0-9@0:50,0 t10-19@0:200,0 t20-29@1:50,0 t30-30@1:200,0 t31-39@1:150,10 t40-44@2:0,0 t45-49@2:150,0")]
    [InlineData("", "<div class=l>f0-29</div>t0-44", "f0-8@0:0,5 f9-18@1:0,0 f19-28@2:0,0 f29-29@3:0,0 t0-9@0:50,0 t10-19@1:50,0 t20-29@2:50,0 t30-30@3:50,0 t31-39@3:0,10 t40-44@4:0,0")]
    public void Pages_LinesNotAlignedWithTheLinesOfAFloatArePrintedOnce(string style, string html, string expected)
    {
        // No position is between two lines of both the float and the text beside it: each of them breaks between its own lines (the
        // float is a parallel flow), as in Blink, instead of overflowing the column, whose overflow is not printed. Each range of
        // lines is at the page, the inline position and the block position of its first line
        var document = Parse($$"""
            <style>body { orphans: 1; widows: 1 } .l { float: left; width: 50px; padding-top: 5px } .r { float: right; width: 50px; padding-top: 3px }</style>
            <div style='column-gap: 0; {{style}}'>{{ExpandLineRanges(html)}}</div>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 300, PageHeight = 100, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.Equal(expected, GetLineRanges(session.GetPages()));
    }

    [Theory]
    [InlineData("<p style='margin: 4px 0'>t0-9</p><div class=l>f0-0</div><p style='margin: 3px 0'></p>", "f0-0@1:0,0 t0-4@0:0,44 t5-9@0:150,40")]
    [InlineData("<p style='margin: 4px 0'>t0-9</p><div class=l>f0-0</div>", "f0-0@1:0,0 t0-4@0:0,44 t5-9@0:150,40")]
    [InlineData("<p style='margin: 4px 0'>t0-9</p><div class=l>f0-0</div><div class=l>g0-0</div><p style='margin: 3px 0'>u0-3</p>", "f0-0@1:0,0 g0-0@1:50,0 t0-4@0:0,44 t5-9@0:150,40 u0-0@1:100,0 u1-3@1:0,10")]
    public void Pages_FloatThatDoesNotFitAtTheEndOfTheColumnsIsPushedToTheNextPage(string html, string expected)
    {
        // The columns start at 40px and the second one ends at 90px: the first line of the float does not fit in the 10px less its
        // margin that remain. It starts the next column, on the next page, instead of being cut by the end of the page
        var document = Parse($$"""
            <style>body { orphans: 1; widows: 1 } .l { float: left; width: 50px }</style>
            <div style='height: 40px'></div>
            <div style='columns: 2; column-gap: 0; column-fill: auto; height: 300px'>{{ExpandLineRanges(html)}}</div>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 300, PageHeight = 98, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.Equal(expected, GetLineRanges(session.GetPages()));
    }

    [Fact]
    public void Pages_FloatPushedToTheNextColumnDoesNotStartAboveTheEndOfTheColumns()
    {
        // The last float has no room beside the three other ones: it is below the third one, which continues in the second page. It is
        // not over the third one at the start of the second column, nor a few pixels above the end of the first one, where the end of
        // the page would cut its first line
        var document = Parse($$"""
            <style>body { orphans: 1; widows: 1 } .l { float: left; width: 60px; line-height: 13px }</style>
            <div style='height: 56px'></div>
            <div style='columns: 2; column-gap: 0'>
              <div style='padding-top: 3px'><div class=l style='padding-top: 5px'>{{ExpandLineRanges("f0-34")}}</div><div class=l style='padding-top: 13px'>{{ExpandLineRanges("g0-21")}}</div><div style='height: 40px; margin: 4px 0'></div></div>
              <div style='padding-top: 3px'><div class=l style='padding-top: 1px'>{{ExpandLineRanges("t0-19")}}</div><div style='float: right; width: 60px'>{{ExpandLineRanges("u0-20")}}</div><p style='margin: 2px 0'></p></div>
            </div>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 400, PageHeight = 195, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.EndsWith(" u0-7@1:140,52 u8-20@1:340,0", GetLineRanges(session.GetPages()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<div style='height: 20px'><div style='height: 40px'></div><div style='height: 10px'>t0-6</div></div><div style='height: 30px'></div><div class=l>f0-12</div>", "f0-4@1:0,0 f5-9@2:0,0 f10-12@3:0,0 t0-0@0:0,40 t1-5@1:0,0 t6-6@2:0,0")]
    [InlineData("<div style='height: 20px'><div style='height: 40px'></div><div style='height: 10px'>t0-6</div></div><div style='height: 30px'></div><div class=l>f0-12</div><p>u0-7</p>", "f0-4@1:0,0 f5-9@2:0,0 f10-12@3:0,0 t0-0@0:0,40 t1-5@1:0,0 t6-6@2:0,0 u0-4@1:50,0 u5-7@2:50,0")]
    [InlineData("<div style='height: 20px'><div style='height: 40px'></div><div style='height: 10px'>t0-6</div></div><div style='height: 30px'></div><div class=l>f0-0</div>", "f0-0@1:0,0 t0-0@0:0,40 t1-5@1:0,0 t6-6@2:0,0")]
    public void Pages_FloatAfterTheContentThatOverflowsTwoBoxesAcrossABreakToAnotherInlineSizeIsPrintedOnce(string html, string expected)
    {
        // The second page has the content that overflows the two boxes and the float: the float is at the start of the page, whether a
        // paragraph follows it or not, and it breaks between its lines at the end of the pages
        var document = Parse($$"""
            <style>
              @page { size: 400px 50px; margin: 0 } @page :first { size: 200px 50px }
              body { orphans: 1; widows: 1 } p { margin: 0 } .l { float: left; width: 50px }
            </style>
            {{ExpandLineRanges(html)}}
            """);
        using var session = document.BeginPrint(Options);
        Assert.Equal(expected, GetLineRanges(session.GetPages()));
    }

    [Theory]
    [InlineData("<div><div class=l>f0-7</div></div><div><div class=l>g0-7</div></div>", "f0-4@0:0,0 f5-7@1:0,0 g0-4@0:50,0 g5-7@1:50,0")]
    [InlineData("<div><div class=l>f0-7</div></div><div><div class=l>g0-7</div></div><section><div class=l>u0-12</div></section>", "f0-4@0:0,0 f5-7@1:0,0 g0-4@0:50,0 g5-7@1:50,0 u0-4@0:100,0 u5-9@1:100,0 u10-12@2:0,0")]
    [InlineData("<div><div class=l>f0-2</div></div><div><div class=l>g0-7</div></div>", "f0-2@0:0,0 g0-4@0:50,0 g5-7@1:0,0")]
    [InlineData("<div><div class=r>f0-7</div></div><div style='margin: 0 10px'><div class=r>g0-7</div></div>", "f0-4@0:350,0 f5-7@1:350,0 g0-4@0:300,0 g5-7@1:300,0")]
    [InlineData("<div><div class=l>f0-7</div></div><div style='margin-left: 10px'><div class=l>g0-7</div></div>", "f0-4@0:0,0 f5-7@1:0,0 g0-4@0:50,0 g5-7@1:50,0")]
    [InlineData("<div style='direction: rtl'><div><div class=l>f0-7</div></div><div style='margin: 0 10px'><div class=l>g0-7</div></div></div>", "f0-4@0:30,0 f5-7@1:30,0 g0-4@0:80,0 g5-7@1:80,0")]
    [InlineData("<div style='direction: rtl'><div><div class=r>f0-7</div></div><div style='margin: 0 10px; direction: ltr'><div class=r>g0-7</div></div></div>", "f0-4@0:380,0 f5-7@1:380,0 g0-4@0:300,0 g5-7@1:300,0")]
    [InlineData("<div><div class=l>f0-7</div></div><div style='overflow: hidden'><div class=l>g0-7</div><div><div class=l>u0-7</div></div></div>", "f0-4@0:0,0 f5-7@1:0,0 g0-4@0:50,0 g5-7@1:50,0 u0-4@0:100,0 u5-7@1:100,0")]
    [InlineData("<div style='columns: 2; column-gap: 0; column-fill: auto; height: 50px'><div class=l>f0-7</div><div><div class=l>g0-7</div></div></div>", "f0-4@0:0,0 f5-7@0:200,0 g0-4@0:50,0 g5-7@0:250,0")]
    [InlineData("<div style='columns: 2; column-gap: 0; column-fill: auto; height: 50px'><div class=l>f0-2</div><div class=l>g0-7</div></div>", "f0-2@0:0,0 g0-4@0:50,0 g5-7@0:200,0")]
    public void Pages_FloatContinuesBesideTheFloatsOfTheOtherBoxes(string html, string expected)
    {
        // The rest of a float in a page (or in a column) is beside the rest of the floats before it in the block formatting context, which may
        // be in another box, and takes the place of the ones that ended in the previous page
        var document = Parse($$"""
            <style>body { orphans: 1; widows: 1 } .l { float: left; width: 50px } .r { float: right; width: 50px }</style>
            {{ExpandLineRanges(html)}}
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 400, PageHeight = 50, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.Equal(expected, GetLineRanges(session.GetPages()));
    }

    [Theory]
    [InlineData("columns: 2", "<div><div class=l style='line-height: 11px'>f0-35</div></div><p>t0-13</p><div><div class=l>u0-2</div><div class=l>v0-2</div></div>", " u0-2@0:260,57 v0-2@0:320,57")]
    [InlineData("columns: 2", "<div><div class=r style='line-height: 11px'>f0-35</div></div><p>t0-13</p><div><div class=r>u0-2</div><div class=r>v0-2</div></div>", " u0-2@0:280,57 v0-2@0:220,57")]
    [InlineData("columns: 2; column-fill: auto", "<div><div class=l style='line-height: 13px'>f0-24</div><div class=l style='line-height: 13px'>g0-15</div>t0-1</div><div><div class=l style='line-height: 13px'>u0-19</div><div class=l>v0-11</div></div>", " v0-9@1:260,0 v10-11@2:0,0")]
    [InlineData("columns: 2; column-fill: auto", "<div><div class=l style='line-height: 13px'>f0-24</div><div class=l style='line-height: 13px'>g0-15</div>t0-1</div><div><div class=l style='line-height: 13px'>u0-19</div><div class=r>v0-11</div></div>", " v0-9@1:340,0 v10-11@2:140,0")]
    public void Pages_FloatThatStartsAfterTheTextOfTheColumnsIsNotOverTheOtherFloats(string style, string html, string expected)
    {
        // The floats continue in the next columns after the end of the text: the next float is beside them, or below the ones that end first
        // when it has no room
        var document = Parse($$"""
            <style>body { orphans: 1; widows: 1 } .l { float: left; width: 60px } .r { float: right; width: 60px } p { margin: 7px 0 }</style>
            <div style="column-gap: 0; {{style}}">{{ExpandLineRanges(html)}}</div>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 400, PageHeight = 100, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.EndsWith(expected, GetLineRanges(session.GetPages()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("t0-3", "t0-3@0:0,0")]
    [InlineData("<div><p>t0-3</p></div>", "t0-3@0:0,0")]
    [InlineData("<div class=r>f0-4</div><div class=r style='padding-top: 1px'>g0-7</div><p></p><div class=r>u0-4</div><div class=r>v0-0</div><p>t0-1</p>", "f0-4@0:140,0 g0-6@0:80,1 g7-7@0:340,0 t0-1@0:0,0 u0-4@0:20,0 v0-0@0:20,50")]
    public void Pages_ColumnsFilledSequentiallyThatEndInTheFirstPageAreAsTallAsThePage(string html, string expected)
    {
        // The columns are the ones of a container that continues in the next page, not balanced columns: no box is broken by the page,
        // but the fragments of the container and of the boxes around it are not the ones of the layout without pages
        var document = Parse($$"""
            <style>body { orphans: 1; widows: 1 } .r { float: right; width: 60px } p { margin: 0 }</style>
            <div><div style="columns: 2; column-gap: 0; column-fill: auto">{{ExpandLineRanges(html)}}</div></div>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 400, PageHeight = 80, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.Equal(expected, GetLineRanges(session.GetPages()));
    }

    [Fact]
    public void Pages_FloatIsNotOverTheLastLineOfTheFloatBrokenBeforeItInBalancedColumns()
    {
        // The only line of the third float does not fit in the first column, but the float would fit in a taller column: it is not pushed,
        // and its line is at the start of the second column. The next float is below this line
        var document = Parse($$""""
            <style>body { orphans: 1; widows: 1 } .l { float: left; width: 65px } .r { float: right; width: 60px }</style>
            <div style='height: 56px'></div>
            <div style='columns: 2; column-gap: 0'>{{ExpandLineRanges("""
            <div style='padding-top: 3px'><div class=l style='line-height: 13px'>f0-0</div><div class=l style='line-height: 11px; padding-top: 13px'>g0-9</div><p style='margin: 3px 0'>t0-8</p></div>
            <div class=r style='line-height: 12px; padding-top: 12px'>u0-0</div><div class=r style='line-height: 11px; padding-top: 1px'>v0-7</div><p style='margin: 5px 0'>t0-8</p>
            """)}}</div>
            """");
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 400, PageHeight = 195, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.Contains(" u0-0@0:340,57 v0-0@0:340,69 ", GetLineRanges(session.GetPages()), StringComparison.Ordinal);
    }

    [Fact]
    public void Pages_FloatsAfterTheEndOfABalancedColumnAreBothAtTheStartOfTheNextColumn()
    {
        // The two last floats are after the margin of the paragraph, which ends after the end of the first column of the last page: the break
        // truncates the margin, and both floats start the second column. The second one is not above the page
        var document = Parse($$"""
            <style>body { orphans: 1; widows: 1 } .l { float: left; width: 60px; line-height: 13px } .r { float: right; width: 60px } p { margin: 7px 0 }</style>
            <div style='height: 56px'></div>
            <div style='columns: 2; column-gap: 0'>{{ExpandLineRanges("<div class=l style='padding-top: 4px'>f0-5</div><p>t0-28</p><div class=l style='padding-top: 3px'>u0-0</div><div class=r>v0-0</div><p></p>")}}</div>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 400, PageHeight = 105, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.EndsWith(" t28-28@2:0,0 u0-0@2:200,4 v0-0@2:340,0", GetLineRanges(session.GetPages()), StringComparison.Ordinal);
    }

    [Fact]
    public void Pages_FloatNotAlignedWithTheTextIsNotRepeatedInAPageOfAnotherWidth()
    {
        // The float and the text beside it continue in the second page, which is narrower: the content of the page keeps the layout
        // of the first one, and the content after the float, in the third page, is laid out in its own width
        var document = Parse($$"""
            <style>@page { size: 300px 100px; margin: 0 } @page :left { size: 200px 100px } body { orphans: 1; widows: 1 }</style>
            <div style='float: left; width: 50px; padding-top: 5px'>{{Lines("f", 15)}}</div>{{Lines("t", 32)}}
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 300, PageHeight = 100, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.Equal("f0-8@0:0,5 f9-14@1:0,0 t0-9@0:50,0 t10-15@1:50,0 t16-19@1:0,60 t20-29@2:0,0 t30-31@3:0,0", GetLineRanges(session.GetPages()));

        static string Lines(string prefix, int count) => string.Join("<br>", Enumerable.Range(0, count).Select(i => prefix + i.ToString(CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void Pages_BottomAlignedCellsThatSpanTwoRowsAreInTheirPage()
    {
        // The first row of each pair has no block size, as its only cell spans the next row: it is at the position of the next row,
        // which must stay after it (more than 16 rows: a sort that is not stable moves them, and the rows after it are placed late)
        var rows = string.Concat(Enumerable.Range(0, 15).Select(row => string.Create(CultureInfo.InvariantCulture, $"<tr><td rowspan=2>t{row * 2}<br>t{(row * 2) + 1}</td></tr>")));
        var document = Parse($$"""
            <style>table { border-spacing: 0 } td { padding: 5px 0; vertical-align: bottom; width: 60px } thead td, tfoot td { padding: 0; height: 10px }</style>
            <table><thead><tr><td></td></tr></thead><tfoot><tr><td></td></tr></tfoot><tbody>{{rows}}<tr><td>u0</td></tr></tbody></table>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 300, PageHeight = 130, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.Equal("t0-1@0:0,15 t2-3@0:60,15 t4-5@0:0,45 t6-7@0:60,45 t8-9@0:0,75 t10-11@0:60,75 t12-12@0:0,105 t13-13@1:0,10 t14-14@0:60,105 t15-15@1:60,10 t16-17@1:0,30 t18-19@1:60,30 t20-21@1:0,60 t22-23@1:60,60 t24-25@1:0,90 t26-27@1:60,90 t28-29@2:0,15 u0-0@2:60,25", GetLineRanges(session.GetPages()));
    }

    [Theory]
    [InlineData(305)]
    [InlineData(365)]
    public void Pages_EmptyItemAfterARowThatGrowsIsPrinted(int firstWidth)
    {
        // The block size is ignored in the axis of the subgrid: the last item has none. The row before it grows in the pages where its
        // text continues, and the item is at the end of the page where the row ends, whatever the width of the first page
        var document = Parse($$"""
            <style>@page { size: 305px 25px; margin: 0 } @page :first { size: {{firstWidth}}px 25px } #grid > :nth-child(3n) { grid-row: span 2; display: grid; grid-template-rows: subgrid }</style>
            <div id=grid style='display: grid; grid-template-columns: 1fr 1fr; align-items: start'>
                <div style='break-inside: avoid'>XXXX</div><div style='height: 3px'></div><div>{{string.Concat(Enumerable.Repeat("XXXX ", 31))}}</div>
                <div></div><div style='height: 5px'></div><div id=item style='height: 2px'></div>
            </div>
            <div>XXXX</div>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 305, PageHeight = 25, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        var (_, rect) = Assert.Single(GetPageRects(session.GetPages(), document.GetElementById("item")!));
        Assert.Equal(0, rect.Height);
    }

    [Theory]
    [InlineData("<div class=l>f0-4</div><div class=r>g0-4</div><div style='height: 10px'><p>t0-0</p></div>", "f0-2@0:0,0 f3-4@0:100,0 g0-2@0:50,0 g3-4@0:150,0 t0-0@0:100,20")]
    [InlineData("<div class=l>f0-4</div><div class=r>g0-4</div><div style='height: 10px'><p>t0-2</p></div>", "f0-3@0:0,0 f4-4@0:100,0 g0-3@0:50,0 g4-4@0:150,0 t0-2@0:100,10")]
    [InlineData("<div class=l>f0-4</div><div class=r>g0-4</div><div style='height: 10px; padding-top: 5px'><div><p>t0-0</p></div></div>", "f0-2@0:0,0 f3-4@0:100,0 g0-2@0:50,0 g3-4@0:150,0 t0-0@0:100,20")]
    [InlineData("<div class=l>f0-14</div><div class=r>g0-14</div><div style='height: 10px'><p>t0-0</p></div><p>u0-0</p>", "f0-4@0:0,0 f5-9@0:100,0 f10-12@1:0,0 f13-14@1:100,0 g0-4@0:50,0 g5-9@0:150,0 g10-12@1:50,0 g13-14@1:150,0 t0-0@1:100,20 u0-0@1:100,20")]
    public void Pages_BoxAfterTwoFloatsInColumnsContinuesInTheNextColumn(string html, string expected)
    {
        // The floats fill the inline size of the column: the first line of the box is below them, after the end of the box. The gap
        // before the line is a possible break, the line does not have to be in the column of the box
        var document = Parse($$"""
            <style>body { orphans: 1; widows: 1 } p { margin: 0 } .l { float: left; width: 50px } .r { float: right; width: 50px }</style>
            <div style='columns: 2; column-gap: 0'>{{ExpandLineRanges(html)}}</div>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 200, PageHeight = 50, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.Equal(expected, GetLineRanges(session.GetPages()));
    }

    [Theory]
    [InlineData("<div><div class=h0>t0-7</div></div>", "f0-1@0:0,0 t0-2@0:0,20 t3-7@1:0,0", "f0-4@0:0,0 t0-4@1:0,0 t5-7@2:0,0")]
    [InlineData("<div style='display: flex'><div><div class=h0>t0-7</div></div></div>", "f0-1@0:0,0 t0-2@0:0,20 t3-7@1:0,0", "f0-4@0:0,0 t0-4@1:0,0 t5-7@2:0,0")]
    [InlineData("<div style='display: flex'><div><div class=h0><p>u0-0</p><p>t0-27</p></div></div></div>", "f0-1@0:0,0 t0-1@0:0,30 t2-6@1:0,0 t7-11@2:0,0 t12-16@3:0,0 t17-21@4:0,0 t22-26@5:0,0 t27-27@6:0,0 u0-0@0:0,20", "f0-4@0:0,0 t0-3@1:0,10 t4-8@2:0,0 t9-13@3:0,0 t14-18@4:0,0 t19-23@5:0,0 t24-27@6:0,0 u0-0@1:0,0")]
    [InlineData("<div style='display: flex'><div class=item>u0-0</div><div class=item><div class=h0>t0-7</div></div></div>", "f0-1@0:0,0 t0-2@0:50,20 t3-7@1:50,0 u0-0@0:0,20", "f0-4@0:0,0 t0-4@1:50,0 t5-7@2:50,0 u0-0@1:0,0")]
    [InlineData("<div style='display: flex'><div class=item></div><div class=item><div class=h0>t0-7</div></div></div>", "f0-1@0:0,0 t0-2@0:50,20 t3-7@1:50,0", "f0-4@0:0,0 t0-4@1:50,0 t5-7@2:50,0")]
    [InlineData("<div style='display: grid; grid-template-columns: 50px 50px'><div><div class=h0>u0-0</div></div><div><div class=h0>t0-7</div></div></div>", "f0-1@0:0,0 t0-2@0:50,20 t3-7@1:50,0 u0-0@0:0,20", "f0-4@0:0,0 t0-4@1:50,0 t5-7@2:50,0 u0-0@1:0,0")]
    [InlineData("<table><tr><td>u0-0</td><td><div class=h0>t0-7</div></td></tr></table>", "f0-1@0:0,0 t0-2@0:50,20 t3-7@1:50,0 u0-0@0:0,20", "f0-4@0:0,0 t0-4@1:50,0 t5-7@2:50,0 u0-0@1:0,0")]
    [InlineData("<table><tr><td></td><td><div class=h0>t0-7</div></td></tr></table>", "f0-1@0:0,0 t0-2@0:50,20 t3-7@1:50,0", "f0-4@0:0,0 t0-4@1:50,0 t5-7@2:50,0")]
    [InlineData("<table><tr><td></td><td><div class=h0><p>t0-7</p><p>u0-7</p></div></td></tr></table>", "f0-1@0:0,0 t0-2@0:50,20 t3-7@1:50,0 u0-4@2:50,0 u5-7@3:50,0", "f0-4@0:0,0 t0-4@1:50,0 t5-7@2:50,0 u0-1@2:50,30 u2-6@3:50,0 u7-7@4:50,0")]
    public void Pages_LinesThatOverflowABoxWithoutHeightArePrintedOnce(string html, string afterTwoLines, string afterFiveLines)
    {
        // The box, and its row, have no block size: the lines that overflow it start with it, and continue in the next pages, whatever
        // the width of the pages. After five lines, the box is at the end of the first page, which has no room for its lines
        foreach (var (lineCount, firstWidth) in new[] { (2, 200), (2, 300), (5, 200), (5, 300) })
        {
            var document = Parse($$"""
                <style>
                    @page { size: 200px 50px; margin: 0 } @page :first { size: {{firstWidth}}px 50px } body { orphans: 1; widows: 1 } p { margin: 0 }
                    .h0 { height: 0 } .item { width: 50px } table { border-spacing: 0 } td { padding: 0; width: 50px; vertical-align: top }
                </style>
                <p>{{ExpandLineRanges(string.Create(CultureInfo.InvariantCulture, $"f0-{lineCount - 1}"))}}</p>
                {{ExpandLineRanges(html)}}
                """);
            using var session = document.BeginPrint(new PrintOptions { PageWidth = 200, PageHeight = 50, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
            Assert.Equal(lineCount == 2 ? afterTwoLines : afterFiveLines, GetLineRanges(session.GetPages()));
        }
    }

    [Theory]
    [InlineData("<tr><td>f0-7</td><td>t0-1</td><td>u0-0</td></tr>", "f0-2@0:0,20 f3-7@1:0,0 t0-1@0:50,20 u0-0@0:100,20")]
    [InlineData("<tr class=b><td>f0-7</td><td>t0-1</td><td>u0-0</td></tr>", "f0-2@0:0,20 f3-7@1:0,0 t0-1@0:50,20 u0-0@0:100,20")]
    [InlineData("<tr><td>f0-7</td><td style='align-content: end'>t0-1</td><td style='align-content: center'>u0-0</td></tr>", "f0-2@0:0,20 f3-7@1:0,0 t0-1@0:50,20 u0-0@0:100,20")]
    [InlineData("<tr class=l><td><div style='padding-top: 10px'>f0-5</div></td><td>t0-1</td></tr>", "f0-1@0:0,30 f2-5@1:0,0 t0-1@0:50,20")]
    [InlineData("<tr class=b><td>f0-2</td><td rowspan=2>t0-1</td></tr><tr><td>u0-1</td></tr>", "f0-2@0:0,20 t0-1@0:50,20 u0-1@1:0,0")]
    [InlineData("<tr><td rowspan=3></td><td>u0-0</td><td rowspan=2></td></tr><tr><td rowspan=2>t0-0</td></tr><tr style='break-inside: avoid'><td>f0-3</td></tr>", "f0-3@1:100,0 t0-0@0:50,30 u0-0@0:50,20")]
    [InlineData("<tr><td><div style='height: 5px'></div></td></tr></table><table style='border-spacing: 0 4px'><tr><td rowspan=2>t0-1</td><td><div style='height: 19px'></div></td></tr><tr></tr>", "t0-1@0:0,29")]
    [InlineData("<tr class=b><td>f0-2</td><td>t0-0</td></tr>", "f0-2@0:0,20 t0-0@0:50,40")]
    [InlineData("<tr class=b><td><div style='height: 40px'></div></td><td>t0-0</td></tr>", "t0-0@0:50,20")]
    public void Pages_BrokenCellsAreNotAligned(string rows, string expected)
    {
        // The table starts at 20px in a page of 50px: the contents of the cells that the end of the page breaks fill their first
        // fragment, as in Chromium, whatever their alignment (middle by default). The cells that fit in the page are aligned
        var document = Parse($$"""
            <style>body { orphans: 1; widows: 1 } table { border-spacing: 0 } td { padding: 0; width: 50px } .b { vertical-align: bottom } .l { vertical-align: baseline }</style>
            <div style='height: 20px'></div><table>{{ExpandLineRanges(rows)}}</table>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 200, PageHeight = 50, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.Equal(expected, GetLineRanges(session.GetPages()));
    }

    [Theory]
    [InlineData("<div style='columns: 2; column-gap: 0'>f0-5</div>", "f0-2@0:0,10 f3-5@0:50,10")]
    [InlineData("<div style='columns: 2; column-gap: 0; height: 30px'>f0-2</div>", "f0-1@0:0,10 f2-2@0:50,10")]
    [InlineData("<div style='contain: size; height: 30px'>f0-0</div>", "f0-0@0:0,10")]
    [InlineData("<div style='line-height: 30px'>f0-0</div>", "f0-0@0:0,20")]
    public void Pages_RepeatedFooterFollowsARowWhoseEndEdgesDoNotFit(string content, string expected)
    {
        // The content of the cell (30px) fits between the header and the footer, not its block-end padding: the row is broken before the
        // padding, and is not covered by the footer. The next page has the rest of the row between the header and the footer
        var document = Parse($$"""
            <style>body { orphans: 1; widows: 1 } table { border-spacing: 0 } td { padding: 0 0 20px; width: 100px } thead td, tfoot td { padding: 0; height: 10px }</style>
            <table><thead><tr><td></td></tr></thead><tfoot><tr><td></td></tr></tfoot><tbody><tr id=row><td>{{ExpandLineRanges(content)}}</td></tr></tbody></table>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 200, PageHeight = 60, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        var pages = session.GetPages();
        Assert.Equal(expected, GetLineRanges(pages));
        var rows = GetPageRects(pages, document.GetElementById("row")!);
        var headers = GetPageRects(pages, document.QuerySelector("thead")!);
        var footers = GetPageRects(pages, document.QuerySelector("tfoot")!);
        Assert.Equal([0, 1], rows.Select(row => row.Page));
        Assert.Equal([(0, 0d, 10d), (1, 0d, 10d)], headers.Select(header => (header.Page, header.Rect.Top, header.Rect.Height)));
        Assert.Equal((10d, 50d), (rows[0].Rect.Top, rows[0].Rect.Bottom));
        Assert.Equal(10d, rows[1].Rect.Top);
        Assert.True(rows[1].Rect.Height >= 20);
        Assert.Equal(rows.Select(row => (row.Page, row.Rect.Bottom, 10d)), footers.Select(footer => (footer.Page, footer.Rect.Top, footer.Rect.Height)));
    }

    [Theory]
    [InlineData("<table><tr><td rowspan=3>f0-7</td><td rowspan=2></td></tr><tr class=a></tr><tr class=a><td>t0-0</td></tr></table>", "f0-2@0:0,20 f3-7@1:0,0 t0-0@1:50,0")]
    [InlineData("<table><tbody><tr><td rowspan=3>f0-7</td><td rowspan=3>u0-1</td></tr><tr class=a></tr><tr class=a><td>t0-3</td></tr></tbody></table>", "f0-2@0:0,20 f3-7@1:0,0 t0-3@1:100,0 u0-1@0:50,20")]
    [InlineData("<div><div><table><tr><td rowspan=2>f0-7</td></tr><tr class=a><td>t0-0</td></tr></table></div></div>", "f0-2@0:0,20 f3-7@1:0,0 t0-0@1:50,0")]
    [InlineData("<table><tr><td rowspan=2>f0-2</td></tr><tr style='break-before: page'><td>t0-0</td></tr></table>", "f0-2@0:0,20 t0-0@1:50,0")]
    [InlineData("<table style='border-spacing: 0 4px'><tr><td><div style='height: 22px'></div></td></tr><tr><td rowspan=2>f0-1</td></tr><tr><td>t0-0</td></tr></table>", "f0-1@1:0,0 t0-0@1:50,0")]
    public void Pages_CellsOfAnEmptyRowAreInsideThePages(string html, string expected)
    {
        // The table starts at 20px in a page of 50px. A row whose cells all span the next rows has no height: the page breaks after it, and
        // its cells, which start in the page when there is room for them, start at the same position in the page as the row and the row group
        var document = Parse($$"""
            <style>body { orphans: 1; widows: 1 } table { border-spacing: 0 } td { padding: 0; width: 50px; vertical-align: top } .a { break-inside: avoid }</style>
            <div style='height: 20px'></div>{{ExpandLineRanges(html)}}
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 200, PageHeight = 50, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.Equal(expected, GetLineRanges(session.GetPages()));
    }

    [Theory]
    [InlineData(20, "f0-0@0:50,10 t0-0@1:0,30 u0-1@0:0,10")]
    [InlineData(25, "f0-0@0:50,10 t0-0@1:0,35 u0-1@0:0,10")]
    [InlineData(30, "f0-0@0:50,10 t0-0@1:0,40 u0-1@0:0,10")]
    public void Pages_RowThatDoesNotFitBesideASpanningCellFollowsTheRepeatedHeader(int padding, string expected)
    {
        // The second row starts in the first page (60px), and its line after its padding, across the end of the page or after it. The cell beside it
        // has no better break than before its padding: the page breaks before the row, instead of slicing its line under the repeated header
        var document = Parse($$"""
            <style>body { orphans: 1; widows: 1 } table { border-spacing: 0 } td { padding: 0; width: 50px; vertical-align: top } thead td { height: 10px }</style>
            <table><thead><tr><td></td></tr></thead><tbody>
            <tr><td>{{ExpandLineRanges("u0-1")}}</td><td rowspan=2 style='padding-bottom: 40px'><div style='contain: size; height: 30px'>f0</div></td></tr>
            <tr><td style='padding-top: {{padding.ToString(CultureInfo.InvariantCulture)}}px'>t0</td></tr>
            </tbody></table>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 200, PageHeight = 60, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.Equal(expected, GetLineRanges(session.GetPages()));
    }

    [Theory]
    [InlineData(2, "<tr><td>u0-2</td></tr><tr><td rowspan=2>t0-1</td></tr><tr></tr>", "t0-1@1:2,12 u0-2@0:2,14")]
    [InlineData(2, "<tr><td>u0-2</td></tr><tr><td rowspan=2>t0-5</td></tr><tr></tr>", "t0-2@1:2,12 t3-5@2:2,12 u0-2@0:2,14")]
    [InlineData(0, "<tr><td><div class=i><div>u0-5</div><div class=a>t0-2</div></div></td></tr>", "t0-2@1:50,10 u0-2@0:0,10 u3-5@1:0,10")]
    [InlineData(0, "<tr><td><div class=i><div>u0-2</div><div class=a>t0-1</div></div></td></tr><tfoot><tr><td></td></tr></tfoot>", "t0-1@1:50,10 u0-1@0:0,10 u2-2@1:0,10")]
    [InlineData(0, "<tr><td><div class=i><div>u0-4</div><div style='line-height: 20px'>t0</div></div></td></tr>", "t0-0@1:50,15 u0-2@0:0,10 u3-4@1:0,10")]
    [InlineData(0, "<tr><td><div class=i><div>u0-4</div><div class=a>t0-3</div></div></td></tr><tfoot><tr><td></td></tr></tfoot>", "t0-1@1:50,10 t2-3@2:50,10 u0-1@0:0,10 u2-3@1:0,10 u4-4@2:0,10")]
    public void Pages_CellsAndItemsPushedToAPageFollowTheRepeatedHeader(int spacing, string rows, string expected)
    {
        // The cell of a row without height at the end of the page, and the item of a flex container that does not fit at the end of the page
        // (nor before the repeated footer), or whose first line does not fit: they start in the second page, below the repeated header.
        // An item taller than the space between the header and the footer is broken there, instead of being pushed again
        var document = Parse($$"""
            <style>
              body { orphans: 1; widows: 1 } td { padding: 0; width: 100px; vertical-align: top } thead td, tfoot td { height: 10px }
              .i { display: flex; align-items: flex-end } .i div { width: 50px } .a { break-inside: avoid }
            </style>
            <table style='border-spacing: {{spacing.ToString(CultureInfo.InvariantCulture)}}px'><thead><tr><td></td></tr></thead>{{ExpandLineRanges(rows)}}</table>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 200, PageHeight = 46, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.Equal(expected, GetLineRanges(session.GetPages()));
    }

    [Theory]
    [InlineData("<div>t0</div>")]
    [InlineData("<div class=i><div>t0</div></div>")]
    [InlineData("<div class=i><div class=i><div>t0</div></div></div>")]
    public void Pages_LineOfAnItemBesideASpanningCellIsNotSliced(string content)
    {
        // The end of the first page is in the line of the second row. The cell that spans the rows has no better break than before its padding:
        // the page breaks before the second row, also when the line is in nested flex items
        var document = Parse($$"""
            <style>body { orphans: 1; widows: 1 } table { border-spacing: 0 } td { padding: 0; width: 50px; vertical-align: top } .i { display: flex }</style>
            <table>
            <tr><td rowspan=2 style='padding-bottom: 20px'><div class=i><div>{{ExpandLineRanges("f0-3")}}</div></div></td><td style='height: 20px'>u0</td></tr>
            <tr><td style='padding-top: 25px'>{{content}}</td></tr>
            </table>
            """);
        using var session = document.BeginPrint(new PrintOptions { PageWidth = 200, PageHeight = 50, MarginTop = 0, MarginRight = 0, MarginBottom = 0, MarginLeft = 0 });
        Assert.Equal("f0-3@0:0,0 t0-0@1:50,25 u0-0@0:50,0", GetLineRanges(session.GetPages()));
    }

    /// <summary>Replaces the ranges of lines of an HTML fragment with the lines: <c>f0-2</c> with the lines <c>f0</c>, <c>f1</c> and <c>f2</c> (see <see cref="GetLineRanges"/>).</summary>
    private static string ExpandLineRanges(string html)
        => Regex.Replace(html, "(?<prefix>[fgtuv])[0-9]+-(?<last>[0-9]+)", match => string.Join("<br>", Enumerable.Range(0, int.Parse(match.Groups["last"].Value, CultureInfo.InvariantCulture) + 1).Select(i => match.Groups["prefix"].Value + i.ToString(CultureInfo.InvariantCulture))), RegexOptions.CultureInvariant, TimeSpan.FromSeconds(10));

    /// <summary>
    /// Returns the ranges of consecutive 10px lines of the pages, whose text is a letter and a number: <c>f0-8@1:50,5</c> is
    /// for the lines <c>f0</c> to <c>f8</c> in the second page, the first one at 50px,5px.
    /// </summary>
    private static string GetLineRanges(IReadOnlyList<LayoutPage> pages)
    {
        var lines = new List<(char Prefix, int Number, int Page, PhysicalOffset Offset)>();
        foreach (var page in pages)
        {
            Collect(page.Content, PhysicalOffset.Zero, page.Index);
        }

        var ranges = new List<(char Prefix, int First, int Last, int Page, PhysicalOffset Offset)>();
        foreach (var (prefix, number, page, offset) in lines.OrderBy(line => line.Prefix).ThenBy(line => line.Number).ThenBy(line => line.Page))
        {
            if (ranges is [.., var last] && last.Prefix == prefix && last.Last == number - 1 && last.Page == page && last.Offset.X == offset.X && Math.Abs(last.Offset.Y + ((number - last.First) * 10) - offset.Y) < 0.01)
            {
                ranges[^1] = last with { Last = number };
            }
            else
            {
                ranges.Add((prefix, number, number, page, offset));
            }
        }

        return string.Join(' ', ranges.Select(range => string.Create(CultureInfo.InvariantCulture, $"{range.Prefix}{range.First}-{range.Last}@{range.Page}:{range.Offset.X},{range.Offset.Y}")));

        void Collect(Fragment fragment, PhysicalOffset origin, int index)
        {
            var offset = origin + fragment.Offset;
            if (fragment is TextFragment text && text.Run.Data[text.Start..text.End].Trim() is [var prefix, .. var number])
            {
                lines.Add((prefix, int.Parse(number, CultureInfo.InvariantCulture), index, offset));
            }

            foreach (var child in fragment.ChildrenSpan)
            {
                Collect(child, offset, index);
            }
        }
    }

    [Fact]
    public void PageStarts_ReadEachBoxOnce()
    {
        const int Count = 300;
        var document = Parse("<style>h1, section { break-before: page } section { page: s } p { margin: 0 }</style>" + string.Concat(Enumerable.Repeat("<h1>a</h1><p>b</p><section><div><p>c</p><p>d</p></div></section>", Count)));
        using var session = document.BeginPrint(Options);
        var pages = session.GetPages();
        Assert.Equal(2 * Count, pages.Count);
        Assert.InRange(document.GetLayoutEngine().PageStartReadCount, Count, 50 * Count);
        Assert.Equal(["", "s", "", "s"], pages.Take(4).Select(static page => page.Name));
    }
}
