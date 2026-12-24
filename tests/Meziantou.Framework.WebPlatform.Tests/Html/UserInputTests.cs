using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Tests.Scripting;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

public sealed class UserInputTests : IDisposable
{
    private const string Style = "<style>body { margin: 0 } #a, #b { width: 100px; height: 100px } #scroller { width: 100px; height: 100px; overflow: auto } #content { width: 100px; height: 400px }</style>";

    private readonly BrowsingContextScope _contexts = new();

    public void Dispose() => _contexts.Dispose();

    private Document Load(string html)
    {
        var document = _contexts.Create().Navigate("https://example.com/", _ => "<!DOCTYPE html>" + Style + html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private static List<string> Log(Document document, params string[] types)
    {
        var events = new List<string>();
        foreach (var type in types)
        {
            document.AddEventListener(type, e => events.Add($"{e.Type}@{(e.Target as Element)?.Id}"), new AddEventListenerOptions { Capture = true });
        }

        return events;
    }

    [Fact]
    public void Mouse_MoveFiresTheBoundaryEventsAndTheCompatibilityMouseEvents()
    {
        var document = Load("<div id=a></div><div id=b></div>");
        var mouse = document.BrowsingContext!.Input.Mouse;
        mouse.Move(50, 50);
        var events = Log(document, "pointerover", "pointerout", "pointermove", "mouseover", "mouseout", "mousemove");
        mouse.Move(50, 150);

        Assert.Equal(["pointerout@a", "pointerover@b", "mouseout@a", "mouseover@b", "pointermove@b", "mousemove@b"], events);
        Assert.True(document.GetElementById("b")!.Matches(":hover"));
    }

    [Fact]
    public void Mouse_PointerMoveIsNotFiredWhenAPointerOverListenerRemovesTheTarget()
    {
        var document = Load("<div id=a><div id=b style='height: 100%'></div></div>");
        var mouse = document.BrowsingContext!.Input.Mouse;
        var b = document.GetElementById("b")!;
        b.AddEventListener("pointerover", _ => b.Remove());
        var events = Log(document, "pointerover", "pointermove", "mousemove");
        mouse.Move(50, 50);
        Assert.DoesNotContain("pointermove@a", events);
        Assert.DoesNotContain("pointermove@b", events);

        events.Clear();
        mouse.Move(51, 50);
        Assert.Contains("pointermove@a", events);
    }

    // https://github.com/whatwg/html/issues/10032
    [Theory]
    [InlineData("<a href='#nav'><button id=c type=button>b</button></a>", true)]
    [InlineData("<a href='#nav'><button id=c>b</button></a>", true)]
    [InlineData("<a href='#nav'><input id=c></a>", true)]
    [InlineData("<a href='#nav'><button id=c popovertarget=p>b</button></a><div id=p popover></div>", true)]
    [InlineData("<a href='#nav'><form onsubmit='return false'><button id=c>b</button></form></a>", false)]
    [InlineData("<a href='#nav'><form><button id=c type=reset>b</button></form></a>", false)]
    [InlineData("<a href='#nav'><input id=c type=checkbox></a>", false)]
    [InlineData("<a href='#nav'><label><button id=c type=button>b</button></label></a>", false)]
    [InlineData("<a href='#nav'><button id=c type=button disabled>b</button></a>", false)]
    public void Click_OnAControlThatDoesNothingFollowsTheHyperlinkThatContainsIt(string html, bool followed)
    {
        var document = Load(html);
        ((HtmlElement)document.GetElementById("c")!).Click();
        Assert.Equal(followed ? "#nav" : "", document.Location!.Hash);
    }

    [Fact]
    public void Click_TheActivationTargetIsChosenAfterTheListeners()
    {
        var document = Load("<a id=a><span id=s>text</span></a>");
        var span = (HtmlElement)document.GetElementById("s")!;
        var anchor = document.GetElementById("a")!;
        span.AddEventListener("click", _ =>
        {
            if (anchor.HasAttribute("href"))
            {
                anchor.RemoveAttribute("href");
            }
            else
            {
                anchor.SetAttribute("href", "#nav");
            }
        });
        span.Click();
        Assert.Equal("#nav", document.Location!.Hash);

        document.Location.Hash = "";
        span.Click();
        Assert.Equal("", document.Location.Hash);
    }

    [Fact]
    public void Mouse_ClickFiresPointerEventsWithTheAttributesOfTheMouse()
    {
        var document = Load("<div id=a></div>");
        var events = new List<string>();
        foreach (var type in (string[])["pointerdown", "mousedown", "pointerup", "mouseup", "click"])
        {
            document.AddEventListener(type, e =>
            {
                var mouseEvent = (MouseEvent)e;
                var pointer = e as PointerEvent;
                events.Add($"{e.Type} {mouseEvent.ClientX},{mouseEvent.ClientY} button={mouseEvent.Button} buttons={mouseEvent.Buttons} id={pointer?.PointerId} type={pointer?.PointerType} trusted={e.IsTrusted}");
            });
        }

        var mouse = document.BrowsingContext!.Input.Mouse;
        mouse.Move(10.5, 20);
        mouse.Down();
        mouse.Up();

        Assert.Equal(
            [
                "pointerdown 10.5,20 button=0 buttons=1 id=1 type=mouse trusted=True",
                "mousedown 10,20 button=0 buttons=1 id= type= trusted=True",
                "pointerup 10.5,20 button=0 buttons=0 id=1 type=mouse trusted=True",
                "mouseup 10,20 button=0 buttons=0 id= type= trusted=True",
                "click 10,20 button=0 buttons=0 id=1 type=mouse trusted=True",
            ],
            events);
    }

    [Fact]
    public void Mouse_CanceledPointerDownSuppressesTheCompatibilityMouseEvents()
    {
        var document = Load("<div id=a></div>");
        document.AddEventListener("pointerdown", e => e.PreventDefault());
        var events = Log(document, "mousedown", "mouseup", "click");
        var mouse = document.BrowsingContext!.Input.Mouse;
        mouse.Move(10, 10);
        mouse.Down();
        mouse.Up();

        Assert.Equal(["click@a"], events);
    }

    [Fact]
    public void PointerCapture_RetargetsTheEventsUntilTheRelease()
    {
        var document = Load("<div id=a></div><div id=b></div>");
        var a = document.GetElementById("a")!;
        a.AddEventListener("pointerdown", e => a.SetPointerCapture(((PointerEvent)e).PointerId));
        var events = Log(document, "gotpointercapture", "lostpointercapture", "pointermove", "pointerup");
        var mouse = document.BrowsingContext!.Input.Mouse;
        mouse.Move(50, 50);
        events.Clear();
        mouse.Down();
        Assert.True(a.HasPointerCapture(1));
        mouse.Move(50, 150);
        mouse.Up();

        Assert.Equal(["gotpointercapture@a", "pointermove@a", "pointerup@a", "lostpointercapture@a"], events);
        Assert.False(a.HasPointerCapture(1));
        Assert.Throws<DomException>(() => a.SetPointerCapture(42));
    }

    [Fact]
    public void Touch_TapFiresThePointerEventsThenTheCompatibilityMouseEvents()
    {
        var document = Load("<div id=a></div>");
        var events = Log(document, "pointerover", "pointerdown", "touchstart", "pointerup", "pointerout", "touchend", "mousemove", "mousedown", "mouseup", "click");
        var input = document.BrowsingContext!.Input;
        var finger = input.CreatePointer("touch");
        finger.Move(10, 10);
        Assert.Empty(events);
        finger.Down();
        Assert.NotEqual(input.Mouse.PointerId, finger.PointerId);
        Assert.True(finger.IsPrimary);
        finger.Up();

        Assert.Equal(["pointerover@a", "pointerdown@a", "touchstart@a", "pointerup@a", "pointerout@a", "touchend@a", "mousemove@a", "mousedown@a", "mouseup@a", "click@a"], events);
    }

    [Fact]
    public void Touch_TargetsOfTheTouchPointsAreRetargeted()
    {
        var document = Load("<div id=a></div>");
        var host = document.GetElementById("a")!;
        var shadowRoot = host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Closed });
        shadowRoot.InnerHtml = "<div id=inner style='height: 100px'></div>";
        var inner = shadowRoot.QuerySelector("#inner")!;

        var targets = new List<(EventTarget? Target, EventTarget TouchTarget, bool SameList)>();
        void Listener(Event e)
        {
            var touchEvent = (TouchEvent)e;
            targets.Add((e.Target, touchEvent.ChangedTouches[0].Target, ReferenceEquals(touchEvent.ChangedTouches, touchEvent.ChangedTouches) && ReferenceEquals(touchEvent.ChangedTouches[0], touchEvent.Touches[0])));
        }

        document.DefaultView!.AddEventListener("touchstart", Listener, new AddEventListenerOptions { Capture = true });
        inner.AddEventListener("touchstart", Listener);
        host.AddEventListener("touchstart", Listener);

        var finger = document.BrowsingContext!.Input.CreatePointer("touch");
        finger.Move(10, 10);
        finger.Down();
        finger.Up();

        // A listener outside of the shadow tree sees the shadow host as the target of the event and of its touch points
        Assert.Equal(new (EventTarget?, EventTarget, bool)[] { (host, host, true), (inner, inner, true), (host, host, true) }, targets);
    }

