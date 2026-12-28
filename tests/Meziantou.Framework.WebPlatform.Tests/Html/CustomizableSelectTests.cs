using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

/// <summary>The select element rendered with base appearance (https://html.spec.whatwg.org/multipage/rendering.html#the-select-element-2) and its picker.</summary>
public sealed class CustomizableSelectTests : IDisposable
{
    private const string Style = "<style>body { margin: 0 } select, select::picker(select) { appearance: base-select }</style>";
    private const string Options = "<option id=one>one</option><option id=two>two</option><option id=three disabled>three</option><option id=four>four</option>";

    private readonly BrowsingContextScope _contexts = new();

    public void Dispose() => _contexts.Dispose();

    private Document Load(string html, string style = Style)
    {
        var document = _contexts.Create().Navigate("https://example.com/", _ => "<!DOCTYPE html>" + style + html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private static HtmlSelectElement Select(Document document) => (HtmlSelectElement)document.QuerySelector("select")!;

    private void Click(Element element)
    {
        var rect = element.GetBoundingClientRect();
        var mouse = element.NodeDocument.BrowsingContext!.Input.Mouse;
        mouse.Move(rect.Left + (rect.Width / 2), rect.Top + (rect.Height / 2));
        mouse.Down();
        mouse.Up();
        _contexts.EventLoop.RunUntilIdle();
    }

    private void Press(Document document, string key)
    {
        var target = document.ActiveElement!;
        EventDispatcher.Dispatch(new KeyboardEvent("keydown", new KeyboardEventInit { Key = key, Bubbles = true, Cancelable = true, Composed = true }) { IsTrusted = true }, target);
        _contexts.EventLoop.RunUntilIdle();
    }

    [Fact]
    public void UserAgentStyleSheet_DependsOnTheAppearance()
    {
        var document = Load("<select id=base><option>one</select><select id=native style='appearance: auto'><option>one</select><select id=list multiple><option>one</select>");
        var window = document.DefaultView!;
        var baseStyle = window.GetComputedStyle(document.GetElementById("base")!);
        Assert.Equal("inline-flex", baseStyle.GetPropertyValue("display"));
        Assert.Equal("rgba(0, 0, 0, 0)", baseStyle.GetPropertyValue("background-color"));
        Assert.Equal("content", baseStyle.GetPropertyValue("field-sizing"));

        Assert.Equal("inline-block", window.GetComputedStyle(document.GetElementById("native")!).GetPropertyValue("display"));

        // A list box with base appearance is a scroll container of its options
        var listStyle = window.GetComputedStyle(document.GetElementById("list")!);
        Assert.Equal("inline-block", listStyle.GetPropertyValue("display"));
        Assert.Equal("auto", listStyle.GetPropertyValue("overflow-y"));

        // The options are slotted in the select popover: they are flex containers with base appearance
        Assert.Equal("flex", window.GetComputedStyle(document.QuerySelector("#base option")!).GetPropertyValue("display"));
        Assert.Equal("block", window.GetComputedStyle(document.QuerySelector("#native option")!).GetPropertyValue("display"));
    }

    [Fact]
    public void Options_InheritFromThePicker()
    {
        var document = Load("<select><button>b</button><option id=one>one</select>", Style + "<style>select::picker(select) { color: rgb(1, 2, 3) }</style>");
        var window = document.DefaultView!;
        Assert.Equal("rgb(1, 2, 3)", window.GetComputedStyle(document.GetElementById("one")!).GetPropertyValue("color"));
        Assert.NotEqual("rgb(1, 2, 3)", window.GetComputedStyle(document.QuerySelector("button")!).GetPropertyValue("color"));
    }

    [Fact]
    public void HighlightPseudoElements_OfTheOptionsInheritFromTheOnesOfThePicker()
    {
        var document = Load("<select><button>b</button><option id=one>one</select>", Style + """
            <style>
              select::selection { color: rgb(0, 0, 255); background-color: rgb(255, 0, 0) }
              select::picker(select)::selection { background-color: rgb(0, 128, 0) }
              select::picker(select)::highlight(foo) { text-decoration-line: underline }
            </style>
            """);
        var window = document.DefaultView!;
        var option = document.GetElementById("one")!;

        // The highlight pseudo-elements of the picker inherit from the ones of the select element, and the ones of its contents
        // from the ones of the picker
        Assert.Equal("rgb(0, 128, 0)", window.GetComputedStyle(option, "::selection").GetPropertyValue("background-color"));
        Assert.Equal("rgb(0, 0, 255)", window.GetComputedStyle(option, "::selection").GetPropertyValue("color"));
        Assert.Equal("underline", window.GetComputedStyle(option, "::highlight(foo)").GetPropertyValue("text-decoration-line"));
        Assert.Equal("none", window.GetComputedStyle(option, "::highlight(bar)").GetPropertyValue("text-decoration-line"));

        // The button is not in the picker
        Assert.Equal("rgb(255, 0, 0)", window.GetComputedStyle(document.QuerySelector("button")!, "::selection").GetPropertyValue("background-color"));
    }

    [Fact]
    public void Click_OpensThePickerBelowTheSelectAndFocusesTheSelectedOption()
    {
        var document = Load("<select>" + Options + "</select>");
        var select = Select(document);
        var one = document.GetElementById("one")!;
        Assert.False(select.Matches(":open"));
        Assert.Equal(0, one.GetBoundingClientRect().Height);

        Click(select);
        Assert.True(select.Matches(":open"));
        Assert.Same(one, document.ActiveElement);

        // The picker is anchored to the select element: its options are boxes below it
        var selectRect = select.GetBoundingClientRect();
        var optionRect = one.GetBoundingClientRect();
        Assert.True(optionRect.Height >= 24);
        Assert.True(optionRect.Top >= selectRect.Bottom);
        Assert.Equal(selectRect.Left + 1, optionRect.Left);

        // A second press on the select element closes the picker and focuses the select element
        Click(select);
        Assert.False(select.Matches(":open"));
        Assert.Same(select, document.ActiveElement);
    }

    [Fact]
    public void ClickOnAnOption_PicksItAndClosesThePicker()
    {
        var document = Load("<select>" + Options + "</select>");
        var select = Select(document);
        var events = new List<string>();
        select.AddEventListener("input", _ => events.Add("input"));
        select.AddEventListener("change", _ => events.Add("change"));

        Click(select);
        Click(document.GetElementById("three")!);
        Assert.True(select.Matches(":open"));
        Assert.Equal("one", select.Value);

        Click(document.GetElementById("two")!);
        Assert.False(select.Matches(":open"));
        Assert.Equal("two", select.Value);
        Assert.Equal(["input", "change"], events);
        Assert.Same(select, document.ActiveElement);
    }

    [Fact]
    public void Keyboard_OpensThePickerFocusesTheOptionsAndPicks()
    {
        var document = Load("<select>" + Options + "</select>");
        var select = Select(document);
        select.Focus();
        Press(document, "ArrowDown");
        Assert.True(select.Matches(":open"));
        Assert.Equal("one", document.ActiveElement!.Id);

        // The disabled option is skipped, and the value does not change until an option is picked
        Press(document, "ArrowDown");
        Press(document, "ArrowDown");
        Assert.Equal("four", document.ActiveElement!.Id);
        Press(document, "Home");
        Assert.Equal("one", document.ActiveElement!.Id);
        Press(document, "t");
        Assert.Equal("two", document.ActiveElement!.Id);
        Assert.Equal("one", select.Value);

        Press(document, "Enter");
        Assert.False(select.Matches(":open"));
        Assert.Equal("two", select.Value);
        Assert.Same(select, document.ActiveElement);
    }

    [Fact]
    public void EscapeAndLightDismiss_CloseThePicker()
    {
        var document = Load("<select>" + Options + "</select><div id=outside style='position: absolute; left: 400px; top: 300px; width: 50px; height: 50px'></div>");
        var select = Select(document);
        Click(select);
        Press(document, "Escape");
        Assert.False(select.Matches(":open"));
        Assert.Same(select, document.ActiveElement);

        Click(select);
        Assert.True(select.Matches(":open"));
        Click(document.GetElementById("outside")!);
        Assert.False(select.Matches(":open"));
    }

    [Fact]
    public void Picker_HidesTheOtherPopoversButItsAncestors()
    {
        var document = Load("<div popover id=p1><select>" + Options + "</select></div><div popover id=p2>other</div>");
        var p1 = (HtmlElement)document.GetElementById("p1")!;
        var p2 = (HtmlElement)document.GetElementById("p2")!;
        p1.ShowPopover();
        _contexts.EventLoop.RunUntilIdle();
        var select = Select(document);
        Click(select);
        Assert.True(select.Matches(":open"));
        Assert.True(p1.Matches(":popover-open"));

        // Another auto popover hides the picker and the popover of the select element
        p2.ShowPopover();
        Assert.False(select.Matches(":open"));
        Assert.False(p1.Matches(":popover-open"));
    }

    [Fact]
    public void ButtonAndFallbackText()
    {
        var document = Load("<select id=a><option>first<option selected>second label</select><select id=b><button><selectedcontent></selectedcontent></button><option>x</select>");
        var a = document.GetElementById("a")!;

        // The select fallback button text is the label of the selected option: the box is sized by it
        var width = a.GetBoundingClientRect().Width;
        ((HtmlSelectElement)a).SelectedIndex = 0;
        Assert.True(a.GetBoundingClientRect().Width < width);

        // The button of a select element is inert: the select element is the target of the pointer
        var b = document.GetElementById("b")!;
        var rect = b.GetBoundingClientRect();
        Assert.Same(b, document.ElementFromPoint(rect.Left + 12, rect.Top + (rect.Height / 2)));
        Assert.Equal("x", document.QuerySelector("selectedcontent")!.TextContent);
    }

    [Fact]
    public void InsertingASelectedContent_PerformsThePendingUpdateOfTheSelect()
    {
        var document = Load("<select><button><selectedcontent></selectedcontent></button><option>one<option>two</select>");
        var select = Select(document);
        var selectedContent = document.QuerySelector("selectedcontent")!;
        Assert.Equal("one", selectedContent.TextContent);

        select.Options[0]!.Remove();
        var inserted = document.CreateElement("selectedcontent");
        document.QuerySelector("button")!.AppendChild(inserted);

        Assert.Equal("two", selectedContent.TextContent);
        Assert.Equal("two", inserted.TextContent);
    }

    [Fact]
    public void SelectedContentOfAMultipleSelect_ContainsAClonedOptionPerOption()
    {
        var document = Load("<select multiple size=1><button><selectedcontent></selectedcontent></button><option id=one selected>one<option id=two>two<option id=three selected>three</select>");
        var select = Select(document);
        var selectedContent = document.QuerySelector("selectedcontent")!;

        Assert.Equal("<option id=\"one\" selected=\"\">one</option><option id=\"two\">two</option><option id=\"three\" selected=\"\">three</option>", selectedContent.InnerHtml);
        Assert.Equal(3u, select.Options.Length);
        Assert.Equal(["one", "three"], select.SelectedOptions.Select(option => ((HtmlOptionElement)option).Text));

        // The clones that are not selected are hidden
        var clones = selectedContent.Children.ToArray();
        var window = document.DefaultView!;
        Assert.Equal("none", window.GetComputedStyle(clones[1]).GetPropertyValue("display"));
        Assert.NotEqual("none", window.GetComputedStyle(clones[0]).GetPropertyValue("display"));

        // Only the selectedness of the clones is kept up to date: they are not replaced
        select.Options[1]!.Selected = true;
        select.Options[0]!.Selected = false;
        select.Options[1]!.TextContent = "TWO";
        Assert.Equal(clones, selectedContent.Children.ToArray());
        Assert.Equal([false, true, true], clones.Select(clone => ((HtmlOptionElement)clone).Selected));
        Assert.Equal("two", clones[1].TextContent);
        Assert.Equal("none", window.GetComputedStyle(clones[0]).GetPropertyValue("display"));

        // Inserting an option clones the options again, in a microtask
        var four = document.CreateElement("option");
        four.TextContent = "four";
        select.AppendChild(four);
        Assert.Equal(3u, selectedContent.ChildElementCount);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["one", "TWO", "three", "four"], selectedContent.Children.Select(clone => clone.TextContent));
    }

    [Fact]
    public void SelectedContent_FollowsTheMultipleAttribute()
    {
        var document = Load("<select><button><selectedcontent></selectedcontent></button><option>one<option selected>two</select>");
        var select = Select(document);
        var selectedContent = document.QuerySelector("selectedcontent")!;
        Assert.Equal("two", selectedContent.InnerHtml);

        select.SetAttribute("multiple", "");
        Assert.Equal("<option>one</option><option selected=\"\">two</option>", selectedContent.InnerHtml);

        // Moving an option changes the order of the clones
        select.MoveBefore(select.Options[1]!, select.Options[0]);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["two", "one"], selectedContent.Children.Select(clone => clone.TextContent));

        select.RemoveAttribute("multiple");
        Assert.Equal("two", selectedContent.InnerHtml);
    }

