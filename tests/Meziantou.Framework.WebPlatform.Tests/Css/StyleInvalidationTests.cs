using System.Globalization;
using Meziantou.Framework.WebPlatform.Animations;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css;

/// <summary>
/// The invalidation of the computed styles element by element (see StyleEngine.Invalidation.cs): the styles of the elements a
/// change may affect are computed again, the other styles are kept (the same <see cref="ComputedStyle"/> instances).
/// </summary>
public sealed class StyleInvalidationTests : IDisposable
{
    private const string Green = "rgb(0, 128, 0)";
    private const string Red = "rgb(255, 0, 0)";

    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();

    public void Dispose() => _contexts.Dispose();

    private Document Parse(string html)
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock });
        var document = context.Navigate(_ => "<!DOCTYPE html>" + html);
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

    private static Element Find(Document document, string selector) => document.QuerySelector(selector)!;

    private static string Get(Document document, string selector, string property) =>
        document.DefaultView!.GetComputedStyle(Find(document, selector)).GetPropertyValue(property);

    private static ComputedStyle Style(Document document, string selector) => document.GetStyleEngine().GetStyle(Find(document, selector));

    /// <summary>Computes the styles of all the elements of the document.</summary>
    private static Dictionary<Element, ComputedStyle> ComputeAll(Document document)
    {
        var engine = document.GetStyleEngine();
        var result = new Dictionary<Element, ComputedStyle>();
        foreach (var node in document.QuerySelectorAll("*"))
        {
            var element = (Element)node;
            result[element] = engine.GetStyle(element);
        }

        return result;
    }

    /// <summary>Returns the ids of the elements whose style was computed again since <paramref name="before"/>.</summary>
    private static string[] Restyled(Document document, Dictionary<Element, ComputedStyle> before)
    {
        var after = ComputeAll(document);
        return [.. before.Where(entry => after.TryGetValue(entry.Key, out var style) && !ReferenceEquals(style, entry.Value)).Select(entry => entry.Key.Id is { Length: > 0 } id ? id : entry.Key.LocalName)];
    }

    [Fact]
    public void ClassChange_RestylesTheElementAndTheDescendantsWhoseRulesMatch()
    {
        var document = Parse("<style>.on { color: green } .on .b { color: green }</style><div id=a><span id=b class=b></span><span id=c></span></div><div id=d><span id=e class=b></span></div>");
        var engine = document.GetStyleEngine();
        var before = ComputeAll(document);
        var count = engine.ElementInvalidationCount;

        Find(document, "#a").ClassList.Add("on");
        Assert.Equal(Green, Get(document, "#a", "color"));
        Assert.Equal(Green, Get(document, "#b", "color"));
        Assert.Equal(Green, Get(document, "#c", "color")); // (inherited)
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#e", "color"));
        Assert.Equal(["a", "b", "c"], Restyled(document, before));
        Assert.Equal(count + 1, engine.ElementInvalidationCount);
    }

    [Fact]
    public void ClassChange_WithoutRule_KeepsAllTheStyles()
    {
        var document = Parse("<style>.on { color: green }</style><div id=a><span id=b></span></div>");
        var before = ComputeAll(document);
        Find(document, "#a").ClassList.Add("unused");
        Assert.Empty(Restyled(document, before));
    }

    private Document ParseWithStyleSheets()
    {
        var document = Parse("<style>#a { color: red } @media all { #b { color: red } }</style><div id=a></div><div id=b></div>");
        document.AdoptedStyleSheets.Add(new CssStyleSheet(document));
        return document;
    }

    private static void ChangeStyleSheet(Document document, string change)
    {
        var sheet = (CssStyleSheet)document.StyleSheets[0];
        switch (change)
        {
            case "insertRule":
                sheet.InsertRule("#a { color: green }", sheet.CssRules.Length);
                break;
            case "deleteRule":
                sheet.DeleteRule(0);
                break;
            case "declaration":
                ((CssStyleRule)sheet.CssRules[0]).Style.SetProperty("color", "green");
                break;
            case "selectorText":
                ((CssStyleRule)sheet.CssRules[0]).SelectorText = "#b";
                break;
            case "media":
                sheet.Media.MediaText = "print";
                break;
            case "disabled":
                sheet.Disabled = true;
                break;
            case "groupingRule":
                ((CssMediaRule)sheet.CssRules[1]).InsertRule("#b { color: green }", 1);
                break;
            case "ruleMedia":
                ((CssMediaRule)sheet.CssRules[1]).Media.AppendMedium("print");
                break;
            case "adoptedStyleSheets":
                var adopted = new CssStyleSheet(document);
                adopted.ReplaceSync("#a { color: green }");
                document.AdoptedStyleSheets.Add(adopted);
                break;
            case "replaceSync":
                document.AdoptedStyleSheets[0].ReplaceSync("#a { color: green }");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, message: null);
        }
    }

    [Theory]
    [InlineData("insertRule")]
    [InlineData("deleteRule")]
    [InlineData("declaration")]
    [InlineData("selectorText")]
    [InlineData("media")]
    [InlineData("disabled")]
    [InlineData("groupingRule")]
    [InlineData("ruleMedia")]
    [InlineData("adoptedStyleSheets")]
    [InlineData("replaceSync")]
    public void StyleSheetChange_InvalidatesTheStylesOfTheDocument(string change)
    {
        var document = ParseWithStyleSheets();
        var engine = document.GetStyleEngine();
        var before = ComputeAll(document);
        var version = engine.Version;

        ChangeStyleSheet(document, change);
        Assert.NotEqual(version, engine.Version);
        Assert.NotEmpty(Restyled(document, before));
    }

    [Theory]
    [InlineData("insertRule")]
    [InlineData("deleteRule")]
    [InlineData("declaration")]
    [InlineData("selectorText")]
    [InlineData("media")]
    [InlineData("disabled")]
    [InlineData("groupingRule")]
    [InlineData("ruleMedia")]
    [InlineData("adoptedStyleSheets")]
    [InlineData("replaceSync")]
    public void StyleSheetChangeOfAnotherDocument_KeepsTheStylesAndTheLayout(string change)
    {
        var document = ParseWithStyleSheets();
        var other = ParseWithStyleSheets();
        var engine = document.GetStyleEngine();
        var layoutEngine = document.GetLayoutEngine();
        layoutEngine.EnsureLayout();
        var before = ComputeAll(document);
        var version = engine.Version;
        var layoutCount = layoutEngine.LayoutCount;

        ChangeStyleSheet(other, change);
        Assert.Equal(version, engine.Version);
        Assert.Empty(Restyled(document, before));
        Assert.False(layoutEngine.NeedsLayout);
        layoutEngine.EnsureLayout();
        Assert.Equal(layoutCount, layoutEngine.LayoutCount);
    }

    [Fact]
    public void ClassChange_SameCascadedValues_KeepsTheDescendants()
    {
        // The rule of the subtree scope matches no descendant: their styles are checked and kept
        var document = Parse("<style>.on .x { color: green }</style><div id=a><span id=b></span><span id=c></span></div>");
        var before = ComputeAll(document);
        Find(document, "#a").ClassList.Add("on");
        Assert.Empty(Restyled(document, before));
    }

    [Fact]
    public void IdChange()
    {
        var document = Parse("<style>#on { color: green } #on + span { color: green }</style><div id=a></div><span id=b></span><span id=c></span>");
        var before = ComputeAll(document);
        Find(document, "#a").Id = "on";
        Assert.Equal(Green, Get(document, "#on", "color"));
        Assert.Equal(Green, Get(document, "#b", "color"));
        Assert.Equal(["on", "b"], Restyled(document, before));
    }

    [Fact]
    public void AttributeChange_AttributeSelector()
    {
        var document = Parse("<style>[data-state=on] { color: green } [data-state=on] > i { color: green }</style><div id=a data-state=off><i id=b></i></div><div id=c></div>");
        var before = ComputeAll(document);
        Find(document, "#a").SetAttribute("data-state", "on");
        Assert.Equal(Green, Get(document, "#a", "color"));
        Assert.Equal(Green, Get(document, "#b", "color"));
        Assert.Equal(["a", "b"], Restyled(document, before));
    }

    [Fact]
    public void AttributeChange_AttrFunction()
    {
        // No selector references the attribute: the style references it with attr()
        var document = Parse("<style>#a { width: attr(data-width type(<length>)) } #a::before { content: attr(data-label) }</style><div id=a data-width=10px data-label=x></div>");
        Assert.Equal("10px", Get(document, "#a", "width"));
        Assert.Equal("\"x\"", document.DefaultView!.GetComputedStyle(Find(document, "#a"), "::before").GetPropertyValue("content"));
        Find(document, "#a").SetAttribute("data-width", "20px");
        Find(document, "#a").SetAttribute("data-label", "y");
        Assert.Equal("20px", Get(document, "#a", "width"));
        Assert.Equal("\"y\"", document.DefaultView!.GetComputedStyle(Find(document, "#a"), "::before").GetPropertyValue("content"));
    }

    [Theory]
    [InlineData("title")]
    [InlineData("role")]
    [InlineData("translate")]
    [InlineData("accesskey")]
    [InlineData("draggable")]
    [InlineData("autocapitalize")]
    [InlineData("inputmode")]
    [InlineData("enterkeyhint")]
    [InlineData("itemprop")]
    [InlineData("itemscope")]
    [InlineData("itemtype")]
    [InlineData("itemid")]
    [InlineData("itemref")]
    [InlineData("tabindex")]
    [InlineData("data-state")]
    [InlineData("aria-expanded")]
    public void AttributeChange_OnlyReadByTheSelectors_InvalidatesTheStylesElementByElement(string name)
    {
        var document = Parse("<style>.x { color: green }</style><div id=a><span id=b></span></div><div id=c></div>");
        var engine = document.GetStyleEngine();
        var before = ComputeAll(document);
        var elementCount = engine.ElementInvalidationCount;
        var fullCount = engine.FullInvalidationCount;

        Find(document, "#a").SetAttribute(name, "1");
        Assert.Empty(Restyled(document, before));
        Find(document, "#a").RemoveAttribute(name);
        Assert.Empty(Restyled(document, before));
        Assert.Equal(elementCount + 2, engine.ElementInvalidationCount);
        Assert.Equal(fullCount, engine.FullInvalidationCount);
    }

    [Theory]
    [InlineData("lang")]
    [InlineData("dir")]
    [InlineData("alt")]
    [InlineData("src")]
    public void AttributeChange_ReadByTheStylesOfOtherElementsOrTheBoxes_InvalidatesAllTheStyles(string name)
    {
        var document = Parse("<div id=a><span id=b></span></div>");
        var engine = document.GetStyleEngine();
        _ = ComputeAll(document);
        var fullCount = engine.FullInvalidationCount;

        Find(document, "#a").SetAttribute(name, "x");
        _ = ComputeAll(document);
        Assert.Equal(fullCount + 1, engine.FullInvalidationCount);
    }

    private const string FormMarkup = "<form id=f><fieldset id=s><input id=text placeholder=p><input id=check type=checkbox><button id=b>b</button><p id=p>p</p></fieldset></form><a id=link href=x><i id=i>i</i></a><p id=q>q</p>";

    /// <summary>Checks that the styles of all the elements (also of the shadow trees) are the ones computed after an invalidation of all the styles.</summary>
    private static void AssertSameAsNewStyles(Document document)
    {
        var actual = Describe();
        document.IncrementElementStateVersion();
        Assert.Equal(Describe(), actual);

        string Describe() => string.Join('\n', document.ShadowIncludingInclusiveDescendants().OfType<Element>().Select(element =>
        {
            var style = document.GetStyleEngine().GetStyle(element);
            return element.LocalName + "#" + element.Id + " " + string.Join(' ', ((string[])["color", "display", "width", "margin-left", "font-size", "direction"]).Select(style.GetComputedValue));
        }));
    }

    [Theory]
    [InlineData("value", "text")]
    [InlineData("setRangeText", "text")]
    [InlineData("checked", "check")]
    [InlineData("disabled", "b")]
    [InlineData("hidden", "p")]
    [InlineData("href", "link", "i")]
    [InlineData("validity", "text")]
    public void StateChange_KeepsTheStylesOfTheUnrelatedElements(string change, params string[] expected)
    {
        var document = Parse(FormMarkup);
        var engine = document.GetStyleEngine();
        var before = ComputeAll(document);
        var fullCount = engine.FullInvalidationCount;
        ChangeState(document, change);
        Assert.Empty(Restyled(document, before).Except(expected, StringComparer.Ordinal));
        Assert.Equal(fullCount, engine.FullInvalidationCount);
        AssertSameAsNewStyles(document);
    }

    private static void ChangeState(Document document, string change)
    {
        switch (change)
        {
            case "value":
                ((HtmlInputElement)Find(document, "#text")).Value = "x";
                break;

            case "setRangeText":
                ((HtmlInputElement)Find(document, "#text")).SetRangeText("x");
                break;

            case "checked":
                ((HtmlInputElement)Find(document, "#check")).Checked = true;
                break;

            case "disabled":
                Find(document, "#b").SetAttribute("disabled", "");
                break;

            case "hidden":
                Find(document, "#p").SetAttribute("hidden", "");
                break;

            case "href":
                Find(document, "#link").RemoveAttribute("href");
                break;

            case "validity":
                ((HtmlInputElement)Find(document, "#text")).SetCustomValidity("invalid");
                break;
        }
    }

    [Theory]
    [InlineData("value", "#text:not(:placeholder-shown) ~ p", "#p")]
    [InlineData("setRangeText", "#text:not(:placeholder-shown) ~ p", "#p")]
    [InlineData("checked", ":checked ~ p", "#p")]
    [InlineData("checked", "form:has(:checked) ~ p", "#q")]
    [InlineData("checked", "form:has(:checked) + a > i", "#i", true)]
    [InlineData("disabled", ":disabled + p", "#p")]
    [InlineData("disabled", "form:has(:enabled:not(input)) ~ p, p", "#q")]
    [InlineData("hidden", "form:has([hidden]) ~ p", "#q")]
    [InlineData("href", "a:not(:any-link) + p", "#q")]
    [InlineData("validity", "form:invalid ~ p", "#q")]
    [InlineData("validity", "fieldset:invalid > p", "#p")]
    [InlineData("validity", "input:invalid ~ p", "#p")]
    public void StateChange_ReachesTheElementsWhoseRulesMatch(string change, string selector, string target, bool isFull = false)
    {
        var document = Parse("<style>" + selector + " { color: green }</style>" + FormMarkup);
        _ = ComputeAll(document);
        var fullCount = document.GetStyleEngine().FullInvalidationCount;
        ChangeState(document, change);
        Assert.Equal(Green, Get(document, target, "color"));
        Assert.Equal(isFull ? fullCount + 1 : fullCount, document.GetStyleEngine().FullInvalidationCount);
        AssertSameAsNewStyles(document);
    }

    [Fact]
    public void FieldsetDisabled_ReachesItsControls()
    {
        var document = Parse("<style>:disabled { color: green } form:valid { color: green }</style><form id=f><fieldset id=s><legend><input id=l></legend><input id=a required></fieldset></form>");
        _ = ComputeAll(document);
        Assert.NotEqual(Green, Get(document, "#f", "color"));
        Find(document, "#s").SetAttribute("disabled", "");
        Assert.Equal(Green, Get(document, "#a", "color"));
        Assert.Equal(Green, Get(document, "#f", "color"));
        AssertSameAsNewStyles(document);
    }

    [Fact]
    public void FileInput_SelectedFiles()
    {
        var document = Parse("<style>input:invalid { color: green } form:invalid { color: green }</style><form id=f><input id=a type=file required></form><input id=b type=file required>");
        var (a, b) = ((HtmlInputElement)Find(document, "#a"), (HtmlInputElement)Find(document, "#b"));
        WebPlatform.Dom.FileApi.File[] files = [new([], "a.txt"), new([], "b.txt")];
        Check(isEmpty: true);

        a.Files = new WebPlatform.Dom.FileApi.FileList([.. files]);
        Check(isEmpty: false);
        a.Value = "";
        Check(isEmpty: true);

        // The styles are up to date in the events of the selection
        var colors = new List<string>();
        a.AddEventListener("input", _ => colors.Add(Get(document, "#a", "color")));
        a.SelectFilesFromUser(files, []);
        Assert.NotEqual(Green, Assert.Single(colors));
        Check(isEmpty: false);
        a.SelectFilesFromUser([], []);
        Check(isEmpty: true);

        // The files of an input are the ones of another input, or its own ones, and the other input is then cleared
        a.Files = new WebPlatform.Dom.FileApi.FileList([.. files]);
        a.Files = a.Files;
        Assert.Equal(files, a.Files!);
        b.Files = a.Files;
        a.Value = "";
        Assert.Equal(files, b.Files!);
        Assert.Equal(files, b.SelectedFiles);
        Check(isEmpty: true);
        Assert.NotEqual(Green, Get(document, "#b", "color"));

        ((HtmlFormElement)Find(document, "#f")).Reset();
        Check(isEmpty: true);

        void Check(bool isEmpty)
        {
            Assert.Equal(isEmpty, Get(document, "#a", "color") == Green);
            Assert.Equal(isEmpty, Get(document, "#f", "color") == Green);
            Assert.Equal(isEmpty ? "" : "C:\\fakepath\\a.txt", a.Value);
            AssertSameAsNewStyles(document);
        }
    }

    [Fact]
    public void RadioChecked_ReachesItsGroup()
    {
        var document = Parse("<style>:indeterminate { color: green } :checked { width: 50px }</style><input id=a type=radio name=r><p></p><input id=b type=radio name=r>");
        _ = ComputeAll(document);
        Assert.Equal(Green, Get(document, "#b", "color"));
        ((HtmlInputElement)Find(document, "#a")).Checked = true;
        Assert.NotEqual(Green, Get(document, "#b", "color"));
        ((HtmlInputElement)Find(document, "#b")).Checked = true;
        Assert.NotEqual("50px", Get(document, "#a", "width"));
        AssertSameAsNewStyles(document);
    }

    [Fact]
    public void RadioChange_ReachesTheFieldsetsOfTheOtherRadioButtonsOfItsGroup()
    {
        var document = Parse("""
            <style>fieldset:valid > p { color: green } form:valid { width: 50px }</style>
            <fieldset id=f1><input id=a type=radio name=r><p id=p1></p></fieldset>
            <div><fieldset id=f2><div><input id=b type=radio name=r><input id=c type=radio name=r></div><p id=p2></p></fieldset></div>
            """);
        _ = ComputeAll(document);
        Assert.Equal(Green, Get(document, "#p1", "color"));
        Assert.Equal(Green, Get(document, "#p2", "color"));
        var fullCount = document.GetStyleEngine().FullInvalidationCount;

        // A required radio button makes all the radio buttons of its group required
        Find(document, "#b").SetAttribute("required", "");
        Assert.NotEqual(Green, Get(document, "#p1", "color"));
        Assert.NotEqual(Green, Get(document, "#p2", "color"));

        ((HtmlInputElement)Find(document, "#a")).Checked = true;
        Assert.Equal(Green, Get(document, "#p1", "color"));
        Assert.Equal(Green, Get(document, "#p2", "color"));
        Assert.Equal(fullCount, document.GetStyleEngine().FullInvalidationCount);
        AssertSameAsNewStyles(document);
    }

    [Theory]
    [InlineData("<div><button id=n>x</button></div>")]
    [InlineData("<input id=n required>")]
    public void FormControl_InsertedAndRemoved_KeepsTheStylesOfTheUnrelatedElements(string markup)
    {
        var document = Parse("<style>form:invalid { color: green } button:default { width: 50px }</style>" + FormMarkup);
        var before = ComputeAll(document);
        var fullCount = document.GetStyleEngine().FullInvalidationCount;
        var container = document.CreateElement("div");
        container.InnerHtml = markup;
        var node = container.FirstChild!;

        // (out of a form)
        document.Body!.AppendChild(node);
        Assert.Empty(Restyled(document, before));
        node.ParentNode!.RemoveChild(node);
        Assert.Empty(Restyled(document, before));

        // (its form and its default button change)
        Find(document, "#f").InsertBefore(node, Find(document, "#s"));
        Assert.Equal(markup.Contains("required", StringComparison.Ordinal), Get(document, "#f", "color") == Green);
        Assert.Equal(markup.Contains("required", StringComparison.Ordinal), Get(document, "#b", "width") == "50px");
        Assert.Equal(fullCount, document.GetStyleEngine().FullInvalidationCount);
        AssertSameAsNewStyles(document);
    }

    [Fact]
    public void FormControl_ChangedOnceItsAncestorIsRemoved()
    {
        var document = Parse("<style>form:invalid { color: green } input:indeterminate { color: green }</style><form id=f><div id=d><p id=p><input id=a required></p></div></form><input id=r type=radio name=g><p id=q><input id=s type=radio name=g checked></p>");
        _ = ComputeAll(document);
        Assert.Equal(Green, Get(document, "#f", "color"));
        Assert.NotEqual(Green, Get(document, "#r", "color"));

        // The removed subtrees do not contain the controls anymore when the styles are updated
        var (div, radio) = (Find(document, "#d"), Find(document, "#s"));
        Find(document, "#a").Remove();
        div.Remove();
        Find(document, "#q").Remove();
        radio.SetAttribute("type", "text");
        Assert.NotEqual(Green, Get(document, "#f", "color"));
        Assert.Equal(Green, Get(document, "#r", "color"));
        AssertSameAsNewStyles(document);
    }

    [Fact]
    public void SiblingRemoval_KeepsTheStylesOfTheAnimatedElements()
    {
        var document = Parse("<style>@keyframes k { to { opacity: 0 } } p { animation: k 10s }</style><p id=a></p><p id=b></p><p id=c></p>");
        var before = ComputeAll(document);
        Find(document, "#a").Remove();
        Assert.Empty(Restyled(document, before));
    }

    [Fact]
    public void SiblingRemoval_TreeCountingFunctionInAKeyframe()
    {
        var document = Parse("<p id=a></p><p id=b></p><p id=c></p>");
        _ = Find(document, "#c").Animate([Width(), Width()], 1000);
        _ = ComputeAll(document);
        Assert.Equal("30px", Get(document, "#c", "width"));
        Find(document, "#a").Remove();
        Assert.Equal("20px", Get(document, "#c", "width"));

        static Meziantou.Framework.WebPlatform.Animations.Keyframe Width() => new() { Properties = { ["width"] = "calc(sibling-index() * 10px)" } };
    }

    private Document ParseWithShadowTree(string style, string shadowTree)
    {
        var document = Parse("<style>" + style + "</style><section id=o><div id=host class=h><b id=l class=l><i id=li></i></b><u id=l2></u></div></section><div id=out class=x><i id=in></i></div>");
        Find(document, "#host").AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open }).InnerHtml = shadowTree;
        return document;
    }

    [Fact]
    public void SiblingInsertion_TreeCountingFunctionInAKeyframeOfAPseudoElement()
    {
        var document = Parse("<style>@keyframes k { from, to { opacity: calc(sibling-index() / 10) } } #t::after { content: 'x'; animation: k 1s paused }</style><div><p id=t></p></div>");
        var target = Find(document, "#t");
        Assert.Equal("0.1", GetOpacity());
        target.ParentNode!.InsertBefore(document.CreateElement("p"), target);
        Assert.Equal("0.2", GetOpacity());

        string GetOpacity() => document.DefaultView!.GetComputedStyle(target, "::after").GetPropertyValue("opacity");
    }

    [Fact]
    public void ShadowTree_ClassChange_KeepsTheOtherStyles()
    {
        var document = ParseWithShadowTree(".on { color: green }", "<style>.s { color: red }</style><p id=s class=s><slot></slot></p>");
        var engine = document.GetStyleEngine();
        var styles = GetStyles();
        var fullCount = engine.FullInvalidationCount;
        Find(document, "#out").ClassName = "on";
        Assert.Equal(["out", "in"], GetChanges());
        Assert.Equal(fullCount, engine.FullInvalidationCount);

        // (the elements of the shadow tree and the slotted elements inherit from the host)
        Find(document, "#host").ClassName = "on";
        Assert.Equal(["host", "s", "l", "li", "l2"], GetChanges().Where(static id => id.Length > 0));
        Assert.Equal(Green, Get(document, "#host", "color"));
        Assert.Equal(fullCount, engine.FullInvalidationCount);
        AssertSameAsNewStyles(document);

        Dictionary<Element, ComputedStyle> GetStyles()
        {
            var result = new Dictionary<Element, ComputedStyle>(ReferenceEqualityComparer.Instance);
            foreach (var element in document.ShadowIncludingInclusiveDescendants().OfType<Element>())
            {
                result.Add(element, engine.GetStyle(element));
            }

            return result;
        }

        List<string> GetChanges()
        {
            var previous = styles;
            styles = GetStyles();
            return [.. styles.Where(entry => !ReferenceEquals(previous[entry.Key], entry.Value)).Select(static entry => entry.Key.Id)];
        }
    }

    [Theory]
    [InlineData("", ":host(.on) .s { color: green }", "#host", "s")]
    [InlineData("", ":host-context(.on) .s { color: green }", "#o", "s")]
    [InlineData("", "::slotted(.on) { color: green }", "#l", "l")]
    [InlineData("", ":host(.on) ::slotted(b) { color: green }", "#host", "l")]
    [InlineData("", ".on ::slotted(b) { color: green }", "s", "l")]
    [InlineData("", "slot.on::slotted(b) { color: green }", "slot", "l")]
    [InlineData("", ":host:has(.on) { color: green }", "s", "host")]
    [InlineData("", ":host(:has(.on)) .s { color: green }", "#li", "s", true)]
    [InlineData("", "slot.on { color: green }", "slot", "li")]
    [InlineData(".on::part(p) { color: green }", "", "#host", "s")]
    [InlineData(".on > div::part(p) { color: green }", "", "#o", "s")]
    [InlineData("section:has(.on) > div::part(p) { color: green }", "", "#li", "s", true)]
    public void ShadowTree_ClassChange_ReachesTheElementsOfTheOtherTrees(string style, string shadowStyle, string changed, string target, bool isFull = false)
    {
        var document = ParseWithShadowTree(style, "<style>" + shadowStyle + "</style><p id=s part=p class=s><slot id=slot></slot></p>");
        var root = Find(document, "#host").ShadowRoot!;
        AssertSameAsNewStyles(document);
        var fullCount = document.GetStyleEngine().FullInvalidationCount;
        var element = changed[0] == '#' ? Find(document, changed) : root.GetElementById(changed)!;
        element.ClassName += " on";
        Assert.Equal(Green, document.GetStyleEngine().GetStyle(root.GetElementById(target) ?? Find(document, "#" + target)).GetComputedValue("color"));
        Assert.Equal(isFull ? fullCount + 1 : fullCount, document.GetStyleEngine().FullInvalidationCount);
        AssertSameAsNewStyles(document);
    }

    [Fact]
    public void ShadowTree_ChildrenAndTextChanges()
    {
        var document = ParseWithShadowTree("", "<style>::slotted(:first-child) { color: green } p:last-child { width: 50px } :has-slotted { width: 60px }</style><p id=s><slot dir=auto></slot></p>");
        var root = Find(document, "#host").ShadowRoot!;
        AssertSameAsNewStyles(document);
        Find(document, "#l").Remove();
        Assert.Equal(Green, Get(document, "#l2", "color"));
        AssertSameAsNewStyles(document);
        root.AppendChild(document.CreateElement("p"));
        Assert.NotEqual("50px", document.GetStyleEngine().GetStyle(root.GetElementById("s")!).GetComputedValue("width"));
        AssertSameAsNewStyles(document);
        Find(document, "#l2").TextContent = "\u05D0";
        Assert.Equal("rtl", document.GetStyleEngine().GetStyle(root.QuerySelector("slot")!).GetComputedValue("direction"));
        AssertSameAsNewStyles(document);
    }

    [Fact]
    public void ShadowTree_AttrFunctionOfAPart_ReadsTheAttributesOfTheHost()
    {
        var document = ParseWithShadowTree("#host::part(p) { width: attr(data-width type(<length>)) }", "<p id=s part=p></p>");
        AssertSameAsNewStyles(document);
        Find(document, "#host").SetAttribute("data-width", "20px");
        Assert.Equal("20px", document.GetStyleEngine().GetStyle(Find(document, "#host").ShadowRoot!.GetElementById("s")!).GetComputedValue("width"));
        AssertSameAsNewStyles(document);
    }

    [Fact]
    public void ShadowTree_HasSlotted_FallbackContentOfANestedSlot()
    {
        var document = ParseWithShadowTree("", "<div id=nested><slot id=outer name=none></slot></div>");
        var root = Find(document, "#host").ShadowRoot!;
        var nested = root.GetElementById("nested")!.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        nested.InnerHtml = "<style>slot:has-slotted { width: 60px }</style><slot></slot>";
        AssertSameAsNewStyles(document);
        root.GetElementById("outer")!.AppendChild(document.CreateElement("span"));
        Assert.Equal("60px", document.GetStyleEngine().GetStyle(nested.QuerySelector("slot")!).GetComputedValue("width"));
        AssertSameAsNewStyles(document);
    }

    [Fact]
    public void AttachShadow_ToAStyledElement_UpdatesTheStyles()
    {
        var document = Parse("<div id=a><p id=p></p></div>");
        _ = ComputeAll(document);
        Find(document, "#a").AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open }).InnerHtml = "<style>:host { color: green }</style>";
        Assert.Equal(Green, Get(document, "#a", "color"));
        AssertSameAsNewStyles(document);
    }

    [Theory]
    [InlineData("<link id=a rel=stylesheet href='data:text/css,'>")]
    [InlineData("<style id=a></style>")]
    [InlineData("<meta id=a>")]
    [InlineData("<base id=a>")]
    public void TitleChange_OfAnElementOfTheHead_InvalidatesAllTheStyles(string element)
    {
        // The title of a link or style element is the name of the style sheet set of its style sheet
        var document = Parse("<head>" + element + "</head><body><div id=b></div></body>");
        var engine = document.GetStyleEngine();
        _ = ComputeAll(document);
        var fullCount = engine.FullInvalidationCount;

        Find(document, "#a").SetAttribute("title", "x");
        _ = ComputeAll(document);
        Assert.Equal(fullCount + 1, engine.FullInvalidationCount);
    }

    [Fact]
    public void TitleAndRoleChange_AttributeSelectors()
    {
        var document = Parse("<style>[title] { color: green } [role=button] > i { color: green }</style><div id=a><i id=b></i></div><div id=c><i id=d></i></div>");
        var engine = document.GetStyleEngine();
        var before = ComputeAll(document);
        var fullCount = engine.FullInvalidationCount;

        Find(document, "#a").SetAttribute("title", "x");
        Find(document, "#a").SetAttribute("role", "button");
        Assert.Equal(Green, Get(document, "#a", "color"));
        Assert.Equal(Green, Get(document, "#b", "color"));
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#d", "color"));
        Assert.Equal(["a", "b"], Restyled(document, before));

        Find(document, "#a").RemoveAttribute("title");
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#a", "color"));
        Assert.Equal(Green, Get(document, "#b", "color"));
        Find(document, "#a").SetAttribute("role", "group");
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#b", "color"));
        Assert.Equal(fullCount, engine.FullInvalidationCount);
    }

    [Fact]
    public void RoleChange_Has()
    {
        var document = Parse("<style>.list:has([role=option]) { color: green } .list:has(> [role=option] + [role]) { background-color: green }</style><ul class=list id=list><li id=a></li><li id=b></li></ul><ul class=list id=other><li></li></ul>");
        var engine = document.GetStyleEngine();
        var before = ComputeAll(document);
        var fullCount = engine.FullInvalidationCount;

        Find(document, "#a").SetAttribute("role", "option");
        Assert.Equal(Green, Get(document, "#list", "color"));
        Assert.Equal("rgba(0, 0, 0, 0)", Get(document, "#list", "background-color"));
        Find(document, "#b").SetAttribute("role", "option");
        Assert.Equal(Green, Get(document, "#list", "background-color"));
        Assert.DoesNotContain("other", Restyled(document, before));

        Find(document, "#a").RemoveAttribute("role");
        Assert.Equal(Green, Get(document, "#list", "color"));
        Assert.Equal("rgba(0, 0, 0, 0)", Get(document, "#list", "background-color"));
        Find(document, "#b").RemoveAttribute("role");
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#list", "color"));
        Assert.Equal(fullCount, engine.FullInvalidationCount);
    }

    [Fact]
    public void TitleChange_AttrFunction()
    {
        var document = Parse("<style>#a::before { content: attr(title) } #a { --label: attr(title) }</style><div id=a title=x></div>");
        var engine = document.GetStyleEngine();
        Assert.Equal("\"x\"", document.DefaultView!.GetComputedStyle(Find(document, "#a"), "::before").GetPropertyValue("content"));
        var fullCount = engine.FullInvalidationCount;

        Find(document, "#a").SetAttribute("title", "y");
        Assert.Equal("\"y\"", document.DefaultView!.GetComputedStyle(Find(document, "#a"), "::before").GetPropertyValue("content"));
        Assert.Equal("\"y\"", Get(document, "#a", "--label"));
        Find(document, "#a").RemoveAttribute("title");
        Assert.Equal("\"\"", document.DefaultView!.GetComputedStyle(Find(document, "#a"), "::before").GetPropertyValue("content"));
        Assert.Equal(fullCount, engine.FullInvalidationCount);
    }

    [Theory]
    [InlineData("title")]
    [InlineData("data-size")]
    public void AttributeChange_EscapedAttrFunction(string name)
    {
        // The name of the function is escaped (a\74tr is attr): the declared value keeps its spelling
        var document = Parse("<style>#a { width: a\\74tr(" + name + " type(<length>), 10px) }</style><div id=a " + name + "=20px></div>");
        Assert.Equal("20px", Get(document, "#a", "width"));
        Find(document, "#a").SetAttribute(name, "40px");
        Assert.Equal("40px", Get(document, "#a", "width"));
        Find(document, "#a").RemoveAttribute(name);
        Assert.Equal("10px", Get(document, "#a", "width"));
    }

    [Fact]
    public void StyleAttributeChange_RestylesTheSubtree()
    {
        var document = Parse("<div id=a><span id=b></span></div><div id=c></div>");
        var before = ComputeAll(document);
        ((HtmlElement)Find(document, "#a")).Style.SetProperty("color", "green");
        Assert.Equal(Green, Get(document, "#b", "color"));
        Assert.Equal(["a", "b"], Restyled(document, before));
    }

    [Theory]
    [InlineData("left: 1px", "left: 2px")]
    [InlineData("position: relative; z-index: 1", "z-index: 2; position: relative")]
    [InlineData("transform: rotate(1deg)", "")]
    [InlineData("", "opacity: 0.5; width: 10px; margin: 1px; padding: 2px; background-color: red")]
    [InlineData("margin-inline-start: 1px", "margin-inline-start: var(--x)")]
    public void StyleAttributeChange_OfPropertiesThatAreNotInherited_KeepsTheStylesOfTheDescendants(string before, string after)
    {
        var document = Parse("<style>.x { display: inherit } #d { width: inherit }</style><div id=a style='" + before + "'><p id=b class=x><i id=c></i></p></div>");
        var element = Find(document, "#a");
        element.SetAttribute("style", before);
        var styles = ComputeAll(document);
        element.SetAttribute("style", after);
        Assert.Equal(before.Contains("position", StringComparison.Ordinal) || !before.Contains("z-index", StringComparison.Ordinal) ? ["a"] : ["a", "b", "c"], Restyled(document, styles));
        Assert.Same(Style(document, "#a"), Style(document, "#b").Parent);

        // The descendants still follow the changes of the inherited properties
        element.SetAttribute("style", after + "; color: green");
        Assert.Equal(Green, Get(document, "#c", "color"));
    }

    [Theory]
    [InlineData("#b { width: inherit }", "width: 1px", "width: 2px", "width", "2px")]
    [InlineData("#b { all: inherit }", "opacity: 0.5", "opacity: 0.25", "opacity", "0.25")]
    [InlineData("#b { margin: var(--m); --m: inherit } #a { --m: inherit } body { margin: 7px; --m: 7px }", "margin: 1px", "margin: 2px", "margin-left", "7px")]
    [InlineData("#b { margin: var(--none, inherit) }", "margin: 1px", "margin: 2px", "margin-left", "2px")]
    [InlineData("#b { margin-left: inherit }", "margin-inline-start: 1px", "margin-inline-start: 2px", "margin-left", "2px")]
    [InlineData("#b { margin-inline-start: inherit }", "margin-left: 1px", "margin-left: 2px", "margin-left", "2px")]
    [InlineData("@layer base { #b { opacity: inherit } } @layer top { #b { opacity: env(none, revert-layer) } }", "opacity: 0.5", "opacity: 0.75", "opacity", "0.75")]
    [InlineData("@layer base { #b { opacity: inherit } } @layer top { #b { opacity: if(else: revert-layer) } }", "opacity: 0.5", "opacity: 0.75", "opacity", "0.75")]
    [InlineData("#b { opacity: inherit } #b { opacity: env(none, revert-rule) }", "opacity: 0.5", "opacity: 0.75", "opacity", "0.75")]
    [InlineData("#a { container-type: inline-size } #b { width: 50cqw }", "width: 10px", "width: 20px", "width", "10px")]
    [InlineData("@container style(opacity: 0.25) { #b { width: 3px } }", "opacity: 0.5", "opacity: 0.25", "width", "3px")]
    public void StyleAttributeChange_OfPropertiesThatAreNotInherited_ReachesTheDescendantsThatDependOnThem(string css, string before, string after, string property, string expected)
    {
        var document = Parse($"<style>{css}</style><div id=a style='{before}'><p id=b></p></div>");
        Assert.NotEqual("", Get(document, "#b", property));
        Find(document, "#a").SetAttribute("style", after);
        Assert.Equal(expected, Get(document, "#b", property));
    }

    [Fact]
    public void InheritKeyframe_FollowsTheChangesOfTheParent()
    {
        var document = Parse("<div id=a style='opacity: 1'><p id=b></p></div>");
        var animation = Find(document, "#b").Animate([new Keyframe { Properties = { ["opacity"] = "inherit" } }, new Keyframe { Properties = { ["opacity"] = "0.5" } }], 10);
        animation.Pause();
        animation.CurrentTime = 5;
        Assert.Equal("0.75", Get(document, "#b", "opacity"));
        Find(document, "#a").SetAttribute("style", "opacity: 0.25");
        Assert.Equal("0.375", Get(document, "#b", "opacity"));
    }

    [Fact]
    public void TransitionOfAPropertyThatIsNotInherited_KeepsTheStylesOfTheDescendants()
    {
        var document = Parse("<style>#a { transition: opacity 1s linear } .on { opacity: 0 }</style><div id=a><p id=b><i id=c></i></p></div>");
        var styles = ComputeAll(document);
        Find(document, "#a").ClassList.Add("on");
        Assert.Equal("1", Get(document, "#a", "opacity"));
        Advance(500);
        Assert.InRange(double.Parse(Get(document, "#a", "opacity"), CultureInfo.InvariantCulture), 0.4, 0.6);
        Assert.Equal(["a"], Restyled(document, styles));
        Advance(1000);
        Assert.Equal("0", Get(document, "#a", "opacity"));
        Assert.Equal(["a"], Restyled(document, styles));
        Assert.Same(Style(document, "#a"), Style(document, "#b").Parent);
    }

    [Fact]
    public void SeveralChanges_BeforeTheStylesAreRead()
    {
        // The styles of the descendants inherit from the previous style until the new one is computed
        var document = Parse("<style>#a { transition: opacity 1s } .on { opacity: 0 } .green { color: green }</style><div id=a><p id=b><i id=c></i></p></div>");
        _ = ComputeAll(document);
        var engine = document.GetStyleEngine();
        Find(document, "#a").ClassList.Add("on");
        _ = engine.Environment;
        Find(document, "#b").ClassList.Add("green");
        _ = engine.Environment;
        Find(document, "#a").SetAttribute("style", "width: 10px");
        Assert.Equal(Green, Get(document, "#c", "color"));
        Assert.Equal("10px", Get(document, "#a", "width"));
        Assert.Same(Style(document, "#a"), Style(document, "#b").Parent);
        Assert.Same(Style(document, "#b"), Style(document, "#c").Parent);
    }

    [Theory]
    [InlineData("left")]
    [InlineData("top")]
    [InlineData("z-index")]
    [InlineData("transform")]
    [InlineData("opacity")]
    public void StyleChange_OfPropertiesThatAreNotInherited_DoesNotLayOutTheDescendantsAgain(string property)
    {
        // (the elements are in one child)
        var small = Measure(10);
        var large = Measure(400);
        Assert.InRange(large, 1, small * 1.5);

        long Measure(int count)
        {
            var document = Parse("<div id=a style='position: relative'><div>" + string.Concat(Enumerable.Repeat("<p>Some <b>bold</b> text</p><ul><li>item</ul>", count)) + "</div></div>");
            var element = Find(document, "#a");
            for (var i = 0; ; i++)
            {
                element.SetAttribute("style", $"position: relative; {property}: {(property, i % 2) switch
                {
                    ("transform", 0) => "translateX(1px)",
                    ("transform", _) => "translateX(2px)",
                    ("opacity", 0) => "0.5",
                    ("opacity", _) => "0.6",
                    ("z-index", 0) => "1",
                    ("z-index", _) => "2",
                    (_, 0) => "1px",
                    _ => "2px",
                }}");
                var before = GC.GetAllocatedBytesForCurrentThread();
                _ = element.GetBoundingClientRect();
                if (i == 4)
                    return GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }
    }

    [Theory]
    [InlineData("position: relative", "<div>a</div>")]
    [InlineData("position: relative", "<span>a </span>")]
    [InlineData("position: relative", "<p>a</p>text")]
    [InlineData("position: relative", "<div style='float: left'>a</div>")]
    [InlineData("position: relative; display: flex", "<div>a</div>")]
    [InlineData("position: relative; display: grid", "<div>a</div>")]
    [InlineData("position: absolute", "<div>a</div>")]
    [InlineData("position: absolute", "<div style='position: absolute'>a</div>")]
    [InlineData("position: absolute; width: 200px", "<span>a </span>")]
    [InlineData("position: fixed; transform: scale(1)", "<div>a</div>")]
    [InlineData("position: relative; display: list-item", "<div>a</div>")]
    [InlineData("position: relative; display: table", "<div style='display: table-row'>a</div>")]
    [InlineData("position: relative", "<div>a</div>", "#a::before, #a::after { content: 'x' }")]
    public void StyleChange_OfThePlacementOfABox_DoesNotDependOnTheNumberOfItsChildren(string style, string child, string rules = "")
    {
        foreach (var (property, value1, value2) in new[] { ("left", "1px", "2px"), ("top", "1px", "2px"), ("z-index", "1", "2"), ("transform", "translateX(1px)", "translateX(2px)"), ("opacity", "0.5", "0.6") })
        {
            var small = Measure(20);
            var large = Measure(1000);
            Assert.True(large < small + 8000, $"{property}: {small} bytes with 20 children, {large} bytes with 1000 children");

            long Measure(int count)
            {
                var document = Parse($"<style>{rules}</style><div id=a style='{style}'>" + string.Concat(Enumerable.Repeat(child, count)) + "</div>");
                var element = (HtmlElement)Find(document, "#a");
                var minimum = long.MaxValue;
                for (var i = 0; i < 8; i++)
                {
                    element.Style.SetProperty(property, i % 2 == 0 ? value1 : value2);
                    var before = GC.GetAllocatedBytesForCurrentThread();
                    _ = element.GetBoundingClientRect();
                    minimum = Math.Min(minimum, GC.GetAllocatedBytesForCurrentThread() - before);
                }

                return minimum;
            }
        }
    }

    [Fact]
    public void StyleChange_OfPropertiesThatAreNotInherited_KeepsTheStylesOfThePseudoElements()
    {
        var document = Parse("<style>#a::before { content: 'x'; opacity: inherit; color: inherit } #b::before { content: attr(style) } #c.on::before { content: 'on' } #c::before { content: 'off' }</style><div id=a></div><div id=b style='top: 0'></div><div id=c></div>");
        var engine = document.GetStyleEngine();
        foreach (var id in new[] { "#a", "#b", "#c" })
        {
            var element = Find(document, id);
            var style = engine.GetStyle(element, "before");
            _ = style.GetComputedValue("opacity");
            element.SetAttribute("style", "left: 1px");
            Assert.Equal(id != "#b", ReferenceEquals(style, engine.GetStyle(element, "before")));
            Assert.Same(engine.GetStyle(element), engine.GetStyle(element, "before").Parent);
        }

        Assert.Equal("\"left: 1px\"", engine.GetStyle(Find(document, "#b"), "before").GetComputedValue("content"));

        // The pseudo-element explicitly inherits the property, or another rule matches it
        Find(document, "#a").SetAttribute("style", "opacity: 0.5");
        _ = engine.GetStyle(Find(document, "#a"));
        Assert.Equal("0.5", engine.GetStyle(Find(document, "#a"), "before").GetComputedValue("opacity"));
        Find(document, "#c").ClassList.Add("on");
        Assert.Equal("\"on\"", engine.GetStyle(Find(document, "#c"), "before").GetComputedValue("content"));
    }

    [Fact]
    public void InheritedValue_ReachesTheDescendants()
    {
        var document = Parse("<style>.big { font-size: 20px } .big span { width: 2em }</style><div id=a><p id=b><span id=c></span></p></div>");
        _ = ComputeAll(document);
        Find(document, "#a").ClassList.Add("big");
        Assert.Equal("20px", Get(document, "#c", "font-size"));
        Assert.Equal("40px", Get(document, "#c", "width"));
    }

    [Fact]
    public void SiblingCombinators()
    {
        var document = Parse("<style>.x + span { color: green } .x ~ b { color: green }</style><div><i id=a></i><span id=b></span><span id=c></span><b id=d></b></div>");
        var before = ComputeAll(document);
        Find(document, "#a").ClassList.Add("x");
        Assert.Equal(Green, Get(document, "#b", "color"));
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#c", "color"));
        Assert.Equal(Green, Get(document, "#d", "color"));
        Assert.Equal(["b", "d"], Restyled(document, before));

        // The insertion of an element changes the next sibling of #a
        Find(document, "#a").After(document.CreateElement("u"));
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#b", "color"));
        Assert.Equal(Green, Get(document, "#d", "color"));
    }

    [Fact]
    public void StructuralPseudoClasses_InsertionAndRemoval()
    {
        var document = Parse("<style>li:first-child { color: green } li:nth-child(even) { color: red } ul:empty { color: green }</style><ul id=list><li id=a></li><li id=b></li></ul><ul id=empty></ul>");
        Assert.Equal(Green, Get(document, "#a", "color"));
        Assert.Equal(Red, Get(document, "#b", "color"));
        Assert.Equal(Green, Get(document, "#empty", "color"));

        Find(document, "#list").Prepend(document.CreateElement("li"));
        Assert.Equal(Red, Get(document, "#a", "color"));
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#b", "color"));

        Find(document, "#list").FirstElementChild!.Remove();
        Assert.Equal(Green, Get(document, "#a", "color"));
        Assert.Equal(Red, Get(document, "#b", "color"));

        Find(document, "#empty").TextContent = "text";
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#empty", "color"));
    }

    [Fact]
    public void TreeCountingFunctions()
    {
        var document = Parse("<style>li { width: calc(sibling-index() * 10px) }</style><ul id=list><li id=a></li><li id=b></li></ul>");
        Assert.Equal("20px", Get(document, "#b", "width"));
        Find(document, "#list").Prepend(document.CreateElement("li"));
        Assert.Equal("30px", Get(document, "#b", "width"));
    }

    [Theory]
    [InlineData("svg", "rect", "width", "calc(sibling-index() * 10px)", "width", "20px", "30px")]
    [InlineData("svg", "rect", "opacity", "calc(sibling-index() / 10)", "opacity", "0.2", "0.3")]
    [InlineData("math", "mi", "mathsize", "calc(sibling-count() * 10px)", "font-size", "20px", "30px")]
    public void TreeCountingFunctions_PresentationAttributes(string root, string element, string attribute, string value, string property, string before, string after)
    {
        var item = $"<{element} {attribute}='{value}'></{element}>";
        var document = Parse($"<{root} id=root>{item}<{element} id=b {attribute}='{value}'></{element}></{root}>");
        Assert.Equal(before, Get(document, "#b", property));
        var parent = Find(document, "#root");
        parent.Prepend(parent.FirstElementChild!.CloneNode());
        Assert.Equal(after, Get(document, "#b", property));
        AssertSameAsNewStyles(document);
    }

    [Fact]
    public void Has_ChangeOfADescendant()
    {
        var document = Parse("<style>.card:has(.selected) { color: green } .list:has(> li + .selected) { color: green }</style><div class=card id=card><p><span id=s></span></p></div><ul class=list id=list><li></li><li id=item></li></ul><div id=other></div>");
        var before = ComputeAll(document);
        Find(document, "#s").ClassList.Add("selected");
        Find(document, "#item").ClassList.Add("selected");
        Assert.Equal(Green, Get(document, "#card", "color"));
        Assert.Equal(Green, Get(document, "#list", "color"));
        Assert.DoesNotContain("other", Restyled(document, before));

        Find(document, "#item").Remove();
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#list", "color"));
    }

    [Fact]
    public void ElementsWrappedInANewElement_InheritFromIt()
    {
        var document = Parse("<div id=a><section id=b><span id=c></span></section></div>");
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#c", "color"));

        // The span element, whose styles were computed, is moved into elements that have no style yet
        var wrapper = document.CreateElement("div");
        wrapper.SetAttribute("style", "color: green");
        var section = Find(document, "#b");
        var span = Find(document, "#c");
        wrapper.Append(section);
        var inner = document.CreateElement("p");
        wrapper.Append(inner);
        inner.Append(span);
        Find(document, "#a").Append(wrapper);
        Assert.Equal(Green, Get(document, "#c", "color"));
    }

    [Theory]
    [InlineData("#a:target { color: green }", "#a")]
    [InlineData("p:target .b { color: green }", "#b")]
    [InlineData("div:has(:target) > .c { color: green }", "#c")]
    [InlineData("div:target-within { color: green }", "#container")]
    public void Target_ChangeOfTheTree(string rule, string selector)
    {
        var context = _contexts.Create(new BrowsingContextOptions { TimeProvider = _clock });
        var document = context.Navigate("https://example.com/#a", _ => $"<!DOCTYPE html><style>{rule}</style><div id=container><p id=a><span id=b class=b></span></p><i id=c class=c></i></div><section id=other><u></u></section>");
        _contexts.EventLoop.RunUntilIdle();
        var element = Find(document, selector);
        string GetColor() => document.DefaultView!.GetComputedStyle(element).GetPropertyValue("color");
        Assert.Equal(Green, GetColor());

        // The insertion and the removal of the other elements do not change the target element
        var engine = document.GetStyleEngine();
        var fullInvalidations = engine.FullInvalidationCount;
        Find(document, "#other").InnerHtml = "<b id=z></b>";
        Assert.Equal(Green, GetColor());
        if (!rule.Contains("target-within", StringComparison.Ordinal) && !rule.Contains(":has", StringComparison.Ordinal))
        {
            Assert.Equal(fullInvalidations, engine.FullInvalidationCount);
        }

        // It changes with the ids of the elements, their insertion and their removal
        var target = Find(document, "#a");
        target.Id = "x";
        Assert.Equal("rgb(0, 0, 0)", GetColor());
        target.Id = "a";
        Assert.Equal(Green, GetColor());
        var clone = document.CreateElement("p");
        clone.Id = "a";
        Find(document, "#container").Before(clone);
        Assert.Equal("rgb(0, 0, 0)", GetColor());
        clone.Remove();
        Assert.Equal(Green, GetColor());

        // It is moved with its descendants, in one update
        Find(document, "#other").Append(target);
        Assert.Equal(selector is "#a" or "#b" ? Green : "rgb(0, 0, 0)", GetColor());
        Find(document, "#container").Prepend(target);
        Assert.Equal(Green, GetColor());
        target.Remove();
        if (element.IsConnected)
        {
            Assert.Equal("rgb(0, 0, 0)", GetColor());
        }
    }

    [Theory]
    [InlineData(".x:first-child .label { color: green }", true)]
    [InlineData(".x:not(:nth-child(2)) .label { color: green }", true)]
    [InlineData("i + .x .label { color: green }", false)]
    [InlineData(".x:not(b + .x) .label { color: green }", true)]
    [InlineData(".card:has(> i + .x) .label { color: green }", false)]
    [InlineData(".card:has(> .x:first-child) .label { color: green }", true)]
    [InlineData("i:has(+ .x) ~ .x .label { color: green }", false)]
    [InlineData("i:has(+ .x .label) ~ .x .label { color: green }", false)]
    public void Siblings_InsertionOrRemovalOfElements(string rule, bool isFirst)
    {
        var document = Parse($"<style>{rule} .none:has(+ .z) .label, .z:last-child .label {{ width: 1px }}</style><div class=card><p class=x id=x><span class=label id=label></span></p></div><div id=other><u id=u></u></div>");
        var engine = document.GetStyleEngine();
        var before = ComputeAll(document);
        var fullInvalidations = engine.FullInvalidationCount;
        var (match, other) = isFirst ? (Green, "rgb(0, 0, 0)") : ("rgb(0, 0, 0)", Green);
        Assert.Equal(match, Get(document, "#label", "color"));

        // The siblings that the compound selectors cannot match
        Find(document, "#u").Before(document.CreateElement("i"));
        Find(document, "#u").Remove();
        Assert.DoesNotContain("label", Restyled(document, before));
        Assert.Equal(fullInvalidations, engine.FullInvalidationCount);

        // An element is inserted before the one that the selectors match, then removed
        var element = document.CreateElement(rule.Contains("b +", StringComparison.Ordinal) ? "b" : "i");
        Find(document, "#x").Before(element);
        Assert.Equal(other, Get(document, "#label", "color"));
        element.Remove();
        Assert.Equal(match, Get(document, "#label", "color"));
    }

    [Theory]
    [InlineData(".card > :first-child { color: green }")]
    [InlineData(".card > :not(:nth-child(2)) { color: green }")]
    [InlineData(".card > :is(:first-child, b + *) { color: green }")]
    [InlineData(".card > :not(i + *) { color: green }")]
    [InlineData(".card > :not(i ~ *) { color: green }")]
    [InlineData("div:has(> :first-child.x) > .x { color: green }", true)]
    public void Siblings_SelectorsWithAFeatureOfTheParentOnly(string rule, bool isFull = false)
    {
        var document = Parse($"<style>{rule}</style><div class=card><p class=x id=x></p></div><div id=other><u id=u></u></div>");
        var engine = document.GetStyleEngine();
        var before = ComputeAll(document);
        var fullInvalidations = engine.FullInvalidationCount;
        Assert.Equal(Green, Get(document, "#x", "color"));

        // The children of another element
        var element = document.CreateElement("i");
        Find(document, "#u").Before(element);
        Assert.Empty(Restyled(document, before));
        element.Remove();

        Find(document, "#x").Before(element);
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#x", "color"));
        element.Remove();
        Assert.Equal(Green, Get(document, "#x", "color"));

        // The class of the parent
        Find(document, "#x").Before(element);
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#x", "color"));
        Assert.Equal(isFull, engine.FullInvalidationCount != fullInvalidations);
        AssertSameAsNewStyles(document);
    }

    [Fact]
    public void SvgContent_IsInvalidatedElementByElement()
    {
        var document = Parse("""
            <style>.on rect { fill: green } text:first-of-type { fill: green } rect + circle { fill: green }</style>
            <svg id=svg viewBox="0 0 10 10"><defs id=defs><g id=content><rect id=r width=5 height=5 /></g></defs><use id=use href="#content"/><text id=t>a</text><circle id=c r=2 /><g id=g><path id=p d="M0 0h5"/></g></svg>
            """);
        var engine = document.GetStyleEngine();
        var before = ComputeAll(document);
        var fullInvalidations = engine.FullInvalidationCount;

        // The geometry attributes, and the changes of the children that no selector reads
        Find(document, "#svg").SetAttribute("viewBox", "0 0 20 20");
        Find(document, "#r").SetAttribute("width", "6");
        Find(document, "#g").AppendChild(document.CreateElementNS("http://www.w3.org/2000/svg", "path"));
        Find(document, "#t").TextContent = "b";
        Assert.DoesNotContain("p", Restyled(document, before));
        Assert.DoesNotContain("c", Restyled(document, before));

        // The insertions that the selectors read
        Find(document, "#t").Before(document.CreateElementNS("http://www.w3.org/2000/svg", "text"));
        Assert.NotEqual("rgb(0, 128, 0)", Get(document, "#t", "fill"));
        Find(document, "#c").Before(document.CreateElementNS("http://www.w3.org/2000/svg", "rect"));
        Assert.Equal("rgb(0, 128, 0)", Get(document, "#c", "fill"));
        Find(document, "#content").SetAttribute("class", "on");
        Assert.Equal("rgb(0, 128, 0)", Get(document, "#r", "fill"));
        Assert.Equal(fullInvalidations, engine.FullInvalidationCount);
        AssertSameAsNewStyles(document);

        // The style elements
        var style = document.CreateElementNS("http://www.w3.org/2000/svg", "style");
        var group = document.CreateElementNS("http://www.w3.org/2000/svg", "g");
        style.TextContent = "path { fill: green }";
        group.AppendChild(style);
        Find(document, "#g").AppendChild(group);
        Assert.Equal("rgb(0, 128, 0)", Get(document, "#p", "fill"));
        style.TextContent = "path { fill: blue }";
        Assert.Equal("rgb(0, 0, 255)", Get(document, "#p", "fill"));
        group.Remove();
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#p", "fill"));
        AssertSameAsNewStyles(document);
    }

    [Theory]
    [InlineData(".x", "<p class=x></p>")]
    [InlineData(".x span", "<p class=x><span></span></p>")]
    [InlineData(":not(b)", "<p></p>")]
    [InlineData("p ~ .x", "<p></p><p class=x></p>")]
    public void Has_InsertionBetweenTheAnchorAndItsNextSibling(string argument, string markup)
    {
        // The rule does not apply to the anchor, which is checked as a sibling of the inserted element, but to its descendants
        var document = Parse($"<style>.anchor:has(+ {argument}) u {{ color: green }}</style><div><i class=anchor><u id=label></u></i>{markup}</div>");
        Assert.Equal(Green, Get(document, "#label", "color"));
        var element = document.CreateElement("b");
        Find(document, ".anchor").After(element);
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#label", "color"));
        element.Remove();
        Assert.Equal(Green, Get(document, "#label", "color"));
    }

    [Theory]
    [InlineData("i ~ p")]
    [InlineData("b.x ~ p")]
    [InlineData("p:nth-child(3n of .a)")]
    [InlineData("p:nth-last-child(even of :not(:hover))")]
    [InlineData("p:has(~ .x)")]
    [InlineData("p:has(~ b i)")]
    [InlineData("p:hover ~ p")]
    [InlineData("p:dir(rtl) ~ p")]
    public void SiblingSelectors_OfALargeParent_FollowTheChanges(string selector)
    {
        var document = Parse($"<style>{selector} {{ --m: 1 }}</style><div id=d>" + string.Concat(Enumerable.Repeat("<p class=a></p>", 60)) + "</div>");
        var parent = Find(document, "#d");
        Check();
        parent.InsertBefore(document.CreateElement("i"), parent.Children[20]);
        Check();
        parent.AppendChild(document.CreateElement("b")).AppendChild(document.CreateElement("i"));
        Check();
        ((Element)parent.LastChild!).ClassName = "x";
        Check();
        parent.InsertBefore(parent.LastChild!, parent.Children[40]);
        Check();
        ((Element)parent.Children[35]).ClassName = "x";
        Check();
        ((Element)parent.Children[5]).SetAttribute("dir", "auto");
        Check();
        parent.Children[5].TextContent = "\u05D0";
        Check();
        document.DesignatedElement = (Element)parent.Children[30];
        Check();
        document.DesignatedElement = (Element)parent.Children[50];
        Check();
        parent.Children[20].Remove();
        Check();
        Find(document, "style").TextContent = "p:first-child ~ :nth-child(2n of p) { --m: 1 }";
        selector = "p:first-child ~ :nth-child(2n of p)";
        Check();

        // (the elements are matched one by one: the results of their siblings are not shared)
        void Check()
        {
            var engine = document.GetStyleEngine();
            Assert.Equal([.. parent.Children.Cast<Element>().Select(element => element.Matches(selector))], parent.Children.Cast<Element>().Select(element => engine.GetStyle(element).GetCustomPropertyValue("--m") is not null).ToArray());
        }
    }

    [Theory(DisableParallelization = true)]
    [InlineData("i ~ p")]
    [InlineData("p:nth-child(2n of .a)")]
    [InlineData("p:has(~ i)")]
    [InlineData("p:not(i ~ p) + p")]
    [InlineData("p:dir(rtl)")]
    public void SiblingSelectors_OfALargeParent_StyledInLinearTime(string selector)
    {
        var document = Parse($"<style>{selector} {{ color: green }}</style><div dir=auto>" + string.Concat(Enumerable.Repeat("<p class=a></p>", 60_000)) + "</div>");
        Assert.Equal(60_005, CpuTimeBudget.Run("Computing the styles of many siblings", TimeSpan.FromSeconds(8), () => ComputeAll(document)).Count);
    }

    [Fact]
    public void Has_ChangeOfAText()
    {
        // The rule with :has() before a descendant combinator applies to all the elements when the children of an element change
        var document = Parse("<style>.card:has(.selected) .label { color: green }</style><div class=card id=card><p id=p>a</p><b class=label id=label></b></div><div id=other></div>");
        var engine = document.GetStyleEngine();
        var before = ComputeAll(document);
        var fullInvalidations = engine.FullInvalidationCount;
        Find(document, "#p").TextContent = "b";
        ((Text)Find(document, "#p").FirstChild!).Data = "c";
        Assert.Empty(Restyled(document, before));
        Assert.Equal(fullInvalidations, engine.FullInvalidationCount);

        Find(document, "#p").InnerHtml = "<i class=selected></i>";
        Assert.Equal(Green, Get(document, "#label", "color"));
        Find(document, "#p").TextContent = "b";
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#label", "color"));
    }

    [Theory]
    [InlineData(".x")]
    [InlineData("#x")]
    [InlineData("b.x")]
    [InlineData("i .x")]
    [InlineData("> p > i > .x")]
    [InlineData("[title]")]
    [InlineData("b")]
    [InlineData(".x, .y")]
    public void Has_InsertionOrRemovalOfElements(string argument)
    {
        const string Markup = "<i><b class=x id=x title=x></b></i>";
        var document = Parse($"<style>.card:has({argument}) .label {{ color: green }}</style><div class=card id=card><p id=p></p><span class=label id=label></span></div><div id=other><u></u></div>");
        var engine = document.GetStyleEngine();
        var before = ComputeAll(document);
        var fullInvalidations = engine.FullInvalidationCount;

        // The elements that the argument cannot match
        Find(document, "#p").InnerHtml = "<i class=z><u id=z></u></i>text";
        _ = ComputeAll(document);
        Find(document, "#p").InnerHtml = "<u></u>";
        Find(document, "#other").InnerHtml = "";
        Assert.DoesNotContain("label", Restyled(document, before));
        Assert.Equal(fullInvalidations, engine.FullInvalidationCount);

        // The matched element is inserted, then removed with its parent
        Find(document, "#p").InnerHtml = Markup;
        AssertMatches(true);
        Find(document, "#p").TextContent = "";
        AssertMatches(false);

        // It does not match anymore, or is removed from its parent, when the parent is removed
        Find(document, "#p").InnerHtml = Markup;
        AssertMatches(true);
        var parent = Find(document, "#p i");
        var element = Find(document, "#x");
        element.Remove();
        parent.Remove();
        AssertMatches(false);
        Find(document, "#p").InnerHtml = Markup;
        AssertMatches(true);
        element = Find(document, "#x");
        element.ClassName = "";
        element.RemoveAttribute("title");
        element.RemoveAttribute("id");
        Find(document, "#p i").Remove();
        AssertMatches(false);

        // It is moved, and changed once it is removed
        Find(document, "#p").InnerHtml = Markup;
        AssertMatches(true);
        parent = Find(document, "#p i");
        Find(document, "#other").Append(parent);
        AssertMatches(false);
        Find(document, "#p").Append(parent);
        AssertMatches(true);
        parent.Remove();
        parent.TextContent = "";
        AssertMatches(false);

        void AssertMatches(bool matches) => Assert.Equal(matches ? Green : "rgb(0, 0, 0)", Get(document, "#label", "color"));
    }

    [Theory]
    [InlineData(".card:has(:not(p, span, i)) .label { color: green }")]
    [InlineData(".card:has(p + b) .label { color: green }")]
    [InlineData("p:has(+ b) ~ .label { color: green }")]
    [InlineData(".card:has(i:first-child + b) .label { color: green }", "<i></i><b></b>")]
    [InlineData(".card:has(> :is(b, u)) .label { color: green }")]
    public void Has_InsertionOrRemovalOfElements_WithoutRequiredFeature(string rule, string markup = "<b></b>")
    {
        var document = Parse($"<style>{rule}</style><div class=card id=card><p id=p></p><span class=label id=label></span></div>");
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#label", "color"));
        var p = Find(document, "#p");
        p.InsertAdjacentHtml(markup.Contains("<i>", StringComparison.Ordinal) ? "beforebegin" : "afterend", markup);
        Assert.Equal(Green, Get(document, "#label", "color"));
        var separator = document.CreateElement("i");
        Find(document, "b").Before(separator);
        if (rule.Contains('+', StringComparison.Ordinal))
        {
            Assert.Equal("rgb(0, 0, 0)", Get(document, "#label", "color"));
        }

        separator.Remove();
        Assert.Equal(Green, Get(document, "#label", "color"));
        Find(document, "b").Remove();
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#label", "color"));
    }

    [Theory]
    [InlineData(".card:has(p:empty) .label { color: green }")]
    [InlineData(".card:has(p:not(:not(:empty))) .label { color: green }")]
    [InlineData(".card:not(:has(p:not(:empty))) .label { color: green }")]
    [InlineData(".card:has(> p:empty + p) { color: green }")]
    public void Has_ChangeOfATextOfAnEmptyElement(string rule)
    {
        var document = Parse($"<style>{rule}</style><div class=card id=card><p id=p>a</p><p></p><b class=label id=label></b></div>".Replace("<p></p>", rule.Contains('+', StringComparison.Ordinal) ? "<p>b</p>" : "", StringComparison.Ordinal));
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#label", "color"));
        Find(document, "#p").TextContent = "";
        Assert.Equal(Green, Get(document, "#label", "color"));
        Find(document, "#p").TextContent = "a";
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#label", "color"));
    }

    [Theory]
    [InlineData(".card:has(p:dir(rtl)) .label { color: green }")]
    [InlineData(".card:has(p:dir(rtl)) { color: green }")]
    public void Has_ChangeOfATextOfAnElementWithAutoDirectionality(string rule)
    {
        var document = Parse($"<style>{rule}</style><div class=card id=card><p id=p dir=auto><span id=s>a</span></p><b class=label id=label></b></div>");
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#label", "color"));
        Find(document, "#s").TextContent = "\u05D0";
        Assert.Equal(Green, Get(document, "#label", "color"));
        Find(document, "#s").TextContent = "a";
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#label", "color"));
    }

    [Fact]
    public void Hover()
    {
        var document = Parse("<style>.card:hover { color: green } .card:hover .label { color: green }</style><div class=card id=card><span id=label class=label></span><b id=b></b></div><div class=card id=other></div>");
        var before = ComputeAll(document);
        document.DesignatedElement = Find(document, "#b");
        Assert.Equal(Green, Get(document, "#card", "color"));
        Assert.Equal(Green, Get(document, "#label", "color"));
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#other", "color"));
        Assert.DoesNotContain("other", Restyled(document, before));

        document.DesignatedElement = null;
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#card", "color"));
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#label", "color"));
    }

    [Fact]
    public void Hover_DesignatedElementMovedOrRemoved()
    {
        var document = Parse("<style>div:hover { color: green }</style><div id=a><b id=b></b></div><div id=c></div><div id=host><i id=i></i></div>");
        var root = Find(document, "#host").AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        root.InnerHtml = "<style>div:hover { color: green }</style><div id=s><slot></slot></div><div id=t><u id=u></u></div>";
        document.DesignatedElement = Find(document, "#b");
        AssertSameAsNewStyles(document);
        Find(document, "#c").MoveBefore(Find(document, "#b"), child: null);
        Assert.Equal(Green, Get(document, "#c", "color"));
        AssertSameAsNewStyles(document);

        foreach (var element in (Element[])[Find(document, "#i"), root.GetElementById("u")!])
        {
            document.DesignatedElement = element;
            AssertSameAsNewStyles(document);
            element.Remove();
            document.DesignatedElement = null;
            AssertSameAsNewStyles(document);
        }
    }

    [Fact]
    public void FocusWithin_FocusedElementRemoved()
    {
        var document = Parse("<style>div:focus-within { color: green }</style><div id=parent><input id=child></div>");
        ((HtmlElement)Find(document, "#child")).Focus();
        Assert.Equal(Green, Get(document, "#parent", "color"));
        Find(document, "#child").Remove();
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#parent", "color"));
    }

    [Fact]
    public void Transition_StartsFromTheStyleBeforeTheChange()
    {
        var document = Parse("<style>#a { width: 100px; transition: width 1s linear } #a.wide { width: 200px }</style><div id=a></div><div id=b></div>");
        var styleOfB = Style(document, "#b");
        Assert.Equal("100px", Get(document, "#a", "width"));

        Find(document, "#a").ClassList.Add("wide");
        Assert.Equal("100px", Get(document, "#a", "width"));
        Assert.Single(Find(document, "#a").GetAnimations());
        Advance(500);
        Assert.InRange(double.Parse(Get(document, "#a", "width").TrimEnd('p', 'x'), CultureInfo.InvariantCulture), 140, 160);
        Assert.Same(styleOfB, Style(document, "#b"));
    }

    [Fact]
    public void Transition_OfAPseudoElementWhoseElementKeepsItsStyle()
    {
        var document = Parse("<style>#a::before { content: 'x'; color: red; transition: color 1s linear } #a.on::before { color: green }</style><div id=a></div><div id=b></div>");
        var engine = document.GetStyleEngine();
        var a = Find(document, "#a");
        var styleOfA = engine.GetStyle(a);
        var styleOfB = Style(document, "#b");
        Assert.Equal(Red, document.DefaultView!.GetComputedStyle(a, "::before").GetPropertyValue("color"));

        a.ClassList.Add("on");

        // (the style of another element is read: the transition starts without a read of the style of the pseudo-element)
        Assert.Same(styleOfB, Style(document, "#b"));
        Assert.Same(styleOfA, engine.GetStyle(a));
        Assert.NotNull(document.AnimationsOrNull?.GetElementAnimations(a)?.Get("before"));
    }

    [Fact]
    public void Transition_OfAPseudoElementWithAUniversalTransitionRule_OnlyThePseudoElementsWithContent()
    {
        // (the rendering steps compute the styles of the pseudo-elements that have a content only: the others do not exist)
        var document = Parse("<style>*, ::before, ::after { transition: color 1s linear } #a::before { content: 'x'; color: red } #a.on::before, #b.on::before { color: green }</style><div id=a></div><div id=b></div>");
        Advance(1000d / 60);
        var a = Find(document, "#a");
        var b = Find(document, "#b");

        a.ClassList.Add("on");
        b.ClassList.Add("on");
        Advance(1000d / 60);

        Assert.NotNull(document.AnimationsOrNull?.GetElementAnimations(a)?.Get("before"));
        Assert.Null(document.AnimationsOrNull?.GetElementAnimations(b)?.Get("before"));
        Assert.Equal("none", document.DefaultView!.GetComputedStyle(b, "::before").GetPropertyValue("content"));
    }

    [Fact]
    public void Transition_OfAnInsertedElement_StartsFromItsStartingStyle()
    {
        var document = Parse("<style>.item { opacity: 1; transition: opacity 1s linear } @starting-style { .item { opacity: 0 } }</style><div id=list><div class=item></div></div><div id=b></div>");
        var engine = document.GetStyleEngine();
        _ = ComputeAll(document);
        var styleOfB = Style(document, "#b");
        var count = engine.ElementInvalidationCount;
        var item = document.CreateElement("div");
        item.ClassList.Add("item");
        var container = document.CreateElement("div");
        container.AppendChild(item);

        Find(document, "#list").AppendChild(container);

        // (the style of another element is read: the transition starts without a read of the style of the inserted element)
        Assert.Same(styleOfB, Style(document, "#b"));
        Assert.Equal(count + 1, engine.ElementInvalidationCount);
        Assert.NotNull(document.AnimationsOrNull?.GetElementAnimations(item)?.Get(pseudoElement: null));
    }

    [Fact]
    public void AnimationFrame_StartsTheAnimationsOfTheChangedElements()
    {
        var document = Parse("<style>*, ::before, ::after { box-sizing: border-box } @keyframes fade { from { opacity: 0 } to { opacity: 1 } } .on { animation: fade 1s linear } #b { transition: color 1s linear } #b.red { color: red }</style><div id=a></div><div id=b></div><div id=c></div>");
        Advance(1000d / 60);
        var styleOfC = Style(document, "#c");
        var a = Find(document, "#a");
        var b = Find(document, "#b");

        a.ClassList.Add("on");
        b.ClassList.Add("red");
        Advance(1000d / 60);

        // (the rendering steps start the animation and the transition: nothing read the styles)
        Assert.NotNull(document.AnimationsOrNull?.GetElementAnimations(a)?.Get(pseudoElement: null));
        Assert.NotNull(document.AnimationsOrNull?.GetElementAnimations(b)?.Get(pseudoElement: null));
        Assert.Same(styleOfC, Style(document, "#c"));
    }

    [Fact]
    public void AnimationFrame_StartsTheAnimationsOfAnAttachedShadowTree()
    {
        // (the styles of the document and of its first shadow tree declare no animation: the rendering steps compute them all)
        var document = Parse("<div id=first><template shadowrootmode=open><style>p { color: green }</style><p></p></template></div><div id=host></div>");
        Advance(1000d / 60);
        var shadow = Find(document, "#host").AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        shadow.InnerHtml = "<style>@keyframes fade { from { opacity: 0 } to { opacity: 1 } } #t { animation: fade 1s linear }</style><div id=t></div>";
        Advance(1000d / 60);

        // (the rules of the new shadow tree are known once the styles of its elements are computed by the rendering steps)
        Assert.NotNull(document.AnimationsOrNull?.GetElementAnimations(shadow.GetElementById("t")!)?.Get(pseudoElement: null));

        shadow.InnerHtml = "<style>@keyframes fade { from { opacity: 0 } to { opacity: 1 } } .on { animation: fade 1s linear }</style><div id=u></div>";
        Advance(1000d / 60);
        var u = shadow.GetElementById("u")!;
        Assert.Null(document.AnimationsOrNull?.GetElementAnimations(u)?.Get(pseudoElement: null));

        u.ClassList.Add("on");
        Advance(1000d / 60);
        Assert.NotNull(document.AnimationsOrNull?.GetElementAnimations(u)?.Get(pseudoElement: null));
    }

    [Fact]
    public void Animation_RestylesTheTargetOnly()
    {
        var document = Parse("<style>@keyframes fade { from { opacity: 0 } to { opacity: 1 } } #a { animation: fade 1s linear }</style><div id=a><span id=c></span></div><div id=b></div>");
        Assert.Equal("0", Get(document, "#a", "opacity"));
        var styleOfB = Style(document, "#b");
        Advance(500);
        Assert.InRange(double.Parse(Get(document, "#a", "opacity"), CultureInfo.InvariantCulture), 0.4, 0.6);
        Assert.Same(styleOfB, Style(document, "#b"));
    }

    [Fact]
    public void ContainerQuery_SizeChangedByAClass()
    {
        var document = Parse("<style>#c { container-type: inline-size; width: 100px } #c.wide { width: 300px } @container (width > 200px) { #t { color: green } }</style><div id=c><div id=t></div></div><div id=other></div>");
        _ = ((HtmlElement)Find(document, "#c")).OffsetWidth;
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#t", "color"));
        Find(document, "#c").ClassList.Add("wide");
        _ = ((HtmlElement)Find(document, "#c")).OffsetWidth;
        Assert.Equal(Green, Get(document, "#t", "color"));
    }

    [Theory]
    [InlineData("<svg id=c viewBox=''><foreignObject id=t></foreignObject></svg>", "viewBox", "style(--a: attr(viewBox))")]
    [InlineData("<svg id=c><foreignObject id=t></foreignObject></svg>", "fill", "style(--a: attr(fill))")]
    [InlineData("<div id=c data-a=y><p id=t><i></i></p></div>", "data-a", "style(--a: attr(data-a))")]
    [InlineData("<div id=c><p id=t></p></div>", "data-a", "style(--a: --f())", "@function --f() { result: attr(data-a) }")]
    [InlineData("<div id=c><p id=t></p></div>", "data-a", "style(--a: var(--none, a\\74tr(data-a)))")]
    [InlineData("<div id=c data-a=y><p id=t></p></div>", "data-a", "(width) and style(--a: attr(data-a))")]
    public void ContainerQuery_AttributeOfTheContainerInTheQuery(string markup, string attribute, string query, string rules = "")
    {
        var document = Parse("<style>#c { container-type: inline-size; --a: \"x\" } @container " + query + " { #t { color: green } } " + rules + "</style>" + markup);
        _ = document.GetLayoutEngine().Dump();
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#t", "color"));
        Find(document, "#c").SetAttribute(attribute, "x");
        Assert.Equal(Green, Get(document, "#t", "color"));
        Find(document, "#c").SetAttribute(attribute, "z");
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#t", "color"));
        AssertSameAsNewStyles(document);
    }

    [Theory]
    [InlineData("@mixin --m(--w <length>: attr(data-w type(<length>))) { width: var(--w) } #t { @apply --m() }", "width")]
    [InlineData("@mixin --m(--w) { width: var(--w) } #t { @apply --m(attr(data-w type(<length>))) }", "width")]
    [InlineData("@mixin --m(--w <length>: calc(10px * sibling-index())) { left: var(--w) } #t { @apply --m() }", "left")]
    [InlineData("@mixin --m(--w) { left: var(--w) } #t { @apply --m(calc(10px * sibling-count())) }", "left")]
    public void ValuesOfTheElementInTheArgumentsOfAMixin(string css, string property)
    {
        var document = Parse("<style>" + css + "</style><div><b id=t data-w=10px></b></div>");
        Assert.Equal("10px", Get(document, "#t", property));
        Find(document, "#t").SetAttribute("data-w", "20px");
        Find(document, "div").InsertBefore(document.CreateElement("i"), Find(document, "#t"));
        Assert.Equal("20px", Get(document, "#t", property));
        AssertSameAsNewStyles(document);
    }

    [Fact]
    public void ContainerQuery_ChangeOfTheContainers()
    {
        var document = Parse("""
            <style>
                .n1 { container-name: n x } .n2 { container-name: y n } .size { container-type: inline-size } .size.state { container-type: size scroll-state }
                #a { width: 400px } #b { width: 300px } #c { width: 200px }
                @container (min-width: 1px) { .t { --any: 1 } } @container (min-width: calc(200px + 5em)) { .t { --large: 1 } } @container (min-width: 50cqw) { .t { --half: 1 } }
                @container n { .t { --n: 1 } } @container n (max-width: 350px) { .t { --small: 1 } } @container x style(--s: 1) { .t { --style: 1 } }
                @container (min-width: 1px) and scroll-state(not (scrollable)) { .t { --both: 1 } }
            </style>
            <div id=a><div id=b><div id=c><p id=p class=t><b class=t></b></p><p class=t></p></div></div></div>
            """);
        string[] properties = ["--any", "--large", "--half", "--n", "--small", "--style", "--both"];
        string Matches(string selector) => string.Join(' ', properties.Where(property => Get(document, selector, property) == "1"));

        Assert.Equal("", Matches("#p"));

        Find(document, "#a").ClassName = "size n1";
        Assert.Equal("--any --large --half --n", Matches("#p"));
        Assert.Equal("--any --large --half --n", Matches("#p > b"));

        Find(document, "#b").ClassName = "size n2";
        Assert.Equal("--any --large --half --n --small", Matches("#p"));
        Find(document, "#c").ClassName = "size";
        Assert.Equal("--any --half --n --small", Matches("#p + p"));
        Find(document, "#c").SetAttribute("style", "font-size: 0px; width: 201px");
        Assert.Equal("--any --large --half --n --small", Matches("#p > b"));

        Find(document, "#a").SetAttribute("style", "--s: 1");
        Assert.Equal("--any --large --half --n --small --style", Matches("#p > b"));
        Find(document, "#b").SetAttribute("style", "--s: 2");
        Assert.Equal("--any --large --half --n --small --style", Matches("#p"));
        Find(document, "#b").ClassName = "size n1";
        Assert.Equal("--any --large --half --n --small", Matches("#p"));

        Find(document, "#a").ClassName = "size state";
        Assert.Equal("--any --large --half --n --small --both", Matches("#p"));
        Find(document, "#p").SetAttribute("style", "container: n / size");
        Assert.Equal("--any --large --half --n --small --both", Matches("#p > b"));
        Find(document, "#a").AppendChild(Find(document, "#p"));
        Assert.Equal("--any --large --half --both", Matches("#p"));
    }

    [Fact]
    public void ContainerQuery_StandardPropertyOfAContainerWhoseStyleWasReplacedAlone()
    {
        var document = Parse("""
            <style>
                #c { container-name: c; --x: 1; opacity: .5 }
                @container c style(--x: 1) { .a { color: green } } @container c style(opacity: 1) { .b { color: green } }
            </style>
            <div id=c><div id=p><div id=a class=a></div></div></div>
            """);
        Assert.Equal(Green, Get(document, "#a", "color"));

        // No query reads the opacity yet: the styles of the descendants, which know their container, are kept
        Find(document, "#c").SetAttribute("style", "opacity: 1");
        var styleOfP = Style(document, "#p");
        Assert.Equal("1", Get(document, "#c", "opacity"));
        Assert.Same(styleOfP, Style(document, "#p"));

        var b = document.CreateElement("div");
        b.ClassName = "b";
        Find(document, "#p").AppendChild(b);
        Assert.Equal(Green, Get(document, ".b", "color"));
        AssertSameAsNewStyles(document);
    }

    [Theory]
    [InlineData("(min-width: 1px)")]
    [InlineData("c (min-width: 1px)")]
    [InlineData("style(--s: 1)")]
    public void ContainerQuery_ManyRules_DoNotAllocateForEachElement(string condition)
    {
        // 150 elements that match 40 rules
        var allocatedByRule = Measure("@container " + condition) / (150d * 40);
        Assert.True(allocatedByRule < 200, $"{allocatedByRule} bytes by element and rule");

        long Measure(string rule)
        {
            var document = Parse("<style>#c { container: c / inline-size; width: 400px; --s: 1 }" + string.Concat(Enumerable.Range(0, 40).Select(i => string.Create(CultureInfo.InvariantCulture, $"{rule} {{ .x {{ --v: {i} }} }}")))
                + "</style><div id=c>" + string.Concat(Enumerable.Repeat("<p class=x><b class=x><i class=x></i></b></p>", 50)) + "</div>");
            Assert.Equal("39", Get(document, "i", "--v"));
            for (var i = 0; ; i++)
            {
                Find(document, "#c").SetAttribute("style", i % 2 == 0 ? "color: red" : "color: blue");
                var before = GC.GetAllocatedBytesForCurrentThread();
                _ = ComputeAll(document);
                if (i == 2)
                    return GC.GetAllocatedBytesForCurrentThread() - before;
            }
        }
    }

    [Fact]
    public void ManyChildrenInsertedAndRemoved_KeepTheOtherStyles()
    {
        // The children inserted by innerHTML are recorded one by one: they are one change of the children of their parent
        var document = Parse("<style>li:nth-child(odd) { color: green }</style><div id=other></div><ul id=list><li>a</ul>");
        var engine = document.GetStyleEngine();
        var other = Style(document, "#other");
        var count = engine.FullInvalidationCount;
        Find(document, "#list").InnerHtml += string.Concat(Enumerable.Repeat("<li>b", 1499)) + "<li id=last>c";
        Assert.Equal(Green, Get(document, "#last", "color"));
        Assert.Equal("rgb(0, 0, 0)", Get(document, "li:nth-child(1000)", "color"));
        Assert.Same(other, Style(document, "#other"));

        Find(document, "#list").InnerHtml = "<li>a<li id=second>b";
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#second", "color"));
        Assert.Same(other, Style(document, "#other"));
        Assert.Equal(count, engine.FullInvalidationCount);
    }

    [Fact]
    public void StyleSheetChange_InvalidatesAllTheStyles()
    {
        var document = Parse("<style id=s>div { color: red }</style><div id=a></div>");
        var engine = document.GetStyleEngine();
        Assert.Equal(Red, Get(document, "#a", "color"));
        var count = engine.FullInvalidationCount;
        Find(document, "#s").TextContent = "div { color: green }";
        Assert.Equal(Green, Get(document, "#a", "color"));
        Assert.Equal(count + 1, engine.FullInvalidationCount);
    }

    [Fact]
    public void AutoDirectionality_TextChange()
    {
        var document = Parse("<style>:dir(rtl) { color: green }</style><div dir=auto id=a><span id=b>abc</span></div>");
        Assert.Equal("ltr", Get(document, "#b", "direction"));
        Find(document, "#b").FirstChild!.NodeValue = "\u05D0";
        Assert.Equal(Green, Get(document, "#b", "color"));
        Assert.Equal("rtl", Get(document, "#a", "direction"));
    }

    [Fact]
    public void Transition_OfAnInheritedRegisteredCustomProperty()
    {
        var document = Parse("<div id=container><div id=target></div></div>");
        Meziantou.Framework.WebPlatform.Css.Om.Css.RegisterProperty(document, new Meziantou.Framework.WebPlatform.Css.Om.PropertyDefinition { Name = "--my-length", Syntax = "<length>", InitialValue = "100px", Inherits = true });
        var target = (HtmlElement)Find(document, "#target");
        var container = (HtmlElement)Find(document, "#container");
        target.Style.SetProperty("margin-left", "var(--my-length)");
        Assert.Equal("100px", Get(document, "#target", "margin-left"));
        container.Style.SetProperty("transition", "--my-length 1s -500ms linear");
        container.Style.SetProperty("--my-length", "200px");
        Assert.Equal("150px", Get(document, "#target", "margin-left"));
    }

    [Fact]
    public void Move_ThroughARemovedSubtree()
    {
        // The removal of #c from #b is not recorded (#b is removed first): the insertion of #c discards its style
        var document = Parse("<style>#a > #c { color: green }</style><div id=a><div id=b><div id=c></div></div></div>");
        var b = Find(document, "#b");
        var c = Find(document, "#c");
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#c", "color"));
        b.Remove();
        Find(document, "#a").AppendChild(c);
        Assert.Equal(Green, Get(document, "#c", "color"));
    }

    [Fact]
    public void Animation_CurrentColorKeyframe_FollowsTheInheritedColor()
    {
        var document = Parse("<style>@property --c { syntax: '<color>'; inherits: false; initial-value: black } @keyframes test { from { --c: currentcolor } to { --c: rgb(200, 200, 200) } } #outer { color: rgb(100, 100, 100) } #div { animation: test 100s -50s linear paused }</style><div id=outer><div id=div></div></div>");
        Assert.Equal("rgb(150, 150, 150)", Get(document, "#div", "--c"));
        ((HtmlElement)Find(document, "#outer")).Style.SetProperty("color", "rgb(50, 50, 50)");
        Assert.Equal("rgb(125, 125, 125)", Get(document, "#div", "--c"));
    }

    // The rules whose right part depends on the siblings and that require a feature of the parent only read the children of
    // the parents that have the feature
    [Theory]
    [InlineData("ul > :first-child { color: green }", "<ul id=p><li id=a></li></ul>", 1)]
    [InlineData("ul > :first-child { color: green }", "<ol id=p><li id=a></li></ol>", 0)]
    [InlineData(".x > p:last-child { color: green }", "<div id=p class=x><p id=a></p></div>", 1)]
    [InlineData(".x > p:last-child { color: green }", "<div id=p class=y><p id=a></p></div>", 0)]
    [InlineData("#p > p + p { color: green }", "<div id=p><p id=a></p></div>", 1)]
    [InlineData(":is(ul, ol) > :nth-child(2) { color: green }", "<ul id=p><li id=a></li></ul>", 1)]
    [InlineData(":first-child { color: green }", "<div id=p><p id=a></p></div>", 1)]
    [InlineData("div:has(> p + p) > p { color: green }", "<div id=p><p id=a></p></div>", 0)]
    public void ChildChange_ReadsTheSiblingsThatARuleMayMatch(string rule, string content, int minSiblings)
    {
        var document = Parse("<style>" + rule + "</style>" + content);
        var parent = Find(document, "#p");
        var engine = document.GetStyleEngine();
        _ = ComputeAll(document);
        var siblings = engine.InvalidationSiblingCount;
        parent.InsertBefore(document.CreateElement(parent.LocalName == "div" ? "p" : "li"), parent.FirstChild);
        AssertSameAsNewStyles(document);
        parent.AppendChild(document.CreateElement(parent.LocalName == "div" ? "p" : "li"));
        AssertSameAsNewStyles(document);
        parent.FirstElementChild!.Remove();
        AssertSameAsNewStyles(document);
        Assert.InRange(engine.InvalidationSiblingCount - siblings, minSiblings, minSiblings == 0 && !rule.Contains(":has", StringComparison.Ordinal) ? 0 : 20);
    }

    [Fact]
    public void StyleSheetInAnInsertedSubtree_IsApplied()
    {
        var document = Parse("<div id=a></div><div id=b></div>");
        Assert.Equal("rgb(0, 0, 0)", Get(document, "#a", "color"));
        Assert.Equal(0u, document.StyleSheets.Length);

        // The owner is a descendant of the inserted element
        var wrapper = document.CreateElement("div");
        wrapper.InnerHtml = "<p><style>#a { color: green }</style></p>";
        Find(document, "#b").AppendChild(wrapper);
        Assert.Equal(Green, Get(document, "#a", "color"));
        Assert.Equal(1u, document.StyleSheets.Length);

        // The other changes do not search the style sheets again
        var count = document.StyleSheetOwnersCollectionCount;
        Find(document, "#b").AppendChild(document.CreateElement("p"));
        Assert.Equal(Green, Get(document, "#a", "color"));
        Assert.Equal(1u, document.StyleSheets.Length);
        Assert.Equal(count, document.StyleSheetOwnersCollectionCount);

        // The order of the style sheets follows the tree
        var first = document.CreateElement("style");
        first.TextContent = "#a { color: red }";
        document.Body!.InsertBefore(first, document.Body.FirstChild);
        Assert.Equal(2u, document.StyleSheets.Length);
        Assert.Same(first, document.StyleSheets[0]!.OwnerNode);
        Assert.Equal(Green, Get(document, "#a", "color"));

        wrapper.Remove();
        Assert.Equal(1u, document.StyleSheets.Length);
        Assert.Equal("rgb(255, 0, 0)", Get(document, "#a", "color"));

        // In a shadow tree, whose host moves to another document and comes back
        var host = Find(document, "#b");
        var shadow = host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        shadow.InnerHtml = "<i>x</i>";
        Assert.Equal(0u, shadow.StyleSheets.Length);
        shadow.AppendChild(wrapper);
        Assert.Equal(1u, shadow.StyleSheets.Length);
        Parse("<p>").Body!.AppendChild(host);
        Assert.Equal(1u, shadow.StyleSheets.Length);
        wrapper.Remove();
        Assert.Equal(0u, shadow.StyleSheets.Length);

        // The tree changes while its host is not connected: the element has no style sheet until it is
        host.Remove();
        shadow.AppendChild(wrapper);
        Assert.Equal(0u, shadow.StyleSheets.Length);
        document.Body.AppendChild(host);
        Assert.Equal(1u, shadow.StyleSheets.Length);
        host.Remove();
        wrapper.Remove();
        document.Body.AppendChild(host);
        Assert.Equal(0u, shadow.StyleSheets.Length);
        host.Remove();
        shadow.AppendChild(wrapper);
        document.Body.AppendChild(host);
        Assert.Equal(1u, shadow.StyleSheets.Length);
    }

    [Fact]
    public void QueryContainers_AContainerThatIsNoLongerRendered_HasNoSize()
    {
        var document = Parse("<style>.c { container-type: inline-size } b { color: red } @container (width > 50px) { b { color: green } }</style><div id=d><div id=c class=c><b id=b></b></div></div><input id=i>");
        var style = document.DefaultView!.GetComputedStyle(document.GetElementById("b")!);
        var container = document.GetElementById("c")!;
        Assert.Equal("rgb(0, 128, 0)", style.GetPropertyValue("color"));

        // (the children of an input element are not rendered)
        document.GetElementById("i")!.AppendChild(container);
        Assert.Equal("rgb(255, 0, 0)", style.GetPropertyValue("color"));
        document.GetElementById("d")!.AppendChild(container);
        Assert.Equal("rgb(0, 128, 0)", style.GetPropertyValue("color"));
    }

    [Fact]
    public void QueryContainers_TheStylesOfOtherContainersAreNotRead()
    {
        // The size of each container is known one after the other: the styles of its descendants are computed again, and only them
        const int Count = 1000;
        var document = Parse("<style>p { container-type: inline-size } @container (width > 1px) { i { color: green } }</style>" + string.Concat(Enumerable.Repeat("<p><i>a</i></p>", Count)));
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        _ = document.Body!.GetBoundingClientRect();
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 100_000_000);
        Assert.Equal(Green, Get(document, "p:last-child i", "color"));
    }

    [Theory]
    [InlineData("li:has(+ .x) { color: green }")]
    [InlineData("li:has(~ .x) { color: green }")]
    [InlineData("li:has(~ .x) i { color: green }")]
    [InlineData("li + .x { color: green }")]
    [InlineData("li ~ .x i { color: green }")]
    [InlineData("ul:has(li + .x) + p { color: green }")]
    [InlineData("li:nth-last-child(2) { color: green }")]
    public void ChangesOfSiblings_AddEachSiblingOnce(string rule)
    {
        const int Count = 500;
        var document = Parse($"<style>{rule}</style><ul>" + string.Concat(Enumerable.Repeat("<li><i>a</i></li>", Count)) + "</ul><p></p>");
        var engine = document.GetStyleEngine();
        _ = ComputeAll(document);
        var previous = StyleEngine.VerifyInvalidations;
        StyleEngine.VerifyInvalidations = true;
        try
        {
            // An inserted element, then a change of all the elements
            var list = Find(document, "ul");
            var element = document.CreateElement("li");
            element.ClassName = "x";
            list.InsertBefore(element, list.Children[Count / 2]);
            var count = engine.InvalidationScopeElementCount;
            _ = ComputeAll(document);
            Assert.InRange(engine.InvalidationScopeElementCount - count, 0, 8 * Count);

            foreach (var child in list.Children)
            {
                child.ClassList.Toggle("x");
            }

            count = engine.InvalidationScopeElementCount;
            _ = ComputeAll(document);
            Assert.InRange(engine.InvalidationScopeElementCount - count, 0, 8 * Count);
        }
        finally
        {
            StyleEngine.VerifyInvalidations = previous;
        }
    }

    [Fact]
    public void PseudoElementRules_OfTheShadowTrees_AreTheOnesOfTheConnectedTrees()
    {
        var document = Parse("<div id=a></div><div id=b></div><p id=c>text</p>");
        _ = ComputeAll(document);
        var first = Find(document, "#a").AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        var second = Find(document, "#b").AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        first.InnerHtml = "<style>i::before { content: 'a'; color: green }</style><i>x</i>";
        second.InnerHtml = "<i>x</i>";
        Assert.Equal("\"a\"", GetBefore(first));
        Assert.Equal("none", GetBefore(second));

        // The rules move from one tree to the other, then the trees are removed and inserted again
        second.InsertBefore(first.FirstChild!, second.FirstChild);
        Assert.Equal("none", GetBefore(first));
        Assert.Equal("\"a\"", GetBefore(second));
        var host = Find(document, "#b");
        host.Remove();
        Assert.Equal("none", GetBefore(first));
        document.Body!.Append(host);
        Assert.Equal("\"a\"", GetBefore(second));

        static string GetBefore(ShadowRoot root)
        {
            var element = root.QuerySelector("i")!;
            return root.NodeDocument.DefaultView!.GetComputedStyle(element, "::before").GetPropertyValue("content");
        }
    }

    [Fact]
    public void ScopedRules_DoNotAllocateForTheElementsOutOfTheirScope()
    {
        const int Count = 400;
        var document = Parse("<style>" + string.Concat(Enumerable.Range(0, Count).Select(static i => $"@scope (.a{i.ToString(CultureInfo.InvariantCulture)}) {{ p {{ color: green }} }}")) + "</style>" + string.Concat(Enumerable.Repeat("<p>a</p>", Count)) + "<div class=a7><p id=p>a</p></div>");
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        _ = ComputeAll(document);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 15_000_000);
        Assert.Equal(Green, Get(document, "#p", "color"));
    }

    [Theory]
    [InlineData("<style>.on p { color: green }</style>")]
    [InlineData("<style>.on > div:has(+ div) p, .on > :last-child p { color: green }</style>")]
    [InlineData("<style>p { color: red } .on p { color: green } .on p::before { content: 'a' }</style>")]
    public void InterruptedUpdate_TheNextOneComputesTheSameStyles(string style)
    {
        var document = Parse(style + string.Concat(Enumerable.Repeat("<div><p>a</p></div>", 30)));
        var engine = document.GetStyleEngine();
        foreach (var on in new[] { false, true, false, true })
        {
            document.Body!.ClassName = on ? "on" : "off";
            engine.StylesBeforeInterruptCheck = 0;
            Assert.True(Interrupt(() => ComputeAll(document)));

            // (the styles computed by an interrupted update are kept: the last updates may end)
            for (var count = 1; count < 60; count += 7)
            {
                engine.StylesBeforeInterruptCheck = count;
                _ = Interrupt(() => ComputeAll(document));
            }

            engine.StylesBeforeInterruptCheck = 0;
            Assert.Equal(on ? 30 : 0, ComputeAll(document).Count(static entry => entry.Key is HtmlParagraphElement && entry.Value.GetComputedValue("color") == Green));
        }
    }

    [Fact]
    public void InterruptedUpdate_TheAnimationsStartAtTheNextOne()
    {
        var document = Parse("<style>@keyframes k { to { opacity: 0 } } .on p { animation: k 1s linear both }</style>" + string.Concat(Enumerable.Repeat("<p>a</p>", 40)));
        document.FlushAnimationStyles();
        document.Body!.ClassName = "on";
        document.GetStyleEngine().StylesBeforeInterruptCheck = 20;
        Assert.True(Interrupt(document.FlushAnimationStyles));
        document.FlushAnimationStyles();
        Assert.Equal(40, document.GetAnimations().Count);
    }

    /// <summary>Runs an operation of the host that is canceled: it stops at its first check. Returns false when it ends before.</summary>
    private static bool Interrupt(Action action)
    {
        using var source = new CancellationTokenSource();
        using (RunningScript.EnterHostOperation(source.Token))
        {
            source.Cancel();
            try
            {
                action();
                return false;
            }
            catch (OperationCanceledException)
            {
                return true;
            }
        }
    }

    [Fact]
    public void TextOfALabel_OnlyRestylesTheLabel()
    {
        var document = Parse("<style>label:empty + p { color: green } input:hover { color: red }</style><label id=a>text</label><p id=b></p><label id=c><input id=d></label><p id=e></p>");
        var engine = document.GetStyleEngine();
        var before = ComputeAll(document);
        var count = engine.FullInvalidationCount;
        ((Text)Find(document, "#a").FirstChild!).Data = "changed";
        Find(document, "#c").Append(document.CreateTextNode("text"));
        Assert.Empty(Restyled(document, before));
        Find(document, "#a").TextContent = "";
        Assert.Equal(Green, Get(document, "#b", "color"));
        Assert.Equal(count, engine.FullInvalidationCount);

        // (the labeled control changes)
        Find(document, "#a").Append(Find(document, "#d"));
        _ = ComputeAll(document);
        Assert.Equal(count + 1, engine.FullInvalidationCount);
    }

    /// <summary>Checks that the values of the styles that use the values of another style are the ones they would compute, and returns the number of these styles.</summary>
    private static int AssertSharedValues(Document document)
    {
        var engine = document.GetStyleEngine();
        var count = 0;
        foreach (var (element, style) in ComputeAll(document))
        {
            if (style.ValueSource is null)
                continue;

            count++;
            var expected = new ComputedStyle(engine, element, pseudoElement: null, style.Parent, style.InitialCascade, cascadedShared: true);
            foreach (var entry in CssPropertyRegistry.Entries)
            {
                Assert.Equal(expected.GetComputedValue(entry.Name), style.GetComputedValue(entry.Name));
            }

            Assert.Equal(expected.FontSize, style.FontSize);
            Assert.Equal(expected.LineHeight, style.LineHeight);
            Assert.Equal(expected.Layout.Box, style.Layout.Box);
            Assert.Equal(expected.Layout.Text, style.Layout.Text);
            Assert.Equal(expected.ShapingOptions.Language, style.ShapingOptions.Language);
        }

        return count;
    }

    private const string RepeatedRows = "<table id=t><tr><td>a <b>b</b><td class=x>c<tr><td>a <b>b</b><td class=x>c<tr><td>a <b>b</b><td class=x>c<tr id=r><td id=c>a <b id=b>b</b><td class=x id=x>c</table>";

    [Theory]
    [InlineData("td { padding: 1em; width: 5ch; line-height: 2ex } b { font-size: 1.5em }")]
    [InlineData("td { margin-inline-start: 1px; writing-mode: vertical-rl } tr { display: flex } b { float: left; display: inherit }")]
    [InlineData("td { font-family: monospace; text-emphasis: dot } html { font-size: 20px } b { font-size: 2rem; text-indent: 1lh }")]
    [InlineData("td { zoom: 2; color: currentcolor } tr { color: green } .x { all: unset }")]
    public void SharedValues_AreTheValuesOfTheElement(string style)
    {
        var document = Parse("<style>" + style + "</style>" + RepeatedRows);
        Assert.True(AssertSharedValues(document) > 0);
        Assert.NotNull(Style(document, "#c").ValueSource);
    }

    [Theory]
    [InlineData("td { width: calc(sibling-index() * 10px) }")]
    [InlineData("td { width: attr(width type(<length>), 1px) }")]
    [InlineData("td { width: var(--a) }")]
    [InlineData("td { width: 10cqw }")]
    [InlineData("td { width: random(1px, 2px) }")]
    public void SharedValues_AreNotUsedByTheValuesThatDependOnTheElement(string style)
    {
        var document = Parse("<style>" + style + "</style>" + RepeatedRows);
        AssertSharedValues(document);
        Assert.Null(Style(document, "#c").ValueSource);
        Assert.Null(Style(document, "#x").ValueSource);
    }

    [Fact]
    public void SharedValues_DoNotChangeWithTheOtherElements()
    {
        var document = Parse("<style>tr { color: red } .g { color: green } b { width: inherit }</style>" + RepeatedRows);
        Assert.True(AssertSharedValues(document) > 0);
        var count = document.GetStyleEngine().FullInvalidationCount;

        Find(document, "#r").ClassName = "g";
        Assert.Equal(Green, Get(document, "#b", "color"));
        Assert.Equal(Red, Get(document, "tr:nth-child(3) b", "color"));
        AssertSharedValues(document);

        // (the style of the cell is replaced, and the style of its child is kept or computed again from it)
        Find(document, "#c").SetAttribute("style", "background-color: green");
        Assert.Equal(Green, Get(document, "#c", "background-color"));
        AssertSharedValues(document);

        Find(document, "#c").SetAttribute("style", "width: 40px");
        Assert.Equal("40px", Style(document, "#b").GetComputedValue("width"));
        Assert.Equal("auto", Style(document, "tr:nth-child(3) b").GetComputedValue("width"));
        AssertSharedValues(document);

        Assert.Equal(count, document.GetStyleEngine().FullInvalidationCount);

        // The language of an element is not the one of the equivalent elements (a change of language invalidates all the styles)
        Find(document, "#r").SetAttribute("lang", "ja");
        AssertSharedValues(document);
        Assert.Equal("ja", Style(document, "#b").ShapingOptions.Language);
        Assert.Null(Style(document, "tr:nth-child(3) b").ShapingOptions.Language);

        Find(document, "tr:nth-child(2)").Remove();
        AssertSharedValues(document);
    }

    [Fact]
    public void SharedValues_OfAChangedStyleSheet()
    {
        var document = Parse("<style>td { color: red }</style>" + RepeatedRows);
        Assert.Equal(Red, Get(document, "#b", "color"));
        Find(document, "style").TextContent = "td { color: green }";
        Assert.Equal(Green, Get(document, "#b", "color"));
        Assert.True(AssertSharedValues(document) > 0);
    }

    [Fact]
    public void SharedValues_LegacyLineClampAfterTheStyleOfTheParentIsReplaced()
    {
        var document = Parse("<style>p { display: -webkit-box; -webkit-box-orient: vertical; -webkit-line-clamp: 2 }</style><div id=d><p>a</p><p>b</p><p id=p>c</p></div>");
        _ = ComputeAll(document);
        var style = Style(document, "#p");
        Assert.NotNull(style.ValueSource);
        _ = style.Layout.Display;

        Find(document, "#d").SetAttribute("style", "background-color: green");
        _ = ComputeAll(document);
        Assert.Same(style, Style(document, "#p"));
        Assert.Null(style.ValueSource);
        Assert.Equal(Meziantou.Framework.WebPlatform.Css.Layout.ContinueKind.WebkitLegacy, style.Layout.Continue);
    }
}
