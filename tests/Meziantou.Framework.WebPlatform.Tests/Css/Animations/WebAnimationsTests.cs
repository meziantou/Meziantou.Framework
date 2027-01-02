using System.Globalization;
using Meziantou.Framework.WebPlatform.Animations;
using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Animations;

public sealed class WebAnimationsTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose() => _contexts.Dispose();

    private Document Load(string html)
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock });
        var document = context.Navigate("https://example.com/", _ => html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    /// <summary>Advances the clock and runs the tasks and the frames that are due.</summary>
    private void Advance(double milliseconds)
    {
        var remaining = milliseconds;
        while (remaining > 0)
        {
            var step = Math.Min(remaining, 1000d / 60);
            _clock.Advance(TimeSpan.FromMilliseconds(step));
            _contexts.EventLoop.RunUntilIdle();
            remaining -= step;
        }
    }

    private static Keyframe[] OpacityKeyframes() =>
    [
        new Keyframe { Properties = { ["opacity"] = "0" } },
        new Keyframe { Properties = { ["opacity"] = "1" } },
    ];

    [Fact]
    public void Animate_IsPendingUntilItsFirstFrameIsRendered()
    {
        var document = Load("<div id=target></div>");
        var animation = document.GetElementById("target")!.Animate(OpacityKeyframes(), 1000);
        Assert.True(animation.Pending);
        Assert.Equal(AnimationPlayState.Running, animation.PlayState);
        Assert.Null(animation.StartTime);
        Assert.Equal(0d, animation.CurrentTime!.Value.Value);
        Assert.False(animation.Ready.IsCompleted);

        // The first frame renders the animation at the time 0
        Advance(20);
        var firstFrame = (double)document.Timeline.CurrentTime!.Value.Value;
        Assert.True(animation.Pending);
        Assert.Equal(0d, animation.CurrentTime!.Value.Value);
        Assert.False(animation.Ready.IsCompleted);

        // The animation is ready at the next frame, and started at the time of the first one
        Advance(20);
        Assert.False(animation.Pending);
        Assert.True(animation.Ready.IsCompletedSuccessfully);
        Assert.Equal(firstFrame, (double)animation.StartTime!.Value.Value);
        Assert.Equal((double)document.Timeline.CurrentTime!.Value.Value - firstFrame, (double)animation.CurrentTime!.Value.Value);
        Assert.Same(document.Timeline, animation.Timeline);
    }

    [Theory]
    [InlineData("forwards", false)]
    [InlineData("forwards", true)]
    [InlineData("infinite", false)]
    [InlineData("infinite", true)]
    [InlineData("scroll", false)]
    public void Animate_RemovedElement_IsNotKeptByItsAnimation(string kind, bool removedFirst)
    {
        var document = Load("<!DOCTYPE html><style>.s { overflow: auto; height: 10px } p { height: 100px }</style><div id=parent></div>");
        var references = Enumerable.Range(0, 5).Select(_ => AnimateAndRemove()).ToArray();
        Advance(100);
        _ = document.DefaultView!.GetComputedStyle(document.DocumentElement!).GetPropertyValue("opacity");
        Advance(100);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        // (the last elements may be referenced by the stack or the caches of the last operations)
        Assert.InRange(references.Count(reference => reference.TryGetTarget(out _)), 0, 1);
        Assert.Empty(document.GetAnimations());
        GC.KeepAlive(document);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        WeakReference<Element> AnimateAndRemove()
        {
            var element = document.CreateElement("div");
            element.ClassName = "s";
            element.AppendChild(document.CreateElement("p"));
            document.GetElementById("parent")!.AppendChild(element);
            Advance(20);
            if (removedFirst)
            {
                element.Remove();
            }

            var options = kind switch
            {
                "infinite" => new KeyframeAnimationOptions { Duration = 10, Iterations = double.PositiveInfinity },
                "scroll" => new KeyframeAnimationOptions { Timeline = new ScrollTimeline(new ScrollTimelineOptions { Source = element }) },
                _ => new KeyframeAnimationOptions { Duration = 10, Fill = FillMode.Forwards },
            };
            element.Animate([new Keyframe { Properties = { ["opacity"] = "1" } }, new Keyframe { Properties = { ["opacity"] = "0" } }], options);
            Advance(50);
            element.Remove();
            return new WeakReference<Element>(element);
        }
    }

    [Fact]
    public void Animate_ElementRemovedThenInserted_StillHasTheEffectsOfItsAnimations()
    {
        var document = Load("<!DOCTYPE html><div id=parent><div id=target></div></div>");
        var parent = document.GetElementById("parent")!;
        var target = document.GetElementById("target")!;
        target.Animate([new Keyframe { Properties = { ["opacity"] = "1" } }, new Keyframe { Properties = { ["opacity"] = "0.25" } }], new KeyframeAnimationOptions { Duration = 10, Fill = FillMode.Forwards });
        var infinite = target.Animate([new Keyframe { Properties = { ["left"] = "0px" } }, new Keyframe { Properties = { ["left"] = "100px" } }], new KeyframeAnimationOptions { Duration = 1000, Iterations = double.PositiveInfinity });
        Advance(100);
        target.Remove();
        Advance(100);
        Assert.Equal(2, target.GetAnimations().Count);
        Assert.Null(_contexts.EventLoop.PromoteDueTimers()); // (no frame is requested)

        parent.AppendChild(target);
        Advance(20);
        infinite.CurrentTime = 100;
        Advance(100);
        var style = document.DefaultView!.GetComputedStyle(target);
        Assert.Equal("0.25", style.Opacity);
        Assert.InRange(GetLeft(), 18, 22);
        Advance(100);
        Assert.InRange(GetLeft(), 28, 32);
        Assert.Equal(2, document.GetAnimations().Count);

        double GetLeft() => double.Parse(style.Left.AsSpan()[..^2], CultureInfo.InvariantCulture);
    }

    [Fact]
    public void Animate_ElementsInsertedInAShadowTree_StillHaveTheEffectsOfTheirAnimations()
    {
        var document = Load("<!DOCTYPE html><div id=parent></div>");
        var host = document.CreateElement("div");
        var shadowRoot = host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        shadowRoot.InnerHtml = "<p><b></b></p>";
        var target = shadowRoot.QuerySelector("b")!;
        target.Animate([new Keyframe { Properties = { ["left"] = "0px" } }, new Keyframe { Properties = { ["left"] = "100px" } }], new KeyframeAnimationOptions { Duration = 1000, Iterations = double.PositiveInfinity });
        Advance(100);
        Assert.Null(_contexts.EventLoop.PromoteDueTimers()); // (no frame is requested)

        document.GetElementById("parent")!.AppendChild(host);
        Assert.NotNull(_contexts.EventLoop.PromoteDueTimers());
        Advance(100);
        Assert.InRange(double.Parse(document.DefaultView!.GetComputedStyle(target).Left.AsSpan()[..^2], CultureInfo.InvariantCulture), 15, 25);
    }

    [Fact(DisableParallelization = true)]
    public void Animate_ManyDisconnectedElements_AreInsertedInLinearTime()
    {
        const int Count = 50_000;
        var document = Load("<!DOCTYPE html><div id=parent></div>");
        var parent = document.GetElementById("parent")!;
        var elements = new Element[Count];
        for (var i = 0; i < elements.Length; i++)
        {
            elements[i] = document.CreateElement("p");
            elements[i].Animate(OpacityKeyframes(), new KeyframeAnimationOptions { Duration = 1000, Iterations = double.PositiveInfinity });
        }

        Advance(50);
        Assert.Null(_contexts.EventLoop.PromoteDueTimers()); // (no animation runs)
        CpuTimeBudget.Run("Inserting many elements whose animations are suspended", TimeSpan.FromSeconds(3), () =>
        {
            foreach (var element in elements)
            {
                parent.AppendChild(element);
            }

            return 0;
        });
        Assert.Equal(Count, document.GetAnimations().Count);
    }

    [Fact]
    public void Animate_RemovedElement_FiresTheFinishEvent()
    {
        var document = Load("<!DOCTYPE html><div id=target></div>");
        var count = 0;
        Run();
        Advance(20);
        document.GetElementById("target")!.Remove();
        Advance(20);
        GC.Collect();
        Advance(200);
        Assert.Equal(1, count);

        void Run() => document.GetElementById("target")!.Animate([new Keyframe { Properties = { ["opacity"] = "0" } }], new KeyframeAnimationOptions { Duration = 100 }).OnFinish = _ => count++;
    }

    /// <summary>Returns the bytes allocated by the computation of a property of an element, once the code is warmed up.</summary>
    private static long MeasureComputation(Document document, Element element, string property)
    {
        var style = document.DefaultView!.GetComputedStyle(element);
        var allocated = 0L;
        for (var i = 0; i < 4; i++)
        {
            element.SetAttribute("style", "left: " + i.ToString(CultureInfo.InvariantCulture) + "px");
            var before = GC.GetAllocatedBytesForCurrentThread();
            _ = style.GetPropertyValue(property);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }

        return allocated;
    }

    [Theory]
    [InlineData("opacity")]
    [InlineData("transform")]
    public void Animate_ManyKeyframes_OnlyTheValuesOfTheIntervalAreComputed(string property)
    {
        var small = Measure(10);
        var large = Measure(1000);
        Assert.True(large < small * 1.5, $"{small} bytes with 10 keyframes, {large} bytes with 1,000 keyframes");

        long Measure(int count)
        {
            var document = Load("<!DOCTYPE html><div id=target></div>");
            var target = document.GetElementById("target")!;
            var animation = target.Animate(Enumerable.Range(0, count).Select(i => new Keyframe
            {
                Properties = { [property] = property == "opacity" ? (i / (double)count).ToString(CultureInfo.InvariantCulture) : string.Create(CultureInfo.InvariantCulture, $"translateX({i}px) scale(2)") },
            }), 1000);
            animation.Pause();
            animation.CurrentTime = 500;
            return MeasureComputation(document, target, property);
        }
    }

    [Theory]
    [InlineData("linear", 0d, "3px")] // (the last keyframe at 0)
    [InlineData("linear", 125d, "4px")]
    [InlineData("linear", 250d, "5px")]
    [InlineData("linear", 500d, "7px")] // (between the last keyframe at 25% and the first one at 75%)
    [InlineData("linear", 750d, "9px")]
    [InlineData("linear", 1000d, "21px")] // (the last keyframe at 100%)
    [InlineData("cubic-bezier(0.5, -1, 0.5, 2)", 100d, "1px")] // (a negative progress: the first keyframe)
    [InlineData("cubic-bezier(0.5, -1, 0.5, 2)", 900d, "21px")] // (a progress greater than 1: the last keyframe)
    public void Animate_KeyframesAtTheSameOffset(string easing, double time, string expected)
    {
        var document = Load("<!DOCTYPE html><div id=target></div>");
        var target = document.GetElementById("target")!;
        var animation = target.Animate(
        [
            new Keyframe { Offset = 0, Properties = { ["left"] = "1px" } },
            new Keyframe { Offset = 0, Properties = { ["left"] = "2px" } },
            new Keyframe { Offset = 0, Properties = { ["left"] = "3px" } },
            new Keyframe { Offset = 0.25, Properties = { ["left"] = "5px" } },
            new Keyframe { Offset = 0.5, Properties = { ["top"] = "100px" } },
            new Keyframe { Offset = 0.75, Properties = { ["left"] = "9px" } },
            new Keyframe { Offset = 1, Properties = { ["left"] = "11px" } },
            new Keyframe { Offset = 1, Properties = { ["left"] = "21px" } },
        ], new KeyframeAnimationOptions { Duration = 1000, Easing = easing, Fill = FillMode.Both });
        animation.Pause();
        animation.CurrentTime = time;
        Assert.Equal(expected, document.GetStyleEngine().GetStyle(target).GetComputedValue("left"));
    }

    [Fact]
    public void Animate_AdditiveTransforms_AreAppendedToTheTransformsBelow()
    {
        var document = Load("<!DOCTYPE html><div id=target style='transform: scale(2)'></div>");
        var target = document.GetElementById("target")!;
        Add(CompositeOperation.Add, "translateX(0px)", "translateX(10px)");
        Assert.Equal("scale(2) translateX(5px)", Compute());

        // The functions without common primitive are interpolated as a matrix, after the functions of the underlying value
        Add(CompositeOperation.Add, "translateX(4px)", "translateX(4px) scale(1)");
        Assert.Equal("scale(2) translateX(5px) translateX(4px) scale(1)", Compute());
        Add(CompositeOperation.Add, "matrix(1, 0, 0, 1, 2, 0)", "translateX(8px)");
        Assert.Equal("scale(2) translateX(5px) translateX(4px) scale(1) matrix(1, 0, 0, 1, 5, 0)", Compute());

        // A neutral keyframe is the underlying value
        target.Animate([new Keyframe { Offset = 1, Properties = { ["transform"] = "rotate(10deg)" }, Composite = CompositeOperationOrAuto.Add }], Options(CompositeOperation.Replace)).CurrentTime = 500;
        Assert.Equal("scale(2) translateX(5px) translateX(4px) scale(1) matrix(1, 0, 0, 1, 5, 0) rotate(5deg)", Compute());

        // The accumulation combines the functions, and a singular matrix cannot be interpolated: neither can a list that starts with it
        Add(CompositeOperation.Accumulate, "scale(2)", "scale(2)");
        Assert.StartsWith("scale(3) translateX(5px)", Compute(), StringComparison.Ordinal);
        Add(CompositeOperation.Replace, "matrix(0, 0, 0, 0, 0, 0)", "matrix(0, 0, 0, 0, 0, 0)");
        Add(CompositeOperation.Add, "translateX(4px)", "translateX(8px)");
        Assert.Equal("matrix(0, 0, 0, 0, 0, 0) translateX(8px)", Compute());

        void Add(CompositeOperation composite, string from, string to) =>
            target.Animate([new Keyframe { Properties = { ["transform"] = from } }, new Keyframe { Properties = { ["transform"] = to } }], Options(composite)).CurrentTime = 500;

        static KeyframeAnimationOptions Options(CompositeOperation composite) => new() { Duration = 1000, Composite = composite };

        string Compute() => document.GetStyleEngine().GetStyle(target).GetComputedValue("transform");
    }

    [Fact]
    public void Animate_ManyAdditiveTransforms_InLinearMemory()
    {
        var small = Measure(20);
        var large = Measure(400);
        Assert.True(large < small * 40, $"{small} bytes with 20 animations, {large} bytes with 400 animations");

        long Measure(int count)
        {
            var document = Load("<!DOCTYPE html><div id=target></div>");
            var target = document.GetElementById("target")!;
            for (var i = 0; i < count; i++)
            {
                target.Animate([new Keyframe { Properties = { ["transform"] = "rotate(1deg)" } }, new Keyframe { Properties = { ["transform"] = "translateX(2px)" } }], new KeyframeAnimationOptions { Duration = 1000, Composite = CompositeOperation.Add });
            }

            return MeasureComputation(document, target, "transform");
        }
    }

    [Theory]
    [InlineData("margin-inline-start", "margin", "100px")]
    [InlineData("margin-inline", "margin", "200px")]
    [InlineData("margin-inline", "margin-left", "200px")]
    public void Animate_LogicalAndPhysicalConflicts_LonghandsWinThenPhysicalProperties(string logical, string physical, string expected)
    {
        var document = Load("<div id=target></div>");
        var target = document.GetElementById("target")!;
        _ = target.Animate([new Keyframe { Properties = { [logical] = "100px", [physical] = "200px" } }], new KeyframeAnimationOptions { Duration = 1, Easing = "step-start" });

        Assert.Equal(expected, document.DefaultView!.GetComputedStyle(target).GetPropertyValue("margin-left"));
    }

    [Fact]
    public void Animate_TargetOfADocumentWithoutBrowsingContext_StaysPendingAndAppliesOnceAdopted()
    {
        var document = Load("<div id=host></div>");
        var other = document.Implementation.CreateHtmlDocument("");
        var target = other.CreateElement("div");
        other.Body!.AppendChild(target);
        var animation = target.Animate(OpacityKeyframes(), 1000);
        animation.Timeline = document.Timeline;
        Advance(100);
        Assert.True(animation.Pending);

        document.GetElementById("host")!.AppendChild(target);
        Assert.Equal("0", document.DefaultView!.GetComputedStyle(target).GetPropertyValue("opacity"));
    }

    [Fact]
    public void Animate_FinishesAndFiresTheFinishEvent()
    {
        var document = Load("<div id=target></div>");
        var animation = document.GetElementById("target")!.Animate(OpacityKeyframes(), 100);
        var events = new List<string>();
        animation.OnFinish = e => events.Add(e.Type);
        Advance(200);
        Assert.Equal(AnimationPlayState.Finished, animation.PlayState);
        Assert.Equal(100d, animation.CurrentTime!.Value.Value);
        Assert.True(animation.Finished.IsCompletedSuccessfully);
        Assert.Equal(["finish"], events);
    }

    [Fact]
    public void Pause_HoldsTheCurrentTime()
    {
        var document = Load("<div id=target></div>");
        var animation = document.GetElementById("target")!.Animate(OpacityKeyframes(), 1000);
        animation.Pause();
        animation.CurrentTime = 500;
        Assert.Equal(AnimationPlayState.Paused, animation.PlayState);
        Assert.False(animation.Pending);
        Advance(100);
        Assert.Equal(500d, animation.CurrentTime!.Value.Value);

        var timing = animation.Effect!.GetComputedTiming();
        Assert.Equal(0.5, timing.Progress);
        Assert.Equal(0d, timing.CurrentIteration);
    }

    [Fact]
    public void Cancel_RejectsTheFinishedPromise()
    {
        var document = Load("<div id=target></div>");
        var animation = document.GetElementById("target")!.Animate(OpacityKeyframes(), 1000);
        var finished = animation.Finished;
        var events = new List<string>();
        animation.OnCancel = e => events.Add(e.Type);
        animation.Cancel();
        Assert.Equal(AnimationPlayState.Idle, animation.PlayState);
        Assert.True(finished.IsFaulted);
        Assert.NotSame(finished, animation.Finished);
        Advance(20);
        Assert.Equal(["cancel"], events);
    }

    [Fact]
    public void GetComputedTiming_PhasesAndFill()
    {
        var document = Load("<div id=target></div>");
        var effect = new KeyframeEffect(document.GetElementById("target"), OpacityKeyframes(), new KeyframeEffectOptions { Delay = 100, Duration = 1000, Iterations = 2, Direction = PlaybackDirection.Alternate, Fill = FillMode.Both });
        var animation = new Animation(effect, document.Timeline);
        animation.CurrentTime = 0;
        Assert.Equal(0d, effect.GetComputedTiming().Progress); // before phase, filling backwards
        animation.CurrentTime = 1350;
        var timing = effect.GetComputedTiming();
        Assert.Equal(1d, timing.CurrentIteration);
        Assert.Equal(0.75, timing.Progress!.Value, 1e-9); // alternate: the second iteration plays backwards
        Assert.Equal(2100d, timing.EndTime.Value);
        Assert.Equal(2000d, timing.ActiveDuration.Value);
        animation.CurrentTime = 5000;
        Assert.Equal(0d, effect.GetComputedTiming().Progress); // after phase, filling forwards
    }

    [Fact]
    public void UpdateTiming_InvalidValues_Throw()
    {
        var document = Load("<div id=target></div>");
        var effect = new KeyframeEffect(document.GetElementById("target"), OpacityKeyframes());
        Assert.Throws<TypeErrorException>(() => effect.UpdateTiming(new OptionalEffectTiming { Duration = -1 }));
        Assert.Throws<TypeErrorException>(() => effect.UpdateTiming(new OptionalEffectTiming { Duration = "foo" }));
        Assert.Throws<TypeErrorException>(() => effect.UpdateTiming(new OptionalEffectTiming { Easing = "bounce" }));
        Assert.Throws<TypeErrorException>(() => effect.UpdateTiming(new OptionalEffectTiming { Easing = "linear(1 0% 100%)" }));
        Assert.Throws<TypeErrorException>(() => effect.UpdateTiming(new OptionalEffectTiming { Easing = "steps(2.0)" }));
        Assert.Throws<TypeErrorException>(() => effect.UpdateTiming(new OptionalEffectTiming { Iterations = -1 }));
        effect.UpdateTiming(new OptionalEffectTiming { Easing = "steps(2, end)", Duration = 10 });
        Assert.Equal("steps(2)", effect.GetTiming().Easing);
        Assert.Equal(10d, effect.GetTiming().Duration.Value);
    }

    // The computed value is parsed again for the CSS animations: the number of steps is always written as an integer
    [Theory]
    [InlineData("steps(calc(infinity))", "steps(2147483647)")]
    [InlineData("steps(1000000000000000000000, jump-both)", "steps(2147483647, jump-both)")]
    [InlineData("steps(2214798364847483)", "steps(2147483647)")]
    [InlineData("steps(calc(-infinity), jump-none)", "steps(2, jump-none)")]
    [InlineData("STEPS(1000000000000000000000), cubic-bezier(0.123456789, 0, 1, 1)", "steps(2147483647), cubic-bezier(0.123457, 0, 1, 1)")]
    public void CssAnimation_LargeNumberOfSteps(string easing, string expected)
    {
        var document = Load("<style>@keyframes a { from { opacity: 0 } to { opacity: 1 } } #target { animation: a 1s; animation-timing-function: " + easing + " }</style><div id=target></div>");
        var target = document.GetElementById("target")!;
        Assert.Equal(expected, document.DefaultView!.GetComputedStyle(target).GetPropertyValue("animation-timing-function"));
        var effect = Assert.IsType<KeyframeEffect>(Assert.Single(document.GetAnimations()).Effect);
        var keyframeEasing = expected[..(expected.IndexOf(')', StringComparison.Ordinal) + 1)];
        Assert.Equal([keyframeEasing, keyframeEasing], effect.GetKeyframes().Select(keyframe => keyframe.Easing));
    }

    [Fact]
    public void Keyframes_ComputedOffsetsAndInvalidValues()
    {
        var document = Load("<div id=target></div>");
        var effect = new KeyframeEffect(document.GetElementById("target"),
        [
            new Keyframe { Properties = { ["left"] = "10px", ["foo"] = "1" } },
            new Keyframe { Properties = { ["left"] = "invalid" } },
            new Keyframe { Offset = 0.8, Properties = { ["margin"] = "10px" } },
            new Keyframe { Properties = { ["left"] = "20px" } },
        ]);

        var keyframes = effect.GetKeyframes();
        Assert.Equal([0d, 0.4, 0.8, 1d], keyframes.Select(k => k.ComputedOffset));
        Assert.Equal("10px", keyframes[0].Properties["left"]);
        Assert.Empty(keyframes[1].Properties);
        Assert.Equal("10px", keyframes[2].Properties["margin"]);
        Assert.Throws<TypeErrorException>(() => effect.SetKeyframes([new Keyframe { Offset = 0.5 }, new Keyframe { Offset = 0.2 }]));
        Assert.Throws<TypeErrorException>(() => effect.SetKeyframes([new Keyframe { Offset = 1.5 }]));
    }

    [Fact]
    public void GetAnimations_ReturnsTheRelevantAnimations()
    {
        var document = Load("<div id=parent><div id=target></div></div>");
        var target = document.GetElementById("target")!;
        var animation1 = target.Animate(OpacityKeyframes(), 1000);
        var animation2 = target.Animate(OpacityKeyframes(), new KeyframeAnimationOptions { Duration = 1000, PseudoElement = "::before" });
        Assert.Equal([animation1], target.GetAnimations());
        Assert.Equal([animation2], target.GetAnimations(new GetAnimationsOptions { PseudoElement = "::before" }));
        Assert.Equal([animation1, animation2], document.GetElementById("parent")!.GetAnimations(new GetAnimationsOptions { Subtree = true }));
        Assert.Equal([animation1, animation2], document.GetAnimations());

        animation1.Finish();
        Assert.Equal([animation2], document.GetAnimations());
    }

    [Fact]
    public void Timeline_IsTheTimeOfTheFrames()
    {
        var document = Load("<div></div>");
        var time = document.Timeline.CurrentTime!.Value.Value;
        Assert.Equal(time, document.Timeline.CurrentTime!.Value.Value);
        double? frameTime = null;
        document.DefaultView!.RequestAnimationFrame(t => frameTime = t);
        Advance(20);
        Assert.NotNull(frameTime);
        Assert.Equal(frameTime, (double)document.Timeline.CurrentTime!.Value.Value);
    }

    [Fact]
    public void Animate_InAnimationFrameCallback_StartsAtTheTimeOfTheFrame()
    {
        var document = Load("<div id=target></div>");
        var target = document.GetElementById("target")!;
        Animation? animation = null;
        double? frameTime = null;
        document.DefaultView!.RequestAnimationFrame(t =>
        {
            frameTime = t;
            animation = target.Animate(OpacityKeyframes(), 1000);
        });
        Advance(20);
        Assert.NotNull(animation);
        Assert.True(animation.Pending);

        Advance(20);
        Assert.False(animation.Pending);
        Assert.Equal(frameTime, (double)animation.StartTime!.Value.Value);
    }

    private static string GetComputed(Element element, string property, string? pseudoElement = null) =>
        element.OwnerDocument!.DefaultView!.GetComputedStyle(element, pseudoElement).GetPropertyValue(property);

    private static Animation AnimateAt(Element element, Keyframe[] keyframes, double currentTime, KeyframeAnimationOptions? options = null)
    {
        var animation = element.Animate(keyframes, options ?? new KeyframeAnimationOptions { Duration = 1000, Fill = FillMode.Forwards });
        animation.Pause();
        animation.CurrentTime = currentTime;
        return animation;
    }

    [Fact]
    public void ComputedStyle_ReflectsTheAnimation()
    {
        var document = Load("<div id=target style='width: 50px'></div>");
        var target = document.GetElementById("target")!;
        var animation = AnimateAt(target, [new Keyframe { Properties = { ["width"] = "0px" } }, new Keyframe { Properties = { ["width"] = "100px" } }], 250);
        Assert.Equal("25px", GetComputed(target, "width"));

        animation.CurrentTime = 750;
        Assert.Equal("75px", GetComputed(target, "width"));

        animation.Cancel();
        Assert.Equal("50px", GetComputed(target, "width"));
    }

    [Fact]
    public void ComputedStyle_NeutralKeyframesUseTheUnderlyingValue()
    {
        var document = Load("<div id=target style='margin-left: 100px'></div>");
        var target = document.GetElementById("target")!;
        AnimateAt(target, [new Keyframe { Properties = { ["margin-left"] = "200px" } }], 500);
        Assert.Equal("150px", GetComputed(target, "margin-left"));
    }

    [Fact]
    public void ComputedStyle_ImportantDeclarationsWinOverAnimations()
    {
        var document = Load("<div id=target style='width: 50px !important; height: 10px'></div>");
        var target = document.GetElementById("target")!;
        AnimateAt(target, [new Keyframe { Properties = { ["width"] = "0px", ["height"] = "0px" } }, new Keyframe { Properties = { ["width"] = "100px", ["height"] = "100px" } }], 500);
        Assert.Equal("50px", GetComputed(target, "width"));
        Assert.Equal("50px", GetComputed(target, "height"));
    }

    [Fact]
    public void ComputedStyle_InheritsTheAnimatedValues()
    {
        var document = Load("<div id=parent><span id=child style='margin-left: 1em'></span></div>");
        var parent = document.GetElementById("parent")!;
        AnimateAt(parent, [new Keyframe { Properties = { ["font-size"] = "10px", ["color"] = "black" } }, new Keyframe { Properties = { ["font-size"] = "20px", ["color"] = "rgb(0, 0, 200)" } }], 500);
        var child = document.GetElementById("child")!;
        Assert.Equal("15px", GetComputed(child, "font-size"));
        Assert.Equal("15px", GetComputed(child, "margin-left"));
        Assert.Equal("rgb(0, 0, 100)", GetComputed(child, "color"));
    }

    [Fact]
    public void ComputedStyle_KeyframesWithVariablesAndRelativeUnits()
    {
        var document = Load("<div id=target style='--to: 40px; font-size: 10px'></div>");
        var target = document.GetElementById("target")!;
        AnimateAt(target, [new Keyframe { Properties = { ["width"] = "2em" } }, new Keyframe { Properties = { ["width"] = "var(--to)" } }], 500);
        Assert.Equal("30px", GetComputed(target, "width"));
    }

    [Fact]
    public void ComputedStyle_CompositeAddAndOrder()
    {
        var document = Load("<div id=target style='margin-left: 10px'></div>");
        var target = document.GetElementById("target")!;
        AnimateAt(target, [new Keyframe { Properties = { ["margin-left"] = "100px" } }, new Keyframe { Properties = { ["margin-left"] = "100px" } }], 500);
        AnimateAt(target, [new Keyframe { Properties = { ["margin-left"] = "5px" } }, new Keyframe { Properties = { ["margin-left"] = "5px" } }], 500, new KeyframeAnimationOptions { Duration = 1000, Composite = CompositeOperation.Add });
        Assert.Equal("105px", GetComputed(target, "margin-left"));
    }

    [Fact]
    public void ComputedStyle_LogicalProperties()
    {
        var document = Load("<div id=target style='direction: rtl'></div>");
        var target = document.GetElementById("target")!;
        AnimateAt(target, [new Keyframe { Properties = { ["margin-inline-start"] = "0px" } }, new Keyframe { Properties = { ["margin-inline-start"] = "100px" } }], 500);
        Assert.Equal("50px", GetComputed(target, "margin-right"));
        Assert.Equal("0px", GetComputed(target, "margin-left"));
    }

    [Fact]
    public void ComputedStyle_PseudoElement()
    {
        var document = Load("<style>#target::before { content: 'a' }</style><div id=target></div>");
        var target = document.GetElementById("target")!;
        AnimateAt(target, [new Keyframe { Properties = { ["opacity"] = "0" } }, new Keyframe { Properties = { ["opacity"] = "1" } }], 500, new KeyframeAnimationOptions { Duration = 1000, PseudoElement = "::before" });
        Assert.Equal("0.5", GetComputed(target, "opacity", "::before"));
        Assert.Equal("1", GetComputed(target, "opacity"));
    }

    [Fact]
    public void ComputedStyle_CustomProperties()
    {
        var document = Load("<div id=target></div>");
        var target = document.GetElementById("target")!;
        AnimateAt(target, [new Keyframe { Properties = { ["--x"] = "a" } }, new Keyframe { Properties = { ["--x"] = "b" } }], 600);
        Assert.Equal("b", GetComputed(target, "--x"));
    }

    [Fact]
    public void ComputedStyle_RunningAnimationAdvancesWithTheFrames()
    {
        var document = Load("<div id=target></div>");
        var target = document.GetElementById("target")!;
        target.Animate([new Keyframe { Properties = { ["opacity"] = "0" } }, new Keyframe { Properties = { ["opacity"] = "1" } }], 1000);
        Assert.Equal("0", GetComputed(target, "opacity"));
        Advance(20);
        var first = double.Parse(GetComputed(target, "opacity"), System.Globalization.CultureInfo.InvariantCulture);
        Advance(500);
        var second = double.Parse(GetComputed(target, "opacity"), System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(second > first, $"{second} > {first}");
        Advance(1000);
        Assert.Equal("1", GetComputed(target, "opacity"));
    }

    [Fact]
    public void CommitStyles_WritesTheAnimatedValuesToTheStyleAttribute()
    {
        var document = Load("<div id=target></div>");
        var target = document.GetElementById("target")!;
        var animation = AnimateAt(target, [new Keyframe { Properties = { ["width"] = "0px" } }, new Keyframe { Properties = { ["width"] = "100px" } }], 300);
        animation.CommitStyles();
        animation.Cancel();
        Assert.Equal("width: 30px;", target.GetAttribute("style"));
        Assert.Equal("30px", GetComputed(target, "width"));
    }

    [Theory]
    [InlineData("scaleX(1)", "scaleX(2)", "scaleX(1.5)")]
    [InlineData("scaleX(2)", "scaleY(2)", "scale(1.5)")]
    [InlineData("translate(50px, 0px)", "translate(100px, 0px)", "translate(75px)")]
    [InlineData("translateY(0%)", "translateX(50%)", "translate(25%)")]
    [InlineData("translate3d(0, 0, -50px)", "translateZ(50px)", "translate3d(0px, 0px, 0px)")]
    [InlineData("skewX(0deg)", "skewX(60deg)", "skewX(30deg)")]
    public void CommitStyles_Transform_WritesTheShortestFormOfTheFunctions(string from, string to, string expected)
    {
        var document = Load("<div id=target></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        var animation = AnimateAt(target, [new Keyframe { Properties = { ["transform"] = from } }, new Keyframe { Properties = { ["transform"] = to } }], 500);
        animation.CommitStyles();
        animation.Cancel();
        Assert.Equal(expected, target.Style.Transform);
    }

    [Fact]
    public void CommitStyles_PseudoElement_Throws()
    {
        var document = Load("<div id=target></div>");
        var target = document.GetElementById("target")!;
        var animation = AnimateAt(target, OpacityKeyframes(), 300, new KeyframeAnimationOptions { Duration = 1000, PseudoElement = "::before" });
        Assert.Equal("NoModificationAllowedError", Assert.Throws<DomException>(animation.CommitStyles).Name);
    }

    [Fact]
    public void GetKeyframes_OfAnEffectDetachedFromACssAnimation()
    {
        var document = Load("<style>@keyframes a { to { color: rgb(255, 0, 0) } }</style><div id=target style='color: rgb(0, 0, 255); animation: a 100s'></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        var animation = target.GetAnimations().Single();
        var effect = (KeyframeEffect)animation.Effect!;
        Assert.Equal(["rgb(0, 0, 255)", "rgb(255, 0, 0)"], effect.GetKeyframes().Select(keyframe => keyframe.Properties["color"]));

        // The generated keyframes belong to the CSS animation
        animation.Effect = null;
        Assert.Equal(["rgb(255, 0, 0)"], effect.GetKeyframes().Select(keyframe => keyframe.Properties["color"]));
        target.Style.SetProperty("color", "rgb(0, 128, 0)");
        Assert.Equal(["rgb(255, 0, 0)"], new Animation(effect, document.Timeline).Effect is KeyframeEffect moved ? moved.GetKeyframes().Select(keyframe => keyframe.Properties["color"]) : []);
    }

    [Theory]
    [InlineData("transform: translate(var(--x), 0)", "transform", "translate(100px)")]
    [InlineData("margin-top: var(--x)", "margin-top", "100px")]
    [InlineData("margin: var(--x)", "margin-bottom", "100px")]
    [InlineData("--custom: 1; margin-top: 2em", "margin-top", "20px")]
    public void GetKeyframes_OfACssAnimation_AreComputed(string declarations, string property, string expected)
    {
        var document = Load("<style>:root { --x: 100px } @keyframes a { to { " + declarations + " } }</style><div id=target style='font-size: 10px; animation: a 100s'></div>");
        var keyframes = ((KeyframeEffect)document.GetElementById("target")!.GetAnimations().Single().Effect!).GetKeyframes();
        Assert.Equal(expected, keyframes[^1].Properties[property]);
        Assert.DoesNotContain("--custom", keyframes[^1].Properties.Keys);
    }
}