    [Fact]
    public void SelectedContentOfAMultipleSelect_IsFilledWhenTheSelectIsParsed()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><select multiple><button><selectedcontent></selectedcontent></button><option selected>one</option><option>two</option></select>");
        Assert.Equal("<option selected=\"\">one</option><option>two</option>", document.QuerySelector("selectedcontent")!.InnerHtml);
    }

    [Fact]
    public void SelectedContentAfterTheSelectedOption_KeepsItsParsedChildrenAfterTheClone()
    {
        // The insertion steps of the selectedcontent clone the option selected at that time, then the parser appends the
        // children of the markup: the serialization of the document does not round trip
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><select><option selected>five</option><button><selectedcontent>five</selectedcontent></button></select>");
        Assert.Equal("fivefive", document.QuerySelector("selectedcontent")!.InnerHtml);

        // The children are replaced when an option is parsed after the selectedcontent
        document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><select><button><selectedcontent>old</selectedcontent></button><option selected>five</option></select>");
        Assert.Equal("five", document.QuerySelector("selectedcontent")!.InnerHtml);
    }

    [Fact(Timeout = 30_000)]
    public async Task SelectedContentWhoseCloneContainsAButton_IsSplitByTheParsingOfItsSerialization()
    {
        await Task.Yield();

        // The option contains a button, so its clone in the selectedcontent of the button of the select does too. When the
        // serialization is parsed, the start tag of the cloned button closes the button that contains the selectedcontent, so the
        // cloned button and its selectedcontent become children of the select: each round trip doubles the buttons
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><select multiple><button><selectedcontent></selectedcontent></button><option><button><selectedcontent></selectedcontent></button></option></select>");
        Assert.Equal("<option><button><selectedcontent></selectedcontent></button></option>", document.QuerySelector("selectedcontent")!.InnerHtml);

        var html = document.ToHtml();
        for (var i = 1; i <= 8; i++)
        {
            document = HtmlDocumentParser.ParseDocument(html);
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(1u, document.QuerySelectorAll("select > option").Length);
            Assert.Equal(1u << i, document.QuerySelectorAll("select > button").Length);
            Assert.Equal("<option><button><selectedcontent></selectedcontent></button></option>", document.QuerySelector("selectedcontent")!.InnerHtml);
            html = document.ToHtml();
        }
    }

    [Fact]
    public void SelectedContentInTemplateWhoseCloneContainsAButton_IsSplitByTheParsingOfItsSerialization()
    {
        // The children parsed steps of a multiple select clone its options in the contents of a template too (they are not
        // connected), so the start tag of the cloned button closes the button that contains the selectedcontent when the
        // serialization is parsed: each round trip adds a button to the select
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><template><select multiple><button><selectedcontent></selectedcontent></button><option><button></button></option></select></template>");
        var content = ((HtmlTemplateElement)document.QuerySelector("template")!).Content;
        Assert.Equal("<option><button></button></option>", content.QuerySelector("selectedcontent")!.InnerHtml);

        var html = document.ToHtml();
        for (var i = 1; i <= 4; i++)
        {
            document = HtmlDocumentParser.ParseDocument(html);
            content = ((HtmlTemplateElement)document.QuerySelector("template")!).Content;
            Assert.Equal(1u, content.QuerySelectorAll("select > option").Length);
            Assert.Equal((uint)(i + 1), content.QuerySelectorAll("select > button").Length);
            Assert.Equal("<option><button></button></option>", content.QuerySelector("selectedcontent")!.InnerHtml);
            html = document.ToHtml();
        }
    }

    [Fact]
    public void SelectedContentInAnchorWhoseCloneContainsAnAnchor_IsClosedByTheParsingOfItsSerialization()
    {
        // The option contains an a element, so its clone in the selectedcontent of the a element does too. When the serialization
        // is parsed, the start tag of the cloned a element runs the adoption agency algorithm, which closes the elements up to the
        // outer a element, the selectedcontent included: the next cloned option is an option of the select, so each round trip
        // adds an option to the select
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><select multiple><a><selectedcontent></selectedcontent></a><option><a>x</a></option><option>y</option></select>");
        Assert.Equal("<option><a>x</a></option><option>y</option>", document.QuerySelector("selectedcontent")!.InnerHtml);

        var html = document.ToHtml();
        for (var i = 1; i <= 4; i++)
        {
            document = HtmlDocumentParser.ParseDocument(html);
            var select = (HtmlSelectElement)document.QuerySelector("select")!;
            Assert.Equal((uint)(i + 2), select.Options.Length);
            Assert.Equal((uint)(i + 2), document.QuerySelector("selectedcontent")!.ChildElementCount);
            Assert.Equal((uint)i, document.QuerySelectorAll("select > a:not(:has(selectedcontent))").Length);
            html = document.ToHtml();
        }
    }

    [Fact]
    public void SelectedContentOfSelectNestedInSelect_IsEnabledByTheParsingOfItsSerialization()
    {
        // The start tag of a select in a table is foster parented into the outer select, so the inner select (in a cell of the
        // table) is nested in the outer select and its selectedcontent element is disabled. The start tag of the fostered
        // select closes the outer select when the serialization is parsed: the selectedcontent element is enabled, and it
        // follows the option of the select, so each round trip adds a copy of the option to it
        var document = HtmlDocumentParser.ParseDocument("<select><table><select><td><select><table><option>2<td><selectedcontent>");
        Assert.Equal("<select><select></select><table><tbody><tr><td><select><option>2</option><table><tbody><tr><td><selectedcontent></selectedcontent></td></tr></tbody></table></select></td></tr></tbody></table></select>", document.Body!.InnerHtml);

        var html = document.ToHtml();
        for (var i = 1; i <= 4; i++)
        {
            document = HtmlDocumentParser.ParseDocument(html);
            Assert.Equal(new string('2', i), document.QuerySelector("selectedcontent")!.TextContent);
            html = document.ToHtml();
        }
    }

    [Fact]
    public void ListBoxWithBaseAppearance_TogglesTheOptions()
    {
        var document = Load("<button id=before>b</button><select multiple>" + Options + "</select><select size=3 id=single>" + Options.Replace("id=", "class=", StringComparison.Ordinal) + "</select>", "<style>body { margin: 0 } select { appearance: base-select }</style>");
        var select = Select(document);
        var one = (HtmlOptionElement)document.GetElementById("one")!;
        var two = (HtmlOptionElement)document.GetElementById("two")!;
        Click(one);
        Click(two);
        Assert.True(one.Selected && two.Selected);
        Assert.Same(two, document.ActiveElement);
        Click(two);
        Assert.False(two.Selected);
        Click(document.GetElementById("three")!);
        Assert.Equal(1u, select.SelectedOptions.Length);

        // The space key toggles the focused option, the arrow keys focus the other ones (the disabled option is skipped)
        two.Focus();
        Press(document, "ArrowDown");
        Assert.Equal("four", document.ActiveElement!.Id);
        Press(document, " ");
        Assert.Equal(2u, select.SelectedOptions.Length);

        // A press on the selected option of a single selection keeps it selected; with the Control key, it unselects it
        var single = (HtmlSelectElement)document.GetElementById("single")!;
        var first = single.QuerySelector(".one")!;
        Click(first);
        Assert.Equal(0, single.SelectedIndex);
        Click(first);
        Assert.Equal(0, single.SelectedIndex);
        var keyboard = document.BrowsingContext!.Input.Keyboard;
        keyboard.Down("Control");
        Click(first);
        keyboard.Up("Control");
        Assert.Equal(-1, single.SelectedIndex);

        // The space key unselects the focused option when it is selected
        Click(first);
        Assert.Equal(0, single.SelectedIndex);
        Press(document, " ");
        Assert.Equal(-1, single.SelectedIndex);
    }

    [Fact]
    public void ListBoxWithBaseAppearance_APressOnTheSelectedOptionMakesItDirty()
    {
        // The user's choice is kept when the selected attribute of the option is removed afterwards
        var document = Load("<select size=3><option selected id=one>one</option><option>two</option></select>", "<style>body { margin: 0 } select { appearance: base-select }</style>");
        var select = Select(document);
        var events = new List<string>();
        select.AddEventListener("change", _ => events.Add("change"));
        var one = (HtmlOptionElement)document.GetElementById("one")!;
        Click(one);
        one.RemoveAttribute("selected");

        Assert.Equal(0, select.SelectedIndex);
        Assert.Empty(events);
    }

    [Fact]
    public void NativeAppearance_KeysPickTheOptionsAndTheStateOfThePickerIsTracked()
    {
        var document = Load("<select>" + Options + "</select>", "<style>body { margin: 0 }</style>");
        var select = Select(document);
        var events = new List<string>();
        select.AddEventListener("change", _ => events.Add(select.Value));
        select.Focus();
        Press(document, "ArrowDown");
        Press(document, "ArrowDown");
        Assert.Equal(["two", "four"], events);
        Assert.False(select.Matches(":open"));

        Click(select);
        Assert.True(select.Matches(":open"));
        Press(document, "Escape");
        Assert.False(select.Matches(":open"));
    }

    [Fact]
    public void ChangingTheAppearance_ClosesThePicker()
    {
        var document = Load("<select>" + Options + "</select>");
        var select = Select(document);
        Click(select);
        Assert.True(select.Matches(":open"));
        select.SetAttribute("style", "appearance: auto");
        document.CheckOpenSelectPickers();
        Assert.False(select.Matches(":open"));
    }

    [Fact]
    public void Picker_ScrollsTheFocusedOptionIntoView()
    {
        var options = string.Concat(Enumerable.Range(1, 200).Select(i => $"<option id=o{i}>Option {i}</option>"));
        var document = Load("<select>" + options + "</select>");
        var select = Select(document);
        select.Value = "Option 100";
        Click(select);
        var selected = document.GetElementById("o100")!;
        Assert.Same(selected, document.ActiveElement);

        // The select popover is a scroll container in the space under the select element: the selected option is in it
        var rect = selected.GetBoundingClientRect();
        Assert.True(rect.Top >= select.GetBoundingClientRect().Bottom, $"top {rect.Top}");
        Assert.True(rect.Bottom <= 600, $"bottom {rect.Bottom}");

        // PageDown focuses the last option of the scrollport, then scrolls by a page
        Press(document, "PageDown");
        var first = document.ActiveElement!;
        Assert.Equal(rect.Top, selected.GetBoundingClientRect().Top);
        Assert.NotSame(selected, first);
        Press(document, "PageDown");
        Assert.NotSame(first, document.ActiveElement);
        Assert.NotEqual(rect.Top, selected.GetBoundingClientRect().Top);
    }

    [Fact]
    public void NativeListBox_APressOnARowPicksItsOption()
    {
        var document = Load("<select multiple size=4 style='font: 16px/20px monospace; padding: 0; border: 1px solid'>" + Options + "</select>", "<style>body { margin: 0 }</style>");
        var select = Select(document);
        var mouse = document.BrowsingContext!.Input.Mouse;
        var changes = 0;
        select.AddEventListener("change", _ => changes++);

        // The rows have the line height of the select element
        mouse.Move(10, 1 + 30);
        mouse.Down();
        mouse.Up();
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("two", select.Value);
        Assert.Equal(1, changes);

        // The disabled option is not picked
        mouse.Move(10, 1 + 50);
        mouse.Down();
        mouse.Up();
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("two", select.Value);

        // The arrow keys select the next option that is not disabled
        Assert.Same(select, document.ActiveElement);
        Press(document, "ArrowDown");
        Assert.Equal("four", select.Value);
        Assert.Equal(1u, select.SelectedOptions.Length);
    }

    [Fact]
    public void SelectedContent_InsertingAnother_UpdatesAllOfThem()
    {
        var document = Load("<select><button><selectedcontent></selectedcontent></button><option>one</option></select>");
        var select = Select(document);
        var first = select.QuerySelector("selectedcontent")!;
        Assert.Equal("one", first.InnerHtml);

        first.TextContent = "changed";
        var second = document.CreateElement("selectedcontent");
        first.After(second);
        Assert.Equal("one", first.InnerHtml);
        Assert.Equal("one", second.InnerHtml);
    }
}
