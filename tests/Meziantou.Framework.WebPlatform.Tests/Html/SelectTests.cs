using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

/// <summary>The select element APIs (https://html.spec.whatwg.org/multipage/form-elements.html#the-select-element).</summary>
public sealed class SelectTests
{
    private static HtmlSelectElement Parse(string html) => (HtmlSelectElement)new HtmlDocumentParser().Parse(html).QuerySelector("select")!;

    [Fact]
    public void OptionsLength_GreaterThanTheLimit_DoesNothing()
    {
        var select = Parse("<select><option>a<option>b<option>c</select>");
        select.Options.Length = 100_001;
        Assert.Equal(3u, select.Options.Length);
    }

    [Fact]
    public void OptionsLength_AppendsAndRemovesOptions()
    {
        var select = Parse("<select><option disabled>a</select>");
        select.Options.Length = 100_000;
        Assert.Equal(100_000u, select.Options.Length);
        Assert.Equal(1, select.SelectedIndex);

        select.Options.Length = 1;
        Assert.Equal(1u, select.Options.Length);
        Assert.Equal(-1, select.SelectedIndex);
    }

    [Fact]
    public void IndexedSetter_AppendsNewOptionsBeforeTheValue()
    {
        var select = Parse("<select><option>a</select>");
        var option = HtmlOptionElement.Create(select.OwnerDocument!, "d");
        select[3] = option;
        Assert.Equal(4u, select.Options.Length);
        Assert.Same(option, select.Options[3]);
        Assert.Equal(0, select.SelectedIndex);
    }

    [Fact]
    public void IndexedSetter_IndexGreaterThanTheLimit_DoesNothing()
    {
        var select = Parse("<select><option>a</select>");
        select[uint.MaxValue - 1] = HtmlOptionElement.Create(select.OwnerDocument!, "b");
        select.Options[100_001] = HtmlOptionElement.Create(select.OwnerDocument!, "c");
        Assert.Equal(1u, select.Options.Length);

        var option = HtmlOptionElement.Create(select.OwnerDocument!, "d");
        select.Options[100_000] = option;
        Assert.Equal(100_001u, select.Options.Length);
        Assert.Same(option, select.Options[100_000]);
    }

    [Theory]
    [InlineData("<select>", "<option selected>a", 7_999)]
    [InlineData("<select>", "<option>a", 0)]
    [InlineData("<select>", "<option disabled>a", -1)]
    [InlineData("<select>", "<optgroup disabled><option>a</optgroup>", -1)]
    [InlineData("<select size=4>", "<option>a", -1)]
    [InlineData("<select multiple>", "<option selected>a", 0)]
    public void Parse_ManyOptions_AllocatesInLinearTime(string select, string option, int selectedIndex)
    {
        // A list of the options for each option would allocate 1 GB
        var html = "<!DOCTYPE html>" + select + string.Concat(Enumerable.Repeat(option, 8_000));
        HtmlSelectElement element = null!;
        Assert.InRange(MeasureAllocations(() => element = Parse(html)), 0, 40_000_000);
        Assert.Equal(8_000u, element.Length);
        Assert.Equal(selectedIndex, element.SelectedIndex);
        Assert.Equal(element.IsMultiple ? 8_000u : selectedIndex < 0 ? 0u : 1u, element.SelectedOptions.Length);
    }

    [Fact]
    public void ChangesOfManyOptions_AllocateInLinearTime()
    {
        const int Count = 4_000;
        var select = Parse("<select></select>");
        var document = select.NodeDocument;
        var allocations = MeasureAllocations(() =>
        {
            for (var i = 0; i < Count; i++)
            {
                select[(uint)i] = HtmlOptionElement.Create(document, "a", value: null, defaultSelected: true, selected: true);
                Assert.Equal(i, ((HtmlOptionElement)select.SelectedOptions[0]).Index);
            }

            for (var i = 0; i < Count; i++)
            {
                select.SelectedIndex = i;
                Assert.Equal("a", select.Value);
            }

            foreach (var option in select.Options.Cast<HtmlOptionElement>().ToList())
            {
                option.Selected = true;
                Assert.True(select.CheckValidity());
            }

            for (var i = 0; i < Count; i++)
            {
                select.Remove(0);
            }
        });

        // A list of the options for each change would allocate more than 100 MB for each loop
        Assert.InRange(allocations, 0, 40_000_000);
        Assert.Equal(0u, select.Length);
        Assert.Equal("", select.Value);
    }