    [Fact]
    public void Touch_TouchPointsOfAnotherDocumentAreNotExposed()
    {
        var document = Load("<div id=a></div><iframe id=frame srcdoc='<style>body { margin: 0 }</style><p id=inner style=\"margin: 0; height: 100px\">x</p>' style='display: block; border: 0; width: 100px; height: 100px'></iframe>");
        var frameDocument = ((HtmlIFrameElement)document.GetElementById("frame")!).ContentDocument!;
        var touches = new List<string>();
        void Listener(Event e)
        {
            var touchEvent = (TouchEvent)e;
            touches.Add($"{e.Type}@{((Element)e.Target!).Id}: {string.Join(',', Enumerable.Range(0, (int)touchEvent.Touches.Length).Select(i => ((Element)touchEvent.Touches[i]!.Target).Id))}");
        }

        document.AddEventListener("touchstart", Listener, new AddEventListenerOptions { Capture = true });
        frameDocument.AddEventListener("touchstart", Listener, new AddEventListenerOptions { Capture = true });

        var first = document.BrowsingContext!.Input.CreatePointer("touch");
        first.Move(10, 10);
        first.Down();
        var second = document.BrowsingContext.Input.CreatePointer("touch");
        second.Move(10, 150);
        second.Down();

        // Each document sees only its own touch points (the touch point in the iframe is not exposed to the parent, and the reverse)
        Assert.Equal(["touchstart@a: a", "touchstart@inner: inner"], touches);
    }

