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
}
