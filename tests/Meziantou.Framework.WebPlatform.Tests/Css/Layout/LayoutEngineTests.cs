using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Scripting;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Layout;

// The garbage collector stops all the threads while it walks the stacks of these tests, which have thousands of frames: in parallel, they
// slow each other and the other tests down, until the ones that wait for another thread (e.g. a service worker) reach their time limit
[TestClass(DisableParallelization = true)]
public sealed class LayoutEngineTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose() => _contexts.Dispose();

    private Document Parse(string html)
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, Viewport = new ViewportOptions { Width = 800, Height = 600 } });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>body { margin: 0 }</style>" + html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    /// <summary>Runs the rendering opportunities of the next 100 ms.</summary>
    private void RunFrames()
    {
        for (var i = 0; i < 6; i++)
        {
            _clock.Advance(TimeSpan.FromMilliseconds(1000d / 60));
            _contexts.EventLoop.RunUntilIdle();
        }
    }

    private static PhysicalRect GetRect(Document document, string id) => document.GetLayoutEngine().GetBorderBoxRect(document.GetElementById(id)!) ?? throw new InvalidOperationException("No box");

    [Fact]
    public void NoGeometryRead_NoLayout()
    {
        // The rendering steps run (an animation requests frames) and the styles are read, but nothing reads the geometry
        var document = Parse("<style>@keyframes fade { to { opacity: 0 } } #target { animation: fade 1s }</style><div id=target>text</div>");
        var target = document.GetElementById("target")!;
        Assert.Equal("block", document.DefaultView!.GetComputedStyle(target).Display);
        RunFrames();
        target.AppendChild(document.CreateElement("div"));
        RunFrames();
        Assert.Null(document.LayoutEngineOrNull);
    }

    [Fact]
    public void DeeplyNestedBoxes_DoNotOverflowTheStack()
    {
        // Each level of the layout recursion uses ~20 KB of stack: the layout of the deep boxes and the computation of their
        // overflow continue on a new stack instead of overflowing the 1 MB stack of the thread (the default stack on Windows)
        const int Depth = 300;
        double? leafWidth = null;
        var thread = new Thread(() =>
        {
            using var contexts = new BrowsingContextScope();
            var context = contexts.Create(new BrowsingContextOptions { Viewport = new ViewportOptions { Width = 800, Height = 600 } });
            var html = "<!DOCTYPE html><style>body { margin: 0 } div { container-type: inline-size; padding-left: 1px }</style><div style='width: 400px'>"
                + string.Concat(Enumerable.Repeat("<div>", Depth)) + "<span id=leaf>x</span>";
            var document = context.Navigate("https://example.com/", _ => html);
            contexts.EventLoop.RunUntilIdle();
            leafWidth = document.GetLayoutEngine().GetBorderBoxRect(document.GetElementById("leaf")!.ParentElement!)?.Width;
            Assert.True(document.DocumentElement!.ScrollWidth > 0);
        }, 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Equal(400 - Depth + 1, leafWidth);
    }

    /// <summary>
    /// Loads a document whose body contains <paramref name="depth"/> nested elements around a leaf (<c>id=leaf</c>), and runs an
    /// action on it, on a thread whose stack is 1 MB (the default stack on Windows): a recursion over the tree that does not
    /// continue on a new stack overflows the stack and kills the process.
    /// </summary>
    private static void RunOnDeepTree(int depth, string style, string element, string leaf, Action<Document, BrowsingContextScope> action, string root = "")
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var contexts = new BrowsingContextScope();
                var context = contexts.Create(new BrowsingContextOptions { Viewport = new ViewportOptions { Width = 800, Height = 600 } });
                var html = "<!DOCTYPE html><style>body { margin: 0 }" + style + "</style>" + root
                    + string.Concat(Enumerable.Repeat("<" + element + ">", depth)) + leaf;
                var document = context.Navigate("https://example.com/", _ => html);
                contexts.EventLoop.RunUntilIdle();
                action(document, contexts);
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        }, 1024 * 1024);
        thread.Start();
        thread.Join();
        if (exception is not null)
            throw new InvalidOperationException("The action failed", exception);
    }

    [Theory]
    [InlineData("div { padding-left: var(--p) }", 256)]
    [InlineData("div { padding-left: env(none, calc(var(--p) + 0px)) }", 256)]
    [InlineData("div { padding: 0 0 0 var(--p) }", 1024)]
    [InlineData("div { padding-left: var(--q); --q: var(--p) }", 1024)]
    public void DeeplyNestedBoxes_SubstitutionsNearTheEndOfTheStack_AreComputed(string style, int step)
    {
        // The layout computes the values of a box at any depth of the stack, also just before the depth at which it continues
        // on a new stack: the offsets move the depth of the computations, whatever the size of the frames
        for (var offset = 0; offset < step * 16; offset += step)
        {
            Exception? exception = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var html = "<!DOCTYPE html><style>:root { --p: 4px } " + style + "</style>" + string.Concat(Enumerable.Repeat("<div>", 600));
                    using var contexts = new BrowsingContextScope();
                    var document = contexts.Create(new BrowsingContextOptions { Viewport = new ViewportOptions { Width = 8000, Height = 600 } }).Navigate("https://example.com/", _ => html);
                    UseStack(offset, () => document.GetLayoutEngine().EnsureLayout());
                    var engine = document.GetStyleEngine();
                    var paddings = document.QuerySelectorAll("div").Select(node => engine.GetStyle((Element)node).GetComputedValue("padding-left"));
                    Assert.Equal(["4px"], paddings.Distinct(StringComparer.Ordinal));
                }
                catch (Exception ex)
                {
                    exception = ex;
                }
            }, 256 * 1024);
            thread.Start();
            thread.Join();
            if (exception is not null)
                throw new InvalidOperationException("Wrong values with an offset of " + offset.ToString(System.Globalization.CultureInfo.InvariantCulture), exception);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void UseStack(int size, Action action)
        {
            Span<byte> buffer = stackalloc byte[256];
            buffer.Fill((byte)size);
            if (size > 0)
            {
                UseStack(size - buffer.Length, action);
            }
            else
            {
                action();
            }

            GC.KeepAlive(buffer[^1]);
        }
    }

    [Fact]
    public void DeeplyNestedBoxes_TooManyChainedThreads_ThrowInsufficientExecutionStackException()
    {
        // The layout of a deep tree continues on new threads, which all wait with a full stack until it completes: a tree
        // that needs more threads than the limit is not laid out (the test starts at the limit, so the first new thread is
        // one too many)
        RunOnDeepTree(1_000, "", "div", "<div id=leaf>x</div>", (document, _) =>
        {
            StackGuard.ChainedThreads = StackGuard.MaxChainedThreads;
            Assert.Throws<InsufficientExecutionStackException>(() => document.GetLayoutEngine().EnsureLayout());
        });
    }

    [Theory]
    [InlineData("div { float: left }", "div", "")]
    [InlineData("div { width: max-content }", "div", "")]
    [InlineData("div { display: flex }", "div", "")]
    [InlineData("div { display: grid }", "div", "")]
    [InlineData("div { display: table-cell }", "div", "")]
    [InlineData("table { border-spacing: 0 } td { padding: 0 }", "table><tr><td", "")]
    [InlineData("table { border-spacing: 0 }", "table><caption", "")]
    [InlineData("fieldset, legend { margin: 0; padding: 0; border: 0; min-width: 0 }", "fieldset><legend", "")]
    [InlineData("", "mtable><mtr><mtd", "<math>")]
    public void DeeplyNestedFormattingContexts_5000Levels_DoNotOverflowTheStack(string style, string element, string root)
    {
        // (the intrinsic sizes of the whole tree are computed by the layout of the first box)
        RunOnDeepTree(5_000, style, element, root.Length > 0 ? "<mtext id=leaf>x</mtext>" : "<span id=leaf>x</span>", (document, _) => Assert.True(document.GetLayoutEngine().GetBorderBoxRect(document.GetElementById("leaf")!)!.Value.Width > 0), root);
    }

    [Fact]
    public void DeeplyNestedBoxes_IncrementalPatchWithContentVisibility_DoesNotOverflowTheStack()
    {
        // After a change of the DOM, the patched box tree collects its content-visibility: auto boxes again
        RunOnDeepTree(10_000, "#leaf { content-visibility: auto }", "div", "<div id=leaf>x</div>", (document, _) =>
        {
            var engine = document.GetLayoutEngine();
            Assert.NotNull(engine.EnsureLayout());
            document.GetElementById("leaf")!.AppendChild(document.CreateTextNode("y"));
            Assert.NotNull(engine.EnsureLayout());
            Assert.Equal(1, engine.BoxTreePatchCount);
            Assert.Single(engine.GetFragments(document.GetElementById("leaf")!));
        });
    }

    [Fact]
    public void DeeplyNestedBoxes_MovedWithoutBeingLaidOutAgain_DoNotOverflowTheStack()
    {
        // The changes that the layout of the boxes made to the block formatting context are made again at their new position: they are
        // nested as the boxes
        RunOnDeepTree(12_000, "", "div", "<div id=leaf>x</div>", (document, _) =>
        {
            var engine = document.GetLayoutEngine();
            var leaf = document.GetElementById("leaf")!;
            var height = engine.GetBorderBoxRect(leaf)!.Value.Height;
            var count = engine.BoxLayoutCount;
            document.GetElementById("before")!.SetAttribute("style", "height: 20px");
            Assert.Equal(new PhysicalRect(0, 20, 800, height), engine.GetBorderBoxRect(leaf));
            Assert.InRange(engine.BoxLayoutCount - count, 1, 10);
            Assert.Equal(20 + height, document.DocumentElement!.GetBoundingClientRect().Height);
        }, "<div id=before style='height: 10px'></div>");
    }

    [Fact]
    public void DeeplyNestedBoxes_InheritTheSizeOfAnAnchorPositionedBox_DoNotOverflowTheStack()
    {
        // The boxes inherit the length of the anchor function, one from the other
        RunOnDeepTree(10_000, "#a { anchor-name: --a; height: 30px } div { height: inherit } body > div:not(#a) { position: absolute; height: anchor-size(--a height) }", "div", "<div id=leaf>x</div>", (document, _) =>
            Assert.Equal(30, document.GetLayoutEngine().GetBorderBoxRect(document.GetElementById("leaf")!)?.Height), "<div id=a></div>");
    }

    [Fact]
    public void DeeplyNestedBoxes_LayoutThatThrows_DoesNotChangeTheNextLayouts()
    {
        // The records that the interrupted layout kept with the boxes (the measures, the fragments and their users) are not the ones of
        // the next layout, which lays out the document again although nothing changed since then
        RunOnDeepTree(1_000, "", "div", "<div id=leaf>x</div>", (document, _) =>
        {
            var engine = document.GetLayoutEngine();
            StackGuard.ChainedThreads = StackGuard.MaxChainedThreads;
            Assert.Throws<InsufficientExecutionStackException>(() => engine.EnsureLayout());
            StackGuard.ChainedThreads = 0;
            Assert.Equal(800, engine.GetBorderBoxRect(document.GetElementById("leaf")!)?.Width);

            // (a change of another element: the boxes of the grid are the ones of the interrupted layout)
            document.GetElementById("a")!.SetAttribute("style", "height: 30px");
            StackGuard.ChainedThreads = StackGuard.MaxChainedThreads;
            document.GetElementById("leaf")!.ParentElement!.SetAttribute("style", "color: red");
            Assert.Throws<InsufficientExecutionStackException>(() => engine.EnsureLayout());
            StackGuard.ChainedThreads = 0;
            document.GetElementById("grid")!.NextElementSibling!.Remove();
            Assert.Equal(new PhysicalRect(0, 0, 400, 50), engine.GetBorderBoxRect(document.GetElementById("a")!.ParentElement!));
        }, "<div id=grid style='display: grid; grid-template-columns: 1fr 1fr'><div><div id=a style='height: 20px'></div><div style='height: 20px'></div></div><div><div style='height: 10px'></div></div></div>");
    }

    [Fact]
    public void DeeplyNestedBoxes_LayoutThatThrows_IsNotReportedAgainByTheRenderingUpdates()
    {
        // The exception is thrown to the script that reads the geometry, which can catch it: the event loop does not throw it later
        RunOnDeepTree(1_000, "", "div", "<div id=leaf>x</div>", (document, contexts) =>
        {
            var engine = document.GetLayoutEngine();
            var leaf = document.GetElementById("leaf")!;
            var observer = new IntersectionObserver((_, _) => { });
            observer.Observe(document.Body!);
            contexts.EventLoop.RunUntilIdle();
            StackGuard.ChainedThreads = StackGuard.MaxChainedThreads;
            leaf.TextContent = "y";
            Assert.Throws<InsufficientExecutionStackException>(() => engine.EnsureLayout());
            Assert.True(engine.IsTooDeep);
            document.DefaultView!.RequestAnimationFrame(_ => { });
            contexts.EventLoop.RunUntilIdle();
            Assert.Throws<InsufficientExecutionStackException>(() => engine.EnsureLayout());

            // The document is laid out again after a change
            StackGuard.ChainedThreads = 0;
            leaf.TextContent = "z";
            Assert.False(engine.IsTooDeep);
            document.DefaultView!.RequestAnimationFrame(_ => { });
            contexts.EventLoop.RunUntilIdle();
            Assert.Equal(800, engine.GetBorderBoxRect(leaf)?.Width);
            Assert.False(engine.IsTooDeep);
        });
    }

    [Fact]
    public void DeeplyNestedElements_InnerTextAndSelectedText_DoNotOverflowTheStack()
    {
        RunOnDeepTree(10_000, "", "div", "<div id=leaf>x</div>", (document, _) =>
        {
            Assert.Equal("x", document.Body!.InnerText);
            var range = document.CreateRange();
            range.SelectNodeContents(document.Body);
            var selection = document.GetSelection()!;
            selection.AddRange(range);
            Assert.Equal("x", selection.ToString());
        });
    }

    [Fact]
    public void DeeplyNestedBoxes_IncrementalPatchOfDeepSubtree_DoesNotOverflowTheStack()
    {
        // The patch builds the boxes of the outermost element again, with all its descendants (the ancestors of the changed
        // leaf), and compares the counter operations of the previous and new boxes of the subtree
        RunOnDeepTree(10_000, "", "div", "<div id=leaf>x</div>", (document, _) =>
        {
            var engine = document.GetLayoutEngine();
            Assert.NotNull(engine.EnsureLayout());
            document.Body!.FirstElementChild!.SetAttribute("style", "color: red");
            document.GetElementById("leaf")!.AppendChild(document.CreateTextNode("y"));
            Assert.NotNull(engine.EnsureLayout());
            Assert.Equal(1, engine.BoxTreePatchCount);
            Assert.Single(engine.GetFragments(document.GetElementById("leaf")!));
        });
    }

    [Fact]
    public void DeeplyNestedText_DoesNotOverflowTheStack()
    {
        // The estimate of the size of the text, before the first layout, reads the font size of the deep text first: the
        // inherited font sizes of its ancestors are not known yet
        RunOnDeepTree(10_000, "", "div", "<span id=leaf>x</span>", (document, _) =>
        {
            var engine = document.GetLayoutEngine();
            Assert.NotNull(engine.EnsureLayout());
            Assert.Single(engine.GetFragments(document.GetElementById("leaf")!));
        });
    }

    [Fact]
    public void DeeplyNestedBoxes_ScrollMarkerGroup_DoesNotOverflowTheStack()
    {
        // The scroll markers are collected in the tree order of their element, from the viewport
        RunOnDeepTree(10_000, "body > div { width: 200px; height: 100px; overflow: hidden; scroll-marker-group: after } body > div::scroll-marker-group { display: flex; height: 20px } #leaf::scroll-marker { content: ''; width: 20px; height: 20px }", "div", "<div id=leaf>x</div>", (document, _) =>
        {
            var engine = document.GetLayoutEngine();
            Assert.NotNull(engine.EnsureLayout());
            Assert.Single(engine.GetFragments(document.GetElementById("leaf")!));
            Assert.NotEmpty(engine.GetFragments(document.Body!.FirstElementChild!, "scroll-marker-group"));
            Assert.NotEmpty(engine.GetFragments(document.GetElementById("leaf")!, "scroll-marker"));
        });
    }

    [Fact]
    public void DeeplyNestedBoxes_LayoutShiftTracking_DoesNotOverflowTheStack()
    {
        // The tracking of the layout shifts starts with the visual overflow of the outermost box that paints something, which
        // contains the visual overflow of its descendants
        RunOnDeepTree(10_000, "body > div { background: blue }", "div", "<div id=leaf>x</div>", (document, _) =>
        {
            var entries = new List<PerformanceEntry>();
            var observer = new PerformanceObserver(document.DefaultView!, (list, _, _) => entries.AddRange(list.GetEntries()));
            observer.Observe(new PerformanceObserverInit { Type = "layout-shift" });
            Assert.True(document.GetLayoutEngine().LayoutCount > 0);
            Assert.Empty(entries);
        });
    }

    [Fact]
    public void DeeplyNestedInlineBoxes_LayoutShiftTracking_DoesNotOverflowTheStack()
    {
        // The inline boxes are not tracked, so the opacity of the text is computed from all of its nested inline ancestors
        RunOnDeepTree(10_000, "", "span", "<span id=leaf>x</span>", (document, _) =>
        {
            var entries = new List<PerformanceEntry>();
            var observer = new PerformanceObserver(document.DefaultView!, (list, _, _) => entries.AddRange(list.GetEntries()));
            observer.Observe(new PerformanceObserverInit { Type = "layout-shift" });
            Assert.True(document.GetLayoutEngine().LayoutCount > 0);
            Assert.Empty(entries);
        });
    }

    [Fact]
    public void DeeplyNestedInlineBoxes_DoNotOverflowTheStack()
    {
        // The items of the inline formatting context are collected from the nested inline boxes (with their styles on the first
        // line and the phrases of their Japanese text), and the line boxes contain their fragments, truncated by the ellipsis
        const string Style = "body { width: 50px; overflow: hidden; white-space: nowrap; text-overflow: ellipsis; word-space-transform: auto-phrase } body::first-line { color: green }";
        RunOnDeepTree(10_000, Style, "span lang=ja", "<span id=leaf>日本語のテキストです</span>", (document, _) =>
        {
            var engine = document.GetLayoutEngine();
            Assert.NotNull(engine.EnsureLayout());
            Assert.Single(engine.GetFragments(document.GetElementById("leaf")!));
            Assert.True(document.DocumentElement!.ScrollWidth > 0);
        });
    }

    [Theory]
    [InlineData("body::first-line { color: rgb(0, 128, 0) }", "#008000")]
    [InlineData("", "#ff0000")]
    public void DeeplyNestedInlineBoxes_Painting_DoesNotOverflowTheStack(string firstLineStyle, string expectedColor)
    {
        // The colors of the backgrounds of the inline boxes on the first line are resolved with their styles inheriting from
        // ::first-line through all of their nested inline ancestors
        RunOnDeepTree(10_000, "body { color: rgb(255, 0, 0) } #leaf { background: currentcolor } " + firstLineStyle, "span", "<span id=leaf>x</span>", (document, _) =>
        {
            var dump = document.GetDisplayList()!.Dump();
            Assert.Contains("fill " + expectedColor + "  [span#leaf]", dump, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("span")]
    [InlineData("div")]
    public void DeeplyNestedBoxes_FirstLetter_DoesNotOverflowTheStack(string element)
    {
        // The first letter of the body is searched in its nested inline boxes, or in its first block child
        RunOnDeepTree(10_000, "body::first-letter { color: rgb(255, 0, 0) }", element, "<span id=leaf>xy</span>", (document, _) =>
        {
            var leaf = document.GetElementById("leaf")!;
            Assert.NotNull(document.GetLayoutEngine().EnsureLayout());
            var tree = BoxTree.Build(document);
            Assert.Contains("::first-letter", BoxTree.Dump(tree.GetPrincipalBox(leaf)!), StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("span")]
    [InlineData("div")]
    public void DeeplyNestedBoxes_CaretLines_DoNotOverflowTheStack(string element)
    {
        // The lines of the caret navigation are collected from the nested block boxes of the document, or from the nested inline
        // boxes of the line (with the logical order of the boxes of the block container)
        RunOnDeepTree(10_000, "", element, "<span id=leaf>abc</span>", (document, _) =>
        {
            var text = document.GetElementById("leaf")!.FirstChild!;
            var line = Assert.Single(CaretLineCollector.Collect(document.GetLayoutEngine(), document, editingHost: null));
            Assert.Equal(["a", "b", "c"], line.Units.Select(unit => unit.Text));
            Assert.All(line.Units, unit => Assert.Same(text, unit.Node));
        });
    }

    [Fact]
    public void DeeplyNestedInlineBoxesAroundBlock_DoNotOverflowTheStack()
    {
        // The nested inline boxes are split around the block, from the block container of the outermost one
        RunOnDeepTree(10_000, "", "span", "<div id=leaf>x</div>", (document, _) =>
        {
            var engine = document.GetLayoutEngine();
            Assert.NotNull(engine.EnsureLayout());
            Assert.Single(engine.GetFragments(document.GetElementById("leaf")!));
        });
    }

    [Theory]
    [InlineData("<span id=leaf><span id=expected>x</span></span>")]
    [InlineData("<span id=leaf><div id=expected>x</div></span>")]
    public void DeeplyNestedInlineBoxes_AnchorBox_DoesNotOverflowTheStack(string leaf)
    {
        // The anchor box of an inline anchor (or of an inline anchor split around a block, which spans the block) is searched in
        // the fragments of its block container, through the fragments of its nested inline ancestors
        RunOnDeepTree(10_000, "#leaf { anchor-name: --a } #positioned { position: absolute; position-anchor: --a; top: anchor(bottom); left: anchor(right); width: 10px; height: 10px }", "span", leaf, (document, _) =>
        {
            var positioned = document.CreateElement("div");
            positioned.Id = "positioned";
            document.Body!.AppendChild(positioned);
            var engine = document.GetLayoutEngine();
            var anchorRect = engine.GetBorderBoxRect(document.GetElementById("expected")!)!.Value;
            var positionedRect = engine.GetBorderBoxRect(positioned)!.Value;
            Assert.True(anchorRect.Bottom > 0);
            Assert.Equal(anchorRect.Bottom, positionedRect.Y);
            Assert.Equal(anchorRect.Right, positionedRect.X);
        });
    }

    [Fact]
    public void DeeplyNestedInlineBoxesAroundBlockInRuby_DoNotOverflowTheStack()
    {
        // The nested inline boxes of a ruby container are inlinified recursively: the block becomes an inline-level box
        RunOnDeepTree(10_000, "body { display: ruby }", "span", "<div id=leaf>x</div>", (document, _) =>
        {
            var leaf = document.GetElementById("leaf")!;
            Assert.NotNull(document.GetLayoutEngine().EnsureLayout());
            var tree = BoxTree.Build(document);
            Assert.True(tree.GetPrincipalBox(leaf)!.IsInlineLevel);
        });
    }

    [Fact]
    public void DeeplyNestedBoxes_CloneSubtree_DoesNotOverflowTheStack()
    {
        // A subtree is copied in the next fragmentainers of a fragmentation context (a monolithic box that continues in the next
        // pages, a repeated table header or footer): each copy keeps the structure of its fragment, with its own parents
        RunOnDeepTree(10_000, "", "div", "<div id=leaf>x</div>", (document, _) =>
        {
            var root = document.GetLayoutEngine().EnsureLayout()!;
            var copy = root.CloneSubtree(isRepeated: true);
            Assert.Null(copy.Parent);
            var leaf = document.GetElementById("leaf")!;
            var count = 0;
            var leafCopies = 0;
            var pending = new Stack<(Fragment Fragment, Fragment Copy)>([(root, copy)]);
            while (pending.TryPop(out var item))
            {
                count++;
                Assert.NotSame(item.Fragment, item.Copy);
                Assert.True(item.Copy.IsRepeated);
                Assert.Equal(item.Fragment.Offset, item.Copy.Offset);
                Assert.Equal(item.Fragment.ChildrenSpan.Length, item.Copy.ChildrenSpan.Length);
                if (item.Copy is BoxFragment { Box: { Element: var owner, PseudoElement: null } } && ReferenceEquals(owner, leaf))
                {
                    leafCopies++;
                }

                for (var i = 0; i < item.Copy.ChildrenSpan.Length; i++)
                {
                    Assert.Same(item.Copy, item.Copy.ChildrenSpan[i].Parent);
                    pending.Push((item.Fragment.ChildrenSpan[i], item.Copy.ChildrenSpan[i]));
                }
            }

            Assert.True(count > 10_000);
            Assert.Equal(1, leafCopies);
        });
    }

    [Fact]
    public void DeeplyNestedBoxes_PagesOfAnotherInlineSize_DoNotOverflowTheStack()
    {
        // The second page is narrower than the first one: the content after the break, found in the fragments that the break
        // crosses, is laid out again in its inline size
        RunOnDeepTree(10_000, "@page { size: 400px 300px; margin: 0 } @page :first { size: 500px 300px }", "div", "<div id=leaf style='height: 500px'></div>", (document, _) =>
        {
            using var session = document.BeginPrint(new PrintOptions { PageWidth = 400, PageHeight = 300 });
            var pages = session.GetPages();
            Assert.Equal(2, pages.Count);
            Assert.Equal(500, pages[0].Geometry.PageSize.Width);
            Assert.Equal(400, pages[1].Geometry.PageSize.Width);
        });
    }

    [Fact]
    public void DeeplyNestedBoxes_PagedTableCell_DoesNotOverflowTheStack()
    {
        // The fragments of the table cell, recorded during the layout of the strip, are found in the nested fragments of the strip
        RunOnDeepTree(10_000, "@page { size: 400px 300px; margin: 0 }", "div", "<table><tr><td><div style='height: 500px'></div></td></tr></table>", (document, _) =>
        {
            using var session = document.BeginPrint(new PrintOptions { PageWidth = 400, PageHeight = 300 });
            Assert.Equal(2, session.GetPages().Count);
        });
    }

    [Fact]
    public void DeeplyNestedBoxes_InMonolithicBox_Pages_DoNotOverflowTheStack()
    {
        // The pages search the end of the content that overflows a monolithic box in all its descendants
        RunOnDeepTree(10_000, "@page { size: 400px 300px; margin: 0 } body > div { contain: size; height: 100px }", "div", "<div id=leaf style='height: 50px'></div>", (document, _) =>
        {
            using var session = document.BeginPrint(new PrintOptions { PageWidth = 400, PageHeight = 300 });
            Assert.Single(session.GetPages());
        });
    }

    [Theory]
    [InlineData("<div id=leaf style='height: 50px'></div>", 1)]
    [InlineData("<div style='height: 50px'></div><div id=leaf style='break-before: page; height: 50px'></div>", 2)]
    public void DeeplyNestedBoxes_InAbsolutelyPositionedBox_Pages_DoNotOverflowTheStack(string leaf, int pageCount)
    {
        // An absolutely positioned box of the initial containing block stays unbroken on its page when its descendants fit in
        // the rest of the page and have no forced page break: the pages search the end and the breaks of all its descendants
        RunOnDeepTree(10_000, "@page { size: 400px 300px; margin: 0 } body > div { position: absolute; top: 0; left: 0; width: 400px }", "div", leaf, (document, _) =>
        {
            using var session = document.BeginPrint(new PrintOptions { PageWidth = 400, PageHeight = 300 });
            Assert.Equal(pageCount, session.GetPages().Count);
        });
    }

    [Fact]
    public void DeeplyNestedBoxesWithBlockSize_Pages_DoNotOverflowTheStack()
    {
        // The contents of a box whose block size does not follow them are a parallel flow: each box adds a nested flow to break
        RunOnDeepTree(10_000, "@page { size: 400px 300px; margin: 0 } div { height: 500px }", "div", "<div id=leaf></div>", (document, _) =>
        {
            using var session = document.BeginPrint(new PrintOptions { PageWidth = 400, PageHeight = 300 });
            Assert.Equal(2, session.GetPages().Count);
        });
    }

    [Fact]
    public void DeeplyNestedBoxes_MultiColumnWithSpanner_DoNotOverflowTheStack()
    {
        // The boxes of a multi-column container with a column spanner are searched for the spanners they contain
        RunOnDeepTree(10_000, "body { columns: 2; column-fill: auto; height: 300px } body::before { content: ''; display: block; height: 10px; column-span: all } body > div { height: 100px }", "div", "<div id=leaf>x</div>", (document, _) =>
        {
            Assert.NotNull(document.GetLayoutEngine().GetBorderBoxRect(document.GetElementById("leaf")!));
        });
    }

    [Theory]
    [InlineData("div { float: left }", "div")]
    [InlineData("div { position: absolute }", "div")]
    [InlineData("div { width: fit-content }", "div")]
    [InlineData("div { min-width: max-content }", "div")]
    [InlineData("div { display: inline-block }", "div")]
    [InlineData("div { display: flex }", "div")]
    [InlineData("div { display: inline-flex; flex-direction: column }", "div")]
    [InlineData("div { display: grid }", "div")]
    [InlineData("div { display: table }", "div")]
    [InlineData("td { padding: 0 } table { border-spacing: 0 }", "table><tr><td")]
    [InlineData("section { float: left; writing-mode: vertical-rl }", "section><div")]
    [InlineData("fieldset { margin: 0; padding: 0; border: 0; min-width: 0; float: left }", "fieldset")]
    [InlineData("body { float: left } #leaf { column-span: all }", "div")]
    [InlineData("body { float: left; columns: 2; column-gap: 0 }", "div")]
    public void DeeplyNestedShrinkToFitBoxes_DoNotOverflowTheStack(string style, string element)
    {
        // The size of each box depends on the intrinsic sizes of its descendants, computed before the box is laid out
        RunOnDeepTree(1_000, style, element, "<div id=leaf style='display: block; position: static; float: none; min-width: 0; width: 7px; height: 5px; break-inside: avoid'></div>", (document, _) =>
        {
            var rect = document.GetLayoutEngine().GetBorderBoxRect(document.GetElementById("leaf")!)!.Value;
            Assert.Equal(7, rect.Width);
            Assert.Equal(5, rect.Height);
        });
    }

    [Fact]
    public void DeeplyNestedBoxes_ScrollAnchoring_DoesNotOverflowTheStack()
    {
        // The anchor is searched in the partially visible boxes, from the viewport: the deepest one is selected
        RunOnDeepTree(10_000, "", "div", "<div id=top style='height: 100px'></div><div style='height: 4000px'></div>", (document, _) =>
        {
            var scroller = document.ScrollingElement!;
            scroller.ScrollTop = 150;
            ((HtmlElement)document.GetElementById("top")!).Style.SetProperty("height", "200px");
            Assert.Equal(250, scroller.ScrollTop);
        });
    }

    [Fact]
    public void ChainOfScrollStateContainers_DoesNotLayOutWithoutEnd()
    {
        // Each element becomes a scroll-state container once the snapshot of its parent is taken, at the end of a layout pass:
        // the document is not laid out again for each of them
        var document = Parse("<style>div { overflow: auto; height: 100px; margin-top: 50px } #root { container-type: scroll-state } @container scroll-state(scrollable: bottom) { div { container-type: scroll-state } }</style><div id=root>"
            + string.Concat(Enumerable.Repeat("<div>", 8)) + "<div id=leaf style='height: 1000px'></div>");
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        Assert.True(engine.LayoutCount <= 4, $"Layout count: {engine.LayoutCount}");
    }

    [Fact]
    public void DeeplyNestedBoxes_TextDecorationInset_DoesNotOverflowTheStack()
    {
        // The inset of the decoration is measured from the ends of the text of the decorating box, found in its descendants
        RunOnDeepTree(10_000, "body > div { text-decoration: underline rgb(255, 0, 0) 1px; text-decoration-inset: 2px; text-decoration-skip-ink: none }", "div", "x", (document, _) =>
        {
            Assert.Contains("fill #ff0000", document.GetDisplayList()!.Dump(), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void DeeplyNestedBoxes_Counters_DoNotOverflowTheStack()
    {
        // The counters are computed in the tree order of the boxes, from the root element, when the box of the ::before of the
        // body needs them (before the box tree of the deep elements is built)
        RunOnDeepTree(10_000, "div { counter-increment: c } body::before, #leaf::before { content: counter(c) }", "div", "<span id=leaf>x</span>", (document, _) =>
        {
            var leaf = document.GetElementById("leaf")!;
            Assert.NotNull(document.GetLayoutEngine().EnsureLayout());
            var tree = BoxTree.Build(document);
            Assert.Contains("generated-text \"10000\"", BoxTree.Dump(tree.GetPrincipalBox(leaf)!), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void DeeplyNestedBoxes_ReversedCounter_DoesNotOverflowTheStack()
    {
        // The initial value of a reversed counter is computed from the increments of the boxes of its scope (the deep elements)
        RunOnDeepTree(10_000, "body { counter-reset: reversed(c) } div { counter-increment: c -1 } body::before, #leaf::before { content: counter(c) }", "div", "<span id=leaf>x</span>", (document, _) =>
        {
            var leaf = document.GetElementById("leaf")!;
            Assert.NotNull(document.GetLayoutEngine().EnsureLayout());
            var tree = BoxTree.Build(document);
            Assert.Contains("generated-text \"1\"", BoxTree.Dump(tree.GetPrincipalBox(leaf)!), StringComparison.Ordinal);
        });
    }

    [Fact]
    public void EnsureLayout_IsCachedUntilAChange()
    {
        var document = Parse("<div id=target style='height: 10px'></div>");
        var engine = document.GetLayoutEngine();
        Assert.Equal(0, engine.LayoutCount);
        Assert.True(engine.NeedsLayout);
        Assert.NotNull(engine.EnsureLayout());
        Assert.NotNull(engine.EnsureLayout());
        Assert.Equal(1, engine.LayoutCount);
        Assert.False(engine.NeedsLayout);
        Assert.Equal(10, GetRect(document, "target").Height);

        ((HtmlElement)document.GetElementById("target")!).Style.SetProperty("height", "20px");
        Assert.True(engine.NeedsLayout);
        Assert.Equal(20, GetRect(document, "target").Height);
        Assert.Equal(2, engine.LayoutCount);

        engine.SetNeedsLayout();
        Assert.True(engine.NeedsLayout);
        engine.EnsureLayout();
        Assert.Equal(3, engine.LayoutCount);
    }

    [Fact]
    public void LayoutRequested_UpdatedByTheRenderingSteps()
    {
        var document = Parse("<style>@keyframes fade { to { opacity: 0 } } #target { animation: fade 1s }</style><div id=target style='height: 10px'></div>");
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        Assert.True(engine.IsLayoutRequested);
        var count = engine.LayoutCount;

        ((HtmlElement)document.GetElementById("target")!).Style.SetProperty("height", "30px");
        RunFrames();

        Assert.False(engine.NeedsLayout);
        Assert.True(engine.LayoutCount > count);
        Assert.Equal(30, engine.GetFragments(document.GetElementById("target")!)[0].Size.Height);
    }

    [Fact]
    public void NoBrowsingContext_NoFragments()
    {
        var document = HtmlDocumentParser.ParseDocument("<p id=p>a</p>");
        var engine = document.GetLayoutEngine();
        Assert.Null(engine.EnsureLayout());
        Assert.Empty(engine.GetFragments(document.GetElementById("p")!));
        Assert.Null(engine.GetBorderBoxRect(document.GetElementById("p")!));
    }

    [Fact]
    public void ViewportAndRootElement()
    {
        var document = Parse("<div style='height: 30px'></div>");
        var root = document.GetLayoutEngine().EnsureLayout()!;
        Assert.Equal(ContainerBoxKind.Viewport, root.Box.Kind);
        Assert.Equal(new PhysicalSize(800, 600), root.Size);
        var html = Assert.IsType<BoxFragment>(Assert.Single(root.Children));
        Assert.Same(document.DocumentElement, html.Box.Element);
        Assert.Equal(new PhysicalRect(0, 0, 800, 30), html.Rect);
        Assert.Equal("""
            viewport 0,0 800x600
              box <html> 0,0 800x30
                box <body> 0,0 800x30
                  box <div> 0,0 800x30

            """.ReplaceLineEndings("\n"), document.GetLayoutEngine().Dump());
    }

    [Fact]
    public void Blocks_BoxModel()
    {
        var document = Parse("""
            <div id=a style='width: 100px; height: 50px; margin: 10px; padding: 5px; border: 2px solid'></div>
            <div id=b style='height: 20px; margin-left: 30px'></div>
            """);
        Assert.Equal(new PhysicalRect(10, 10, 114, 64), GetRect(document, "a"));
        Assert.Equal(new PhysicalRect(30, 84, 770, 20), GetRect(document, "b"));

        var a = document.GetLayoutEngine().GetFragments(document.GetElementById("a")!)[0];
        // The box is over-constrained: the used right margin fills the containing block (https://drafts.csswg.org/css2/#blockwidth)
        Assert.Equal(new Sides<double>(10, 676, 10, 10), a.Margin);
        Assert.Equal(new PhysicalRect(2, 2, 110, 60), a.PaddingBoxRect);
        Assert.Equal(new PhysicalRect(7, 7, 100, 50), a.ContentBoxRect);
        Assert.Equal(new PhysicalRect(-10, -10, 800, 84), a.MarginBoxRect);
        Assert.Equal(new PhysicalRect(0, 0, 800, 104), document.GetLayoutEngine().GetBorderBoxRect(document.DocumentElement!));
    }

    [Fact]
    public void Blocks_AutoMarginsAndOverConstrained()
    {
        var document = Parse("""
            <div id=center style='width: 200px; margin: 0 auto'></div>
            <div id=right style='width: 200px; margin-left: auto'></div>
            <div dir=rtl><div id=rtl style='width: 100px'></div></div>
            <div id=over style='width: 1000px; margin: 0 auto'></div>
            """);
        Assert.Equal(300, GetRect(document, "center").X);
        Assert.Equal(600, GetRect(document, "right").X);
        Assert.Equal(700, GetRect(document, "rtl").X);
        Assert.Equal(0, GetRect(document, "over").X);

        var centered = document.GetLayoutEngine().GetFragments(document.GetElementById("center")!)[0];
        Assert.Equal(300, centered.Margin.Left);
        Assert.Equal(300, centered.Margin.Right);
    }

    [Fact]
    public void Blocks_SizingProperties()
    {
        var document = Parse("""
            <div style='width: 400px; height: 200px'>
              <div id=percent style='width: 50%; height: 25%'></div>
              <div id=borderbox style='box-sizing: border-box; width: 100px; padding: 10px; border: 5px solid'></div>
              <div id=max style='max-width: 150px; min-height: 12px'></div>
              <div id=min style='width: 10px; min-width: 60px'></div>
              <div id=autoheight><div style='height: 7px'></div><div style='height: 8px; margin: 1px 0'></div></div>
            </div>
            <div id=indefinite style='height: 50%'></div>
            """);
        Assert.Equal(new PhysicalRect(0, 0, 200, 50), GetRect(document, "percent"));
        Assert.Equal(new PhysicalRect(0, 50, 100, 30), GetRect(document, "borderbox"));
        Assert.Equal(new PhysicalRect(0, 80, 150, 12), GetRect(document, "max"));
        Assert.Equal(60, GetRect(document, "min").Width);
        // The block-end margin of the last child collapses through the parent (https://drafts.csswg.org/css2/#collapsing-margins)
        Assert.Equal(16, GetRect(document, "autoheight").Height);

        // A percentage of an indefinite height behaves as auto
        Assert.Equal(0, GetRect(document, "indefinite").Height);
    }

    [Fact]
    public void Blocks_Zoom()
    {
        var document = Parse("<div id=target style='zoom: 2; width: 100px; height: 10px; margin-left: 5px'></div>");
        Assert.Equal(new PhysicalRect(10, 0, 200, 20), GetRect(document, "target"));
    }

    [Fact]
    public void DisplayNone_NoFragment()
    {
        var document = Parse("<div id=hidden style='display: none'></div><div id=contents style='display: contents'><div id=p style='height: 5px'></div></div>");
        var engine = document.GetLayoutEngine();
        Assert.Empty(engine.GetFragments(document.GetElementById("hidden")!));
        Assert.Empty(engine.GetFragments(document.GetElementById("contents")!));
        Assert.Equal(new PhysicalRect(0, 0, 800, 5), GetRect(document, "p"));
    }

    [Fact]
    public void VerticalWritingMode()
    {
        var document = Parse("""
            <div id=container style='writing-mode: vertical-rl; width: 100px; height: 200px; padding-right: 4px'>
              <div id=c style='width: 30px'></div><div id=d style='width: 20px; margin-right: 5px'></div>
            </div>
            <div style='writing-mode: vertical-lr; height: 50px'><div id=e style='width: 30px'></div><div id=f style='width: 20px'></div></div>
            """);
        Assert.Equal(new PhysicalRect(0, 0, 104, 200), GetRect(document, "container"));
        Assert.Equal(new PhysicalRect(70, 0, 30, 200), GetRect(document, "c"));
        Assert.Equal(new PhysicalRect(45, 0, 20, 200), GetRect(document, "d"));
        Assert.Equal(new PhysicalRect(0, 200, 30, 50), GetRect(document, "e"));
        Assert.Equal(new PhysicalRect(30, 200, 20, 50), GetRect(document, "f"));
    }

    [Fact]
    public void Text_AhemLines()
    {
        var document = Parse("""
            <div id=one style='font: 20px/1 Ahem'>XX  XX</div>
            <div id=lines style='font: 10px/15px Ahem'>X<br>Y<br><br></div>
            <div id=empty style='font: 20px/1 Ahem'> <span> </span> </div>
            """);
        Assert.Equal(new PhysicalRect(0, 0, 800, 20), GetRect(document, "one"));
        Assert.Equal(new PhysicalRect(0, 20, 800, 45), GetRect(document, "lines"));
        Assert.Equal(0, GetRect(document, "empty").Height);

        var engine = document.GetLayoutEngine();
        var text = (Text)document.GetElementById("one")!.FirstChild!;
        var fragment = Assert.Single(engine.GetTextFragments(text));
        Assert.Equal(0, fragment.Start);
        Assert.Equal(6, fragment.End);
        Assert.Equal(new PhysicalRect(0, 0, 100, 20), fragment.GetRectInRoot());
        Assert.Equal(16, fragment.Baseline);
        Assert.Equal(5, fragment.GlyphCount);
        var line = Assert.IsType<LineBoxFragment>(fragment.Parent);
        Assert.Equal(new PhysicalSize(800, 20), line.Size);
        Assert.Equal(16, line.Baseline);
        Assert.Equal(16, engine.GetFragments(document.GetElementById("one")!)[0].FirstBaseline);

        // The text fragments of 10px Ahem in 15px lines are centered by the half-leading (the half-leading above the text is
        // floored to whole pixels, as in Blink)
        var y = (Text)document.GetElementById("lines")!.ChildNodes[2];
        Assert.Equal(new PhysicalRect(0, 37, 10, 10), Assert.Single(engine.GetTextFragments(y)).GetRectInRoot());
    }

    [Fact]
    public void AtomicInlines_OnLines()
    {
        // The images are on the baseline: the first line is 30px above the baseline and 4px below (the descent of the strut)
        var document = Parse("""
            <div style='font: 20px/1 Ahem; width: 100px'><img id=a style='width: 60px; height: 30px'><img id=b style='width: 60px; height: 10px'></div>
            """);
        Assert.Equal(new PhysicalRect(0, 0, 60, 30), GetRect(document, "a"));
        Assert.Equal(new PhysicalRect(0, 40, 60, 10), GetRect(document, "b"));
    }

    [Fact]
    public void ReplacedElements_DefaultSize()
    {
        var document = Parse("<video id=video style='display: block'></video><iframe id=frame style='display: block; height: 20px'></iframe>");
        Assert.Equal(new PhysicalRect(0, 0, 300, 150), GetRect(document, "video"));
        Assert.Equal(new PhysicalRect(0, 150, 304, 24), GetRect(document, "frame"));
    }

    [Fact]
    public void Overflow()
    {
        var document = Parse("""
            <div id=visible style='width: 100px; height: 10px'><div style='width: 300px; height: 50px'></div></div>
            <div id=hidden style='width: 100px; height: 10px; overflow: hidden'><div style='width: 300px; height: 50px'></div></div>
            """);
        var engine = document.GetLayoutEngine();
        var visible = engine.GetFragments(document.GetElementById("visible")!)[0];
        Assert.Equal(new PhysicalRect(0, 0, 300, 50), visible.ScrollableOverflow);
        Assert.Equal(new PhysicalRect(0, 0, 300, 50), visible.InkOverflow);

        var hidden = engine.GetFragments(document.GetElementById("hidden")!)[0];
        Assert.True(hidden.ClipsOverflow);
        Assert.Equal(new PhysicalRect(0, 0, 300, 50), hidden.ScrollableOverflow);
        var body = engine.GetFragments(document.Body!)[0];
        Assert.Equal(new PhysicalRect(0, 0, 800, 50), body.ScrollableOverflow);
    }

    [Fact]
    public void SizeContainer_SizeRecorded()
    {
        var document = Parse("<div id=container style='container-type: inline-size; width: 200px; padding: 5px'><div style='height: 10px'></div></div>");
        var engine = document.GetLayoutEngine();
        Assert.True(engine.TryGetContainerSize(document.GetElementById("container")!, out var size, out var hasBlockSize));
        Assert.Equal(200, size.Width);
        Assert.False(hasBlockSize);
    }

    [Fact]
    public void Iframe_LaidOutWithTheSizeOfItsContainer()
    {
        var document = Parse("<iframe style='width: 300px; height: 200px; padding: 10px' srcdoc='<div id=target style=\"height: 50%\"></div>'></iframe>");
        _contexts.EventLoop.RunUntilIdle();
        var frameDocument = ((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentDocument!;
        var root = frameDocument.GetLayoutEngine().EnsureLayout()!;
        Assert.Equal(new PhysicalSize(300, 200), root.Size);
        Assert.Equal(new PhysicalRect(8, 8, 284, 0), frameDocument.GetLayoutEngine().GetBorderBoxRect(frameDocument.GetElementById("target")!));

        // The viewport of the nested document is the content box of the iframe laid out in the parent document
        Assert.Equal(1, document.LayoutEngineOrNull!.LayoutCount);
    }

    [Theory]
    [InlineData("div { height: 3px }", "<div></div>", 300)]
    [InlineData("body { display: grid; grid-template-columns: repeat(3000, 1px) } div { grid-column: span 2990; height: 3px }", "<div></div>", 20)]
    [InlineData("div { position: absolute; position-anchor: --a; top: anchor(bottom, 3px) } div:first-child { position: static; anchor-name: --a }", "<div></div>", 300)]
    public void Layout_OfBoxesWithoutText_IsInterrupted(string style, string content, int count)
    {
        var html = $"<style>{style}</style><body>" + string.Concat(Enumerable.Repeat(content, count));
        var document = Parse(html);
        var engine = document.GetLayoutEngine();
        foreach (var element in document.QuerySelectorAll("*"))
        {
            _ = document.GetStyleEngine().GetStyle((Element)element);
        }

        using (var source = new CancellationTokenSource())
        using (RunningScript.EnterHostOperation(source.Token))
        {
            source.Cancel();
            Assert.Throws<OperationCanceledException>(engine.EnsureLayout);
        }

        Assert.Equal(Parse(html).GetLayoutEngine().Dump(), engine.Dump());
    }
}
