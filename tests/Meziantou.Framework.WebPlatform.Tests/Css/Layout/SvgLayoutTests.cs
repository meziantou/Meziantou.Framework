using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Svg;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Layout;

/// <summary>The SVG layout: the text layout, the geometry of the shapes, the transforms, the foreignObject elements and the hit testing.</summary>
public sealed class SvgLayoutTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose() => _contexts.Dispose();

    /// <summary>Parses a no-quirks document whose body has no margin and the 10px/1 Ahem font, in a 800x600 viewport.</summary>
    private Document Parse(string html) => Load("<!DOCTYPE html><style>body { margin: 0; font: 10px/1 Ahem }</style>" + html);

    private Document Load(string html, string url = "https://example.com/")
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            TimeProvider = _clock,
            Viewport = new ViewportOptions { Width = 800, Height = 600 },
        });

        var document = context.Navigate(url, _ => html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private static T Get<T>(Document document, string id) where T : Element => (T)document.GetElementById(id)!;

    [Fact]
    public void Text_PositionsAndAdvances()
    {
        var document = Parse("<svg><text id=t x=10 y=50 style='font: 20px Ahem'>  ab<tspan id=s dx=5>c</tspan> d </text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        var tspan = Get<SvgTextContentElement>(document, "s");

        // The leading and trailing spaces are collapsed: "ab", "c", " ", "d"
        Assert.Equal(5, text.GetNumberOfChars());
        Assert.Equal(1, tspan.GetNumberOfChars());
        Assert.Equal(100, text.GetComputedTextLength());
        Assert.Equal(10, text.GetStartPositionOfChar(0).X);
        Assert.Equal(50, text.GetStartPositionOfChar(0).Y);
        Assert.Equal(55, tspan.GetStartPositionOfChar(0).X);
        Assert.Equal(75, tspan.GetEndPositionOfChar(0).X);
        Assert.Equal(40, text.GetSubStringLength(1, 2));

        var extent = text.GetExtentOfChar(1);
        Assert.Equal((30d, 34d, 20d, 20d), (extent.X, extent.Y, extent.Width, extent.Height));
        Assert.Equal(1, text.GetCharNumAtPosition(new DomPointInit { X = 35, Y = 45 }));
        Assert.Equal(-1, text.GetCharNumAtPosition(new DomPointInit { X = 5, Y = 45 }));
        Assert.Throws<DomException>(() => text.GetStartPositionOfChar(5));

        var box = text.GetBBox();
        Assert.Equal((10d, 34d, 105d, 20d), (box.X, box.Y, box.Width, box.Height));
    }

    [Theory]
    [InlineData(15, "t", 0u)]
    [InlineData(28, "t", 1u)]
    [InlineData(35, "t", 1u)]
    [InlineData(48, "t", 2u)]
    [InlineData(55, "s", 0u)]
    [InlineData(75, "s", 1u)]
    [InlineData(85, "s", 2u)]
    public void Text_CaretPositionFromPoint(double x, string parent, uint expectedOffset)
    {
        // "ab" is 10..50 and "cd" 50..90
        var document = Parse("<style>body { margin: 0 }</style><svg style='display: block' width=200 height=100><g transform='translate(10 20)'><text id=t x=0 y=20 style='font: 20px Ahem'>ab<tspan id=s>cd</tspan></text></g></svg>");
        var position = document.CaretPositionFromPoint(x, 35)!;
        Assert.Same(document.GetElementById(parent)!.FirstChild, position.OffsetNode);
        Assert.Equal(expectedOffset, position.Offset);
    }

    [Theory]
    [InlineData("start", 100)]
    [InlineData("middle", 80)]
    [InlineData("end", 60)]
    public void Text_Anchor(string anchor, double expectedX)
    {
        var document = Parse($"<svg><text id=t x=100 y=50 text-anchor={anchor} style='font: 20px Ahem'>ab</text></svg>");
        Assert.Equal(expectedX, Get<SvgTextContentElement>(document, "t").GetStartPositionOfChar(0).X);
    }

    [Fact]
    public void Text_TextLengthAndRotate()
    {
        var document = Parse("<svg><text id=a y=20 textLength=100 style='font: 10px Ahem'>abc</text><text id=b y=20 textLength=60 lengthAdjust=spacingAndGlyphs style='font: 10px Ahem'>abc</text><text id=c y=20 rotate='10 20' style='font: 10px Ahem'>abc</text></svg>");
        var spacing = Get<SvgTextContentElement>(document, "a");
        Assert.Equal(45, spacing.GetStartPositionOfChar(1).X);
        Assert.Equal(30, spacing.GetComputedTextLength());

        var glyphs = Get<SvgTextContentElement>(document, "b");
        Assert.Equal(20, glyphs.GetStartPositionOfChar(1).X);
        Assert.Equal(60, glyphs.GetComputedTextLength());

        var rotated = Get<SvgTextContentElement>(document, "c");
        Assert.Equal(10, rotated.GetRotationOfChar(0));
        Assert.Equal(20, rotated.GetRotationOfChar(2));
    }

    [Fact]
    public void Text_TextLengthOfManyElements_IsApplied()
    {
        // Each tspan is stretched to twice its width: the characters after it are moved once, not once per element before them
        const int Count = 40_000;
        var document = Parse("<svg><text id=t x=0 y=20 style='font: 10px Ahem'>" + string.Concat(Enumerable.Repeat("<tspan textLength=20 lengthAdjust=spacingAndGlyphs>a</tspan>", Count)) + "</text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        Assert.Equal(20 * (Count - 1), text.GetStartPositionOfChar(Count - 1).X);
    }

    [Fact]
    public void Text_LineRelativeBaselineShiftOfManyElements_IsLaidOut()
    {
        // Each tspan is an aligned subtree: the subtree of each character is found in constant time
        const int Count = 40_000;
        var document = Parse("<style>tspan { baseline-shift: top }</style><svg><text id=t x=0 y=20 style='font: 10px Ahem'>" + string.Concat(Enumerable.Repeat("<tspan>a</tspan>", Count)) + "</text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        Assert.Equal(10 * (Count - 1), text.GetStartPositionOfChar(Count - 1).X);
        Assert.Equal(text.GetStartPositionOfChar(0).Y, text.GetStartPositionOfChar(Count - 1).Y);
    }

    [Fact(DisableParallelization = true)]
    public void Text_LongTypographicCharacter_IsLaidOutInLinearTime()
    {
        // A base letter and 200,000 combining marks are one typographic character: its other characters are at its position
        var document = Parse("<svg><text id=t x=10 y=20 style='font: 10px Ahem'>a" + new string('́', 200_000) + "</text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        var position = CpuTimeBudget.Run("Laying out a long typographic character", TimeSpan.FromSeconds(3), () => text.GetStartPositionOfChar(200_000));
        Assert.Equal(10, position.X);
    }

    [Fact(DisableParallelization = true)]
    public void Text_ShapeInsideLongWordThatDoesNotFit_IsLaidOutInLinearTime()
    {
        // A word slightly wider than the shape: the width it needs is computed once, not at each position of the shape
        var document = Parse("<svg><rect id=r width=199 height=20000 /><text id=t style='font: 0.001px/1px Ahem; shape-inside: url(#r)'>" + new string('a', 200_000) + " b</text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        _ = CpuTimeBudget.Run("Laying out a long word that does not fit its shape", TimeSpan.FromSeconds(3), () =>
        {
            text.GetNumberOfChars();
            return text.GetStartPositionOfChar(0);
        });
    }

    [Fact]
    public void Lists_AttributeIsSerializedWhenItIsRead()
    {
        var document = Parse("<svg id=s><polyline id=p points='1,2 3,4' /><g id=g transform='scale(2)' /><text id=t x='1 2'>ab</text></svg>");
        var polyline = Get<SvgPolylineElement>(document, "p");
        var points = polyline.Points;
        var first = points[0];
        points.AppendItem(new DomPoint(5, 6));
        first.X = 10;
        Assert.Equal(3u, points.NumberOfItems);
        Assert.Equal(10, points[0].X);
        Assert.Equal("10,2 3,4 5,6", polyline.GetAttribute("points"));
        Assert.Same(first, points[0]);

        points.RemoveItem(1);
        Assert.Contains("points=\"10,2 5,6\"", polyline.OuterHtml, StringComparison.Ordinal);
        points.RemoveItem(1);
        Assert.Equal("10,2", ((Element)polyline.CloneNode()).GetAttribute("points"));
        points.AppendItem(new DomPoint(7, 8));
        Assert.Equal("10,2 7,8", polyline.GetAttributeNode("points")!.Value);
        points.Clear();
        Assert.Same(polyline, document.QuerySelector("[points='']"));

        // A change of the attribute replaces the value that was not serialized
        points.AppendItem(new DomPoint(9, 9));
        polyline.SetAttribute("points", "1,1 2,2");
        Assert.Equal(2u, points.NumberOfItems);
        points.AppendItem(new DomPoint(3, 3));
        polyline.RemoveAttribute("points");
        Assert.Equal(0u, points.NumberOfItems);
        points.AppendItem(new DomPoint(4, 4));
        Assert.Equal("4,4", polyline.GetAttribute("points"));

        // The animated value, the style and the geometry
        var group = Get<SvgGElement>(document, "g");
        var transform = ((SvgSvgElement)document.GetElementById("s")!).CreateSvgTransform();
        transform.SetTranslate(5, 6);
        group.Transform.BaseVal.AppendItem(transform);
        Assert.Equal(2u, group.Transform.AnimVal.NumberOfItems);
        Assert.Equal(10, group.GetCtm()!.E);
        group.Transform.BaseVal[1].SetTranslate(10, 0);
        Assert.Equal(20, group.GetCtm()!.E);
        Assert.Equal("scale(2 2) translate(10 0)", group.GetAttribute("transform"));

        var text = Get<SvgTextElement>(document, "t");
        text.X.BaseVal[1].Value = 40;
        Assert.Equal(40, text.GetStartPositionOfChar(1).X);
        Assert.Equal("1 40", text.GetAttribute("x"));
    }

    [Fact]
    public void Lists_MutationRecordsHaveTheOldValues()
    {
        var document = Parse("<svg><polyline id=p points='0,0' /></svg>");
        var polyline = Get<SvgPolylineElement>(document, "p");
        var points = polyline.Points;
        var observer = new MutationObserver((_, _) => { });
        observer.Observe(polyline, new MutationObserverInit { Attributes = true });
        points.AppendItem(new DomPoint(1, 1));
        points.AppendItem(new DomPoint(2, 2));
        Assert.Equal([("points", null), ("points", null)], observer.TakeRecords().Select(record => (record.AttributeName, record.OldValue)));

        // An observer added when the value was not serialized yet
        var oldValueObserver = new MutationObserver((_, _) => { });
        oldValueObserver.Observe(document, new MutationObserverInit { AttributeOldValue = true, Subtree = true });
        points.AppendItem(new DomPoint(3, 3));
        points[0].X = 5;
        polyline.RemoveAttribute("points");
        Assert.Equal(["0,0 1,1 2,2", "0,0 1,1 2,2 3,3", "5,0 1,1 2,2 3,3"], oldValueObserver.TakeRecords().Select(record => record.OldValue));
    }

    [Theory(DisableParallelization = true)]
    [InlineData("<polyline id=p points='' />", "const q = s.createSVGPoint(); q.x = i; q.y = 1; p.points.appendItem(q)", "p.getAttribute('points').split(' ').length")]
    [InlineData("<g id=p />", "const q = s.createSVGTransform(); q.setTranslate(i, 1); p.transform.baseVal.appendItem(q); p.transform.baseVal.getItem(0).setScale(i, 1)", "p.getAttribute('transform').split(') ').length")]
    public void Lists_ManyChanges_CompleteWithTheDefaultLimitsOfTheScripts(string element, string change, string result)
    {
        Assert.Equal("10000", RunScript($"<svg id=s>{element}</svg>", $"for (let i = 0; i < 10000; i++) {{ {change} }} return {result}"));
    }

    [Theory(DisableParallelization = true)]
    [InlineData("getBBox().width")]
    [InlineData("getComputedTextLength()")]
    [InlineData("getCTM().a")]
    public void MeasuringEachNewLabel_CompletesWithTheDefaultLimitsOfTheScripts(string measure)
    {
        Assert.Equal("true 2000", RunScript("<svg id=s width=800 height=600></svg>", $$"""
            let sum = 0;
            for (let i = 0; i < 2000; i++) {
                const text = document.createElementNS('http://www.w3.org/2000/svg', 'text');
                text.setAttribute('x', i);
                text.setAttribute('y', 50);
                text.textContent = 'label ' + i;
                s.appendChild(text);
                sum += text.{{measure}};
            }

            return (sum > 0) + ' ' + s.childElementCount
            """));
    }

    /// <summary>Runs the body of a function in a script of the document, and returns its result, or the exception, as text.</summary>
    private string RunScript(string html, string body)
    {
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = new Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngine() });
        var document = context.Navigate(_ => $"<!DOCTYPE html>{html}<p id=log></p><script>const s = document.getElementById('s'), p = document.getElementById('p'); try {{ log.textContent = (() => {{ {body} }})() }} catch (e) {{ log.textContent = e }}</script>");
        _contexts.EventLoop.RunUntilIdle();
        return document.GetElementById("log")!.TextContent!;
    }

    [Fact(DisableParallelization = true)]
    public void Text_ShapeInsideWordThatDoesNotFit_DoesNotReadTheEdgesAtEachPosition()
    {
        // A column of 10,000 positions with 40,000 edges, in 64 shapes: no position holds the word
        const int Edges = 20_000;
        var data = "M5 0" + string.Concat(Enumerable.Range(1, Edges).Select(i => string.Create(CultureInfo.InvariantCulture, $"L{5 + (i % 2 * 0.1)} {i * 10_000d / Edges:0.#}")))
            + "L0 10000" + string.Concat(Enumerable.Range(1, Edges).Select(i => string.Create(CultureInfo.InvariantCulture, $"L{i % 2 * 0.1:0.#} {(Edges - i) * 10_000d / Edges:0.#}")));
        var document = Parse("<svg><path id=r d='" + data + "' /><text id=t style='font: 100px Ahem; shape-inside: " + string.Concat(Enumerable.Repeat("url(#r) ", 64)) + "'>MMM</text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        var box = CpuTimeBudget.Run("Laying out a word that does not fit in shapes of many edges", TimeSpan.FromSeconds(10), () => text.GetBBox());
        Assert.Equal(0, box.Width);
    }

    [Theory]
    [InlineData("M0 0H100V200H0Z", 0, 0)]

    // The word fits below the notch
    [InlineData("M0 0H40V50H60V0H100V200H0Z M40 0H60V50H40Z", 0, 0)]
    [InlineData("M0 0H40V50H60V0H100V200H0Z", 0, 50)]

    // Two adjacent contours: their shared edge does not break the line
    [InlineData("M0 0H50V200H0Z M50 0H100V200H50Z", 0, 0)]
    [InlineData("M50 0H100V200H50Z M0 0H50V200H0Z", 0, 0)]
    [InlineData("M0 0H50V200H0Z M50 0V200H100V0Z", 0, 0)]
    public void Text_ShapeInsideContours(string data, double x, double y)
    {
        var document = Parse("<svg><path id=r d='" + data + "' /><text id=t style='font: 20px Ahem; shape-inside: url(#r)'>MMMM</text></svg>");
        var box = Get<SvgTextContentElement>(document, "t").GetBBox();
        Assert.Equal((x, y, 80d, 20d), (box.X, box.Y, box.Width, box.Height));
    }

    [Fact]
    public void Text_DeeplyNestedTextContentElements()
    {
        var document = Parse("<svg><text id=t x=10 y=20 style='font: 10px Ahem'>a<tspan id=s textLength=40 lengthAdjust=spacingAndGlyphs></tspan>b</text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        var tspan = Get<SvgTextContentElement>(document, "s");
        Node parent = tspan;
        for (var i = 0; i < 10_000; i++)
        {
            parent = parent.AppendChild(document.CreateElementNS("http://www.w3.org/2000/svg", "tspan"));
        }

        parent.AppendChild(document.CreateTextNode("cd"));

        // A small stack: the text content elements are not walked with one stack frame per level of the tree
        var count = 0;
        var length = 0f;
        var x = 0d;
        var thread = new Thread(() =>
        {
            count = text.GetNumberOfChars();
            length = tspan.GetComputedTextLength();
            x = text.GetStartPositionOfChar(3).X;
        }, 256 * 1024);
        thread.Start();
        thread.Join();

        // "cd" is stretched to the textLength of the outer tspan, and "b" moves after it
        Assert.Equal(4, count);
        Assert.Equal(40, length);
        Assert.Equal(60, x);
    }

    [Fact]
    public void Text_OnPath()
    {
        var document = Parse("<svg><path id=p d='M 10 10 L 110 10 L 110 110'/><text style='font: 10px Ahem'><textPath id=t href='#p' startOffset=95>abc</textPath></text></svg>");
        var textPath = Get<SvgTextContentElement>(document, "t");
        // The middle of "a" is at the distance 100 (110, 10), the middle of "b" at 110 (110, 20) on the vertical segment
        Assert.Equal(105, textPath.GetStartPositionOfChar(0).X, 6);
        Assert.Equal(0, textPath.GetRotationOfChar(0));
        Assert.Equal(90, textPath.GetRotationOfChar(1), 6);
        Assert.Equal(110, textPath.GetStartPositionOfChar(1).X, 6);
        Assert.Equal(15, textPath.GetStartPositionOfChar(1).Y, 6);
    }

    [Fact]
    public void Text_OnPathOnTheRightSide()
    {
        // side="right": the text is placed on the path reversed (from its end point), startOffset measured along it, and the
        // characters are rotated by 180 degrees
        var document = Parse("<svg><path id=p d='M 10 10 L 110 10'/><text style='font: 10px Ahem'><textPath id=t href='#p' side=right startOffset=20>ab</textPath></text></svg>");
        var textPath = Get<SvgTextContentElement>(document, "t");
        Assert.Equal(90, textPath.GetStartPositionOfChar(0).X, 6);
        Assert.Equal(80, textPath.GetStartPositionOfChar(1).X, 6);
        Assert.Equal(180, Math.Abs(textPath.GetRotationOfChar(0)), 6);
    }

    [Fact]
    public void Text_BidiReordering()
    {
        // "cd" is in a right-to-left override: it is displayed as "dc" between "ab" and "e" (the control codes are addressable
        // characters without advance); the position of a character of a right-to-left run is its right edge
        var document = Parse("<svg><text id=t x=100 y=50 style='font: 20px Ahem'>ab&#x202E;cd&#x202C;e</text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        Assert.Equal(7, text.GetNumberOfChars());
        Assert.Equal(100, text.GetStartPositionOfChar(0).X);
        Assert.Equal(120, text.GetStartPositionOfChar(1).X);
        Assert.Equal(180, text.GetStartPositionOfChar(3).X);
        Assert.Equal(160, text.GetEndPositionOfChar(3).X);
        Assert.Equal(160, text.GetStartPositionOfChar(4).X);
        Assert.Equal(140, text.GetEndPositionOfChar(4).X);
        Assert.Equal(180, text.GetStartPositionOfChar(6).X);
        Assert.Equal(4, text.GetCharNumAtPosition(new DomPointInit { X = 145, Y = 45 }));
    }

    [Theory]
    [InlineData("", "start", 60)]
    [InlineData("", "end", 100)]
    [InlineData("unicode-bidi: bidi-override", "start", 100)]
    [InlineData("unicode-bidi: bidi-override", "middle", 120)]
    public void Text_RightToLeftParagraph(string style, string anchor, double expectedX)
    {
        // The start of a right-to-left paragraph is its right edge; its left-to-right letters progress to the right, unless
        // their direction is overridden
        var document = Parse($"<svg><text id=t x=100 y=50 direction=rtl text-anchor={anchor} style='font: 20px Ahem; {style}'>ab</text></svg>");
        Assert.Equal(expectedX, Get<SvgTextContentElement>(document, "t").GetStartPositionOfChar(0).X);
    }

    [Fact]
    public void Text_UnicodeBidiOfTextContentElement()
    {
        var document = Parse("<svg><text id=t x=100 y=50 style='font: 20px Ahem'>a<tspan style='unicode-bidi: bidi-override; direction: rtl'>bc</tspan>d</text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        Assert.Equal(160, text.GetStartPositionOfChar(1).X);
        Assert.Equal(140, text.GetStartPositionOfChar(2).X);
        Assert.Equal(160, text.GetStartPositionOfChar(3).X);
    }

    [Theory]
    [InlineData("start", 100, 100)]
    [InlineData("middle", 70, 80)]
    [InlineData("end", 40, 60)]
    public void Text_InlineSizeWrapsTheLines(string anchor, double expectedSecondLineX, double expectedThirdLineX)
    {
        // "aaa", "bbb" and "cc" are on three lines of 30px (the spaces at the ends of the lines hang), each anchored at x; the
        // positioning attributes other than the first x and y are ignored
        var document = Parse($"<svg><text id=t x=100 y=50 text-anchor={anchor} style='font: 20px/30px Ahem; inline-size: 100px'>aaa <tspan x=0 dy=7>bbb</tspan> cc</text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        Assert.Equal(10, text.GetNumberOfChars());
        Assert.Equal(50, text.GetStartPositionOfChar(0).Y);
        Assert.Equal(expectedSecondLineX, text.GetStartPositionOfChar(4).X);
        Assert.Equal(80, text.GetStartPositionOfChar(4).Y);
        Assert.Equal(expectedThirdLineX, text.GetStartPositionOfChar(8).X);
        Assert.Equal(110, text.GetStartPositionOfChar(8).Y);
    }

    [Fact]
    public void Text_InlineSizeLineBoxes()
    {
        // The second line is as tall as its tallest inline box (40px of line height for the 40px text: 32px above the baseline)
        var document = Parse("<svg><text id=t x=10 y=50 style='font: 20px/1 Ahem; inline-size: 100px'>aaaa <tspan style='font-size: 40px'>b</tspan> cccc</text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        Assert.Equal(50 + 4 + 32, text.GetStartPositionOfChar(5).Y);
        Assert.Equal(50 + 4 + 40 + 16, text.GetStartPositionOfChar(7).Y);
    }

    [Fact]
    public void Text_InlineSizeInVerticalText()
    {
        // The lines of vertical-rl are stacked to the left; the forced line breaks of the preserved line feeds break the lines
        var document = Parse("<svg><text id=t x=100 y=50 style='font: 20px/30px Ahem; writing-mode: vertical-rl; inline-size: 100px'>aaa bbb</text><text id=u x=100 y=50 style='font: 20px/30px Ahem; inline-size: 500px; white-space: pre'>ab\ncd</text></svg>");
        var vertical = Get<SvgTextContentElement>(document, "t");
        Assert.Equal((100d, 50d), (vertical.GetStartPositionOfChar(0).X, vertical.GetStartPositionOfChar(0).Y));
        Assert.Equal((70d, 50d), (vertical.GetStartPositionOfChar(4).X, vertical.GetStartPositionOfChar(4).Y));

        var preformatted = Get<SvgTextContentElement>(document, "u");
        Assert.Equal((100d, 80d), (preformatted.GetStartPositionOfChar(3).X, preformatted.GetStartPositionOfChar(3).Y));
    }

    [Theory]
    [InlineData("start", 10, 10, 10)]
    [InlineData("center", 30, 20, 40)]
    [InlineData("end", 50, 30, 70)]
    public void Text_ShapeInsideWrapsTheLinesInTheShape(string align, double expectedFirstLineX, double expectedSecondLineX, double expectedThirdLineX)
    {
        // "aaa", "bbbb" and "cc" are on three lines of 30px stacked from the top of the rectangle (21px above the baseline),
        // each aligned in the rectangle by text-align; the x and y attributes are ignored
        var document = Parse($"<svg><rect id=r x=10 y=20 width=100 height=100 /><text id=t x=500 y=500 style='font: 20px/30px Ahem; shape-inside: url(#r); text-align: {align}'>aaa bbbb cc</text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        Assert.Equal((expectedFirstLineX, 41d), (text.GetStartPositionOfChar(0).X, text.GetStartPositionOfChar(0).Y));
        Assert.Equal((expectedSecondLineX, 71d), (text.GetStartPositionOfChar(4).X, text.GetStartPositionOfChar(4).Y));
        Assert.Equal((expectedThirdLineX, 101d), (text.GetStartPositionOfChar(9).X, text.GetStartPositionOfChar(9).Y));
    }

    [Fact]
    public void Text_ShapeInsideFlowsIntoTheNextShapeAroundTheSubtractedShapes()
    {
        // The first rectangle holds one line; the text overflows into the second one, where the subtracted rectangle breaks the
        // first line into two segments; "eeeeeeee" does not fit in the shapes and is not rendered
        var document = Parse("""
            <svg>
              <rect id=a x=0 y=0 width=100 height=30 /><rect id=b x=200 y=0 width=100 height=60 /><rect id=hole x=240 y=0 width=20 height=30 />
              <text id=t style='font: 20px/30px Ahem; shape-inside: url(#a) url(#b); shape-subtract: url(#hole)'>aaaa bb cc dddd eeeeeeee</text>
            </svg>
            """);
        var text = Get<SvgTextContentElement>(document, "t");
        Assert.Equal((0d, 21d), (text.GetStartPositionOfChar(0).X, text.GetStartPositionOfChar(0).Y));
        Assert.Equal((200d, 21d), (text.GetStartPositionOfChar(5).X, text.GetStartPositionOfChar(5).Y));
        Assert.Equal((260d, 21d), (text.GetStartPositionOfChar(8).X, text.GetStartPositionOfChar(8).Y));
        Assert.Equal((200d, 51d), (text.GetStartPositionOfChar(11).X, text.GetStartPositionOfChar(11).Y));
        Assert.Equal(55, Get<SvgGraphicsElement>(document, "t").GetBBox().Height + Get<SvgGraphicsElement>(document, "t").GetBBox().Y);
    }

    [Fact]
    public void Text_ShapeInsidePaddingMarginAndJustification()
    {
        // The padding insets the polygon of the viewport (300x150) to [20, 280], the margin of the subtracted rectangle expands it to x=20; the
        // first line is justified: its space is widened so that the second "aa" ends at the end of the segment. The long word
        // fits nowhere, so it and the text after it are not rendered
        var document = Parse("""
            <svg>
              <rect id=hole x=0 y=0 width=10 height=200 style='shape-margin: 10px' />
              <text id=t style='font: 20px/30px Ahem; shape-inside: polygon(0 0, 100% 0, 100% 100%, 0 100%); shape-padding: 20px; shape-subtract: url(#hole); text-align: justify'>aa aa aaaaaaaaaaaaaaaaaa b</text>
              <text id=c style='font: 20px/30px Ahem; shape-inside: circle(50px at 100px 100px)'>aa</text>
            </svg>
            """);
        var text = Get<SvgTextContentElement>(document, "t");
        Assert.Equal((20d, 41d), (text.GetStartPositionOfChar(0).X, text.GetStartPositionOfChar(0).Y));
        Assert.Equal((240d, 41d), (text.GetStartPositionOfChar(3).X, text.GetStartPositionOfChar(3).Y));
        Assert.Equal(45, Get<SvgGraphicsElement>(document, "t").GetBBox().Height + Get<SvgGraphicsElement>(document, "t").GetBBox().Y, 6);

        // The circle: the first line box (40px wide, 30px tall) fits from y=54, where the chord at the middle of its top row
        // (y=54.5) is 41.5px wide, at the left end of that chord (the arcs of the circle are flattened into line segments)
        var circle = Get<SvgTextContentElement>(document, "c").GetStartPositionOfChar(0);
        Assert.Equal(75, circle.Y);
        Assert.Equal(100 - Math.Sqrt((50 * 50) - (45.5 * 45.5)), circle.X, 0.2);
    }

    [Fact(DisableParallelization = true)]
    public void Text_ShapeInsideAndShapeSubtract_TheNumberOfShapesIsLimited()
    {
        // The values have at most 1,000 shapes (the longer lists are invalid), of which the first 64 are used: the hole in 65th
        // position does not break the line
        var holes = string.Concat(Enumerable.Repeat("url(#hole) ", 1_000));
        var document = Parse($"""
            <svg>
              <rect id=r x=0 y=0 width=200 height=30 /><rect id=hole x=0 y=0 width=40 height=30 />
              <text id=t style='font: 20px/30px Ahem; shape-inside: {string.Concat(Enumerable.Repeat("url(#r) ", 1_000))}; shape-subtract: {holes}'>aa</text>
              <text id=u style='font: 20px/30px Ahem; shape-inside: url(#r); shape-subtract: {string.Concat(Enumerable.Repeat("url(#missing) ", 64))} url(#hole)'>aa</text>
            </svg>
            """);
        var start = CpuTimeBudget.Run("Laying out text in many shapes", TimeSpan.FromSeconds(2), () => Get<SvgTextContentElement>(document, "t").GetStartPositionOfChar(0));

        Assert.Equal((40d, 21d), (start.X, start.Y));
        Assert.Equal((0d, 21d), (Get<SvgTextContentElement>(document, "u").GetStartPositionOfChar(0).X, Get<SvgTextContentElement>(document, "u").GetStartPositionOfChar(0).Y));
    }

    [Fact]
    public void Path_ManyLargeCurves_FlattenedPointsAreLimited()
    {
        // Each arc of a huge radius is flattened to the largest number of points: the points of the whole path are limited
        var document = Parse("<svg><path id=p d='M 0 0" + string.Concat(Enumerable.Repeat(" a9e9 9e9 0 1 1 1 0", 5000)) + "' /></svg>");
        var path = Get<SvgGeometryElement>(document, "p");
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        path.IsPointInFill(new DomPointInit { X = 1000, Y = 5 });
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 128 * 1024 * 1024);
    }

    [Fact]
    public void Shapes_LengthAndPointInFillAndStroke()
    {
        var document = Parse("<svg><rect id=r x=10 y=10 width=100 height=50 stroke-width=10 stroke-dasharray=100 /><circle id=c cx=50 cy=50 r=10 /><polygon id=p points='0,0 100,0 0,100' fill-rule=evenodd /></svg>");
        var rect = Get<SvgGeometryElement>(document, "r");
        Assert.Equal(300, rect.GetTotalLength());
        var point = rect.GetPointAtLength(120);
        Assert.Equal((110d, 30d), (point.X, point.Y));
        Assert.True(rect.IsPointInFill(new DomPointInit { X = 50, Y = 30 }));
        Assert.True(rect.IsPointInFill(new DomPointInit { X = 10, Y = 10 }));
        Assert.False(rect.IsPointInFill(new DomPointInit { X = 5, Y = 30 }));
        Assert.True(rect.IsPointInStroke(new DomPointInit { X = 50, Y = 7 }));

        // The dash pattern: the top edge is a dash, the right edge is in a gap
        Assert.False(rect.IsPointInStroke(new DomPointInit { X = 112, Y = 35 }));
        Assert.False(rect.IsPointInStroke(new DomPointInit { X = 50, Y = 30 }));

        var circle = Get<SvgGeometryElement>(document, "c");
        Assert.Equal(2 * Math.PI * 10, circle.GetTotalLength(), 3);
        Assert.True(circle.IsPointInFill(new DomPointInit { X = 55, Y = 55 }));
        Assert.False(circle.IsPointInFill(new DomPointInit { X = 59, Y = 59 }));

        var polygon = Get<SvgGeometryElement>(document, "p");
        Assert.True(polygon.IsPointInFill(new DomPointInit { X = 10, Y = 10 }));
        Assert.False(polygon.IsPointInFill(new DomPointInit { X = 60, Y = 60 }));
    }

    [Fact(Timeout = 60_000)]
    public async Task Shapes_PointInStroke_TinyDashesAreSolid()
    {
        await Task.Yield();

        // A dash too short for the length of the path (here scaled down by a large pathLength) gives too many dashes: the stroke
        // is not dashed, as in Chromium. The last line has few dashes: the point is in a dash.
        var document = Parse("<svg><line id=a x2=1000 stroke-width=10 stroke-dasharray=0.00001 pathLength=1e30 /><line id=b x2=1000 stroke-width=10 stroke-dasharray=1 pathLength=1e30 /><line id=c x2=1000 stroke-width=10 stroke-dasharray=100 pathLength=10000 /></svg>");
        foreach (var id in new[] { "a", "b", "c" })
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            var line = Get<SvgGeometryElement>(document, id);
            Assert.True(line.IsPointInStroke(new DomPointInit { X = 500.5, Y = 3 }));
            Assert.False(line.IsPointInStroke(new DomPointInit { X = 500.5, Y = 6 }));
        }
    }

    [Fact]
    public void Ctm_TransformsAndViewBox()
    {
        var document = Parse("<div style='padding: 10px 20px'><svg id=s width=200 height=100 viewBox='0 0 100 50' style='display: block'><g transform='translate(5 6)'><rect id=r transform='scale(2)' width=10 height=10 /></g></svg></div>");
        var rect = Get<SvgGraphicsElement>(document, "r");
        var ctm = rect.GetCtm()!;
        Assert.Equal((4d, 0d, 0d, 4d, 10d, 12d), (ctm.A, ctm.B, ctm.C, ctm.D, ctm.E, ctm.F));
        var screen = rect.GetScreenCtm()!;
        Assert.Equal((4d, 30d, 22d), (screen.A, screen.E, screen.F));

        var rects = rect.GetBoundingClientRect();
        Assert.Equal((30d, 22d, 40d, 40d), (rects.X, rects.Y, rects.Width, rects.Height));
    }

    [Fact]
    public void ForeignObject_LaidOutInUserSpace()
    {
        var document = Parse("<svg viewBox='0 0 150 75' width=300 height=150 style='display: block'><foreignObject x=10 y=20 width=50 height=40><div id=d style='height: 10px'></div></foreignObject></svg>");
        var div = Get<HtmlElement>(document, "d");
        var rect = div.GetBoundingClientRect();

        // The viewBox scales the user space by 2
        Assert.Equal((20d, 40d, 100d, 20d), (rect.X, rect.Y, rect.Width, rect.Height));
        Assert.Same(div, document.ElementFromPoint(50, 50));
    }

    [Fact]
    public void HitTesting_ShapesTextAndUse()
    {
        var document = Parse("<svg width=400 height=200 style='display: block'><defs><circle id=dc r=10 /></defs><rect id=r x=10 y=10 width=50 height=50 fill=none stroke=black stroke-width=4 /><circle id=c cx=100 cy=50 r=20 />"
            + "<text id=t x=200 y=50 style='font: 20px Ahem'>a<tspan id=s>b</tspan></text><use id=u href='#dc' x=300 y=50 /></svg>");
        Assert.Same(document.GetElementById("r"), document.ElementFromPoint(11, 30));
        Assert.Equal("svg", document.ElementFromPoint(35, 35)!.LocalName);
        Assert.Same(document.GetElementById("c"), document.ElementFromPoint(100, 65));
        Assert.Equal("svg", document.ElementFromPoint(117, 67)!.LocalName);
        Assert.Same(document.GetElementById("t"), document.ElementFromPoint(205, 45));
        Assert.Same(document.GetElementById("s"), document.ElementFromPoint(225, 45));
        Assert.Same(document.GetElementById("u"), document.ElementFromPoint(305, 50));
    }

    [Fact]
    public void HitTesting_UseReferenceCycleThroughGroups()
    {
        // a contains u2, whose target u1 references a
        var document = Parse("<svg id=s width=200 height=200 style='display: block'><g id=a><rect id=r width=20 height=20 /><use id=u2 href='#u1' /></g><use id=u1 href='#a' x=50 /></svg>");
        Assert.Same(document.GetElementById("s"), document.ElementFromPoint(190, 190));
        Assert.Same(document.GetElementById("r"), document.ElementFromPoint(5, 5));
        Assert.Same(document.GetElementById("u1"), document.ElementFromPoint(55, 5));
    }

    [Fact(Timeout = 60_000)]
    public async Task HitTesting_ElementsTestedByAUseFanOutAreLimited()
    {
        await Task.Yield();

        // Each group references the previous one 10 times: a point that misses the rect would test its 10^8 instances
        var groups = "<g id=g0><rect width=10 height=10 /></g>" + string.Concat(Enumerable.Range(1, 8).Select(i =>
            string.Create(CultureInfo.InvariantCulture, $"<g id=g{i}>") + string.Concat(Enumerable.Repeat(string.Create(CultureInfo.InvariantCulture, $"<use href='#g{i - 1}' />"), 10)) + "</g>"));
        var document = Parse("<svg id=s width=200 height=200 style='display: block'><defs>" + groups + "</defs><use id=u href='#g8' /></svg>");
        Assert.Equal("s", document.ElementFromPoint(150, 150)!.Id);
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.Equal("u", document.ElementFromPoint(5, 5)!.Id);
    }

    [Fact]
    public void HitTesting_DeeplyNestedGroups()
    {
        var document = Parse("<svg id=s width=200 height=200 style='display: block'></svg>");
        var parent = document.GetElementById("s")!;
        for (var i = 0; i < 5000; i++)
        {
            parent = (Element)parent.AppendChild(document.CreateElementNS("http://www.w3.org/2000/svg", "g"));
        }

        Assert.Same(document.GetElementById("s"), document.ElementFromPoint(5, 5));
    }

    [Fact]
    public void SvgDocument_HitTestingAndCtm()
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, Viewport = new ViewportOptions { Width = 800, Height = 600 } });
        var document = context.Navigate("https://example.com/test.svg", _ => new DocumentResource("<svg xmlns='http://www.w3.org/2000/svg' width='600' height='600' viewBox='0 0 36 36'><circle id='c' cx='6' cy='10' r='5' stroke='blue' stroke-width='1' fill='none'/></svg>") { Headers = [new("Content-Type", "image/svg+xml")] });
        _contexts.EventLoop.RunUntilIdle();
        Assert.IsType<SvgSvgElement>(document.DocumentElement);
        var circle = Get<SvgGraphicsElement>(document, "c");
        Assert.Equal(600 / 36d, circle.GetScreenCtm()!.A, 6);
        Assert.Same(circle, document.ElementFromPoint(11 * 600 / 36d, 10 * 600 / 36d));
    }

    [Fact]
    public void ForeignObject_NestedOutermostSvgWithTransform()
    {
        var document = Parse("<svg width=300 height=300 style='display: block'><foreignObject width=100 height=100><svg id=s width=100 height=100 style='padding-right: 12px; transform: rotate(180deg)'><circle cx=50 r=44 /></svg></foreignObject></svg>");
        var svg = Get<SvgGraphicsElement>(document, "s");
        var ctm = svg.GetScreenCtm()!;
        Assert.Equal((-1d, 0d, 0d, -1d, 112d, 100d), (ctm.A, ctm.B, ctm.C, ctm.D, ctm.E, ctm.F));
    }

    [Fact]
    public void SvgLength_RelativeUnitsUseTheElement()
    {
        var document = Parse("<svg width=400 height=200><rect id=r x='10%' y='50%' width='2em' style='font-size: 20px' /></svg>");
        var rect = Get<SvgRectElement>(document, "r");
        Assert.Equal(40, rect.X.BaseVal.Value);
        Assert.Equal(100, rect.Y.BaseVal.Value);
        Assert.Equal(40, rect.Width.BaseVal.Value);
    }

    [Fact]
    public void SvgLength_DeeplyNestedSvgElementsWithoutViewBox()
    {
        var document = Parse("<svg id=root width=400 height=200></svg>");
        Node parent = Get<SvgSvgElement>(document, "root");
        for (var i = 0; i < 10_000; i++)
        {
            parent = parent.AppendChild(document.CreateElementNS("http://www.w3.org/2000/svg", "svg"));
        }

        var innermost = (Element)parent;
        innermost.SetAttribute("width", "50%");
        innermost.SetAttribute("height", "25%");
        var rect = (SvgRectElement)innermost.AppendChild(document.CreateElementNS("http://www.w3.org/2000/svg", "rect"));
        rect.SetAttribute("x", "10%");
        rect.SetAttribute("y", "50%");

        // A small stack: the sizes of the nested svg elements are not resolved with stack frames for each level of the tree
        var x = 0f;
        var y = 0f;
        var thread = new Thread(() =>
        {
            x = rect.X.BaseVal.Value;
            y = rect.Y.BaseVal.Value;
        }, 256 * 1024);
        thread.Start();
        thread.Join();

        // The innermost svg element is 200x50: 50% and 25% of the size of the outermost one, inherited by the other ones
        Assert.Equal(20, x);
        Assert.Equal(25, y);
    }

    [Fact]
    public void SvgLength_SubstitutionFunctionOfAPresentationAttribute()
    {
        var document = Parse("<style>:root { --w: 100px }</style><svg width=400 height=200><rect id=r width='var(--w)' height=50 /></svg>");
        var rect = Get<SvgRectElement>(document, "r");
        var width = rect.Width.BaseVal;

        // https://github.com/w3c/svgwg/issues/1038: the value of a substitution is not resolved
        Assert.Equal(SvgLength.SvgLengthTypeUnknown, width.UnitType);
        Assert.Equal(0, width.Value);
        Assert.Equal(0, width.ValueInSpecifiedUnits);
        Assert.Equal("var(--w)", width.ValueAsString);
        Assert.Equal("var(--w)", rect.GetAttribute("width"));

        // The substitution is rendered: the rectangle is 100px wide
        Assert.Equal(100, rect.GetBoundingClientRect().Width);

        // Setting the value in user units replaces the substitution
        width.Value = 120;
        Assert.Equal(SvgLength.SvgLengthTypeNumber, width.UnitType);
        Assert.Equal("120", rect.GetAttribute("width"));

        // The value of a substitution is 0: it is converted to 0
        width.ValueAsString = " var(--w) ";
        Assert.Equal("var(--w)", width.ValueAsString);
        width.ConvertToSpecifiedUnits(SvgLength.SvgLengthTypeCm);
        Assert.Equal("0cm", width.ValueAsString);
        Assert.Throws<DomException>(() => width.ValueAsString = "my-var(--w)");

        // A standalone length does not accept a substitution
        var standalone = rect.OwnerSvgElement!.CreateSvgLength();
        Assert.Throws<DomException>(() => standalone.ValueAsString = "var(--w)");
    }

    [Fact]
    public void SvgLength_PercentageOfADetachedLength()
    {
        var document = Parse("<svg id=s width=400 height=200></svg>");
        var length = Get<SvgSvgElement>(document, "s").CreateSvgLength();
        length.ValueAsString = "2px";
        length.ConvertToSpecifiedUnits(SvgLength.SvgLengthTypePercentage);

        // https://svgwg.org/svg2-draft/types.html#__svg__SVGLength__value: the percentages of a length without element are
        // relative to a viewport size of 100
        Assert.Equal("2%", length.ValueAsString);
        Assert.Equal(2, length.Value);
    }

    [Fact]
    public void IntersectionList_PaintedGeometry()
    {
        var document = Parse("<svg id=s width=400 height=200><rect id=a width=50 height=50 /><circle id=b cx=100 cy=100 r=10 /><path id=c d='M 0 100 L 100 200' fill=none stroke=black /></svg>");
        var svg = Get<SvgSvgElement>(document, "s");
        var rect = svg.CreateSvgRect();
        rect.X = 40;
        rect.Y = 40;
        rect.Width = 55;
        rect.Height = 55;
        var list = svg.GetIntersectionList(rect, referenceElement: null);
        Assert.Equal(["a", "b"], list.OfType<Element>().Select(e => e.Id));
        Assert.True(svg.CheckEnclosure(Get<SvgElement>(document, "a"), new DomRect(-1, -1, 60, 60)));
    }

    [Theory]
    [InlineData("<switch id=sw><rect id=a width=10 height=10 /><rect id=b x=60 width=10 height=10 /></switch>", "a", "b")]
    [InlineData("<switch id=sw><rect id=b x=60 width=10 height=10 systemLanguage='x-none' /><rect id=a width=10 height=10 /></switch>", "a", "b")]
    [InlineData("<switch id=sw><rect id=b x=60 width=10 height=10 requiredExtensions='' /><rect id=a width=10 height=10 /></switch>", "a", "b")]
    [InlineData("<switch id=sw><title>t</title><desc>d</desc><rect id=a width=10 height=10 /><rect id=b x=60 width=10 height=10 /></switch>", "a", "b")]
    [InlineData("<switch id=sw><rect width=10 height=10 display=none /><rect id=a width=10 height=10 /><rect id=b x=60 width=10 height=10 /></switch>", "a", "b")]
    [InlineData("<switch id=sw><switch><rect width=10 height=10 systemLanguage='x-none' /><rect id=a width=10 height=10 /></switch><g><rect id=b x=60 width=10 height=10 /></g></switch>", "a", "b")]
    [InlineData("<g id=sw><rect id=a width=10 height=10 /><rect id=b x=60 width=10 height=10 systemLanguage='x-none' /></g>", "a", "b")]
    [InlineData("<g id=sw><rect id=a width=10 height=10 /><g systemLanguage='x-none'><rect id=b x=60 width=10 height=10 /></g></g>", "a", "b")]
    public void ConditionalProcessing_QueriesAndHitTestingFollowTheRenderedElements(string content, string rendered, string notRendered)
    {
        var document = Parse("<svg id=s width=100 height=30 style='display: block'>" + content + "</svg>");
        var svg = Get<SvgSvgElement>(document, "s");
        var all = new DomRect(0, 0, 100, 30);
        Assert.Equal([rendered], svg.GetIntersectionList(all, referenceElement: null).OfType<Element>().Select(e => e.Id));
        Assert.Equal([rendered], svg.GetEnclosureList(all, referenceElement: null).OfType<Element>().Select(e => e.Id));
        Assert.True(svg.CheckIntersection(Get<SvgElement>(document, rendered), all));
        Assert.True(svg.CheckEnclosure(Get<SvgElement>(document, rendered), all));
        Assert.False(svg.CheckIntersection(Get<SvgElement>(document, notRendered), all));
        Assert.False(svg.CheckEnclosure(Get<SvgElement>(document, notRendered), all));

        // The container is tested with its rendered element only
        var container = Get<SvgElement>(document, "sw");
        Assert.True(svg.CheckEnclosure(container, new DomRect(-1, -1, 12, 12)));
        Assert.False(svg.CheckIntersection(container, new DomRect(61, 1, 2, 2)));

        Assert.Same(document.GetElementById(rendered), document.ElementFromPoint(5, 5));
        Assert.Same(svg, document.ElementFromPoint(65, 5));
    }

    [Theory]
    [InlineData("systemLanguage", "x-none")]
    [InlineData("requiredExtensions", "")]
    public void ConditionalProcessing_OutermostSvgElementThatIsNotRenderedHasNoBox(string name, string value)
    {
        var document = Parse("<style>body { margin: 0 }</style><svg id=s width=60 height=40 style='display: block'><circle id=c cx=20 cy=20 r=15 /><foreignObject width=20 height=20><div id=f>a</div></foreignObject></svg><p id=p style='margin: 0'>b</p>");
        var svg = Get<SvgSvgElement>(document, "s");
        var all = new DomRect(0, 0, 100, 100);
        AssertRendered();

        svg.SetAttribute(name, value);
        Assert.Equal(["p", "", ""], document.ElementsFromPoint(20, 1).Select(e => e.Id));
        Assert.Empty(svg.GetClientRects());
        Assert.Empty(document.GetElementById("c")!.GetClientRects());
        Assert.Empty(document.GetElementById("f")!.GetClientRects());
        Assert.Equal(0, document.GetElementById("p")!.GetBoundingClientRect().Y);
        Assert.Empty(svg.GetIntersectionList(all, referenceElement: null));

        svg.RemoveAttribute(name);
        AssertRendered();

        void AssertRendered()
        {
            Assert.Same(document.GetElementById("c"), document.ElementFromPoint(30, 25));
            Assert.Equal(60, svg.GetBoundingClientRect().Width);
            Assert.Equal(30, document.GetElementById("c")!.GetBoundingClientRect().Width);
            Assert.Single(document.GetElementById("f")!.GetClientRects());
            Assert.Equal(40, document.GetElementById("p")!.GetBoundingClientRect().Y);
            Assert.Equal(2, svg.GetIntersectionList(all, referenceElement: null).Count);
        }
    }

    [Fact]
    public void ConditionalProcessing_RootElementOfADocumentIsRendered()
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = new FakeTimeProvider() });
        var document = context.Navigate("https://example.com/test.svg", _ => new DocumentResource("<svg xmlns='http://www.w3.org/2000/svg' width='60' height='40' systemLanguage='x-none'><circle id='c' cx='20' cy='20' r='15'/></svg>") { Headers = [new("Content-Type", "image/svg+xml")] });
        Assert.Same(document.GetElementById("c"), document.ElementFromPoint(20, 20));
        Assert.Equal(30, document.GetElementById("c")!.GetBoundingClientRect().Width);
        Assert.Single(((SvgSvgElement)document.DocumentElement!).GetIntersectionList(new DomRect(0, 0, 100, 100), referenceElement: null));
    }

    [Fact]
    public void ConditionalProcessing_HitTestingOfASwitchInAUseElement()
    {
        var document = Parse("<svg width=100 height=30 style='display: block'><defs><switch id=d><rect width=10 height=10 systemLanguage='x-none' /><rect x=20 width=10 height=10 /><rect x=40 width=10 height=10 /></switch></defs><use id=u href='#d' /></svg>");
        Assert.Equal("svg", document.ElementFromPoint(5, 5)!.LocalName);
        Assert.Same(document.GetElementById("u"), document.ElementFromPoint(25, 5));
        Assert.Equal("svg", document.ElementFromPoint(45, 5)!.LocalName);
    }

    [Theory]
    [InlineData("AppendItem")]
    [InlineData("InsertItemBefore")]
    [InlineData("ReplaceItem")]
    [InlineData("Initialize")]
    public void Lists_InsertedItemOfAnotherListHasTheCurrentValueOfItsAttribute(string method)
    {
        var document = Parse("<svg><text id=a x=1 rotate=1 transform='rotate(10)'>a</text><text id=b x=100 rotate=100 transform='scale(100)'>b</text><polyline id=c points='1,2' /><polyline id=d points='100,100' /><rect id=r width=1 /></svg>");
        var source = Get<SvgTextElement>(document, "a");
        var target = Get<SvgTextElement>(document, "b");
        var transform = source.Transform.BaseVal[0];
        var number = source.Rotate.BaseVal[0];
        var length = source.X.BaseVal[0];
        var point = Get<SvgPolylineElement>(document, "c").Points[0];
        var width = Get<SvgRectElement>(document, "r").Width.BaseVal;
        Assert.Equal((10f, 1f, 1f, 1d, 1f), (transform.Angle, number.Value, length.Value, point.X, width.Value));

        source.SetAttribute("transform", "rotate(30 4 5)");
        source.SetAttribute("rotate", "7");
        source.SetAttribute("x", "8");
        document.GetElementById("c")!.SetAttribute("points", "9,10");
        document.GetElementById("r")!.SetAttribute("width", "11");

        var insertedTransform = Insert(target.Transform.BaseVal, transform);
        Assert.NotSame(transform, insertedTransform);
        Assert.Equal((SvgTransform.SvgTransformRotate, 30f), (insertedTransform.Type, insertedTransform.Angle));
        Assert.Contains("rotate(30 4 5)", target.GetAttribute("transform")!, StringComparison.Ordinal);
        Assert.Equal(7, Insert(target.Rotate.BaseVal, number).Value);
        Assert.Equal(8, Insert(target.X.BaseVal, length).Value);
        var insertedPoint = Insert(Get<SvgPolylineElement>(document, "d").Points, point);
        Assert.Equal((9d, 10d), (insertedPoint.X, insertedPoint.Y));
        Assert.Equal(11, Insert(target.X.BaseVal, width).Value);

        // The sources did not change
        Assert.Equal(("rotate(30 4 5)", "7", "8"), (source.GetAttribute("transform"), source.GetAttribute("rotate"), source.GetAttribute("x")));

        T Insert<T>(SvgListBase<T> list, T item)
            where T : notnull
            => method switch
            {
                "AppendItem" => list.AppendItem(item),
                "InsertItemBefore" => list.InsertItemBefore(item, 0),
                "ReplaceItem" => list.ReplaceItem(item, 0),
                _ => list.Initialize(item),
            };
    }

    [Fact]
    public void Lists_InsertedItemThatTheAttributeRemovedFromItsList()
    {
        var document = Parse("<svg><g id=a transform='translate(1 2) scale(3)' /><g id=b /></svg>");
        var removed = Get<SvgGElement>(document, "a").Transform.BaseVal[1];
        document.GetElementById("a")!.SetAttribute("transform", "translate(1 2)");

        // The item is not in a list anymore: it is inserted itself
        var target = Get<SvgGElement>(document, "b");
        Assert.Same(removed, target.Transform.BaseVal.AppendItem(removed));
        removed.SetScale(4, 4);
        Assert.Equal("scale(4 4)", target.GetAttribute("transform"));
        Assert.Equal("translate(1 2)", document.GetElementById("a")!.GetAttribute("transform"));
    }

    [Theory]
    [InlineData("1 2 30 40", 1, 2, 30, 40)]
    [InlineData("1 2 -30 40", 0, 0, 0, 0)]
    [InlineData("x", 0, 0, 0, 0)]
    [InlineData(null, 0, 0, 0, 0)]
    public void ViewBox_HeldRectangleFollowsTheAttribute(string? value, double x, double y, double width, double height)
    {
        (string Name, Func<DomRect, object> Read, object Expected)[] members =
        [
            ("X", r => r.X, x), ("Y", r => r.Y, y), ("Width", r => r.Width, width), ("Height", r => r.Height, height),
            ("Top", r => r.Top, y), ("Right", r => r.Right, x + width), ("Bottom", r => r.Bottom, y + height), ("Left", r => r.Left, x),
            ("ToJson", r => r.ToJson() is var json ? (json.X, json.Y, json.Width, json.Height) : default, (x, y, width, height)),
            ("structured clone", r => ((IStructuredSerializable)r).CloneForStructuredSerialization() is DomRect clone ? (clone.X, clone.Y, clone.Width, clone.Height) : default, (x, y, width, height)),
            ("base X", r => ((DomRectReadOnly)r).X, x), ("base Y", r => ((DomRectReadOnly)r).Y, y), ("base Width", r => ((DomRectReadOnly)r).Width, width), ("base Height", r => ((DomRectReadOnly)r).Height, height),
        ];
        foreach (var (name, read, expected) in members)
        {
            // Each member is the first one that is read after the change
            var document = Parse("<svg id=s viewBox='5 6 7 8' />");
            var viewBox = Get<SvgSvgElement>(document, "s").ViewBox;
            var (baseVal, animVal) = (viewBox.BaseVal, viewBox.AnimVal);
            if (value is null)
            {
                document.GetElementById("s")!.RemoveAttribute("viewBox");
            }
            else
            {
                document.GetElementById("s")!.SetAttribute("viewBox", value);
            }

            Assert.True(expected.Equals(read(baseVal)), name + " of baseVal");
            Assert.True(expected.Equals(read(animVal)), name + " of animVal");
            Assert.Throws<DomException>(() => animVal.X = 1);
        }
    }

    [Fact]
    public void Transform_HeldMatrixFollowsTheAttribute()
    {
        (string Name, Func<DomMatrix, object> Read, object Expected)[] members =
        [
            ("A", m => m.A, 2d), ("B", m => m.B, 0d), ("C", m => m.C, 0d), ("D", m => m.D, 3d), ("E", m => m.E, 4d), ("F", m => m.F, 5d),
            ("M11", m => m.M11, 2d), ("M22", m => m.M22, 3d), ("M41", m => m.M41, 4d), ("M42", m => m.M42, 5d),
            ("base A", m => ((DomMatrixReadOnly)m).A, 2d), ("base F", m => ((DomMatrixReadOnly)m).F, 5d), ("base M11", m => ((DomMatrixReadOnly)m).M11, 2d), ("base M42", m => ((DomMatrixReadOnly)m).M42, 5d),
            ("IsIdentity", m => m.IsIdentity, false), ("Is2D", m => m.Is2D, true), ("ToString", m => m.ToString(), "matrix(2, 0, 0, 3, 4, 5)"),
            ("ToJson", m => m.ToJson().E!, 4d), ("ToFloat32Array", m => m.ToFloat32Array()[12], 4f), ("ToFloat64Array", m => m.ToFloat64Array()[12], 4d),
            ("TransformPoint", m => m.TransformPoint(new DomPointInit { X = 1, Y = 1 }).X, 6d), ("Translate", m => m.Translate(1, 0).E, 6d), ("Multiply", m => m.Multiply().E, 4d),
            ("FlipX", m => m.FlipX().A, -2d), ("Inverse", m => m.Inverse().A, 0.5d), ("Elements", m => m.Elements[12], 4d),
            ("structured clone", m => ((DomMatrix)((IStructuredSerializable)m).CloneForStructuredSerialization()).E, 4d),
        ];
        foreach (var (name, read, expected) in members)
        {
            var document = Parse("<svg><g id=g transform='translate(0)' /></svg>");
            var transform = Get<SvgGElement>(document, "g").Transform;
            var (baseVal, animVal) = (transform.BaseVal[0].Matrix, transform.AnimVal[0].Matrix);
            document.GetElementById("g")!.SetAttribute("transform", "matrix(2 0 0 3 4 5)");
            Assert.True(expected.Equals(read(baseVal)), name + " of baseVal");
            Assert.True(expected.Equals(read(animVal)), name + " of animVal");
            Assert.Throws<DomException>(() => animVal.A = 1);
            Assert.Equal("matrix(2 0 0 3 4 5)", document.GetElementById("g")!.GetAttribute("transform"));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    public void Transform_HeldMatrixOfARemovedItemKeepsItsValue(string? value)
    {
        var document = Parse("<svg><g id=g transform='translate(7 8)' /></svg>");
        var group = Get<SvgGElement>(document, "g");
        var matrix = group.Transform.BaseVal[0].Matrix;
        if (value is null)
        {
            group.RemoveAttribute("transform");
        }
        else
        {
            group.SetAttribute("transform", value);
        }

        // The item is not in the list anymore: its changes do not change the attribute
        Assert.Equal((7d, 8d), (matrix.E, matrix.F));
        matrix.E = 9;
        Assert.Equal(value, group.GetAttribute("transform"));
    }

    [Fact]
    public void Points_HeldPointFollowsTheAttribute()
    {
        (string Name, Func<DomPoint, object> Read, object Expected)[] members =
        [
            ("X", p => p.X, 3d), ("Y", p => p.Y, 4d), ("base X", p => ((DomPointReadOnly)p).X, 3d), ("base Y", p => ((DomPointReadOnly)p).Y, 4d),
            ("ToJson", p => p.ToJson() is var json ? (json.X, json.Y) : default, (3d, 4d)), ("MatrixTransform", p => p.MatrixTransform(new DomMatrixInit { A = 2 }).X, 6d),
            ("structured clone", p => ((DomPoint)((IStructuredSerializable)p).CloneForStructuredSerialization()).X, 3d),
        ];
        foreach (var (name, read, expected) in members)
        {
            var document = Parse("<svg><polyline id=p points='1,2' /></svg>");
            var polyline = Get<SvgPolylineElement>(document, "p");
            var point = polyline.Points[0];
            polyline.SetAttribute("points", "3,4");
            Assert.True(expected.Equals(read(point)), name);
        }
    }

    [Fact]
    public void TransformList_ConsolidateOneItem()
    {
        var document = Parse("<svg><g id=g transform='translate(7 8)' /></svg>");
        var group = Get<SvgGElement>(document, "g");
        var item = group.Transform.BaseVal[0];
        var result = group.Transform.BaseVal.Consolidate()!;
        Assert.NotSame(item, result);
        Assert.Same(result, group.Transform.BaseVal[0]);
        Assert.Equal(SvgTransform.SvgTransformMatrix, result.Type);
        Assert.Equal("matrix(1 0 0 1 7 8)", group.GetAttribute("transform"));

        // The old item is not in the list anymore
        item.SetTranslate(1, 1);
        Assert.Equal("matrix(1 0 0 1 7 8)", group.GetAttribute("transform"));
        result.SetTranslate(2, 3);
        Assert.Equal("translate(2 3)", group.GetAttribute("transform"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("translate(7 8)")]
    [InlineData("translate(7 8) scale(2)")]
    public void TransformList_ConsolidateAReadOnlyList(string? value)
    {
        var document = Parse("<svg><g id=g /></svg>");
        var group = Get<SvgGElement>(document, "g");
        if (value is not null)
        {
            group.SetAttribute("transform", value);
        }

        Assert.Equal("NoModificationAllowedError", Assert.Throws<DomException>(() => group.Transform.AnimVal.Consolidate()).Name);
        Assert.Equal(value, group.GetAttribute("transform"));
        Assert.Equal(value is null, group.Transform.BaseVal.Consolidate() is null);
    }

    [Theory]
    [InlineData("<g id=t><rect width=5 height=5 /><symbol><rect x=10 y=10 width=40 height=40 /></symbol></g>", 5)]
    [InlineData("<g id=t><rect width=5 height=5 /><clipPath><rect x=10 y=10 width=40 height=40 /></clipPath></g>", 5)]
    [InlineData("<g id=t><rect width=5 height=5 /><symbol style='display: inline !important'><rect x=10 y=10 width=40 height=40 /></symbol></g>", 5)]
    [InlineData("<symbol id=s><rect width=40 height=40 /></symbol><g id=t><rect width=5 height=5 /><use href='#s' /></g>", 40)]
    public void GetBBox_NeverRenderedElements(string svg, double expectedSize)
    {
        var document = Parse("<svg width=200 height=200>" + svg + "</svg>");
        var box = Get<SvgGraphicsElement>(document, "t").GetBBox();
        Assert.Equal((0d, 0d, expectedSize, expectedSize), (box.X, box.Y, box.Width, box.Height));
    }

    [Theory]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(1000)]
    public void GetBBox_DeepContainers(int depth)
    {
        var document = Parse("<svg><g id=t></g></svg>");
        Element parent = Get<SvgGraphicsElement>(document, "t");
        for (var i = 0; i < depth; i++)
        {
            parent = (Element)parent.AppendChild(document.CreateElementNS("http://www.w3.org/2000/svg", "g"));
        }

        parent.InnerHtml = "<rect width=10 height=20 />";
        var box = Get<SvgGraphicsElement>(document, "t").GetBBox();
        Assert.Equal((0d, 0d, 10d, 20d), (box.X, box.Y, box.Width, box.Height));
    }

    [Fact]
    public void GetBBox_UseCycle()
    {
        var document = Parse("<svg><g id=a><rect width=10 height=20 /><use href='#b' /></g><g id=b><rect width=30 height=5 /><use href='#a' /></g></svg>");
        var box = Get<SvgGraphicsElement>(document, "a").GetBBox();
        Assert.Equal((30d, 20d), (box.Width, box.Height));
    }

    [Fact]
    public void GetBBox_UseCycleThroughManyUseElements()
    {
        // Each group references the other one 8 times: the cycle stops at the first group referenced again, not after every
        // order of the use elements (8! x 8! paths)
        var uses = string.Concat(Enumerable.Range(0, 8).Select(i => string.Create(CultureInfo.InvariantCulture, $"<use href='#b' x='{i}' />")));
        var document = Parse("<svg id=s width=200 height=200 style='display: block'><g id=a><rect width=10 height=20 />" + uses + "</g><g id=b><rect y=50 width=30 height=5 />" + uses.Replace("#b", "#a", StringComparison.Ordinal) + "</g></svg>");
        var box = Get<SvgGraphicsElement>(document, "a").GetBBox();
        Assert.Equal((0d, 0d, 37d, 55d), (box.X, box.Y, box.Width, box.Height));
        Assert.Equal("s", document.ElementFromPoint(150, 150)!.Id);
    }

    [Fact(Timeout = 60_000)]
    public async Task GetBBox_ElementsMeasuredByAUseFanOutAreLimited()
    {
        await Task.Yield();

        // Each group references the previous one 10 times: the bounding box would measure the 10^8 instances of the rect
        var groups = "<g id=g0><rect width=10 height=20 /></g>" + string.Concat(Enumerable.Range(1, 8).Select(i =>
            string.Create(CultureInfo.InvariantCulture, $"<g id=g{i}>") + string.Concat(Enumerable.Repeat(string.Create(CultureInfo.InvariantCulture, $"<use href='#g{i - 1}' />"), 10)) + "</g>"));
        var document = Parse("<svg><defs>" + groups + "</defs><use id=u href='#g8' /></svg>");
        var box = Get<SvgGraphicsElement>(document, "u").GetBBox();
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.Equal((0d, 0d, 10d, 20d), (box.X, box.Y, box.Width, box.Height));
    }

    [Theory]
    [InlineData("fill-box", 0)]
    [InlineData("content-box", 0)]
    [InlineData("stroke-box", 5)]
    [InlineData("border-box", 5)]
    public void GetBBox_NestedReferenceBoxes_MeasuresEachElementOnce(string transformBox, double halfStrokeWidth)
    {
        const int Depth = 500;
        var document = Parse("<style>g { transform-box: " + transformBox + "; transform-origin: 50% 0; transform: scaleY(-1) }</style><svg id=s width=200 height=200>" +
            string.Concat(Enumerable.Range(0, Depth).Select(i => string.Create(CultureInfo.InvariantCulture, $"<g id=g{i}>"))) + "<rect id=r width=10 height=20 stroke=red stroke-width=10 />");
        var group = Get<SvgGraphicsElement>(document, "g0");
        var cache = SvgBoundingBoxCache.Get(group);
        var box = group.GetBBox();
        Assert.True(cache.MeasureCount <= 2 * Depth, $"{cache.MeasureCount} boxes were measured");

        // Each level mirrors the box of its content around its top edge
        Assert.Equal((0d, 10d, 20d), (box.X, box.Width, box.Height));
        Assert.Equal(GetMirroredTop(Depth - 1), box.Y);

        // The matrices, the painting and the hit testing measure each element a few times too
        var matrix = Get<SvgGraphicsElement>(document, "r").GetCtm()!;
        Assert.Equal(1, Math.Abs(matrix.D));
        Assert.NotNull(document.GetDisplayList());
        document.ElementFromPoint(5, 5);
        document.GetElementById("r")!.GetBoundingClientRect();
        document.GetElementById("s")!.SetAttribute("class", "a");
        Assert.NotNull(document.GetDisplayList());
        Assert.True(cache.MeasureCount <= 10 * Depth, $"{cache.MeasureCount} boxes were measured");

        double GetMirroredTop(int levels)
        {
            var (fillTop, fillBottom) = (0d, 20d);
            for (var i = 0; i < levels; i++)
            {
                var origin = fillTop - halfStrokeWidth;
                (fillTop, fillBottom) = ((2 * origin) - fillBottom, (2 * origin) - fillTop);
            }

            return fillTop;
        }
    }

    [Fact]
    public void GetBBox_NestedReferenceBoxes_FollowTheChangesOfTheContent()
    {
        var document = Parse("""
            <style>g { transform-box: fill-box; transform-origin: 100% 0; transform: scaleX(-1) }</style>
            <svg id=s width=200 height=200><g id=a><g id=b><g><rect id=r width=10 height=20 /><rect id=p width=10% height=1 /></g></g></g></svg>
            """);
        AssertBox(20, 20);

        document.GetElementById("r")!.SetAttribute("width", "30");
        AssertBox(30, 20);

        document.GetElementById("r")!.SetAttribute("style", "height: 40px");
        AssertBox(30, 40);

        // The viewport of the percentages changes with the layout
        document.GetElementById("s")!.SetAttribute("style", "width: 500px");
        AssertBox(50, 40);

        document.GetElementById("s")!.SetAttribute("viewBox", "0 0 700 100");
        AssertBox(70, 40);

        document.GetElementById("p")!.Remove();
        AssertBox(30, 40);

        document.GetElementById("b")!.InnerHtml = "";
        AssertBox(0, 0);

        void AssertBox(double width, double height)
        {
            document.GetDisplayList();
            var box = Get<SvgGraphicsElement>(document, "a").GetBBox();
            Assert.Equal((width, height), (box.Width, box.Height));

            // The same box without layout before the measure
            document.GetElementById("s")!.SetAttribute("class", "x" + width);
            box = Get<SvgGraphicsElement>(document, "a").GetBBox();
            Assert.Equal((width, height), (box.Width, box.Height));
        }
    }

    [Fact]
    public void GetBBox_PerspectiveOriginInTheMeasuredBox()
    {
        // The perspective origin of the parent is in its bounding box, which contains the child transformed in this perspective
        var document = Parse("<svg id=s width=400 height=400><g id=a style='perspective: 100px; transform-box: fill-box; transform: scale(1)'><g id=b style='transform-box: fill-box; transform: rotateY(60deg)'><rect width=10 height=10 /></g></g></svg>");
        var box = Get<SvgGraphicsElement>(document, "a").GetBBox();
        Assert.Equal((0d, 0d, 5d, 10d), (box.X, box.Y, Math.Round(box.Width, 6, MidpointRounding.ToEven), box.Height));
        Assert.NotNull(document.GetDisplayList());
    }

    [Fact]
    public void GetBBox_StrokeBoxOfADeepNonScalingStroke()
    {
        // The reference box is the fill box: the stroke box would depend on the transform
        var document = Parse("<svg width=200 height=200><g id=a><g id=b style='transform-box: stroke-box; transform-origin: 0 0; transform: scale(2)'>" + string.Concat(Enumerable.Repeat("<g>", 100))
            + "<rect x=10 y=10 width=10 height=10 stroke=red stroke-width=10 vector-effect=non-scaling-stroke />");
        var box = Get<SvgGraphicsElement>(document, "a").GetBBox();
        Assert.Equal((10d, 10d, 20d, 20d), (box.X, box.Y, box.Width, box.Height));
    }

    [Theory]
    [InlineData("<text x=10 y=40><a id=t href='#x'>hello</a> w</text>", 10)]
    [InlineData("<text x=10 y=40><tspan><a id=t href='#x'>h<tspan>ell</tspan>o</a></tspan> w</text>", 10)]
    [InlineData("<path id=p d='M20 40H400' /><text><textPath href='#p'><a id=t href='#x'>hello</a> w</textPath></text>", 20)]
    [InlineData("<text x=10 y=40><a id=t href='#x' transform='translate(100 100)'>hello</a> w</text>", 10)]
    public void GetBBox_LinkInAText(string content, double x)
    {
        var document = Parse("<svg id=s width=400 height=200 style='display: block; font: 20px Ahem'>" + content + "</svg>");
        var link = Get<SvgGraphicsElement>(document, "t");
        var box = link.GetBBox();
        Assert.Equal((x, 24d, 100d, 20d), (box.X, box.Y, box.Width, box.Height));

        var rect = link.GetBoundingClientRect();
        Assert.Equal((x, 24d, 100d, 20d), (rect.X, rect.Y, rect.Width, rect.Height));
        Assert.Same(link, document.ElementFromPoint(rect.X + (rect.Width / 2), rect.Y + (rect.Height / 2))!.Closest("a"));
    }

    [Fact]
    public void GetBBox_LinkOutsideOfAText()
    {
        var document = Parse("<svg width=400 height=200 style='display: block; font: 20px Ahem'><a id=a>ignored<rect x=5 y=6 width=10 height=10 /></a><a id=b><text y=40>ab</text></a><defs><text y=40><a id=c>ab</a></text><a id=d><rect width=10 height=10 /></a></defs></svg>");
        Assert.Equal((5d, 6d, 10d, 10d), GetBox("a"));
        Assert.Equal((0d, 24d, 40d, 20d), GetBox("b"));

        // A text that is not rendered has the box that it would have, not a container
        Assert.Equal((0d, 24d, 40d, 20d), GetBox("c"));
        Assert.Equal((0d, 0d, 0d, 0d), GetBox("d"));

        (double, double, double, double) GetBox(string id)
        {
            var box = Get<SvgGraphicsElement>(document, id).GetBBox();
            return (box.X, box.Y, box.Width, box.Height);
        }
    }

    [Theory]
    [InlineData("M5 5", 5, 5, 0, 0)]
    [InlineData("M5 5M10 10", 10, 10, 0, 0)]
    [InlineData("M5 5M10 10H20", 10, 10, 10, 0)]
    [InlineData("M10 10H20M50 60", 10, 10, 40, 50)]
    [InlineData("M10 10H20Z", 10, 10, 10, 0)]
    [InlineData("M10 10H20V20ZL0 0", 0, 0, 20, 20)]
    [InlineData("M5 5Z", 5, 5, 0, 0)]
    [InlineData("M0 0C0 40 100 40 100 0", 0, 0, 100, 30)]
    [InlineData("M0 0C40 0 40 100 0 100", 0, 0, 30, 100)]
    [InlineData("M0 0Q50 100 100 0", 0, 0, 100, 50)]
    [InlineData("M0 0C10 10 20 20 30 30", 0, 0, 30, 30)]
    [InlineData("M0 10A10 10 0 0 1 20 10", 0, 0, 20, 10)]
    [InlineData("M0 10A10 10 0 1 0 10 0", 0, 0, 20, 20)]
    [InlineData("M0 0A0 10 0 0 1 20 10", 0, 0, 20, 10)]
    public void GetBBox_Path(string data, double x, double y, double width, double height)
    {
        var document = Parse("<svg width=200 height=200><path id=p d='" + data + "' stroke=red stroke-width=2 /></svg>");
        var path = Get<SvgPathElement>(document, "p");
        for (var i = 0; i < 2; i++)
        {
            var box = path.GetBBox();
            Assert.Equal(x, box.X, 1e-9);
            Assert.Equal(y, box.Y, 1e-9);
            Assert.Equal(width, box.Width, 1e-9);
            Assert.Equal(height, box.Height, 1e-9);
        }

        // (the d property wins over the attribute)
        path.SetAttribute("style", "d: path('M1 2H4V6')");
        var other = path.GetBBox();
        Assert.Equal((1d, 2d, 3d, 4d), (other.X, other.Y, other.Width, other.Height));
    }

    [Theory]
    [InlineData("C10 20 30 40 50 60")]
    [InlineData("c10 20 -30 40 5 6")]
    [InlineData("s10 20 3 4")]
    [InlineData("q10 20 3 4")]
    [InlineData("a10 20 30 0 1 5 6")]
    [InlineData("l5 6")]
    public void GetBBox_Path_DoesNotAllocatePerSegment(string segment)
    {
        var small = Measure(100);
        var large = Measure(10_000);
        Assert.True(large <= small + 1000, $"{small} bytes for 100 segments, {large} bytes for 10,000 segments");

        long Measure(int count)
        {
            var commands = SvgPathData.Parse("M0 0" + string.Concat(Enumerable.Repeat(segment, count)));
            Assert.Equal(count + 1, commands.Count);
            SvgBoundingBox.GetFillBox(commands);

            // The lowest value of the rounds only has the allocations of each call, not the ones that are made once
            var lowest = long.MaxValue;
            for (var round = 0; round < 5; round++)
            {
                var allocated = GC.GetAllocatedBytesForCurrentThread();
                SvgBoundingBox.GetFillBox(commands);
                lowest = Math.Min(lowest, GC.GetAllocatedBytesForCurrentThread() - allocated);
            }

            return lowest;
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(200)]
    public void ClipPathChain_ClipsToTheLastElementOfTheChain(int count)
    {
        var clips = string.Concat(Enumerable.Range(0, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"<clipPath id=c{i} {(i + 1 < count ? $"clip-path='url(#c{i + 1})'" : "")}><rect {(i + 1 < count ? "width=200 height=200" : "x=100 y=100 width=20 height=20")} /></clipPath>")));
        var document = Parse("<svg id=s width=200 height=200 style='display: block'>" + clips + "<rect id=t width=200 height=200 clip-path='url(#c0)' /></svg>");
        Assert.Equal("t", document.ElementFromPoint(110, 110)!.Id);
        Assert.Equal("s", document.ElementFromPoint(50, 50)!.Id);
    }

    [Fact]
    public void ClipPath_CycleIsInvalid()
    {
        var document = Parse("<svg id=s width=200 height=200 style='display: block'><clipPath id=a clip-path='url(#b)'><rect width=200 height=200 /></clipPath><clipPath id=b clip-path='url(#a)'><rect width=200 height=200 /></clipPath><rect id=t width=200 height=200 clip-path='url(#a)' /></svg>");
        Assert.NotNull(document.ElementFromPoint(50, 50));
    }

    [Fact]
    public void ClipPath_SharedReferencesAreLinear()
    {
        // Each clip-path element is referenced twice by the previous one: 2^40 paths without memoization
        const int Count = 40;
        var clips = string.Concat(Enumerable.Range(0, Count).Select(i => string.Create(CultureInfo.InvariantCulture, $"<clipPath id=c{i} {(i + 1 < Count ? $"clip-path='url(#c{i + 1})'" : "")}><rect width=200 height=200 {(i + 1 < Count ? $"clip-path='url(#c{i + 1})'" : "")} /></clipPath>")));
        var document = Parse("<svg id=s width=200 height=200 style='display: block'>" + clips + "<rect id=t width=200 height=200 clip-path='url(#c0)' /></svg>");
        Assert.Equal("t", document.ElementFromPoint(50, 50)!.Id);
    }

    [Fact(DisableParallelization = true)]
    public void ClipPath_ReferencesWithDifferentTransforms_AreTestedAFiniteNumberOfTimes()
    {
        // Each level has 3 elements that reference the next level with different transforms, and the last level does not
        // contain the point: 3^16 points to test without a limit
        const int Count = 16;
        var clips = string.Concat(Enumerable.Range(0, Count).Select(i => i + 1 < Count
            ? string.Create(CultureInfo.InvariantCulture, $"<clipPath id=c{i}><rect width=200 height=200 transform='translate(1 0)' clip-path='url(#c{i + 1})' /><rect width=200 height=200 transform='rotate(1)' clip-path='url(#c{i + 1})' /><rect width=200 height=200 transform='scale(1.01)' clip-path='url(#c{i + 1})' /></clipPath>")
            : string.Create(CultureInfo.InvariantCulture, $"<clipPath id=c{i}><rect x=1000 width=10 height=10 /></clipPath>")));
        var document = Parse("<svg id=s width=200 height=200 style='display: block'>" + clips + "<rect id=t width=200 height=200 clip-path='url(#c0)' /></svg>");
        var element = CpuTimeBudget.Run("Hit testing clip paths referenced with different transforms", TimeSpan.FromSeconds(3), () => document.ElementFromPoint(50, 50));

        Assert.Equal("s", element!.Id);
    }

    [Fact]
    public void ClipPath_TextIsHit()
    {
        var document = Parse("<svg id=s width=200 height=200 style='display: block'><clipPath id=c><text x=0 y=50 style='font: 50px Ahem'>X X</text></clipPath><rect id=t width=200 height=200 clip-path='url(#c)' /></svg>");
        Assert.Equal("t", document.ElementFromPoint(25, 30)!.Id);
        Assert.Equal("t", document.ElementFromPoint(75, 30)!.Id);
        Assert.Equal("t", document.ElementFromPoint(125, 30)!.Id);
        Assert.Equal("s", document.ElementFromPoint(175, 30)!.Id);
        Assert.Equal("s", document.ElementFromPoint(25, 150)!.Id);
    }

    [Fact]
    public void Text_CombiningMarksHaveTheGeometryOfTheirTypographicCharacter()
    {
        var document = Parse("<svg><text id=t x=10 y=50 style='font: 20px Ahem'>áb</text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        Assert.Equal(3, text.GetNumberOfChars());
        for (var i = 0u; i < 2; i++)
        {
            Assert.Equal(10, text.GetStartPositionOfChar(i).X);
            Assert.Equal(30, text.GetEndPositionOfChar(i).X);
            Assert.Equal(20, text.GetExtentOfChar(i).Width);
        }

        Assert.Equal(30, text.GetStartPositionOfChar(2).X);
    }

    [Fact]
    public void Text_DxOfACombiningMarkShiftsTheNextCharacters()
    {
        var document = Parse("<svg><text id=t x=10 y=50 dx='0 20' style='font: 20px Ahem'>áb</text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        Assert.Equal(10, text.GetStartPositionOfChar(0).X);
        Assert.Equal(50, text.GetStartPositionOfChar(2).X);
    }

    [Fact(DisableParallelization = true)]
    public void TextPath_ManyPositionedCharacters_BuildsThePathOnce()
    {
        // Each character is a chunk, which is placed on the path
        const int Count = 10_000;
        var document = Parse("<svg><path id=p d='M0 0" + string.Concat(Enumerable.Repeat("c1 1 2 1 3 0", 2 * Count)) + "' /><text id=t style='font: 1px Ahem' x='" + string.Join(' ', Enumerable.Range(0, Count))
            + "'><textPath href='#p'>" + new string('a', Count) + "</textPath></text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        var position = CpuTimeBudget.Run("Laying out the positioned characters of a text path", TimeSpan.FromSeconds(3), () => text.GetStartPositionOfChar(Count - 1));
        Assert.True(position.X is > 8000 and < Count);
    }

    [Fact]
    public void TextPath_ChunksOfSeveralTextPaths()
    {
        var document = Parse("<svg><path id=p d='M0 50H200' /><path id=q d='M0 100H200' pathLength=100 /><text id=t style='font: 10px Ahem'><textPath href='#p' startOffset=10><tspan x='0 40'>ab</tspan></textPath><textPath href='#q' startOffset=10><tspan x='0 40'>cd</tspan></textPath></text></svg>");
        var text = Get<SvgTextContentElement>(document, "t");
        Assert.Equal([(10d, 50d), (50d, 50d), (20d, 100d), (60d, 100d)], Enumerable.Range(0, 4).Select(i => text.GetStartPositionOfChar((uint)i)).Select(p => (Math.Round(p.X, 3, MidpointRounding.ToEven), Math.Round(p.Y, 3, MidpointRounding.ToEven))));
    }

    [Theory]
    [InlineData("start", "100%", 75)]
    [InlineData("middle", "50%", 37.5)]
    [InlineData("end", "0", 0)]
    public void TextPath_AnchorOfARightToLeftChunk(string anchor, string startOffset, double expected)
    {
        var document = Parse($"<svg><path id=p d='M0,25h100' /><g style='font: 20px Ahem; direction: rtl'><text id=t><textPath href='#p' textLength=25 lengthAdjust=spacingAndGlyphs text-anchor={anchor} startOffset={startOffset}>XXXX</textPath></text></g></svg>");
        var box = Get<SvgTextContentElement>(document, "t").GetBBox();
        Assert.Equal(expected, box.X, 1);
        Assert.Equal(25, box.Width, 1);
    }

    [Theory]
    [InlineData("XX", 60)]
    [InlineData("X", 30)]
    [InlineData("XX<tspan>X</tspan>", 90)]
    public void Text_LetterSpacingIsAddedAfterTheLastCharacter(string content, double expected)
    {
        var document = Parse("<svg><text id=t style='font: 20px Ahem; letter-spacing: 10px'>" + content + "</text></svg>");
        Assert.Equal(expected, Get<SvgTextContentElement>(document, "t").GetComputedTextLength());
    }

    [Theory]
    [InlineData("M 0 0 A 1e30 1e-30 0 0 1 10 10")]
    [InlineData("M 0 0 A 1e-30 1e30 0 0 1 10 10")]
    public void GetTotalLength_IsFinite(string data)
    {
        var document = Parse("<svg><path id=p d='" + data + "' /></svg>");
        var path = Get<SvgPathElement>(document, "p");
        Assert.True(float.IsFinite((float)path.GetTotalLength()));
        Assert.True(path.GetTotalLength() > 0);
        var end = path.GetPointAtLength((float)path.GetTotalLength());
        Assert.Equal((10d, 10d), (end.X, end.Y));
    }

    [Fact]
    public void Length_NegativeBaseValueIsNormalizedAsTheMarkup()
    {
        var document = Parse("<svg><circle id=t r=20 /><circle id=markup r=-20 /><rect id=r x=1 width=5 /></svg>");
        var circle = Get<SvgCircleElement>(document, "t");
        circle.R.BaseVal.Value = -20;
        Assert.Equal(Get<SvgCircleElement>(document, "markup").R.BaseVal.Value, circle.R.BaseVal.Value);
        Assert.Equal(0, circle.R.BaseVal.Value);

        circle.R.BaseVal.Value = 10;
        Assert.Equal(10, circle.R.BaseVal.Value);

        // The positions can be negative
        var rect = Get<SvgRectElement>(document, "r");
        rect.X.BaseVal.Value = -4;
        Assert.Equal(-4, rect.X.BaseVal.Value);
        rect.Width.BaseVal.Value = -4;
        Assert.Equal(0, rect.Width.BaseVal.Value);
    }
}
