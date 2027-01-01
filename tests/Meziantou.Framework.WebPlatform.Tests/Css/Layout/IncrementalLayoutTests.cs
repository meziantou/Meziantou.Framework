using System.Globalization;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Layout;

/// <summary>
/// The incremental update of the box tree and of the layout after a change. The tests set
/// <see cref="LayoutEngine.VerifyIncrementalLayout"/>, which only changes the layouts of their thread.
/// </summary>
[Collection(nameof(IncrementalLayoutCollection))]
public sealed class IncrementalLayoutTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();

    public void Dispose() => _contexts.Dispose();

    private Document Parse(string html)
    {
        var document = _contexts.Create(new BrowsingContextOptions { Viewport = new ViewportOptions { Width = 800, Height = 600 } }).Navigate(_ => "<!DOCTYPE html>" + html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private static Element Find(Document document, string selector) => document.QuerySelector(selector) ?? throw new InvalidOperationException(selector);

    [Fact]
    public void DerivedStyles_AreKeptWithTheirStyle()
    {
        var document = Parse("<div id=d>a<p>b</p></div><ul><li id=li style='word-spacing: 2px'>x</li></ul>");
        var first = BoxTree.Build(document);
        var second = BoxTree.Build(document);

        // The anonymous block box around the text of the div, and the symbol of the bullet of the list item
        var anonymous1 = first.GetPrincipalBox(Find(document, "#d"))!.FirstChild!;
        var anonymous2 = second.GetPrincipalBox(Find(document, "#d"))!.FirstChild!;
        Assert.True(anonymous1.IsAnonymous);
        Assert.Same(anonymous1.Style, anonymous2.Style);

        var bullet1 = ((ContainerBox)first.GetPseudoElementBox(Find(document, "#li"), "marker")!).FirstChild!;
        var bullet2 = ((ContainerBox)second.GetPseudoElementBox(Find(document, "#li"), "marker")!).FirstChild!;
        Assert.Equal(MarkerSymbol.Disc, Assert.IsType<ContainerBox>(bullet1).MarkerSymbol);
        Assert.Same(bullet1.Style, bullet2.Style);
    }

    /// <summary>
    /// Lays out the document, applies a change, lays it out again, and checks that the box tree was patched (or built again when
    /// <paramref name="patched"/> is false, either when it is null), that it is the tree a build gives, and that the layout is the
    /// layout of a new tree.
    /// </summary>
    private static void AssertIncremental(Document document, Action change, bool? patched = true, Action? checkPatchedTree = null)
    {
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        var patchCount = engine.BoxTreePatchCount;
        change();
        engine.EnsureLayout();
        if (patched is { } isPatched)
        {
            Assert.Equal(isPatched ? patchCount + 1 : patchCount, engine.BoxTreePatchCount);
        }

        Assert.Null(BoxTreeBuilder.DescribeDifference(engine.BoxTree!, BoxTree.Build(document)));
        checkPatchedTree?.Invoke();

        var dump = engine.Dump();
        engine.SetNeedsLayout(rebuildBoxTree: true);
        Assert.Equal(engine.Dump(), dump);
    }

    [Fact]
    public void ChangesInALargeDocument_GiveTheBoxesOfABuild()
    {
        // (the tables of the styles and of the boxes have several blocks)
        var document = Parse("<style>.on::before { content: 'x' }</style>" + string.Concat(Enumerable.Range(0, 3000).Select(i => $"<p id=p{i}>{i}<b>b</b></p>")));
        AssertIncremental(document, () => Find(document, "#p2500").ClassName = "on");
        AssertIncremental(document, () =>
        {
            for (var i = 0; i < 3000; i += 3)
            {
                Find(document, "#p" + i.ToString(CultureInfo.InvariantCulture)).Remove();
            }
        }, patched: null);
        AssertIncremental(document, () =>
        {
            for (var i = 0; i < 1500; i++)
            {
                document.Body!.AppendChild(document.CreateElement("p")).AppendChild(document.CreateTextNode("added"));
            }
        }, patched: null);
    }

    [Fact]
    public void ChangeInSvgContent_KeepsTheBoxes()
    {
        var document = Parse("<style>.hidden { display: none } .on { transform: scale(2) }</style><p>a <svg id=s><g id=g><rect id=r width=10 height=10 /></g><text id=t>b</text></svg> c</p>");
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        var paragraph = engine.BoxTree!.GetPrincipalBox(Find(document, "p"));
        Action[] changes =
        [
            () => Find(document, "#g").AppendChild(document.CreateElementNS("http://www.w3.org/2000/svg", "circle")),
            () => Find(document, "#r").SetAttribute("width", "20"),
            () => Find(document, "#g").ClassList.Add("on"),
            () => Find(document, "#t").TextContent = "text",
            () => Find(document, "#g").ClassList.Add("hidden"),
            () => Find(document, "#r").Remove(),
        ];
        foreach (var change in changes)
        {
            AssertIncremental(document, change, checkPatchedTree: () => Assert.Same(paragraph, engine.BoxTree!.GetPrincipalBox(Find(document, "p"))));
            paragraph = engine.BoxTree!.GetPrincipalBox(Find(document, "p"));
        }

        // The svg element itself
        AssertIncremental(document, () => Find(document, "#s").SetAttribute("width", "50"));
        AssertIncremental(document, () => Find(document, "#s").ClassList.Add("hidden"));
    }

    [Fact]
    public void ForeignObjectChanges_UpdateTheBoxes()
    {
        const string Svg = "http://www.w3.org/2000/svg";
        var document = Parse("<style>.hidden { display: none }</style><div><svg id=s><g id=g style='transform-box: fill-box; transform-origin: 100% 100%; rotate: 90deg'><rect id=r width=10 height=10 /><g id=h></g></g><g id=i><rect width=5 height=5 /></g></svg></div><div><svg id=s2><g id=j></g></svg></div>");
        var foreignObject = document.CreateElementNS(Svg, "foreignObject");
        foreignObject.SetAttribute("width", "20");
        foreignObject.SetAttribute("height", "30");
        foreignObject.AppendChild(document.CreateElement("p")).TextContent = "text";
        Action[] changes =
        [
            () => Find(document, "#h").AppendChild(foreignObject),

            // The bounding box of the group, which is the reference box of its transform, contains the rect
            () => Find(document, "#r").SetAttribute("width", "60"),
            () => foreignObject.SetAttribute("x", "5"),
            () => foreignObject.FirstChild!.TextContent = "other text",
            () => Find(document, "#i").AppendChild(document.CreateElementNS(Svg, "rect")),
            () => Find(document, "#i").AppendChild(foreignObject),
            () => Find(document, "#i").AppendChild(foreignObject.CloneNode(true)),
            () => Find(document, "#j").AppendChild(foreignObject),
            () => Find(document, "#j").ClassList.Add("hidden"),
            () => Find(document, "#j").ClassList.Remove("hidden"),
            () => foreignObject.Remove(),
            () => Find(document, "#i").Remove(),
            () => Find(document, "#g").InnerHtml = "<g><foreignObject width=5 height=5><svg><rect id=n /></svg></foreignObject></g>",
            () => Find(document, "#n").SetAttribute("width", "60"),
            () => Find(document, "#g").InnerHtml = "",
        ];
        foreach (var change in changes)
        {
            AssertIncremental(document, change);
        }
    }

    [Fact(DisableParallelization = true)]
    public void MeasuringANewSvgElement_DoesNotDependOnTheNumberOfElements()
    {
        // The bytes allocated to append an element, to measure it and to remove it
        var small = Measure(500);
        var large = Measure(5000);
        Assert.InRange(large, 1, (2 * small) + 20_000);

        long Measure(int count)
        {
            var document = Parse($"<svg id=s width=800 height=600>{string.Concat(Enumerable.Repeat("<rect width=5 height=5 fill=red />", count))}</svg>");
            var svg = Find(document, "#s");
            for (var i = 0; i < 5; i++)
            {
                AppendAndMeasure();
            }

            var allocated = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 10; i++)
            {
                AppendAndMeasure();
            }

            return (GC.GetAllocatedBytesForCurrentThread() - allocated) / 10;

            void AppendAndMeasure()
            {
                var rect = (SvgGraphicsElement)document.CreateElementNS("http://www.w3.org/2000/svg", "rect");
                rect.SetAttribute("width", "5");
                rect.SetAttribute("height", "6");
                svg.AppendChild(rect);
                Assert.Equal(6, rect.GetBBox().Height);
                rect.Remove();
            }
        }
    }

    [Fact]
    public void ClassChange_PatchesTheBoxesOfTheElement()
    {
        var document = Parse("<style>.on { border: 1px solid } .on p { color: green } .flex { display: flex }</style><div id=a><p>a</p></div><div id=b><p>b</p><ul><li>x<li>y</ul></div>");
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        var boxB = engine.BoxTree!.GetPrincipalBox(Find(document, "#b"));
        var boxA = engine.BoxTree.GetPrincipalBox(Find(document, "#a"));
        AssertIncremental(document, () => Find(document, "#a").ClassList.Add("on"), checkPatchedTree: () =>
        {
            // The boxes of the other elements are kept
            Assert.Same(boxB, engine.BoxTree!.GetPrincipalBox(Find(document, "#b")));
            Assert.NotSame(boxA, engine.BoxTree.GetPrincipalBox(Find(document, "#a")));
        });

        // The display of the element changes: the boxes of its parent are built again
        AssertIncremental(document, () => Find(document, "#a").ClassList.Add("flex"));
        Assert.Equal(Display.Block with { Inside = DisplayInside.Flex }, engine.BoxTree!.GetPrincipalBox(Find(document, "#a"))!.Display);
    }

    [Fact]
    public void GeneratedContent_FollowsTheChangesOfTheAncestorsAndOfTheAttributes()
    {
        // (only the candidate rules of the ::before and ::after pseudo-elements that declare content compute their styles: the
        // rules whose ancestors or attributes do not match yet must still be found by the patch)
        var document = Parse("<style>*, ::before, ::after { box-sizing: border-box } .open li::before { content: '-' } [data-x]::after { content: 'x' }</style><ul id=list><li>a<li>b</ul><p id=p>c</p>");
        AssertIncremental(document, () => Find(document, "#list").ClassList.Add("open"), patched: null);
        AssertIncremental(document, () => Find(document, "#p").SetAttribute("data-x", ""), patched: null);
        AssertIncremental(document, () => Find(document, "#list").ClassList.Remove("open"), patched: null);
        AssertIncremental(document, () => Find(document, "#p").RemoveAttribute("data-x"), patched: null);
    }

    [Fact]
    public void GeneratedContent_FollowsTheChangesOfTheSiblingsAndOfTheStates()
    {
        // (a candidate rule that declares content and does not match yet does not compute the style of the pseudo-element: a
        // change of a sibling or of the state of the element must still build its boxes again. The elements have no ::marker,
        // whose style is computed for every list item)
        var document = Parse("<style>.first + div::after { content: '+' } div:hover::before { content: '>' }</style><div id=a>a</div><div id=b>b</div>");
        AssertIncremental(document, () => Find(document, "#a").ClassList.Add("first"), patched: null);
        Assert.NotNull(document.GetLayoutEngine().BoxTree!.GetPseudoElementBox(Find(document, "#b"), "after"));
        AssertIncremental(document, () => document.DesignatedElement = Find(document, "#b"), patched: null);
        Assert.NotNull(document.GetLayoutEngine().BoxTree!.GetPseudoElementBox(Find(document, "#b"), "before"));
        AssertIncremental(document, () => document.DesignatedElement = null, patched: null);
        Assert.Null(document.GetLayoutEngine().BoxTree!.GetPseudoElementBox(Find(document, "#b"), "before"));
        AssertIncremental(document, () => Find(document, "#a").ClassList.Remove("first"), patched: null);
        Assert.Null(document.GetLayoutEngine().BoxTree!.GetPseudoElementBox(Find(document, "#b"), "after"));
    }

    [Fact]
    public void InsertedAndRemovedChildren_PatchTheBoxesOfTheParent()
    {
        var document = Parse("<div id=a>a<span>b</span></div><table><tbody id=body><tr><td>1</td></tr></tbody></table><p id=p>c</p>");
        AssertIncremental(document, () => Find(document, "#a").AppendChild(document.CreateElement("p")));
        AssertIncremental(document, () =>
        {
            var row = document.CreateElement("tr");
            row.AppendChild(document.CreateElement("td")).TextContent = "2";
            Find(document, "#body").AppendChild(row);
        });
        AssertIncremental(document, () => Find(document, "#body").RemoveChild(Find(document, "#body").FirstChild!));
        AssertIncremental(document, () => ((Text)Find(document, "#p").FirstChild!).Data = "changed");
    }

    [Fact]
    public void ManyInsertedRows_PatchTheBoxesOfTheTableBody()
    {
        // (the rows inserted by innerHTML are more than the changes recorded element by element)
        var document = Parse("<table border=1 id=first><tr><td rowspan=3>a<td>b</table><table border=1><tbody id=b><tr><td rowspan=1500>c<td>d</table>");
        AssertIncremental(document, () => Find(document, "#b").InnerHtml += string.Concat(Enumerable.Repeat("<tr><td>e", 1500)));
        AssertIncremental(document, () => Find(document, "#b").InnerHtml = "<tr><td>f");
    }

    [Fact]
    public void DisplayChange_PatchesTheBoxesOfTheParent()
    {
        var document = Parse("<style>.none { display: none } .inline { display: inline }</style><div><p id=p>a</p><p>b</p></div>");
        AssertIncremental(document, () => Find(document, "#p").ClassList.Add("none"));
        AssertIncremental(document, () => Find(document, "#p").ClassList.Remove("none"));
        AssertIncremental(document, () => Find(document, "#p").ClassList.Add("inline"));
    }

    [Fact]
    public void ChangeInAnInlineBox_PatchesTheBoxesOfItsBlockContainer()
    {
        // The inline box is split around its block-level descendant by its block container
        var document = Parse("<style>.block { display: block }</style><p id=p>a <span id=s>b <b id=b>c</b> d</span> e</p>");
        AssertIncremental(document, () => Find(document, "#b").ClassList.Add("block"));
        AssertIncremental(document, () => Find(document, "#b").ClassList.Remove("block"));
    }

    [Fact]
    public void SvgPresentationAttributeChange_PatchesTheBoxes()
    {
        // The presentation attributes only declare the properties of their element: the other styles are kept
        var document = Parse("<style>[stroke-width='5'] { fill: red }</style><div id=log></div><svg width=300 height=100><g id=g font-size=10><rect id=rect x=10 y=10 width=40 height=40 stroke-width=20/><text id=text x=190 y=50>X</text></g></svg>");
        var engine = document.GetStyleEngine();
        var log = document.GetStyleEngine().GetStyle(Find(document, "#log"));
        AssertIncremental(document, () => Find(document, "#rect").SetAttribute("fill", "none"));
        Assert.Equal("none", engine.GetStyle(Find(document, "#rect")).GetComputedValue("fill"));
        AssertIncremental(document, () => Find(document, "#g").SetAttribute("font-size", "30"));
        Assert.Equal("30px", engine.GetStyle(Find(document, "#text")).GetComputedValue("font-size"));
        AssertIncremental(document, () => Find(document, "#rect").SetAttribute("stroke-width", "5"));
        Assert.Equal("rgb(255, 0, 0)", engine.GetStyle(Find(document, "#rect")).GetComputedValue("fill"));
        AssertIncremental(document, () => Find(document, "#text").SetAttribute("display", "none"));
        AssertIncremental(document, () => Find(document, "#text").RemoveAttribute("display"));
        Assert.Same(log, engine.GetStyle(Find(document, "#log")));
    }

    [Fact]
    public void SelectorOnlyAttributeChange_KeepsTheBoxesOfTheElementsWhoseStylesDidNotChange()
    {
        // The attributes that only the selectors and attr() read: the boxes of an element are built again when its styles change
        var document = Parse("<style>[title=big] { font-size: 30px } [role=button]::after { content: 'b' } #c::before { content: attr(title) } [aria-expanded=true] + p { margin-left: 10px }</style><p id=a>a</p><p id=b>b</p><p id=c title=x>c</p>");
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        var box = engine.BoxTree!.GetPrincipalBox(Find(document, "#a"));
        var patchCount = engine.BoxTreePatchCount;

        // No rule of a pseudo-element is a candidate of the elements with these attributes, and the style of the element does not
        // change: the boxes are kept
        Find(document, "#a").SetAttribute("data-state", "open");
        Find(document, "#a").SetAttribute("tabindex", "0");
        Find(document, "#a").SetAttribute("translate", "no");
        Find(document, "#a").SetAttribute("title", "small");
        engine.EnsureLayout();
        Assert.Equal(patchCount + 1, engine.BoxTreePatchCount);
        Assert.Same(box, engine.BoxTree!.GetPrincipalBox(Find(document, "#a")));

        AssertLayoutReused(document, () => Find(document, "#a").SetAttribute("itemscope", ""));
        AssertLayoutReused(document, () => Find(document, "#a").SetAttribute("title", "medium"));
        AssertIncremental(document, () => Find(document, "#a").SetAttribute("title", "big"));
        AssertIncremental(document, () => Find(document, "#a").SetAttribute("aria-expanded", "true"));
        AssertIncremental(document, () => Find(document, "#b").SetAttribute("role", "button"));
        AssertIncremental(document, () => Find(document, "#b").SetAttribute("role", "group"));
        AssertIncremental(document, () => Find(document, "#c").SetAttribute("title", "a longer title"));
        AssertIncremental(document, () => Find(document, "#c").RemoveAttribute("title"));
        AssertIncremental(document, () => Find(document, "#a").RemoveAttribute("aria-expanded"));
    }

    [Fact]
    public void ListItems_KeepTheirCountersWhenTheyDoNotChange()
    {
        var document = Parse("<style>.on { color: green }</style><ol><li id=a>a<li>b<li>c</ol>");
        AssertIncremental(document, () => Find(document, "#a").ClassList.Add("on"));
    }

    [Fact]
    public void ListItemInserted_BuildsTheTreeAgain()
    {
        // The counters of the following list items change
        var document = Parse("<ol id=list><li>a<li>b</ol><ol start=5><li>c</ol>");
        AssertIncremental(document, () => Find(document, "#list").Prepend(document.CreateElement("li")), patched: false);
        Assert.Contains("\"3. \"", BoxTree.Dump(document.GetLayoutEngine().BoxTree!.Viewport!), StringComparison.Ordinal);
    }

    [Fact]
    public void ListItemsWithoutMarker_TheCountersAreComputedWhenTheyAreRead()
    {
        // The list items without marker do not read the counters: the boxes that read them later see the counters of the document
        var document = Parse("<style>li { list-style: none } .decimal { list-style: decimal } .counter::before { content: counter(list-item) '. ' }</style><ol id=list><li id=a>a<li id=b>b</ol><ol start=5><li>c</ol>");
        AssertIncremental(document, () => Find(document, "#list").Prepend(document.CreateElement("li")), patched: null);
        AssertIncremental(document, () => Find(document, "#b").ClassList.Add("decimal"), patched: null);
        AssertIncremental(document, () => Find(document, "#a").ClassList.Add("counter"), patched: null);
        var dump = BoxTree.Dump(document.GetLayoutEngine().BoxTree!.Viewport!);
        Assert.Contains("\"2. \"", dump, StringComparison.Ordinal);
        Assert.Contains("\"3. \"", dump, StringComparison.Ordinal);
    }

    [Fact]
    public void SizeContainer_WhoseFirstContentsAreGeneratedByItsNewSize_HasLineBoxes()
    {
        var document = Parse("<style>.f { display: flex } .z { container-type: inline-size } @container (width > 10px) { .z::before { content: 'x' } }</style><div id=f class=f><div id=z class=z></div></div><p>a</p>");
        AssertIncremental(document, () => document.Body!.Prepend(Find(document, "#z")), patched: null);
        Assert.Contains("text \"x\"", document.GetLayoutEngine().Dump(), StringComparison.Ordinal);
        AssertIncremental(document, () => Find(document, "#f").Append(Find(document, "#z")), patched: null);
        Assert.DoesNotContain("text \"x\"", document.GetLayoutEngine().Dump(), StringComparison.Ordinal);
    }

    [Fact]
    public void Quotes_AreKeptByTheChangesOfTheOtherElements()
    {
        var document = Parse("<style>.on { color: green } .open::before { content: open-quote } .container { container-type: inline-size }</style><div id=a><q>a <q id=inner>b</q></q></div><p id=p>c <i id=i>d</i></p><div id=c><div id=s>e</div></div><div><q>f</q></div>");
        AssertIncremental(document, () => Find(document, "#p").ClassList.Add("on"));
        AssertIncremental(document, () => Find(document, "#i").TextContent = "g");
        AssertIncremental(document, () => Find(document, "#i").Remove());

        // A size container needs the depth of the quotes before it, when its contents are built again by the layout
        AssertIncremental(document, () => Find(document, "#c").ClassList.Add("container"), patched: false);
        AssertIncremental(document, () => Find(document, "#s").ClassList.Add("on"));
        AssertIncremental(document, () => Find(document, "#c").ClassList.Add("on"), patched: false);
    }

    [Fact]
    public void Quotes_ChangedByAnElement_BuildTheTreeAgain()
    {
        var document = Parse("<style>.on { color: green } .open::before { content: open-quote } .none::before { content: no-open-quote } .contents::before { display: contents }</style><div id=d><q id=q>a</q><b id=b class=open>b</b></div><p id=p>c</p><p id=last><q>d</q></p><div style='display: none'><p id=hidden></p></div>");
        AssertIncremental(document, () => Find(document, "#q").ClassList.Add("on"), patched: false);

        // An element starts to use quotes, uses them without generating a text or a box, then does not use them anymore
        AssertIncremental(document, () => Find(document, "#p").ClassList.Add("open"), patched: false);
        AssertIncremental(document, () => Find(document, "#p").ClassList.Replace("open", "none"), patched: false);
        AssertIncremental(document, () => Find(document, "#p").ClassList.Add("contents"), patched: false);
        AssertIncremental(document, () => Find(document, "#p").ClassList.Remove("none"), patched: false);
        AssertIncremental(document, () => Find(document, "#p").ClassList.Add("on"));

        // The elements with quotes are moved, hidden and removed
        AssertIncremental(document, () => Find(document, "#d").InsertBefore(Find(document, "#b"), Find(document, "#q")), patched: false);
        AssertIncremental(document, () => Find(document, "#p").Append(Find(document, "#b")), patched: false);
        AssertIncremental(document, () => Find(document, "#b").SetAttribute("style", "display: none"), patched: false);
        AssertIncremental(document, () => Find(document, "#b").RemoveAttribute("style"), patched: false);

        // (the changes of a subtree that is not rendered are ignored, not the quotes that were rendered before the move)
        AssertIncremental(document, () => Find(document, "#hidden").Append(Find(document, "#b")), patched: false);
        AssertIncremental(document, () => Find(document, "#p").Append(Find(document, "#b")), patched: false);
        AssertIncremental(document, () => Find(document, "#b").Remove(), patched: false);
        AssertIncremental(document, () => Find(document, "#p").ClassList.Remove("on"));
    }

    [Fact]
    public void Quotes_FollowTheLanguageOfTheDocument()
    {
        var document = Parse("<style>.on { color: green }</style><q>a</q><p id=p>b</p>");
        var meta = document.CreateElement("meta");
        meta.SetAttribute("http-equiv", "content-language");
        meta.SetAttribute("content", "fr");
        AssertIncremental(document, () =>
        {
            document.Head!.Append(meta);
            Find(document, "#p").ClassList.Add("on");
        }, patched: false);
        Assert.Contains("\u00AB", document.GetLayoutEngine().Dump(), StringComparison.Ordinal);
    }

    [Fact]
    public void ChangeInASelect_PatchesTheBoxesAroundTheSelect()
    {
        var document = Parse("<style>.on { color: green }</style><div id=d><select><option id=o>a<option>b</select></div>");
        AssertIncremental(document, () => Find(document, "#o").ClassList.Add("on"));
    }

    [Fact]
    public void ChangeInARuby_PatchesTheBoxesAroundTheRuby()
    {
        // The ruby fixup wraps the intra-level white space (IsRubyWhiteSpace), and the layout hides the annotations whose text
        // is the text of their base
        var document = Parse("<style>.on { color: green }</style><div><ruby id=r><rb id=a>a</rb> <rb>b</rb><rt id=t>a</rt> <rt>y</rt></ruby> <span>c</span></div>");
        AssertIncremental(document, () => Find(document, "#a").ClassList.Add("on"));
        AssertIncremental(document, () => Find(document, "#t").TextContent = "x");
        AssertIncremental(document, () => Find(document, "#r").Append(document.CreateTextNode(" ")));
    }

    /// <summary>Applies a change and checks that the layout used the results of the previous passes (see <see cref="AssertIncremental"/>).</summary>
    private static void AssertLayoutReused(Document document, Action change)
    {
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        var hits = engine.LayoutCacheHitCount;
        AssertIncremental(document, change, checkPatchedTree: () => Assert.True(engine.LayoutCacheHitCount > hits, "The layout did not use the results of the previous passes"));
    }

    [Fact]
    public void Layout_ReusesTheBoxesThatDidNotChange()
    {
        // The paragraphs participate in the block formatting context of the body: their margins collapse
        var document = Parse("<style>p { margin: 10px 0 } .big { font-size: 30px; margin: 20px 0 }</style><p>a</p><p id=p>b</p><p>c c c</p><div><p>d</p></div><p>e</p>");
        AssertLayoutReused(document, () => Find(document, "#p").ClassList.Add("big"));
        AssertLayoutReused(document, () => Find(document, "#p").ClassList.Remove("big"));
        AssertLayoutReused(document, () => ((Text)Find(document, "#p").FirstChild!).Data = "a longer text");
    }

    [Fact]
    public void Layout_ReusesNestedBoxesWithCollapsingMargins()
    {
        // The margins of the nested boxes collapse through their parents: the changes of the block formatting context made by the
        // layout of a reused box include the ones of its reused children, at several levels
        var document = Parse("<style>div { margin: 7px 0 } p { margin: 10px 0 } .big { margin: 30px 0; padding-top: 1px }</style><div id=a><div><p>a</p><p>b</p></div><div><p id=p>c</p></div><p></p></div><div><p id=q>d</p></div>");
        AssertLayoutReused(document, () => Find(document, "#q").ClassList.Add("big"));
        AssertLayoutReused(document, () => Find(document, "#p").ClassList.Add("big"));
        AssertLayoutReused(document, () => Find(document, "#q").ClassList.Remove("big"));
        AssertLayoutReused(document, () => Find(document, "#p").ClassList.Remove("big"));
    }

    [Fact]
    public void Layout_FloatsAndClearance()
    {
        var document = Parse("<style>.f { float: left; width: 50px; height: 50px } .c { clear: both } .h { height: 80px }</style><p id=a>a</p><div class=f id=f></div><p id=b>b b b b b b b b b b</p><p class=c>c</p><p id=d>d</p>");
        AssertIncremental(document, () => Find(document, "#f").ClassList.Add("h"));
        AssertIncremental(document, () => Find(document, "#a").ClassList.Add("h"));
        AssertIncremental(document, () => Find(document, "#d").ClassList.Add("h"));
    }

    [Fact]
    public void GeneratedText_LimitOfTheLayoutReachedByAChange_TreeIsBuiltAgain()
    {
        // 40 texts of 60,000 characters: the last ones are cut because of the total length of the texts of the layout, so
        // what they show depends on the texts of the other elements
        var text = new string('a', 60_000);
        var document = Parse($"<style>b {{ display: block; height: 10px; overflow: hidden; font-size: 1px }} .g::before {{ content: '{text}' }}</style><div>" + string.Concat(Enumerable.Range(0, 40).Select(i => $"<b id=e{i} class={(i < 34 ? "g" : "n")}></b>")) + "</div>");
        AssertIncremental(document, () => Find(document, "#e34").ClassList.Add("h"));
        for (var i = 34; i < 40; i++)
        {
            Find(document, "#e" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ClassList.Add("g");
        }

        AssertIncremental(document, () => Find(document, "#e39").ClassList.Add("h"), patched: false);
        AssertIncremental(document, () => Find(document, "#e0").ClassList.Remove("g"), patched: false);
        AssertIncremental(document, () =>
        {
            for (var i = 1; i < 10; i++)
            {
                Find(document, "#e" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ClassList.Remove("g");
            }
        }, patched: false);

        // The texts are shorter than the total again
        AssertIncremental(document, () => Find(document, "#e1").ClassList.Add("h"));
    }

    /// <summary>Applies a change with the verification of each incremental layout (see <see cref="LayoutEngine.VerifyIncrementalLayout"/> and <see cref="AssertIncremental"/>).</summary>
    private static void AssertVerified(Document document, Action change, bool? patched = true)
    {
        var previous = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            AssertIncremental(document, change, patched);
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previous;
        }
    }

    [Fact]
    public void BoxTree_WithAnElementOfTheTopLayer_IsPatched()
    {
        var document = Parse("<p id=a>a</p><div id=b><div id=p popover>popover</div><dialog id=d><p id=c>c</p><span id=e>e</span></dialog></div><p id=f>f</p>");
        AssertVerified(document, () => ((HtmlDialogElement)Find(document, "#d")).ShowModal(), patched: false);
        AssertVerified(document, () => Find(document, "#a").TextContent = "changed");

        // The contents of the element of the top layer
        AssertVerified(document, () => Find(document, "#c").SetAttribute("style", "font-size: 30px"));

        // The element itself and its ancestors
        AssertVerified(document, () => Find(document, "#d").SetAttribute("style", "width: 90px"), patched: false);
        AssertVerified(document, () => Find(document, "#b").SetAttribute("style", "display: flex"), patched: false);
        AssertVerified(document, () => Find(document, "#d").SetAttribute("style", "display: none"), patched: false);
        AssertVerified(document, () => Find(document, "#d").RemoveAttribute("style"), patched: false);

        // The top layer changes
        AssertVerified(document, () => ((HtmlElement)Find(document, "#p")).ShowPopover(), patched: false);
        AssertVerified(document, () => Find(document, "#f").TextContent = "changed");
        AssertVerified(document, () => ((HtmlDialogElement)Find(document, "#d")).Close(), patched: false);
        AssertVerified(document, () => ((HtmlElement)Find(document, "#p")).HidePopover(), patched: false);
        AssertVerified(document, () => Find(document, "#a").TextContent = "changed again");
    }

    /// <summary>Returns the number of boxes laid out by the layout after a change.</summary>
    private static long CountLayouts(Document document, Action change)
    {
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        change();
        var count = engine.BoxLayoutCount;
        engine.EnsureLayout();
        return engine.BoxLayoutCount - count;
    }

    [Fact]
    public void Layout_ContentAfterFloats_IsMovedWithoutBeingLaidOutAgain()
    {
        var expected = Count(10);
        Assert.InRange(expected, 1, 30);
        Assert.Equal(expected, Count(60));

        // The height of the first paragraph changes: the articles after it, which contain floats, move
        long Count(int articles)
        {
            var document = Parse("<style>body { margin: 0 } .f { float: right; width: 50px; height: 60px } .tall { height: 90px }</style><p id=p>a</p><div>"
                + string.Concat(Enumerable.Repeat("<article><h2>title</h2><div class=f>f</div><p>text <b>bold</b> text</p><ul><li>a<li>b</ul><p style='clear: both'>c</p></article>", articles)) + "</div>");
            var count = CountLayouts(document, () => Find(document, "#p").ClassList.Add("tall"));
            AssertVerified(document, () => Find(document, "#p").ClassList.Remove("tall"));
            return count;
        }
    }

    [Fact]
    public void Layout_ContentAfterFloats_IsLaidOutAgainWhenItReachesThem()
    {
        // The text is below the float, then next to it, and its own floats too
        var document = Parse("""
            <style>body { margin: 0 } .f { float: left; width: 100px; height: 100px } .f2 { float: left; width: 30px; height: 30px } .h { height: 90px } .c { clear: left }</style>
            <div class=f id=f></div><p id=p class=h>a</p><div id=d><p>text of the first paragraph</p><div class=f2></div><p>text next to the second float</p><p class=c>below</p></div><p>end</p>
            """);
        foreach (var margin in new[] { "20px", "-50px", "0.1px", "10px", "300px", "10.05px" })
        {
            AssertVerified(document, () => Find(document, "#p").SetAttribute("style", "margin-bottom: " + margin));
        }

        foreach (var height in new[] { "20px", "150px", "106px", "105.9999px", "400px", "0" })
        {
            AssertVerified(document, () => Find(document, "#f").SetAttribute("style", "height: " + height));
        }
    }

    [Fact]
    public void Layout_FirstLineStyleOfAnAncestor_AppliesToTheBoxesThatDidNotChange()
    {
        var document = Parse("<style>.fl::first-line { font-size: 40px }</style><div id=a><!-- --><div id=b>text</div></div><div id=c><p>first</p><p>second</p></div><p id=after>x</p>");
        foreach (var id in new[] { "#a", "#c" })
        {
            var height = GetHeight("#b");
            AssertVerified(document, () => Find(document, id).ClassList.Add("fl"));
            AssertVerified(document, () => Find(document, "#after").TextContent = "y");
            AssertVerified(document, () => Find(document, id).ClassList.Remove("fl"));
            Assert.Equal(height, GetHeight("#b"));
        }

        // The first line is the one of another box
        AssertVerified(document, () => Find(document, "#c").ClassList.Add("fl"));
        AssertVerified(document, () => Find(document, "#c").FirstElementChild!.Remove());
        AssertVerified(document, () => Find(document, "#c").Prepend(document.CreateElement("p")));
        AssertVerified(document, () => Find(document, "#c").FirstElementChild!.TextContent = "new");

        double GetHeight(string selector) => document.GetLayoutEngine().GetBorderBoxRect(Find(document, selector))!.Value.Height;
    }

    [Theory]
    [InlineData("")]
    [InlineData("display: flow-root")]
    [InlineData("float: left")]
    public void Layout_OrthogonalFlow_UsesTheSizeOfTheNearestScrollContainerThatChanged(string containerStyle)
    {
        // The lines of #v are as long as the scroll container is tall, whose size is not the one of the containing blocks of #v. The
        // container has the same scrollbars with both sizes: the available width of its contents does not change
        var document = Parse($$"""
            <style>body { margin: 0 } #s { width: 400px } .tall { overflow: auto; height: 300px } .short { overflow: auto; height: 500px; max-height: 200px } #v { writing-mode: vertical-rl; font: 20px/20px Ahem }</style>
            <div id=s class=tall><div style="{{containerStyle}}"><div id=c><div id=v>{{string.Concat(Enumerable.Repeat("XX XX ", 60))}}</div></div></div></div><p id=after>x</p>
            """);
        Assert.Equal(300, GetHeight());
        AssertVerified(document, () => Find(document, "#s").ClassName = "short");
        Assert.Equal(200, GetHeight());
        AssertVerified(document, () => Find(document, "#s").SetAttribute("style", "border: 1px solid"));
        AssertVerified(document, () => Find(document, "#s").ClassName = "");
        var height = GetHeight();
        Assert.True(height > 300, height.ToString(System.Globalization.CultureInfo.InvariantCulture));
        AssertVerified(document, () => Find(document, "#s").ClassName = "tall");
        Assert.Equal(300, GetHeight());

        double GetHeight() => Math.Ceiling(document.GetLayoutEngine().GetBorderBoxRect(Find(document, "#v"))!.Value.Height / 100) * 100;
    }

    [Fact]
    public void Layout_OrthogonalFlowInABoxWithPositionOptions_UsesTheSizeOfTheChosenOption()
    {
        // The option of #t has another height, which is the length of the lines of #v
        var document = Parse($$"""
            <style>body { margin: 0; height: 1000px } #a { anchor-name: --a; width: 10px; height: 10px } #v { writing-mode: vertical-rl; font: 20px/20px Ahem }
            #t { position: fixed; position-anchor: --a; top: anchor(bottom); left: 20px; overflow: auto; width: 300px; height: 300px; position-try-fallbacks: --short } @position-try --short { height: 100px }</style>
            <div id=before></div><div id=a></div><div id=t><div><div id=v>{{string.Concat(Enumerable.Repeat("XX XX ", 12))}}</div></div></div>
            """);
        var viewport = document.DocumentElement!.ClientHeight;
        var tall = GetHeight();
        AssertVerified(document, () => Find(document, "#before").SetAttribute("style", $"height: {viewport - 200}px"));
        Assert.True(GetHeight() <= 100 && tall > 100, $"{GetHeight()}, {tall}");
        AssertVerified(document, () => Find(document, "#before").SetAttribute("style", "height: 10px"));
        Assert.Equal(tall, GetHeight());

        double GetHeight() => document.GetLayoutEngine().GetBorderBoxRect(Find(document, "#v"))!.Value.Height;
    }

    [Fact]
    public void Layout_TextBoxTrimOfAnAncestor_AppliesToTheBoxesThatDidNotChange()
    {
        // The line of #p is the first and the last one of #a, then it is not anymore: another box, the padding of the box or the style of
        // #a decide which of its sides are trimmed
        var document = Parse("""
            <style>body { margin: 0 } p { margin: 0; font: 20px/40px Ahem } .trim { text-box: trim-both cap alphabetic } .edge { padding: 5px 0 } .none { display: none }</style>
            <div id=a class=trim><div id=b><p id=p>text</p></div></div><p id=after>x</p>
            """);
        var trimmed = GetHeight();
        AssertVerified(document, () => Find(document, "#a").InsertAdjacentHtml("beforeend", "<p id=last>last</p>"));
        var trimmedAtStart = GetHeight();
        AssertVerified(document, () => Find(document, "#a").InsertAdjacentHtml("afterbegin", "<p id=first>first</p>"));
        Assert.Equal(40, GetHeight());
        Assert.True(trimmed < trimmedAtStart && trimmedAtStart < 40, $"{trimmed}, {trimmedAtStart}");
        AssertVerified(document, () => Find(document, "#last").ClassList.Add("none"));
        AssertVerified(document, () => Find(document, "#first").Remove());
        Assert.Equal(trimmed, GetHeight());
        AssertVerified(document, () => Find(document, "#b").ClassList.Add("edge"));
        Assert.Equal(40, GetHeight());
        AssertVerified(document, () => Find(document, "#b").ClassList.Remove("edge"));
        AssertVerified(document, () => Find(document, "#a").ClassList.Remove("trim"));
        Assert.Equal(40, GetHeight());
        AssertVerified(document, () => Find(document, "#a").ClassList.Add("trim"));

        // (white space has no formatted line)
        AssertVerified(document, () => Find(document, "#a").Append(" "));
        Assert.Equal(trimmed, GetHeight());
        AssertVerified(document, () => Find(document, "#a").Append("text"));
        Assert.Equal(trimmedAtStart, GetHeight());

        double GetHeight() => document.GetLayoutEngine().GetBorderBoxRect(Find(document, "#p"))!.Value.Height;
    }

    [Fact]
    public void Layout_BlockInAnInlineBox_KeepsItsInlineBox()
    {
        var document = Parse("""
            <style>body { margin: 0 } .on { color: red } .none { display: none }</style>
            <div id=list><span id=s style="position: relative; left: 50px; top: 30px">aa<div id=d>block<i id=a style="position: absolute; left: 0; top: 0">x</i></div>bb</span></div>
            """);
        var expected = GetRects();
        Assert.Equal(50, expected.Block.X);
        AssertUnchanged(() => Find(document, "#d").ClassList.Add("on"));
        AssertUnchanged(() => Find(document, "#list").Append(document.CreateElement("p")));
        AssertVerified(document, () => Find(document, "#s").ClassList.Add("none"));
        AssertUnchanged(() => Find(document, "#s").ClassList.Remove("none"));
        AssertUnchanged(() => Find(document, "#list").Append("tail"));

        void AssertUnchanged(Action change)
        {
            AssertVerified(document, change);
            Assert.Equal(expected, GetRects());
        }

        (PhysicalRect Block, PhysicalRect Positioned, uint Count) GetRects()
        {
            var engine = document.GetLayoutEngine();
            return (engine.GetBorderBoxRect(Find(document, "#d"))!.Value, engine.GetBorderBoxRect(Find(document, "#a"))!.Value, Find(document, "#s").GetClientRects().Length);
        }
    }

    [Theory]
    [InlineData("<style>#target { anchor-name: --a } #extra { position: absolute; position-anchor: --a; top: anchor(bottom); left: anchor(left) }</style>")]
    [InlineData("<style>#extra { contain-intrinsic-size: auto 100px }</style>")]
    public void Layout_AnchorsAndRememberedSizes_DoNotLayOutTheWholeDocument(string style)
    {
        var expected = Count(10);
        Assert.InRange(expected, 1, 30);
        Assert.Equal(expected, Count(60));

        long Count(int cards)
        {
            var document = Parse(style + "<style>.g { display: grid; grid-template-columns: 1fr } .c { display: flex } .on { color: red }</style><div id=extra>tip</div><div class=g><div class=c><p id=target>a</p></div>"
                + string.Concat(Enumerable.Repeat("<div class=c><p>text</p><p><b>bold</b></p></div>", cards)) + "</div>");
            var count = CountLayouts(document, () => Find(document, "#target").ClassList.Add("on"));
            AssertVerified(document, () => Find(document, "#target").TextContent = "another text");
            return count;
        }
    }

    [Fact]
    public void Layout_AnchorPositionedBox_FollowsTheAnchorOfABoxThatWasNotLaidOutAgain()
    {
        // The box of the anchor, or a box that contains it, is not laid out again: it moves with a box before it, in the scrolled
        // contents of a scroll container, in a sticky positioned box, or in a transformed one
        var document = Parse("""
            <style>body { margin: 0 } .tall { height: 77px } .on { color: red } .tip { position: absolute; width: 20px; height: 10px; top: anchor(bottom); left: anchor(right) } p { margin: 5px 0 }</style>
            <p id=p>a</p>
            <section><div><div><b id=a1 style="anchor-name: --a1">inline</b></div></div></section>
            <section style="overflow: auto; height: 60px"><div style="height: 30px"></div><div><p id=a2 style="anchor-name: --a2; width: 100px">block</p></div><div style="height: 300px"></div></section>
            <section style="transform: translate(20px, 10px) scale(0.5)"><div><p id=a3 style="anchor-name: --a3; width: 100px">transformed</p></div></section>
            <section style="overflow: auto; height: 60px" id=scroller><div><div style="position: sticky; top: 0"><p id=a4 style="anchor-name: --a4; width: 100px">sticky</p></div></div><div style="height: 300px"></div></section>
            <div class=tip id=t1 style="position-anchor: --a1"></div><div class=tip id=t2 style="position-anchor: --a2"></div>
            <div class=tip id=t3 style="position-anchor: --a3; position-try-fallbacks: flip-block"></div><div class=tip id=t4 style="position-anchor: --a4"></div>
            <div class=tip id=t5 style="position-anchor: --a1; top: anchor(--a3 bottom); width: anchor-size(--a2 width)">text</div>
            """);
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        var hits = engine.LayoutCacheHitCount;
        AssertVerified(document, () => Find(document, "#p").ClassList.Add("tall"));
        Assert.True(engine.LayoutCacheHitCount > hits);
        AssertAnchored();
        AssertVerified(document, () => Find(document, "#p").ClassList.Add("on"));
        Find(document, "#scroller").ScrollTop = 40;
        _contexts.EventLoop.RunUntilIdle();
        AssertVerified(document, () => Find(document, "#p").ClassList.Remove("tall"));
        AssertAnchored();
        AssertVerified(document, () => Find(document, "#a2").SetAttribute("style", "anchor-name: --a2; width: 150px"));
        AssertAnchored();
        AssertVerified(document, () => Find(document, "#t1").ClassList.Add("on"));
        AssertVerified(document, () => Find(document, "#t3").Remove());
        AssertVerified(document, () => Find(document, "#a1").SetAttribute("style", ""));

        void AssertAnchored()
        {
            for (var i = 1; i <= 4; i++)
            {
                var anchor = Find(document, "#a" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).GetBoundingClientRect();
                var tip = Find(document, "#t" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).GetBoundingClientRect();
                Assert.Equal(anchor.Right, tip.X, 0.01);
                Assert.Equal(anchor.Bottom, tip.Y, 0.01);
            }
        }
    }

    [Fact]
    public void Layout_AnchorInTheTransformedBoxOfAPositionedBox_IsFoundWhenTheBoxWasNotLaidOutAgain()
    {
        // The fixed positioned box is not laid out again, and it is not yet a child of the new fragment of the viewport when the box
        // that is positioned relative to its contents is laid out: the anchor box is in the coordinates of the viewport
        var document = Parse("""
            <style>body { margin: 0 } .on { font-size: 24px } #f { position: fixed; top: 30px; left: 20px } #m { transform: translate(5px, 7px) scale(0.5); width: 100px; height: 40px } #a { anchor-name: --a; height: 20px } #t { position: absolute; position-anchor: --a; top: anchor(bottom); left: anchor(right); width: 10px; height: 10px }</style>
            <p id=before>text</p><div id=f><div id=m><div id=a></div></div></div><div id=t></div>
            """);
        AssertAnchored();
        var engine = document.GetLayoutEngine();
        foreach (var change in new Action[] { () => Find(document, "#before").ClassList.Add("on"), () => Find(document, "#before").ClassList.Remove("on"), () => Find(document, "#t").ClassList.Add("on") })
        {
            var hits = engine.LayoutCacheHitCount;
            AssertVerified(document, change);
            Assert.True(engine.LayoutCacheHitCount > hits);
            AssertAnchored();
        }

        void AssertAnchored()
        {
            var anchor = Find(document, "#a").GetBoundingClientRect();
            var positioned = Find(document, "#t").GetBoundingClientRect();
            Assert.Equal(50, anchor.Width);
            Assert.Equal(anchor.Right, positioned.X, 0.01);
            Assert.Equal(anchor.Bottom, positioned.Y, 0.01);
        }
    }

    [Fact]
    public void Layout_RememberedSizes_AreUsedWhenTheContentsAreSkipped()
    {
        var document = Parse("""
            <style>.box { contain-intrinsic-size: auto 50px; width: 200px } .hidden { content-visibility: hidden } .tall { height: 120px }</style>
            <section><div id=b class=box><p id=p>text</p></div></section><p id=after>after</p>
            """);
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        AssertVerified(document, () => Find(document, "#p").ClassList.Add("tall"));
        engine.UpdateRendering();
        var height = GetHeight();
        Assert.Equal(120, height);
        AssertVerified(document, () => Find(document, "#b").ClassList.Add("hidden"), patched: null);
        Assert.Equal(height, GetHeight());
        AssertVerified(document, () => Find(document, "#after").TextContent = "x");
        engine.UpdateRendering();
        AssertVerified(document, () => Find(document, "#p").ClassList.Remove("tall"));
        AssertVerified(document, () => Find(document, "#b").ClassList.Remove("hidden"), patched: null);
        engine.UpdateRendering();
        AssertVerified(document, () => Find(document, "#b").ClassList.Add("hidden"), patched: null);
        Assert.True(GetHeight() < 120);

        double GetHeight() => engine.GetBorderBoxRect(Find(document, "#b"))!.Value.Height;
    }

    [Fact]
    public void Layout_TableCellsAndAlignment()
    {
        var document = Parse("<style>td { vertical-align: middle; height: 40px } .w { width: 200px }</style><p id=p>a</p><table><tr><td id=a>a<td>b<br>c</table>");
        AssertLayoutReused(document, () => Find(document, "#p").ClassList.Add("w"));
        AssertLayoutReused(document, () => Find(document, "#a").ClassList.Add("w"));
        AssertLayoutReused(document, () => Find(document, "#p").ClassList.Remove("w"));
    }

    [Fact]
    public void Layout_FlexItemsWithAutoMargins()
    {
        var document = Parse("<style>.flex { display: flex; width: 300px } .flex > div { margin: auto; width: 50px } .w { width: 100px !important }</style><p id=p>a</p><div class=flex><div id=a>a</div><div>b</div></div>");
        AssertLayoutReused(document, () => Find(document, "#p").ClassList.Add("w"));
        AssertLayoutReused(document, () => Find(document, "#a").ClassList.Add("w"));
    }

    /// <summary>
    /// Applies a change with the verification of the incremental layout (see <see cref="AssertIncremental"/>), and checks that the
    /// fragment of an element that did not change is the fragment of the previous layout: the layout of its parent in the pass
    /// returned it again after a layout of the parent that was discarded (e.g. a grid item measured, then laid out in its area).
    /// </summary>
    private static void AssertLayoutReusedInPass(Document document, string unchanged, Action change)
    {
        var previous = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            var engine = document.GetLayoutEngine();
            engine.EnsureLayout();
            var fragment = Assert.Single(engine.GetFragments(Find(document, unchanged)));
            AssertIncremental(document, change, checkPatchedTree: () => Assert.Same(fragment, Assert.Single(engine.GetFragments(Find(document, unchanged)))));
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previous;
        }
    }

    [Fact]
    public void Layout_GridPage_ReusesTheContentsOfTheItemsMeasuredInThePass()
    {
        // The grid measures the contributions of its items to the rows, then lays them out in their grid areas (stretched: the
        // percentages of the children of an item resolve then, so the sections are laid out again, but not their contents)
        var document = Parse("""
            <style>body { display: grid; grid-template-columns: 1fr 100px; grid-template-areas: "h h" "m a"; gap: 8px } h1 { grid-area: h } main { grid-area: m } aside { grid-area: a }
            p { margin: 10px 0 } .big { font-size: 30px; margin: 20px 0 } .w { width: 50% }</style>
            <h1>title</h1><main><section><p id=a>a a a</p><p id=p>b</p><div><p id=c>c</p></div><ul><li>x<li>y</ul></section></main><aside><section><p id=s>s</p></section></aside>
            """);
        AssertLayoutReusedInPass(document, "#a", () => Find(document, "#p").ClassList.Add("big"));
        AssertLayoutReusedInPass(document, "#c", () => Find(document, "#s").ClassList.Add("big"));
        AssertLayoutReusedInPass(document, "#s", () => Find(document, "#p").ClassList.Remove("big"));
        AssertLayoutReusedInPass(document, "#a", () => Find(document, "#c").ClassList.Add("w"));
    }

    [Fact]
    public void Layout_FlexPage_ReusesTheContentsOfTheItemsMeasuredInThePass()
    {
        // The flex layout lays out its items for their hypothetical cross size, then stretched in their line (the percentages of
        // the children of an item resolve then, so the sections are laid out again, but not their contents)
        var document = Parse("""
            <style>body { display: flex; gap: 8px } main { flex: 1; min-width: 0 } aside { flex: 0 0 100px }
            p { margin: 10px 0 } .big { font-size: 30px; margin: 20px 0 } .w { width: 50% }</style>
            <main><section><h1>title</h1><p id=a>a a a</p><p id=p>b</p><div><p id=c>c</p></div><ul><li>x<li>y</ul></section></main><aside><section><p id=s>s</p></section></aside>
            """);
        AssertLayoutReusedInPass(document, "#a", () => Find(document, "#p").ClassList.Add("big"));
        AssertLayoutReusedInPass(document, "#c", () => Find(document, "#s").ClassList.Add("big"));
        AssertLayoutReusedInPass(document, "#s", () => Find(document, "#p").ClassList.Remove("big"));
        AssertLayoutReusedInPass(document, "#a", () => Find(document, "#c").ClassList.Add("w"));
    }

    [Theory]
    [InlineData("#before", 6)]
    [InlineData("#in", 8)]
    [InlineData("#float", 6)]
    [InlineData("#last", 6)]
    public void Layout_BoxesNextToFloats_AreNotLaidOutAgain(string changed, int expectedHits)
    {
        // A box is laid out again at the same position after the same floats: its layout is used again, with the floats it placed
        // (except the box with overflow: hidden, laid out in the width of its container, then in the space next to the floats)
        var document = Parse("""
            <style>.l { float: left; width: 60px; height: 70px } .r { float: right; width: 50px; height: 200px } .on { color: red } .tall { height: 90px } .clear { clear: both } .wide { width: 80px }</style>
            <p id=before>text</p><div id=float class=l>a</div><p>text next to the float</p><div><p id=in>text</p><div class=r>b</div><p>text</p></div><p>text between the floats</p>
            <div id=clear>text</div><div style="overflow: hidden">text</div><section><p id=last>text</p></section>
            """);
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        AssertIncremental(document, () => Find(document, changed).ClassList.Add("on"), checkPatchedTree: () => Assert.Equal(expectedHits, engine.LayoutCacheHitCount));
        AssertIncremental(document, () => Find(document, "#before").ClassList.Add("tall"));
        AssertIncremental(document, () => Find(document, "#float").ClassList.Add("wide"));
        AssertIncremental(document, () => Find(document, "#clear").ClassList.Add("clear"));
        AssertIncremental(document, () => Find(document, "#last").ClassList.Add("tall"));
        AssertIncremental(document, () => Find(document, "#float").Remove());
        AssertIncremental(document, () => Find(document, "#before").ClassList.Remove("tall"));
    }

    [Theory]
    [InlineData("shape-outside: circle(50%)")]
    [InlineData("margin-top: -20px")]
    [InlineData("height: 0")]
    public void Layout_FloatChangedNextToText_LaysOutTheTextAgain(string style)
    {
        var document = Parse("<style>.l { float: left; width: 60px; height: 70px } .on { color: red }</style><div id=a><p id=p>text</p><div id=float class=l>a</div></div><p>text next to the float</p><p id=last>text</p>");
        AssertIncremental(document, () => Find(document, "#float").SetAttribute("style", style));
        AssertIncremental(document, () => Find(document, "#last").ClassList.Add("on"));
        AssertIncremental(document, () => Find(document, "#p").ClassList.Add("on"));
        AssertIncremental(document, () => Find(document, "#float").RemoveAttribute("style"));
    }

    [Theory]
    [InlineData("display: grid; grid-template-columns: 1fr 1fr")]
    [InlineData("display: grid; grid-template-columns: 1fr 1fr; grid-template-rows: 1fr 2fr; height: 400px")]
    [InlineData("display: flex")]
    [InlineData("display: flex; flex-wrap: wrap; height: 400px")]
    [InlineData("display: flex; flex-wrap: wrap; align-content: start")]
    public void Layout_StretchedItems_AreNotLaidOutAgain(string container)
    {
        // The items are laid out with an indefinite block size to measure them, then stretched: only the ones that changed and the
        // ones whose stretched size changed are laid out again by the next pass
        var document = Parse($$"""
            <style>#f { {{container}} } #f > div { width: 200px } #f > div > div { display: flex; gap: 5px } #tall { height: 90px } .taller { height: 120px !important } .colored { color: red }</style>
            <div id=f><div><div id=x>text <span>a</span></div></div><div id=tall></div><div id=c><div id=a>text <span>a</span></div></div><div id=d><p id=b>text</p><p>text</p></div></div>
            """);
        AssertLayoutReusedInPass(document, "#c", () => Find(document, "#x").ClassList.Add("colored"));
        AssertLayoutReusedInPass(document, "#d", () => Find(document, "#x").ClassList.Remove("colored"));
        AssertLayoutReusedInPass(document, "#c", () => Find(document, "#b").ClassList.Add("colored"));
        AssertIncremental(document, () => Find(document, "#tall").ClassList.Add("taller"));
        AssertIncremental(document, () => Find(document, "#b").ClassList.Add("taller"));
        AssertIncremental(document, () => Find(document, "#tall").ClassList.Remove("taller"));
        AssertIncremental(document, () => Find(document, "#b").ClassList.Remove("taller"));
    }

    [Theory]
    [InlineData("display: grid; grid-template-columns: 100px 80px", "")]
    [InlineData("display: grid; grid-template-columns: 100px 80px", "display: flex")]
    [InlineData("display: grid; grid-template-columns: 100px 80px", "display: grid")]
    [InlineData("display: grid; grid-template-columns: auto auto; justify-content: start", "")]
    [InlineData("display: flex", "")]
    [InlineData("display: flex", "display: grid")]
    [InlineData("display: flex; flex-direction: column", "")]
    [InlineData("display: flex; flex-direction: column", "display: flex; flex-direction: column")]
    [InlineData("display: block", "float: left")]
    [InlineData("display: table", "display: table-cell")]
    public void Layout_OrthogonalFlow_UsesTheViewportWithItsScrollbars(string container, string item)
    {
        // The horizontal scrollbar appears after the first layout of the viewport, which is laid out again in the same pass: the
        // sizes of the vertical flows depend on the new height of the initial containing block, which is not in the constraint
        // space of the item that contains them. The layout is the one of a viewport that always has the scrollbar
        Assert.Equal(GetSizes("scroll", "height: 50%", "side text"), GetSizes("auto", "height: 50%", "side text"));
        var text = string.Join(' ', Enumerable.Repeat("text", 60));
        Assert.Equal(GetSizes("scroll", "", text), GetSizes("auto", "", text));

        // (the contents are not taller than the viewport, unless the text does not wrap: a vertical scrollbar changes the constraint spaces)
        string GetSizes(string overflow, string style, string text)
        {
            var document = Parse($$"""
                <style>html { overflow-x: {{overflow}} } html, body { margin: 0 } #g { {{container}} } #a { {{item}} } p { margin: 0; writing-mode: vertical-rl; {{style}} } #w { position: absolute; top: 0; width: 5000px; height: 10px }</style>
                <div id=g><div id=a><p id=v>{{text}}</p></div></div><div id=w></div>
                """);
            Assert.Equal(585, document.DocumentElement!.ClientHeight);
            return string.Join('\n', new[] { "#g", "#a", "#v" }.Select(selector => (selector, rect: Find(document, selector).GetBoundingClientRect())).Select(item => $"{item.selector}: {item.rect.Width} x {item.rect.Height}"));
        }
    }

    [Fact]
    public void Layout_NestedGrid_IsReusedWithItsTracks()
    {
        var document = Parse("""
            <style>#g, #n { display: grid; gap: 4px } #g { grid-template-columns: 200px 1fr } #n { grid-template-columns: [a] 1fr [b] 2fr; position: relative }
            .abs { position: absolute; grid-column: 2; inset: 0 } .big { font-size: 30px } .narrow { width: 100px }</style>
            <div id=g><div id=w><div id=n><p id=a>a</p><p>b</p><i class=abs id=abs></i></div></div><div><p id=p>p</p></div></div><div id=last>last</div>
            """);
        var window = document.DefaultView!;
        var tracks = window.GetComputedStyle(Find(document, "#n")).GetPropertyValue("grid-template-columns");
        Assert.Equal("[a] 65.333336px [b] 130.66667px", tracks);
        AssertLayoutReusedInPass(document, "#g", () => Find(document, "#last").ClassList.Add("big"));
        Assert.Equal(tracks, window.GetComputedStyle(Find(document, "#n")).GetPropertyValue("grid-template-columns"));
        AssertLayoutReusedInPass(document, "#n", () => Find(document, "#p").ClassList.Add("big"));
        Assert.Equal(tracks, window.GetComputedStyle(Find(document, "#n")).GetPropertyValue("grid-template-columns"));
        AssertLayoutReusedInPass(document, "#p", () => Find(document, "#w").ClassList.Add("narrow"));
        Assert.Equal("[a] 32px [b] 64px", window.GetComputedStyle(Find(document, "#n")).GetPropertyValue("grid-template-columns"));
    }

    [Fact]
    public void Layout_Subgrid_FollowsTheTracksOfItsParent()
    {
        var document = Parse("""
            <style>#g { display: grid; grid-template-columns: auto auto; width: 300px } #s { display: grid; grid-column: 1 / -1; grid-template-columns: subgrid } .big { font-size: 30px }</style>
            <div id=g><p id=a>a</p><p>b</p><div id=s><p id=c>c</p><p>d</p></div></div><p id=last>last</p>
            """);
        AssertIncremental(document, () => Find(document, "#a").ClassList.Add("big"));
        AssertIncremental(document, () => Find(document, "#last").ClassList.Add("big"));
        AssertIncremental(document, () => Find(document, "#c").ClassList.Add("big"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("height: 50%")]
    [InlineData("min-height: 80%")]
    [InlineData("max-height: 10%")]
    [InlineData("height: calc(100% - 5px)")]
    [InlineData("height: stretch")]
    [InlineData("height: 30px")]
    [InlineData("height: min-content")]
    [InlineData("min-height: 40px")]
    [InlineData("max-height: 5px")]
    [InlineData("position: relative; top: 25%")]
    [InlineData("writing-mode: vertical-rl")]
    [InlineData("writing-mode: vertical-rl; width: 50%")]
    [InlineData("aspect-ratio: 2")]
    [InlineData("overflow: auto")]
    [InlineData("overflow: auto; max-height: 50%")]
    [InlineData("contain: size")]
    [InlineData("container-type: inline-size")]
    [InlineData("line-clamp: 1")]
    [InlineData("align-content: end")]
    [InlineData("display: flex")]
    [InlineData("display: flex; flex-flow: column; justify-content: end")]
    [InlineData("display: grid; grid-template-rows: 1fr 50%")]
    [InlineData("display: table")]
    [InlineData("display: inline-block; height: 50%")]
    [InlineData("columns: 2")]
    [InlineData("float: left; height: 50%")]
    public void Layout_ContentsOfStretchedItems_IsTheLayoutWithoutTheCache(string style)
    {
        // The items of the grid and flex containers are laid out in several constraint spaces, whose block sizes are indefinite,
        // then definite: only the boxes whose layout does not use it are not laid out again. The layout of the pass is compared
        // with the one that does not use the cache
        var previous = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            foreach (var doctype in new[] { "<!DOCTYPE html>", "" })
            {
                foreach (var container in new[] { "display: grid; grid-template-columns: 1fr 1fr", "display: flex", "display: flex; flex-direction: column; height: 200px", "display: grid; height: 300px" })
                {
                    var document = _contexts.Create(new BrowsingContextOptions { Viewport = new ViewportOptions { Width = 400, Height = 300 } }).Navigate(_ => $$"""
                        {{doctype}}<style>#c { {{container}} } .t { {{style}} } #tall { height: 90px } .big { font-size: 30px }</style>
                        <div id=c><div><div class=t>some <b>text</b> that is long enough to wrap</div><p class=t id=p>p</p></div><div class=t>text of <i>an item</i></div>
                        <div class=t><div><span class=t>anonymous</span> text</div></div><div>text<div class=t>block</div>text</div><div id=tall></div></div>
                        """);
                    _contexts.EventLoop.RunUntilIdle();
                    AssertIncremental(document, () => Find(document, "#tall").TextContent = "changed", patched: null);
                    AssertIncremental(document, () => Find(document, "#p").ClassList.Add("big"), patched: null);
                }
            }
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previous;
        }
    }

    [Fact]
    public void Layout_TextItems_AreLaidOutOnceInThePass()
    {
        // The flex layout measures the items, lays them out, then stretches them in the line: the lines of the text are the same
        // in the three layouts
        var document = Parse("<style>#f { display: flex } </style><div id=f><div id=a>text</div><div>text</div></div>");
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        Assert.Equal(engine.GetFragments(Find(document, "#a"))[0].Size.Height, engine.GetFragments(Find(document, "#f"))[0].Size.Height);
        Assert.True(engine.LayoutCacheHitCount >= 2, "The items are laid out again");
    }

    [Fact]
    public void Layout_ColumnFlexItemMeasuredInThePass_KeepsTheFragmentsOfItsPreviousLayout()
    {
        // The column flex container measures its items, then lays them out: the measure of the div lays out the list again and
        // places the list items of the previous pass in it, so the div of the previous pass, which the layout of the item could
        // use again, holds a list whose list items are placed in another list
        var document = _contexts.Create(new BrowsingContextOptions { Viewport = new ViewportOptions { Width = 400, Height = 300 } }).Navigate(_ => """
            <!DOCTYPE html><style>body { margin: 4px } p { margin: 4px 0 } .g { display: grid; grid-template-columns: 1fr 80px; gap: 4px }
            .f { display: flex; gap: 4px } .c { flex-direction: column } .x { flex: 1; min-width: 0 } .b { font-size: 24px }</style>
            <body class=g><header>head</header><main id=main class=x><section id=s><p id=a>a a a</p><p id=b>b <span>c</span></p><div><p>d</p><ul><li>x<li>y</ul></div></section></main><aside><p>side text</p></aside>
            """);
        _contexts.EventLoop.RunUntilIdle();
        var previous = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            // (the layout is verified when it is updated: the box tree is not built again between the changes, which would drop
            // the results of the previous passes)
            var engine = document.GetLayoutEngine();
            engine.EnsureLayout();
            foreach (var (selector, className) in new[] { ("#s", "f"), ("#s", "c"), ("#a", "g"), ("#main", "b"), ("#b", "c") })
            {
                Find(document, selector).ClassList.Add(className);
                engine.EnsureLayout();
            }

            Assert.True(engine.LayoutCacheHitCount > 0);
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previous;
        }
    }

    [Fact]
    public void Layout_GridPageWithSizeContainer_IsTheLayoutOfTheWholeDocument()
    {
        // The size container is laid out in several sizes in a pass (its contribution to the rows, its grid area): its contents are
        // built again when its queries change, and the fragments of its previous layouts are not used again
        var document = Parse("""
            <style>body { display: grid; grid-template-columns: 1fr 100px; gap: 8px } #c { container-type: inline-size } .narrow { width: 200px }
            @container (width < 300px) { #q { display: none } #r { font-size: 30px } } .big { font-size: 30px }</style>
            <main><p id=p>p</p><div id=c><p id=q>q</p><p id=r>r</p></div><p id=t>t</p></main><aside><p id=s>s</p></aside>
            """);
        var previous = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            AssertIncremental(document, () => Find(document, "#c").ClassList.Add("narrow"));
            AssertLayoutReused(document, () => Find(document, "#t").ClassList.Add("big"));
            AssertIncremental(document, () => Find(document, "#c").ClassList.Remove("narrow"));
            AssertLayoutReused(document, () => Find(document, "#s").ClassList.Add("big"));
            AssertIncremental(document, () => Find(document, "#r").ClassList.Add("big"));
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previous;
        }
    }

    [Fact]
    public void Layout_PositionedBoxes()
    {
        var document = Parse("<style>.rel { position: relative; top: 5px } .abs { position: absolute; right: 0; bottom: 0 } .sticky { position: sticky; top: 0 } .w { width: 100px }</style><div class=rel id=r><span class=abs>x</span><p id=p>a</p></div><div class=sticky id=s>s</div><p id=q>b</p>");
        AssertLayoutReused(document, () => Find(document, "#q").ClassList.Add("w"));
        AssertLayoutReused(document, () => Find(document, "#p").ClassList.Add("w"));
        _ = document.DefaultView!.ScrollTo(0, 20);
        AssertLayoutReused(document, () => Find(document, "#q").ClassList.Remove("w"));
    }

    [Fact]
    public void Layout_PlacementOfABox_KeepsTheBoxWithItsNewStyle()
    {
        var document = Parse("<div id=a style='position: relative; left: 1px'>text<p id=p>a</p>text<span>b</span></div>");
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        var element = (HtmlElement)Find(document, "#a");
        var box = engine.BoxTree!.GetPrincipalBox(element)!;
        var anonymousBox = (ContainerBox)box.FirstChild!;
        foreach (var (property, value) in new[] { ("left", "5px"), ("transform", "translate(3px, 4px)"), ("opacity", "0.5"), ("z-index", "3"), ("inset-block-start", "6px") })
        {
            var layoutCount = engine.BoxLayoutCount;
            AssertPlaced(() => element.Style.SetProperty(property, value));

            // (the viewport, the html and body elements)
            Assert.True(engine.BoxLayoutCount - layoutCount <= 3, property);
        }

        Assert.Equal(8 + 5 + 3, element.GetBoundingClientRect().X);
        Assert.Equal(8 + 6 + 4, element.GetBoundingClientRect().Y);

        // The other properties build the box again
        element.Style.SetProperty("padding", "2px");
        engine.EnsureLayout();
        Assert.NotSame(box, engine.BoxTree!.GetPrincipalBox(element));

        void AssertPlaced(Action change)
        {
            change();
            engine.EnsureLayout();
            Assert.Same(box, engine.BoxTree!.GetPrincipalBox(element));
            Assert.Null(BoxTreeBuilder.DescribeDifference(engine.BoxTree!, BoxTree.Build(document)));
            Assert.Same(document.GetStyleEngine().GetStyle(element), box.Style);
            Assert.True(anonymousBox.IsAnonymous);
            Assert.Same(box.Style, anonymousBox.FirstChild!.Style);
            Assert.Same(box.Style, anonymousBox.Style.Parent);
        }
    }

    [Theory]
    [InlineData("<div>text <span id=a style='position: relative; left: 1px'>text <i>a</i> <b>b <i>c</i></b></span></div>")]
    [InlineData("<div style='width: 60px'>text <b>b <span id=a style='position: relative; left: 1px'>text text <i>a a a a a</i> b b b b</span></b></div>")]
    [InlineData("<fieldset id=a style='position: relative; left: 1px'><legend>legend</legend>text<p>a</p>text<span>b</span></fieldset>")]
    [InlineData("<fieldset id=a style='position: relative; left: 1px; display: flex; overflow: auto'><p>a</p><p>b</p></fieldset>")]
    public void Layout_PlacementOfAnInlineBoxOrOfAFieldset_KeepsTheBoxes(string html)
    {
        var document = Parse("<div>" + html + "</div>");
        var engine = document.GetLayoutEngine();
        engine.EnsureLayout();
        var element = (HtmlElement)Find(document, "#a");
        var rect = element.GetBoundingClientRect();
        foreach (var (property, value) in new[] { ("left", "5px"), ("top", "-3px"), ("opacity", "0.5"), ("z-index", "3"), ("left", "auto"), ("right", "0.1px"), ("left", "7.3px") })
        {
            var previousBox = engine.BoxTree!.GetPrincipalBox(element);
            AssertIncremental(document, () => element.Style.SetProperty(property, value), checkPatchedTree: () => Assert.Same(previousBox, engine.BoxTree!.GetPrincipalBox(element)));
        }

        Assert.Equal(rect.X + 6.3, element.GetBoundingClientRect().X, 0.001);
        Assert.Equal(rect.Y - 3, element.GetBoundingClientRect().Y, 0.001);

        // The boxes and the fragments are kept: only the boxes that contain the block container or the fieldset are laid out (the
        // viewport, the html and body elements, the div)
        var descendants = GetDescendants(engine.BoxTree!.GetPrincipalBox(element)!);
        var child = element.LastElementChild!;
        var fragments = engine.GetFragments(child).ToArray();
        var count = engine.BoxLayoutCount;
        element.Style.SetProperty("left", "9px");
        engine.EnsureLayout();
        Assert.InRange(engine.BoxLayoutCount - count, 1, 4);
        Assert.Equal(descendants, GetDescendants(engine.BoxTree!.GetPrincipalBox(element)!));
        Assert.Equal(fragments, engine.GetFragments(child));
        Assert.Equal("9px", document.DefaultView!.GetComputedStyle(element).GetPropertyValue("left"));

        static List<LayoutBox> GetDescendants(ContainerBox box)
        {
            var result = new List<LayoutBox>();
            for (ContainerBox? container = box; container is not null; container = ContainerBox.GetNextContainerInTreeOrder(container, box))
            {
                result.Add(container);
                foreach (var child in container.Children)
                {
                    result.Add(child);
                }
            }

            return result;
        }
    }

    [Theory(DisableParallelization = true)]
    [InlineData("<div><span id=a style='position: relative'>", "<i>text</i> ", "</span></div>")]
    [InlineData("<div>text <b><span id=a style='position: relative'>", "<i>text</i> ", "</span></b></div>")]
    [InlineData("<div style='overflow: hidden; white-space: nowrap'><span id=a style='position: relative'>", "<i>text</i> ", "</span></div>")]
    [InlineData("<fieldset id=a style='position: relative'><legend>legend</legend>", "<p>text</p>", "</fieldset>")]
    [InlineData("<fieldset id=a style='position: relative'>", "<i>text</i> ", "</fieldset>")]
    [InlineData("<fieldset id=a style='position: absolute; display: grid'>", "<p>text</p>", "</fieldset>")]
    public void Layout_PlacementOfAnInlineBoxOrOfAFieldset_DoesNotDependOnTheNumberOfItsChildren(string start, string child, string end)
    {
        foreach (var (property, value1, value2) in new[] { ("left", "1px", "2px"), ("top", "1px", "2px"), ("z-index", "1", "2"), ("transform", "translateX(1px)", "translateX(2px)"), ("opacity", "0.5", "0.6") })
        {
            var small = Measure(20);
            var large = Measure(1000);
            Assert.True(large < small + 8000, $"{property}: {small} bytes with 20 children, {large} bytes with 1000 children");

            long Measure(int count)
            {
                var document = Parse(start + string.Concat(Enumerable.Repeat(child, count)) + end);
                var element = (HtmlElement)Find(document, "#a");
                var engine = document.GetLayoutEngine();
                var minimum = long.MaxValue;
                for (var i = 0; i < 8; i++)
                {
                    element.Style.SetProperty(property, i % 2 == 0 ? value1 : value2);
                    var before = GC.GetAllocatedBytesForCurrentThread();
                    engine.EnsureLayout();
                    minimum = Math.Min(minimum, GC.GetAllocatedBytesForCurrentThread() - before);
                }

                return minimum;
            }
        }
    }

    [Theory]
    [InlineData("<div><span id=a style='position: relative'>text <span style='float: left'>float</span> text</span></div>")]
    [InlineData("<div><span id=a style='position: relative'>text <span style='position: absolute; top: 3px; right: 0'>absolute</span> text</span></div>")]
    [InlineData("<div><span id=a style='position: relative'>text <span style='position: absolute'>absolute</span> text</span></div>")]
    [InlineData("<div><span id=a style='position: relative'>text <span style='position: fixed'>fixed</span> text</span></div>")]
    [InlineData("<div><b><span id=a style='position: relative'>text <span style='display: inline-block'>a <i style='position: fixed'>fixed</i></span> text</span></b></div>")]
    [InlineData("<div><span id=a style='position: relative'>text <span style='display: inline-block; position: relative; left: 3px'>a <i style='position: fixed'>fixed</i></span> text</span></div>")]
    [InlineData("<div style='position: relative'><b id=a>text <span style='position: absolute'>absolute</span> text</b></div>")]
    [InlineData("<div><span id=a style='position: relative'>text <span style='display: inline-block'><i style='position: absolute; right: 0'>absolute</i></span> text</span></div>")]
    [InlineData("<div style='overflow: auto; width: 100px; height: 40px'><span id=a style='position: relative'>text</span></div>")]
    [InlineData("<style>div::first-line { font-size: 30px }</style><div><span id=a style='position: relative'>text <i>text</i></span></div>")]
    [InlineData("<div style='line-clamp: 1; width: 60px'>text <span id=a style='position: relative'>text text text</span></div>")]
    [InlineData("<div><span id=a style='position: relative'>text <p>block</p> text</span></div>")]
    [InlineData("<div>text <span id=a style='position: sticky'>text</span></div><p style='height: 2000px'>")]
    [InlineData("<div style='writing-mode: vertical-lr; height: 60px'>text <span id=a style='position: relative'>text text text</span></div>")]
    [InlineData("<div style='columns: 2; width: 200px'>text <span id=a style='position: relative'>text text text text text text</span></div>")]
    [InlineData("<div style='position: relative'>text <span id=a style='position: relative; anchor-name: --a'>anchor</span><div style='position: absolute; position-anchor: --a; left: anchor(right); top: anchor(bottom)'>x</div></div>")]
    [InlineData("<div>text <span id=a style='position: relative; anchor-name: --a'>anchor</span></div><div style='position: absolute; position-anchor: --a; left: anchor(right); top: anchor(bottom)'>x</div>")]
    [InlineData("<fieldset id=a><div style='position: absolute; top: 2px'>absolute</div><div style='position: fixed; top: 5px'>fixed</div></fieldset>")]
    public void Layout_PlacementOfAnInlineBoxOrOfAFieldset_MovesWhatDependsOnIt(string html)
    {
        var document = Parse(html);
        var element = (HtmlElement)Find(document, "#a");
        foreach (var (property, value) in new[] { ("left", "50px"), ("left", "10%"), ("top", "30px"), ("position", "static"), ("left", "20px"), ("position", "relative"), ("transform", "translate(3px)"), ("left", "300px"), ("transform", "none"), ("bottom", "20%"), ("top", "auto"), ("left", "0") })
        {
            AssertVerified(document, () => element.Style.SetProperty(property, value), patched: null);
        }
    }

    [Theory]
    [InlineData("transform", "translate(10px)", "none")]
    [InlineData("position", "relative", "static")]
    public void Layout_ContainingBlockOfPositionedDescendants_FollowsTheStyleOfTheBox(string property, string value, string initialValue)
    {
        var document = Parse("<div id=a style='margin: 30px; height: 50px'><div><div id=b style='position: absolute; top: 1px; left: 2px'>b</div></div></div>");
        var element = (HtmlElement)Find(document, "#a");
        var positioned = Find(document, "#b");
        var translation = property == "transform" ? 10 : 0;
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal((2d, 1d), (positioned.GetBoundingClientRect().X, positioned.GetBoundingClientRect().Y));
            AssertIncremental(document, () => element.Style.SetProperty(property, value));
            Assert.Equal((40d + translation, 31d), (positioned.GetBoundingClientRect().X, positioned.GetBoundingClientRect().Y));
            AssertIncremental(document, () => element.Style.SetProperty(property, initialValue));
        }
    }

    [Fact]
    public void Layout_ShrinkToFitBox_IsLaidOutAgainWhenItsAvailableSizeLimitsIt()
    {
        // The box of 600px (its max-content size) is limited by the space after its left inset when the inset is larger than 200px
        const string Words = "<span style='display: inline-block; width: 100px; height: 10px'></span>";
        var document = Parse("<div id=a style='position: absolute; left: 0; font-size: 0'>" + string.Concat(Enumerable.Repeat(Words, 6)) + "</div>");
        var engine = document.GetLayoutEngine();
        var element = (HtmlElement)Find(document, "#a");
        foreach (var (left, width, height, isLaidOut) in new[] { (0, 600, 10, true), (100, 600, 10, false), (200, 600, 10, false), (250, 550, 20, true), (720, 100, 60, true), (750, 100, 60, false), (0, 600, 10, true) })
        {
            var box = engine.BoxTree?.GetPrincipalBox(element);
            var fragment = box is null ? null : engine.GetFirstFragment(box);
            AssertIncremental(document, () => element.Style.SetProperty("left", left + "px"), patched: null, checkPatchedTree: () =>
            {
                if (fragment is not null && !isLaidOut)
                {
                    Assert.Same(fragment, engine.GetFirstFragment(engine.BoxTree!.GetPrincipalBox(element)!));
                }
            });
            var rect = element.GetBoundingClientRect();
            Assert.Equal((left, width, height), ((int)rect.X, (int)rect.Width, (int)rect.Height));
        }
    }

    [Fact]
    public void Layout_ScrollContainersAndPercentages()
    {
        var document = Parse("<style>.scroll { overflow: auto; height: 50px; width: 50% } .tall { height: 200px } .half { height: 50% }</style><div class=scroll><div id=a>a</div></div><div style='height: 100px'><div class=half id=h>h</div></div><p id=p>p</p>");
        AssertIncremental(document, () => Find(document, "#a").ClassList.Add("tall"));
        AssertLayoutReused(document, () => Find(document, "#p").ClassList.Add("tall"));
        AssertIncremental(document, () => Find(document, "#a").ClassList.Remove("tall"));
    }

    [Theory]
    [InlineData("display: flex", "")]
    [InlineData("display: grid; grid-template-columns: max-content 1fr", "")]
    [InlineData("", "float: left")]
    [InlineData("", "display: inline-block")]
    [InlineData("float: left", "")]
    public void Layout_RemovedAutomaticScrollbar_GivesBackItsSpace(string container, string item)
    {
        // (the box is sized from its intrinsic width before the layout that finds that its scrollbar is not needed anymore)
        var html = $"<div style='{container}'><div id=scroll style='overflow: auto; height: 50px; {item}'>some text<div id=tall style='height: 200px'></div></div></div>";
        var document = Parse(html);
        var engine = document.GetLayoutEngine();
        var tall = engine.GetBorderBoxRect(Find(document, "#scroll"))!.Value.Width;
        var change = Find(document, "#tall");
        change.SetAttribute("style", "height: 10px");
        var small = engine.GetBorderBoxRect(Find(document, "#scroll"))!.Value.Width;
        Assert.Equal(tall - 15, small, 0.001);

        var newDocument = Parse(html.Replace("200px", "10px", StringComparison.Ordinal));
        Assert.Equal(newDocument.GetLayoutEngine().Dump(), engine.Dump());

        // The scrollbar appears again
        change.SetAttribute("style", "height: 200px");
        Assert.Equal(tall, engine.GetBorderBoxRect(Find(document, "#scroll"))!.Value.Width, 0.001);

        // Only the layout that removes the scrollbar has a pass more than the one of a new document
        var count = engine.LayoutCount;
        Find(document, "#scroll").FirstChild!.TextContent = "same width?";
        engine.EnsureLayout();
        Assert.Equal(count + 1, engine.LayoutCount);
    }

    [Theory]
    [InlineData("line-clamp: 1")]
    [InlineData("line-clamp: auto; max-height: 15px")]
    public void Verification_NestedLineClampContainers_UsesALayoutThatDoesNotReachTheLimitOfRelayouts(string style)
    {
        // Without the layout result cache, the nested containers are laid out again so many times that the last ones are not clamped
        var previous = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            var document = Parse(string.Concat(Enumerable.Repeat($"<div style='{style}'>aa<br>", 20)) + $"<div id=last style='{style}'>aa<br>bb" + string.Concat(Enumerable.Repeat("</div>", 21)) + "<p id=p>a</p>");
            var engine = document.GetLayoutEngine();
            var height = engine.GetBorderBoxRect(Find(document, "#last"))!.Value.Height;
            Find(document, "#p").TextContent = "b";
            Assert.Equal(height, engine.GetBorderBoxRect(Find(document, "#last"))!.Value.Height);
            Find(document, "#last").TextContent = "c";
            Assert.Equal(height, engine.GetBorderBoxRect(Find(document, "#last"))!.Value.Height);
            Assert.True(engine.LayoutCacheHitCount > 0);
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previous;
        }
    }

    [Theory]
    [InlineData("display: flex; flex-direction: column", "")]
    [InlineData("display: flex; flex-direction: column; height: 300px", "")]
    [InlineData("display: flex; flex-direction: column; height: 300px", "flex: 1 1 auto")]
    public void Verification_NestedLineClampContainersInFlexContainers_DoesNotUseTheMeasuresOfTheLayoutThatReachedTheLimit(string flexContainer, string flexItem)
    {
        // The flex containers measure their items: the measures of the layout that reached the limit of relayouts are not the ones
        // of the reference
        var previous = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            var document = Parse(string.Concat(Enumerable.Repeat($"<div style='line-clamp: 1'>aa<br><div style='{flexContainer}'><div style='{flexItem}'>", 3))
                + string.Concat(Enumerable.Repeat("<div style='line-clamp: 1'>aa<br>", 14)) + "<div id=last style='line-clamp: 1'>aa<br>bb" + string.Concat(Enumerable.Repeat("</div>", 24)) + "<p id=p>a</p>");
            var engine = document.GetLayoutEngine();
            var height = engine.GetBorderBoxRect(Find(document, "#last"))!.Value.Height;
            Find(document, "#p").TextContent = "b";
            Assert.Equal(height, engine.GetBorderBoxRect(Find(document, "#last"))!.Value.Height);
            Assert.True(engine.LayoutCacheHitCount > 0);
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previous;
        }
    }

    [Fact]
    public void Verification_DeepTree_DoesNotOverflowTheStack()
    {
        var document = Parse("<div id=root></div>");
        var element = Find(document, "#root");
        for (var i = 0; i < 20_000; i++)
        {
            var child = document.CreateElement("div");
            element.AppendChild(child);
            element = child;
        }

        element.TextContent = "text";
        var first = BoxTree.Build(document);
        var second = BoxTree.Build(document);
        var difference = RunOnSmallStack(() => BoxTreeBuilder.DescribeDifference(first, second));
        Assert.Null(difference);
        Assert.StartsWith("block <div> inline-children", BoxTree.Describe(first.GetPrincipalBox(element)!), StringComparison.Ordinal);

        // A difference of the deepest box is found
        element.TextContent = "other";
        Assert.Equal("text \"other\": the text run is text \"text\"", RunOnSmallStack(() => BoxTreeBuilder.DescribeDifference(first, BoxTree.Build(document))));

        static string? RunOnSmallStack(Func<string?> action)
        {
            string? result = null;
            var thread = new Thread(() => result = action(), maxStackSize: 256 * 1024);
            thread.Start();
            thread.Join();
            return result;
        }
    }

    [Fact]
    public void Layout_BlockStepSizes()
    {
        // The space of the block step sizing inserted in the margins is aligned by the align-items of the parent (block-step-align: auto)
        var document = Parse("<style>.step { block-step-size: 30px } .end { align-items: end } .big { font-size: 30px }</style><div id=d><p id=p class=step>a</p><p id=q>b</p></div><p id=r>c</p>");
        AssertIncremental(document, () => Find(document, "#q").ClassList.Add("step"));
        AssertIncremental(document, () => Find(document, "#d").ClassList.Add("end"));
        AssertIncremental(document, () => Find(document, "#p").ClassList.Add("big"));
        AssertLayoutReused(document, () => Find(document, "#r").ClassList.Add("big"));
        AssertIncremental(document, () => Find(document, "#q").ClassList.Remove("step"));
    }

    [Fact]
    public void Layout_NestedRubyAnnotationsInRightToLeftText()
    {
        var document = Parse("<rt id=rt dir=rtl><rt><rt>abc</rt></rt>def</rt>");
        AssertIncremental(document, () => ((HtmlElement)Find(document, "#rt")).Style.SetProperty("padding-top", "3px"), patched: null);
    }

    [Fact]
    public void Layout_Framesets()
    {
        // Only the frame and frameset children of a frameset are rendered, in the grid of its rows and cols attributes
        var document = Parse("<frameset id=fs rows='100,*'><frame id=a><frameset id=inner cols='50%,*'><frame><frame id=b></frameset></frameset>");
        AssertIncremental(document, () => Find(document, "#fs").SetAttribute("rows", "200,*"), patched: null);
        AssertIncremental(document, () => Find(document, "#inner").SetAttribute("cols", "*,*,*"), patched: null);
        AssertIncremental(document, () => Find(document, "#inner").AppendChild(document.CreateElement("frame")), patched: null);
        AssertIncremental(document, () => Find(document, "#inner").AppendChild(document.CreateElement("div")).TextContent = "not rendered", patched: null);
        AssertIncremental(document, () => Find(document, "#b").SetAttribute("style", "display: inline"), patched: null);
        AssertIncremental(document, () => Find(document, "#fs").RemoveChild(Find(document, "#a")), patched: null);
    }

    [Fact]
    public void Layout_FormControlsSizedByTheirContents()
    {
        // field-sizing: content measures the placeholder (in the font of its ::placeholder box); a background devolves the control
        var document = Parse("<style>.content { field-sizing: content } .big::placeholder { font-size: 30px } .bg { background: yellow }</style><input id=i class=content placeholder=abc><textarea id=t class=content placeholder='a b c'></textarea><select id=s><option>option</select><p id=p>p</p>");
        AssertIncremental(document, () => Find(document, "#i").SetAttribute("placeholder", "a longer placeholder"), patched: null);
        AssertIncremental(document, () => Find(document, "#i").ClassList.Add("big"), patched: null);
        AssertIncremental(document, () => Find(document, "#t").SetAttribute("cols", "5"), patched: null);
        AssertIncremental(document, () => Find(document, "#s").ClassList.Add("bg"), patched: null);
        AssertIncremental(document, () => Find(document, "#t").ClassList.Add("bg"), patched: null);
        AssertLayoutReused(document, () => Find(document, "#p").ClassList.Add("bg"));
    }

    [Fact]
    public void FragmentIndex_KeepsTheFragmentsOfTheBoxesThatWereNotLaidOutAgain()
    {
        var document = Parse("""
            <style>.w { width: 100px } .scroll { overflow: auto; height: 50px } .sticky { position: sticky; top: 0 } .hidden { content-visibility: hidden }</style>
            <p id=p>a</p><div id=kept style="display: flow-root"><span id=span>an inline box split over several lines by the width of its block container</span></div>
            <div class=scroll id=scroll><div class=sticky id=sticky>s</div><div style='height: 200px'>tall</div></div><div id=parent><p id=child>c</p></div>
            """);
        var previous = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            var engine = document.GetLayoutEngine();
            Find(document, "#kept").ClassList.Add("w");
            var span = engine.GetFragments(Find(document, "#span"));
            Assert.True(span.Count > 1);

            // The fragments of the boxes that were not laid out again are the same, and the sticky box is still collected
            var hits = engine.LayoutCacheHitCount;
            Find(document, "#p").ClassList.Add("w");
            Assert.Equal(span, engine.GetFragments(Find(document, "#span")));
            Assert.True(engine.LayoutCacheHitCount > hits);
            Assert.Single(engine.GetFragments(Find(document, "#sticky")));
            Assert.Single(engine.GetFragments(Find(document, "#scroll")));

            // A box that is not laid out anymore loses its fragments
            var child = engine.BoxTree!.GetPrincipalBox(Find(document, "#child"))!;
            Assert.NotNull(engine.GetFirstFragment(child));
            Find(document, "#parent").ClassList.Add("hidden");
            engine.EnsureLayout();
            child = engine.BoxTree.GetPrincipalBox(Find(document, "#child"))!;
            Assert.Null(engine.GetFirstFragment(child));
            Assert.Equal(span.Count, engine.GetFragments(Find(document, "#span")).Count);
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previous;
        }
    }

