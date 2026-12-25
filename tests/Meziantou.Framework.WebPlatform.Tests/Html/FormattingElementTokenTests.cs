namespace Meziantou.Framework.WebPlatform.Tests.Html;

/// <summary>
/// The token of a formatting element is reused by the tokenizer once the element is closed: the attributes of the next
/// elements, and the ones of the elements created again from the tokens that are still in the list of active formatting
/// elements, are the attributes of their own tags.
/// </summary>
public sealed class FormattingElementTokenTests
{
    [Fact]
    public void ClosedFormattingElements_DoNotShareAttributes()
    {
        var document = HtmlDocumentParser.ParseDocument("<p><a href=1 class=x>1</a><b id=b1 title=t>2</b><a href=2>3</a><i lang=fr>4</i><a href=3 class=y data-a=1 data-b=2>5</a><span id=s>6</span></p>");

        Assert.Equal("<p><a href=\"1\" class=\"x\">1</a><b id=\"b1\" title=\"t\">2</b><a href=\"2\">3</a><i lang=\"fr\">4</i><a href=\"3\" class=\"y\" data-a=\"1\" data-b=\"2\">5</a><span id=\"s\">6</span></p>", document.Body!.InnerHtml);
    }

    [Fact]
    public void ReconstructedFormattingElements_KeepTheirAttributes()
    {
        // The <b> is reconstructed in the next paragraph from its token, after other formatting elements were closed
        var document = HtmlDocumentParser.ParseDocument("<p><b class=bold><a href=1>1</a><i lang=fr>2</i><p>3<a href=2 class=z>4</a>5");

        Assert.Equal("<p><b class=\"bold\"><a href=\"1\">1</a><i lang=\"fr\">2</i></b></p><p><b class=\"bold\">3<a href=\"2\" class=\"z\">4</a>5</b></p>", document.Body!.InnerHtml);
    }

    [Fact]
    public void NestedAnchor_ClosesThePreviousOne()
    {
        var document = HtmlDocumentParser.ParseDocument("<a href=1>1<a href=2 class=c>2</a><a href=3>3</a>");

        Assert.Equal("<a href=\"1\">1</a><a href=\"2\" class=\"c\">2</a><a href=\"3\">3</a>", document.Body!.InnerHtml);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(40)]
    public void ManyFormattingElements_KeepThreeEqualOnes(int otherCount)
    {
        // The elements are equal when they have the same attributes, in any order. Only the last three equal ones are reconstructed.
        var others = string.Concat(Enumerable.Range(0, otherCount).Select(i => $"<font size=\"{i.ToString(CultureInfo.InvariantCulture)}\">"));
        var othersEnd = string.Concat(Enumerable.Repeat("</font>", otherCount));
        var document = HtmlDocumentParser.ParseDocument($"<p>{others}<b id=x class=y><b class=y id=x><b id=x class=y><b class=y id=x><b id=x><p>1");

        Assert.Equal($"<p>{others}<b id=\"x\" class=\"y\"><b class=\"y\" id=\"x\"><b id=\"x\" class=\"y\"><b id=\"x\">1</b></b></b></b>{othersEnd}</p>".Replace("<b id=\"x\" class=\"y\"><b class=\"y\" id=\"x\"><b id=\"x\" class=\"y\">", "<b class=\"y\" id=\"x\"><b id=\"x\" class=\"y\"><b class=\"y\" id=\"x\">", StringComparison.Ordinal), document.Body!.LastElementChild!.OuterHtml);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(40)]
    public void ManyFormattingElements_MarkersHideTheElementsBeforeThem(int count)
    {
        // The end tags in the cell do not close the elements before the table
        var open = string.Concat(Enumerable.Repeat("<i><b>", count));
        var document = HtmlDocumentParser.ParseDocument($"{open}<table><td><b>1</b></b></i>2</table></b>3");

        var cell = document.QuerySelector("td")!;
        Assert.Equal("<b>1</b>2", cell.InnerHtml);
        var parent = cell.Closest("table")!.ParentElement!;
        Assert.Equal("b", parent.LocalName);
        Assert.Equal("3", parent.NextSibling!.TextContent);
    }
}
