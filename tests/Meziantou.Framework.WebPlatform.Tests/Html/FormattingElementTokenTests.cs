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
}