    [Fact]
    public void Selectedness_AfterTheChangesOfTheDisabledOptions()
    {
        var select = Parse("<select><option disabled>a<optgroup disabled><option>b<option>c</optgroup></select>");
        var group = select.QuerySelector("optgroup")!;
        Assert.Equal(-1, select.SelectedIndex);

        select.AppendChild(HtmlOptionElement.Create(select.NodeDocument, "d"));
        Assert.Equal("d", select.Value);
        select.Remove(3);
        Assert.Equal(-1, select.SelectedIndex);

        group.RemoveAttribute("disabled");
        Assert.Equal("b", select.Value);
        group.SetAttribute("disabled", "");
        select.Remove(1);
        Assert.Equal(-1, select.SelectedIndex);

        select.Options[0]!.ToggleAttribute("disabled");
        Assert.Equal("a", select.Value);

        // The selected options of an inserted group: the last one wins
        group.InnerHtml = "<option selected>b<option selected>c<option>d";
        Assert.Equal("c", select.Value);
        group.Remove();
        Assert.Equal("a", select.Value);
        select.AppendChild(group);
        Assert.Equal("c", select.Value);
        Assert.Equal(1u, select.SelectedOptions.Length);
    }

    private static long MeasureAllocations(Action action)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Fact]
    public void InnerHtml_OptionInOption_IsNotAnOptionOfTheSelect()
    {
        // Same as Chromium: the nested option is not in the list of options, so it is not selected
        var select = Parse("<select></select>");
        select.InnerHtml = "<option>X<span><option selected>Y</option></span></option>";
        Assert.Equal(1u, select.Options.Length);
        Assert.Equal(0, select.SelectedIndex);
        Assert.Equal("XY", select.Value);
    }

    /// <summary>Creates nested elements, more than the number of ancestors that are visited for each option.</summary>
    private static (HtmlElement First, HtmlElement Last) CreateNestedElements(Document document)
    {
        var first = (HtmlElement)document.CreateElement("div");
        var last = first;
        for (var i = 0; i < 50; i++)
        {
            last = (HtmlElement)last.AppendChild(document.CreateElement("div"));
        }

        return (first, last);
    }

    [Fact]
    public void Options_InDeeplyNestedElements_AreAssociatedWithTheirNearestSelect()
    {
        var document = HtmlDocumentParser.ParseDocument("<select id=a></select><select id=b></select>");
        var a = document.GetElementById("a")!;
        var b = document.GetElementById("b")!;
        var (first, last) = CreateNestedElements(document);
        var (outerFirst, outerLast) = CreateNestedElements(document);
        var option = (HtmlOptionElement)last.AppendChild(document.CreateElement("option"));
        Check(null);

        // The topmost element is inserted in another one, then in a select
        outerLast.AppendChild(first);
        Check(null);
        a.AppendChild(outerFirst);
        Check(a);

        // An element in the middle of the ancestors is moved, removed and inserted
        b.AppendChild(first);
        Check(b);
        outerLast.MoveBefore(first, null);
        Check(a);
        first.Remove();
        Check(null);

        foreach (var name in new[] { "datalist", "hr", "option", "selectedcontent" })
        {
            var boundary = document.CreateElement(name);
            outerLast.AppendChild(boundary);
            boundary.AppendChild(first);
            Check(null);
            outerLast.AppendChild(first);
            Check(a);
            boundary.Remove();
        }

        // An option can be in one optgroup, not in nested ones
        var outerGroup = document.CreateElement("optgroup");
        var group = document.CreateElement("optgroup");
        outerLast.AppendChild(group);
        group.AppendChild(first);
        Check(a);
        Assert.False(option.IsDisabled);
        group.ToggleAttribute("disabled");
        Assert.True(option.IsDisabled);
        outerLast.AppendChild(outerGroup);
        outerGroup.AppendChild(group);
        Check(null);
        outerLast.AppendChild(first);
        Check(a);
        Assert.False(option.IsDisabled);

        // The nodes are changed while they are in another document
        var otherDocument = HtmlDocumentParser.ParseDocument("<select id=c></select>");
        otherDocument.Body!.AppendChild(first);
        Check(null);
        otherDocument.GetElementById("c")!.AppendChild(first);
        Check(otherDocument.GetElementById("c"));
        document.Body!.AppendChild(first);
        Check(null);

        // The select that contains the host of a shadow tree is not an ancestor
        var host = document.CreateElement("div");
        b.AppendChild(host);
        host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open }).AppendChild(first);
        Check(null);

        void Check(Element? expected)
        {
            Assert.Same(expected, option.CachedNearestAncestorSelect);
            var inserted = (HtmlOptionElement)last.AppendChild(last.NodeDocument.CreateElement("option"));
            Assert.Same(expected, inserted.CachedNearestAncestorSelect);
            inserted.Remove();
            Assert.Null(inserted.CachedNearestAncestorSelect);
        }
    }

    [Theory]
    [InlineData("x{0}<option id=x>", null)]
    [InlineData("<select id=a>{0}<option id=x>", "a")]
    [InlineData("<select id=a>{0}</select><option id=x>", null)]
    [InlineData("<select id=a><optgroup>{0}<option id=x>", "a")]
    [InlineData("<select id=a><datalist>{0}<option id=x>", null)]
    [InlineData("{0}<select id=a><option>a</select><option id=x>", null)]
    [InlineData("<select id=a>{0}<table><option id=x>", "a")]
    [InlineData("{0}<table><tr><td><select id=a><table><option id=x>", "a")]
    [InlineData("<select id=a>{0}<option>a</option><b><p><option>b</option></b><option id=x>", "a")]
    public void Parse_OptionInDeeplyNestedElements_IsAssociatedWithItsSelect(string format, string? expected)
    {
        var html = string.Format(System.Globalization.CultureInfo.InvariantCulture, format, string.Concat(Enumerable.Repeat("<div>", 100)));
        var document = HtmlDocumentParser.ParseDocument(html);
        var option = (HtmlOptionElement)document.GetElementById("x")!;
        Assert.Equal(expected, option.CachedNearestAncestorSelect?.Id);

        document.Body!.InnerHtml = html;
        option = (HtmlOptionElement)document.GetElementById("x")!;
        Assert.Equal(expected, option.CachedNearestAncestorSelect?.Id);
    }

    [Fact]
    public void SelectedContents_AreEmptiedAgainWhenTheirChildrenChange()
    {
        var select = Parse("<select><selectedcontent></selectedcontent><selectedcontent></selectedcontent><option id=a>a</option><option id=b></option></select>");
        var document = select.NodeDocument;
        var selectedContents = select.QuerySelectorAll("selectedcontent").OfType<HtmlSelectedContentElement>().ToArray();
        Pick("b");
        Check("");

        // Nothing is copied: only the elements that have children are updated
        selectedContents[1].TextContent = "x";
        selectedContents[0].InnerHtml = "<i>y</i>";
        Pick("b");
        Check("");

        selectedContents[1].AppendChild(document.CreateElement("p"));
        Pick("a");
        Check("a");
        Pick("b");
        Check("");

        // An element is moved to the select
        var other = document.CreateElement("selectedcontent");
        other.TextContent = "z";
        document.Body!.AppendChild(other);
        select.MoveBefore(other, select.FirstChild);
        Assert.Equal("", other.InnerHtml);
        Check("");
        Pick("a");
        Assert.Equal("a", other.InnerHtml);
        Check("a");

        void Pick(string id) => ((HtmlOptionElement)document.GetElementById(id)!).Selected = true;

        void Check(string expected) => Assert.All(selectedContents, selectedContent => Assert.Equal(expected, selectedContent.InnerHtml));
    }

    [Fact]
    public void SelectedContents_AreUpdatedInTreeOrder()
    {
        var select = Parse("<select><div id=d1></div><div id=d2><selectedcontent id=a></selectedcontent></div><selectedcontent id=b></selectedcontent><option>1</option><option></option></select>");
        var document = select.NodeDocument;
        var observer = new MutationObserver((_, _) => { });
        Check("a b");

        var c = document.CreateElement("selectedcontent");
        c.Id = "c";
        document.GetElementById("d1")!.AppendChild(c);
        Check("c a b");

        select.MoveBefore(document.GetElementById("d1")!, null);
        Check("a b c");

        document.GetElementById("d2")!.Remove();
        Check("b c");

        select.InsertBefore(document.GetElementById("d1")!, select.FirstChild);
        Check("c b");

        void Check(string expected)
        {
            foreach (var index in new[] { 1, 0, 1 })
            {
                // The elements are filled in another order
                foreach (var selectedContent in select.QuerySelectorAll("selectedcontent").OfType<Element>().Reverse())
                {
                    selectedContent.TextContent = "x";
                }

                observer.Observe(select, new MutationObserverInit { ChildList = true, Subtree = true });
                select.SelectedIndex = index;
                Assert.Equal(expected, string.Join(' ', observer.TakeRecords().Select(record => ((Element)record.Target).Id)));
                observer.Disconnect();
            }
        }
    }
}
