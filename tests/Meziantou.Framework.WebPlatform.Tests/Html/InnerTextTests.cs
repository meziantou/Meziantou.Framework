using Meziantou.Framework.WebPlatform.Animations;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

public sealed class InnerTextTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();

    public void Dispose() => _contexts.Dispose();

    private string GetInnerText(string html)
    {
        var context = _contexts.Create(new BrowsingContextOptions());
        var document = context.Navigate(_ => html);
        return ((HtmlElement)document.QuerySelector("#target")!).InnerText;
    }

    [Theory]
    [InlineData("<div id=target>  a   b  </div>", "a b")]
    [InlineData("<div id=target>a<div>b</div>c</div>", "a\nb\nc")]
    [InlineData("<div id=target>a<p>b</p>c</div>", "a\n\nb\n\nc")]
    [InlineData("<div id=target>a<br>b</div>", "a\nb")]
    [InlineData("<div id=target>a<span style='display:none'>b</span>c</div>", "ac")]
    [InlineData("<div id=target style='white-space:pre'>  a\n  b</div>", "  a\n  b")]
    [InlineData("<div id=target style='text-transform:uppercase'>abc</div>", "ABC")]
    [InlineData("<div id=target style='text-transform:capitalize'>foo_bar baz-qux</div>", "Foo_bar Baz-Qux")]
    [InlineData("<div>a<span id=target style='text-transform:capitalize'>b c</span></div>", "b C")]
    [InlineData("<div>a <span id=target style='text-transform:capitalize'>b c</span></div>", "B C")]
    [InlineData("<div><i>a</i><b><span id=target style='text-transform:capitalize'>b</span></b></div>", "b")]
    [InlineData("<table id=target><tr><td>a<td>b<tr><td>c<td>d</table>", "a\tb\nc\td")]
    [InlineData("<div id=target><select><option>a<option>b</select></div>", "a\nb")]
    [InlineData("<div id=target><details><summary>a</summary>b</details></div>", "a")]
    [InlineData("<div id=target><details open>b</details></div>", "b")]
    public void InnerText_RenderedText(string html, string expected) => Assert.Equal(expected, GetInnerText(html));

    // The last row of the table and the last cell of each row are found once, not for each row and cell
    [Fact(DisableParallelization = true)]
    public void InnerText_LargeTable_InLinearTime()
    {
        const int Rows = 60_000;
        const int Cells = 20_000;
        var html = "<table id=target><tr>" + string.Concat(Enumerable.Repeat("<td>a", Cells)) + "<tbody>" + string.Concat(Enumerable.Repeat("<tr><td>b", Rows)) + "</table>";
        var text = CpuTimeBudget.Run("Getting the text of a large table", TimeSpan.FromSeconds(30), () => GetInnerText(html));
        Assert.Equal(string.Join('\t', Enumerable.Repeat("a", Cells)) + "\n" + string.Join('\n', Enumerable.Repeat("b", Rows)), text);
    }

    [Theory]
    [InlineData("<div id=target style='width:0'>abc def</div>", "ABC def")]
    [InlineData("<div id=target style='width:0'>abc <b>def</b></div>", "ABC def")]
    [InlineData("<div id=target>abc <b>def</b> ghi</div>", "ABC DEF GHI")]
    public void InnerText_FirstLine_UsesTheLineBreaksOfTheLayout(string html, string expected) => Assert.Equal(expected, GetInnerText("<style>#target::first-line { text-transform: uppercase }</style>" + html));

    [Theory]
    [InlineData("<style>#target::first-line { text-transform: uppercase }</style><div id=target>abc def</div>", "ABC DEF")]
    [InlineData("<style>#target::first-letter { text-transform: uppercase }</style><div id=target>abc def</div>", "Abc def")]
    [InlineData("<style>.a::first-line { text-transform: uppercase }</style><div id=target class=a>abc<br>def</div>", "ABC\ndef")]
    [InlineData("<style>p::first-line { text-transform: uppercase }</style><div id=target>abc<p>def<br>ghi</p></div>", "abc\n\nDEF\nghi")]
    [InlineData("<style>*::first-letter { text-transform: uppercase }</style><div id=target>abc<p>def</p></div>", "Abc\n\nDef")]
    [InlineData("<style>div::first-line { text-transform: uppercase } div::first-letter { text-transform: lowercase }</style><div id=target>abc def</div>", "aBC DEF")]
    [InlineData("<style>#target::first-line { text-transform: none }</style><div id=target style='text-transform:uppercase'>abc</div>", "abc")]
    [InlineData("<style>p::first-line { text-transform: uppercase }</style><div id=target>abc def</div>", "abc def")]
    public void InnerText_FirstLineAndFirstLetter(string html, string expected) => Assert.Equal(expected, GetInnerText(html));

    [Fact]
    public void InnerText_FirstLineRuleAddedAfterInnerText()
    {
        var context = _contexts.Create(new BrowsingContextOptions());
        var document = context.Navigate(_ => "<div id=target>abc def</div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        Assert.Equal("abc def", target.InnerText);

        var style = document.CreateElement("style");
        style.TextContent = "#target::first-line { text-transform: uppercase } #target::first-letter { text-transform: lowercase }";
        document.Head!.AppendChild(style);
        Assert.Equal("aBC DEF", target.InnerText);

        style.Remove();
        Assert.Equal("abc def", target.InnerText);
    }

    [Fact]
    public void InnerText_FirstLineAnimation()
    {
        var context = _contexts.Create(new BrowsingContextOptions());
        var document = context.Navigate(_ => "<div id=target>abc def</div>");
        var target = (HtmlElement)document.GetElementById("target")!;
        Assert.Equal("abc def", target.InnerText);

        Keyframe[] keyframes = [new Keyframe { Properties = { ["text-transform"] = "uppercase" } }, new Keyframe { Properties = { ["text-transform"] = "uppercase" } }];
        var animation = target.Animate(keyframes, new KeyframeAnimationOptions { Duration = 100_000, PseudoElement = "::first-line" });
        Assert.Equal("ABC DEF", target.InnerText);

        animation.Cancel();
        Assert.Equal("abc def", target.InnerText);
    }

    [Theory]
    [InlineData("<div id=host><template shadowrootmode=open><style>p::first-line { text-transform: uppercase }</style><p id=target>abc def</p></template></div>", "ABC DEF")]
    [InlineData("<div id=host><template shadowrootmode=open><style>p::first-letter { text-transform: uppercase }</style><div id=target>abc<p>def</p></div></template></div>", "abc\n\nDef")]
    [InlineData("<div id=host><template shadowrootmode=open><style>:host::first-line { text-transform: uppercase }</style><slot></slot></template>abc def</div>", "ABC DEF")]
    [InlineData("<style>p::first-line { text-transform: uppercase }</style><div id=host><template shadowrootmode=open><p id=target>abc def</p></template></div>", "abc def")]
    public void InnerText_FirstLine_ShadowTree(string html, string expected)
    {
        var context = _contexts.Create(new BrowsingContextOptions());
        var document = context.Navigate(_ => html);
        var host = (HtmlElement)document.GetElementById("host")!;
        var target = (HtmlElement?)host.ShadowRoot!.GetElementById("target") ?? host;
        Assert.Equal(expected, target.InnerText);
    }

    [Fact]
    public void InnerText_NotRendered_ReturnsTextContent()
    {
        var document = new HtmlDocumentParser().Parse("<div id=target>  a <p>b</p></div>");
        Assert.Equal("  a b", ((HtmlElement)document.QuerySelector("#target")!).InnerText);
    }
}
