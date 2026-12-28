using Meziantou.Framework.WebPlatform.Animations;
using Meziantou.Framework.WebPlatform.Css.TypedOm;
using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Layout;

/// <summary>
/// Scroll-driven animations (https://drafts.csswg.org/scroll-animations-1/): the scroll progress and view progress timelines,
/// sampled by the rendering steps, the animation attachment ranges and the progress-based timing of their animations.
/// </summary>
public sealed class ScrollTimelineTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose() => _contexts.Dispose();

    /// <summary>Parses a no-quirks document whose body has no margin, in a 800x600 viewport.</summary>
    private Document Parse(string html, WebPlatformFeatures? features = null)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            TimeProvider = _clock,
            Viewport = new ViewportOptions { Width = 800, Height = 600 },
            Features = features,
        });
        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><style>body { margin: 0 }</style>" + html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    /// <summary>Runs the rendering steps of the next frames.</summary>
    private void RunFrames(int count = 1)
    {
        for (var i = 0; i < count; i++)
        {
            _clock.Advance(TimeSpan.FromMilliseconds(17));
            _contexts.EventLoop.RunUntilIdle();
        }
    }

    private static double? Percent(CssNumberish? value) => value?.Value is CssUnitValue { Unit: "percent" } unit ? unit.Value : null;

    private static double? DurationPercent(ComputedEffectTiming timing) => timing.Duration.Value is CssUnitValue { Unit: "percent" } unit ? unit.Value : null;

    // A 100x100 scroller (no scrollbars) whose contents are 500px high: the scroll range is 400px
    private const string Scroller = "<div id=scroller style='width: 100px; height: 100px; overflow: hidden'><div style='height: 500px'></div></div>";

    [Fact]
    public void ScrollTimeline_CurrentTimeIsTheScrollProgressOfTheLastRenderingUpdate()
    {
        var document = Parse(Scroller);
        var scroller = document.GetElementById("scroller")!;
        var timeline = new ScrollTimeline(new ScrollTimelineOptions { Source = scroller });

        // Sampled when created, with the current layout
        Assert.Equal(0, Percent(timeline.CurrentTime));
        Assert.Equal(100, Percent(timeline.Duration));
        Assert.Same(scroller, timeline.Source);
        Assert.Equal(ScrollAxis.Block, timeline.Axis);

        // The current time stays the same until the next rendering update
        scroller.ScrollTop = 100;
        Assert.Equal(0, Percent(timeline.CurrentTime));
        RunFrames();
        Assert.Equal(25, Percent(timeline.CurrentTime));
    }

    [Fact]
    public void ScrollTimeline_IsInactiveWhenTheAxisDoesNotScroll()
    {
        var document = Parse(Scroller);
        var scroller = document.GetElementById("scroller")!;
        var timeline = new ScrollTimeline(new ScrollTimelineOptions { Source = scroller, Axis = ScrollAxis.Inline });
        Assert.Null(timeline.CurrentTime);

        var noSource = new ScrollTimeline(new ScrollTimelineOptions { Source = null });
        Assert.Null(noSource.Source);
        Assert.Null(noSource.CurrentTime);
    }

    [Fact]
    public void Animation_StartTimeIsAlignedWithTheAttachmentRange()
    {
        var document = Parse(Scroller + "<div id=target></div>");
        var scroller = document.GetElementById("scroller")!;
        var timeline = new ScrollTimeline(new ScrollTimelineOptions { Source = scroller });
        var animation = document.GetElementById("target")!.Animate(
            [new Keyframe { Properties = { ["opacity"] = "0" } }, new Keyframe { Properties = { ["opacity"] = "1" } }],
            new KeyframeAnimationOptions { Timeline = timeline, RangeStart = "20%", RangeEnd = "80%", Fill = FillMode.Both });

        Assert.True(animation.Pending);
        Assert.Null(animation.StartTime);

        // The intrinsic iteration duration fills the attachment range
        Assert.Equal(60, DurationPercent(animation.Effect!.GetComputedTiming()));

        RunFrames();
        Assert.False(animation.Pending);
        Assert.Equal(20, Percent(animation.StartTime));
        Assert.Equal(-20, Percent(animation.CurrentTime));

        // 50% of the timeline is the middle of the attachment range
        scroller.ScrollTop = 200;
        RunFrames();
        Assert.Equal(30, Percent(animation.CurrentTime));
        Assert.Equal(0.5, animation.Effect!.GetComputedTiming().Progress);
        Assert.Equal("0.5", document.DefaultView!.GetComputedStyle(document.GetElementById("target")!).GetPropertyValue("opacity"));

        // The time values of the animation of a progress-based timeline are percentages
        Assert.Throws<TypeErrorException>(() => animation.CurrentTime = 10);
        animation.CurrentTime = new CssUnitValue(10, "percent");
        Assert.Equal(10, Percent(animation.CurrentTime));
    }

    [Fact]
    public void Animation_ActiveAfterBoundaryIsInclusiveWhenAlignedWithTheMaximumScrollOffset()
    {
        var document = Parse(Scroller + "<div id=target></div>");
        var scroller = document.GetElementById("scroller")!;
        var timeline = new ScrollTimeline(new ScrollTimelineOptions { Source = scroller });
        var target = document.GetElementById("target")!;
        Keyframe[] keyframes = [new Keyframe { Properties = { ["opacity"] = "0" } }, new Keyframe { Properties = { ["opacity"] = "0.5" } }];
        var whole = target.Animate(keyframes, new KeyframeAnimationOptions { Timeline = timeline });
        var half = target.Animate(keyframes, new KeyframeAnimationOptions { Timeline = timeline, RangeEnd = "50%" });

        // The end of the range is not the end of the scroll range: the active-after boundary is exclusive
        scroller.ScrollTop = 200;
        RunFrames();
        Assert.Null(half.Effect!.GetComputedTiming().Progress);

        // The end of the range is the maximum scroll offset: the effect applies there
        scroller.ScrollTop = 400;
        RunFrames();
        Assert.Equal(1, whole.Effect!.GetComputedTiming().Progress);

        // The alignment is only known with a playback rate of 1 or -1
        whole.PlaybackRate = 2;
        Assert.Equal(100, Percent(whole.CurrentTime));
        Assert.Null(whole.Effect!.GetComputedTiming().Progress);
    }

    [Theory]
    [InlineData("scroll()", "none", 1)]
    [InlineData("scroll()", "both", 1)]
    [InlineData("scroll()", "none", -1)]
    [InlineData("scroll()", "both", -1)]
    [InlineData("view()", "none", 1)]
    [InlineData("view()", "both", 1)]
    [InlineData("view()", "both", -1)]
    public void Animation_FinishedByTheScrollPosition_DoesNotRequestFrames(string timeline, string fill, int playbackRate)
    {
        var document = Parse($$"""
            <style>
              @keyframes k { from { opacity: 0 } to { opacity: 1 } }
              #scroller { height: 200px; overflow: auto }
              #target { animation: k linear {{fill}}; animation-timeline: {{timeline}} }
            </style>
            <div id=scroller><p id=target>t</p><div style="height: 1000px"></div></div>
            """);
        var scroller = document.GetElementById("scroller")!;
        RunFrames(5);
        var animation = Assert.Single(document.GetAnimations());
        var finished = 0;
        animation.AddEventListener("finish", _ => finished++);

        // The start time is aligned with the end of the range when the playback rate is negative: the animation always finishes
        // at the end of the range
        scroller.ScrollTop = 10;
        RunFrames(5);
        animation.UpdatePlaybackRate(playbackRate);
        RunFrames(5);
        Assert.Equal(AnimationPlayState.Running, animation.PlayState);
        scroller.ScrollTop = 5000;
        RunFrames(5);
        Assert.Equal(AnimationPlayState.Finished, animation.PlayState);
        Assert.Equal(1, finished);

        // The document is idle: the timing does not change until the next scroll
        var version = document.Animations.Version;
        RunFrames(20);
        Assert.Equal(version, document.Animations.Version);
        Assert.Null(_contexts.EventLoop.PromoteDueTimers());
        Assert.Equal(1, finished);

        // Scrolling back makes the animation run again, and finish again
        scroller.ScrollTop = 10;
        RunFrames(5);
        Assert.Equal(AnimationPlayState.Running, animation.PlayState);
        scroller.ScrollTop = 5000;
        RunFrames(5);
        Assert.Equal(AnimationPlayState.Finished, animation.PlayState);
        Assert.Equal(2, finished);

        // The document is idle too at the start of the range
        scroller.ScrollTop = 0;
        RunFrames(5);
        version = document.Animations.Version;
        RunFrames(20);
        Assert.Equal(version, document.Animations.Version);
        Assert.Null(_contexts.EventLoop.PromoteDueTimers());
    }

    [Fact]
    public void Animation_RangeNameNoneIsInvalid()
    {
        var document = Parse("<div id=target></div>");
        var target = document.GetElementById("target")!;
        Keyframe[] keyframes = [new Keyframe { Properties = { ["opacity"] = "0" } }];
        Assert.Throws<TypeErrorException>(() => target.Animate(keyframes, new KeyframeAnimationOptions { RangeStart = new TimelineRangeOffset { RangeName = "none", Offset = new CssUnitValue(10, "percent") } }));
    }

    [Fact]
    public void Animation_ActiveAfterBoundaryIsInclusiveAtTheMinimumScrollOffset()
    {
        // The subject is 50px high at the top of a 100px high scrollport: its contain range is [-50px, 0px], so the end of the
        // range is the minimum scroll offset
        var document = Parse("""
            <div id=scroller style='width: 100px; height: 100px; overflow: hidden'>
              <div id=subject style='height: 50px'></div>
              <div style='height: 450px'></div>
            </div>
            """);
        var scroller = document.GetElementById("scroller")!;
        var subject = document.GetElementById("subject")!;
        var timeline = new ViewTimeline(new ViewTimelineOptions { Subject = subject });
        Keyframe[] keyframes = [new Keyframe { Properties = { ["opacity"] = "0" } }, new Keyframe { Properties = { ["opacity"] = "0.5" } }];
        var contain = subject.Animate(keyframes, new KeyframeAnimationOptions { Timeline = timeline, RangeStart = "contain 0%", RangeEnd = "contain 100%" });
        var entry = subject.Animate(keyframes, new KeyframeAnimationOptions { Timeline = timeline, RangeStart = "entry 0%", RangeEnd = "entry 100%" });
        RunFrames();

        // The timeline is at its minimum timeline time: the active-after boundary is inclusive, whichever limit it is
        Assert.Equal(1, contain.Effect!.GetComputedTiming().Progress);

        // The entry range ends before the minimum scroll offset: the effect is in the after phase
        Assert.Null(entry.Effect!.GetComputedTiming().Progress);

        // The scroll offset is not a limit of the scroll range: the boundary is exclusive
        var exit = subject.Animate(keyframes, new KeyframeAnimationOptions { Timeline = timeline, RangeStart = "exit 0%", RangeEnd = "exit 50%" });
        scroller.ScrollTop = 25;
        RunFrames();
        Assert.Null(exit.Effect!.GetComputedTiming().Progress);
    }

    [Fact]
    public void ViewTimeline_InsetSequenceAcceptsKeywordStrings()
    {
        // The subject is at 300px in a 100px high scrollport: the cover range is [200px, 400px] with the auto insets
        var document = Parse("""
            <div id=scroller style='width: 100px; height: 100px; overflow: hidden'>
              <div style='height: 300px'></div>
              <div id=subject style='height: 100px'></div>
              <div style='height: 300px'></div>
            </div>
            """);
        var subject = document.GetElementById("subject")!;

        // The items are CSSKeywordish (https://github.com/w3c/csswg-drafts/issues/11477): a string is a keyword, compared
        // ASCII case-insensitively
        var timeline = new ViewTimeline(new ViewTimelineOptions { Subject = subject, Inset = new object[] { "auto", "AUTO" } });
        Assert.Equal(200d, ((CssUnitValue)timeline.StartOffset).Value);
        Assert.Equal(400d, ((CssUnitValue)timeline.EndOffset).Value);

        // The end inset moves the end edge of the visibility range: the cover range starts later
        timeline = new ViewTimeline(new ViewTimelineOptions { Subject = subject, Inset = new object[] { "auto", new CssUnitValue(10, "px") } });
        Assert.Equal(210d, ((CssUnitValue)timeline.StartOffset).Value);
        Assert.Equal(400d, ((CssUnitValue)timeline.EndOffset).Value);

        // A string in the sequence is not parsed as a length
        Assert.Throws<TypeErrorException>(() => new ViewTimeline(new ViewTimelineOptions { Subject = subject, Inset = new object[] { "10px" } }));
    }

    [Fact]
    public void ViewTimeline_ProgressIsTheVisibilityOfTheSubjectInTheScrollport()
    {
        // The subject is at 300px in a 100px high scrollport: the cover range is [200px, 400px]
        var document = Parse("""
            <div id=scroller style='width: 100px; height: 100px; overflow: hidden'>
              <div style='height: 300px'></div>
              <div id=subject style='height: 100px'></div>
              <div style='height: 300px'></div>
            </div>
            """);
        var scroller = document.GetElementById("scroller")!;
        var subject = document.GetElementById("subject")!;
        var timeline = new ViewTimeline(new ViewTimelineOptions { Subject = subject });
        Assert.Same(scroller, timeline.Source);
        Assert.Equal(200d, ((CssUnitValue)timeline.StartOffset).Value);
        Assert.Equal(400d, ((CssUnitValue)timeline.EndOffset).Value);
        Assert.Equal(-100, Percent(timeline.CurrentTime));

        scroller.ScrollTop = 300;
        RunFrames();
        Assert.Equal(50, Percent(timeline.CurrentTime));

        // The named ranges: contain is [300px, 300px] (the subject is as high as the scrollport)
        var animation = subject.Animate(
            [new Keyframe { Properties = { ["opacity"] = "0" } }, new Keyframe { Properties = { ["opacity"] = "1" } }],
            new KeyframeAnimationOptions { Timeline = timeline, RangeStart = "entry 0%", RangeEnd = "exit 100%" });
        RunFrames();
        Assert.Equal(0, Percent(animation.StartTime));
        Assert.Equal(100, DurationPercent(animation.Effect!.GetComputedTiming()));
        var range = Assert.IsType<TimelineRangeOffset>(animation.RangeStart.Value);
        Assert.Equal("entry", range.RangeName);
    }

    [Fact]
    public void ViewTimeline_SvgGraphicsElementSubjectUsesItsTransformedBoundingBox()
    {
        // The rect is at 300px (y=100 user units, scaled by the viewBox 2x, translated by 100px) and 100px high: the cover
        // range is [200px, 400px]
        var document = Parse("""
            <div id=scroller style='width: 100px; height: 100px; overflow: hidden'>
              <svg width=100 height=800 viewBox='0 0 50 400' style='display: block'>
                <rect id=subject x=0 y=100 width=10 height=50 transform='translate(0, 50)' />
              </svg>
            </div>
            """);
        var scroller = document.GetElementById("scroller")!;
        var subject = document.GetElementById("subject")!;
        var timeline = new ViewTimeline(new ViewTimelineOptions { Subject = subject });
        Assert.Same(scroller, timeline.Source);
        Assert.Equal(200d, ((CssUnitValue)timeline.StartOffset).Value);
        Assert.Equal(400d, ((CssUnitValue)timeline.EndOffset).Value);
    }

    [Fact]
    public void CssAnimation_NamedScrollTimeline()
    {
        var document = Parse("""
            <style>
              @keyframes grow { from { width: 0px } to { width: 100px } }
              #scroller { scroll-timeline: --t; width: 100px; height: 100px; overflow: hidden }
              #target { animation: grow linear; animation-timeline: --t }
            </style>
            <div id=scroller><div style='height: 500px'></div><div id=target></div></div>
            """);
        var scroller = document.GetElementById("scroller")!;
        var target = document.GetElementById("target")!;
        var animation = Assert.Single(target.GetAnimations());
        var timeline = Assert.IsType<ScrollTimeline>(animation.Timeline);
        Assert.Same(scroller, timeline.Source);

        RunFrames(2);
        scroller.ScrollTop = 100;
        RunFrames();
        Assert.Equal("25px", document.DefaultView!.GetComputedStyle(target).GetPropertyValue("width"));
    }

    [Fact]
    public void CssAnimation_TimelineScopeOfAPseudoElement()
    {
        var document = Parse("""
            <style>
              @keyframes grow { from { width: 0px } to { width: 100px } }
              #scroller { scroll-timeline: --t; width: 100px; height: 100px; overflow: hidden }
              .target::before { content: ''; display: block; width: 10px; animation: grow linear; animation-timeline: --t }
              #scoped::before { timeline-scope: --t }
            </style>
            <div id=scroller><div style='height: 500px'></div></div>
            <div id=scoped class=target></div>
            <div id=unscoped class=target></div>
            """);
        RunFrames(2);
        document.GetElementById("scroller")!.ScrollTop = 200;
        RunFrames();

        // The timeline-scope of the ::before limits the lookup to its own descendants: it has none
        var view = document.DefaultView!;
        Assert.Equal("50px", view.GetComputedStyle(document.GetElementById("unscoped")!, "::before").GetPropertyValue("width"));
        Assert.Equal("10px", view.GetComputedStyle(document.GetElementById("scoped")!, "::before").GetPropertyValue("width"));
    }

    // The scope of each declaration of the name is computed once, not for each animation that references the name
    [Fact(DisableParallelization = true)]
    public void CssAnimation_ManyReferencesToADeeplyScopedName_InLinearTime()
    {
        var document = Parse("""
            <style>
              @keyframes grow { from { width: 0px } to { width: 100px } }
              #scope { timeline-scope: --t }
              #scope div { scroll-timeline: --t }
              .target { width: 10px; animation: grow linear; animation-timeline: --t }
            </style>
            <div id=scope></div>
            <div id=targets></div>
            """);
        var scope = document.GetElementById("scope")!;
        var parent = scope;
        for (var i = 0; i < 1000; i++)
        {
            var div = document.CreateElement("div");
            parent.AppendChild(div);
            parent = div;
        }

        var inside = document.CreateElement("p");
        inside.ClassName = "target";
        scope.AppendChild(inside);
        var targets = document.GetElementById("targets")!;
        for (var i = 0; i < 2000; i++)
        {
            var target = document.CreateElement("div");
            target.ClassName = "target";
            targets.AppendChild(target);
        }

        var (animations, width) = CpuTimeBudget.Run("Resolving many references to a deeply scoped timeline name", TimeSpan.FromSeconds(10), () =>
        {
            RunFrames(2);
            return (inside.GetAnimations(), document.DefaultView!.GetComputedStyle(targets.LastElementChild!).GetPropertyValue("width"));
        });

        // The last timeline of the scope, in flat tree order, is the one of the deepest element; it is not visible outside the scope
        var timeline = Assert.IsType<ScrollTimeline>(Assert.Single(animations).Timeline);
        Assert.Same(parent, timeline.Source);
        Assert.Equal("10px", width);
    }

    [Fact]
    public void CssAnimation_NamedViewTimelineOfAPseudoElement()
    {
        var document = Parse("""
            <style>
              @keyframes grow { from { width: 0px } to { width: 100px } }
              body { timeline-scope: --v }
              #scroller { width: 100px; height: 100px; overflow: hidden }
              #scroller::after { content: ''; display: block; height: 100px; view-timeline: --v }
              #target { width: 10px; animation: grow linear; animation-timeline: --v }
            </style>
            <div id=scroller><div style='height: 100px'></div></div>
            <div id=target></div>
            """);
        RunFrames(2);
        var animation = Assert.Single(document.GetElementById("target")!.GetAnimations());
        var timeline = Assert.IsType<ViewTimeline>(animation.Timeline);
        Assert.Same(document.GetElementById("scroller"), timeline.Source);
    }

    [Fact]
    public void CssAnimation_UnresolvedTimelineNameHasNoEffect()
    {
        var document = Parse("""
            <style>
              @keyframes grow { from { width: 50px } to { width: 100px } }
              #target { width: 10px; animation: grow 1s linear; animation-timeline: --unknown }
            </style>
            <div id=target></div>
            """);
        var target = document.GetElementById("target")!;
        RunFrames(2);
        var animation = Assert.Single(target.GetAnimations());
        Assert.Null(animation.Timeline);
        Assert.Equal("10px", document.DefaultView!.GetComputedStyle(target).GetPropertyValue("width"));
    }

    [Fact]
    public void Feature_Disabled_TheScrollTimelinesOfTheStylesAreNoTimeline()
    {
        var document = Parse("""
            <style>
              @keyframes grow { from { width: 50px } to { width: 100px } }
              #target { animation: grow 1s linear; animation-timeline: scroll() }
            </style>
            <div id=target></div>
            """, new WebPlatformFeatures { ScrollDrivenAnimationsEnabled = false });
        var target = document.GetElementById("target")!;
        var animation = Assert.Single(target.GetAnimations());
        Assert.Null(animation.Timeline);
        Assert.Null(document.GetLayoutEngine().BoxTree);
    }

    [Fact]
    public void ContainRange_OfAStickySubject_IsBetweenItsEarliestAndLatestPositions()
    {
        // The subject sticks while its start edge (scroll positions 600px to 750px), then its end edge (850px to 1050px), coincide
        // with the edges of the scrollport
        var document = Parse("""
            <div id=scroller style='height: 500px; overflow: auto'>
              <div style='height: 550px'></div>
              <div style='height: 1050px'>
                <div style='height: 150px'></div>
                <div style='position: sticky; top: -150px; bottom: -150px; height: 700px'><div id=subject style='position: relative; top: 50px; height: 600px'></div></div>
              </div>
              <div style='height: 550px'></div>
            </div>
            """);
        var scroller = document.GetElementById("scroller")!;
        var subject = document.GetElementById("subject")!;
        var timeline = new ViewTimeline(new ViewTimelineOptions { Subject = subject });
        Keyframe[] keyframes = [new Keyframe { Properties = { ["opacity"] = "0" } }, new Keyframe { Properties = { ["opacity"] = "1" } }];
        _ = subject.Animate(keyframes, new KeyframeAnimationOptions { Timeline = timeline, RangeStart = "contain 0%", RangeEnd = "contain 100%", Fill = FillMode.Both });
        foreach (var (position, opacity) in new[] { (600, "0"), (825, "0.5"), (1050, "1") })
        {
            scroller.ScrollTop = position;
            RunFrames(2);
            Assert.Equal(opacity, document.DefaultView!.GetComputedStyle(subject).GetPropertyValue("opacity"));
        }
    }
}
