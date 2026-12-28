using Meziantou.Framework.WebPlatform.Animations;
using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css.Animations;

public sealed class CssTransitionsTests : IDisposable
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

    private static string GetComputed(Element element, string property) =>
        element.OwnerDocument!.DefaultView!.GetComputedStyle(element).GetPropertyValue(property);

    [Fact]
    public void InterpolationTestCommonPattern()
    {
        // css/support/interpolation-testcommon.js: the start value is flushed, then the transition starts with a negative delay
        var document = Load("<div id=target style='width: 0px'></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        Assert.Equal("0px", GetComputed(target, "width"));
        target.Style.TransitionDuration = "100s";
        target.Style.TransitionDelay = "-50s";
        target.Style.TransitionTimingFunction = "linear";
        target.Style.TransitionProperty = "width";
        target.Style.SetProperty("width", "100px");
        Assert.Equal("50px", GetComputed(target, "width"));
        var transition = Assert.IsType<CssTransition>(Assert.Single(target.GetAnimations()));
        Assert.Equal("width", transition.TransitionProperty);
    }

    [Fact]
    public void RepeatedReversals_KeepTheEffectStackOfTheTargetBounded()
    {
        var document = Load("<div id=target style='width: 0px; transition: width 100ms linear'></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        GetComputed(target, "width");
        for (var i = 0; i < 50; i++)
        {
            target.Style.SetProperty("width", i % 2 == 0 ? "100px" : "0px");
            Advance(1000d / 60);
        }

        // (the canceled and completed transitions leave the effect stack of their target)
        Assert.InRange(document.AnimationsOrNull?.GetElementAnimations(target)?.Get(pseudoElement: null)?.Count ?? 0, 0, 1);
    }

    [Fact]
    public void LoadEventHandler_StartsTransitionFromTheStylesComputedOnceTheDocumentIsParsed()
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock });
        var document = context.Navigate("https://example.com/", _ => "<div id=target style='width: 0px; transition: width 100s linear'></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        document.DefaultView!.AddEventListener("load", _ => target.Style.SetProperty("width", "100px"));
        _contexts.EventLoop.RunUntilIdle();

        var transition = Assert.IsType<CssTransition>(Assert.Single(target.GetAnimations()));
        Assert.Equal("width", transition.TransitionProperty);
    }

    [Fact]
    public void CompletedTransition_LeavesTheEffectStackOfItsTarget()
    {
        var document = Load("<div id=target style='width: 0px; transition: width 100ms linear'></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        var ended = 0;
        target.AddEventListener("transitionend", _ => ended++);
        GetComputed(target, "width");
        target.Style.SetProperty("width", "100px");
        var transition = Assert.IsType<CssTransition>(Assert.Single(target.GetAnimations()));
        Advance(200);

        Assert.Equal(1, ended);
        Assert.Equal(AnimationPlayState.Finished, transition.PlayState);
        Assert.Null(document.AnimationsOrNull?.GetElementAnimations(target));
        Assert.Equal("100px", GetComputed(target, "width"));

        // (seeking the completed transition registers its effect again)
        transition.CurrentTime = 50;
        Assert.Equal("50px", GetComputed(target, "width"));
    }

    [Fact]
    public void CanceledTransition_AppliesAgainWhenPlayed()
    {
        var document = Load("<div id=target style='width: 0px; transition: width 100ms linear'></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        GetComputed(target, "width");
        target.Style.SetProperty("width", "100px");
        var transition = Assert.IsType<CssTransition>(Assert.Single(target.GetAnimations()));
        transition.Cancel();
        Assert.Equal(AnimationPlayState.Idle, transition.PlayState);
        Assert.Null(document.AnimationsOrNull?.GetElementAnimations(target));
        Assert.Equal("100px", GetComputed(target, "width"));

        transition.Play();
        Assert.Equal("0px", GetComputed(target, "width"));
        Assert.Same(transition, Assert.Single(target.GetAnimations()));
    }

    [Fact]
    public void TransitionAll()
    {
        var document = Load("<div id=target style='color: black; opacity: 1'></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        GetComputed(target, "color");
        target.Style.SetProperty("transition", "all 100s linear -50s");
        target.Style.SetProperty("color", "rgb(0, 0, 200)");
        target.Style.SetProperty("opacity", "0");
        Assert.Equal("rgb(0, 0, 100)", GetComputed(target, "color"));
        Assert.Equal("0.5", GetComputed(target, "opacity"));
    }

    [Theory]
    [InlineData("div { width: 10px }", ".unused { width: 20px }", 0)]
    [InlineData("div { width: 10px }", "div { width: 20px }", 1)]
    [InlineData("div { --a: 10px; width: var(--a) }", ".unused { --a: 20px }", 0)]
    [InlineData("div { --a: 10px; width: var(--a) }", "body { --a: 20px }", 0)]
    [InlineData("body { --a: 10px } div { width: var(--a) }", "body { --a: 20px }", 1)]
    [InlineData("div { width: var(--a, 10px) }", "@property --a { syntax: '<length>'; inherits: false; initial-value: 20px }", 1)]
    [InlineData("@function --f() { result: 10px } div { width: --f() }", "@function --f() { result: 20px }", 1)]
    [InlineData("@layer a { div { width: 10px } } @layer b { div { width: revert-layer } }", "@layer a { div { width: 20px } }", 1)]
    [InlineData("@layer a { div { width: 10px } } @layer b { div { width: var(--a, revert-layer) } }", "@layer a { div { width: 20px } }", 1)]
    [InlineData("div { width: 10vw }", "html { overflow: scroll; scrollbar-gutter: stable; scrollbar-width: auto }", 1)]
    [InlineData("body { container-type: inline-size; width: 100px } div { width: 10cqw }", "body { width: 200px }", 1)]
    public void StyleSheetChange_StartsTheTransitionsOfTheComputedValuesThatChange(string css, string added, int transitions)
    {
        var document = Load($"<!DOCTYPE html><style>div {{ transition: all 1s }} {css}</style><body><div id=target></div>");
        var target = document.GetElementById("target")!;
        var width = GetComputed(target, "width");
        ((CssStyleSheet)document.StyleSheets[0]!).InsertRule(added, ((CssStyleSheet)document.StyleSheets[0]!).CssRules.Length);
        Assert.Equal(transitions, target.GetAnimations().OfType<CssTransition>().Count(transition => transition.TransitionProperty == "width"));
        Assert.Equal(width, GetComputed(target, "width"));
    }

    [Theory]
    [InlineData("#target { width: 50cqw }")]
    [InlineData("#target { --w: 50cqw; width: var(--w) }")]
    [InlineData("@function --f() { result: 50cqw } #target { width: --f() }")]
    public void ContainerResizedByASibling_StartsTheTransitionsOfTheContainerUnits(string css)
    {
        var document = Load("<!DOCTYPE html><style>#flex { display: flex; width: 400px } #sibling { width: 100px } #container { flex: 1; container-type: inline-size } #target { transition: width 1s linear } " + css
            + "</style><div id=flex><div id=sibling></div><div id=container><div id=target></div></div></div>");
        var target = document.GetElementById("target")!;
        Assert.Equal("150px", GetComputed(target, "width"));

        document.GetElementById("sibling")!.SetAttribute("style", "width: 200px");
        Assert.Equal("150px", GetComputed(target, "width"));
        Assert.Single(target.GetAnimations());
        Advance(2000);
        Assert.Equal("100px", GetComputed(target, "width"));
    }

    [Theory]
    [InlineData("#target { width: attr(data-w type(<length>)) }", true)]
    [InlineData("#target { width: calc(10px * sibling-index()) }", false)]
    [InlineData("@function --f() { result: attr(data-w type(<length>)) } #target { width: --f() }", true)]
    [InlineData("@function --f(--w) { result: var(--w) } #target { width: --f(attr(data-w type(<length>))) }", true)]
    [InlineData("@function --f() { result: --g() } @function --g() { result: attr(data-w type(<length>)) } #target { width: calc(--f() + 0px) }", true)]
    [InlineData("@function --\\66 () { result: attr(data-w type(<length>)) } #target { width: --\\66 () }", true)]
    [InlineData("@mixin --m(--w <length>: attr(data-w type(<length>))) { width: var(--w) } #target { @apply --m() }", true)]
    [InlineData("@function --f() { result: calc(10px * sibling-index()) } #target { width: --f() }", false)]
    [InlineData("@mixin --m(--w <length>: calc(10px * sibling-index())) { width: var(--w) } #target { @apply --m() }", false)]
    public void ValueOfTheElementReadByAFunction_StartsATransition(string css, bool changeAttribute)
    {
        var document = Load("<!DOCTYPE html><style>#target { transition: width 1s linear } " + css + "</style><div><div id=target data-w=10px></div></div>");
        var target = document.GetElementById("target")!;
        Assert.Equal("10px", GetComputed(target, "width"));

        if (changeAttribute)
        {
            target.SetAttribute("data-w", "20px");
        }
        else
        {
            target.ParentNode!.InsertBefore(document.CreateElement("p"), target);
        }

        Assert.Equal("10px", GetComputed(target, "width"));
        Assert.Single(target.GetAnimations());
        Advance(2000);
        Assert.Equal("20px", GetComputed(target, "width"));
    }

    [Theory]
    [InlineData("opacity", "opacity: 0.9", 0)]
    [InlineData("opacity", "opacity: inherit", 1)]
    [InlineData("opacity", "--a: inherit; opacity: var(--b, inherit)", 1)]
    [InlineData("background-color", "background: inherit", 1)]
    [InlineData("color", "", 1)]
    [InlineData("color", "color: red", 0)]
    public void AnimatedAncestor_StartsTheTransitionsOfTheInheritedValues(string property, string css, int transitions)
    {
        var document = Load($"<!DOCTYPE html><style>span {{ {css}; transition: all 1s }}</style><div id=parent><b><span id=target></span></b></div><style>b {{ all: inherit }}</style>");
        var target = document.GetElementById("target")!;
        var (from, to) = property == "opacity" ? ("0", "1") : ("rgb(0, 0, 0)", "rgb(200, 200, 200)");
        var animation = document.GetElementById("parent")!.Animate([new Keyframe { Properties = { [property] = from } }, new Keyframe { Properties = { [property] = to } }], new KeyframeAnimationOptions { Duration = 1000 });
        animation.Pause();
        animation.CurrentTime = 100;
        _ = GetComputed(target, property);
        animation.CurrentTime = 600;
        _ = GetComputed(target, property);
        Assert.Equal(transitions, target.GetAnimations().OfType<CssTransition>().Count(transition => transition.TransitionProperty == property));
    }

    // The element inherited the value of the animation, which no longer applies when its style is compared with the new one
    [Theory]
    [InlineData("cancel", "color", false, 1)]
    [InlineData("cancel", "color", true, 1)]
    [InlineData("finish", "color", false, 1)]
    [InlineData("finish", "color", true, 1)]
    [InlineData("effect", "color", true, 1)]
    [InlineData("keyframes", "color", false, 1)]
    [InlineData("keyframes", "color", true, 1)]
    [InlineData("cancel", "font-size", true, 1)]
    [InlineData("cancel", "opacity", false, 0)]
    [InlineData("cancel", "opacity", true, 0)]
    [InlineData("cancel", "outline-width", true, 1)]
    public void StoppedAnimationOfAnAncestor_StartsTheTransitionsOfTheInheritedValues(string action, string property, bool hasOtherAnimation, int transitions)
    {
        var document = Load("<!DOCTYPE html><style>#parent { color: rgb(0, 0, 255); font-size: 20px; outline: 5px solid } #target { width: 1em; outline-style: solid; outline-width: inherit; transition: all 1s }</style><div id=parent><b><span id=target></span></b></div><style>b { outline: inherit }</style>");
        var parent = document.GetElementById("parent")!;
        var target = document.GetElementById("target")!;
        if (hasOtherAnimation)
        {
            parent.Animate([new Keyframe { Properties = { ["opacity"] = "0.5" } }, new Keyframe { Properties = { ["opacity"] = "0.6" } }], new KeyframeAnimationOptions { Duration = 1000 }).Pause();
        }

        var value = property switch { "color" => "rgb(255, 0, 0)", "opacity" => "0.2", _ => "10px" };
        var animation = parent.Animate([new Keyframe { Properties = { [property] = value } }, new Keyframe { Properties = { [property] = value } }], new KeyframeAnimationOptions { Duration = 1000 });
        animation.Pause();
        _ = GetComputed(target, property);
        Advance(2000);
        Assert.Equal(property == "opacity" ? "1" : value, GetComputed(target, property));
        Assert.Empty(target.GetAnimations());

        switch (action)
        {
            case "cancel":
                animation.Cancel();
                break;

            case "finish":
                animation.Finish();
                break;

            case "effect":
                animation.Effect = null;
                break;

            default:
                ((KeyframeEffect)animation.Effect!).SetKeyframes([new Keyframe { Properties = { ["opacity"] = "1" } }, new Keyframe { Properties = { ["opacity"] = "1" } }]);
                break;
        }

        _ = GetComputed(target, property);
        Assert.Equal(transitions, target.GetAnimations().OfType<CssTransition>().Count(transition => transition.TransitionProperty == property));
    }

    [Theory]
    [InlineData("transition: all 1s", true)]
    [InlineData("transition: all 0s", true)]
    [InlineData("transition: color .15s, background-color .15s, border-color .15s, box-shadow .15s", true)]
    [InlineData("transition: all 1s", false)]
    public void UnrelatedChange_DoesNotComputeTheTransitionedProperties(string declaration, bool changeStyleSheet)
    {
        // 200 elements
        var reference = Measure("transition: none");
        var allocated = Measure(declaration);
        Assert.True(allocated < reference * 2, $"{allocated} bytes, {reference} bytes without transition");

        long Measure(string css)
        {
            var document = Load($"<!DOCTYPE html><style>b {{ {css} }}</style><div id=parent>{string.Concat(Enumerable.Repeat("<b></b>", 200))}</div>");
            var elements = document.GetElementById("parent")!.ChildNodes.Cast<Element>().ToArray();
            var engine = document.GetStyleEngine();
            var animation = changeStyleSheet ? null : document.GetElementById("parent")!.Animate([new Keyframe { Properties = { ["opacity"] = "0" } }], new KeyframeAnimationOptions { Duration = 1000 });
            animation?.Pause();
            for (var i = 0; ; i++)
            {
                if (animation is not null)
                {
                    animation.CurrentTime = i * 10;
                }
                else
                {
                    ((CssStyleSheet)document.StyleSheets[0]!).InsertRule(".unused { color: red }", 0);
                }

                var before = GC.GetAllocatedBytesForCurrentThread();
                foreach (var element in elements)
                {
                    _ = engine.GetStyle(element).GetComputedValue("color");
                }

                if (i == 3)
                    return GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }
    }

    [Fact]
    public void DiscreteValues_NeedAllowDiscrete()
    {
        var document = Load("<div id=target style='display: block; transition: all 100s linear -50s'></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        GetComputed(target, "display");
        target.Style.SetProperty("display", "flex");
        Assert.Equal("flex", GetComputed(target, "display"));
        Assert.Empty(target.GetAnimations());

        target.Style.SetProperty("transition", "all 100s linear -60s allow-discrete");
        GetComputed(target, "display");
        target.Style.SetProperty("display", "grid");
        Assert.Equal("grid", GetComputed(target, "display"));
        Assert.Single(target.GetAnimations());
    }

    [Theory]
    [InlineData("custom", 1)]
    [InlineData("circle", 0)]
    public void ListStyleTypeDeclaredInAnotherTree(string counterStyle, int transitions)
    {
        // The name of an author-defined counter style is a tree-scoped reference: the same name in another tree is another value
        var document = Load($$"""
            <style>@counter-style custom { system: cyclic; symbols: "*"; } #host.document::part(item) { list-style-type: {{counterStyle}}; }</style>
            <div id=host class=shadow><template shadowrootmode=open>
            <style>@counter-style custom { system: cyclic; symbols: "*"; } #item { display: list-item; transition: list-style-type 100s allow-discrete; } :host(.shadow) #item { list-style-type: {{counterStyle}}; }</style>
            <div id=item part=item>x</div></template></div>
            """);
        var host = (HtmlElement)document.GetElementById("host")!;
        var item = host.ShadowRoot!.GetElementById("item")!;
        Assert.Equal(counterStyle, GetComputed(item, "list-style-type"));
        host.ClassName = "document";
        Assert.Equal(counterStyle, GetComputed(item, "list-style-type"));
        Assert.Equal(transitions, item.GetAnimations().Count);
    }

    [Fact]
    public void NoTransitionWithoutBeforeChangeStyle()
    {
        var document = Load("<div id=target style='transition: width 1s'></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        target.Style.SetProperty("width", "100px");
        Assert.Equal("100px", GetComputed(target, "width"));
        Assert.Empty(target.GetAnimations());
    }

    [Fact]
    public void Events()
    {
        var document = Load("<div id=target style='width: 0px; transition: width 100ms linear'></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        var events = new List<string>();
        foreach (var type in new[] { "transitionrun", "transitionstart", "transitionend", "transitioncancel" })
        {
            target.AddEventListener(type, e => events.Add(e.Type + ":" + ((TransitionEvent)e).PropertyName));
        }

        GetComputed(target, "width");
        target.Style.SetProperty("width", "100px");
        Advance(50);
        Assert.Equal(["transitionrun:width", "transitionstart:width"], events);
        Advance(200);
        Assert.Equal(["transitionrun:width", "transitionstart:width", "transitionend:width"], events);
        Assert.Equal("100px", GetComputed(target, "width"));
        Assert.Empty(target.GetAnimations());
    }

    [Fact]
    public void ChangingTheEndValueReversesTheTransition()
    {
        var document = Load("<div id=target style='width: 0px; transition: width 100s linear'></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        GetComputed(target, "width");
        target.Style.SetProperty("width", "100px");
        GetComputed(target, "width");
        Advance(25_000);
        Assert.Equal(25d, double.Parse(GetComputed(target, "width").TrimEnd('p', 'x'), System.Globalization.CultureInfo.InvariantCulture), 1);

        // Back to the start value: the reversed transition is shortened
        target.Style.SetProperty("width", "0px");
        var transition = Assert.IsType<CssTransition>(Assert.Single(target.GetAnimations()));
        Assert.True(transition.Effect!.GetTiming().Duration.Value is double duration && duration < 30_000, "The reversed transition is shortened");
    }

    [Theory]
    [InlineData("stroke-dasharray", "calc(var(--value) / 100 * 283px) 283px", "165.555px, 283px")]
    [InlineData("text-indent", "hanging calc(1px * var(--value) / 7)", "8.357143px hanging")]
    [InlineData("offset-rotate", "calc(var(--value) * 1deg / 7) auto", "auto 8.357143deg")]
    public void MathFunctionWhoseResultIsRounded_StartsATransition(string property, string value, string expected)
    {
        // (57 / 100 * 283 is not a number with 6 decimals in double precision: the serialization of the value rounds it)
        var document = Load($"<div id=target style='--value: 60; {property}: {value}; transition: {property} 100s linear'></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        GetComputed(target, property);
        target.Style.SetProperty("--value", "57");
        Assert.Single(target.GetAnimations()).CurrentTime = 50_000;
        Assert.Equal(expected, GetComputed(target, property));
    }

    [Fact]
    public void ChangingOnlyTheTaintOfTheEndValueReplacesTheTransition()
    {
        var document = Load("""
            <style>
              @property --n { syntax: "<number>"; inherits: false; initial-value: 0 }
              #target { --n: 0; transition: --n 100s steps(1, start); background-image: if(style(--n: 5): url(https://example.com/a.png); else: none) }
              #target.end { --n: 5 }
              #target.tainted { --n: min(attr(data-n type(<number>)), 5) }
            </style>
            <div id=target data-n=7></div>
            """);
        var target = (HtmlElement)document.GetElementById("target")!;
        Assert.Equal("none", GetComputed(target, "background-image"));
        target.ClassName = "end";
        Assert.Equal("url(\"https://example.com/a.png\")", GetComputed(target, "background-image"));
        Assert.Single(target.GetAnimations());

        // The value is the same, but the style that depends on an attr()-tainted value cannot use a URL
        target.ClassName = "end tainted";
        Assert.Equal("5", GetComputed(target, "--n"));
        Assert.Equal("none", GetComputed(target, "background-image"));
    }

    [Fact]
    public void TransitionFromCurrentColor_IsResolvedWithTheColorOfTheElementThatInheritsIt()
    {
        // WPT css/css-transitions/currentcolor-interrupted-transition.html: the interpolated value keeps currentcolor, so a child
        // that inherits it resolves it with its own color, also when the transition is interrupted
        var document = Load("<div id=target style='color: rgb(0, 0, 255); border-top-color: currentcolor'><div id=child style='color: rgb(255, 255, 0); border-top-color: inherit'></div></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        var child = document.GetElementById("child")!;
        GetComputed(target, "border-top-color");
        target.Style.SetProperty("transition", "border-top-color 10s -5s linear");
        target.Style.SetProperty("border-top-color", "red");
        Assert.Equal("rgb(128, 0, 128)", GetComputed(target, "border-top-color"));
        Assert.Equal("rgb(255, 128, 0)", GetComputed(child, "border-top-color"));

        // The interrupted transition starts from the mix: 1/4 of currentcolor, 1/4 of red and 1/2 of lime
        target.Style.SetProperty("border-top-color", "lime");
        Assert.Equal("rgb(64, 128, 64)", GetComputed(target, "border-top-color"));
        Assert.Equal("rgb(128, 191, 0)", GetComputed(child, "border-top-color"));
    }

    // The inheritance of a value from the transition of an ancestor is looked up once per style, not for each descendant
    [Fact(DisableParallelization = true)]
    public void InheritedValues_DeepTree_StartNoTransition_InLinearTime()
    {
        var document = Load("<style>* { transition: all 100s -50s linear }</style><div id=target style='color: rgb(0, 0, 0)'></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        Element parent = target;
        for (var i = 0; i < 3000; i++)
        {
            var div = document.CreateElement("div");
            parent.AppendChild(div);
            parent = div;
        }

        var color = CpuTimeBudget.Run("Computing the color of a deep tree under a transition", TimeSpan.FromSeconds(10), () =>
        {
            GetComputed(parent, "color");
            target.Style.SetProperty("color", "rgb(200, 0, 0)");
            return GetComputed(parent, "color");
        });

        Assert.Equal("rgb(100, 0, 0)", color);

        // The descendants inherit the value of the transition of the target: they have no transition of their own
        var transition = Assert.IsType<CssTransition>(Assert.Single(document.GetAnimations()));
        Assert.Equal("color", transition.TransitionProperty);
    }

    [Fact]
    public void ImportantDeclarationsDoNotWinOverTransitions()
    {
        var document = Load("<div id=target style='width: 0px !important; transition: width 100s linear -50s'></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        GetComputed(target, "width");
        target.Style.SetProperty("width", "100px", "important");
        Assert.Equal("50px", GetComputed(target, "width"));
    }

    [Fact]
    public void RemovingTheTransitionPropertyCancelsTheTransition()
    {
        var document = Load("<div id=target style='width: 0px; transition: width 100s linear'></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        GetComputed(target, "width");
        target.Style.SetProperty("width", "100px");
        var transition = Assert.Single(target.GetAnimations());
        target.Style.SetProperty("transition", "none");
        Assert.Empty(target.GetAnimations());
        Assert.Equal(AnimationPlayState.Idle, transition.PlayState);
        Assert.Equal("100px", GetComputed(target, "width"));
    }

    [Fact]
    public void CancelingARetargetedTransition_UpdatesTheStyleOfItsTarget()
    {
        // WPT css/css-animations/retarget-animation-style-update.html: the transition canceled by the style of its owning element no
        // longer applies to the element its effect was retargeted to
        var document = Load("<div id=owner style='color: rgb(0, 0, 0); transition: color 100s steps(1, end)'></div><div id=target style='color: rgb(0, 128, 0)'></div>");
        var owner = (HtmlElement)document.GetElementById("owner")!;
        var target = document.GetElementById("target")!;
        GetComputed(owner, "color");
        owner.Style.SetProperty("color", "rgb(10, 20, 30)");
        var transition = Assert.Single(owner.GetAnimations());
        ((KeyframeEffect)transition.Effect!).Target = target;
        Assert.Equal("rgb(0, 0, 0)", GetComputed(target, "color"));

        owner.Style.SetProperty("transition-property", "none");
        Assert.Equal("rgb(0, 128, 0)", GetComputed(target, "color"));
    }

    [Theory]
    [InlineData("translateZ(100px)", "scale(4)", "matrix3d(2.5, 0, 0, 0, 0, 2.5, 0, 0, 0, 0, 1, 0, 0, 0, 50, 1)")]
    [InlineData("translateX(10px)", "translateY(20px)", "translate(5px, 10px)")]
    [InlineData("scale(2)", "scale(4)", "scale(3)")]
    public void RegisteredTransformFunction_InterpolatesTheDifferentFunctions(string from, string to, string expected)
    {
        var document = Load($"<style>@property --t {{ syntax: '<transform-function>'; inherits: false; initial-value: {from} }} #target {{ transition: --t 100s -50s linear }}</style><div id=target></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        Assert.Equal(from, GetComputed(target, "--t"));
        target.Style.SetProperty("--t", to);
        Assert.Equal(expected, GetComputed(target, "--t"));
    }

    [Fact]
    public void StyleQuery_DuringATransition_ComparesWithTheValueOfTheQuery()
    {
        var document = Load("<style>@property --n { syntax: '<number>'; inherits: false; initial-value: 0 } #target { --n: 1; transition: --n 100s steps(1, end); left: if(style(--n: 1): 1px; style(--n: 2): 2px; else: 3px) }</style><div id=target></div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        Assert.Equal("1px", GetComputed(target, "left"));
        target.Style.SetProperty("--n", "2");
        Assert.Equal("1", GetComputed(target, "--n"));
        Assert.Equal("1px", GetComputed(target, "left"));
        Advance(101_000);
        Assert.Equal("2px", GetComputed(target, "left"));
    }

    [Fact]
    public void MixinParameter_AnimationTainted_IsInvalidInTheAnimationProperties()
    {
        var document = Load("""
            <style>
              @keyframes set { from, to { --d: 7s } }
              @mixin --m(--time) { & > div { --observed: var(--time); animation-duration: var(--time, 3s) } }
              #host { animation: set 1s paused both; @apply --m(var(--d)) }
            </style>
            <div id=host><div id=target></div></div>
            """);
        var target = (HtmlElement)document.GetElementById("target")!;
        Assert.Equal("7s", GetComputed(target, "--observed").Trim());
        Assert.Equal("3s", GetComputed(target, "animation-duration"));
    }

    [Theory]
    [InlineData("background-image", "none", "linear-gradient(red, blue)")]
    [InlineData("list-style-image", "none", "linear-gradient(red, blue)")]
    public void DiscreteImageProperties_OnlyTransitionWithAllowDiscrete(string property, string from, string to)
    {
        foreach (var allowDiscrete in new[] { false, true })
        {
            var document = Load($"<div id=target style='{property}: {from}; transition: {property} 100s {(allowDiscrete ? "allow-discrete" : "")}'></div>");
            var target = (HtmlElement)document.GetElementById("target")!;
            _ = GetComputed(target, property);
            target.Style.SetProperty(property, to);
            _ = GetComputed(target, property);
            Assert.Equal(allowDiscrete ? 1 : 0, target.GetAnimations().Count);
        }
    }

    [Fact]
    public void GetAnimations_ContainsTheTransitionsOfTheBackdropOfAClosedDialog()
    {
        var document = Load("""
            <style>
              dialog, dialog::backdrop { opacity: 0; transition: display 10s allow-discrete, opacity 10s, overlay 10s allow-discrete }
              dialog[open], dialog[open]::backdrop { opacity: 1 }
            </style>
            <dialog id=target></dialog>
            """);
        var dialog = (HtmlDialogElement)document.GetElementById("target")!;
        dialog.ShowModal();
        Advance(11_000);
        dialog.Close();
        var transitions = dialog.GetAnimations(new GetAnimationsOptions { Subtree = true }).Cast<CssTransition>()
            .Select(transition => ((KeyframeEffect)transition.Effect!).PseudoElement + ":" + transition.TransitionProperty);
        Assert.Equal(["::backdrop:opacity", ":display", ":opacity", ":overlay"], transitions.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("vertical-align")]
    [InlineData("baseline-shift")]
    [InlineData("all")]
    public void Events_OfVerticalAlign_NameItsLonghand(string transitionProperty)
    {
        var document = Load($"<span id=target style='vertical-align: 0px; transition: {transitionProperty} 100ms linear'></span>");
        var target = (HtmlElement)document.GetElementById("target")!;
        var events = new List<string>();
        target.AddEventListener("transitionend", e => events.Add(((TransitionEvent)e).PropertyName));
        GetComputed(target, "vertical-align");
        target.Style.SetProperty("vertical-align", "10px");
        Advance(300);
        Assert.Equal(["baseline-shift"], events);
    }
}