    [Theory]
    [InlineData("auto", true)]
    [InlineData("pan-y", true)]
    [InlineData("pan-x", false)]
    [InlineData("none", false)]
    public void Touch_PanScrollsAndCancelsThePointerWhenTouchActionAllowsIt(string touchAction, bool pans)
    {
        var document = Load($"<div id=scroller style='touch-action: {touchAction}'><div id=content></div></div>");
        var scroller = document.GetElementById("scroller")!;
        var events = Log(document, "pointercancel", "pointerup");
        var finger = document.BrowsingContext!.Input.CreatePointer("touch");
        finger.Move(50, 80);
        finger.Down();
        finger.Move(50, 60);
        finger.Move(50, 30);
        finger.Up();

        Assert.Equal([pans ? "pointercancel@content" : "pointerup@content"], events);
        Assert.Equal(pans ? 50 : 0, scroller.ScrollTop);
    }

    [Fact]
    public void Wheel_ScrollsTheScrollContainerUnderThePointerUnlessCanceled()
    {
        var document = Load("<div id=scroller><div id=content></div></div>");
        var scroller = document.GetElementById("scroller")!;
        var input = document.BrowsingContext!.Input;
        Assert.True(input.Wheel(50, 50, 0, 30));
        Assert.Equal(30, scroller.ScrollTop);

        // The scroll is chained to the viewport (which cannot scroll) when the container is at its limit
        Assert.False(input.Wheel(50, 50, 0, -100) && input.Wheel(50, 50, 0, -100));
        Assert.Equal(0, scroller.ScrollTop);

        scroller.AddEventListener("wheel", e => e.PreventDefault());
        Assert.False(input.Wheel(50, 50, 0, 30));
        Assert.Equal(0, scroller.ScrollTop);
    }

    [Fact]
    public void RemovedTarget_TheNextEventsAreFiredAtItsParent()
    {
        var document = Load("<div id=a><div id=b></div></div>");
        var b = document.GetElementById("b")!;
        b.AddEventListener("pointerdown", _ => b.Remove());
        var events = Log(document, "pointerover", "pointerdown", "pointerup", "mousedown", "click");
        var mouse = document.BrowsingContext!.Input.Mouse;
        mouse.Move(50, 50);
        mouse.Down();
        mouse.Up();

        Assert.Equal(["pointerover@b", "pointerdown@b", "mousedown@a", "pointerover@a", "pointerup@a", "click@a"], events);
    }

    [Fact]
    public void Mouse_ClickOnTheSummaryOfTheUserAgentTogglesTheDetails()
    {
        var document = Load("<details id=d>content</details>");
        var details = (HtmlDetailsElement)document.GetElementById("d")!;
        var events = Log(document, "pointerdown", "mousedown", "focusin", "click");
        Assert.Same(details, document.ElementFromPoint(5, 5));
        var mouse = document.BrowsingContext!.Input.Mouse;
        mouse.Move(5, 5);
        mouse.Down();
        mouse.Up();

        // The press focuses the summary, and the click toggles the details element (the events are retargeted to it)
        Assert.Equal(["pointerdown@d", "mousedown@d", "focusin@d", "click@d"], events);
        Assert.True(details.Open);
        Assert.Same(details, document.ActiveElement);

        // A press on the contents of the details element does not toggle it
        _contexts.EventLoop.RunUntilIdle();
        mouse.Move(5, details.GetBoundingClientRect().Bottom - 5);
        mouse.Down();
        mouse.Up();
        Assert.True(details.Open);
        Assert.Same(document.Body, document.ActiveElement);
    }

    [Fact]
    public void Mouse_ClickOnTheInstanceOfAnSvgHyperlinkFollowsIt()
    {
        var document = Load("<svg width=300 height=100><defs><a id=link href='#target'><rect width=100 height=100 /></a></defs><rect id=other x=200 width=100 height=100 /><use id=use href='#link' x=100 /></svg>");
        var use = document.GetElementById("use")!;
        var navigations = new List<string>();
        document.DefaultView!.Navigation.AddEventListener("navigate", e =>
        {
            var navigate = (NavigateEvent)e;
            navigations.Add(navigate.Destination.Url + " " + ((Element?)navigate.SourceElement)?.Id);
            e.PreventDefault();
        });

        // The use element has no shadow tree: the click on the instance of the hyperlink follows the referenced hyperlink, and
        // the source element is the use element, the target of the events of its instances
        var mouse = document.BrowsingContext!.Input.Mouse;
        mouse.Move(150, 50);
        mouse.Down();
        mouse.Up();
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["https://example.com/#target use"], navigations);

