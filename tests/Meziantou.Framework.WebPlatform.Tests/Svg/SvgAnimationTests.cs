using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Svg;

/// <summary>
/// SVG animations (SMIL, https://svgwg.org/specs/animations/): the timeline of the document fragments, the intervals and the
/// timing events of the animation elements, and the animated values of the attributes and of the properties.
/// </summary>
public sealed class SvgAnimationTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose() => _contexts.Dispose();

    /// <summary>Loads a document whose body is an svg element with the given content: the timeline begins with the load event.</summary>
    private Document Load(string svg, WebPlatformFeatures? features = null)
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock, Features = features });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><svg id=svg width=200 height=200>" + svg + "</svg>");
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    /// <summary>Loads a document and pauses its timeline: the tests seek it.</summary>
    private (Document Document, SvgSvgElement Svg) LoadPaused(string svg)
    {
        var document = Load(svg);
        var root = (SvgSvgElement)document.GetElementById("svg")!;
        root.PauseAnimations();
        return (document, root);
    }

    private void Advance(double milliseconds)
    {
        _clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
        _contexts.EventLoop.RunUntilIdle();
    }

    private static string GetComputedValue(Element element, string property) => element.OwnerDocument!.DefaultView!.GetComputedStyle(element).GetPropertyValue(property);

    [Theory]
    [InlineData("0.25", 0.25)]
    [InlineData("50%", 0.5)]
    [InlineData(" -10% ", -0.1)]
    [InlineData("50 %", 0)]
    [InlineData("50%%", 0)]
    [InlineData("%", 0)]
    public void StopOffset_IsANumberOrAPercentage(string value, double expected)
    {
        var document = Load("<linearGradient><stop id=target offset='" + value + "' /></linearGradient>");
        Assert.Equal(expected, ((SvgStopElement)document.GetElementById("target")!).Offset.BaseVal, 0.0001);
    }

    [Fact]
    public void Animate_AnimatesTheAnimatedValueOfAnAttribute()
    {
        var (document, svg) = LoadPaused("<rect id=target width=10 height=10><animate attributeName=width from=10 to=110 dur=4s /></rect>");
        var rect = (SvgRectElement)document.GetElementById("target")!;

        svg.SetCurrentTime(1);
        Assert.Equal(35, rect.Width.AnimVal.Value);
        Assert.Equal(10, rect.Width.BaseVal.Value);
        Assert.Equal("10", rect.GetAttribute("width"));

        // The width attribute is the presentation attribute of the width property, and the geometry of the element
        Assert.Equal("35px", GetComputedValue(rect, "width"));
        Assert.Equal(35, rect.GetBBox().Width);

        // After the end of the interval, the animation has no effect (fill="remove")
        svg.SetCurrentTime(5);
        Assert.Equal(10, rect.Width.AnimVal.Value);
        Assert.Equal("10px", GetComputedValue(rect, "width"));
    }


    [Theory]
    [InlineData("href", "https://example.com/b")]
    [InlineData(" href", "https://example.com/a")]
    [InlineData("href ", "https://example.com/a")]
    public void Set_TheAttributeNameIsNotTrimmed(string attributeName, string expected)
    {
        // As in Chromium, the whitespace around attributeName is part of the name: the sanitizer removes the attributeName of
        // the href attributes by its exact value, which must be the name that the animation uses
        var (document, svg) = LoadPaused($"<a id=target href='https://example.com/a'><set attributeName='{attributeName}' to='https://example.com/b' dur=4s /></a>");
        var link = (SvgAElement)document.GetElementById("target")!;

        svg.SetCurrentTime(1);
        Assert.Equal(expected, link.Href.AnimVal);
    }
    [Fact(DisableParallelization = true)]
    public void Begin_ManyOffsets_AreInsertedAndFoundInLogarithmicTime()
    {
        // The instance times are sorted: they are inserted and found by a binary search
        var begin = string.Join(';', Enumerable.Range(1, 100_000).Select(i => $"{i * 10}ms"));
        var width = CpuTimeBudget.Run("Animating with many begin offsets", TimeSpan.FromSeconds(1), () =>
        {
            var (document, svg) = LoadPaused($"<rect id=target width=10 height=10><animate attributeName=width from=10 to=110 dur=5ms begin='{begin}' /></rect>");
            var rect = (SvgRectElement)document.GetElementById("target")!;
            svg.SetCurrentTime(0.0125f);
            return rect.Width.AnimVal.Value;
        });
        Assert.InRange(width, 55, 65);
    }

    [Fact(DisableParallelization = true)]
    public void Seek_ManyElementsWhoseIntervalsChangeOften_AreUpdatedWithABudget()
    {
        // Each element begins again when it ends, every millisecond: the intervals of the 1,500 elements change 1,000 times
        // before the target time. The dependents of an element are indexed, and the update stops at an intermediate time
        // once it visited too many elements
        var animations = string.Concat(Enumerable.Range(0, 1_500).Select(i => $"<animate id=a{i} attributeName=width from=10 to=110 dur=1ms begin='0s; a{i}.end' />"));
        var (document, svg) = LoadPaused($"<rect id=target width=10 height=10>{animations}</rect>");
        var width = CpuTimeBudget.Run("Seeking many elements whose intervals change often", TimeSpan.FromSeconds(15), () =>
        {
            svg.SetCurrentTime(1.0005f);
            return ((SvgRectElement)document.GetElementById("target")!).Width.AnimVal.Value;
        });

        Assert.InRange(width, 55, 65);
    }

    [Fact]
    public void Animate_FreezesTheLastValue()
    {
        var (document, svg) = LoadPaused("<rect id=target width=10 height=10><animate attributeName=width from=10 to=110 dur=4s fill=freeze /></rect>");
        var rect = (SvgRectElement)document.GetElementById("target")!;

        svg.SetCurrentTime(10);
        Assert.Equal(110, rect.Width.AnimVal.Value);

        // Seeking backwards
        svg.SetCurrentTime(2);
        Assert.Equal(60, rect.Width.AnimVal.Value);
    }

    [Fact]
    public void Animate_AnimatesAProperty()
    {
        var (document, svg) = LoadPaused("<rect id=target width=10 height=10 fill=red style='fill: yellow'><animate attributeName=fill from='rgb(255, 0, 0)' to='rgb(0, 0, 255)' dur=4s /></rect>");
        var rect = document.GetElementById("target")!;

        // The animated value overrides the style attribute
        svg.SetCurrentTime(2);
        Assert.Equal("rgb(128, 0, 128)", GetComputedValue(rect, "fill"));
        Assert.Equal("red", rect.GetAttribute("fill"));

        svg.SetCurrentTime(4);
        Assert.Equal("rgb(255, 255, 0)", GetComputedValue(rect, "fill"));
    }

    [Fact]
    public void Animate_ImportantDeclarationsWinOverTheAnimation()
    {
        var (document, svg) = LoadPaused("<style>#target { opacity: 0.5 !important }</style><rect id=target width=10 height=10><animate attributeName=opacity from=0 to=1 dur=4s /></rect>");

        svg.SetCurrentTime(2);
        Assert.Equal("0.5", GetComputedValue(document.GetElementById("target")!, "opacity"));
    }

    [Fact]
    public void Animate_ValuesKeyTimesAndCalcMode()
    {
        var (document, svg) = LoadPaused("""
            <rect id=linear width=10 height=10><animate attributeName=x values="0; 100; 200" keyTimes="0; 0.25; 1" dur=4s /></rect>
            <rect id=discrete width=10 height=10><animate attributeName=x values="0; 100; 200" calcMode=discrete dur=3s /></rect>
            <rect id=spline width=10 height=10><animate attributeName=x values="0; 100" calcMode=spline keySplines="0 0 1 1" dur=4s /></rect>
            <rect id=paced width=10 height=10><animate attributeName=x values="0; 10; 100" calcMode=paced dur=4s /></rect>
            """);

        svg.SetCurrentTime(0.5f);
        Assert.Equal(50, ((SvgRectElement)document.GetElementById("linear")!).X.AnimVal.Value);
        Assert.Equal(0, ((SvgRectElement)document.GetElementById("discrete")!).X.AnimVal.Value);

        svg.SetCurrentTime(2);
        Assert.Equal(100 + (100f / 3), ((SvgRectElement)document.GetElementById("linear")!).X.AnimVal.Value, 3);
        Assert.Equal(200, ((SvgRectElement)document.GetElementById("discrete")!).X.AnimVal.Value);
        Assert.Equal(50, ((SvgRectElement)document.GetElementById("spline")!).X.AnimVal.Value, 3);

        // A paced animation moves at a constant speed: half of the distance at the middle of the duration
        Assert.Equal(50, ((SvgRectElement)document.GetElementById("paced")!).X.AnimVal.Value, 3);
    }

    [Fact]
    public void Animate_AdditiveAndCumulativeAnimations()
    {
        var (document, svg) = LoadPaused("""
            <rect id=by x=10 width=10 height=10><animate attributeName=x by=100 dur=4s /></rect>
            <rect id=sum x=10 width=10 height=10><animate attributeName=x from=0 to=100 additive=sum dur=4s /></rect>
            <rect id=accumulate x=10 width=10 height=10><animate attributeName=x from=0 to=100 accumulate=sum repeatCount=3 dur=4s /></rect>
            <rect id=sandwich x=10 width=10 height=10>
              <animate attributeName=x to=100 dur=4s />
              <animate attributeName=x by=20 dur=4s />
            </rect>
            """);

        svg.SetCurrentTime(2);
        Assert.Equal(60, ((SvgRectElement)document.GetElementById("by")!).X.AnimVal.Value);
        Assert.Equal(60, ((SvgRectElement)document.GetElementById("sum")!).X.AnimVal.Value);
        Assert.Equal(50, ((SvgRectElement)document.GetElementById("accumulate")!).X.AnimVal.Value);

        // The animations are applied in order: the to animation goes from the base value to 100, the by animation adds to it
        Assert.Equal(65, ((SvgRectElement)document.GetElementById("sandwich")!).X.AnimVal.Value);

        svg.SetCurrentTime(6);
        Assert.Equal(150, ((SvgRectElement)document.GetElementById("accumulate")!).X.AnimVal.Value);
    }

    [Fact]
    public void Set_SetsTheValueDuringTheInterval()
    {
        var (document, svg) = LoadPaused("<rect id=target width=10 height=10 visibility=visible><set attributeName=visibility to=hidden begin=1s dur=1s /></rect>");
        var rect = document.GetElementById("target")!;

        svg.SetCurrentTime(0.5f);
        Assert.Equal("visible", GetComputedValue(rect, "visibility"));
        svg.SetCurrentTime(1.5f);
        Assert.Equal("hidden", GetComputedValue(rect, "visibility"));
        svg.SetCurrentTime(2);
        Assert.Equal("visible", GetComputedValue(rect, "visibility"));
    }

    [Fact]
    public void Set_TheValueIsOneValueOfTheProperty()
    {
        var (document, svg) = LoadPaused("<rect id=target width=10 height=10 fill=blue><set attributeName=fill to='red; position: fixed' dur=4s /></rect>");
        var rect = document.GetElementById("target")!;

        svg.SetCurrentTime(1);
        Assert.Equal("static", GetComputedValue(rect, "position"));
        Assert.NotEqual("rgb(255, 0, 0)", GetComputedValue(rect, "fill"));
    }

    [Fact]
    public void AnimateTransform_AnimatesTheTransformList()
    {
        var (document, svg) = LoadPaused("""
            <rect id=replace width=10 height=10 transform="scale(2)"><animateTransform attributeName=transform type=translate from="0 0" to="100 50" dur=4s /></rect>
            <rect id=sum width=10 height=10 transform="scale(2)"><animateTransform attributeName=transform type=translate from="0 0" to="100 50" additive=sum dur=4s /></rect>
            """);

        svg.SetCurrentTime(2);
        var replace = (SvgRectElement)document.GetElementById("replace")!;
        Assert.Equal("translate(50 25)", SerializeTransforms(replace.Transform.AnimVal));
        Assert.Equal("scale(2 2)", SerializeTransforms(replace.Transform.BaseVal));
        var matrix = replace.GetCtm()!;
        Assert.Equal((1, 50, 25), (matrix.A, matrix.E, matrix.F));

        // An additive animation appends its transform to the transforms of the attribute
        var sum = (SvgRectElement)document.GetElementById("sum")!;
        Assert.Equal("scale(2 2) translate(50 25)", SerializeTransforms(sum.Transform.AnimVal));
        matrix = sum.GetCtm()!;
        Assert.Equal((2, 100, 50), (matrix.A, matrix.E, matrix.F));

        static string SerializeTransforms(SvgTransformList list) => string.Join(' ', list.Select(transform => transform.Type switch
        {
            SvgTransform.SvgTransformTranslate => $"translate({transform.Matrix.E} {transform.Matrix.F})",
            SvgTransform.SvgTransformScale => $"scale({transform.Matrix.A} {transform.Matrix.D})",
            _ => "other",
        }));
    }

    [Fact]
    public void AnimateMotion_MovesTheElementAlongThePath()
    {
        var (document, svg) = LoadPaused("""
            <path id=track d="M 0 0 H 100 V 100" />
            <rect id=path width=10 height=10><animateMotion path="M 0 0 H 100 V 100" dur=4s rotate=auto /></rect>
            <rect id=mpath width=10 height=10><animateMotion dur=4s><mpath href="#track" /></animateMotion></rect>
            <rect id=values width=10 height=10 transform="translate(1 2)"><animateMotion from="0,0" to="40,80" dur=4s /></rect>
            """);

        // At 3/4 of the path: the second segment, whose direction is the direction of the y axis
        svg.SetCurrentTime(3);
        var matrix = ((SvgRectElement)document.GetElementById("path")!).GetCtm()!;
        Assert.Equal((100, 50), (matrix.E, matrix.F));
        Assert.Equal((0, 1), (Math.Round(matrix.A, 6, MidpointRounding.AwayFromZero), Math.Round(matrix.B, 6, MidpointRounding.AwayFromZero)));

        matrix = ((SvgRectElement)document.GetElementById("mpath")!).GetCtm()!;
        Assert.Equal((1, 100, 50), (matrix.A, matrix.E, matrix.F));

        // The supplemental transform is applied after the transform of the element
        matrix = ((SvgRectElement)document.GetElementById("values")!).GetCtm()!;
        Assert.Equal((31, 62), (matrix.E, matrix.F));
    }

    [Theory]
    [InlineData("linear", "0;1", "0;1", new double[] { 0, 25, 50, 75, 100 })]
    [InlineData("linear", "0;.5;1", "1;0;1", new double[] { 100, 50, 0, 50, 100 })]
    [InlineData("linear", "0;.25;.5;1", "0;1;.5;.5", new double[] { 0, 100, 50, 50, 50 })]
    [InlineData("discrete", "0;.5", "0;.25", new double[] { 0, 0, 25, 25, 25 })]
    public void AnimateMotion_KeyPoints_TheNumberOfValuesDoesNotMatter(string calcMode, string keyTimes, string keyPoints, double[] expected)
    {
        var (document, svg) = LoadPaused($"""
            <rect id=values width=10 height=10><animateMotion values="0,0;50,0;100,0" calcMode="{calcMode}" keyTimes="{keyTimes}" keyPoints="{keyPoints}" dur=4s fill=freeze /></rect>
            <rect id=fromTo width=10 height=10><animateMotion from="0,0" to="100,0" calcMode="{calcMode}" keyTimes="{keyTimes}" keyPoints="{keyPoints}" dur=4s fill=freeze /></rect>
            <rect id=path width=10 height=10><animateMotion path="M0 0H100" calcMode="{calcMode}" keyTimes="{keyTimes}" keyPoints="{keyPoints}" dur=4s fill=freeze /></rect>
            """);

        for (var i = 0; i < expected.Length; i++)
        {
            svg.SetCurrentTime(i);
            Assert.Equal(expected[i], ((SvgRectElement)document.GetElementById("path")!).GetCtm()!.E, 1e-6);
            Assert.Equal(expected[i], ((SvgRectElement)document.GetElementById("values")!).GetCtm()!.E, 1e-6);
            Assert.Equal(expected[i], ((SvgRectElement)document.GetElementById("fromTo")!).GetCtm()!.E, 1e-6);
        }
    }

    [Fact]
    public void AnimateMotion_KeyTimesWithoutKeyPoints_NeedAsManyValues()
    {
        var (document, svg) = LoadPaused("""
            <rect id=invalid width=10 height=10><animateMotion values="0,0;50,0;100,0" calcMode=linear keyTimes="0;1" dur=4s fill=freeze /></rect>
            <rect id=valid width=10 height=10><animateMotion values="0,0;50,0;100,0" calcMode=linear keyTimes="0;.75;1" dur=4s fill=freeze /></rect>
            """);

        svg.SetCurrentTime(3);
        Assert.Equal(0, ((SvgRectElement)document.GetElementById("invalid")!).GetCtm()!.E);
        Assert.Equal(50, ((SvgRectElement)document.GetElementById("valid")!).GetCtm()!.E);
    }

    [Fact]
    public void Timeline_BeginsWithTheLoadEventAndFollowsTheClock()
    {
        var document = Load("<rect id=target width=10 height=10><animate attributeName=width from=10 to=110 dur=1s fill=freeze /></rect>");
        var svg = (SvgSvgElement)document.GetElementById("svg")!;
        var rect = (SvgRectElement)document.GetElementById("target")!;
        Assert.False(svg.AnimationsPaused());

        Advance(500);
        Assert.InRange(svg.GetCurrentTime(), 0.45, 0.55);
        Assert.InRange(rect.Width.AnimVal.Value, 55, 65);

        // A paused timeline does not follow the clock
        svg.PauseAnimations();
        Assert.True(svg.AnimationsPaused());
        var time = svg.GetCurrentTime();
        Advance(200);
        Assert.Equal(time, svg.GetCurrentTime());

        svg.UnpauseAnimations();
        Advance(1000);
        Assert.Equal(110, rect.Width.AnimVal.Value);
    }

    [Fact]
    public void TimingEvents_AreFiredWhenTheIntervalBeginsRepeatsAndEnds()
    {
        var document = Load("<rect width=10 height=10><animate id=animation attributeName=width from=10 to=110 begin=100ms dur=100ms repeatCount=3 /></rect>");
        var animation = (SvgAnimateElement)document.GetElementById("animation")!;
        var events = new List<string>();
        foreach (var type in (string[])["beginEvent", "repeatEvent", "endEvent"])
        {
            animation.AddEventListener(type, e => events.Add(e.Type + ":" + ((TimeEvent)e).Detail.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        animation.OnEnd = _ => events.Add("onend");
        Assert.Equal(0.1f, animation.GetStartTime());
        Assert.Equal(0.1f, animation.GetSimpleDuration());

        Advance(50);
        Assert.Empty(events);
        Advance(1000);
        Assert.Equal(["beginEvent:0", "repeatEvent:1", "repeatEvent:2", "endEvent:0", "onend"], events);
        Assert.Throws<DomException>(() => animation.GetStartTime());
    }

    [Fact]
    public void Seeking_OnlyFiresTheEventsOfTheChangesOfActiveState()
    {
        var (document, svg) = LoadPaused("""
            <rect width=10 height=10>
              <set id=skipped attributeName=x to=1 begin=1s dur=1s />
              <set id=active attributeName=y to=1 begin=4s dur=10s />
            </rect>
            """);
        var events = new List<string>();
        foreach (var id in (string[])["skipped", "active"])
        {
            foreach (var type in (string[])["beginEvent", "endEvent"])
            {
                document.GetElementById(id)!.AddEventListener(type, e => events.Add(id + ":" + e.Type));
            }
        }

        svg.SetCurrentTime(5);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["active:beginEvent"], events);

        svg.SetCurrentTime(0);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["active:beginEvent", "active:endEvent"], events);
    }

    [Fact]
    public void Seeking_ResolvesTheRepeatValuesOfTheSkippedIterations()
    {
        var (document, svg) = LoadPaused("""
            <rect width=10 height=10>
              <animate id=source attributeName=x from=0 to=10 dur=1s repeatCount=indefinite />
              <animate id=dependent attributeName=y from=0 to=10 begin="source.repeat(3)" dur=10s />
            </rect>
            """);
        var events = new List<string>();
        foreach (var id in (string[])["source", "dependent"])
        {
            foreach (var type in (string[])["beginEvent", "repeatEvent"])
            {
                document.GetElementById(id)!.AddEventListener(type, e => events.Add(id + ":" + e.Type + ":" + ((TimeEvent)e).Detail.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        // The seek skips the iterations 1 to 3 of the source: the repeat(3) value begins the dependent at 3s, and the seek of
        // the started timeline fires no repeat event
        svg.SetCurrentTime(3.5f);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["dependent:beginEvent:0"], events);
        Assert.Equal(3, ((SvgAnimationElement)document.GetElementById("dependent")!).GetStartTime());
    }

    [Fact]
    public void Begin_SyncbaseEventAndRepeatValues()
    {
        var (document, svg) = LoadPaused("""
            <rect id=target width=10 height=10>
              <set id=first attributeName=x to=1 begin=1s dur=2s />
              <set id=second attributeName=y to=1 begin="first.end+1s" dur=1s />
              <set id=third attributeName=width to=50 begin="target.click" dur=1s />
            </rect>
            """);
        var second = (SvgSetElement)document.GetElementById("second")!;
        var rect = (SvgRectElement)document.GetElementById("target")!;
        Assert.Equal(4, second.GetStartTime());

        svg.SetCurrentTime(4.5f);
        Assert.Equal(1, rect.Y.AnimVal.Value);

        // An event of the target element begins the element at the current time
        rect.DispatchEvent(new Event("click"));
        Assert.Equal(50, rect.Width.AnimVal.Value);
        Assert.Equal(4.5f, ((SvgSetElement)document.GetElementById("third")!).GetStartTime());
        svg.SetCurrentTime(5.5f);
        Assert.Equal(10, rect.Width.AnimVal.Value);
    }

    [Fact]
    public void BeginElementAndEndElement()
    {
        var (document, svg) = LoadPaused("<rect id=target width=10 height=10><set id=set attributeName=width to=50 begin=indefinite /></rect>");
        var set = (SvgSetElement)document.GetElementById("set")!;
        var rect = (SvgRectElement)document.GetElementById("target")!;
        Assert.Same(rect, set.TargetElement);
        Assert.Throws<DomException>(() => set.GetStartTime());

        svg.SetCurrentTime(2);
        set.BeginElement();
        Assert.Equal(2, set.GetStartTime());
        Assert.Equal(50, rect.Width.AnimVal.Value);

        set.EndElement();
        Assert.Equal(10, rect.Width.AnimVal.Value);
    }

    [Fact]
    public void BeginElement_SeekingBeforeTheIntervalRemovesItsInstanceTimes()
    {
        var (document, svg) = LoadPaused("<rect width=10 height=10><animate id=animate attributeName=x from=30 to=90 dur=3s begin='indefinite; 20s' fill=freeze /></rect>");
        var animate = (SvgAnimateElement)document.GetElementById("animate")!;
        svg.SetCurrentTime(1);
        animate.BeginElement();
        svg.SetCurrentTime(2);
        animate.BeginElement();
        svg.SetCurrentTime(3);
        Assert.Equal(2, animate.GetStartTime());

        // Seeking in the interval keeps it
        svg.SetCurrentTime(2.5f);
        Assert.Equal(2, animate.GetStartTime());

        // Seeking before the interval removes the times created by the scripts, but not the times of the attributes
        svg.SetCurrentTime(0);
        Assert.Equal(20, animate.GetStartTime());
        svg.SetCurrentTime(1.5f);
        Assert.Equal(20, animate.GetStartTime());
    }

    [Theory]
    [InlineData("to='M 10'")]
    [InlineData("to='invalid'")]
    [InlineData("from='invalid' to='invalid'")]
    [InlineData("values='invalid; invalid'")]
    [InlineData("values='M 0 0 V 10; invalid'")]
    public void Animate_MalformedPathDataIsAnEmptyPath(string values)
    {
        var (document, svg) = LoadPaused($"<path id=target d='M 0 0 H 100'><animate attributeName=d {values} dur=4s /></path>");
        var path = (SvgPathElement)document.GetElementById("target")!;
        svg.SetCurrentTime(3);
        Assert.Equal("none", GetComputedValue(path, "d"));
        Assert.Equal(0, path.GetTotalLength());
        Assert.Equal("M 0 0 H 100", path.GetAttribute("d"));
    }

    [Fact]
    public void TargetElement_IsTheReferencedElement()
    {
        var (document, svg) = LoadPaused("<rect id=target width=10 height=10 /><set id=set href='#target' attributeName=width to=50 />");
        var set = (SvgSetElement)document.GetElementById("set")!;
        var rect = (SvgRectElement)document.GetElementById("target")!;
        Assert.Same(rect, set.TargetElement);

        svg.SetCurrentTime(1);
        Assert.Equal(50, rect.Width.AnimVal.Value);

        // The animation stops when the element is removed
        set.Remove();
        Assert.Equal(10, rect.Width.AnimVal.Value);
    }

    [Fact]
    public void DocumentOrder_DeeplyNestedAnimationElement()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><svg id=svg><rect id=target width=10 height=10 /><g id=root></g><set href='#target' attributeName=width to=50 /></svg>");
        var svg = (SvgSvgElement)document.GetElementById("svg")!;
        var rect = (SvgRectElement)document.GetElementById("target")!;
        Node parent = document.GetElementById("root")!;
        for (var i = 0; i < 10_000; i++)
        {
            parent = parent.AppendChild(document.CreateElementNS("http://www.w3.org/2000/svg", "g"));
        }

        var deep = (Element)parent.AppendChild(document.CreateElementNS("http://www.w3.org/2000/svg", "set"));
        deep.SetAttribute("href", "#target");
        deep.SetAttribute("attributeName", "width");
        deep.SetAttribute("to", "70");

        // A small stack: the document order of the animation elements is not computed with one stack frame per level of the tree
        var thread = new Thread(() => svg.SetCurrentTime(1), 256 * 1024);
        thread.Start();
        thread.Join();

        // The deep animation element is before the last one in document order, so the last one has the higher priority
        Assert.Equal(50, rect.Width.AnimVal.Value);
    }

    [Fact]
    public void DocumentWithoutBrowsingContext_IsSampledAtTheTimeOfItsTimeline()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><svg id=svg><rect id=target width=10 height=10><animate attributeName=width from=10 to=110 dur=4s /></rect></svg>");
        var svg = (SvgSvgElement)document.GetElementById("svg")!;
        var rect = (SvgRectElement)document.GetElementById("target")!;

        // The timeline has no clock: it is at 0 until it is seeked
        Assert.Equal(10, rect.Width.AnimVal.Value);
        svg.SetCurrentTime(2);
        Assert.Equal(60, rect.Width.AnimVal.Value);
        Assert.Equal(60, rect.GetBBox().Width);
    }

    [Fact]
    public void DisabledFeature_TheAnimationsHaveNoEffect()
    {
        var document = Load("<rect id=target width=10 height=10><set attributeName=width to=50 /></rect>", new WebPlatformFeatures { SvgAnimationsEnabled = false });
        var rect = (SvgRectElement)document.GetElementById("target")!;

        Advance(100);
        Assert.Equal(10, rect.Width.AnimVal.Value);
    }

    [Theory]
    [InlineData("accesskey(a)")]
    [InlineData("accessKey(a)")]
    public void Begin_AccessKeyIsNotTheNameOfAnEvent(string value)
    {
        var document = Load($"<rect id=target width=10 height=10><animate id=a attributeName=width to=110 begin='{value}' dur=4s fill=freeze /></rect>");
        var rect = (SvgRectElement)document.GetElementById("target")!;
        rect.DispatchEvent(new Event(value));
        Advance(2000);
        Assert.Equal(10, rect.Width.AnimVal.Value);
    }

    [Fact]
    public void Begin_TheOverflowOfASyncbaseIsFinite()
    {
        const string Max = "300000000000000000000000000000000000000s";
        var (document, _) = LoadPaused($"""
            <animate id=a attributeName=visibility begin={Max} dur=1s />
            <animate id=b attributeName=visibility begin=a.begin+{Max} dur=1s />
            <animate id=c attributeName=visibility begin=0s dur={Max} repeatCount=2 />
            <animate id=d attributeName=visibility begin=c.end dur=1s />
            """);
        var a = (SvgAnimationElement)document.GetElementById("a")!;
        var b = (SvgAnimationElement)document.GetElementById("b")!;
        var d = (SvgAnimationElement)document.GetElementById("d")!;
        Assert.True(double.IsFinite(b.GetStartTime()));
        Assert.True(b.GetStartTime() >= a.GetStartTime());
        Assert.True(double.IsFinite(d.GetStartTime()));
        Assert.True(d.GetStartTime() > 0);
    }

    [Fact]
    public void SeekBackwards_ClearsTheTimesOfTheScripts()
    {
        var (document, svg) = LoadPaused("<rect width=10 height=10><animate id=a attributeName=width to=110 begin=indefinite dur=1s /></rect>");
        var animation = (SvgAnimationElement)document.GetElementById("a")!;
        svg.SetCurrentTime(1);
        animation.BeginElement();
        svg.SetCurrentTime(2);
        animation.BeginElement();
        svg.SetCurrentTime(3);
        svg.SetCurrentTime(0);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => _ = animation.GetStartTime()).Name);
    }

    [Fact]
    public void LoadEventListener_CanSeekAndBeginTheAnimations()
    {
        var starts = new List<float>();
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><svg><rect width=10 height=10><animate id=a attributeName=width to=110 begin=indefinite dur=4s fill=freeze /></rect></svg>");
        document.DefaultView!.AddEventListener("load", e =>
        {
            var svg = (SvgSvgElement)document.QuerySelector("svg")!;
            var animation = (SvgAnimationElement)document.GetElementById("a")!;
            svg.PauseAnimations();
            svg.SetCurrentTime(2);
            animation.BeginElement();
            starts.Add(animation.GetStartTime());
            svg.SetCurrentTime(5);
            animation.BeginElement();
            svg.SetCurrentTime(6);
            svg.SetCurrentTime(5.5f);
            starts.Add(animation.GetStartTime());
            svg.SetCurrentTime(1);
            Assert.Throws<DomException>(() => _ = animation.GetStartTime());
            starts.Add(-1);
        });
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal([2f, 5f, -1f], starts);
    }
}