#pragma warning disable CA5394 // Random is not used for security
    [Fact]
    public void Layout_RandomChanges_AreTheLayoutOfTheWholeDocument()
    {
        const string Style = """
            .c0 { display: none } .c1 { display: inline-block; width: 40px } .c2 { float: left; width: 30px; height: 20px }
            .c3 { margin: 15px 5px } .c4 { position: absolute; top: 3px } .c5 { display: flex } .c6 { font-size: 24px }
            .c7 { padding: 4px; border: 2px solid } .c8 { width: 50% } .c9 { clear: both; display: table }
            """;
        var html = new System.Text.StringBuilder("<style>" + Style + "</style>");
        for (var i = 0; i < 12; i++)
        {
            html.Append("<div id=d").Append(i).Append("><p>text ").Append(i).Append(" <span>inline</span></p><ul><li>a<li>b</ul></div>");
        }

        var document = Parse(html.ToString());
        var random = new Random(544);
        var previous = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            var engine = document.GetLayoutEngine();
            for (var i = 0; i < 60; i++)
            {
                engine.EnsureLayout();
                var target = Find(document, "#d" + random.Next(12).ToString(System.Globalization.CultureInfo.InvariantCulture));
                var element = random.Next(3) switch
                {
                    0 => target,
                    1 => target.FirstElementChild!,
                    _ => target.LastElementChild!.FirstElementChild!,
                };
                switch (random.Next(4))
                {
                    case 0:
                        element.ClassList.Toggle("c" + random.Next(10).ToString(System.Globalization.CultureInfo.InvariantCulture));
                        break;
                    case 1:
                        element.AppendChild(document.CreateTextNode(" more"));
                        break;
                    case 2:
                        var span = document.CreateElement("span");
                        span.ClassName = "c" + random.Next(10).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        span.TextContent = "new";
                        element.Prepend(span);
                        break;
                    default:
                        if (element.LastChild is { } last)
                        {
                            element.RemoveChild(last);
                        }

                        break;
                }
            }

            engine.EnsureLayout();
            Assert.True(engine.LayoutCacheHitCount > 0);
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previous;
        }
    }

    [Theory]
    [InlineData("::before { content: 'before' }")]
    [InlineData("::after { content: 'after' }")]
    [InlineData("::marker { content: 'marker' }")]
    [InlineData("::first-letter { font-size: 60px }")]
    [InlineData("::first-line { font-size: 60px }")]
    public void Layout_RuleOfAPseudoElementThatStartsToMatch_IsApplied(string rule)
    {
        var previous = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            // The rule matches through an ancestor, a sibling, or the element itself
            foreach (var selector in new[] { ".on li", ".on + li", ".on ~ li", "li.on", "#i2:not(.off)" })
            {
                var document = Parse($"<style>li {{ width: 100px }} {selector}{rule} li::before {{ content: '-' }}</style><ul id=u><li id=i1>one</li><li id=i2 class=off>two two two</li></ul>");
                document.GetLayoutEngine().EnsureLayout();
                foreach (var (id, className) in new[] { ("u", "on"), ("i1", "on"), ("i2", "on"), ("i2", ""), ("i1", ""), ("u", "") })
                {
                    Find(document, "#" + id).SetAttribute("class", className);
                    var expected = Parse(document.DocumentElement!.OuterHtml).GetLayoutEngine().Dump();
                    Assert.Equal(expected, document.GetLayoutEngine().Dump());
                }
            }
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previous;
        }
    }

    [Fact]
    public void Layout_RandomPlacements_AreTheLayoutOfANewDocument()
    {
        const string Style = "<style>div { min-height: 4px } .f { float: left } .x { display: flex } .g { display: grid; grid-template-columns: 1fr 1fr } .o { overflow: auto; height: 60px; width: 150px } .i { display: inline-block } .b::before { content: 'b'; position: relative; top: 2px; left: inherit } .t { display: table } .l { display: list-item; margin-left: 20px }</style>";
        string[] classes = ["", "f", "x", "g", "o", "i", "b", "t", "l"];
        (string Property, string[] Values)[] properties =
        [
            ("position", ["static", "relative", "absolute", "fixed", "sticky"]),
            ("left", ["auto", "3px", "10%", "400px", "740px"]),
            ("right", ["auto", "5px", "30%"]),
            ("top", ["auto", "4px", "5%", "300px"]),
            ("inset-block-end", ["auto", "6px"]),
            ("z-index", ["auto", "1", "-1"]),
            ("opacity", ["1", "0.5"]),
            ("transform", ["none", "translate(5px, 3px)", "rotate(30deg)", "scale(2)"]),
            ("translate", ["none", "7px"]),
            ("width", ["auto", "120px"]),
        ];

        AssertRandomPlacements(properties, "html, div", seedCount: 12, random =>
        {
            var count = 0;
            var html = new System.Text.StringBuilder(Style);
            AppendElements(html, random, depth: 0, ref count);
            return (html, count);
        });

        void AppendElements(System.Text.StringBuilder html, Random random, int depth, ref int count)
        {
            for (var i = random.Next(1, 4); i > 0; i--)
            {
                html.Append("<div id=d").Append(count++).Append(" class='").Append(classes[random.Next(classes.Length)]).Append("'>text <span>inline</span> ");
                if (depth < 3)
                {
                    AppendElements(html, random, depth + 1, ref count);
                }

                html.Append("</div>");
            }
        }
    }

    [Fact]
    public void Layout_RandomPlacementsOfInlineBoxesAndFieldsets_AreTheLayoutOfANewDocument()
    {
        const string Style = "<style>.f { float: left } .a { position: absolute } .q { position: fixed } .i { display: inline-block } .n { display: contents } .p { padding: 2px; border: 1px solid } .r { direction: rtl } .v { writing-mode: vertical-rl; height: 90px } .u { writing-mode: vertical-lr; height: 90px } .o { overflow: auto; height: 60px; width: 150px } .h { overflow: hidden; width: 90px; white-space: nowrap; text-overflow: ellipsis } .k { line-clamp: 2; width: 120px } .e::first-line { font-size: 20px } .j { text-align: justify; width: 130px } .m { columns: 2; width: 300px } .x { display: flex } .g { display: grid } .t { display: table-cell } .b::before { content: 'b'; position: relative; top: 2px; left: inherit } .y { container-type: inline-size; width: 110px }</style>";
        string[] inlineClasses = ["", "", "", "f", "a", "q", "i", "n", "p", "r", "b"];
        string[] blockClasses = ["", "", "r", "v", "u", "o", "h", "k", "e", "j", "m", "x", "g", "t", "p", "y"];
        (string Property, string[] Values)[] properties =
        [
            ("position", ["static", "relative", "relative", "relative", "sticky"]),
            ("left", ["auto", "3px", "0.1px", "10%", "400px", "780px"]),
            ("right", ["auto", "5px", "30%"]),
            ("top", ["auto", "4px", "-0.7px", "5%", "300px"]),
            ("inset-block-end", ["auto", "6px"]),
            ("z-index", ["auto", "1", "-1"]),
            ("opacity", ["1", "0.5"]),
            ("transform", ["none", "translate(5px, 3px)"]),
        ];

        AssertRandomPlacements(properties, "html, [id]", seedCount: 40, random =>
        {
            var count = 0;
            var html = new System.Text.StringBuilder(Style);
            for (var i = 0; i < 3; i++)
            {
                AppendBlock(html, random, depth: 0, ref count);
            }

            return (html, count);
        });

        void AppendBlock(System.Text.StringBuilder html, Random random, int depth, ref int count)
        {
            var tag = random.Next(3) == 0 ? "fieldset" : "div";
            html.Append('<').Append(tag).Append(" id=d").Append(count++).Append(" class='").Append(blockClasses[random.Next(blockClasses.Length)]).Append("'>");
            if (tag == "fieldset" && random.Next(2) == 0)
            {
                html.Append("<legend id=d").Append(count++).Append(">legend</legend>");
            }

            AppendInlines(html, random, depth: 0, ref count);
            if (depth < 2)
            {
                AppendBlock(html, random, depth + 1, ref count);
            }

            html.Append("</").Append(tag).Append('>');
        }

        void AppendInlines(System.Text.StringBuilder html, Random random, int depth, ref int count)
        {
            for (var i = random.Next(1, 4); i > 0; i--)
            {
                html.Append("some text <span id=d").Append(count++).Append(" style='position: relative' class='").Append(inlineClasses[random.Next(inlineClasses.Length)]).Append("'>word \u05d0\u05d1 ");
                switch (random.Next(9))
                {
                    case 0:
                        html.Append("<br>");
                        break;
                    case 1:
                        html.Append("<ruby id=d").Append(count++).Append(">ab<rt id=d").Append(count++).Append(">annotation</rt></ruby>");
                        break;
                    case 2 when depth > 0:
                        html.Append("<div>block</div>");
                        break;
                    case 3:
                        html.Append("<img width=10 height=20>");
                        break;
                }

                if (depth < 2)
                {
                    AppendInlines(html, random, depth + 1, ref count);
                }

                html.Append("</span> ");
            }
        }
    }

    /// <summary>
    /// Changes random properties of the elements of random documents, whose identifiers are <c>d0</c>, <c>d1</c>..., and checks that the
    /// geometry, the used values, the layout and the painting are the ones of a new document after each change.
    /// </summary>
    private void AssertRandomPlacements((string Property, string[] Values)[] properties, string selector, int seedCount, Func<Random, (System.Text.StringBuilder Html, int Count)> createDocument)
    {
        var previous = LayoutEngine.VerifyIncrementalLayout;
        LayoutEngine.VerifyIncrementalLayout = true;
        try
        {
            for (var seed = 0; seed < seedCount; seed++)
            {
                var random = new Random(seed);
                var (html, count) = createDocument(random);
                var document = Parse(html.ToString());
                for (var i = 0; i < 40; i++)
                {
                    for (var changes = random.Next(1, 3); changes > 0; changes--)
                    {
                        var (property, values) = properties[random.Next(properties.Length)];
                        ((HtmlElement)Find(document, "#d" + random.Next(count).ToString(System.Globalization.CultureInfo.InvariantCulture))).Style.SetProperty(property, values[random.Next(values.Length)]);
                    }

                    var actual = Describe(document);
                    Assert.Equal(Describe(Parse(document.DocumentElement!.OuterHtml)), actual);
                }
            }
        }
        finally
        {
            LayoutEngine.VerifyIncrementalLayout = previous;
        }

        string Describe(Document document)
        {
            var result = new System.Text.StringBuilder();
            foreach (var element in document.QuerySelectorAll(selector).Cast<Element>())
            {
                var rect = element.GetBoundingClientRect();
                var style = document.DefaultView!.GetComputedStyle(element);
                result.Append(System.Globalization.CultureInfo.InvariantCulture, $"{element.Id} {rect.X:F3} {rect.Y:F3} {rect.Width:F3} {rect.Height:F3} {element.ScrollWidth} {element.ScrollHeight} {style.GetPropertyValue("left")} {style.GetPropertyValue("top")} {style.GetPropertyValue("right")} {style.GetPropertyValue("bottom")}\n");
            }

            // The painting of the viewport, then of the whole document. A change to the same value keeps the last display list, the one
            // of the whole document: the viewport is always painted again.
            var engine = document.GetLayoutEngine();
            engine.InvalidatePaint();
            result.Append(engine.Dump()).Append(engine.GetDisplayList()!.Dump()).Append(engine.GetDisplayList(wholeDocument: true)!.Dump());
            return result.ToString();
        }
    }
#pragma warning restore CA5394
}

[CollectionDefinition(nameof(IncrementalLayoutCollection), DisableParallelization = true)]
public sealed class IncrementalLayoutCollection;