        // A synthetic click on the use element is not dispatched to its shadow tree
        use.DispatchEvent(new MouseEvent("click", new MouseEventInit { Bubbles = true, Cancelable = true, ClientX = 150, ClientY = 50 }));
        _contexts.EventLoop.RunUntilIdle();
        Assert.Single(navigations);
    }

    [Fact]
    public void Mouse_ClickOnTheInstanceOfAnExternalSvgHyperlinkFollowsIt()
    {
        var loader = new RecordingLoader();
        loader.Resources["https://example.com/icons/sprite.svg#link"] = new DocumentResource("<svg xmlns='http://www.w3.org/2000/svg' xmlns:xlink='http://www.w3.org/1999/xlink'><a id='link' href='page.html'><rect width='100' height='100'/></a></svg>") { Headers = [new("Content-Type", "image/svg+xml")] };
        var document = _contexts.Create(new BrowsingContextOptions { DocumentLoader = loader }).Navigate("https://example.com/", _ => "<!DOCTYPE html>" + Style + "<svg width=200 height=100><use href='icons/sprite.svg#link' x=100 /></svg>");
        _contexts.EventLoop.RunUntilIdle();
        var navigations = new List<string>();
        document.DefaultView!.Navigation.AddEventListener("navigate", e =>
        {
            navigations.Add(((NavigateEvent)e).Destination.Url);
            e.PreventDefault();
        });

        // The hyperlink of the resource document (which has no browsing context) is followed by the document of the use
        // element, and its URL is resolved against the resource document
        var mouse = document.BrowsingContext!.Input.Mouse;
        mouse.Move(150, 50);
        mouse.Down();
        mouse.Up();
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["https://example.com/icons/page.html"], navigations);
    }

    [Fact]
    public void Slider_DragSetsTheValue()
    {
        var document = Load("<input id=range type=range min=0 max=10 value=5 style='width: 116px; margin: 0; padding: 0; border: 0'>");
        var range = (HtmlInputElement)document.GetElementById("range")!;
        var events = Log(document, "input", "change");
        var mouse = document.BrowsingContext!.Input.Mouse;
        mouse.Move(58, 5);
        mouse.Down();
        mouse.Move(200, 5);
        Assert.Equal("10", range.Value);
        mouse.Up();

        Assert.Equal(["input@range", "change@range"], events);
    }

    [Theory]
    [InlineData("date")]
    [InlineData("datetime-local")]
    [InlineData("month")]
    [InlineData("week")]
    [InlineData("time")]
    [InlineData("color")]
    public void InputPicker_ClickOpensItAndAClickOutsideClosesIt(string type)
    {
        var document = Load($"<input id=input type={type} style='display: block; width: 100px; height: 20px; margin: 0'><div id=a></div>");
        var input = (HtmlInputElement)document.GetElementById("input")!;
        var mouse = document.BrowsingContext!.Input.Mouse;
        Assert.False(input.Matches(":open"));

        mouse.Move(50, 10);
        mouse.Down();
        mouse.Up();
        Assert.True(input.Matches(":open"));
        Assert.False(document.DefaultView!.HasTransientActivation);

        // A press on the input element keeps the picker open
        mouse.Down();
        Assert.True(input.Matches(":open"));
        mouse.Up();

        mouse.Move(50, 70);
        mouse.Down();
        Assert.False(input.Matches(":open"));
        mouse.Up();
    }

    [Fact]
    public void InputPicker_ShowPickerOpensItUntilEscapeOrAnotherPicker()
    {
        var document = Load("<div id=a></div><input id=date type=date><input id=time type=time><input id=text list=list><datalist id=list><option>x</option></datalist><input id=plain>");
        var date = (HtmlInputElement)document.GetElementById("date")!;
        var time = (HtmlInputElement)document.GetElementById("time")!;
        var text = (HtmlInputElement)document.GetElementById("text")!;
        var plain = (HtmlInputElement)document.GetElementById("plain")!;
        var mouse = document.BrowsingContext!.Input.Mouse;
        void Activate()
        {
            mouse.Move(50, 50);
            mouse.Down();
            mouse.Up();
        }

        var error = Assert.Throws<DomException>(date.ShowPicker);
        Assert.Equal("NotAllowedError", error.Name);
        Assert.False(date.Matches(":open"));

        Activate();
        date.ShowPicker();
        Assert.True(date.Matches(":open"));
        Assert.False(document.DefaultView!.HasTransientActivation);
        Assert.False(date.Matches(":focus"));

        Activate();
        Assert.False(date.Matches(":open"));
        time.ShowPicker();
        Assert.True(time.Matches(":open"));

        EventDispatcher.Dispatch(new KeyboardEvent("keydown", new KeyboardEventInit { Key = "Escape", Bubbles = true, Cancelable = true, Composed = true }) { IsTrusted = true }, document.Body!);
        Assert.False(time.Matches(":open"));

        // The suggestions of the datalist are the picker of a text input; an input without picker only consumes the activation
        Activate();
        text.ShowPicker();
        Assert.True(text.Matches(":open"));
        text.RemoveAttribute("list");
        Assert.False(text.Matches(":open"));

        Activate();
        plain.ShowPicker();
        Assert.False(plain.Matches(":open"));
        Assert.False(document.DefaultView.HasTransientActivation);

        // The picker closes when the element changes its type, is no longer mutable or is removed
        Activate();
        date.ShowPicker();
        date.Type = "text";
        Assert.False(date.Matches(":open"));

        Activate();
        time.ShowPicker();
        time.SetAttribute("readonly", "");
        Assert.False(time.Matches(":open"));
        time.RemoveAttribute("readonly");

        Activate();
        time.ShowPicker();
        time.Remove();
        Assert.False(time.Matches(":open"));
    }

    [Fact]
    public void Keyboard_Modifiers()
    {
        var document = Load("<div id=a></div>");
        var input = document.BrowsingContext!.Input;
        input.Modifiers = InputModifiers.Shift | InputModifiers.Meta;
        MouseEvent? received = null;
        document.AddEventListener("pointermove", e => received = (MouseEvent)e);
        input.Mouse.Move(10, 10);

        Assert.NotNull(received);
        Assert.True(received.ShiftKey);
        Assert.True(received.MetaKey);
        Assert.False(received.CtrlKey);
    }

    [Fact]
    public void Keyboard_Type_InsertsTheTextInTheFocusedInputWithTrustedEvents()
    {
        var document = Load("<input id=a>");
        var input = (HtmlInputElement)document.GetElementById("a")!;
        input.Focus();
        var events = new List<string>();
        foreach (var type in (string[])["keydown", "keypress", "beforeinput", "input", "keyup"])
        {
            document.AddEventListener(type, e => events.Add(e is KeyboardEvent key ? $"{e.Type}:{key.Key}:{key.Code}:{key.KeyCode}:{key.CharCode}:{e.IsTrusted}" : $"{e.Type}:{e.IsTrusted}"));
        }

        document.BrowsingContext!.Input.Keyboard.Type("a!");

        Assert.Equal("a!", input.Value);
        Assert.Equal(
            [
                "keydown:a:KeyA:65:0:True", "keypress:a:KeyA:97:97:True", "beforeinput:True", "input:True", "keyup:a:KeyA:65:0:True",
                "keydown:!:Digit1:49:0:True", "keypress:!:Digit1:33:33:True", "beforeinput:True", "input:True", "keyup:!:Digit1:49:0:True",
            ],
            events);
    }

    [Theory]
    [InlineData("<form><input id=a></form>", "", "keydown,keypress,submit,keyup")]
    [InlineData("<form><input id=a></form>", "keydown", "keydown,keyup")]
    [InlineData("<form><input id=a></form>", "keypress", "keydown,keypress,keyup")]
    [InlineData("<form><button id=a>x</button></form>", "", "keydown,keypress,click,submit,keyup")]
    [InlineData("<form><button id=a>x</button></form>", "keypress", "keydown,keypress,keyup")]
    [InlineData("<a id=a href=#x>x</a>", "", "keydown,keypress,click,keyup")]
    public void Keyboard_Enter_ActivatesTheElementAfterKeypress(string html, string canceledEvent, string expected)
    {
        var document = Load(html);
        ((HtmlElement)document.GetElementById("a")!).Focus();
        var events = new List<string>();
        foreach (var type in (string[])["keydown", "keypress", "click", "submit", "keyup"])
        {
            document.AddEventListener(type, e =>
            {
                events.Add(e.Type);
                if (e.Type is "submit" || e.Type == canceledEvent)
                {
                    e.PreventDefault();
                }
            });
        }

        document.BrowsingContext!.Input.Keyboard.Press("Enter");

        Assert.Equal(expected, string.Join(',', events));
    }

    [Fact]
    public void Keyboard_Shift_UppercasesTheLettersAndSetsTheModifiers()
    {
        var document = Load("<input id=a>");
        var input = (HtmlInputElement)document.GetElementById("a")!;
        input.Focus();
        var keyboard = document.BrowsingContext!.Input.Keyboard;
        var shiftKeys = new List<bool>();
        document.AddEventListener("keydown", e => shiftKeys.Add(((KeyboardEvent)e).ShiftKey));

        keyboard.Down("Shift");
        Assert.Equal(InputModifiers.Shift, document.BrowsingContext.Input.Modifiers);
        Assert.Equal(["Shift"], keyboard.PressedKeys);
        keyboard.Press("b");
        keyboard.Up("Shift");
        keyboard.Press("c");

        Assert.Equal("Bc", input.Value);
        Assert.Equal([true, true, false], shiftKeys);
        Assert.Equal(InputModifiers.None, document.BrowsingContext.Input.Modifiers);
        Assert.Empty(keyboard.PressedKeys);
    }

    [Fact]
    public void Keyboard_Down_RepeatsAKeyThatIsPressed()
    {
        var document = Load("<input id=a>");
        ((HtmlElement)document.GetElementById("a")!).Focus();
        var repeats = new List<bool>();
        document.AddEventListener("keydown", e => repeats.Add(((KeyboardEvent)e).Repeat));
        var keyboard = document.BrowsingContext!.Input.Keyboard;

        keyboard.Down("x");
        keyboard.Down("x");
        keyboard.Up("x");

        Assert.Equal([false, true], repeats);
        Assert.Equal("xx", ((HtmlInputElement)document.GetElementById("a")!).Value);
    }

    [Fact]
    public void Keyboard_CanceledKeyDown_InsertsNoText()
    {
        var document = Load("<input id=a>");
        var input = (HtmlInputElement)document.GetElementById("a")!;
        input.Focus();
        document.AddEventListener("keydown", e => e.PreventDefault());

        document.BrowsingContext!.Input.Keyboard.Press("a");

        Assert.Equal("", input.Value);
    }

    [Fact]
    public void Keyboard_BackspaceAndDelete_DeleteTheText()
    {
        var document = Load("<textarea id=a>abcd</textarea>");
        var textArea = (HtmlTextAreaElement)document.GetElementById("a")!;
        textArea.Focus();
        textArea.SetSelectionRange(2, 2);
        var keyboard = document.BrowsingContext!.Input.Keyboard;

        keyboard.Press("Backspace");
        keyboard.Press("Delete");
        keyboard.Press("Enter");

        Assert.Equal("a\nd", textArea.Value);
    }

    [Theory]
    [InlineData("Backspace")]
    [InlineData("Delete")]
    public void Keyboard_BackspaceAndDeleteWithMeta_EditNothing(string key)
    {
        var document = Load("<textarea id=a>abcd</textarea><div id=b contenteditable>abcd</div>");
        var textArea = (HtmlTextAreaElement)document.GetElementById("a")!;
        var host = (HtmlElement)document.GetElementById("b")!;
        var events = new List<string>();
        document.AddEventListener("beforeinput", e => events.Add(e.Type));
        document.AddEventListener("input", e => events.Add(e.Type));
        var keyboard = document.BrowsingContext!.Input.Keyboard;
        keyboard.Down("Meta");

        textArea.Focus();
        textArea.SetSelectionRange(2, 2);
        keyboard.Press(key);
        host.Focus();
        document.GetSelection()!.Collapse(host.FirstChild, 2);
        keyboard.Press(key);

        Assert.Equal("abcd", textArea.Value);
        Assert.Equal("abcd", host.InnerHtml);
        Assert.Empty(events);
    }

    [Fact]
    public void Keyboard_DateControl_EditsTheFields()
    {
        var document = Load("<input id=date type=date required><input id=next>");
        var date = (HtmlInputElement)document.GetElementById("date")!;
        var events = new List<string>();
        date.AddEventListener("input", _ => events.Add("input " + date.Value));
        date.AddEventListener("change", _ => events.Add("change " + date.Value));
        date.Focus();
        var keyboard = document.BrowsingContext!.Input.Keyboard;

        // Tab moves to the next field (month, day, year), then to the next control
        keyboard.Type("1");
        keyboard.Press("Tab");
        keyboard.Type("1");
        keyboard.Press("Tab");
        keyboard.Type("1234");
        Assert.Equal("1234-01-01", date.Value);
        Assert.Equal(["input 0001-01-01", "change 0001-01-01", "input 0012-01-01", "change 0012-01-01"], events[..4]);
        Assert.Equal(["input 1234-01-01", "change 1234-01-01"], events[^2..]);
        Assert.True(date.Matches(":user-valid"));
        keyboard.Press("Tab");
        Assert.Same(document.GetElementById("next"), document.ActiveElement);

        // The digits fill a field and move to the next one; Backspace clears the focused field (the first one after a focus)
        date.Focus();
        keyboard.Type("1231");
        Assert.Equal("1234-12-31", date.Value);
        keyboard.Press("ArrowUp");
        Assert.Equal("1235-12-31", date.Value);
        date.Focus();
        ((HtmlElement)document.GetElementById("next")!).Focus();
        date.Focus();
        keyboard.Press("Backspace");
        Assert.Equal("", date.Value);
        Assert.True(date.Matches(":user-invalid"));
    }

    [Fact]
    public void Keyboard_TimeControl_EditsTheFields()
    {
        var document = Load("<input id=time type=time>");
        var time = (HtmlInputElement)document.GetElementById("time")!;
        time.Focus();

        document.BrowsingContext!.Input.Keyboard.Type("0930p");

        Assert.Equal("21:30", time.Value);
    }

    [Fact]
    public void Keyboard_TimeControl_KeepsTheSecondsOfTheValue()
    {
        var document = Load("<input id=time type=time step=0.001 value=12:34:56.789><input id=local type=datetime-local value=2026-01-14T08:15:30>");
        var time = (HtmlInputElement)document.GetElementById("time")!;
        var local = (HtmlInputElement)document.GetElementById("local")!;
        var keyboard = document.BrowsingContext!.Input.Keyboard;

        time.Focus();
        keyboard.Press("Tab");
        keyboard.Press("ArrowUp");
        local.Focus();
        keyboard.Type("02");

        Assert.Equal("12:35:56.789", time.Value);
        Assert.Equal("2026-02-14T08:15:30", local.Value);
    }

    [Fact]
    public void Keyboard_DateControl_ValueSetByAScript_ClearsThePartiallyFilledFields()
    {
        var document = Load("<input id=date type=date>");
        var date = (HtmlInputElement)document.GetElementById("date")!;
        var keyboard = document.BrowsingContext!.Input.Keyboard;
        date.Focus();
        keyboard.Type("03");
        Assert.Equal("", date.Value);

        // The month field is complete: the day field has the focus
        date.Value = "";
        keyboard.Type("05");
        keyboard.Type("2026");
        Assert.Equal("", date.Value);
        keyboard.Press("ArrowLeft");
        keyboard.Press("ArrowLeft");
        keyboard.Type("07");

        // The month typed before the value was set is gone: it is the month typed after it
        Assert.Equal("2026-07-05", date.Value);
    }

    [Fact]
    public void Keyboard_Tab_MovesTheFocus()
    {
        var document = Load("<input id=a><input id=b>");
        ((HtmlElement)document.GetElementById("a")!).Focus();

        document.BrowsingContext!.Input.Keyboard.Press("Tab");

        Assert.Same(document.GetElementById("b"), document.ActiveElement);
    }

    [Fact]
    public void Keyboard_Enter_SubmitsTheFormOfTheFocusedInput()
    {
        var document = Load("<form id=f><input id=a><button>Send</button></form>");
        var submitted = 0;
        document.GetElementById("f")!.AddEventListener("submit", e =>
        {
            submitted++;
            e.PreventDefault();
        });
        ((HtmlElement)document.GetElementById("a")!).Focus();

        document.BrowsingContext!.Input.Keyboard.Press("Enter");

        Assert.Equal(1, submitted);
    }

    [Theory]
    [InlineData("<input id=a><input>", 0)] // Two fields that block the implicit submission
    [InlineData("<input id=a><input type=date>", 1)]
    [InlineData("<input id=a><input type=datetime-local><input type=time>", 1)]
    [InlineData("<input id=a><input type=number>", 0)]
    public void Keyboard_Enter_ImplicitSubmissionWithoutSubmitButton(string content, int expected)
    {
        var document = Load("<form id=f>" + content + "</form>");
        var submitted = 0;
        document.GetElementById("f")!.AddEventListener("submit", e =>
        {
            submitted++;
            e.PreventDefault();
        });
        ((HtmlElement)document.GetElementById("a")!).Focus();

        document.BrowsingContext!.Input.Keyboard.Press("Enter");

        Assert.Equal(expected, submitted);
    }

    [Fact]
    public void Keyboard_InsertText_FiresInputEventsWithoutKeyboardEvents()
    {
        var document = Load("<div id=a contenteditable></div>");
        var editable = (HtmlElement)document.GetElementById("a")!;
        editable.Focus();
        var events = new List<string>();
        foreach (var type in (string[])["keydown", "keyup", "beforeinput", "input"])
        {
            document.AddEventListener(type, e => events.Add(e is InputEvent inputEvent ? $"{e.Type}:{inputEvent.InputType}:{inputEvent.Data}" : e.Type));
        }

        document.BrowsingContext!.Input.Keyboard.InsertText("héllo");

        Assert.Equal("héllo", editable.TextContent);
        Assert.Equal(["beforeinput:insertText:héllo", "input:insertText:héllo"], events);
    }

    [Fact]
    public void Keyboard_KeyboardKey_UsesTheGivenValues()
    {
        var document = Load("<input id=a>");
        ((HtmlElement)document.GetElementById("a")!).Focus();
        KeyboardEvent? received = null;
        document.AddEventListener("keydown", e => received = (KeyboardEvent)e);

        document.BrowsingContext!.Input.Keyboard.Down(new KeyboardKey("Enter") { Code = "NumpadEnter", Location = 3 });

        Assert.NotNull(received);
        Assert.Equal("Enter", received.Key);
        Assert.Equal("NumpadEnter", received.Code);
        Assert.Equal(3u, received.Location);
        Assert.Equal(13u, received.KeyCode);
    }

    [Fact]
    public void ResetClickCounts_TheNextClickIsASingleClick()
    {
        var document = _contexts.Create().Navigate("https://example.com/", _ => "<!DOCTYPE html><button id=a style='display: block; width: 100px; height: 30px'>Click</button>");
        var input = document.DefaultView!.BrowsingContext!.Input;
        var details = new List<string>();
        var button = document.GetElementById("a")!;
        button.AddEventListener("click", e => details.Add("click " + ((UIEvent)e).Detail));
        button.AddEventListener("dblclick", _ => details.Add("dblclick"));

        Click();
        input.ResetClickCounts();
        Click();
        Click();
        Assert.Equal(["click 1", "click 1", "click 2", "dblclick"], details);

        void Click()
        {
            input.Mouse.Move(20, 20);
            input.Mouse.Down();
            input.Mouse.Up();
        }
    }

    [Fact]
    public void ShowFilePicker_IsInvokedWhenTheUserActivatesAFileInput()
    {
        var shown = new List<(CallbackContext Context, HtmlInputElement Input)>();
        var document = _contexts.Create(new BrowsingContextOptions { ShowFilePicker = (callbackContext, input) => shown.Add((callbackContext, input)) }).Navigate("https://example.com/", _ => "<!DOCTYPE html>" + Style + "<input id=a type=file multiple style='display: block; width: 100px; height: 30px'>");
        _contexts.EventLoop.RunUntilIdle();
        var mouse = document.BrowsingContext!.Input.Mouse;

        mouse.Move(10, 10);
        mouse.Down();
        mouse.Up();

        var (callbackContext, input) = Assert.Single(shown);
        Assert.Same(document.GetElementById("a"), input);
        Assert.True(input.Multiple);
        Assert.Same(document, callbackContext.Document);
        Assert.Same(document.BrowsingContext, callbackContext.BrowsingContext);
    }

    [Fact]
    public void HitTest_ReturnsTheElementInTheDocumentOfAnIframe()
    {
        var document = Load("<div id=a></div><iframe id=frame srcdoc='<style>body { margin: 0 }</style><p id=inner style=\"margin: 0; height: 50px\">x</p>' style='border: 0; width: 200px; height: 100px'></iframe>");
        var input = document.BrowsingContext!.Input;
        var frame = (HtmlIFrameElement)document.GetElementById("frame")!;
        var innerDocument = frame.ContentDocument!;

        var hit = input.HitTest(10, 110);
        var (x, y) = UserInput.MapToTopLevel(innerDocument, 10, 10);
        var (frameX, frameY) = input.MapToDocument(innerDocument, 10, 110);

        Assert.Same(innerDocument.GetElementById("inner"), hit);
        Assert.Same(document.GetElementById("a"), input.HitTest(10, 10));
        Assert.Equal((10d, 110d), (x, y));
        Assert.Equal((10d, 10d), (frameX, frameY));
    }

    [Fact]
    public void Documentation_ClickAndType()
    {
        #region WebPlatform_UserInput
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => """
            <!DOCTYPE html>
            <style>body { margin: 0 } button { display: block; width: 100px; height: 40px }</style>
            <button>Save</button>
            <input id="name">
            """);

        var clicks = 0;
        document.QuerySelector("button")!.AddEventListener("click", _ => clicks++);

        // The positions are in CSS pixels, in the viewport: the element at the position gets the events
        var input = context.Input;
        input.Mouse.Move(50, 20);
        input.Mouse.Down();
        input.Mouse.Up();
        Assert.Equal(1, clicks);

        // The keys go to the focused element
        var name = (HtmlInputElement)document.GetElementById("name")!;
        name.Focus();
        input.Keyboard.Type("Ada");
        input.Keyboard.Press("Backspace");
        Assert.Equal("Ad", name.Value);
        #endregion
    }

    [Fact]
    public void Documentation_SelectAndPinchZoom()
    {
        #region WebPlatform_SelectAndPinchZoom
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => """
            <!DOCTYPE html>
            <style>body { margin: 0 } p { margin: 0; font-size: 20px }</style>
            <p>Hello world</p>
            """);

        // A double click selects the word under the pointer (a drag selects from the press to the pointer)
        var input = context.Input;
        input.Mouse.Move(5, 10);
        input.Mouse.Down();
        input.Mouse.Up();
        input.Mouse.Down();
        input.Mouse.Up();
        Assert.Equal("Hello", document.GetSelection()!.ToString());

        // A pinch of the touchpad zooms the visual viewport 2x around the center of the 800x600 viewport: the screenshots
        // show the area (200, 150)-(600, 450), magnified
        input.Pinch(400, 300, 2);
        var visualViewport = document.DefaultView!.VisualViewport!;
        Assert.Equal(2, visualViewport.Scale);
        Assert.Equal((200, 150), (visualViewport.OffsetLeft, visualViewport.OffsetTop));

        // The positions of the input stay in the layout viewport: map a position of a screenshot to click it
        Assert.Equal((210, 155), input.MapFromVisualViewport(20, 10));
        #endregion
    }

    [Fact]
    public void Documentation_TwoFingers()
    {
        #region WebPlatform_TwoFingers
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => """
            <!DOCTYPE html>
            <style>body { margin: 0 }</style>
            <p>Hello world</p>
            """);

        var touchCounts = new List<int>();
        document.AddEventListener("touchstart", e => touchCounts.Add(((TouchEvent)e).Touches.Count));

        // Each touch pointer is a finger: Down() starts its contact at its position
        var input = context.Input;
        var finger1 = input.CreatePointer("touch");
        var finger2 = input.CreatePointer("touch");
        finger1.Move(300, 300);
        finger1.Down();
        finger2.Move(500, 300);
        finger2.Down();

        // The touches of a touch event are the fingers in contact
        Assert.Equal([1, 2], touchCounts);

        // The fingers move apart: the distance between them doubles, so the visual viewport is zoomed 2x, and the point
        // under their middle (400, 300) moves under their new middle (500, 300)
        finger2.Move(700, 300);
        var visualViewport = document.DefaultView!.VisualViewport!;
        Assert.Equal(2, visualViewport.Scale);
        Assert.Equal((150, 150), (visualViewport.OffsetLeft, visualViewport.OffsetTop));

        finger2.Up();
        finger1.Up();
        #endregion
    }
}
