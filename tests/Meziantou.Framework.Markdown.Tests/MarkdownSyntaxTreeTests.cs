using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Markdown.Parsing;
using Meziantou.Xunit;

namespace Meziantou.Framework.Markdown.Tests;

public sealed class MarkdownSyntaxTreeTests
{
    [Fact]
    public void ReadmeExample_Overview()
    {
        #region MarkdownSyntaxTree_Overview
        var text = """
            > A quote with *emphasis*
            > on two lines
            """;
        var tree = MarkdownSyntaxTree.ParseText(text);

        // Every character is in the tree: the markers of the quote on its second line are trivia
        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal("<blockquote>\n<p>A quote with <em>emphasis</em>\non two lines</p>\n</blockquote>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void ReadmeExample_Editing()
    {
        #region MarkdownSyntaxTree_Editing
        var root = MarkdownSyntaxTree.ParseText("> - first\n>   item\n> - second\n").GetRoot();
        var first = root.DescendantTokens().First(token => token.Text == "first");

        // The new token takes the trivia of the one it replaces
        var replacement = MarkdownSyntaxTree.ParseText("updated").GetRoot().DescendantTokens().First().WithTriviaFrom(first);
        var updated = root.ReplaceToken(first, replacement);

        // The markers of the quote and the indentation of the list item are where they were
        Assert.Equal("> - updated\n>   item\n> - second\n", updated.ToFullString());
        #endregion
    }

    [Fact]
    public void ReadmeExample_GitHubFlavored()
    {
        #region MarkdownSyntaxTree_GitHubFlavored
        var text = """
            | Task       | Done |
            | ---------- | :--: |
            | ~~Draft~~  | yes  |

            - [x] Read www.example.com
            """;
        var tree = MarkdownSyntaxTree.ParseText(text, MarkdownParseOptions.GitHubFlavored);

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal("""
            <table>
            <thead>
            <tr>
            <th>Task</th>
            <th align="center">Done</th>
            </tr>
            </thead>
            <tbody>
            <tr>
            <td><del>Draft</del></td>
            <td align="center">yes</td>
            </tr>
            </tbody>
            </table>
            <ul>
            <li><input checked="" disabled="" type="checkbox"> Read <a href="http://www.example.com">www.example.com</a></li>
            </ul>

            """.ReplaceLineEndings("\n"), MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void ReadmeExample_Extensions()
    {
        #region MarkdownSyntaxTree_Extensions
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Strikethrough };
        var tree = MarkdownSyntaxTree.ParseText("~~old~~ www.example.com", options);

        // Strikethrough only: the address is text
        Assert.Equal("<p><del>old</del> www.example.com</p>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void DocumentationExample_Tables()
    {
        #region MarkdownSyntaxTree_Tables
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Tables };
        var tree = MarkdownSyntaxTree.ParseText("| Fruit | Price |\n| :---- | ----: |\n| Apple | 1 |\n| Pear |\n", options);
        var table = Assert.IsType<MarkdownTableSyntax>(tree.GetRoot().Blocks.Single());

        Assert.Equal([MarkdownTableAlignment.Left, MarkdownTableAlignment.Right], table.Alignments);
        Assert.Equal("Fruit", table.HeaderRow!.Cells[0].GetPlainText());
        Assert.Equal(["Apple", "1"], table.Rows[0].Cells.Select(cell => cell.GetPlainText()));

        // The row with fewer cells than the header gets empty cells
        Assert.Equal("<table>\n<thead>\n<tr>\n<th align=\"left\">Fruit</th>\n<th align=\"right\">Price</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td align=\"left\">Apple</td>\n<td align=\"right\">1</td>\n</tr>\n<tr>\n<td align=\"left\">Pear</td>\n<td align=\"right\"></td>\n</tr>\n</tbody>\n</table>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void DocumentationExample_Strikethrough()
    {
        #region MarkdownSyntaxTree_Strikethrough
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Strikethrough };
        var tree = MarkdownSyntaxTree.ParseText("The meeting is ~~Monday~~ Tuesday.\n", options);

        var strikethrough = tree.GetRoot().DescendantNodes().OfType<MarkdownStrikethroughSyntax>().Single();
        Assert.Equal("Monday", strikethrough.GetPlainText());
        Assert.Equal("<p>The meeting is <del>Monday</del> Tuesday.</p>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void DocumentationExample_TaskLists()
    {
        #region MarkdownSyntaxTree_TaskLists
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.TaskLists };
        var tree = MarkdownSyntaxTree.ParseText("- [x] Write the draft\n- [ ] Review it\n", options);

        var items = tree.GetRoot().DescendantNodes().OfType<MarkdownListItemSyntax>().ToList();
        Assert.True(items[0].IsTask);
        Assert.True(items[0].IsChecked);
        Assert.False(items[1].IsChecked);
        Assert.Equal("<ul>\n<li><input checked=\"\" disabled=\"\" type=\"checkbox\"> Write the draft</li>\n<li><input disabled=\"\" type=\"checkbox\"> Review it</li>\n</ul>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void DocumentationExample_Autolinks()
    {
        #region MarkdownSyntaxTree_Autolinks
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Autolinks };
        var tree = MarkdownSyntaxTree.ParseText("See www.example.com, https://example.com/docs or contact@example.com.\n", options);

        var links = tree.GetRoot().DescendantNodes().OfType<MarkdownAutolinkSyntax>().ToList();
        Assert.Equal(["http://www.example.com", "https://example.com/docs", "mailto:contact@example.com"], links.Select(link => link.Destination));
        Assert.Equal("<p>See <a href=\"http://www.example.com\">www.example.com</a>, <a href=\"https://example.com/docs\">https://example.com/docs</a> or <a href=\"mailto:contact@example.com\">contact@example.com</a>.</p>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    // A backslash escape or hard line break ends an extended autolink as whitespace does, and stays an escape: cmark-gfm takes
    // the backslash into the link, so the escaped < would start raw HTML
    [Theory]
    [InlineData("https://a\\<b>", "<p><a href=\"https://a\">https://a</a>&lt;b&gt;</p>\n")]
    [InlineData("https://foo.bar.baz/test?q=hel\\<img src=x onerror=x\\>", "<p><a href=\"https://foo.bar.baz/test?q=hel\">https://foo.bar.baz/test?q=hel</a>&lt;img src=x onerror=x&gt;</p>\n")]
    [InlineData("www.example.com/a\\<b>", "<p><a href=\"http://www.example.com/a\">www.example.com/a</a>&lt;b&gt;</p>\n")]
    [InlineData("https://example.com/a.\\*b\\*", "<p><a href=\"https://example.com/a\">https://example.com/a</a>.*b*</p>\n")]
    [InlineData("https://example.com/a\\\\b", "<p><a href=\"https://example.com/a\">https://example.com/a</a>\\b</p>\n")]
    [InlineData("https://example.com/a\\\nb", "<p><a href=\"https://example.com/a\">https://example.com/a</a><br />\nb</p>\n")]
    [InlineData("https://example.com/a\\b", "<p><a href=\"https://example.com/a%5Cb\">https://example.com/a\\b</a></p>\n")]
    [InlineData("https://example.com/a\\", "<p><a href=\"https://example.com/a%5C\">https://example.com/a\\</a></p>\n")]
    public void ExtendedAutolink_EndsAtBackslashEscape(string markdown, string expectedHtml)
    {
        var tree = MarkdownSyntaxTree.ParseText(markdown, MarkdownParseOptions.GitHubFlavored);

        Assert.Equal(expectedHtml, AllHtmlRenderers.ToHtml(tree));
        Assert.Empty(tree.GetRoot().DescendantNodes().OfType<MarkdownRawHtmlSyntax>());
    }

    // As cmark-gfm, the scheme of an extended URL autolink is all the letters before the colon, even when the w that can start
    // a www. link is read on its own, at the start of the text or after another node
    [Theory]
    [InlineData("whttps://a.b/x", "<p>whttps://a.b/x</p>\n")]
    [InlineData("*a*whttps://a.b/x", "<p><em>a</em>whttps://a.b/x</p>\n")]
    [InlineData("wwhttp://a.b", "<p>wwhttp://a.b</p>\n")]
    [InlineData("a:wftp://a.b", "<p>a:wftp://a.b</p>\n")]
    [InlineData("whttps://a.b/x`<img src=x onerror=alert(1)>`", "<p>whttps://a.b/x<code>&lt;img src=x onerror=alert(1)&gt;</code></p>\n")]
    [InlineData("see https://a.b", "<p>see <a href=\"https://a.b\">https://a.b</a></p>\n")]
    [InlineData("*a*https://a.b", "<p><em>a</em><a href=\"https://a.b\">https://a.b</a></p>\n")]
    [InlineData("1ftp://a.b", "<p>1<a href=\"ftp://a.b\">ftp://a.b</a></p>\n")]
    [InlineData("w HTTPS://a.b", "<p>w <a href=\"HTTPS://a.b\">HTTPS://a.b</a></p>\n")]
    public void ExtendedAutolink_SchemeIsAllTheLettersBeforeTheColon(string markdown, string expectedHtml)
    {
        var tree = MarkdownSyntaxTree.ParseText(markdown, MarkdownParseOptions.GitHubFlavored);

        Assert.Equal(expectedHtml, AllHtmlRenderers.ToHtml(tree));
        Assert.Empty(tree.GetRoot().DescendantNodes().OfType<MarkdownRawHtmlSyntax>());
    }

    [Fact]
    public void DocumentationExample_TagFilter()
    {
        #region MarkdownHtmlRenderer_TagFilter
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.TagFilter };
        var tree = MarkdownSyntaxTree.ParseText("<script>alert(1)</script>\n\nSome <b>bold</b> text\n", options);

        // The < of the filtered tags is escaped, the other tags are written as they are
        Assert.Equal("&lt;script>alert(1)&lt;/script>\n<p>Some <b>bold</b> text</p>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void TagFilterIsNotASanitizer()
    {
        #region MarkdownHtmlRenderer_TagFilterBypass
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.TagFilter };
        var tree = MarkdownSyntaxTree.ParseText("<div>\n<script/src=https://example.com/x.js></script>\n</div>\n", options);

        // As in GitHub, a / after the name is not filtered: browsers read <script/src=...> as a script
        Assert.Equal("<div>\n<script/src=https://example.com/x.js>&lt;/script>\n</div>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void DocumentationExample_EmphasisExtras()
    {
        #region MarkdownSyntaxTree_EmphasisExtras
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.EmphasisExtras };
        var tree = MarkdownSyntaxTree.ParseText("H~2~O, 2^10^, ++added++, ==marked== and ~~removed~~\n", options);

        var styles = tree.GetRoot().DescendantNodes().OfType<MarkdownEmphasisExtraSyntax>().Select(node => node.Style);
        Assert.Equal([MarkdownEmphasisExtraStyle.Subscript, MarkdownEmphasisExtraStyle.Superscript, MarkdownEmphasisExtraStyle.Inserted, MarkdownEmphasisExtraStyle.Marked], styles);
        Assert.Equal("<p>H<sub>2</sub>O, 2<sup>10</sup>, <ins>added</ins>, <mark>marked</mark> and <del>removed</del></p>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void DocumentationExample_HardLineBreaks()
    {
        #region MarkdownSyntaxTree_HardLineBreaks
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.HardLineBreaks };
        var tree = MarkdownSyntaxTree.ParseText("Roses are red,\nViolets are blue.\n", options);

        Assert.Equal("<p>Roses are red,<br />\nViolets are blue.</p>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void DocumentationExample_YamlFrontMatter()
    {
        #region MarkdownSyntaxTree_YamlFrontMatter
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.YamlFrontMatter };
        var tree = MarkdownSyntaxTree.ParseText("---\ntitle: Hello\ntags: [a, b]\n---\n# Hello\n", options);

        var frontMatter = Assert.IsType<MarkdownFrontMatterSyntax>(tree.GetRoot().Blocks[0]);
        Assert.Equal("title: Hello\ntags: [a, b]\n", frontMatter.Yaml);

        // The renderer does not write the front matter
        Assert.Equal("<h1>Hello</h1>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    private static string ToMathML(string markdown, MarkdownMathRendering rendering = MarkdownMathRendering.MathML, MarkdownExtensions extensions = MarkdownExtensions.Mathematics)
        => AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(markdown, new MarkdownParseOptions { Extensions = extensions }), new MarkdownHtmlRendererOptions { MathRendering = rendering });

    // The content of <math>, checked to be well-formed and the same in both modes
    private static void AssertMathML(string expected, string math)
    {
        var html = ToMathML("$$\n" + math + "\n$$\n");
        Assert.Equal("<math class=\"math\" display=\"block\">" + expected + "</math>\n", html);
        _ = System.Xml.Linq.XElement.Parse(html);
        if (!html.Contains("<merror>", StringComparison.Ordinal))
        {
            Assert.Equal(html, ToMathML("$$\n" + math + "\n$$\n", MarkdownMathRendering.MathMLStrict));
        }
    }

    [Theory]
    [InlineData("x", "<mi>x</mi>")]
    [InlineData("12.5", "<mn>12.5</mn>")]
    [InlineData("1.", "<mn>1</mn><mi mathvariant=\"normal\">.</mi>")]
    [InlineData("a<b", "<mi>a</mi><mo>&lt;</mo><mi>b</mi>")]
    [InlineData("x^2", "<msup><mi>x</mi><mn>2</mn></msup>")]
    [InlineData("x^23", "<msup><mi>x</mi><mn>2</mn></msup><mn>3</mn>")]
    [InlineData("x_i^2", "<msubsup><mi>x</mi><mi>i</mi><mn>2</mn></msubsup>")]
    [InlineData("x^2_i", "<msubsup><mi>x</mi><mi>i</mi><mn>2</mn></msubsup>")]
    [InlineData("{}^2", "<msup><mrow></mrow><mn>2</mn></msup>")]
    [InlineData("\\frac12", "<mfrac><mn>1</mn><mn>2</mn></mfrac>")]
    [InlineData("\\frac{a b}{c}", "<mfrac><mrow><mi>a</mi><mi>b</mi></mrow><mi>c</mi></mfrac>")]
    [InlineData("\\dfrac ab", "<mstyle displaystyle=\"true\" scriptlevel=\"0\"><mfrac><mi>a</mi><mi>b</mi></mfrac></mstyle>")]
    [InlineData("{a \\over b}", "<mfrac><mi>a</mi><mi>b</mi></mfrac>")]
    [InlineData("\\sqrt x", "<msqrt><mi>x</mi></msqrt>")]
    [InlineData("\\sqrt[3]{x}", "<mroot><mi>x</mi><mn>3</mn></mroot>")]
    [InlineData("a % comment\nb", "<mi>a</mi><mi>b</mi>")]
    [InlineData("\\%", "<mi mathvariant=\"normal\">%</mi>")]
    public void MathML(string math, string expected) => AssertMathML(expected, math);

    [Theory]
    [InlineData("\\alpha", "<mi>\u03B1</mi>")]
    [InlineData("\\Gamma", "<mi mathvariant=\"normal\">\u0393</mi>")]
    [InlineData("a \\le b", "<mi>a</mi><mo>\u2264</mo><mi>b</mi>")]
    [InlineData("\\sum_i^n", "<munderover><mo movablelimits=\"true\">\u2211</mo><mi>i</mi><mi>n</mi></munderover>")]
    [InlineData("\\int_0^1", "<msubsup><mo>\u222B</mo><mn>0</mn><mn>1</mn></msubsup>")]
    [InlineData("\\sin x", "<mi>sin</mi><mspace width=\"0.1667em\"></mspace><mi>x</mi>")]
    [InlineData("\\left( x \\right]", "<mrow><mo form=\"prefix\" stretchy=\"true\">(</mo><mi>x</mi><mo form=\"postfix\" stretchy=\"true\">]</mo></mrow>")]
    [InlineData("\\left. x \\right|", "<mrow><mo form=\"prefix\" stretchy=\"true\"></mo><mi>x</mi><mo form=\"postfix\" stretchy=\"true\">|</mo></mrow>")]
    [InlineData("\\hat x", "<mover accent=\"true\"><mi>x</mi><mo stretchy=\"false\">^</mo></mover>")]
    [InlineData("\\underline{x}", "<munder accentunder=\"true\"><mi>x</mi><mo stretchy=\"true\">_</mo></munder>")]
    [InlineData("\\mathbb{R}", "<mi>\u211D</mi>")]
    [InlineData("\\mathcal{B}", "<mi>\u212C</mi>")]
    [InlineData("\\mathrm{d}", "<mi mathvariant=\"normal\">d</mi>")]
    [InlineData("\\mathbf{x1}", "<mrow><mi>\uD835\uDC31</mi><mn>\uD835\uDFCF</mn></mrow>")]
    [InlineData("\\mathit{h}", "<mi>\u210E</mi>")]
    [InlineData("{\\rm a} b", "<mi mathvariant=\"normal\">a</mi><mi>b</mi>")]
    [InlineData("\\not=", "<mo>\u2260</mo>")]
    [InlineData("\\not\\subset", "<mo>\u2284</mo>")]
    [InlineData("\\overset{!}{=}", "<mover><mo>=</mo><mo>!</mo></mover>")]
    [InlineData("\\operatorname{sn} x", "<mo lspace=\"0\" rspace=\"0\">sn</mo><mspace width=\"0.1667em\"></mspace><mi>x</mi>")]
    [InlineData("\\text{if } x", "<mtext>if\u00A0</mtext><mi>x</mi>")]
    [InlineData("\\text{a $x^2$ b}", "<mrow><mtext>a\u00A0</mtext><mrow><msup><mi>x</mi><mn>2</mn></msup></mrow><mtext>\u00A0b</mtext></mrow>")]
    [InlineData("\\text{\\'e<}", "<mtext>e\u0301&lt;</mtext>")]
    [InlineData("\\text{\\'{e}}", "<mtext>e\u0301</mtext>")]
    public void MathML_Commands(string math, string expected) => AssertMathML(expected, math);

    [Fact]
    public void MathML_Limits()
    {
        AssertMathML("<munder><mo movablelimits=\"false\">\u222B</mo><mi>i</mi></munder>", "\\int\\limits_i");
        AssertMathML("<munder><mo movablelimits=\"false\">\u2211</mo><mi>i</mi></munder>", "\\sum\\limits\\limits_i");
        AssertMathML("<munder><mo movablelimits=\"false\">\u2211</mo><mi>i</mi></munder>", "\\sum\\limits\\nolimits\\limits_i");
        AssertMathML("<msub><mo movablelimits=\"true\">\u2211</mo><mi>i</mi></msub>", "\\sum\\nolimits_i");
    }

    [Theory]
    [InlineData("\\begin{matrix} a & b \\\\ c & d \\end{matrix}", "<mtable><mtr><mtd><mi>a</mi></mtd><mtd><mi>b</mi></mtd></mtr><mtr><mtd><mi>c</mi></mtd><mtd><mi>d</mi></mtd></mtr></mtable>")]
    [InlineData("\\begin{pmatrix} a \\\\ \\end{pmatrix}", "<mrow><mo form=\"prefix\" stretchy=\"true\">(</mo><mtable><mtr><mtd><mi>a</mi></mtd></mtr></mtable><mo form=\"postfix\" stretchy=\"true\">)</mo></mrow>")]
    [InlineData("\\begin{matrix*}[r] a \\end{matrix*}", "<mtable><mtr><mtd style=\"text-align:right;text-align:-webkit-right;\"><mi>a</mi></mtd></mtr></mtable>")]
    [InlineData("\\begin{cases} a & b \\end{cases}", "<mrow><mo form=\"prefix\" stretchy=\"true\">{</mo><mtable><mtr><mtd style=\"text-align:left;\"><mi>a</mi></mtd><mtd style=\"text-align:left;\"><mi>b</mi></mtd></mtr></mtable><mo form=\"postfix\" stretchy=\"true\"></mo></mrow>")]
    [InlineData("\\begin{aligned} a &= b \\end{aligned}", "<mtable displaystyle=\"true\"><mtr><mtd style=\"text-align:right;text-align:-webkit-right;padding-right:0;\"><mi>a</mi></mtd><mtd style=\"text-align:left;padding-left:0;\"><mo>=</mo><mi>b</mi></mtd></mtr></mtable>")]
    [InlineData("\\begin{array}{l|r} \\hline a & b \\\\ \\hline \\end{array}", "<mtable><mtr><mtd style=\"text-align:left;border-right:0.06em solid;border-top:0.06em solid;border-bottom:0.06em solid;\"><mi>a</mi></mtd><mtd style=\"text-align:right;text-align:-webkit-right;border-top:0.06em solid;border-bottom:0.06em solid;\"><mi>b</mi></mtd></mtr></mtable>")]
    [InlineData("\\begin{matrix} a \\\\[1em] b \\end{matrix}", "<mtable><mtr><mtd style=\"padding-bottom:1em;\"><mi>a</mi></mtd></mtr><mtr><mtd><mi>b</mi></mtd></mtr></mtable>")]
    [InlineData("\\begin{matrix} a \\\\[500em] b \\end{matrix}", "<mtable><mtr><mtd style=\"padding-bottom:100em;\"><mi>a</mi></mtd></mtr><mtr><mtd><mi>b</mi></mtd></mtr></mtable>")]
    [InlineData("\\begin{smallmatrix} a \\end{smallmatrix}", "<mstyle scriptlevel=\"1\"><mtable><mtr><mtd><mi>a</mi></mtd></mtr></mtable></mstyle>")]
    [InlineData("a \\\\ b", "<mtable displaystyle=\"true\"><mtr><mtd style=\"text-align:left;\"><mi>a</mi></mtd></mtr><mtr><mtd style=\"text-align:left;\"><mi>b</mi></mtd></mtr></mtable>")]
    [InlineData("\\substack{a \\\\ b}", "<mtable><mtr><mtd style=\"padding:0;\"><mi>a</mi></mtd></mtr><mtr><mtd style=\"padding:0;\"><mi>b</mi></mtd></mtr></mtable>")]
    [InlineData("\\begin{alignat}{2} a & b \\end{alignat}", "<mtable displaystyle=\"true\"><mtr><mtd style=\"text-align:right;text-align:-webkit-right;padding-right:0;\"><mi>a</mi></mtd><mtd style=\"text-align:left;padding-left:0;\"><mi>b</mi></mtd></mtr></mtable>")]
    public void MathML_Environments(string math, string expected) => AssertMathML(expected, math);

    [Theory]
    [InlineData("a\\,b", "<mi>a</mi><mspace width=\"0.1667em\"></mspace><mi>b</mi>")]
    [InlineData("a\\quad b", "<mi>a</mi><mspace width=\"1em\"></mspace><mi>b</mi>")]
    [InlineData("\\kern 18mu", "<mspace width=\"1em\"></mspace>")]
    [InlineData("\\hspace{-1em}", "<mspace width=\"-1em\"></mspace>")]
    [InlineData("\\hspace*{500em}", "<mspace width=\"100em\"></mspace>")]
    [InlineData("\\phantom x", "<mphantom><mi>x</mi></mphantom>")]
    [InlineData("\\hphantom x", "<mpadded height=\"0\" depth=\"0\"><mphantom><mi>x</mi></mphantom></mpadded>")]
    [InlineData("\\smash[b]{x}", "<mpadded depth=\"0\"><mi>x</mi></mpadded>")]
    [InlineData("\\raise 1em x", "<mpadded voffset=\"1em\"><mi>x</mi></mpadded>")]
    [InlineData("\\rule{1em}{2em}", "<mspace width=\"1em\" height=\"2em\" style=\"background:currentcolor;\"></mspace>")]
    [InlineData("\\boxed{x}", "<mrow style=\"border:0.06em solid;padding:0.3em;\"><mi>x</mi></mrow>")]
    [InlineData("\\textcolor{red}{x}", "<mstyle mathcolor=\"red\"><mi>x</mi></mstyle>")]
    [InlineData("\\color{#0F0} x", "<mstyle mathcolor=\"#0F0\"><mi>x</mi></mstyle>")]
    [InlineData("\\color{FF0000} x", "<mstyle mathcolor=\"#FF0000\"><mi>x</mi></mstyle>")]
    [InlineData("{\\color{blue} x} y", "<mstyle mathcolor=\"blue\"><mi>x</mi></mstyle><mi>y</mi>")]
    [InlineData("\\displaystyle x \\textstyle y", "<mstyle displaystyle=\"true\" scriptlevel=\"0\"><mi>x</mi></mstyle><mstyle displaystyle=\"false\" scriptlevel=\"0\"><mi>y</mi></mstyle>")]
    [InlineData("\\Huge x", "<mstyle mathsize=\"2.488em\"><mi>x</mi></mstyle>")]
    [InlineData("\\bra{x}", "<mrow><mo form=\"prefix\" stretchy=\"false\">\u27E8</mo><mi>x</mi><mo form=\"postfix\" stretchy=\"false\">|</mo></mrow>")]
    [InlineData("x \\tag{1}", "<mi>x</mi><mrow><mspace width=\"2em\"></mspace><mtext>(</mtext><mtext>1</mtext><mtext>)</mtext></mrow>")]
    [InlineData("\\genfrac(]{0pt}{}{a}{b}", "<mrow><mo form=\"prefix\">(</mo><mfrac linethickness=\"0em\"><mi>a</mi><mi>b</mi></mfrac><mo form=\"postfix\">]</mo></mrow>")]
    [InlineData("{a \\above 1em b}", "<mfrac linethickness=\"1em\"><mi>a</mi><mi>b</mi></mfrac>")]
    [InlineData("{a \\overwithdelims () b}", "<mrow><mo form=\"prefix\">(</mo><mfrac><mi>a</mi><mi>b</mi></mfrac><mo form=\"postfix\">)</mo></mrow>")]
    [InlineData("\\overunderset{a}{b}{c}", "<munderover><mi>c</mi><mi>b</mi><mi>a</mi></munderover>")]
    [InlineData("\\prescript{a}{b}{c}", "<mmultiscripts><mi>c</mi><mprescripts></mprescripts><mi>b</mi><mi>a</mi></mmultiscripts>")]
    [InlineData("\\buildrel a \\over =", "<mover><mo>=</mo><mi>a</mi></mover>")]
    [InlineData("\\root 3 \\of x", "<mroot><mi>x</mi><mn>3</mn></mroot>")]
    [InlineData("\\char\"41", "<mi>A</mi>")]
    [InlineData("\\char'101", "<mi>A</mi>")]
    [InlineData("\\char65", "<mi>A</mi>")]
    [InlineData("\\unicode{x41}", "<mi>A</mi>")]
    [InlineData("A\u00B2\u207A\u00B3", "<msup><mi>A</mi><mrow><mn>2</mn><mo>+</mo><mn>3</mn></mrow></msup>")]
    [InlineData("x\u2081", "<msub><mi>x</mi><mn>1</mn></msub>")]
    [InlineData("\\mathchoice{a}{b}{c}{d}", "<mi>a</mi>")]
    [InlineData("\\begingroup a \\endgroup", "<mrow><mi>a</mi></mrow>")]
    [InlineData("a \\notag", "<mi>a</mi><mrow></mrow>")]
    [InlineData("\\cfrac{a}{b}", "<mstyle displaystyle=\"true\" scriptlevel=\"0\"><mfrac><mi>a</mi><mi>b</mi></mfrac></mstyle>")]
    public void MathML_Layout(string math, string expected) => AssertMathML(expected, math);

    [Theory]
    [InlineData("\\newcommand{\\a}{x} \\a", "<mi>x</mi>")]
    [InlineData("\\newcommand\\a{x}\\a\\a", "<mi>x</mi><mi>x</mi>")]
    [InlineData("\\newcommand{\\half}[1]{\\frac{#1}{2}} \\half{x}", "<mfrac><mi>x</mi><mn>2</mn></mfrac>")]
    [InlineData("\\newcommand{\\p}[2][a]{#1#2} \\p{b} \\p[c]{d}", "<mi>a</mi><mi>b</mi><mi>c</mi><mi>d</mi>")]
    [InlineData("\\def\\s#1#2{#2#1} \\s ab", "<mi>b</mi><mi>a</mi>")]
    [InlineData("\\def\\a{x}{\\def\\a{y}\\a}\\a", "<mi>y</mi><mi>x</mi>")]
    [InlineData("\\let\\oldfrac\\frac \\renewcommand{\\frac}[2]{\\oldfrac{#2}{#1}} \\frac ab", "<mfrac><mi>b</mi><mi>a</mi></mfrac>")]
    [InlineData("\\def\\a{x}\\let\\b=\\a\\def\\a{y}\\b\\a", "<mi>x</mi><mi>y</mi>")]
    [InlineData("\\providecommand{\\alpha}{x}\\alpha", "<mi>\u03B1</mi>")]
    [InlineData("\\def\\a{x}\\providecommand{\\a}{y}\\a", "<mi>x</mi>")]
    [InlineData("\\DeclareMathOperator{\\sn}{sn} \\sn", "<mo lspace=\"0\" rspace=\"0\">sn</mo>")]
    [InlineData("\\def\\arraystretch{1.5} x", "<mi>x</mi>")]
    [InlineData("\\def\\a{\\def\\b##1{##1y}}\\a\\b x", "<mi>x</mi><mi>y</mi>")]
    public void MathML_Macros(string math, string expected) => AssertMathML(expected, math);

    // Macros that double their content are exponential: the number of expansions and the length are limited
    [Theory]
    [InlineData("\\def\\a{\\b\\b}\\def\\b{\\c\\c}\\def\\c{\\d\\d}\\def\\d{\\e\\e}\\def\\e{\\f\\f}\\def\\f{\\g\\g}\\def\\g{\\h\\h}\\def\\h{\\i\\i}\\def\\i{\\j\\j}\\def\\j{\\k\\k}\\def\\k{xx}\\a")]
    [InlineData("\\def\\a#1{\\a{#1#1}}\\a{x}")]
    [InlineData("\\def\\a#1{\\a{#1#1\\foooooooooooooooooooooooooooooo}}\\a{x}")]
    [InlineData("\\def\\a{\\a\\a}\\a")]
    public void MathML_MacroExpansionIsLimited(string math)
    {
        var html = ToMathML("$$\n" + math + "\n$$\n");
        Assert.Contains("<merror>", html);
        Assert.HasCountLessThan(1_000_000, html);
        var exception = Assert.Throws<MarkdownMathException>(() => ToMathML("$$\n" + math + "\n$$\n", MarkdownMathRendering.MathMLStrict));
        Assert.Contains("Too many macro expansions", exception.Message);
    }

    // A formula that stays just under the limits: 273 expansions to 61,984 characters, which write about 620 KB of MathML
    private static readonly string FormulaUnderTheMacroLimits = "$\\def\\a{" + new string('x', 240) + "}\\def\\b{" + string.Concat(Enumerable.Repeat("\\a", 16)) + "}\\def\\c{" + string.Concat(Enumerable.Repeat("\\b", 16)) + "}\\c$";

    [Fact]
    public void MathML_MacroExpansionIsLimitedPerDocument()
    {
        var formula = ToMathML(FormulaUnderTheMacroLimits);
        Assert.DoesNotContain("<merror>", formula);
        Assert.HasCountGreaterThan(600_000, formula);

        // The formulas of a document share the limits, also the formulas of the cells of a table
        var markdown = string.Join("\n\n", Enumerable.Repeat(FormulaUnderTheMacroLimits, 50)) + "\n\n| a |\n| - |\n| " + FormulaUnderTheMacroLimits + " |\n";
        var html = ToMathML(markdown, extensions: MarkdownExtensions.Mathematics | MarkdownExtensions.PipeTables);
        Assert.HasCountLessThan(2 * formula.Length, html);
        Assert.Equal(50, html.Split("<merror>").Length - 1);

        var exception = Assert.Throws<MarkdownMathException>(() => ToMathML(FormulaUnderTheMacroLimits + "\n\n" + FormulaUnderTheMacroLimits, MarkdownMathRendering.MathMLStrict));
        Assert.Contains("Too many macro expansions", exception.Message);
    }

    [Fact]
    public void MathML_MacroThatNestsItselfReachesTheNestingLimit()
    {
        const string Markdown = "$\\def\\a{{\\a}}\\a$";
        Assert.HasCountLessThan(20_000, ToMathML(Markdown));
        var exception = Assert.Throws<MarkdownMathException>(() => ToMathML(Markdown, MarkdownMathRendering.MathMLStrict));
        Assert.Contains("nested too deeply", exception.Message);
    }

    [Fact]
    public void MathML_MacrosOfAFormulaAreNotDefinedInTheNextOne()
        => Assert.Equal("<p><math class=\"math\"><mi>x</mi></math> <math class=\"math\"><merror><mtext>\\a</mtext></merror></math></p>\n", ToMathML("$\\def\\a{x}\\a$ $\\a$"));

    [Fact]
    public void MathML_RenderingWorksAfterAnException()
    {
        _ = Assert.Throws<MarkdownMathException>(() => ToMathML("$\\def\\a{\\foo}\\a$", MarkdownMathRendering.MathMLStrict));
        Assert.Equal("<p><math class=\"math\"><mi>x</mi></math></p>\n", ToMathML("$x$", MarkdownMathRendering.MathMLStrict));
    }

    [Fact]
    public void MathML_NodeRenderersWriteTheFormulaFirst()
    {
        var tree = MarkdownSyntaxTree.ParseText("$\\foo$", new MarkdownParseOptions { Extensions = MarkdownExtensions.Mathematics });
        var options = new MarkdownHtmlRendererOptions { MathRendering = MarkdownMathRendering.MathMLStrict, NodeRenderers = [new MathSourceRenderer()] };
        Assert.Equal("<p><code>\\foo</code></p>\n", AllHtmlRenderers.ToHtml(tree, options));
    }

    private sealed class MathSourceRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            if (node is not MarkdownMathInlineSyntax math)
            {
                return false;
            }

            writer.WriteRawHtml("<code>");
            writer.WriteText(math.Math);
            writer.WriteRawHtml("</code>");
            return true;
        }
    }

    // Every command of KaTeX and MathJax is in the list, as supported or not
    [Fact]
    public async Task MathML_CommandsOfKatexAndMathJax()
    {
        var lines = await File.ReadAllLinesAsync(Path.Combine(AppContext.BaseDirectory, "Specs", "MathCommands.txt"), TestContext.Current.CancellationToken);
        var supported = 0;
        foreach (var line in lines.Where(line => line.Contains('\t', StringComparison.Ordinal)))
        {
            var (command, formula) = line.Split('\t') is [var name, var value] ? (name, value) : throw new InvalidOperationException(line);
            if (formula != "-")
            {
                supported++;
                _ = System.Xml.Linq.XElement.Parse(ToMathML("$$\n" + formula + "\n$$\n", MarkdownMathRendering.MathMLStrict));
                continue;
            }

            var text = command is ['{', .. var environment, '}'] ? "\\begin{" + environment + "}a\\end{" + environment + "}" : command + "{a}{b}";
            Assert.Contains("<merror>", ToMathML("$$\n" + text + "\n$$\n"), message: command);
            _ = Assert.Throws<MarkdownMathException>(() => ToMathML("$$\n" + text + "\n$$\n", MarkdownMathRendering.MathMLStrict));
        }

        Assert.Equal(1043, supported);
    }

    [Fact]
    public void MathML_Spacing()
    {
        const string Thin = "<mspace width=\"0.1667em\"></mspace>";
        AssertMathML("<mn>2</mn>" + Thin + "<msup><mi>sin</mi><mn>2</mn></msup>" + Thin + "<mi>x</mi>", "2\\sin^2 x");
        AssertMathML("<mi>sin</mi><mo stretchy=\"false\">(</mo><mi>x</mi><mo stretchy=\"false\">)</mo>", "\\sin(x)");
        AssertMathML("<mi>a</mi><mrow><mo lspace=\"0\" rspace=\"0\">=</mo></mrow><mi>b</mi>", "a{=}b");
        AssertMathML("<mpadded width=\"0\"><mrow style=\"transform:translateX(-100%);\"><mi>x</mi></mrow></mpadded>", "\\mathllap{x}");
    }

    [Fact]
    public void MathML_SignAfterOperator()
    {
        AssertMathML("<mi>a</mi><mo>=</mo><mo form=\"prefix\">\u2212</mo><mi>b</mi>", "a=-b");
        AssertMathML("<mi>a</mi><mo>\u2212</mo><mi>b</mi>", "a-b");
        AssertMathML("<mi>a</mi><mtext>\u00A0</mtext><mi>b</mi>", "a\\ b");
        AssertMathML("<mi>a</mi><mtext>\u00A0</mtext>", "a\\");
        AssertMathML("<msup><mi>f</mi><mo lspace=\"0\" rspace=\"0\">\u2033</mo></msup>", "f''");
    }

    [Theory]
    [InlineData("a \\foo b", 2, "<mi>a</mi><merror><mtext>\\foo</mtext></merror><mi>b</mi>")]
    [InlineData("a}b", 1, "<mi>a</mi><merror><mtext>}</mtext></merror><mi>b</mi>")]
    [InlineData("{a", 0, "<mrow><mi>a</mi><merror><mtext>{</mtext></merror></mrow>")]
    [InlineData("a&b", 1, "<mi>a</mi><merror><mtext>&amp;</mtext></merror><mi>b</mi>")]
    [InlineData("x^", 1, "<msup><mi>x</mi><merror><mtext>^</mtext></merror></msup>")]
    [InlineData("\\frac{a}", 0, "<mfrac><mi>a</mi><merror><mtext>\\frac</mtext></merror></mfrac>")]
    [InlineData("x_1_2", 3, "<mrow><msub><mi>x</mi><mn>1</mn></msub><merror><mtext>_</mtext></merror></mrow><mn>2</mn>")]
    [InlineData("a \\over b \\over c", 10, "<mfrac><mi>a</mi><mrow><mi>b</mi><merror><mtext>\\over</mtext></merror><mi>c</mi></mrow></mfrac>")]
    [InlineData("\\sqrt[3", 0, "<mroot><merror><mtext>\\sqrt</mtext></merror><mrow><mn>3</mn><merror><mtext>\\sqrt</mtext></merror></mrow></mroot>")]
    [InlineData("a\\limits", 1, "<mrow><mi>a</mi><merror><mtext>\\limits</mtext></merror></mrow>")]
    [InlineData("\\left( x", 0, "<mrow><mo form=\"prefix\" stretchy=\"true\">(</mo><mi>x</mi><merror><mtext>\\left</mtext></merror></mrow>")]
    [InlineData("x \\right)", 2, "<mi>x</mi><merror><mtext>\\right</mtext></merror><mo stretchy=\"false\">)</mo>")]
    [InlineData("\\text{a", 5, "<mrow><mtext>a\u00A0</mtext><merror><mtext>{</mtext></merror></mrow>")]
    [InlineData("\\text a", 0, "<merror><mtext>\\text</mtext></merror><mi>a</mi>")]
    [InlineData("\\not{ab}", 0, "<mrow><merror><mtext>\\not</mtext></merror><mrow><mi>a</mi><mi>b</mi></mrow></mrow>")]
    [InlineData("\\big x", 0, "<merror><mtext>\\big</mtext></merror><mi>x</mi>")]
    [InlineData("\\begin{foo} a & b \\end{foo} c", 0, "<merror><mtext>\\begin{foo} a &amp; b \\end{foo}</mtext></merror><mi>c</mi>")]
    [InlineData("\\begin{matrix} a", 0, "<mrow><merror><mtext>\\begin{matrix}</mtext></merror><mtable><mtr><mtd><mi>a</mi></mtd></mtr></mtable></mrow>")]
    [InlineData("\\begin{matrix} a \\end{array}", 17, "<mrow><merror><mtext>\\end{array}</mtext></merror><mtable><mtr><mtd><mi>a</mi></mtd></mtr></mtable></mrow>")]
    [InlineData("\\end{matrix}", 0, "<merror><mtext>\\end{matrix}</mtext></merror>")]
    [InlineData("\\begin{array}{x} a \\end{array}", 0, "<mrow><merror><mtext>x</mtext></merror><mtable><mtr><mtd><mi>a</mi></mtd></mtr></mtable></mrow>")]
    [InlineData("\\begin{matrix} a \\\\[1foo] b \\end{matrix}", 17, "<mtable><mtr><mtd><mi>a</mi><merror><mtext>\\\\[1foo</mtext></merror></mtd></mtr><mtr><mtd><mi>b</mi></mtd></mtr></mtable>")]
    [InlineData("\\href{javascript:alert(1)}{x}", 0, "<merror><mtext>\\href{javascript:alert(1)}{x}</mtext></merror>")]
    [InlineData("\\class{a}{b} c", 0, "<merror><mtext>\\class{a}{b}</mtext></merror><mi>c</mi>")]
    [InlineData("\\ce{H2O}", 0, "<merror><mtext>\\ce{H2O}</mtext></merror>")]
    [InlineData("\\color{url(x)} a", 0, "<merror><mtext>\\color</mtext></merror><mi>a</mi>")]
    [InlineData("\\textcolor{red;x}{a}", 0, "<merror><mtext>\\textcolor</mtext></merror><mi>a</mi>")]
    [InlineData("\\kern 1foo", 0, "<merror><mtext>\\kern</mtext></merror><mi>o</mi>")]
    [InlineData("\\unicode{xD800}", 0, "<merror><mtext>\\unicode</mtext></merror>")]
    [InlineData("\\unicode{x110000}", 0, "<merror><mtext>\\unicode</mtext></merror>")]
    [InlineData("\\unicode{99999999999999999999}", 0, "<merror><mtext>\\unicode</mtext></merror>")]
    [InlineData("\\begingroup a", 0, "<mrow><mi>a</mi><merror><mtext>\\begingroup</mtext></merror></mrow>")]
    [InlineData("\\root 3 x", 0, "<merror><mtext>\\root</mtext></merror>")]
    [InlineData("\\newcommand{\\a}[1]{#2}", 0, "<merror><mtext>\\newcommand</mtext></merror>")]
    [InlineData("\\newcommand{\\a}[1]{x} \\a", 22, "<mi>x</mi><merror><mtext>\\a</mtext></merror>")]
    [InlineData("\\def\\a{\\foo}b\\a", 13, "<mi>b</mi><merror><mtext>\\foo</mtext></merror>")]
    [InlineData("\\def\\a{\\a}\\a b", 10, "<merror><mtext>\\a b\n</mtext></merror>")]
    public void MathML_Errors(string math, int position, string expected)
    {
        AssertMathML(expected, math);

        var markdown = "$$\n" + math + "\n$$\n";
        var exception = Assert.Throws<MarkdownMathException>(() => ToMathML(markdown, MarkdownMathRendering.MathMLStrict));
        Assert.Equal(math + "\n", exception.Math);
        Assert.Equal(position, exception.MathPosition);
        Assert.Equal(0, exception.FormulaSpan.Start);
    }

    [Theory]
    [InlineData("a $\\foo$ b", "$\\foo$")]
    [InlineData("> - a $\\foo$ b", "$\\foo$")]
    [InlineData("# a $\\foo$", "$\\foo$")]
    [InlineData("a|b\n-|-\nc|$\\foo$\n", "$\\foo$")]
    [InlineData("a[^1]\n\n[^1]: b $\\foo$", "$\\foo$")]
    [InlineData("+---+--------+\n| a | $\\foo$ |\n+---+--------+\n", "$\\foo$")]
    public void MathML_StrictSpan(string markdown, string formula)
    {
        var exception = Assert.Throws<MarkdownMathException>(() => ToMathML(markdown, MarkdownMathRendering.MathMLStrict, MarkdownExtensions.Advanced));
        Assert.Equal("\\foo", exception.Math);
        Assert.Equal(0, exception.MathPosition);
        Assert.Equal(formula, markdown.Substring(exception.FormulaSpan.Start, exception.FormulaSpan.Length));
        Assert.Contains("line 1, column 1", exception.Message);
    }

    [Fact]
    public void MathML_CharactersThatXmlDoesNotAllowAreReplaced()
    {
        AssertMathML("<mi>a</mi><mtext>\uFFFD</mtext><mi>b</mi>", "a\u0019b");
        AssertMathML("<mtext>\uFFFD</mtext>", "\uFFFE");
        AssertMathML("<mi>\uD835\uDC00</mi>", "\uD835\uDC00");
    }

    [Fact]
    public void MathML_Inline() => Assert.Equal("<p>a <math class=\"math\"><mi>x</mi></math> b</p>\n", ToMathML("a $x$ b"));

    [Fact]
    public void MathML_GenericAttributesDoNotWriteTheDisplayTwice()
        => Assert.Equal("<p><math id=\"a\" class=\"math b\"><mi>x</mi></math></p>\n", ToMathML("$x${#a .b display=block}", extensions: MarkdownExtensions.Mathematics | MarkdownExtensions.GenericAttributes));

    [Fact]
    public void MathML_PlainTextAndAltTextDoNotConvertTheFormula()
    {
        var tree = MarkdownSyntaxTree.ParseText("![$\\foo$](a)", new MarkdownParseOptions { Extensions = MarkdownExtensions.Mathematics });
        var options = new MarkdownHtmlRendererOptions { MathRendering = MarkdownMathRendering.MathMLStrict };
        Assert.Contains("\\foo", AllHtmlRenderers.ToHtml(tree, options));
        Assert.Contains("\\foo", MarkdownPlainTextRenderer.ToPlainText(tree, options));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("x^{")]
    [InlineData("\\sqrt ")]
    [InlineData("\\frac{")]
    [InlineData("\\sqrt[")]
    public void MathML_NestingIsLimited(string text)
    {
        var markdown = "$$\n" + string.Concat(Enumerable.Repeat(text, 10_000)) + "x\n$$\n";
        var html = ToMathML(markdown);
        Assert.Contains("<merror>", html);
        Assert.HasCountLessThan(markdown.Length * 20, html);
        _ = Assert.Throws<MarkdownMathException>(() => ToMathML(markdown, MarkdownMathRendering.MathMLStrict));
    }

    [Fact]
    public void DocumentationExample_MathML()
    {
        #region MarkdownHtmlRenderer_MathML
        var parseOptions = new MarkdownParseOptions { Extensions = MarkdownExtensions.Mathematics };
        var options = new MarkdownHtmlRendererOptions { MathRendering = MarkdownMathRendering.MathML };

        var html = MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText("$\\frac{x^2}{3}$", parseOptions), options);
        Assert.Equal("<p><math class=\"math\"><mfrac><msup><mi>x</mi><mn>2</mn></msup><mn>3</mn></mfrac></math></p>\n", html);

        // A command that is not supported is an error in the formula
        html = MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText("$x + \\unknown$", parseOptions), options);
        Assert.Equal("<p><math class=\"math\"><mi>x</mi><mo>+</mo><merror><mtext>\\unknown</mtext></merror></math></p>\n", html);
        #endregion

        _ = AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText("$\\frac{x^2}{3}$", parseOptions), options);
        _ = AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText("$x + \\unknown$", parseOptions), options);
    }

    [Fact]
    public void DocumentationExample_MathMLStrict()
    {
        #region MarkdownHtmlRenderer_MathMLStrict
        var text = "The sum is $x + \\unknown$.";
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.Mathematics });
        var options = new MarkdownHtmlRendererOptions { MathRendering = MarkdownMathRendering.MathMLStrict };

        var exception = Assert.Throws<MarkdownMathException>(() => MarkdownHtmlRenderer.ToHtml(tree, options));
        Assert.Equal("x + \\unknown", exception.Math);
        Assert.Equal(4, exception.MathPosition);
        Assert.Equal("$x + \\unknown$", text.Substring(exception.FormulaSpan.Start, exception.FormulaSpan.Length));
        #endregion
    }

    [Fact]
    public void DocumentationExample_Mathematics()
    {
        #region MarkdownSyntaxTree_Mathematics
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Mathematics };
        var tree = MarkdownSyntaxTree.ParseText("The energy is $E = mc^2$.\n\n$$\n\\sum_{i=1}^n i\n$$\n", options);

        Assert.Equal("E = mc^2", tree.GetRoot().DescendantNodes().OfType<MarkdownMathInlineSyntax>().Single().Math);
        Assert.Equal("\\sum_{i=1}^n i\n", Assert.IsType<MarkdownMathBlockSyntax>(tree.GetRoot().Blocks[1]).Math);
        Assert.Equal("<p>The energy is <span class=\"math\">\\(E = mc^2\\)</span>.</p>\n<div class=\"math\">\n\\[\n\\sum_{i=1}^n i\n\\]</div>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void DocumentationExample_Abbreviations()
    {
        #region MarkdownSyntaxTree_Abbreviations
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Abbreviations };
        var tree = MarkdownSyntaxTree.ParseText("*[HTML]: Hypertext Markup Language\n\nHTML is the language of the web, not XHTML.\n", options);

        var abbreviation = tree.GetRoot().DescendantNodes().OfType<MarkdownAbbreviationSyntax>().Single();
        Assert.Equal("Hypertext Markup Language", abbreviation.Definition!.Title);

        // The definition is not written, and only whole words are abbreviations
        Assert.Equal("<p><abbr title=\"Hypertext Markup Language\">HTML</abbr> is the language of the web, not XHTML.</p>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void DocumentationExample_Footnotes()
    {
        #region MarkdownSyntaxTree_Footnotes
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Footnotes };
        var tree = MarkdownSyntaxTree.ParseText("Markdown was created in 2004[^1].\n\n[^1]: By John Gruber.\n", options);

        var reference = tree.GetRoot().DescendantNodes().OfType<MarkdownFootnoteReferenceSyntax>().Single();
        Assert.Equal("By John Gruber.", reference.Definition!.GetPlainText());
        Assert.Equal("<p>Markdown was created in 2004<a id=\"fnref:1\" href=\"#fn:1\" class=\"footnote-ref\"><sup>1</sup></a>.</p>\n<div class=\"footnotes\">\n<hr />\n<ol>\n<li id=\"fn:1\">\n<p>By John Gruber.<a href=\"#fnref:1\" class=\"footnote-back-ref\">&#8617;</a></p>\n</li>\n</ol>\n</div>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void DocumentationExample_GenericAttributes()
    {
        #region MarkdownSyntaxTree_GenericAttributes
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes };
        var tree = MarkdownSyntaxTree.ParseText("# Introduction {#intro .lead}\n\nSee [the docs](https://example.com){title=\"Documentation\" onclick=\"run()\"}.\n\n{.note}\nA note.\n", options);

        var attributes = tree.GetRoot().DescendantNodes().OfType<MarkdownGenericAttributesSyntax>().First();
        Assert.Equal("intro", attributes.Id);
        Assert.Equal(["lead"], attributes.Classes);
        Assert.IsType<MarkdownHeadingSyntax>(attributes.Target);

        // The renderer does not write the event handlers
        Assert.Equal("<h1 id=\"intro\" class=\"lead\">Introduction</h1>\n<p>See <a href=\"https://example.com\" title=\"Documentation\">the docs</a>.</p>\n<p class=\"note\">A note.</p>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void DocumentationExample_Alerts()
    {
        #region MarkdownSyntaxTree_Alerts
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Alerts };
        var tree = MarkdownSyntaxTree.ParseText("> [!WARNING]\n> Back up your files first.\n", options);

        var alert = Assert.IsType<MarkdownAlertSyntax>(tree.GetRoot().Blocks.Single());
        Assert.Equal("WARNING", alert.AlertKind);

        var html = MarkdownHtmlRenderer.ToHtml(tree);
        Assert.StartsWith("<div class=\"markdown-alert markdown-alert-warning\">\n<p class=\"markdown-alert-title\"><svg", html);
        Assert.EndsWith("</svg>Warning</p>\n<p>Back up your files first.</p>\n</div>\n", html);
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void DocumentationExample_Diagrams()
    {
        #region MarkdownSyntaxTree_Diagrams
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Diagrams };
        var tree = MarkdownSyntaxTree.ParseText("```mermaid\ngraph LR\n  A --> B\n```\n\n```nomnoml\n[A]->[B]\n```\n", options);

        Assert.Equal("<pre class=\"mermaid\">graph LR\n  A --> B\n</pre>\n<div class=\"nomnoml\">[A]->[B]\n</div>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    [InlineData("a\r\nb\r\n")]
    [InlineData("a\rb\r")]
    [InlineData("> a\r\n> b\r\n\r\n> c")]
    [InlineData("\t\tcode\n\n\tmore\n")]
    [InlineData("-\tfoo\n\n\t\tbar\n")]
    [InlineData(">\t\tfoo\n")]
    [InlineData("a\0b\n")]
    [InlineData("\uFEFF# heading\n")]
    [InlineData("- a\n  > b\n  >\n- c\n")]
    [InlineData("[a]: /url 'title'\n\n[a]\n")]
    [InlineData("> [a\n> b]: /url\n> \"t\n> u\"\n")]
    [InlineData("> `a\n> b`\n")]
    [InlineData("```\n")]
    [InlineData("2) ````\n\t")]
    public void TreeReproducesTheText(string text)
    {
        var tree = MarkdownSyntaxTree.ParseText(text);

        Assert.Equal(text, tree.GetRoot().ToFullString());
        foreach (var token in tree.GetRoot().DescendantTokens())
        {
            foreach (var trivia in token.LeadingTrivia.Concat(token.TrailingTrivia))
            {
                Assert.NotEqual((int)SyntaxKind.SkippedTextTrivia, trivia.RawKind);
            }
        }
    }

    [Fact]
    public void MarkersOfContinuationLinesAreTrivia()
    {
        var root = MarkdownSyntaxTree.ParseText("> a\n> b\n").GetRoot();
        var quote = Assert.Single(root.ChildNodes().Cast<MarkdownSyntaxNode>());
        var b = root.DescendantTokens().Single(token => token.Text == "b");

        Assert.Equal(SyntaxKind.BlockQuote, quote.Kind());
        Assert.Equal((int)SyntaxKind.BlockQuoteMarkerToken, quote.ChildTokens().Single().RawKind);
        Assert.Equal([SyntaxKind.BlockQuoteMarkerTrivia, SyntaxKind.WhitespaceTrivia], b.LeadingTrivia.Select(trivia => (SyntaxKind)trivia.RawKind).ToArray());
    }

    [Fact]
    public void IndentationOfListItemContinuationLinesIsTrivia()
    {
        var root = MarkdownSyntaxTree.ParseText("- a\n\n  b\n").GetRoot();
        var b = root.DescendantTokens().Single(token => token.Text == "b");

        Assert.Equal([SyntaxKind.EndOfLineTrivia, SyntaxKind.ListItemIndentTrivia], b.LeadingTrivia.Select(trivia => (SyntaxKind)trivia.RawKind).ToArray());
    }

    [Fact]
    public void LineEndingsInParagraphsAreTokens()
    {
        var root = MarkdownSyntaxTree.ParseText("a  \nb\nc\n").GetRoot();
        var paragraph = Assert.Single(root.ChildNodes().Cast<MarkdownSyntaxNode>());

        Assert.Equal(
            [SyntaxKind.TextToken, SyntaxKind.HardLineBreakToken, SyntaxKind.TextToken, SyntaxKind.LineEndingToken, SyntaxKind.TextToken],
            paragraph.ChildTokens().Select(token => (SyntaxKind)token.RawKind).ToArray());
    }

    [Fact]
    public void EmphasisDelimitersAreTokensOfTheEmphasis()
    {
        var root = MarkdownSyntaxTree.ParseText("***a***\n").GetRoot();
        var strong = root.DescendantNodes().Cast<MarkdownSyntaxNode>().Single(node => node.Kind() == SyntaxKind.StrongEmphasis);
        var emphasis = root.DescendantNodes().Cast<MarkdownSyntaxNode>().Single(node => node.Kind() == SyntaxKind.Emphasis);

        // <em><strong>a</strong></em>: the delimiters next to the content are used first
        Assert.Equal(["*", "*"], emphasis.ChildTokens().Select(token => token.Text).ToArray());
        Assert.Equal(["**", "a", "**"], strong.ChildTokens().Select(token => token.Text).ToArray());
        Assert.Same(emphasis, strong.Parent);
    }

    [Theory]
    [InlineData("2) ````\n\t", "<ol start=\"2\">\n<li>\n<pre><code>\n</code></pre>\n</li>\n</ol>\n")]
    [InlineData("-        { code }\n\n    b\n", "<ul>\n<li>\n<pre><code>   { code }\n</code></pre>\n<p>b</p>\n</li>\n</ul>\n")]
    [InlineData("- ```\n  a\n  ```\n\n  b\n", "<ul>\n<li>\n<pre><code>a\n</code></pre>\n<p>b</p>\n</li>\n</ul>\n")]
    [InlineData("[a](\t<b)c>)\n", "<p><a href=\"b)c\">a</a></p>\n")]
    [InlineData("[a](<')~>)\n", "<p><a href=\"')~\">a</a></p>\n")]
    [InlineData("<div>a\0\r\nb</div>\r\n", "<div>a\uFFFD\nb</div>\n")]
    [InlineData("-\0a\n", "<p>-\uFFFDa</p>\n")]
    [InlineData("1.\0a\n", "<p>1.\uFFFDa</p>\n")]
    [InlineData("- \0a\n", "<ul>\n<li>\uFFFDa</li>\n</ul>\n")]
    [InlineData("<div>\n-->\n</div>\n\n<!-- a\n-->\nb\n", "<div>\n-->\n</div>\n<!-- a\n-->\n<p>b</p>\n")]
    // The comments, processing instructions, CDATA sections and declarations end at their first terminator
    [InlineData("x <!--> <!---> <? a ?> <![CDATA[ b ]]> <!X c> <!-- d -->\n", "<p>x <!--> <!---> <? a ?> <![CDATA[ b ]]> <!X c> <!-- d --></p>\n")]
    [InlineData("x <? a <? b ?> <!-- c <!-- d -->\n", "<p>x <? a <? b ?> <!-- c <!-- d --></p>\n")]
    [InlineData("a <!-- b <? c <![CDATA[ d <!X e\n", "<p>a &lt;!-- b &lt;? c &lt;![CDATA[ d &lt;!X e</p>\n")]
    // NUL is U+FFFD in the destinations and the titles
    [InlineData("[a](\0) [b](<\0>) [c](u \"\0\")\n", "<p><a href=\"%EF%BF%BD\">a</a> <a href=\"%EF%BF%BD\">b</a> <a href=\"u\" title=\"\uFFFD\">c</a></p>\n")]
    [InlineData("<http://a\0b> [d]\n\n[d]: \0\n", "<p><a href=\"http://a%EF%BF%BDb\">http://a\uFFFDb</a> <a href=\"%EF%BF%BD\">d</a></p>\n")]
    // A link deactivates the brackets before it, which another link does not need to deactivate again
    [InlineData("[a [b [c](d) e](f) g](h)\n", "<p>[a [b <a href=\"d\">c</a> e](f) g](h)</p>\n")]
    [InlineData("[a ![b [c](d) e](f) g](h)\n", "<p>[a <img src=\"f\" alt=\"b c e\" /> g](h)</p>\n")]
    [InlineData("[a [b](c) [d](e) f](g)\n", "<p>[a <a href=\"c\">b</a> <a href=\"e\">d</a> f](g)</p>\n")]
    // An opener without closer does not hide the code spans after it
    [InlineData("``a` `b`` `c`\n", "<p><code>a` `b</code> <code>c</code></p>\n")]
    [InlineData("``x `a` `b`\n", "<p>``x <code>a</code> <code>b</code></p>\n")]
    public void RendersHtml(string text, string expected)
    {
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(text)));
    }

    // The pathological inputs of cmark, and the ones of the extensions, are parsed in linear time
    [Theory]
    [InlineData("a <!--", MarkdownExtensions.None)]
    [InlineData("x<?", MarkdownExtensions.None)]
    [InlineData("x<![CDATA[", MarkdownExtensions.None)]
    [InlineData("x<!A", MarkdownExtensions.None)]
    [InlineData("[a](b) [", MarkdownExtensions.None)]
    [InlineData("e`", MarkdownExtensions.None)]
    [InlineData("(www.a", MarkdownExtensions.MarkdigAutolinks)]
    [InlineData("<b> http://a.b~", MarkdownExtensions.MarkdigAutolinks)]
    [InlineData("[a](b) [H] ", MarkdownExtensions.AutoIdentifiers)]
    public void ParsesPathologicalInlines(string pattern, MarkdownExtensions extensions)
    {
        // The backticks are runs of every length, as in cmark
        var text = pattern == "e`"
            ? string.Concat(Enumerable.Range(1, 1000).Select(length => "e" + new string('`', length)))
            : "# H\n\n" + string.Concat(Enumerable.Repeat(pattern, 20000));

        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = extensions });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.NotEmpty(AllHtmlRenderers.ToHtml(tree));
    }

    [Theory]
    [InlineData("a\n| b |\n| - |\n", "<p>a</p>\n<table>\n<thead>\n<tr>\n<th>b</th>\n</tr>\n</thead>\n</table>\n")]
    [InlineData("[r]: /u\n| [r] |\n| - |\n", "<table>\n<thead>\n<tr>\n<th><a href=\"/u\">r</a></th>\n</tr>\n</thead>\n</table>\n")]
    [InlineData("a | b\n- | -\n", "<p>a | b</p>\n<ul>\n<li>| -</li>\n</ul>\n")]
    [InlineData("| a |\n| - |\n|\n", "<table>\n<thead>\n<tr>\n<th>a</th>\n</tr>\n</thead>\n</table>\n<p>|</p>\n")]
    [InlineData("| a |\n| - |\n    b\n", "<table>\n<thead>\n<tr>\n<th>a</th>\n</tr>\n</thead>\n</table>\n<pre><code>b\n</code></pre>\n")]
    [InlineData("| a \\\\| b |\n| - |\n", "<table>\n<thead>\n<tr>\n<th>a | b</th>\n</tr>\n</thead>\n</table>\n")]
    [InlineData("| a\v|\n| - \f|\n|\fb\n", "<table>\n<thead>\n<tr>\n<th>a</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>b</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("Foo\\\n---\f\n", "<table>\n<thead>\n<tr>\n<th>Foo\\</th>\n</tr>\n</thead>\n</table>\n")]
    [InlineData("[r]: /u\n-\n\n[r]\n", "<p>-</p>\n<p><a href=\"/u\">r</a></p>\n")]
    [InlineData("[r]: /u\n-\n|-|\n\n[r]\n", "<table>\n<thead>\n<tr>\n<th>-</th>\n</tr>\n</thead>\n</table>\n<p><a href=\"/u\">r</a></p>\n")]
    [InlineData("| a | b |\n| - | - | - |\n| c | d |\n", "<p>| a | b |\n| - | - | - |\n| c | d |</p>\n")]
    [InlineData("- [x] a\n\n- [ ] b\n", "<ul>\n<li>\n<p><input checked=\"\" disabled=\"\" type=\"checkbox\"> a</p>\n</li>\n<li>\n<p><input disabled=\"\" type=\"checkbox\"> b</p>\n</li>\n</ul>\n")]
    [InlineData("> 1. [X] a\n", "<blockquote>\n<ol>\n<li><input checked=\"\" disabled=\"\" type=\"checkbox\"> a</li>\n</ol>\n</blockquote>\n")]
    [InlineData("- [ ]\n- [x]a\n- a [ ] b\n", "<ul>\n<li>[ ]</li>\n<li>[x]a</li>\n<li>a [ ] b</li>\n</ul>\n")]
    [InlineData("- [X](https://x.com)\n", "<ul>\n<li><a href=\"https://x.com\">X</a></li>\n</ul>\n")]
    [InlineData("- [x][r]\n- [x]\n- [x] a\n\n[r]: /u\n[x]: /v\n", "<ul>\n<li><a href=\"/u\">x</a></li>\n<li><a href=\"/v\">x</a></li>\n<li><input checked=\"\" disabled=\"\" type=\"checkbox\"> a</li>\n</ul>\n")]
    [InlineData("- a\n\n  [x] b\n", "<ul>\n<li>\n<p>a</p>\n<p>[x] b</p>\n</li>\n</ul>\n")]
    [InlineData("- # [x] a\n", "<ul>\n<li>\n<h1>[x] a</h1>\n</li>\n</ul>\n")]
    [InlineData("~a~ ~~b~~ ~~~c~~~\n", "<p><del>a</del> <del>b</del> ~~~c~~~</p>\n")]
    [InlineData("~~a~ ~b~~\n", "<p>~~a~ ~b~~</p>\n")]
    [InlineData("~~*a*~~ *~b~*\n", "<p><del><em>a</em></del> <em><del>b</del></em></p>\n")]
    [InlineData("see http://a.b/c. or HTTPS://a.b\n", "<p>see <a href=\"http://a.b/c\">http://a.b/c</a>. or <a href=\"HTTPS://a.b\">HTTPS://a.b</a></p>\n")]
    [InlineData("xhttp://a.b mailto://a.b\n", "<p>xhttp://a.b mailto://a.b</p>\n")]
    [InlineData("a(www.x.com) awww.x.com www.x\n", "<p>a(<a href=\"http://www.x.com\">www.x.com</a>) awww.x.com <a href=\"http://www.x\">www.x</a></p>\n")]
    [InlineData("**www.a.com**\n", "<p><strong><a href=\"http://www.a.com\">www.a.com</a></strong></p>\n")]
    [InlineData("[www.a.com and a@b.com\n", "<p>[www.a.com and <a href=\"mailto:a@b.com\">a@b.com</a></p>\n")]
    [InlineData("[a@b.com](/u)\n", "<p><a href=\"/u\">a@b.com</a></p>\n")]
    [InlineData("*a@b.com* a\\_b@c.com\n", "<p><em><a href=\"mailto:a@b.com\">a@b.com</a></em> <a href=\"mailto:a_b@c.com\">a_b@c.com</a></p>\n")]
    [InlineData("a@b.c1 a@b@c.d\n", "<p>a@b.c1 a@<a href=\"mailto:b@c.d\">b@c.d</a></p>\n")]
    [InlineData("mailto:a@b.c/mailto:d@e.f. mmmailto:g@h.i\n", "<p><a href=\"mailto:a@b.c\">mailto:a@b.c</a>/<a href=\"mailto:d@e.f\">mailto:d@e.f</a>. mmmailto:<a href=\"mailto:g@h.i\">g@h.i</a></p>\n")]
    [InlineData(".mailto:a@b.c mailto:mailto:d@e.f\n", "<p>.<a href=\"mailto:a@b.c\">mailto:a@b.c</a> mailto:<a href=\"mailto:d@e.f\">mailto:d@e.f</a></p>\n")]
    [InlineData("xmpp:a@b.c xmpp:d@e.f/g. xmpp:h@i.j/k/l at:m@n.o\n", "<p><a href=\"xmpp:a@b.c\">xmpp:a@b.c</a> <a href=\"xmpp:d@e.f/g\">xmpp:d@e.f/g</a>. <a href=\"xmpp:h@i.j/k/l\">xmpp:h@i.j/k/l</a> at:<a href=\"mailto:m@n.o\">m@n.o</a></p>\n")]
    [InlineData("<title>a</title>\n", "&lt;title>a&lt;/title>\n")]
    [InlineData("<div>\n<script\nx\n", "<div>\n&lt;script\nx\n")]
    [InlineData("<div>\n</STYLE\nx\n", "<div>\n&lt;/STYLE\nx\n")]
    [InlineData("<div>\n<scripts\nx\n", "<div>\n<scripts\nx\n")]
    [InlineData("<div>\n<script\n", "<div>\n&lt;script\n")]
    [InlineData("a <xmp/> <xmpx> <scripT\n/>\n", "<p>a &lt;xmp/> <xmpx> &lt;scripT\n/></p>\n")]
    public void RendersGitHubFlavoredHtml(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, MarkdownParseOptions.GitHubFlavored);

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
    }

    [Theory]
    [InlineData(MarkdownExtensions.Tables, "| a |\n| - |\n~~b~~ www.c.d\n", "<table>\n<thead>\n<tr>\n<th>a</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>~~b~~ www.c.d</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData(MarkdownExtensions.Strikethrough, "| a |\n| - |\n~~b~~\n", "<p>| a |\n| - |\n<del>b</del></p>\n")]
    [InlineData(MarkdownExtensions.None, "- [ ] a <script>\n", "<ul>\n<li>[ ] a <script></li>\n</ul>\n")]
    public void ParsesOnlyTheExtensionsAskedFor(MarkdownExtensions extensions, string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = extensions });

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
    }

    [Theory]
    [InlineData(MarkdownExtensions.EmphasisExtras, "~a~ ~~b~~ ~~~c~~~\n", "<p><sub>a</sub> <del>b</del> <sub><del>c</del></sub></p>\n")]
    [InlineData(MarkdownExtensions.Strikethrough, "~a~ ~~b~~ ~~~c~~~\n", "<p><del>a</del> <del>b</del> ~~~c~~~</p>\n")]
    [InlineData(MarkdownExtensions.Subscript, "~a~ ~~b~~\n", "<p><sub>a</sub> <sub><sub>b</sub></sub></p>\n")]
    [InlineData(MarkdownExtensions.EmphasisExtras, "+a+ ++b++ +++c+++ ==d== =e=\n", "<p>+a+ <ins>b</ins> +<ins>c</ins>+ <mark>d</mark> =e=</p>\n")]
    // The punctuation that the extra emphasis reads as text is punctuation for * and _, as CommonMark says
    [InlineData(MarkdownExtensions.EmphasisExtras, "x^-1^ x^a b^ a*-b*\n", "<p>x<sup>-1</sup> x<sup>a b</sup> a*-b*</p>\n")]
    [InlineData(MarkdownExtensions.EmphasisExtras, "^*a*^ *^a^*\n", "<p><sup><em>a</em></sup> <em><sup>a</sup></em></p>\n")]
    [InlineData(MarkdownExtensions.HardLineBreaks, "a\nb\\\nc\n", "<p>a<br />\nb<br />\nc</p>\n")]
    public void RendersTheHtmlOfTheExtensions(MarkdownExtensions extensions, string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = extensions });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
    }

    [Theory]
    [InlineData("<div>\na\n</div>\n", "<p>&lt;div&gt;\na\n&lt;/div&gt;</p>\n")]
    [InlineData("<b>a</b> <https://a.b> <!-- c -->\n", "<p>&lt;b&gt;a&lt;/b&gt; <a href=\"https://a.b\">https://a.b</a> &lt;!-- c --&gt;</p>\n")]
    public void DisableHtmlRendersHtmlAsText(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { DisableHtml = true });

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
        Assert.DoesNotContain(tree.GetRoot().DescendantNodes(), node => node is MarkdownHtmlBlockSyntax or MarkdownRawHtmlSyntax);
    }

    [Fact]
    public void DisableHtmlKeepsTheLinks()
    {
        #region MarkdownParseOptions_DisableHtml
        var markdown = "<script>alert(1)</script>\n\nSome <b>bold</b> text and [a link](javascript:alert(1))";

        Assert.Equal("<script>alert(1)</script>\n<p>Some <b>bold</b> text and <a href=\"javascript:alert(1)\">a link</a></p>\n", MarkdownConverter.ToHtml(markdown));

        // The HTML is written as text, but the URLs of the links are not filtered
        var options = new MarkdownParseOptions { DisableHtml = true };
        Assert.Equal("<p>&lt;script&gt;alert(1)&lt;/script&gt;</p>\n<p>Some &lt;b&gt;bold&lt;/b&gt; text and <a href=\"javascript:alert(1)\">a link</a></p>\n", MarkdownConverter.ToHtml(markdown, options));
        #endregion

        _ = AllHtmlRenderers.ToHtml(markdown);
        _ = AllHtmlRenderers.ToHtml(markdown, options);
    }

    [Fact]
    public void FrontMatterHasItsYaml()
    {
        var root = MarkdownSyntaxTree.ParseText("---  \r\ntitle: a\r\n\r\ntags: [b]\r\n...\r\n# Heading\r\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.YamlFrontMatter }).GetRoot();
        var frontMatter = Assert.IsType<MarkdownFrontMatterSyntax>(root.Blocks[0]);

        Assert.Equal("title: a\n\ntags: [b]\n", frontMatter.Yaml);
        Assert.Equal("...", frontMatter.ClosingFenceToken.Text);
        Assert.IsType<MarkdownHeadingSyntax>(root.Blocks[1]);
        Assert.Equal("Heading", root.GetPlainText());
    }

    [Theory]
    [InlineData("---\na: b\n", "<hr />\n<p>a: b</p>\n")]
    [InlineData(" ---\na\n---\n", "<hr />\n<h2>a</h2>\n")]
    [InlineData("---\n---\nb\n", "<p>b</p>\n")]
    [InlineData("```mermaid\na --> b & <c>\n```\n```nomnoml\n[a]\n```\n```c\n<x>\n```\n", "<pre class=\"mermaid\">a --> b &amp; &lt;c>\n</pre>\n<div class=\"nomnoml\">[a]\n</div>\n<pre><code class=\"language-c\">&lt;x&gt;\n</code></pre>\n")]
    public void RendersFrontMatterAndDiagrams(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.YamlFrontMatter | MarkdownExtensions.Diagrams });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
    }

    [Theory]
    [InlineData("```mermaid {#d .big title=t}\na\n```\n", "<pre id=\"d\" class=\"big mermaid\" title=\"t\">a\n</pre>\n")]
    [InlineData("{.p}\n```nomnoml\n[a]\n```\n", "<div class=\"nomnoml p\">[a]\n</div>\n")]
    public void RendersTheGenericAttributesOfDiagrams(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.Diagrams | MarkdownExtensions.GenericAttributes });

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
    }

    [Theory]
    [InlineData(false, "> [!Custom]\n> a\n", "<div class=\"markdown-alert markdown-alert-custom\">\n<p>a</p>\n</div>\n")]
    [InlineData(false, "> [!NOTE]\n", "<div class=\"markdown-alert markdown-alert-note\">\n<p class=\"markdown-alert-title\">")]
    [InlineData(false, "- > [!NOTE]\n", "<ul>\n<li>\n<blockquote>\n<p>[!NOTE]</p>\n</blockquote>\n</li>\n</ul>\n")]
    [InlineData(true, "- > [!NOTE]\n", "<ul>\n<li>\n<div class=\"markdown-alert markdown-alert-note\">\n")]
    [InlineData(true, "> [!NOTE]\n> > [!TIP]\n", "</p>\n<blockquote>\n<p>[!TIP]</p>\n</blockquote>\n</div>\n")]
    [InlineData(false, "> [!NOTE] a\n> [!] b\n", "<blockquote>\n<p>[!NOTE] a\n[!] b</p>\n</blockquote>\n")]
    public void RendersAlerts(bool allowNested, string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.Alerts, AllowNestedAlerts = allowNested });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Contains(expected, AllHtmlRenderers.ToHtml(tree), StringComparison.Ordinal);
    }

    // The block quotes of a grid table cell are in the table, not in the document
    [Theory]
    [InlineData(false, "<td>\n<blockquote>\n<p>[!NOTE]\na</p>\n</blockquote>\n</td>")]
    [InlineData(true, "<td>\n<div class=\"markdown-alert markdown-alert-note\">\n")]
    public void GridTableCellBlockQuotesAreAlertsOnlyWhenNestedAlertsAreAllowed(bool allowNested, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText("+-----------+\n| > [!NOTE] |\n| > a       |\n+-----------+\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.Alerts | MarkdownExtensions.GridTables, AllowNestedAlerts = allowNested });

        Assert.Contains(expected, AllHtmlRenderers.ToHtml(tree), StringComparison.Ordinal);
    }

    // The occurrences are found in the literals of Markdig: an escaped character starts one, and a run of delimiters ends one
    [Theory]
    [InlineData("*[A  B]: x\n\nA B and A  B\n", "<p><abbr title=\"x\">A B</abbr> and A  B</p>\n")]
    [InlineData("*[a\\]b]: x\n\na]b a\\]b\n", "<p><abbr title=\"x\">a]b</abbr> a]b</p>\n")]
    [InlineData("*[*A]: x\n\n\\*A and A\n", "<p><abbr title=\"x\">*A</abbr> and A</p>\n")]
    [InlineData("*[A]: x\n\n\\*A &amp;A *A* _A b*A !A wA\n", "<p>*A &amp;<abbr title=\"x\">A</abbr> <em><abbr title=\"x\">A</abbr></em> _<abbr title=\"x\">A</abbr> b*<abbr title=\"x\">A</abbr> !A wA</p>\n")]
    [InlineData("*[A]: x\n\n[A](u) ![A](u) `A` A, A.b A.\n", "<p><a href=\"u\"><abbr title=\"x\">A</abbr></a> <img src=\"u\" alt=\"A\" /> <code>A</code> <abbr title=\"x\">A</abbr>, A.b <abbr title=\"x\">A</abbr>.</p>\n")]
    [InlineData("*[A]: x\n*[A]: y\n\nA\n", "<p><abbr title=\"y\">A</abbr></p>\n")]
    [InlineData("*[A]: \u00A0x\u00A0 \n\nA\n", "<p><abbr title=\"\u00A0x\u00A0\">A</abbr></p>\n")]
    [InlineData("*[A]: x\n*[A B]: y\n*[B]: z\n*[AB]: w\n\nA B A BB B AB A, AB.\n", "<p><abbr title=\"y\">A B</abbr> A BB <abbr title=\"z\">B</abbr> <abbr title=\"w\">AB</abbr> <abbr title=\"x\">A</abbr>, <abbr title=\"w\">AB</abbr>.</p>\n")]
    public void RendersAbbreviations(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.Abbreviations });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
    }

    [Fact]
    public void AbbreviationsCannotExpandTheTextBeyondItsLimit()
    {
        // The titles that the abbreviations write are limited to the length of the text, and to at least 100,000 characters
        var text = "*[A]: " + new string('x', 1000) + "\n\n" + string.Concat(Enumerable.Repeat("A ", 200)) + "\n";

        var abbreviations = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.Abbreviations }).GetRoot().DescendantNodes().OfType<MarkdownAbbreviationSyntax>().ToList();

        Assert.HasCount(100, abbreviations);
        Assert.Equal("A", abbreviations[0].Label);
        Assert.HasCount(1000, abbreviations[0].Definition!.Title);
    }

    [Theory]
    [InlineData("a[t][^1] b[^1][] c[^ 1] d![^1]\n\n[^1]: x\n", "<p>a<a id=\"fnref:1\" href=\"#fn:1\" class=\"footnote-ref\"><sup>1</sup></a> b<a id=\"fnref:2\" href=\"#fn:1\" class=\"footnote-ref\"><sup>1</sup></a> c[^ 1] d<a id=\"fnref:3\" href=\"#fn:1\" class=\"footnote-ref\"><sup>1</sup></a></p>\n")]
    [InlineData("a[^1]\n\n[^1]: x\n[^1]: y\n", "<p>x<a href=\"#fnref:1\" class=\"footnote-back-ref\">&#8617;</a></p>\n</li>\n</ol>\n</div>\n")]
    [InlineData("a[^b]\n\n[ ^a]: unused\n\n[^b]: used\n", "<li id=\"fn:1\">\n<p>used<a href=\"#fnref:1\" class=\"footnote-back-ref\">&#8617;</a></p>\n</li>\n</ol>")]
    [InlineData("[^a]: unused\n", "<div class=\"footnotes\">\n<hr />\n<ol>\n</ol>\n</div>\n")]
    [InlineData("> [^1]: x\n\na[^1]\n", "<p>a<a href=\"x\">^1</a></p>\n")]
    [InlineData("[foo]\n\n[^1]: [foo]: /url\n", "<p><a href=\"/url\">foo</a></p>\n")]
    [InlineData("a[^1]\n\n[^1]:\n    > q\n", "<li id=\"fn:1\">\n<blockquote>\n<p>q</p>\n</blockquote>\n<p><a href=\"#fnref:1\" class=\"footnote-back-ref\">&#8617;</a></p>\n</li>")]
    [InlineData("a[^1]\n\n[^1]: ```\n    code\n\nnot code\n    ```\n", "<pre><code>code\n\nnot code\n</code></pre>")]
    [InlineData("a[^1]\n\n[^1]:     x\n\n        y\n", "<pre><code>y\n</code></pre>")]
    public void RendersFootnotes(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.Footnotes });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Contains(expected, AllHtmlRenderers.ToHtml(tree), StringComparison.Ordinal);
    }

    // A grid table cell has no footnote definition: its references are to the footnotes of the document, numbered where the table is
    [Theory]
    [InlineData("+-------+\n| a[^1] |\n+-------+\n\n[^1]: note\n", "<td>a<a id=\"fnref:1\" href=\"#fn:1\" class=\"footnote-ref\"><sup>1</sup></a></td>\n</tr>\n</tbody>\n</table>\n<div class=\"footnotes\">\n<hr />\n<ol>\n<li id=\"fn:1\">\n<p>note<a href=\"#fnref:1\" class=\"footnote-back-ref\">&#8617;</a></p>\n</li>\n</ol>\n</div>\n")]
    [InlineData("+---------+\n| y[^b]   |\n+---------+\n\nz[^a] w[^b]\n\n[^a]: A\n[^b]: B\n", "<td>y<a id=\"fnref:1\" href=\"#fn:1\" class=\"footnote-ref\"><sup>1</sup></a></td>\n</tr>\n</tbody>\n</table>\n<p>z<a id=\"fnref:3\" href=\"#fn:2\" class=\"footnote-ref\"><sup>2</sup></a> w<a id=\"fnref:2\" href=\"#fn:1\" class=\"footnote-ref\"><sup>1</sup></a></p>\n<div class=\"footnotes\">\n<hr />\n<ol>\n<li id=\"fn:1\">\n<p>B<a href=\"#fnref:1\" class=\"footnote-back-ref\">&#8617;</a><a href=\"#fnref:2\" class=\"footnote-back-ref\">&#8617;</a></p>\n</li>\n<li id=\"fn:2\">\n<p>A<a href=\"#fnref:3\" class=\"footnote-back-ref\">&#8617;</a></p>\n</li>\n</ol>\n</div>\n")]
    [InlineData("+-----------+\n| [^1]: a   |\n|           |\n| b         |\n+-----------+\n", "<td>\n<p>b</p>\n</td>")]
    [InlineData("+-------------+\n| [^1]: a     |\n|             |\n| b [^1]      |\n+-------------+\n\nc [^2]\n\n[^2]: z\n", "<td>\n<p>b <a href=\"a\">^1</a></p>\n</td>\n</tr>\n</tbody>\n</table>\n<p>c <a id=\"fnref:1\" href=\"#fn:1\" class=\"footnote-ref\"><sup>1</sup></a></p>\n<div class=\"footnotes\">\n<hr />\n<ol>\n<li id=\"fn:1\">\n<p>z<a href=\"#fnref:1\" class=\"footnote-back-ref\">&#8617;</a></p>\n</li>\n</ol>\n</div>\n")]
    public void RendersFootnotesOfGridTableCells(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.Footnotes | MarkdownExtensions.GridTables });

        Assert.Contains(expected, AllHtmlRenderers.ToHtml(tree), StringComparison.Ordinal);
    }

    [Fact]
    public void GridTableCellFootnoteReferenceHasTheDefinitionOfTheDocument()
    {
        var root = MarkdownSyntaxTree.ParseText("+-------+\n| a[^1] |\n+-------+\n\n[^1]: note\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.Footnotes | MarkdownExtensions.GridTables }).GetRoot();
        var content = Assert.IsType<MarkdownGridTableSyntax>(root.Blocks[0]).Rows[0].Cells[0].Content.GetRoot();
        var reference = content.DescendantNodes().OfType<MarkdownFootnoteReferenceSyntax>().Single();

        Assert.Same(root.Blocks[1], reference.Definition);
        Assert.Same(root.Blocks[1], content.GetFootnoteDefinition("^1"));
    }

    [Fact]
    public void RendersTheFootnoteReferencesOfAnEditedGridTableCell()
    {
        var tree = MarkdownSyntaxTree.ParseText("+-------+\n| a[^1] |\n+-------+\n\n[^1]: note\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.Footnotes | MarkdownExtensions.GridTables });
        var content = Assert.IsType<MarkdownGridTableSyntax>(tree.GetRoot().Blocks[0]).Rows[0].Cells[0].Content;
        var edited = (MarkdownSyntaxTree)content.WithChangedText(SourceText.From("b[^1] c[^1]"));

        Assert.Equal("<p>b<a id=\"fnref:2\" href=\"#fn:1\" class=\"footnote-ref\"><sup>1</sup></a> c<a id=\"fnref:3\" href=\"#fn:1\" class=\"footnote-ref\"><sup>1</sup></a></p>\n", AllHtmlRenderers.ToHtml(edited));
        Assert.Equal("<p>a<a id=\"fnref:1\" href=\"#fn:1\" class=\"footnote-ref\"><sup>1</sup></a></p>\n", AllHtmlRenderers.ToHtml(content));
    }

    [Fact]
    public void FootnoteReferenceHasItsDefinition()
    {
        var root = MarkdownSyntaxTree.ParseText("See[^Note].\n\n[^note]: The *note*.\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.Footnotes }).GetRoot();
        var reference = root.DescendantNodes().OfType<MarkdownFootnoteReferenceSyntax>().Single();

        Assert.Equal("^Note", reference.Label);
        Assert.Same(root.Blocks[1], reference.Definition);
        Assert.Equal("^note", reference.Definition!.Label);
        Assert.Equal("The note.", reference.Definition.GetPlainText());
    }

    // The cases of 1.x: after an inline that is not text, attributes are for it; after text, for the block
    [Theory]
    [InlineData("# a {#x} b\n", "<h1 id=\"x\">a</h1>\n")]
    [InlineData("a `c`{.k} *e*{.m} <b>h</b>{.n} ![i](u){.o} t{.p}\n", "<p class=\"p\">a <code class=\"k\">c</code> <em class=\"m\">e</em> <b>h</b> <img src=\"u\" class=\"o\" alt=\"i\" /> t</p>\n")]
    [InlineData("- item {.x}\n- b\n", "<ul>\n<li>item</li>\n<li>b</li>\n</ul>\n")]
    [InlineData("```cs {.x #y}\ncode\n```\n", "<pre><code id=\"y\" class=\"x language-cs\">code\n</code></pre>\n")]
    [InlineData("{.z}\n```cs\ncode\n```\n", "<pre><code class=\"language-cs z\">code\n</code></pre>\n")]
    [InlineData("    code\n{.z}\n", "<pre><code>code\n</code></pre>\n<p class=\"z\"></p>\n")]
    [InlineData("{.a}\n\n# h\n", "<h1 class=\"a\">h</h1>\n")]
    [InlineData("a\n{.b}\nc\n", "<p>a\nc</p>\n")]
    [InlineData("[a{.x}](u)\n", "<p class=\"x\"><a href=\"u\">a</a></p>\n")]
    [InlineData("*{.c}\nA\n", "<p>*A</p>\n")]
    [InlineData("[l](u) {title=t}\n", "<p title=\"t\"><a href=\"u\">l</a></p>\n")]
    [InlineData("[l](u \"md\"){#i title=t onclick=x data-x=1 hidden}\n", "<p><a href=\"u\" id=\"i\" hidden=\"\" title=\"md\">l</a></p>\n")]
    [InlineData("[l](u){title=t}\n", "<p><a href=\"u\" title=\"t\">l</a></p>\n")]
    [InlineData("![real](x.png){alt=fake}\n", "<p><img src=\"x.png\" alt=\"real\" /></p>\n")]
    [InlineData("![real](x.png \"t\"){ALT=fake Title=u lang=fr}\n", "<p><img src=\"x.png\" lang=\"fr\" alt=\"real\" title=\"t\" /></p>\n")]
    [InlineData("a{#x .b lang=de}{#y .c lang=en lang=fr}\n", "<p id=\"y\" class=\"b c\" lang=\"de\">a</p>\n")]
    [InlineData("a{#y .c lang=en lang=fr}\n", "<p id=\"y\" class=\"c\" lang=\"en\">a</p>\n")]
    [InlineData("a{lang=en LANG=fr title=a title=b title=c title=d title=e title=f title=g title=h title=i}\n", "<p lang=\"en\" title=\"a\">a</p>\n")]
    [InlineData("$$ {.e}\nx\n$$\n", "<div class=\"math e\">")]
    [InlineData("a\n{#t}\n", "<p>a</p>\n")]
    [InlineData("Title\n{#t}\n---\n", "<h2 id=\"t\">Title\n</h2>\n")]
    [InlineData("a {#t}{#u}\n", "<p id=\"u\">a</p>\n")]
    [InlineData("*b* {#a}{#b}\n", "<p id=\"b\"><em>b</em></p>\n")]
    [InlineData("*{#a}b* **{#c}d**\n", "<p><em>b</em> <strong>d</strong></p>\n")]
    [InlineData("{#p .p}\n# H {#own .c}\n", "<h1 id=\"p\" class=\"c p\">H</h1>\n")]
    [InlineData("{#p}\n```{#own}\nx\n```\n", "<pre><code id=\"p\">x\n</code></pre>\n")]
    public void RendersGenericAttributes(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes | MarkdownExtensions.Mathematics });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Contains(expected, AllHtmlRenderers.ToHtml(tree), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("# a f\v")]
    [InlineData("# a{e=\"f\"}b f\v")]
    [InlineData("# a{e=\"f\"}\f")]
    public void HeadingWithGenericAttributes_EndsAtTheLastCharacterThatIsNotASpaceOrATab(string text)
    {
        // A vertical tab or a form feed at the end of the line is in the heading, with attributes or not, as in CommonMark
        var heading = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes }).GetRoot().DescendantNodes().OfType<MarkdownHeadingSyntax>().Single();

        Assert.Equal(text.Length, heading.Span.End);
    }

    [Fact]
    public void GenericAttributesHaveTheirTarget()
    {
        var root = MarkdownSyntaxTree.ParseText("[l](u){#i .c title=\"a b\" hidden}\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes }).GetRoot();
        var attributes = root.DescendantNodes().OfType<MarkdownGenericAttributesSyntax>().Single();

        Assert.Equal("i", attributes.Id);
        Assert.Equal(["c"], attributes.Classes.ToArray());
        Assert.Equal([new KeyValuePair<string, string?>("title", "a b"), new KeyValuePair<string, string?>("hidden", null)], attributes.Properties.ToArray());
        Assert.IsType<MarkdownLinkSyntax>(attributes.Target);
    }

    [Fact]
    public void AttributeFilterChoosesTheAttributesToWrite()
    {
        var tree = MarkdownSyntaxTree.ParseText("a{#i data-x=1 onclick=y}\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes });

        var html = AllHtmlRenderers.ToHtml(tree, new MarkdownHtmlRendererOptions { AttributeFilter = name => name.StartsWith("data-", StringComparison.Ordinal) });

        Assert.Equal("<p id=\"i\" data-x=\"1\">a</p>\n", html);
    }

    [Fact]
    public void ReadmeExample_AutoIdentifiers()
    {
        #region MarkdownSyntaxTree_AutoIdentifiers
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.AutoIdentifiers };
        var tree = MarkdownSyntaxTree.ParseText("# Getting started\n\nSee [Getting started].\n\n# Getting started\n", options);

        // The second heading with the same text gets a suffix, and the link without definition links to the last heading
        var headings = tree.GetRoot().Blocks.OfType<MarkdownHeadingSyntax>().ToList();
        Assert.Equal("getting-started", headings[0].Identifier);
        Assert.Equal("getting-started-1", headings[1].Identifier);
        Assert.Equal("<p>See <a href=\"#getting-started-1\">Getting started</a>.</p>", MarkdownHtmlRenderer.ToHtml(tree).Split('\n')[1]);
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Theory]
    [InlineData("# a *b* `c` [d](u) ![e](i) <x>f</x> &amp; g\\_\n", "a-b-c-d-e-f-g")]
    [InlineData("# 1.0 & ^ % *\n# 1.0 & ^ % *\n", "section,section-1")]
    [InlineData("# a\n# a-1\n# a\n# a\n", "a,a-1,a-2,a-3")]
    [InlineData("# a {#x}\n# a\n", "x,a")]
    [InlineData("{#p}\n# a {#x}\n", "p")]
    [InlineData("Title\n{#t}\n---\n", "t")]
    [InlineData("# $x$ y[^1] *[A]\n\n[^1]: # z\n\n# w\n", "y-a,z,w")]
    [InlineData("> # Quoted\n- # Listed\n", "quoted,listed")]
    [InlineData("# a {#b}\n# b\n# b\n", "b,b-1,b-2")]
    [InlineData("{#a}\nP\n\n# a\n", "a-1")]
    public void HeadingsHaveIdentifiers(string text, string expected)
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.AutoIdentifiers | MarkdownExtensions.GenericAttributes | MarkdownExtensions.Mathematics | MarkdownExtensions.Footnotes | MarkdownExtensions.Abbreviations };
        var root = MarkdownSyntaxTree.ParseText(text, options).GetRoot();

        Assert.Equal(expected, string.Join(',', root.DescendantNodes().OfType<MarkdownHeadingSyntax>().Select(heading => heading.Identifier)));
    }

    // The headings of the grid table cells get their identifiers in the order of the text, with the ones of the document
    [Theory]
    [InlineData("# h\n\n+-----+\n| # h |\n+-----+\n\n# h\n", "<h1 id=\"h\">h</h1>\n<table>\n<col style=\"width:100%\" />\n<tbody>\n<tr>\n<td><h1 id=\"h-1\">h</h1>\n</td>\n</tr>\n</tbody>\n</table>\n<h1 id=\"h-2\">h</h1>\n")]
    [InlineData("+-----------+\n| # h {#x}  |\n+-----------+\n\n# x\n", "<h1 id=\"x\">h</h1>\n</td>\n</tr>\n</tbody>\n</table>\n<h1 id=\"x-1\">x</h1>\n")]
    public void GridTableCellHeadingIdentifiersAreUniqueInTheDocument(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.AutoIdentifiers | MarkdownExtensions.GenericAttributes | MarkdownExtensions.GridTables });

        Assert.EndsWith(expected, AllHtmlRenderers.ToHtml(tree), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(MarkdownAutoIdentifierOptions.Default, "# Ærø Café\n[Ærø Café]\n", "<h1 id=\"aeroe-cafe\">Ærø Café</h1>\n<p><a href=\"#aeroe-cafe\">Ærø Café</a></p>\n")]
    [InlineData(MarkdownAutoIdentifierOptions.None, "# Ærø Café\n[Ærø Café]\n", "<h1 id=\"ærø-café\">Ærø Café</h1>\n<p>[Ærø Café]</p>\n")]
    [InlineData(MarkdownAutoIdentifierOptions.GitHub | MarkdownAutoIdentifierOptions.AutoLink, "# 3. Ærø\n[3. Ærø]\n", "<h1 id=\"3-ærø\">3. Ærø</h1>\n<p><a href=\"#3-%C3%A6r%C3%B8\">3. Ærø</a></p>\n")]
    public void AutoIdentifierOptionsChooseTheIdentifiers(MarkdownAutoIdentifierOptions autoIdentifierOptions, string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.AutoIdentifiers, AutoIdentifierOptions = autoIdentifierOptions });

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
    }

    [Theory]
    [InlineData("[Heading]\n# Heading\n", "<p><a href=\"#heading\">Heading</a></p>")]
    [InlineData("[text][Heading]\n# Heading\n", "<p><a href=\"#heading\">text</a></p>")]
    [InlineData("![alt][Heading]\n# Heading\n", "<p><img src=\"#heading\" alt=\"alt\" /></p>")]
    [InlineData("[Heading]\n# Heading\n[heading]: /url\n", "<p><a href=\"/url\">Heading</a></p>")]
    [InlineData("[outer [Heading]](/u)\n# Heading\n", "<p><a href=\"/u\">outer [Heading]</a></p>")]
    [InlineData("[[a](b) [Heading]](c)\n# Heading\n", "<p>[<a href=\"b\">a</a> <a href=\"#heading\">Heading</a>](c)</p>")]
    [InlineData("[]\n#\n", "<p>[]</p>")]
    [InlineData("[x y]\n\nx {.c} y\n===\n", "<p><a href=\"#x-y\">x y</a></p>")]
    [InlineData("[x]\n# x {#i}\n", "<p><a href=\"#i\">x</a></p>")]
    [InlineData("[Line one]\n\nLine one\nline two\n===\n", "<p><a href=\"#line-one-line-two\">Line one</a></p>")]
    public void ReferenceLinksLinkToHeadings(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.AutoIdentifiers | MarkdownExtensions.GenericAttributes });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.StartsWith(expected, AllHtmlRenderers.ToHtml(tree), StringComparison.Ordinal);
    }

    [Fact]
    public void LinkToAHeadingHasTheHeading()
    {
        var root = MarkdownSyntaxTree.ParseText("[Intro]\n\n## Intro\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.AutoIdentifiers }).GetRoot();
        var link = root.DescendantNodes().OfType<MarkdownLinkSyntax>().Single();

        Assert.Null(link.Definition);
        Assert.Same(root.Blocks[1], link.Heading);
        Assert.Equal("#intro", link.Destination);
        Assert.Null(link.Title);
    }

    [Fact]
    public void HeadingHasNoIdentifierWithoutTheExtension()
    {
        var heading = Assert.IsType<MarkdownHeadingSyntax>(MarkdownSyntaxTree.ParseText("# a\n").GetRoot().Blocks.Single());

        Assert.Null(heading.Identifier);
    }

    [Theory]
    [InlineData("Header identifiers in HTML", "header-identifiers-in-html")]
    [InlineData("* Dogs*?--in *my* house?", "dogs-in-my-house")]
    [InlineData("[HTML], [S5], or [RTF]?", "html-s5-or-rtf")]
    [InlineData("3. Applications", "applications")]
    [InlineData("33", "")]
    [InlineData("zeilenumbrüche", "zeilenumbrüche")]
    [InlineData("Straße", "straße")]
    [InlineData("Íslandsbanki", "íslandsbanki")]
    [InlineData("一二三四五", "一二三四五")]
    [InlineData("一,-b", "一-b")]
    [InlineData("-æ5el", "æ5el")]
    [InlineData("-frø-", "frø")]
    [InlineData("-fr-ø", "fr-ø")]
    [InlineData("b#r", "br")]
    [InlineData("b%r", "br")]
    [InlineData("b{r", "br")]
    [InlineData(@"b\r", "br")]
    [InlineData("Requirement 😀", "requirement")]
    public void IdentifierKeepsLetters(string text, string expected)
    {
        Assert.Equal(expected, HeadingIdentifier.Create(text, MarkdownAutoIdentifierOptions.None));
    }

    [Theory]
    [InlineData("a c", "a-c")]
    [InlineData("a,c", "ac")]
    [InlineData("a--", "a")]
    [InlineData("a..d", "a.d")]
    [InlineData("a  d", "a-d")]
    [InlineData("-bc", "bc")]
    [InlineData("a-.-", "a")]
    [InlineData("bΘr", "br")]
    [InlineData("四五", "")]
    [InlineData("bár", "bar")]
    [InlineData("àrrivé", "arrive")]
    [InlineData("Straße", "strasse")]
    [InlineData("Ærø", "aeroe")]
    [InlineData("Þór Ðað", "thor-dad")]
    [InlineData("äöüÄÖÜåÅ", "aouaouaa")]
    [InlineData("1,-b", "b")]
    [InlineData("b1,-", "b1")]
    [InlineData("пристаням_стремятся_", "")]
    public void IdentifierOnlyHasAscii(string text, string expected)
    {
        Assert.Equal(expected, HeadingIdentifier.Create(text, MarkdownAutoIdentifierOptions.AllowOnlyAscii));
    }

    [Theory]
    [RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData("schön", "schon")]
    [InlineData("grüßen", "grussen")]
    [InlineData("Íslandsbanki", "islandsbanki")]
    public void IdentifierOnlyHasAsciiWithoutTheAccentsOfDecomposedLetters(string text, string expected)
    {
        Assert.Equal(expected, HeadingIdentifier.Create(text, MarkdownAutoIdentifierOptions.AllowOnlyAscii));
    }

    [Theory]
    [InlineData("* Dogs*?--in *my* house?", "-dogs--in-my-house")]
    [InlineData("3. Applications", "3-applications")]
    [InlineData("33", "33")]
    [InlineData("हिन्दी भाषा", "हिन्दी-भाषा")]
    [InlineData("\U0001D400bc \U00020000", "\U0001D400bc-\U00020000")]
    [InlineData("a\u00B2b\u203Fc\u00BD", "ab\u203Fc")]
    public void IdentifierIsMadeAsGitHubMakesIt(string text, string expected)
    {
        Assert.Equal(expected, HeadingIdentifier.Create(text, MarkdownAutoIdentifierOptions.GitHub));
    }

    [Fact]
    public void IdentifierIgnoresInvalidCodePoints()
    {
        // Built in code: the strings of InlineData go through UTF-8, which replaces a lone surrogate
        Assert.Equal("ab-c", HeadingIdentifier.Create("a\uFFFEb c", MarkdownAutoIdentifierOptions.AllowOnlyAscii));
        Assert.Equal("ab-c", HeadingIdentifier.Create("a\uD800b c\uFDD0", MarkdownAutoIdentifierOptions.AllowOnlyAscii));
    }

    [Fact]
    public void ReadmeExample_CustomContainers()
    {
        #region MarkdownSyntaxTree_CustomContainers
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.CustomContainers };
        var tree = MarkdownSyntaxTree.ParseText(":::warning Read this\nThis is ::important::.\n:::\n", options);

        var container = Assert.IsType<MarkdownCustomContainerSyntax>(tree.GetRoot().Blocks.Single());
        Assert.Equal("warning", container.Name);
        Assert.Equal("Read this", container.Arguments);
        Assert.Equal("<div class=\"warning\"><p>This is <span>important</span>.</p>\n</div>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Theory]
    [InlineData("::::outer\n:::inner\nx\n:::\n::::\n", "<div class=\"outer\">\n<div class=\"inner\"><p>x</p>\n</div>\n</div>\n")]
    [InlineData(":::a\n:::b\nx\n:::\n:::\n", "<div class=\"a\">\n<div class=\"b\"><p>x</p>\n</div>\n</div>\n<div></div>\n")]
    [InlineData(":::note\n```\n:::\n```\n", "<div class=\"note\">\n<pre><code></code></pre>\n</div>\n<pre><code></code></pre>\n")]
    [InlineData(":::x\n# H\n---\n:::\n", "<div class=\"x\"><h1>H</h1>\n<hr />\n</div>\n")]
    [InlineData(":::x\n- a\n:::\n", "<div class=\"x\">\n<ul>\n<li>a</li>\n</ul>\n</div>\n")]
    [InlineData("   :::x\n   y\n   :::\n", "<div class=\"x\"><p>y</p>\n</div>\n")]
    [InlineData("    :::x\n", "<pre><code>:::x\n</code></pre>\n")]
    [InlineData("para\n:::x\ny\n", "<p>para</p>\n<div class=\"x\"><p>y</p>\n</div>\n")]
    [InlineData(":::a&amp;b\\* args\n", "<div class=\"a&amp;b*\"></div>\n")]
    [InlineData("::\nx\n", "<p>::\nx</p>\n")]
    [InlineData("- :::x\n  a\n\n  b\n  :::\n- c\n", "<li>\n<div class=\"x\"><p>a</p>\n<p>b</p>\n</div>\n</li>\n<li>\n<p>c</p>\n</li>")]
    [InlineData("- :::x\n  a\n\n  b\n  :::\n", "<li>\n<div class=\"x\">ab</div>\n</li>")]
    [InlineData("- :::x\n  - a\n\n    b\n  :::\n- c\n", "<li>c</li>")]
    [InlineData("std::vector::push_back ::*a*::\n", "<p>std<span>vector</span>push_back <span><em>a</em></span></p>\n")]
    [InlineData("::a::{.k} :::b:::\n", "<p><span class=\"k\">a</span> :<span>b</span>:</p>\n")]
    public void RendersCustomContainers(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.CustomContainers | MarkdownExtensions.GenericAttributes });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Contains(expected, AllHtmlRenderers.ToHtml(tree), StringComparison.Ordinal);
    }

    [Fact]
    public void CustomContainerHasItsFences()
    {
        var root = MarkdownSyntaxTree.ParseText("> ::::tip {.x}\n> # a\n> ::::\n\n:::open\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.CustomContainers | MarkdownExtensions.GenericAttributes }).GetRoot();
        var containers = root.DescendantNodes().OfType<MarkdownCustomContainerSyntax>().ToList();

        Assert.Equal("::::", containers[0].OpeningFenceToken.Text);
        Assert.Equal("::::", containers[0].ClosingFenceToken.Text);
        Assert.Equal("tip", containers[0].Name);
        Assert.Equal("", containers[0].Arguments);
        Assert.IsType<MarkdownHeadingSyntax>(containers[0].Blocks.Single());
        Assert.Equal(0, containers[1].ClosingFenceToken.RawKind);
        Assert.Empty(containers[1].Blocks);
    }

    [Fact]
    public void ReadmeExample_DefinitionLists()
    {
        #region MarkdownSyntaxTree_DefinitionLists
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.DefinitionLists };
        var tree = MarkdownSyntaxTree.ParseText("Apple\nPear\n:   A fruit.\n:   A tree.\n", options);

        // The lines of the paragraph before the marker are the terms, and a marker after a definition starts another one
        var list = Assert.IsType<MarkdownDefinitionListSyntax>(tree.GetRoot().Blocks.Single());
        Assert.Equal(["Apple", "Pear"], list.Items[0].Terms.Select(term => term.GetPlainText()).ToArray());
        Assert.Empty(list.Items[1].Terms);
        Assert.Equal("<dl>\n<dt>Apple</dt>\n<dt>Pear</dt>\n<dd>A fruit.</dd>\n<dd>A tree.</dd>\n</dl>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Theory]
    [InlineData("T\n:   a\n\n:   b\n", "<dd><p>a</p>\n</dd>\n<dd>b</dd>")]
    [InlineData("T\n:   a\n\n", "<dd><p>a</p>\n</dd>")]
    [InlineData("T\n:   a\n\nnext\n", "<dd>a</dd>\n</dl>\n<p>next</p>\n")]
    [InlineData("p\n\nT\n:   a\n    > q\n", "<dd>\n<p>a</p>\n<blockquote>")]
    [InlineData("T\n:   a\n    > q\n", "<dd><p>a</p>\n<blockquote>")]
    [InlineData("T\n:   a\n# h\n", "<dd><p>a</p>\n<h1>h</h1>\n</dd>")]
    [InlineData("T\n:   * a\n# h\n", "</ul>\n</dd>\n</dl>\n<h1>h</h1>")]
    [InlineData("T\n:   > q\nlazy\n", "<p>q\nlazy</p>")]
    [InlineData("T\n:  x\n", "<dt>T</dt>\n<dd>x</dd>")]
    [InlineData("T\n: x\n", "<dt>T</dt>\n<dd>x</dd>")]
    [InlineData("T\n:\tx\n", "<dt>T</dt>\n<dd>x</dd>")]
    [InlineData("T\n:x\n", "<p>T\n:x</p>")]
    [InlineData("T\n:\n", "<p>T\n:</p>")]
    [InlineData("T\n   :x\n", "<p>T\n:x</p>")]
    [InlineData("T\n   : x\n", "<dt>T</dt>\n<dd>x</dd>")]
    [InlineData("T\n\n    : code\n", "<pre><code>: code\n</code></pre>")]
    [InlineData("Term\n\n\n~   def\n", "<dt>Term</dt>\n<dd>def</dd>")]
    [InlineData("T \n:   d\n", "<dt>T </dt>")]
    [InlineData("[a]: /u\nT\n:   d\n\n[a]\n", "<dt>[a]: /u</dt>\n<dt>T</dt>\n<dd>d</dd>\n</dl>\n<p>[a]</p>")]
    [InlineData("A\n:   1\n\nB\n:   2\n", "<dd>1</dd>\n<dt>B</dt>\n<dd>2</dd>\n</dl>")]
    [InlineData("- T\n  :   a\n- b\n", "<li>\n<dl>\n<dt>T</dt>\n<dd>a</dd>\n</dl>\n</li>")]
    [InlineData("T {.t}\n:   d\n", "<dt class=\"t\">T</dt>")]
    [InlineData("[foo]: /url\n===\nT\n:   d\n", "<p>===\nT\n:   d</p>")]
    [InlineData("[a]: /u\nx\n\n:   b\n", "<p>x</p>\n<p>:   b</p>")]
    public void RendersDefinitionLists(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.DefinitionLists | MarkdownExtensions.GenericAttributes });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Contains(expected, AllHtmlRenderers.ToHtml(tree), StringComparison.Ordinal);
    }

    [Fact]
    public void DefinitionHasItsMarkerAndBlocks()
    {
        var item = MarkdownSyntaxTree.ParseText("T\n~   a\n\n    b\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.DefinitionLists }).GetRoot().DescendantNodes().OfType<MarkdownDefinitionItemSyntax>().Single();

        Assert.Equal("~", item.MarkerToken.Text);
        Assert.Equal("T", item.Terms.Single().GetPlainText());
        Assert.Equal(["a", "b"], item.Blocks.Select(block => block.GetPlainText()).ToArray());
    }

    [Fact]
    public void ReadmeExample_ListExtras()
    {
        #region MarkdownSyntaxTree_ListExtras
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.ListExtras };
        var tree = MarkdownSyntaxTree.ParseText("iv. Four\nv. Five\n", options);

        var list = Assert.IsType<MarkdownListSyntax>(tree.GetRoot().Blocks.Single());
        Assert.Equal(MarkdownOrderedListStyle.LowerRoman, list.OrderedStyle);
        Assert.Equal(4, list.StartNumber);
        Assert.Equal("<ol type=\"i\" start=\"4\">\n<li>Four</li>\n<li>Five</li>\n</ol>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Theory]
    [InlineData("text\nb. item\n", "<p>text</p>\n<ol type=\"a\" start=\"2\">")]
    [InlineData("a. x\ni. y\n", "<ol type=\"a\">\n<li>x</li>\n<li>y</li>\n</ol>")]
    [InlineData("a. x\ni) y\n", "<ol type=\"a\" start=\"9\">\n<li>y</li>")]
    [InlineData("- a\n i. b\n", "<ol type=\"a\" start=\"9\">")]
    [InlineData("a.\nvi. six\n", "<ol type=\"i\" start=\"6\">")]
    [InlineData("X) ten\n", "<ol type=\"I\" start=\"10\">")]
    [InlineData("ab. no\n", "<p>ab. no</p>")]
    [InlineData("text\nc.\n", "<p>text\nc.</p>")]
    public void RendersListExtras(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.ListExtras });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Contains(expected, AllHtmlRenderers.ToHtml(tree), StringComparison.Ordinal);
    }

    [Fact]
    public void BulletListHasNoOrderedStyle()
    {
        var list = Assert.IsType<MarkdownListSyntax>(MarkdownSyntaxTree.ParseText("- a\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.ListExtras }).GetRoot().Blocks.Single());

        Assert.Null(list.OrderedStyle);
        Assert.Null(list.StartNumber);
        Assert.Equal(MarkdownOrderedListStyle.Numbers, Assert.IsType<MarkdownListSyntax>(MarkdownSyntaxTree.ParseText("3. a\n").GetRoot().Blocks.Single()).OrderedStyle);
    }

    [Fact]
    public void ReadmeExample_SmartyPants()
    {
        #region MarkdownSyntaxTree_SmartyPants
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.SmartyPants };
        var tree = MarkdownSyntaxTree.ParseText("\"Wait...\" -- it is 'done'\n", options);

        Assert.Equal("<p>&ldquo;Wait&hellip;&rdquo; &ndash; it is &lsquo;done&rsquo;</p>\n", MarkdownHtmlRenderer.ToHtml(tree));

        // The renderer can write other text, such as the characters themselves
        var french = new MarkdownHtmlRendererOptions
        {
            SmartyPants = new Dictionary<MarkdownSmartyPant, string>
            {
                [MarkdownSmartyPant.LeftDoubleQuote] = "\u00AB\u00A0",
                [MarkdownSmartyPant.RightDoubleQuote] = "\u00A0\u00BB",
            },
        };
        Assert.Equal("<p>\u00AB\u00A0Wait&hellip;\u00A0\u00BB &ndash; it is &lsquo;done&rsquo;</p>\n", MarkdownHtmlRenderer.ToHtml(tree, french));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
        _ = AllHtmlRenderers.ToHtml(tree, french);
    }

    [Theory]
    [InlineData("<<a>> x<<b>>\n", "<p>&laquo;a&raquo; x&lt;<b>&gt;</p>\n")]
    [InlineData("''a'' 'b \"c' d\"\n", "<p>&ldquo;a&rdquo; &lsquo;b &quot;c&rsquo; d&quot;</p>\n")]
    [InlineData("a...b ...c d...\n", "<p>a...b ...c d&hellip;</p>\n")]
    [InlineData("a--b---c----d \\--- `--`\n", "<p>a&ndash;b&mdash;c&mdash;-d -&ndash; <code>--</code></p>\n")]
    [InlineData("*'a'* ![\"i\" <b>](u)\n", "<p><em>&lsquo;a&rsquo;</em> <img src=\"u\" alt=\"&ldquo;i&rdquo; &lt;b&gt;\" /></p>\n")]
    [InlineData("![*\"i\"* and [<b>](v)](u)\n", "<p><img src=\"u\" alt=\"&ldquo;i&rdquo; and &lt;b&gt;\" /></p>\n")]
    [InlineData("![a **'b'** c [d](e)](u)\n", "<p><img src=\"u\" alt=\"a &lsquo;b&rsquo; c d\" /></p>\n")]
    [InlineData("![a ~~'b'~~ [\"c\" <i>](e)](u)\n", "<p><img src=\"u\" alt=\"a ~~&lsquo;b&rsquo;~~ &ldquo;c&rdquo; &lt;i&gt;\" /></p>\n")]
    [InlineData("l'ami 'x\n", "<p>l'ami 'x</p>\n")]
    public void RendersSmartyPants(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.SmartyPants });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
    }

    [Fact]
    public void SmartyPantTokensHaveTheirCharacter()
    {
        var root = MarkdownSyntaxTree.ParseText("# \"a\" -- b\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.SmartyPants | MarkdownExtensions.AutoIdentifiers }).GetRoot();
        var tokens = root.DescendantTokens().Where(token => token.RawKind == (int)SyntaxKind.SmartyPantToken).ToList();

        Assert.Equal([MarkdownSmartyPant.LeftDoubleQuote, MarkdownSmartyPant.RightDoubleQuote, MarkdownSmartyPant.EnDash], tokens.Select(token => (MarkdownSmartyPant)(int)token.Value!).ToArray());
        Assert.Equal("\u201Ca\u201D \u2013 b", root.GetPlainText());

        // Markdig leaves the characters of SmartyPants out of the identifier
        Assert.Equal("a-b", Assert.IsType<MarkdownHeadingSyntax>(root.Blocks.Single()).Identifier);
    }

    [Fact]
    public void ReadmeExample_Emoji()
    {
        #region MarkdownSyntaxTree_Emoji
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Emoji };
        Assert.Equal("<p>Ship it \U0001F680 :)</p>\n", MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText("Ship it :rocket: :)\n", options with { EmojiMapping = MarkdownEmojiMapping.DefaultWithoutSmileys })));

        // A mapping of its own: shortcodes, and smileys for them
        var mapping = new MarkdownEmojiMapping(new Dictionary<string, string> { [":ok:"] = "\u2705" }, new Dictionary<string, string> { ["(y)"] = ":ok:" });
        Assert.Equal("<p>\u2705 \u2705 :rocket:</p>\n", MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText(":ok: (y) :rocket:\n", options with { EmojiMapping = mapping })));

        // The default shortcodes, with a few of the default smileys: -> stays as it is
        var smileys = new[] { ":)", ";)" }.ToDictionary(smiley => smiley, smiley => MarkdownEmojiMapping.Default.Smileys[smiley], StringComparer.Ordinal);
        var fewSmileys = new MarkdownEmojiMapping(MarkdownEmojiMapping.Default.Shortcodes, smileys);
        Assert.Equal("<p>\U0001F680 \U0001F603 -&gt; b</p>\n", MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText(":rocket: :) -> b\n", options with { EmojiMapping = fewSmileys })));
        #endregion

        _ = AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText("Ship it :rocket: :)\n", options with { EmojiMapping = MarkdownEmojiMapping.DefaultWithoutSmileys }));
        _ = AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(":ok: (y) :rocket:\n", options with { EmojiMapping = mapping }));
        _ = AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(":rocket: :) -> b\n", options with { EmojiMapping = fewSmileys }));
    }

    [Fact]
    public void Emoji_SmileyThatIsAPrefixOfAMarkdigAutolink()
    {
        // The prefix is not an autolink after ")", but it is still a smiley
        var mapping = new MarkdownEmojiMapping(new Dictionary<string, string> { [":ok:"] = "\u2705" }, new Dictionary<string, string> { ["www."] = ":ok:" });
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Emoji | MarkdownExtensions.MarkdigAutolinks, EmojiMapping = mapping };
        Assert.Equal("<p>a)\u2705</p>\n", AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText("a)www.\n", options)));
    }

    [Theory]
    [InlineData("a :) and :angry:\n", "<p>a \U0001F603 and \U0001F620</p>\n")]
    [InlineData("not:) x:angry:x\n", "<p>not:) x:angry:x</p>\n")]
    [InlineData("]:) []:) [a]:)\n", "<p>\U0001F608 [\U0001F608 [a]\U0001F603</p>\n")]
    [InlineData("<3 -> <=> `:)` \\:)\n", "<p>\u2764\uFE0F \u2192 \u21D4 <code>:)</code> :)</p>\n")]
    [InlineData("a :* b *c :* d*\n", "<p>a \U0001F617 b <em>c :</em> d*</p>\n")]
    [InlineData("*:)*\n", "<p><em>\U0001F603</em></p>\n")]
    [InlineData(":thumbsup: :man_with_turban:\n", "<p>\U0001F44D \U0001F473\u200D\u2642\uFE0F</p>\n")]
    [InlineData("a :-* b X-) c :-| d\n", "<p>a \U0001F617 b \U0001F606 c \U0001F610 d</p>\n")]
    [InlineData(":p :-s :Z :@\n", "<p>\U0001F61B \U0001F612 \U0001F612 \U0001F621</p>\n")]
    [InlineData("</3 <- =>\n", "<p>\U0001F494 \u2190 \u21D2</p>\n")]
    [InlineData("Use :param, :Dog and :p.\n", "<p>Use :param, :Dog and \U0001F61B.</p>\n")]
    public void RendersEmoji(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.Emoji });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
    }

    [Fact]
    public void EmojiIsAToken()
    {
        var paragraph = MarkdownSyntaxTree.ParseText("a :smile:\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.Emoji }).GetRoot().Blocks.Single();

        Assert.Equal(":smile:", paragraph.ChildTokens().Single(token => token.RawKind == (int)SyntaxKind.EmojiToken).Text);
        Assert.Equal("a \U0001F604", paragraph.GetPlainText());
        Assert.True(MarkdownEmojiMapping.Default.TryGetEmoji(":)", out var emoji));
        Assert.Equal("\U0001F603", emoji);
        Assert.Throws<ArgumentException>(() => new MarkdownEmojiMapping(new Dictionary<string, string>(), new Dictionary<string, string> { [":)"] = ":missing:" }));
    }

    [Fact]
    public void EmojiMappingExposesItsShortcodesAndSmileys()
    {
        Assert.Equal("\U0001F680", MarkdownEmojiMapping.Default.Shortcodes[":rocket:"]);
        Assert.Equal("→", MarkdownEmojiMapping.Default.Shortcodes[":custom_arrow_right:"]);
        Assert.Equal("\U0001F603", MarkdownEmojiMapping.Default.Shortcodes[MarkdownEmojiMapping.Default.Smileys[":)"]]);
        Assert.Equal(":custom_arrow_right:", MarkdownEmojiMapping.Default.Smileys["->"]);
        Assert.DoesNotContain(":)", MarkdownEmojiMapping.Default.Shortcodes);
        Assert.Empty(MarkdownEmojiMapping.DefaultWithoutSmileys.Smileys);
        Assert.HasCount(MarkdownEmojiMapping.Default.Shortcodes.Count, MarkdownEmojiMapping.DefaultWithoutSmileys.Shortcodes);

        var shortcodes = new Dictionary<string, string> { [":ok:"] = "\u2705" };
        var smileys = new Dictionary<string, string> { ["(y)"] = ":ok:" };
        var mapping = new MarkdownEmojiMapping(shortcodes, smileys);
        shortcodes[":ko:"] = "\u274C";
        smileys["(n)"] = ":ko:";

        Assert.Equal(":ok:", Assert.Single(mapping.Shortcodes).Key);
        Assert.Equal(new KeyValuePair<string, string>("(y)", ":ok:"), Assert.Single(mapping.Smileys));
        Assert.IsNotType<Dictionary<string, string>>(mapping.Shortcodes);
        Assert.IsNotType<Dictionary<string, string>>(mapping.Smileys);
    }

    [Theory]
    [InlineData(":a\nb:", ":)")]
    [InlineData(":a:", ":\r)")]
    public void EmojiMappingRejectsKeysWithLineEndings(string shortcode, string smiley)
    {
        // The inlines of a block are its lines without the markers of its containers: a key would match across them
        Assert.Throws<ArgumentException>(() => new MarkdownEmojiMapping(new Dictionary<string, string> { [shortcode] = "x", [":a:"] = "y" }, new Dictionary<string, string> { [smiley] = ":a:" }));
    }

    [Fact]
    public void EmojiMappingSmileysUseTheKeysOfShortcodes()
    {
        // The shortcodes ignore the case: the smileys are for the keys of Shortcodes, so that the mapping can be made again from them
        var shortcodes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [":OK:"] = "\u2705", [":yes:"] = "\u2705" };
        var mapping = new MarkdownEmojiMapping(shortcodes, new Dictionary<string, string> { ["(y)"] = ":ok:", ["(Y)"] = ":YES:" });

        Assert.Equal(":OK:", mapping.Smileys["(y)"]);
        Assert.Equal(":yes:", mapping.Smileys["(Y)"]);

        var copy = new MarkdownEmojiMapping(mapping.Shortcodes, mapping.Smileys);
        Assert.True(copy.TryGetEmoji("(y)", out var emoji));
        Assert.Equal("\u2705", emoji);
    }

    [Fact]
    public void DocumentationExample_Figures()
    {
        #region MarkdownSyntaxTree_Figures
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Figures };
        var tree = MarkdownSyntaxTree.ParseText("^^^\n![Logo](logo.png)\n^^^ The *logo*\n", options);

        var figure = Assert.IsType<MarkdownFigureSyntax>(tree.GetRoot().Blocks.Single());
        Assert.Equal("The logo", figure.Blocks.OfType<MarkdownFigureCaptionSyntax>().Single().GetPlainText());
        Assert.Equal("<figure>\n<p><img src=\"logo.png\" alt=\"Logo\" /></p>\n<figcaption>The <em>logo</em></figcaption>\n</figure>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void DocumentationExample_Footers()
    {
        #region MarkdownSyntaxTree_Footers
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Footers };
        var tree = MarkdownSyntaxTree.ParseText("> Simplicity is prerequisite for reliability.\n^^ Edsger W. Dijkstra\n", options);

        Assert.IsType<MarkdownFooterSyntax>(tree.GetRoot().Blocks[1]);
        Assert.Equal("<blockquote>\n<p>Simplicity is prerequisite for reliability.</p>\n</blockquote>\n<footer>Edsger W. Dijkstra</footer>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void DocumentationExample_Citations()
    {
        #region MarkdownSyntaxTree_Citations
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Citations };
        var tree = MarkdownSyntaxTree.ParseText("As \"\"The Pragmatic Programmer\"\" says.\n", options);

        var citation = tree.GetRoot().DescendantNodes().OfType<MarkdownEmphasisExtraSyntax>().Single();
        Assert.Equal(MarkdownEmphasisExtraStyle.Citation, citation.Style);
        Assert.Equal("<p>As <cite>The Pragmatic Programmer</cite> says.</p>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Theory]
    [InlineData("^^^ top\nx\n^^^ bottom\n", "<figure>\n<figcaption>top</figcaption>\n<p>x</p>\n<figcaption>bottom</figcaption>\n</figure>\n")]
    [InlineData("^^^^\n^^^\nx\n^^^^more\n", "<figure>\n<figure>\n<p>x</p>\n</figure>\n<figcaption>more</figcaption>\n</figure>\n")]
    [InlineData("^^^\n```\n^^^\n```\n", "<figure>\n<pre><code></code></pre>\n</figure>\n<pre><code></code></pre>\n")]
    [InlineData("^^ a\n^^ b\nlazy\n\nc\n", "<footer>a\nb\nlazy</footer>\n<p>c</p>\n")]
    [InlineData("^^ f\n^^ # h\n", "<footer>f<h1>h</h1>\n</footer>\n")]
    [InlineData("^^ > q\n", "<footer>\n<blockquote>\n<p>q</p>\n</blockquote>\n</footer>\n")]
    [InlineData("a \"\"b\"\" c\"\"d\"\"e\n", "<p>a <cite>b</cite> c&quot;&quot;d&quot;&quot;e</p>\n")]
    public void RendersFiguresFootersAndCitations(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.Figures | MarkdownExtensions.Footers | MarkdownExtensions.Citations });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
    }

    [Fact]
    public void FigureHasItsFencesAndCaptions()
    {
        var figure = Assert.IsType<MarkdownFigureSyntax>(MarkdownSyntaxTree.ParseText("^^^ A\nx\n^^^^ B\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.Figures }).GetRoot().Blocks.Single());

        Assert.Equal("^^^", figure.OpeningFenceToken.Text);
        Assert.Equal("^^^^", figure.ClosingFenceToken.Text);
        Assert.Equal(["A", "B"], figure.Blocks.OfType<MarkdownFigureCaptionSyntax>().Select(caption => caption.GetPlainText()).ToArray());
        Assert.Equal("^^", Assert.IsType<MarkdownFooterSyntax>(MarkdownSyntaxTree.ParseText("^^ f\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.Footers }).GetRoot().Blocks.Single()).MarkerToken.Text);
    }

    // As cmark-gfm: once a table has completed its short rows with more than 0x80000 empty cells, its next line is a paragraph
    [Theory]
    [InlineData("x", 525)]
    [InlineData("x|y", 526)]
    public void GfmTableLimitsTheEmptyCellsOfItsShortRows(string row, int expectedRowCount)
    {
        var text = string.Join('|', Enumerable.Repeat("a", 1000)) + "\n" + string.Join('|', Enumerable.Repeat("-", 1000)) + "\n" + string.Concat(Enumerable.Repeat(row + "\n", 600));
        var tree = MarkdownSyntaxTree.ParseText(text, MarkdownParseOptions.GitHubFlavored);

        Assert.Equal(text, tree.GetRoot().ToFullString());
        var blocks = tree.GetRoot().Blocks;
        Assert.HasCount(2, blocks);
        Assert.HasCount(expectedRowCount, Assert.IsType<MarkdownTableSyntax>(blocks[0]).Rows);
        Assert.IsType<MarkdownParagraphSyntax>(blocks[1]);
    }

    [Fact]
    public void ParsesPipeTables()
    {
        #region MarkdownSyntaxTree_PipeTables
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables };
        var tree = MarkdownSyntaxTree.ParseText("Fruits:\n| Name | Price |\n|:-----|------:|\n| Apple | 1 | each\n", options);
        var table = tree.GetRoot().Blocks.OfType<MarkdownTableSyntax>().Single();

        Assert.True(table.IsPipeTable);
        Assert.Equal([MarkdownTableAlignment.Left, MarkdownTableAlignment.Right], table.Alignments);
        Assert.Equal(["Apple", "1", "each"], table.Rows[0].Cells.Select(cell => cell.GetPlainText()));
        Assert.Equal("<p>Fruits:</p>\n<table>\n<thead>\n<tr>\n<th align=\"left\">Name</th>\n<th align=\"right\">Price</th>\n<th align=\"right\"></th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td align=\"left\">Apple</td>\n<td align=\"right\">1</td>\n<td align=\"right\">each</td>\n</tr>\n</tbody>\n</table>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Theory]
    [InlineData("a | b\n-- | -:\n0 | 1 | 2\n", "<table>\n<thead>\n<tr>\n<th>a</th>\n<th align=\"right\">b</th>\n<th align=\"right\"></th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>0</td>\n<td align=\"right\">1</td>\n<td align=\"right\">2</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("Text\n| A |\n|---|\n| B |\nafter\n", "<p>Text</p>\n<table>\n<thead>\n<tr>\n<th>A</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>B</td>\n</tr>\n</tbody>\n</table>\n<p>after</p>\n")]
    [InlineData("a | b\n- | -\n`c|d` | [e|f](/u)\n", "<table>\n<thead>\n<tr>\n<th>a</th>\n<th>b</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td><code>c|d</code></td>\n<td><a href=\"/u\">e|f</a></td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("| A | B | C |\n||:---|---:|\n| 1 | 2 | 3 |\n", "<table>\n<thead>\n<tr>\n<th>A</th>\n<th align=\"left\">B</th>\n<th align=\"right\">C</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>1</td>\n<td align=\"left\">2</td>\n<td align=\"right\">3</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("a | b\n-|-\n0 | `|`\n", "<table>\n<thead>\n<tr>\n<th>a</th>\n<th>b</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>0</td>\n<td><code>|</code></td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("a |  `\n | ` \n", "<p>a |  `\n| `</p>\n")]
    [InlineData("| a\n| --\n", "<p>| a\n| --</p>\n")]
    [InlineData("a|b\n|\\-|-\n", "<table>\n<thead>\n<tr>\n<th>a</th>\n<th>b</th>\n</tr>\n</thead>\n</table>\n")]
    [InlineData("|||\n|||\n", "<p>|||\n|||</p>\n")]
    [InlineData("> a | b\n-|-\n", "<blockquote>\n<table>\n<thead>\n<tr>\n<th>a</th>\n<th>b</th>\n</tr>\n</thead>\n</table>\n</blockquote>\n")]
    [InlineData("- a | b\n- | -\n", "<ul>\n<li>a | b</li>\n<li>| -</li>\n</ul>\n")]
    [InlineData("a | b\n\\- | -\n", "<table>\n<thead>\n<tr>\n<th>a</th>\n<th>b</th>\n</tr>\n</thead>\n</table>\n")]
    public void RendersPipeTables(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
    }

    [Theory]
    [InlineData("a | b{.x}\n-|-\n", "<table class=\"x\">\n<thead>\n<tr>\n<th>a</th>\n<th>b</th>\n</tr>\n</thead>\n</table>\n")]
    [InlineData("a | b\n-|-{.x}\nc|d\n", "<table class=\"x\">\n<thead>\n<tr>\n<th>a</th>\n<th>b</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>c</td>\n<td>d</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("| a |{.c}\n|---|\n| b |\n", "<table>\n<thead>\n<tr>\n<th>a</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>b</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("|{.center}\nA paragraph\n", "<p>|\nA paragraph</p>\n")]
    [InlineData("a | b\n-- | {e=\"f\n\"}--!\n", "<p>a | b\n-- | --!</p>\n")]
    [InlineData("a | b\n-- | {e=\"f\n\"} --\nc | d\n", "<table>\n<thead>\n<tr>\n<th>a</th>\n<th>b</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>c</td>\n<td>d</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("|a|b|\n        {.x}|-|-|\n", "<table>\n<thead>\n<tr>\n<th>a</th>\n<th>b</th>\n</tr>\n</thead>\n</table>\n")]
    public void RendersTheGenericAttributesOfPipeTables(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables | MarkdownExtensions.GenericAttributes });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));

        // The delimiter row of a table, whose attributes can span lines, has a column for each delimiter
        foreach (var table in tree.GetRoot().Blocks.OfType<MarkdownTableSyntax>())
        {
            Assert.HasCount(table.DelimiterRow!.DelimiterTokens.Length, table.Alignments);
        }
    }

    [Fact]
    public void PipeTableHasItsRowsAndAlignments()
    {
        // The pipe tables replace the tables of GFM, and a cell of the delimiter row can be empty
        var table = Assert.IsType<MarkdownTableSyntax>(MarkdownSyntaxTree.ParseText("| a | b | c |\n| :-: | | -- |\n| `x\\|y` |\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.Tables | MarkdownExtensions.PipeTables }).GetRoot().Blocks.Single());

        Assert.True(table.IsPipeTable);
        Assert.Equal(SyntaxKind.PipeTable, table.Kind());
        Assert.Equal([MarkdownTableAlignment.Center, MarkdownTableAlignment.None, MarkdownTableAlignment.None], table.Alignments);
        Assert.HasCount(2, table.DelimiterRow!.DelimiterTokens);
        Assert.HasCount(4, table.DelimiterRow!.PipeTokens);
        Assert.Equal(["a", "b", "c"], table.HeaderRow!.Cells.Select(cell => cell.GetPlainText()));

        // A backslash escapes a pipe as anywhere else
        Assert.Equal("x\\|y", table.Rows.Single().DescendantNodes().OfType<MarkdownCodeSpanSyntax>().Single().Code);
        Assert.False(Assert.IsType<MarkdownTableSyntax>(MarkdownSyntaxTree.ParseText("| a |\n|---|\n", MarkdownParseOptions.GitHubFlavored).GetRoot().Blocks.Single()).IsPipeTable);
    }

    [Fact]
    public void ReadsPipeTablesWithTheOptions()
    {
        #region MarkdownSyntaxTree_PipeTableOptions
        // The first row gives the number of columns, and the dashes the widths of the columns
        var options = new MarkdownParseOptions
        {
            Extensions = MarkdownExtensions.PipeTables,
            PipeTableOptions = new MarkdownPipeTableOptions { UseHeaderForColumnCount = true, InferColumnWidthsFromSeparator = true },
        };
        var tree = MarkdownSyntaxTree.ParseText("Name | Price\n:---|------:\nApple | 1 | each\n", options);

        Assert.Equal("<table>\n<col style=\"width:33.33%\" />\n<col style=\"width:66.67%\" />\n<thead>\n<tr>\n<th align=\"left\">Name</th>\n<th align=\"right\">Price</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td align=\"left\">Apple</td>\n<td align=\"right\">1</td>\n</tr>\n</tbody>\n</table>\n", MarkdownHtmlRenderer.ToHtml(tree));

        // A table without a delimiter row has no header row
        options = new MarkdownParseOptions
        {
            Extensions = MarkdownExtensions.PipeTables,
            PipeTableOptions = new MarkdownPipeTableOptions { RequireHeaderSeparator = false },
        };
        tree = MarkdownSyntaxTree.ParseText("a | b\nc | d\n", options);
        var table = tree.GetRoot().Blocks.OfType<MarkdownTableSyntax>().Single();

        Assert.Null(table.HeaderRow);
        Assert.Null(table.DelimiterRow);
        Assert.HasCount(2, table.Rows);
        Assert.Equal("<table>\n<tbody>\n<tr>\n<td>a</td>\n<td>b</td>\n</tr>\n<tr>\n<td>c</td>\n<td>d</td>\n</tr>\n</tbody>\n</table>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    // A table without a delimiter row must end the paragraph, and the lines before its first pipe are a paragraph
    [Theory]
    [InlineData("a | b\nc | d\ne\n", "<p>a | b\nc | d\ne</p>\n")]
    [InlineData("x\na | b\n", "<p>x</p>\n<table>\n<tbody>\n<tr>\n<td>a</td>\n<td>b</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("a | b\n-|-\nc\n", "<table>\n<thead>\n<tr>\n<th>a</th>\n<th>b</th>\n</tr>\n</thead>\n</table>\n<p>c</p>\n")]
    public void ReadsPipeTablesWithoutDelimiterRow(string text, string expected)
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables, PipeTableOptions = new MarkdownPipeTableOptions { RequireHeaderSeparator = false } };

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(text, options)));
    }

    [Fact]
    public void PipeTableRowAfterAttributesBeforeALinkThatSpansLines()
    {
        // The link spans the two lines: the attributes of the first line are not in the second row
        const string Text = "{}[|\n]()|";
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables | MarkdownExtensions.GenericAttributes, PipeTableOptions = new MarkdownPipeTableOptions { RequireHeaderSeparator = false } };

        var tree = MarkdownSyntaxTree.ParseText(Text, options);

        Assert.Equal(Text, tree.GetRoot().ToFullString());
        Assert.NotEmpty(AllHtmlRenderers.ToHtml(tree));
    }

    // As Markdig, the empty cells that complete the short rows are limited in a document: the rows of a table that would exceed
    // the limit keep their cells
    [Theory]
    [InlineData(500, 1000)]
    [InlineData(600, 1)]
    public void LimitsTheCellsThatCompleteTheRows(int rowCount, int cellsPerRow)
    {
        var text = string.Concat(Enumerable.Repeat("|a", 1000)) + "|\n" + string.Concat(Enumerable.Repeat("|-", 1000)) + "|\n" + string.Concat(Enumerable.Repeat("|x\n", rowCount));
        var html = AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables }));

        Assert.Equal(1000 + (rowCount * cellsPerRow), System.Text.RegularExpressions.Regex.Count(html, "<t[hd]>", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void ParsesGridTables()
    {
        #region MarkdownSyntaxTree_GridTables
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GridTables };
        var tree = MarkdownSyntaxTree.ParseText("+-------+:------:+\n| Name  | Price  |\n+=======+========+\n| Apple | 1      |\n|       | each   |\n+-------+--------+\n| - Pear         |\n+-------+--------+\n", options);
        var table = Assert.IsType<MarkdownGridTableSyntax>(tree.GetRoot().Blocks.Single());

        Assert.Equal([MarkdownTableAlignment.None, MarkdownTableAlignment.Center], table.Columns.Select(column => column.Alignment));
        Assert.True(table.Rows[0].IsHeader);

        // The text of a cell is its lines between its pipes, which is a document of its own
        var price = table.Rows[1].Cells[1];
        Assert.Equal(" 1\n each", price.Text);
        Assert.Equal("1\neach", price.Content.GetRoot().Blocks.Single().GetPlainText());
        var pear = table.Rows[2].Cells.Single();
        Assert.Equal(2, pear.ColumnSpan);
        Assert.IsType<MarkdownListSyntax>(pear.Content.GetRoot().Blocks.Single());
        #endregion
    }

    [Fact]
    public void GridTableCellsHaveTheAttributesOfBootstrapAndOfTheDirectionOfTheText()
    {
        var tree = MarkdownSyntaxTree.ParseText("+--------------+\n| ![a](b.png)  |\n+--------------+\n| # \u05E9\u05DC\u05D5\u05DD     |\n+--------------+\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.GridTables | MarkdownExtensions.Bootstrap | MarkdownExtensions.Globalization });
        var html = AllHtmlRenderers.ToHtml(tree);

        Assert.Contains("<img src=\"b.png\" class=\"img-fluid\" alt=\"a\" />", html, StringComparison.Ordinal);
        Assert.Contains("<h1 dir=\"rtl\">", html, StringComparison.Ordinal);
    }

    [Fact]
    public void GridTablesInCellsCountInTheNestingDepth()
    {
        string[] lines = ["a"];
        for (var i = 0; i < 6; i++)
        {
            var width = lines.Max(line => line.Length) + 2;
            var border = "+" + new string('-', width) + "+";
            lines = [border, .. lines.Select(line => "| " + line.PadRight(width - 1) + "|"), border];
        }

        var text = string.Join('\n', lines) + "\n";
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GridTables };
        Assert.Equal(6, CountTables(AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(text, options))));
        Assert.Equal(3, CountTables(AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(text, options with { MaximumNestingDepth = 2 }))));

        static int CountTables(string html) => html.Split("<table>").Length - 1;
    }

    [Theory]
    [InlineData("[r]: /url\t\n\n[r]\n")]
    [InlineData("[r]: /url \"t\"\t \n\n[r]\n")]
    [InlineData("[r]:\t/url\t\n\n[r]\n")]
    public void LinkReferenceDefinitionsEndWithSpacesOrTabs(string text)
    {
        var tree = MarkdownSyntaxTree.ParseText(text);

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.StartsWith("<p><a href=\"/url\"", AllHtmlRenderers.ToHtml(tree), StringComparison.Ordinal);
    }

    [Fact]
    public void GridTableCellEditsKeepTheDefinitionsOfTheTable()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GridTables };
        var tree = MarkdownSyntaxTree.ParseText("+---------+\n| [x][r]  |\n+---------+\n\n[r]: /url\n", options);
        var content = Assert.IsType<MarkdownGridTableSyntax>(tree.GetRoot().Blocks[0]).Rows[0].Cells[0].Content;
        Assert.Equal("<p><a href=\"/url\">x</a></p>\n", AllHtmlRenderers.ToHtml(content));

        var inserted = content.InsertBlocksAfter(content.GetRoot().Blocks.Single(), "\nb");
        Assert.Equal("<p><a href=\"/url\">x</a></p>\n<p>b</p>\n", AllHtmlRenderers.ToHtml(inserted));

        var changed = (MarkdownSyntaxTree)content.WithChangedText(SourceText.From("[y][r]"));
        Assert.Equal("<p><a href=\"/url\">y</a></p>\n", AllHtmlRenderers.ToHtml(changed));

        var paragraph = MarkdownSyntaxTree.ParseText("[z][r]", options).GetRoot().Blocks.Single();
        Assert.Equal("<p><a href=\"/url\">z</a></p>\n", AllHtmlRenderers.ToHtml((MarkdownSyntaxTree)content.WithRoot(paragraph)));
        Assert.Equal("<p><a href=\"/url\">x</a></p>\n", AllHtmlRenderers.ToHtml((MarkdownSyntaxTree)content.WithRoot(content.GetRoot())));

        var formatted = MarkdownFormatter.Format(content);
        Assert.Equal("<p><a href=\"/url\">x</a></p>\n", AllHtmlRenderers.ToHtml(formatted));
    }

    [Fact]
    public void GridTableCellsHaveNoFrontMatter()
    {
        var tree = MarkdownSyntaxTree.ParseText("+---------+\n| ---     |\n| secret  |\n| ---     |\n| visible |\n+---------+\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.GridTables | MarkdownExtensions.YamlFrontMatter });

        Assert.Contains("<td><hr />\n<h2>secret</h2>\n<p>visible</p>\n</td>", AllHtmlRenderers.ToHtml(tree), StringComparison.Ordinal);
    }

    [Fact]
    public void GridTableCellSpansMapToTheTextOfTheTable()
    {
        #region MarkdownGridTableCell_MapSpan
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GridTables };
        var text = "Intro\n\n+---------------+\n| See [a](/u)   |\n| and [b](/v)   |\n+---------------+\n";
        var tree = MarkdownSyntaxTree.ParseText(text, options);
        var cell = tree.GetRoot().Blocks.OfType<MarkdownGridTableSyntax>().Single().Rows[0].Cells[0];

        // The nodes of the content of the cell are not in the tree, and their spans are in the text of the cell
        Assert.Empty(tree.GetRoot().DescendantNodes().OfType<MarkdownLinkSyntax>());
        var link = cell.Content.GetRoot().DescendantNodes().OfType<MarkdownLinkSyntax>().Last();
        Assert.Equal("[b](/v)", cell.Text.Substring(link.Span.Start, link.Span.Length));

        // MapSpan gives the span of the link in the text of the tree
        var span = cell.MapSpan(link.Span);
        Assert.Equal("[b](/v)", text.Substring(span.Start, span.Length));
        #endregion

        Assert.Equal(cell.Text.Length, cell.Content.GetText().Length);
        Assert.Equal(text.IndexOf("| See", StringComparison.Ordinal) + 1, cell.MapPosition(0));
        Assert.Equal(text.IndexOf("   |\n| and", StringComparison.Ordinal), cell.MapPosition(cell.Text.IndexOf('\n', StringComparison.Ordinal)));
        Assert.Equal(text.IndexOf("| and", StringComparison.Ordinal) + 1, cell.MapPosition(cell.Text.IndexOf('\n', StringComparison.Ordinal) + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => cell.MapPosition(cell.Text.Length + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => cell.MapPosition(-1));
    }

    [Theory]
    [InlineData("+-------+-------+\n| Name  | Price |\n+=======+=======+\n| Apple | 1     |\n+-------+-------+\n", "<table>\n<col style=\"width:50%\" />\n<col style=\"width:50%\" />\n<thead>\n<tr>\n<th>Name</th>\n<th>Price</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>Apple</td>\n<td>1</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("+---+---+---+\n| AAAAA | B |\n+---+---+ B +\n| D | E | B |\n+ D +---+---+\n| D | CCCCC |\n+---+---+---+\n", "<table>\n<col style=\"width:33.33%\" />\n<col style=\"width:33.33%\" />\n<col style=\"width:33.33%\" />\n<tbody>\n<tr>\n<td colspan=\"2\">AAAAA</td>\n<td rowspan=\"2\">B\nB\nB</td>\n</tr>\n<tr>\n<td rowspan=\"2\">D\nD\nD</td>\n<td>E</td>\n</tr>\n<tr>\n<td colspan=\"2\">CCCCC</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("+----------+\n| - a      |\n| - b      |\n|          |\n| para     |\n+----------+\n", "<table>\n<col style=\"width:100%\" />\n<tbody>\n<tr>\n<td>\n<ul>\n<li>a</li>\n<li>b</li>\n</ul>\n<p>para</p>\n</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("+-------+\n| [x][r] |\n+-------+\n\n[r]: /url\n", "<table>\n<col style=\"width:100%\" />\n<tbody>\n<tr>\n<td><a href=\"/url\">x</a></td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("> +---+\n> | a |\n> +---+\n", "<blockquote>\n<table>\n<col style=\"width:100%\" />\n<tbody>\n<tr>\n<td>a</td>\n</tr>\n</tbody>\n</table>\n</blockquote>\n")]
    [InlineData("+----+\n| a |\n+----+\n| b\n", "<table>\n<col style=\"width:100%\" />\n<tbody>\n<tr>\n<td>a</td>\n</tr>\n<tr>\n<td>b</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("+---+---+\n| a | b |\n+=======+\n", "<table>\n<col style=\"width:50%\" />\n<col style=\"width:50%\" />\n<thead>\n<tr>\n<th>a</th>\n<th>b</th>\n</tr>\n</thead>\n</table>\n")]
    [InlineData("+---+\n| a | b |\n| c | d | e |\n+---+---+\n", "<table>\n<col style=\"width:100%\" />\n<tbody>\n<tr>\n<td>a\nc</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("+---+---+---+\n| AAAAA | B |\n+ A +---+ B +\n| A | C | B |\n+---+---+---+\n| DDDDD | E |\n+---+---+---+\n", "<p>+---+---+---+\n| AAAAA | B |\n+ A +---+ B +\n| A | C | B |\n+---+---+---+\n| DDDDD | E |\n+---+---+---+</p>\n")]
    [InlineData("+----+\n=\n", "<h1>+----+</h1>\n")]
    [InlineData("+---+\n| a |\n+===+\n| b |\n+===+\n| c |\n+---+\n", "<table>\n<col style=\"width:100%\" />\n<thead>\n<tr>\n<th>a</th>\n</tr>\n<tr>\n<th>b</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>c</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("+---+---+---+\n| a\n+---+---+---+\n| b | c\n+---+---+---+\n", "<table>\n<col style=\"width:33.33%\" />\n<col style=\"width:33.33%\" />\n<col style=\"width:33.33%\" />\n<tbody>\n<tr>\n<td colspan=\"3\">a</td>\n</tr>\n<tr>\n<td>b</td>\n<td colspan=\"2\">c</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("+---+---+---+\n| a |\n| b |\n+---+\n", "<p>+---+---+---+\n| a |\n| b |\n+---+</p>\n")]
    public void RendersGridTables(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.GridTables });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
    }

    [Theory]
    [InlineData("clip.MOV", "<p><video width=\"500\" height=\"281\" controls=\"\"><source type=\"video/quicktime\" src=\"clip.MOV\"></source></video></p>\n")]
    [InlineData("https://example.com/a/song.m4a?x=1", "<p><audio width=\"500\" controls=\"\"><source type=\"audio/mp4\" src=\"https://example.com/a/song.m4a?x=1\"></source></audio></p>\n")]
    [InlineData("voice.opus", "<p><audio width=\"500\" controls=\"\"><source type=\"audio/ogg\" src=\"voice.opus\"></source></audio></p>\n")]
    [InlineData("old.avi", "<p><img src=\"old.avi\" alt=\"\" /></p>\n")]
    [InlineData("photo.avif", "<p><img src=\"photo.avif\" alt=\"\" /></p>\n")]
    [InlineData("noextension", "<p><img src=\"noextension\" alt=\"\" /></p>\n")]
    public void MediaLinksRenderTheFormatsThatBrowsersPlay(string destination, string html)
    {
        var tree = MarkdownSyntaxTree.ParseText($"![]({destination})\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.MediaLinks });

        Assert.Equal(html, AllHtmlRenderers.ToHtml(tree));
    }

    [Fact]
    public void MediaLinksUseTheExtensionsOfTheOptions()
    {
        var tree = MarkdownSyntaxTree.ParseText("![](old.avi) ![](song.mp3)\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.MediaLinks });
        var options = new MarkdownHtmlRendererOptions { MediaLinks = MarkdownMediaLinkOptions.Default with { ExtensionToMimeType = new Dictionary<string, string>(StringComparer.Ordinal) { [".avi"] = "video/x-msvideo" } } };

        Assert.Equal("<p><video width=\"500\" height=\"281\" controls=\"\"><source type=\"video/x-msvideo\" src=\"old.avi\"></source></video> <img src=\"song.mp3\" alt=\"\" /></p>\n", AllHtmlRenderers.ToHtml(tree, options));
    }

    [Theory]
    [InlineData("https://www.youtube.com/shorts/6BUptHVuvyI", "https://www.youtube.com/embed/6BUptHVuvyI", "youtubeshort")]
    [InlineData("https://www.youtube.com/watch/?v=a&t=5&v=b", "https://www.youtube.com/embed/a?start=5", "youtube")]
    [InlineData("https://m.www.youtube.com/WATCH?v=a", "https://www.youtube.com/embed/a", "youtube")]
    [InlineData("https://www.youtube.com/embed/a?start=1", "https://www.youtube.com/embed/a?start=1", "youtube")]
    [InlineData("https://youtu.be/a?t=1", "https://www.youtube.com/embed/a?start=1", "youtube")]
    [InlineData("https://vimeo.com/channels/staff/8607834", "https://player.vimeo.com/video/8607834", "vimeo")]
    [InlineData("https://ok.ru/video/1", "https://ok.ru/videoembed/1", "odnoklassniki")]
    [InlineData("https://music.yandex.ru/album/1/track/2/extra", "https://music.yandex.ru/iframe/#track/2/1/", "yandex")]
    [InlineData("https://www.youtube.com/watch?t=5", null, null)]
    [InlineData("https://www.youtube.com/watchlist?v=a", null, null)]
    [InlineData("https://www.youtube.com.example.org/watch?v=a", null, null)]
    [InlineData("https://youtu.be/", null, null)]
    [InlineData("https://vimeo.com/", null, null)]
    [InlineData("https://music.yandex.ru/album/1/track/", null, null)]
    public void MediaHostsMakeTheUrlsOfTheirIframes(string url, string? iframeUrl, string? iframeClass)
    {
        var host = IMarkdownMediaHost.KnownHosts.FirstOrDefault(host => host.TryHandle(new Uri(url), isSchemaRelative: false, out _));
        string? actual = null;
        _ = host?.TryHandle(new Uri(url), isSchemaRelative: false, out actual);

        Assert.Equal(iframeUrl, actual);
        Assert.Equal(iframeClass, host?.Class);
    }

    [Fact]
    public void RendersMediaLinks()
    {
        #region MarkdownSyntaxTree_MediaLinks
        var tree = MarkdownSyntaxTree.ParseText("![Intro](https://youtu.be/mswPy5bt3TQ)\n\n![Song](song.mp3)\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.MediaLinks });

        Assert.Equal("<p><iframe src=\"https://www.youtube.com/embed/mswPy5bt3TQ\" class=\"youtube\" width=\"500\" height=\"281\" frameborder=\"0\" allowfullscreen=\"\"></iframe></p>\n<p><audio width=\"500\" controls=\"\"><source type=\"audio/mpeg\" src=\"song.mp3\"></source></audio></p>\n", MarkdownHtmlRenderer.ToHtml(tree));

        // The options choose the size, and the sites that are an iframe
        var options = new MarkdownHtmlRendererOptions
        {
            MediaLinks = MarkdownMediaLinkOptions.Default with
            {
                Width = "100%",
                Height = "",
                Hosts = [MarkdownMediaHost.Create("videos.example.com", uri => "https://videos.example.com/embed" + uri.AbsolutePath, iframeClass: "example")],
            },
        };
        Assert.Equal("<p><iframe src=\"https://videos.example.com/embed/42\" class=\"example\" width=\"100%\" frameborder=\"0\" allowfullscreen=\"\"></iframe></p>\n", MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText("![](https://videos.example.com/42)\n", tree.Options), options));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
        _ = AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText("![](https://videos.example.com/42)\n", tree.Options), options);
    }

    [Fact]
    public void RendersLinksWithTheOptions()
    {
        #region MarkdownHtmlRenderer_LinkOptions
        var tree = MarkdownSyntaxTree.ParseText("[Next page](next.md) ![Logo](logo.png) <https://example.org>\n");
        var options = new MarkdownHtmlRendererOptions
        {
            BaseUrl = new Uri("https://example.com/docs/"),
            LinkRewriter = url => url.EndsWith(".md", StringComparison.Ordinal) ? url[..^3] + ".html" : url,
            LinkRel = "nofollow noopener",
        };

        Assert.Equal("<p><a href=\"https://example.com/docs/next.html\" rel=\"nofollow noopener\">Next page</a> <img src=\"https://example.com/docs/logo.png\" alt=\"Logo\" /> <a href=\"https://example.org\" rel=\"nofollow noopener\">https://example.org</a></p>\n", MarkdownHtmlRenderer.ToHtml(tree, options));

        // Characters that are not ASCII are percent-encoded, unless the options keep them
        var image = MarkdownSyntaxTree.ParseText("![](photo-été.png)\n");
        Assert.Equal("<p><img src=\"photo-%C3%A9t%C3%A9.png\" alt=\"\" /></p>\n", MarkdownHtmlRenderer.ToHtml(image));
        Assert.Equal("<p><img src=\"photo-été.png\" alt=\"\" /></p>\n", MarkdownHtmlRenderer.ToHtml(image, new MarkdownHtmlRendererOptions { EscapeNonAsciiUrlCharacters = false }));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree, options);
        _ = AllHtmlRenderers.ToHtml(image);
        _ = AllHtmlRenderers.ToHtml(image, new MarkdownHtmlRendererOptions { EscapeNonAsciiUrlCharacters = false });
    }

    [Theory]
    [InlineData("Link: [hello](/relative.jpg)", "https://example.com", "https://example.com/relative.jpg")]
    [InlineData("Link: [hello](relative.jpg)", "https://example.com", "https://example.com/relative.jpg")]
    [InlineData("Link: [hello](/relative.jpg?a=b)", "https://example.com/", "https://example.com/relative.jpg?a=b")]
    [InlineData("Link: [hello](relative.jpg#x)", "https://example.com/", "https://example.com/relative.jpg#x")]
    [InlineData("Image: ![alt text](image.jpg \"title\")", "https://example.com", "https://example.com/image.jpg")]
    [InlineData("Link: [hello](https://other.org/a)", "https://example.com", "https://other.org/a")]
    [InlineData("<a@b.c>", "https://example.com", "mailto:a@b.c")]
    public void MakesTheRelativeUrlsAbsolute(string markdown, string baseUrl, string expected)
    {
        var html = AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(markdown), new MarkdownHtmlRendererOptions { BaseUrl = new Uri(baseUrl) });

        Assert.Contains("=\"" + expected + "\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public void WritesTheRelOfLinksButNotOfEmailAutolinks()
    {
        var options = new MarkdownHtmlRendererOptions { LinkRel = "nofollow" };

        Assert.Equal("<p><a href=\"mailto:a@b.c\">a@b.c</a> <a href=\"http://www.example.com\" rel=\"nofollow\">www.example.com</a></p>\n", AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText("<a@b.c> www.example.com\n", MarkdownParseOptions.GitHubFlavored), options));
    }

    [Fact]
    public void EscapesTheRelOfLinks()
    {
        var options = new MarkdownHtmlRendererOptions { LinkRel = "a\" onclick=\"alert(1)" };

        Assert.Equal("<p><a href=\"u\" rel=\"a&quot; onclick=&quot;alert(1)\">x</a></p>\n", AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText("[x](u)\n"), options));
    }

    // The rel of the options and the target of the autolinks are the ones of the renderer: generic attributes cannot write them again
    [Theory]
    [InlineData("[x](u){target=_blank rel=opener}\n", "<p><a href=\"u\" target=\"_blank\" rel=\"noopener noreferrer\">x</a></p>\n")]
    [InlineData("<https://a.b>{REL=opener}\n", "<p><a href=\"https://a.b\" rel=\"noopener noreferrer\">https://a.b</a></p>\n")]
    [InlineData("<a@b.c>{rel=me}\n", "<p><a href=\"mailto:a@b.c\" rel=\"me\">a@b.c</a></p>\n")]
    public void GenericAttributesDoNotReplaceTheAttributesOfTheRenderer(string text, string expected)
    {
        var parseOptions = new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes | MarkdownExtensions.MarkdigAutolinks, AutolinkOptions = new MarkdownAutolinkOptions { OpenInNewWindow = true } };
        var options = new MarkdownHtmlRendererOptions { LinkRel = "noopener noreferrer" };

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(text, parseOptions), options));
    }

    [Fact]
    public void DoesNotGiveThePagesThatLinksOpenTheOpener()
    {
        #region MarkdownHtmlRenderer_LinkTargets
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes };

        // A link that has a target gets noopener and noreferrer: the page it opens cannot navigate yours
        var html1 = MarkdownConverter.ToHtml("[x](https://example.com){target=_blank rel=opener}", options);
        Assert.Equal("<p><a href=\"https://example.com\" target=\"_blank\" rel=\"noopener noreferrer\">x</a></p>\n", html1);

        // The opener keyword is removed from every link, and the other keywords are kept
        var html2 = MarkdownConverter.ToHtml("[x](https://example.com){rel=\"nofollow opener\"}", options);
        Assert.Equal("<p><a href=\"https://example.com\" rel=\"nofollow\">x</a></p>\n", html2);
        #endregion

        _ = AllHtmlRenderers.ToHtml("[x](https://example.com){target=_blank rel=opener}", options);
        _ = AllHtmlRenderers.ToHtml("[x](https://example.com){rel=\"nofollow opener\"}", options);
    }

    // Browsers imply noopener only for target="_blank" without the opener keyword: a named target gives the page window.opener
    [Theory]
    [InlineData("[x](u){target=w}", "<p><a href=\"u\" target=\"w\" rel=\"noopener noreferrer\">x</a></p>\n")]
    [InlineData("[x](u){target=_blank}", "<p><a href=\"u\" target=\"_blank\" rel=\"noopener noreferrer\">x</a></p>\n")]
    [InlineData("[x](u){target=_blank rel=opener}", "<p><a href=\"u\" target=\"_blank\" rel=\"noopener noreferrer\">x</a></p>\n")]
    [InlineData("[x](u){rel=opener target=w}", "<p><a href=\"u\" rel=\"noopener noreferrer\" target=\"w\">x</a></p>\n")]
    [InlineData("[x](u){REL=OPENER Target=w}", "<p><a href=\"u\" REL=\"noopener noreferrer\" Target=\"w\">x</a></p>\n")]
    [InlineData("[x](u){target=w rel=noreferrer}", "<p><a href=\"u\" target=\"w\" rel=\"noreferrer noopener\">x</a></p>\n")]
    [InlineData("[x](u){target=w rel=\"NoOpener NoReferrer\"}", "<p><a href=\"u\" target=\"w\" rel=\"NoOpener NoReferrer\">x</a></p>\n")]
    [InlineData("[x](u){target=w rel=\"nofollow  ugc\"}", "<p><a href=\"u\" target=\"w\" rel=\"nofollow ugc noopener noreferrer\">x</a></p>\n")]
    [InlineData("[x](u){target}", "<p><a href=\"u\" target=\"\" rel=\"noopener noreferrer\">x</a></p>\n")]
    [InlineData("[x](u){target=w target=_self}", "<p><a href=\"u\" target=\"w\" rel=\"noopener noreferrer\">x</a></p>\n")]
    [InlineData("[x](u \"t\"){target=w}", "<p><a href=\"u\" target=\"w\" title=\"t\" rel=\"noopener noreferrer\">x</a></p>\n")]
    [InlineData("[x](u){rel=opener}", "<p><a href=\"u\" rel=\"\">x</a></p>\n")]
    [InlineData("[x](u){rel=\"me\topener\"}", "<p><a href=\"u\" rel=\"me\">x</a></p>\n")]
    [InlineData("[x](u){rel=\"me openers\"}", "<p><a href=\"u\" rel=\"me openers\">x</a></p>\n")]
    [InlineData("[x](u){rel=nofollow rel=opener}", "<p><a href=\"u\" rel=\"nofollow\">x</a></p>\n")]
    [InlineData("[x](u){rel=opener rel=nofollow}", "<p><a href=\"u\" rel=\"\">x</a></p>\n")]
    [InlineData("[x][a]{target=w}\n\n[a]: u", "<p><a href=\"u\" target=\"w\" rel=\"noopener noreferrer\">x</a></p>\n")]
    [InlineData("<https://a.b>{target=w}", "<p><a href=\"https://a.b\" target=\"w\" rel=\"noopener noreferrer\">https://a.b</a></p>\n")]
    [InlineData("<a@b.c>{target=w rel=opener}", "<p><a href=\"mailto:a@b.c\" target=\"w\" rel=\"noopener noreferrer\">a@b.c</a></p>\n")]
    [InlineData("![x](u){target=w rel=opener}", "<p><img src=\"u\" target=\"w\" rel=\"opener\" alt=\"x\" /></p>\n")]
    [InlineData("# x {target=w rel=opener}", "<h1 target=\"w\" rel=\"opener\">x</h1>\n")]
    public void LinksThatHaveATargetDoNotGiveTheOpener(string text, string expected)
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes };

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(text, options));
    }

    // The rel of the options is written as it is, and gets noopener and noreferrer, without opener, when the link has a target
    [Theory]
    [InlineData("nofollow", "[x](u)", "<p><a href=\"u\" rel=\"nofollow\">x</a></p>\n")]
    [InlineData("nofollow", "[x](u){target=w}", "<p><a href=\"u\" target=\"w\" rel=\"nofollow noopener noreferrer\">x</a></p>\n")]
    [InlineData("nofollow", "[x](u){target=_blank rel=opener}", "<p><a href=\"u\" target=\"_blank\" rel=\"nofollow noopener noreferrer\">x</a></p>\n")]
    [InlineData("opener nofollow", "[x](u){target=w}", "<p><a href=\"u\" target=\"w\" rel=\"nofollow noopener noreferrer\">x</a></p>\n")]
    [InlineData("noopener noreferrer", "[x](u){target=w}", "<p><a href=\"u\" target=\"w\" rel=\"noopener noreferrer\">x</a></p>\n")]
    [InlineData("nofollow", "<a@b.c>{target=w}", "<p><a href=\"mailto:a@b.c\" target=\"w\" rel=\"noopener noreferrer\">a@b.c</a></p>\n")]
    public void TheRelOfTheOptionsGetsNoOpenerWhenTheLinkHasATarget(string linkRel, string text, string expected)
    {
        var parseOptions = new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes };
        var options = new MarkdownHtmlRendererOptions { LinkRel = linkRel };

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(text, parseOptions), options));
    }

    // The target that the renderer writes is _blank, for which browsers imply noopener: its links keep the rel of the options
    [Theory]
    [InlineData(null, "x https://a.b y", "<p>x <a href=\"https://a.b\" target=\"_blank\">https://a.b</a> y</p>\n")]
    [InlineData("nofollow", "x https://a.b y", "<p>x <a href=\"https://a.b\" target=\"_blank\" rel=\"nofollow\">https://a.b</a> y</p>\n")]
    [InlineData(null, "x PROJ-1 y", "<p>x <a href=\"https://example.com/browse/PROJ-1\" target=\"_blank\">PROJ-1</a> y</p>\n")]
    [InlineData("nofollow", "x PROJ-1 y", "<p>x <a href=\"https://example.com/browse/PROJ-1\" target=\"_blank\" rel=\"nofollow\">PROJ-1</a> y</p>\n")]
    public void TheLinksThatTheRendererOpensInANewWindowKeepTheRelOfTheOptions(string? linkRel, string text, string expected)
    {
        var parseOptions = new MarkdownParseOptions
        {
            Extensions = MarkdownExtensions.GenericAttributes | MarkdownExtensions.MarkdigAutolinks | MarkdownExtensions.JiraLinks,
            AutolinkOptions = new MarkdownAutolinkOptions { OpenInNewWindow = true },
            JiraLinks = new MarkdownJiraLinkOptions { BaseUrl = "https://example.com" },
        };

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(text, parseOptions, new MarkdownHtmlRendererOptions { LinkRel = linkRel }));
    }

    [Fact]
    public void FiltersTheSchemesOfTheUrls()
    {
        #region MarkdownHtmlRendererOptions_AllowedUrlSchemes
        var tree = MarkdownSyntaxTree.ParseText("[a](javascript:alert(1)) [b](https://example.com) [c](/relative) ![d](data:image/png;base64,AA==) <vbscript:x>\n");
        var options = new MarkdownHtmlRendererOptions { AllowedUrlSchemes = ["http", "https", "mailto"] };

        // The URLs whose scheme is not allowed are written empty, the relative URLs are kept
        Assert.Equal("<p><a href=\"\">a</a> <a href=\"https://example.com\">b</a> <a href=\"/relative\">c</a> <img src=\"\" alt=\"d\" /> <a href=\"\">vbscript:x</a></p>\n", MarkdownHtmlRenderer.ToHtml(tree, options));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree, options);
    }

    [Theory]
    [InlineData("[a](JavaScript:x)\n", "<p><a href=\"\">a</a></p>\n")]
    [InlineData("[a](<java\tscript:x>)\n", "<p><a href=\"java%09script:x\">a</a></p>\n")]
    [InlineData("[a](HTTPS://a.b)\n", "<p><a href=\"HTTPS://a.b\">a</a></p>\n")]
    [InlineData("[a](./javascript:x) [b](#javascript:x) [c](?javascript:x) [d](//a.b/c)\n", "<p><a href=\"./javascript:x\">a</a> <a href=\"#javascript:x\">b</a> <a href=\"?javascript:x\">c</a> <a href=\"//a.b/c\">d</a></p>\n")]
    [InlineData("[a](c:/x) [b](1a:x)\n", "<p><a href=\"\">a</a> <a href=\"1a:x\">b</a></p>\n")]
    [InlineData("<mailto:a@b.c> <a@b.c>\n", "<p><a href=\"mailto:a@b.c\">mailto:a@b.c</a> <a href=\"mailto:a@b.c\">a@b.c</a></p>\n")]
    public void FiltersTheSchemesOfTheUrlsAsBrowsersReadThem(string text, string expected)
    {
        var options = new MarkdownHtmlRendererOptions { AllowedUrlSchemes = ["https", "mailto"] };

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(text), options));
    }

    [Theory]
    [InlineData("javascript:x", "javascript")]
    [InlineData(" \u0001javascript:x", "javascript")]
    [InlineData("java\tscr\nipt\r:x", "javascript")]
    [InlineData("a+b-c.d:x", "a+b-c.d")]
    [InlineData("/a:b", null)]
    [InlineData("1a:b", null)]
    [InlineData(":b", null)]
    [InlineData("a b:c", null)]
    [InlineData("a", null)]
    [InlineData("", null)]
    public void ReadsTheSchemeOfAUrlAsBrowsersReadIt(string url, string? expected)
    {
        Assert.Equal(expected, MarkdownHtmlText.TryGetUrlScheme(url, out var scheme) ? scheme.ToString() : null);
    }

    [Fact]
    public void FiltersTheUrlsOfMediaLinks()
    {
        var tree = MarkdownSyntaxTree.ParseText("![](https://youtu.be/x) ![](javascript:a.mp4)\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.MediaLinks });
        var options = new MarkdownHtmlRendererOptions { AllowedUrlSchemes = ["http"] };

        Assert.Equal("<p><iframe src=\"\" class=\"youtube\" width=\"500\" height=\"281\" frameborder=\"0\" allowfullscreen=\"\"></iframe> <video width=\"500\" height=\"281\" controls=\"\"><source type=\"video/mp4\" src=\"\"></source></video></p>\n", AllHtmlRenderers.ToHtml(tree, options));
    }

    [Fact]
    public void WritesThePragmaLines()
    {
        #region MarkdownHtmlRenderer_PragmaLines
        var tree = MarkdownSyntaxTree.ParseText("# Title\n\nSome text.\n\n- First\n- Second\n");

        Assert.Equal("<h1 id=\"pragma-line-0\">Title</h1>\n<p id=\"pragma-line-2\">Some text.</p>\n<ul id=\"pragma-line-4\">\n<li>First</li>\n<li id=\"pragma-line-5\">Second</li>\n</ul>\n", MarkdownHtmlRenderer.ToHtml(tree, new MarkdownHtmlRendererOptions { PragmaLines = true }));

        // The editor shows line 3, a blank line: scroll the preview to the closest element
        Assert.Equal(4, tree.GetRoot().FindClosestLine(3));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree, new MarkdownHtmlRendererOptions { PragmaLines = true });
    }

    [Theory]
    [InlineData("# Title {#custom}\n\ntext", "<h1 id=\"custom\"><a id=\"pragma-line-0\"></a>Title</h1>\n<p id=\"pragma-line-2\">text</p>\n")]
    [InlineData("text\n\n# {#custom}\n\n---", "<p id=\"pragma-line-0\">text</p>\n<a id=\"pragma-line-2\"></a>\n<h1 id=\"custom\"></h1>\n<hr id=\"pragma-line-4\" />\n")]
    [InlineData("- a\n\n  b\n", "<ul id=\"pragma-line-0\">\n<li>\n<p>a</p>\n<p id=\"pragma-line-2\">b</p>\n</li>\n</ul>\n")]
    [InlineData("> - a\n>   - b\n> - c", "<blockquote id=\"pragma-line-0\">\n<ul>\n<li>a\n<ul id=\"pragma-line-1\">\n<li>b</li>\n</ul>\n</li>\n<li id=\"pragma-line-2\">c</li>\n</ul>\n</blockquote>\n")]
    [InlineData("a|b\n-|-\n1|2\n", "<table id=\"pragma-line-0\">\n<thead>\n<tr>\n<th>a</th>\n<th>b</th>\n</tr>\n</thead>\n<tbody>\n<tr id=\"pragma-line-2\">\n<td>1</td>\n<td>2</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("x[^1]\n\n[^1]: note\n", "<p id=\"pragma-line-0\">x<a id=\"fnref:1\" href=\"#fn:1\" class=\"footnote-ref\"><sup>1</sup></a></p>\n<div class=\"footnotes\">\n<hr />\n<ol>\n<li id=\"fn:1\">\n<p id=\"pragma-line-2\">note<a href=\"#fnref:1\" class=\"footnote-back-ref\">&#8617;</a></p>\n</li>\n</ol>\n</div>\n")]
    [InlineData("Foo\nbar\n---\n", "<h2 id=\"pragma-line-2\">Foo\nbar</h2>\n")]
    public void GivesThePragmaLineToTheOutermostBlockOfTheLine(string markdown, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(markdown, new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables | MarkdownExtensions.Footnotes | MarkdownExtensions.GenericAttributes });

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree, new MarkdownHtmlRendererOptions { PragmaLines = true }));
    }

    [Fact]
    public void WritesTheIdPrefix()
    {
        #region MarkdownHtmlRendererOptions_IdPrefix
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.AutoIdentifiers | MarkdownExtensions.Footnotes };
        var tree = MarkdownSyntaxTree.ParseText("# Notes\n\nSee[^1].\n\n[^1]: A note.\n", options);

        // Several documents rendered on one page, such as comments, have different ids
        var html = MarkdownHtmlRenderer.ToHtml(tree, new MarkdownHtmlRendererOptions { IdPrefix = "comment-1-" });
        Assert.Equal("<h1 id=\"comment-1-notes\">Notes</h1>\n<p>See<a id=\"comment-1-fnref:1\" href=\"#comment-1-fn:1\" class=\"footnote-ref\"><sup>1</sup></a>.</p>\n<div class=\"footnotes\">\n<hr />\n<ol>\n<li id=\"comment-1-fn:1\">\n<p>A note.<a href=\"#comment-1-fnref:1\" class=\"footnote-back-ref\">&#8617;</a></p>\n</li>\n</ol>\n</div>\n", html);
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree, new MarkdownHtmlRendererOptions { IdPrefix = "comment-1-" });
    }

    [Theory]
    [InlineData("# Title {#custom}\n\n[Title]\n\n[x](#custom)\n", "<h1 id=\"p&quot;-custom\"><a id=\"pragma-line-0\"></a>Title</h1>\n<p id=\"pragma-line-2\"><a href=\"#p%22-custom\">Title</a></p>\n<p id=\"pragma-line-4\"><a href=\"#custom\">x</a></p>\n")]
    [InlineData("# Title\n\n[Title]\n\nText {#t}\n", "<h1 id=\"p&quot;-title\"><a id=\"pragma-line-0\"></a>Title</h1>\n<p id=\"pragma-line-2\"><a href=\"#p%22-title\">Title</a></p>\n<a id=\"pragma-line-4\"></a>\n<p id=\"p&quot;-t\">Text</p>\n")]
    [InlineData("x[^1]\n\n[^1]: note\n", "<p id=\"pragma-line-0\">x<a id=\"p&quot;-fnref:1\" href=\"#p&quot;-fn:1\" class=\"footnote-ref\"><sup>1</sup></a></p>\n<div class=\"footnotes\">\n<hr />\n<ol>\n<li id=\"p&quot;-fn:1\">\n<p id=\"pragma-line-2\">note<a href=\"#p&quot;-fnref:1\" class=\"footnote-back-ref\">&#8617;</a></p>\n</li>\n</ol>\n</div>\n")]
    [InlineData("```nomnoml {#n}\niv id=\"f\"\n```\n", "<a id=\"pragma-line-0\"></a>\n<div id=\"p&quot;-n\" class=\"nomnoml\">iv id=\"f\"\n</div>\n")]
    public void WritesTheIdPrefixOfTheIdsThatTheDocumentSets(string markdown, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(markdown, new MarkdownParseOptions { Extensions = MarkdownExtensions.AutoIdentifiers | MarkdownExtensions.Footnotes | MarkdownExtensions.GenericAttributes | MarkdownExtensions.Diagrams });

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree, new MarkdownHtmlRendererOptions { PragmaLines = true, IdPrefix = "p\"-" }));
    }

    [Fact]
    public void FindsTheClosestLine()
    {
        var root = MarkdownSyntaxTree.ParseText("test1\n\ntest2\n\ntest3\n\ntest4\n\n# Heading\n\nLong para\non multiple\nlines\nto check that\nlines are\ncorrectly \nfound\n\n- item1\n- item2\n- item3\n\nThis is a last paragraph\n").GetRoot();

        foreach (var exact in new[] { 0, 2, 4, 6, 8, 10, 18, 19, 20, 22 })
        {
            Assert.Equal(exact, root.FindClosestLine(exact));
        }

        Assert.Equal(22, root.FindClosestLine(23));
        Assert.Equal(10, root.FindClosestLine(13));
        Assert.Equal(18, root.FindClosestLine(14));
        Assert.Equal(6, MarkdownSyntaxTree.ParseText("- item1\n  - item11\n  - item12\n    - item121\n  - item13\n    - item131\n      - item1311\n").GetRoot().FindClosestLine(50));
    }

    [Fact]
    public void ThePragmaLinesAreUniqueInTheSpecificationExamples()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables | MarkdownExtensions.GridTables | MarkdownExtensions.Footnotes | MarkdownExtensions.GenericAttributes | MarkdownExtensions.DefinitionLists | MarkdownExtensions.Alerts | MarkdownExtensions.CustomContainers | MarkdownExtensions.Figures | MarkdownExtensions.Footers | MarkdownExtensions.AutoIdentifiers };
        var count = 0;
        foreach (var example in CommonMarkSpec.Examples)
        {
            var html = AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(example.Markdown, options), new MarkdownHtmlRendererOptions { PragmaLines = true });
            var ids = System.Text.RegularExpressions.Regex.Matches(html, "id=\"(?<id>pragma-line-[0-9]+)\"", System.Text.RegularExpressions.RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1)).Select(match => match.Groups["id"].Value).ToList();
            Assert.HasCount(ids.Count, ids.Distinct(StringComparer.Ordinal));
            count++;
        }

        Assert.True(count > 600);
    }

    [Fact]
    public void ParsesJiraLinks()
    {
        #region MarkdownSyntaxTree_JiraLinks
        var options = new MarkdownParseOptions
        {
            Extensions = MarkdownExtensions.JiraLinks,
            JiraLinks = new MarkdownJiraLinkOptions { BaseUrl = "https://example.atlassian.net" },
        };
        var tree = MarkdownSyntaxTree.ParseText("Fixed in (PROJ-123), not in xPROJ-1.\n", options);

        var link = tree.GetRoot().DescendantNodes().OfType<MarkdownJiraLinkSyntax>().Single();
        Assert.Equal("PROJ", link.ProjectKey);
        Assert.Equal("123", link.IssueNumber);
        Assert.Equal("<p>Fixed in (<a href=\"https://example.atlassian.net/browse/PROJ-123\" target=\"_blank\">PROJ-123</a>), not in xPROJ-1.</p>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void ParsesMarkdigAutolinks()
    {
        #region MarkdownSyntaxTree_MarkdigAutolinks
        var options = new MarkdownParseOptions
        {
            Extensions = MarkdownExtensions.MarkdigAutolinks,
            AutolinkOptions = new MarkdownAutolinkOptions { UseHttpsForWwwLinks = true },
        };
        var tree = MarkdownSyntaxTree.ParseText("See www.example.com, mailto:me@example.com or tel:+15551234.\n", options);

        var links = tree.GetRoot().DescendantNodes().OfType<MarkdownAutolinkSyntax>().ToList();
        Assert.Equal(["https://www.example.com", "mailto:me@example.com", "tel:+15551234"], links.Select(link => link.Destination));
        Assert.Equal("<p>See <a href=\"https://www.example.com\">www.example.com</a>, <a href=\"mailto:me@example.com\">me@example.com</a> or <a href=\"tel:+15551234\">+15551234</a>.</p>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Theory]
    [InlineData("**http://www.a.com**", "<p><strong><a href=\"http://www.a.com\">http://www.a.com</a></strong></p>\n")]
    [InlineData("[http://a.com/ link](http://b.com)", "<p><a href=\"http://b.com\">http://a.com/ link</a></p>\n")]
    [InlineData("<a href=\"x\">http://a.com</a>", "<p><a href=\"x\">http://a.com</a></p>\n")]
    [InlineData("(http://a.com/b_(c))", "<p>(<a href=\"http://a.com/b_(c)\">http://a.com/b_(c)</a>)</p>\n")]
    [InlineData("(www.a.b (www.c.d) www.e.f(g) (www.h.i", "<p>(<a href=\"http://www.a.b\">www.a.b</a> (<a href=\"http://www.c.d\">www.c.d</a>) www.e.f(g) (<a href=\"http://www.h.i\">www.h.i</a></p>\n")]
    [InlineData("((www.a.b) www.c.d)) <a>http://e.f</a> http://g.h <a href=\"x\"> http://i.j", "<p>((<a href=\"http://www.a.b\">www.a.b</a>) <a href=\"http://www.c.d\">www.c.d</a>)) <a>http://e.f</a> <a href=\"http://g.h\">http://g.h</a> <a href=\"x\"> http://i.j</p>\n")]
    [InlineData("*a ~b http://c.d* http://e.f~ http://g.h~", "<p><em>a ~b <a href=\"http://c.d\">http://c.d</a></em> <a href=\"http://e.f\">http://e.f</a>~ <a href=\"http://g.h\">http://g.h</a>~</p>\n")]
    [InlineData("xhttp://a.com http://localhost ftp:// mailto:@a.com", "<p>xhttp://a.com http://localhost ftp:// mailto:@a.com</p>\n")]
    [InlineData("ftp://a.b https://a.b tel:1", "<p><a href=\"ftp://a.b\">ftp://a.b</a> <a href=\"https://a.b\">https://a.b</a> <a href=\"tel:1\">1</a></p>\n")]
    [InlineData("https:/ www tel:", "<p>https:/ www tel:</p>\n")]
    [InlineData("tel: https://", "<p>tel: https://</p>\n")]
    public void RendersMarkdigAutolinks(string text, string expected)
    {
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.MarkdigAutolinks })));
    }

    [Fact]
    public void ParsesCjkFriendlyEmphasis()
    {
        #region MarkdownSyntaxTree_CjkFriendlyEmphasis
        // CommonMark does not close the emphasis: the punctuation before ** is followed by a letter
        Assert.Equal("<p>**テスト。**です</p>\n", MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText("**テスト。**です\n")));

        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.CjkFriendlyEmphasis };
        Assert.Equal("<p><strong>テスト。</strong>です</p>\n", MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText("**テスト。**です\n", options)));
        #endregion

        _ = AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText("**テスト。**です\n"));
        _ = AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText("**テスト。**です\n", options));
    }

    [Fact]
    public void RendersTheClassesOfBootstrap()
    {
        #region MarkdownHtmlRenderer_Bootstrap
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Bootstrap | MarkdownExtensions.PipeTables };
        var tree = MarkdownSyntaxTree.ParseText("> Quote\n\n![Logo](logo.png)\n\n| Name |\n|------|\n| Apple |\n", options);

        Assert.Equal("<blockquote class=\"blockquote\">\n<p>Quote</p>\n</blockquote>\n<p><img src=\"logo.png\" class=\"img-fluid\" alt=\"Logo\" /></p>\n<table class=\"table\">\n<thead>\n<tr>\n<th>Name</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>Apple</td>\n</tr>\n</tbody>\n</table>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void RendersTheDirectionOfTheText()
    {
        #region MarkdownHtmlRenderer_Globalization
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Globalization | MarkdownExtensions.PipeTables };
        var tree = MarkdownSyntaxTree.ParseText("Hello\n\n> مرحبا *world*\n\n| الاسم |\n|-------|\n| x |\n", options);

        Assert.Equal("<p>Hello</p>\n<blockquote dir=\"rtl\">\n<p dir=\"rtl\">مرحبا <em>world</em></p>\n</blockquote>\n<table dir=\"rtl\" align=\"right\">\n<thead>\n<tr>\n<th>الاسم</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>x</td>\n</tr>\n</tbody>\n</table>\n", MarkdownHtmlRenderer.ToHtml(tree));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    // The direction is the one of the first character that has one, in the text that Markdig merges: the text of a construct that
    // is not parsed, but not an emphasis delimiter, a pipe of a pipe table, or a bracket that a ] closes without a link
    [Theory]
    [InlineData("]مرحبا\n", true)]
    [InlineData("\\مرحبا\n", true)]
    [InlineData("\\*مرحبا\n", true)]
    [InlineData("!مرحبا\n", true)]
    [InlineData("_ مرحبا\n", true)]
    [InlineData("[مرحبا\n", true)]
    [InlineData("+مرحبا\n", true)]
    [InlineData("x ]مرحبا\n", false)]
    [InlineData("*مرحبا\n", false)]
    [InlineData("++مرحبا\n", false)]
    [InlineData("[مرحبا] x\n", false)]
    [InlineData("[] مرحبا\n", false)]
    [InlineData("|مرحبا\n", false)]
    [InlineData("]\nمرحبا\n", false)]
    [InlineData("&amp;مرحبا\n", false)]
    [InlineData("[مرحبا](url) x\n", true)]
    public void TheDirectionIsTheOneOfTheTextThatMarkdigMerges(string text, bool isRightToLeft)
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Globalization | MarkdownExtensions.PipeTables | MarkdownExtensions.EmphasisExtras };
        var html = AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(text, options));

        Assert.Equal(isRightToLeft, html.Contains("<p dir=\"rtl\">", StringComparison.Ordinal), html);
    }

    // Finding whether a bracket is closed was quadratic in the number of brackets: 160 KB of [ took 40 seconds
    [Fact]
    public void TheDirectionOfManyBracketsIsLinear()
    {
        var tree = MarkdownSyntaxTree.ParseText(new string('[', 200_000) + "مرحبا", new MarkdownParseOptions { Extensions = MarkdownExtensions.Globalization });

        // The CPU time of the thread does not include the time spent waiting for a core on a busy CI runner
        var stopwatch = ThreadCpuStopwatch.StartNew();
        var html = MarkdownHtmlRenderer.ToHtml(tree);
        stopwatch.Stop();

        Assert.StartsWith("<p dir=\"rtl\">[[", html, StringComparison.Ordinal);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Rendering took {stopwatch.Elapsed}");
    }

    // Collecting and blanking the attributes of a pipe table row was quadratic in their number: 2.4 MB of attributes in a row
    // took 2 minutes, and 1.6 MB in a cell of the delimiter row took 8 minutes
    [Theory]
    [InlineData("| a | b |\n|---|---|\n| ", "a{.c} ", "")]
    [InlineData("| a |\n|-", "{.c}", "-|\n")]
    public void ManyAttributesInAPipeTableRowAreLinear(string prefix, string repeated, string suffix)
    {
        // Compare two sizes instead of using a fixed time limit, which depends on the speed of the machine.
        // Four times the input is about four times slower when linear, and sixteen times when quadratic.
        // The CPU time of the thread does not include the time spent waiting for a core on a busy CI runner, the fastest of
        // two runs of each size reduces the remaining noise, and a large size that runs fast enough passes anyway.
        Measure(10_000);
        var small = Min(Measure(50_000), Measure(50_000));
        var large = Min(Measure(200_000), Measure(200_000));
        Assert.True(large < small * 8 || large < TimeSpan.FromSeconds(2), $"50,000 repetitions took {small}, 200,000 repetitions took {large}");

        static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

        TimeSpan Measure(int count)
        {
            var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Advanced };
            var text = prefix + string.Concat(Enumerable.Repeat(repeated, count)) + suffix;

            var stopwatch = ThreadCpuStopwatch.StartNew();
            var tree =MarkdownSyntaxTree.ParseText(text, options);
            var html = MarkdownHtmlRenderer.ToHtml(tree);
            var elapsed = stopwatch.Elapsed;

            Assert.StartsWith("<table", html, StringComparison.Ordinal);
            Assert.Equal(text, tree.GetRoot().ToFullString());
            return elapsed;
        }
    }

    // The rest of the paragraph was read again after each table, for the attributes: 140 KB took several seconds and allocated 0.5 GB
    // to 4.5 GB
    [Theory]
    [InlineData("|a|b|\n|-|-|\nx{.a}\n", "class=\"a\"")]
    [InlineData("|a|b|\n|-|-|{.a}\nx\n", "<p>x</p>")]
    public void ManyPipeTablesWithAttributesInAParagraphAreLinear(string table, string expected)
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables | MarkdownExtensions.GenericAttributes };
        AssertLinearMemory(1_000, count =>
        {
            var html = MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText(Repeat(table, count), options));
            Assert.HasCount(count + 1, html.Split("<table"));
            Assert.HasCount(count + 1, html.Split(expected));
        });
    }

    // The patterns of the entities and of the tags, which the scanners of the parser read by hand
    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "The fixed seed makes the texts the same for each run")]
    public void EntitiesAndTagsAreTheOnesOfTheirPatterns()
    {
        const string AttributeValue = "(?:[^\"'=<>`\\x00-\\x20]+|'[^']*'|\"[^\"]*\")";
        const string Attribute = "(?:[ \\t\\n\\v\\f\\r]+[a-zA-Z_:][a-zA-Z0-9:._-]*(?:[ \\t\\n\\v\\f\\r]*=[ \\t\\n\\v\\f\\r]*" + AttributeValue + ")?)";
        var tag = new Regex("^(?:<[A-Za-z][A-Za-z0-9-]*" + Attribute + "*[ \\t\\n\\v\\f\\r]*/?>|</[A-Za-z][A-Za-z0-9-]*[ \\t\\n\\v\\f\\r]*>)", RegexOptions.CultureInvariant, Timeout.InfiniteTimeSpan);
        var entity = new Regex("^&(?:#[xX][a-fA-F0-9]{1,6}|#[0-9]{1,7}|[a-zA-Z][a-zA-Z0-9]{1,31});", RegexOptions.CultureInvariant, Timeout.InfiniteTimeSpan);
        string[] tagParts = ["a", "b-1", " ", "\n", "\v", "/", "=", "\"", "'", ">", "<", "`", "_", ":", ".", "\0", "\u00E9", " c=d", " e='f'", " g=\"h\""];
        string[] entityParts = ["a", "Z", "9", "f", "#", "x", "X", ";", "&", "12345", "abcdefghij", "\u00E9"];
        var random = new Random(42);
        var tagCount = 0;
        var entityCount = 0;
        for (var i = 0; i < 20_000; i++)
        {
            var tagText = (i % 4 == 0 ? "</" : "<") + (i % 8 == 1 ? "" : "a") + CreateText(tagParts);
            var tagLength = Scanners.GetHtmlTagLength(tagText);
            Assert.Equal(tag.Match(tagText).Length, tagLength, tagText);
            tagCount += tagLength > 0 ? 1 : 0;

            var entityText = "&" + CreateText(entityParts) + (i % 2 == 0 ? ";" : "");
            var entityLength = Scanners.GetEntityLength(entityText);
            Assert.Equal(entity.Match(entityText).Length, entityLength, entityText);
            entityCount += entityLength > 0 ? 1 : 0;
        }

        Assert.True(tagCount > 1_000);
        Assert.True(entityCount > 1_000);

        string CreateText(string[] parts) => string.Concat(Enumerable.Range(0, random.Next(9)).Select(_ => parts[random.Next(parts.Length)]));
    }

    [Theory]
    [InlineData("a", 31, true)]
    [InlineData("a", 32, true)]
    [InlineData("a", 33, false)]
    [InlineData("#1", 6, true)]
    [InlineData("#1", 7, true)]
    [InlineData("#1", 8, false)]
    [InlineData("#xA", 6, true)]
    [InlineData("#xA", 7, false)]
    public void AnEntityHasAMaximumLength(string start, int count, bool isEntity)
    {
        var text = "&" + start + new string(start[^1], count - 1) + ";";

        Assert.Equal(isEntity ? text.Length : 0, Scanners.GetEntityLength(text));
        Assert.Equal(isEntity ? text.Length : 0, Scanners.GetEntityLength(text + "a;"));
        Assert.Equal(0, Scanners.GetEntityLength(text.AsSpan(0, text.Length - 1)));
    }

    // The runs of a paragraph do not fit in the first buffer, and the inlines of the links and of the extensions are matched while
    // the runs before them are still open
    [Fact]
    public void ManyDelimiterRunsAreMatchedAroundNestedInlines()
    {
        // The renderer writes the content of an extension without a node renderer
        const string Text = "*a **b [c *d* _e](f) {{g *h* **i}} j** k* ";
        const string Html = "<em>a <strong>b <a href=\"f\">c <em>d</em> _e</a> g <em>h</em> **i j</strong> k</em>";
        var options = new MarkdownParseOptions { SyntaxExtensions = [new SpanExtension()] };
        foreach (var count in (int[])[1, 2, 3, 100])
        {
            var tree = MarkdownSyntaxTree.ParseText(Repeat(Text, count), options);
            Assert.Equal("<p>" + string.Join(' ', Enumerable.Repeat(Html, count)) + "</p>\n", AllHtmlRenderers.ToHtml(tree));
        }
    }

    [Fact]
    public void ManyCharactersOfDelimitersAreMatchedSeparately()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.EmphasisExtras | MarkdownExtensions.Citations | MarkdownExtensions.CustomContainers };
        const string Text = "a* b_ c~ d^ e++ f== g\"\" h:: *a* _b_ ~c~ ^d^ ++e++ ==f== \"\"g\"\" ::h::";
        const string Html = "<p>a* b_ c~ d^ e++ f== g\"\" h:: <em>a</em> <em>b</em> <sub>c</sub> <sup>d</sup> <ins>e</ins> <mark>f</mark> <cite>g</cite> <span>h</span></p>\n";
        Assert.Equal(Html.Replace("\"\"", "&quot;&quot;", StringComparison.Ordinal), AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(Text, options)));
    }

    [Theory]
    [InlineData("[\u00DC \n B]: /u\n\n[\u00FC b] [x][\u00DC  B] [\u00DC B][]", "<p><a href=\"/u\">\u00FC b</a> <a href=\"/u\">x</a> <a href=\"/u\">\u00DC B</a></p>\n")]
    [InlineData("[A\nB]: /u\n[a b]: /v\n[C]: /w '\nt\n'\n\n[x][a\nb] [c] [d]", "<p><a href=\"/u\">x</a> <a href=\"/w\" title=\"\nt\n\">c</a> [d]</p>\n")]
    [InlineData("[A|B]: /u\n\n| [x][a\\|b] |\n| --- |\n| [A\\|B] |\n", "<table>\n<thead>\n<tr>\n<th><a href=\"/u\">x</a></th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td><a href=\"/u\">A|B</a></td>\n</tr>\n</tbody>\n</table>\n")]
    public void ReferencesAreFoundByTheirNormalizedLabel(string text, string expected)
    {
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(text, MarkdownParseOptions.GitHubFlavored)));
    }

    // Four times the input takes about four times the time when linear, and sixteen times when quadratic
    [Theory]
    [InlineData("", "_a ", "b* b_ ", "", MarkdownExtensions.None)]
    [InlineData("", "_a ` ", "b* b_ ` ", "", MarkdownExtensions.None)]
    [InlineData("", "![", "[a](b)", "", MarkdownExtensions.None)]
    [InlineData("", "<a b=c ", "", "", MarkdownExtensions.None)]
    [InlineData("", "&a", "&#1", "", MarkdownExtensions.None)]
    [InlineData("", "_www.a", "", "", MarkdownExtensions.Autolinks)]
    [InlineData("", "_http://a", "", "", MarkdownExtensions.MarkdigAutolinks)]
    [InlineData("", @"\\$ ", "", "", MarkdownExtensions.Mathematics)]
    [InlineData("", "{.a} ", "", "", MarkdownExtensions.GenericAttributes)]
    [InlineData("x", " {a}", "", "", MarkdownExtensions.GenericAttributes)]
    [InlineData("a|b\n", ":|:|:|:|:|:|:|:|:|:|", "", "-", MarkdownExtensions.PipeTables)]
    [InlineData("*[!]: x\n\n", "!", "", "", MarkdownExtensions.Abbreviations)]
    public void ParsesRepeatedInlinesInLinearTime(string prefix, string first, string second, string suffix, MarkdownExtensions extensions)
    {
        var options = new MarkdownParseOptions { Extensions = extensions };
        AssertLinearTime(20_000, count =>
        {
            var text = prefix + Repeat(first, count) + Repeat(second, count) + suffix;
            var tree = MarkdownSyntaxTree.ParseText(text, options);
            Assert.NotEmpty(MarkdownHtmlRenderer.ToHtml(tree));
            Assert.Equal(text, tree.GetRoot().ToFullString());
        });
    }

    [Theory]
    [InlineData("remove", "a\n\n")]
    [InlineData("remove", "> a\n>\n\n")]
    [InlineData("replace", "> a\n>\n\n")]
    [InlineData("insert", "a\n\n")]
    public void EditsManyBlocksInLinearTime(string edit, string block)
    {
        AssertLinearTime(30_000, count =>
        {
            var tree = MarkdownSyntaxTree.ParseText(Repeat(block, count));
            var editor = new MarkdownSyntaxTreeEditor(tree);
            var blocks = tree.GetRoot().Blocks;
            for (var i = 0; i < blocks.Length; i += 2)
            {
                switch (edit)
                {
                    case "remove":
                        editor.RemoveBlock(blocks[i]);
                        break;
                    case "replace":
                        editor.ReplaceBlock(blocks[i], "b");
                        break;
                    default:
                        editor.InsertBlocksBefore(blocks[i], "b\n\n");
                        break;
                }
            }

            Assert.HasCount(edit switch { "remove" => count / 2, "replace" => count, _ => count * 3 / 2 }, editor.GetChangedTree().GetRoot().Blocks);
        });
    }

    [Fact]
    public void ChangesTheLevelOfALongSetextHeadingInLinearMemory()
    {
        AssertLinearMemory(2_000, count =>
        {
            var heading = Assert.IsType<MarkdownHeadingSyntax>(MarkdownSyntaxTree.ParseText(Repeat("a *b\nc*\n", count) + "===\n").GetRoot().Blocks[0]);
            Assert.Equal(count * 2, heading.WithLevel(3).ToFullString().Count(c => c == '*'));
        });
    }

    // The definitions of the document are shared by the parts of the document that are parsed on their own
    [Fact]
    public void TheCellsOfAGridTableShareTheDefinitions()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GridTables | MarkdownExtensions.Footnotes | MarkdownExtensions.Abbreviations };
        AssertLinearMemory(1_000, count =>
        {
            var text = new StringBuilder();
            for (var i = 0; i < count; i++)
            {
                text.Append(CultureInfo.InvariantCulture, $"[r{i}]: /u\n");
            }

            text.Append("\n+-----+\n").Append(Repeat("| [r0]|\n+-----+\n", count));
            var html = MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText(text.ToString(), options));
            Assert.HasCount(count + 1, html.Split("<a href=\"/u\">r0</a>"));
        });
    }

    [Fact]
    public void TheBlocksWithNewAttributesShareTheDefinitions()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes };
        AssertLinearMemory(1_000, count =>
        {
            var text = new StringBuilder();
            for (var i = 0; i < count; i++)
            {
                text.Append(CultureInfo.InvariantCulture, $"a [r{i}]\n\n");
            }

            for (var i = 0; i < count; i++)
            {
                text.Append(CultureInfo.InvariantCulture, $"[r{i}]: /u\n");
            }

            foreach (var paragraph in MarkdownSyntaxTree.ParseText(text.ToString(), options).GetRoot().Blocks.OfType<MarkdownParagraphSyntax>())
            {
                Assert.EndsWith("{.x}", paragraph.WithGenericAttributes(MarkdownGenericAttributes.Empty with { Classes = ["x"] }).ToString(), StringComparison.Ordinal);
            }
        });
    }

    // Writing the blocks nested in each other took an exponential time: 20 levels took seconds
    [Theory]
    [InlineData(4, "- a\n\nt\n:   b\n", "", MarkdownExtensions.DefinitionLists)]
    [InlineData(3, "-  [a|b]\n   -|-\n", "\n[a|b]: /u\n", MarkdownExtensions.Advanced)]
    [InlineData(3, "-  [a|b]\n   -|-\n", "", MarkdownExtensions.Advanced)]
    [InlineData(4, "-\ta\n", "", MarkdownExtensions.Advanced)]
    [InlineData(4, "-\t| a\n", "", MarkdownExtensions.Advanced)]
    public void FormatsNestedBlocksInLinearTime(int indentation, string block, string suffix, MarkdownExtensions extensions)
    {
        var text = new StringBuilder();
        for (var i = 0; i < 100; i++)
        {
            foreach (var line in block.TrimEnd('\n').Split('\n'))
            {
                text.Append(line.Length == 0 ? "" : new string(' ', i * indentation)).Append(line).Append('\n');
            }
        }

        var tree = MarkdownSyntaxTree.ParseText(text.Append(suffix).ToString(), new MarkdownParseOptions { Extensions = extensions });
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var formatted = MarkdownFormatter.FormatText(tree, options: null);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        Assert.True(allocated < 100_000_000, $"{allocated} bytes are allocated");
        Assert.Equal(AllHtmlRenderers.ToHtml(tree), AllHtmlRenderers.ToHtml(formatted, tree.Options));
    }

    [Theory]
    [InlineData(1_000)]
    [InlineData(80_000)]
    public void FormatterDoesNotAlignATableWithALongCell(int length)
    {
        var text = "|a|\n|-|\n|" + new string('x', length) + "|\n" + Repeat("|a|\n", length / 4);
        var tree = MarkdownSyntaxTree.ParseText(text, MarkdownParseOptions.GitHubFlavored);

        Assert.Equal(text, MarkdownFormatter.FormatText(tree, options: null));
    }

    // The markers of the containers, which the formatter writes again, do not change whether the table is aligned
    [Theory]
    [InlineData(">")]
    [InlineData(">>")]
    [InlineData(">  ")]
    public void FormattingATableOfABlockQuoteWithALongCellIsStable(string marker)
    {
        for (var width = 40; width < 200; width += 4)
        {
            string[] lines = ["|a|", "|-|", "|" + new string('x', width) + "|", .. Enumerable.Repeat("|a|", 200)];
            var tree = MarkdownSyntaxTree.ParseText(string.Concat(lines.Select(line => marker + line + "\n")), MarkdownParseOptions.GitHubFlavored);

            var formatted = MarkdownFormatter.FormatText(tree, options: null);

            Assert.Equal(formatted, MarkdownFormatter.FormatText(MarkdownSyntaxTree.ParseText(formatted, MarkdownParseOptions.GitHubFlavored), options: null));
        }
    }

    [Fact]
    public void FormatterAlignsATableWithALongerCell()
    {
        var tree = MarkdownSyntaxTree.ParseText("|a|b|\n|-|-|\n|" + new string('x', 60) + "|c|\n|d|e|\n", MarkdownParseOptions.GitHubFlavored);

        var formatted = MarkdownFormatter.FormatText(tree, options: null);

        Assert.All(formatted.TrimEnd('\n').Split('\n'), line => Assert.HasCount(70, line));
    }

    [Fact]
    public void FormattingATableRowAtTheMaximumNestingDepthIsStable()
    {
        var options = new MarkdownParseOptions
        {
            Extensions = MarkdownExtensions.PipeTables,
            MaximumNestingDepth = 4,
            PipeTableOptions = new MarkdownPipeTableOptions { RequireHeaderSeparator = false, UseHeaderForColumnCount = true, InferColumnWidthsFromSeparator = true },
        };

        var formatted = MarkdownFormatter.FormatText(MarkdownSyntaxTree.ParseText("* >>>>m\n-- | --\n", options), options: null);

        Assert.Equal("- > > > >m\n  > > >\n  > > > -- | --\n", formatted);
        Assert.Equal(formatted, MarkdownFormatter.FormatText(MarkdownSyntaxTree.ParseText(formatted, options), options: null));
    }

    // The destination and the title of a definition are written for each reference to it: a short text gave a huge output
    [Theory]
    [InlineData("[a]: /{0}\n\n", "[a]\n", 'u')]
    [InlineData("[a]: /u '{0}'\n\n", "[a]\n", '"')]
    [InlineData("[a]: /{0}\n\n", "![x][a]\n", 'u')]
    public void ReferencesAddALimitedText(string definition, string reference, char repeated)
    {
        const int Count = 16_000;
        var text = definition.Replace("{0}", new string(repeated, Count * 4), StringComparison.Ordinal) + Repeat(reference, Count);

        var html = AllHtmlRenderers.ToHtml(text);

        // The limit is the length of the text, and a character can be written as an entity of 6 characters
        Assert.HasCountLessThan(text.Length * 8, html);
        Assert.True(html.Contains("<a href=", StringComparison.Ordinal) || html.Contains("<img src=", StringComparison.Ordinal));
        Assert.EndsWith(reference.TrimEnd('\n') + "</p>\n", html, StringComparison.Ordinal);
    }

    [Fact]
    public void ManyReferencesToAUsualDefinitionAreLinks()
    {
        var html = AllHtmlRenderers.ToHtml("[a]: https://example.com/a \"Title\"\n\n" + Repeat("[a]\n", 2_000));

        Assert.HasCount(2_001, html.Split("<a href=\"https://example.com/a\" title=\"Title\">a</a>"));
    }

    [Fact]
    public void AReferenceOverTheLimitIsWrittenAsText()
    {
        var html = AllHtmlRenderers.ToHtml("[a]: /" + new string('u', 99_990) + "\n\n[a] [*x*][a] ![*y*][a] [a][] [a]\n");

        Assert.EndsWith("\">a</a> [<em>x</em>][a] ![<em>y</em>][a] [a][] [a]</p>\n", html, StringComparison.Ordinal);
    }

    // The limits are the ones of the document, which the cells of its grid tables share
    [Theory]
    [InlineData(MarkdownExtensions.Tables, false)]
    [InlineData(MarkdownExtensions.PipeTables, false)]
    [InlineData(MarkdownExtensions.PipeTables | MarkdownExtensions.GridTables, true)]
    public void TheEmptyCellsOfTheTablesOfADocumentAreLimited(MarkdownExtensions extensions, bool inGridTable)
    {
        var table = "|" + Repeat("a|", 700) + "\n|" + Repeat("-|", 700) + "\n" + Repeat("|a|b|\n", 700);
        var one = GetLength(1);
        var many = GetLength(8);

        Assert.True(many < one * 2.5, $"One table gives {one} characters, and 8 tables {many}");

        int GetLength(int count)
        {
            var content = inGridTable ? string.Concat(table.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => "|" + line + "\n")) : table;
            var text = inGridTable ? "+---+\n" + Repeat(content + "+---+\n", count) : Repeat(content + "\n", count);
            var html = AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = extensions }));
            Assert.HasCount((inGridTable ? count + 1 : count) + 1, html.Split("<table>"));
            return html.Length;
        }
    }

    [Fact]
    public void TheAbbreviationsOfTheCellsShareTheLimitOfTheDocument()
    {
        var cell = "| *[A]: " + new string('t', 450) + "\n|\n| " + Repeat("A ", 220) + "\n+---+\n";
        var html = AllHtmlRenderers.ToHtml("+---+\n" + Repeat(cell, 50), new MarkdownParseOptions { Extensions = MarkdownExtensions.Advanced });

        Assert.InRange(html.Count(c => c == 't'), 50_000, 160_000);
    }

    [Theory]
    [InlineData("<div>\n<script\n\nx", "<div>\n&lt;script\n<p>x</p>\n")]
    [InlineData("> <div>\n> <script\n\nx", "<blockquote>\n<div>\n&lt;script\n</blockquote>\n<p>x</p>\n")]
    [InlineData("<div>\n<script", "<div>\n&lt;script\n")]
    [InlineData("<div>\n<script\n\n1;document.title='EXECUTED'/*\n\n<div>\n*/\n</script\n\nx\n", "<div>\n&lt;script\n<p>1;document.title='EXECUTED'/*</p>\n<div>\n*/\n&lt;/script\n<p>x</p>\n")]
    public void TagFilterEscapesATagThatEndsAnHtmlBlock(string text, string expected)
    {
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(text, MarkdownParseOptions.GitHubFlavored));
    }

    [Fact]
    public void AListHasOneTypeAndOneStartAttribute()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes | MarkdownExtensions.ListExtras };

        Assert.Equal("<ol type=\"a\" start=\"9\">\n<li>x</li>\n</ol>\n", AllHtmlRenderers.ToHtml("{type=A start=9}\na. x\n", options));
        Assert.Equal("<ol type=\"a\" start=\"2\">\n<li>x</li>\n</ol>\n", AllHtmlRenderers.ToHtml("{type=A start=9}\nb. x\n", options));
        Assert.Equal("<ol type=\"A\" start=\"9\">\n<li>x</li>\n</ol>\n", AllHtmlRenderers.ToHtml("{type=A start=9}\n1. x\n", options));
    }

    [Fact]
    public void AnAttributeNamedIdHasThePrefixOfTheIds()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes };
        var rendererOptions = new MarkdownHtmlRendererOptions { IdPrefix = "p-", AttributeFilter = name => name == "id" };

        Assert.Equal("<h1 id=\"p-foo\">h</h1>\n", AllHtmlRenderers.ToHtml("# h {id=foo}\n", options, rendererOptions));
        Assert.Equal("<h1 id=\"p-foo\">h</h1>\n", AllHtmlRenderers.ToHtml("# h {#foo}\n", options, rendererOptions));
        Assert.Equal("<h1>h</h1>\n", AllHtmlRenderers.ToHtml("# h {id=foo}\n", options));
    }

    [Fact]
    public void ASmartyPantsReplacementIsTextInAnAttribute()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.SmartyPants };
        var rendererOptions = new MarkdownHtmlRendererOptions
        {
            SmartyPants = new Dictionary<MarkdownSmartyPant, string>
            {
                [MarkdownSmartyPant.LeftDoubleQuote] = "<q>\"&laquo;",
                [MarkdownSmartyPant.RightDoubleQuote] = "\"</q>",
            },
        };

        Assert.Equal("<p><img src=\"u\" alt=\"a &quot;\u00ABonerror=alert(1) x&quot; b\" /></p>\n", AllHtmlRenderers.ToHtml("![a \"onerror=alert(1) x\" b](u)", options, rendererOptions));
        Assert.Equal("<p>a <q>\"&laquo;b\"</q></p>\n", AllHtmlRenderers.ToHtml("a \"b\"", options, rendererOptions));
        Assert.Equal("a \"\u00ABb\"", MarkdownConverter.ToPlainText("a \"b\"", options, rendererOptions).TrimEnd());
        Assert.Equal("<p><img src=\"u\" alt=\"a &ldquo;b&rdquo;\" /></p>\n", AllHtmlRenderers.ToHtml("![a \"b\"](u)", options));
    }

    [Theory]
    [InlineData("- a\n\n  b\n")]
    [InlineData("- a\n\n- b\n")]
    [InlineData("- a\n- b\n")]
    [InlineData("- a\n  - b\n\n  - c\n")]
    public void AListIsTightInAnAlertAsInABlockQuote(string text)
    {
        var quoted = string.Concat(text.TrimEnd('\n').Split('\n').Select(line => line.Length == 0 ? ">\n" : "> " + line + "\n"));
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Alerts };
        var alert = MarkdownSyntaxTree.ParseText("> [!NOTE]\n" + quoted, options);
        var quote = MarkdownSyntaxTree.ParseText(quoted, options);

        var quoteHtml = AllHtmlRenderers.ToHtml(quote);
        Assert.Contains(quoteHtml["<blockquote>\n".Length..^"</blockquote>\n".Length], AllHtmlRenderers.ToHtml(alert), StringComparison.Ordinal);
        Assert.Equal(quote.GetRoot().DescendantNodes().OfType<MarkdownListSyntax>().Select(list => list.IsTight), alert.GetRoot().DescendantNodes().OfType<MarkdownListSyntax>().Select(list => list.IsTight));
        Assert.Equal("> [!NOTE]\n>\n" + quoted, MarkdownFormatter.FormatText(alert, options: null));
    }

    [Theory]
    [InlineData("- <pre>\n\ta\n  </pre>\n", "- <pre>\n    a\n  </pre>\n", "<pre>\n  a\n</pre>")]
    [InlineData("1. <pre>\n\ta\n\t\tb\n   </pre>\n", "1. <pre>\n    a\n        b\n   </pre>\n", "<pre>\n a\n \tb\n</pre>")]
    public void AnHtmlBlockKeepsTheColumnsOfAPartialTab(string text, string spaces, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text);
        var html = tree.GetRoot().DescendantNodes().OfType<MarkdownHtmlBlockSyntax>().Single().Html;

        Assert.Equal(expected, html);
        Assert.Contains(expected, AllHtmlRenderers.ToHtml(tree), StringComparison.Ordinal);
        Assert.Equal(expected.Replace("\t", "    ", StringComparison.Ordinal), MarkdownSyntaxTree.ParseText(spaces).GetRoot().DescendantNodes().OfType<MarkdownHtmlBlockSyntax>().Single().Html);
        var formatted = MarkdownFormatter.FormatText(tree, options: null);
        Assert.Equal(expected, MarkdownSyntaxTree.ParseText(formatted).GetRoot().DescendantNodes().OfType<MarkdownHtmlBlockSyntax>().Single().Html);
    }

    [Theory]
    [InlineData(1, "> - a\n> - b\n> - c\n", "<blockquote>\n<ul>\n<li>a</li>\n<li>b</li>\n<li>c</li>\n</ul>\n</blockquote>\n")]
    [InlineData(1, "> > - a\n> > - b\n", "<blockquote>\n<blockquote>\n<p>- a\n- b</p>\n</blockquote>\n</blockquote>\n")]
    public void TheItemsOfAListAtTheMaximumNestingDepthAreAllItems(int depth, string text, string expected)
    {
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(text, new MarkdownParseOptions { MaximumNestingDepth = depth }));
    }

    [Fact]
    public void AFormFeedAfterATableIsNotABlankLine()
    {
        Assert.Contains("<li>b</li>", AllHtmlRenderers.ToHtml("- | a |\n  |---|\n  | c |\f\n- b\n", MarkdownParseOptions.GitHubFlavored), StringComparison.Ordinal);
        Assert.Contains("<li>\n<p>b</p>\n</li>", AllHtmlRenderers.ToHtml("- | a |\n  |---|\n  | c |\n\n- b\n", MarkdownParseOptions.GitHubFlavored), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://\u00E9.com", true)]
    [InlineData("http://\u65E5\u672C\u8A9E.jp/a", true)]
    [InlineData("www.\u00E9.com", true)]
    [InlineData("http://a\u00E9.com", true)]
    [InlineData("http://\U00010400.com", true)]
    [InlineData("http://-a.com", false)]
    [InlineData("http:// a", false)]
    [InlineData("http://.", false)]
    [InlineData("http://\u3000a.com", false)]
    public void GitHubAutolinksCanHaveAHostThatIsNotAscii(string text, bool isLink)
    {
        var html = AllHtmlRenderers.ToHtml(text + "\n", MarkdownParseOptions.GitHubFlavored);

        Assert.Equal(isLink, html.EndsWith("\">" + text + "</a></p>\n", StringComparison.Ordinal), html);
        Assert.Equal(isLink, html.Contains("<a ", StringComparison.Ordinal), html);
    }

    [Fact]
    public void ANullCharacterIsAReplacementCharacterForTheEmphasis()
    {
        Assert.Equal("<p>a*\uFFFDb*</p>\n", AllHtmlRenderers.ToHtml("a*\0b*\n"));
        Assert.Equal("<p>*a\uFFFD*b</p>\n", AllHtmlRenderers.ToHtml("*a\0*b\n"));
        Assert.Equal(AllHtmlRenderers.ToHtml("a*\uFFFDb* *a\uFFFD*b\n"), AllHtmlRenderers.ToHtml("a*\0b* *a\0*b\n"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    public void ALinkLabelHasAtMost999Characters(string suffix)
    {
        const string Definition = "\n\n[a b]: /u\n";

        Assert.Contains("<a href=\"/u\">", AllHtmlRenderers.ToHtml("[a" + new string(' ', 997) + "b]" + suffix + Definition), StringComparison.Ordinal);
        Assert.DoesNotContain("<a ", AllHtmlRenderers.ToHtml("[a" + new string(' ', 998) + "b]" + suffix + Definition), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[foo][ ]", "<p><a href=\"/u\">foo</a>[ ]</p>\n")]
    [InlineData("[foo][\n]", "<p><a href=\"/u\">foo</a>[\n]</p>\n")]
    [InlineData("[foo][]", "<p><a href=\"/u\">foo</a></p>\n")]
    [InlineData("[foo][bar]", "<p>[foo][bar]</p>\n")]
    public void ABlankLabelIsNotALabel(string text, string expected)
    {
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(text + "\n\n[foo]: /u\n"));
    }

    [Fact]
    public void AnEmailAddressInACustomDelimiterIsALink()
    {
        var options = MarkdownParseOptions.GitHubFlavored with { SyntaxExtensions = [new MarkdownDelimiterExtension("hl", '%')] };
        var tree = MarkdownSyntaxTree.ParseText("%%a@b.com%%\n", options);

        Assert.Equal("a@b.com", Assert.Single(tree.GetRoot().DescendantNodes().OfType<MarkdownExtensionInlineSyntax>()).DescendantNodes().OfType<MarkdownAutolinkSyntax>().Single().ToString());
    }

    [Theory]
    [InlineData("a\n:   x\n    :   y\n\nbc\n", "<dl>\n<dt>a</dt>\n<dd>\n<dl>\n<dt>x</dt>\n<dd>y</dd>\n</dl>\n</dd>\n</dl>\n<p>bc</p>\n")]
    [InlineData("a\n:   x\n    :   y\n\n# b\n", "<dl>\n<dt>a</dt>\n<dd>\n<dl>\n<dt>x</dt>\n<dd>y</dd>\n</dl>\n</dd>\n</dl>\n<h1>b</h1>\n")]
    [InlineData("a\n:   x\n    :   y\n\nb\n:   c\n", "<dl>\n<dt>a</dt>\n<dd>\n<dl>\n<dt>x</dt>\n<dd>y</dd>\n</dl>\n</dd>\n<dt>b</dt>\n<dd>c</dd>\n</dl>\n")]
    [InlineData("a\n:   x\n    :   y\n        :   z\n\nb\n\nc\n", "<dl>\n<dt>a</dt>\n<dd>\n<dl>\n<dt>x</dt>\n<dd>\n<dl>\n<dt>y</dt>\n<dd>z</dd>\n</dl>\n</dd>\n</dl>\n</dd>\n</dl>\n<p>b</p>\n<p>c</p>\n")]
    public void ABlockAfterNestedDefinitionListsIsAfterTheOuterList(string text, string expected)
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.DefinitionLists };
        var tree = MarkdownSyntaxTree.ParseText(text, options);

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
        Assert.Equal(text, MarkdownFormatter.FormatText(tree, options: null));
    }

    // As Markdig 1.8.0, a blank line in a definition closes its blocks: a list after it is another list
    [Theory]
    [InlineData("a\n:   - b\n\n- c\n", "<dl>\n<dt>a</dt>\n<dd>\n<ul>\n<li>b</li>\n</ul>\n</dd>\n</dl>\n<ul>\n<li>c</li>\n</ul>\n")]
    [InlineData("a\n:   - b\n- c\n", "<dl>\n<dt>a</dt>\n<dd>\n<ul>\n<li>b</li>\n<li>c</li>\n</ul>\n</dd>\n</dl>\n")]
    [InlineData("a\n:   - b\n\n1. c\n", "<dl>\n<dt>a</dt>\n<dd>\n<ul>\n<li>b</li>\n</ul>\n</dd>\n</dl>\n<ol>\n<li>c</li>\n</ol>\n")]
    [InlineData("a\n:   - b\n\n    - c\n", "<dl>\n<dt>a</dt>\n<dd>\n<ul>\n<li>b</li>\n</ul>\n<ul>\n<li>c</li>\n</ul>\n</dd>\n</dl>\n")]
    [InlineData("a\n:   - - b\n\n- c\n", "<dl>\n<dt>a</dt>\n<dd>\n<ul>\n<li>\n<ul>\n<li>b</li>\n</ul>\n</li>\n</ul>\n</dd>\n</dl>\n<ul>\n<li>c</li>\n</ul>\n")]
    [InlineData("a\n:   x\n\n    - b\n\n- c\n- d\n", "<dl>\n<dt>a</dt>\n<dd><p>x</p>\n<ul>\n<li>b</li>\n</ul>\n</dd>\n</dl>\n<ul>\n<li>c</li>\n<li>d</li>\n</ul>\n")]
    public void ABlankLineInADefinitionClosesItsLists(string text, string expected)
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.DefinitionLists | MarkdownExtensions.PipeTables };
        var tree = MarkdownSyntaxTree.ParseText(text, options);

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(MarkdownFormatter.FormatText(tree, options: null), options)));
    }

    // As Markdig 1.8.0, the paragraphs of a definition do not follow the tightness of the list around it, which a blank line in the
    // definition makes loose unless it is in the last block of the list
    [Theory]
    [InlineData("- t\n  :   d\n\n      a\n", "<ul>\n<li>\n<dl>\n<dt>t</dt>\n<dd><p>d</p>\n<p>a</p>\n</dd>\n</dl>\n</li>\n</ul>\n")]
    [InlineData("- t\n  :   d\n\n      a\n- x\n", "<ul>\n<li>\n<dl>\n<dt>t</dt>\n<dd><p>d</p>\n<p>a</p>\n</dd>\n</dl>\n</li>\n<li>\n<p>x</p>\n</li>\n</ul>\n")]
    [InlineData("> - t\n>   :   d\n>\n>       a\n> - x\n", "<blockquote>\n<ul>\n<li>\n<dl>\n<dt>t</dt>\n<dd><p>d</p>\n<p>a</p>\n</dd>\n</dl>\n</li>\n<li>\n<p>x</p>\n</li>\n</ul>\n</blockquote>\n")]
    [InlineData("- x\n- t\n  :   d\n\n      a\n", "<ul>\n<li>x</li>\n<li>\n<dl>\n<dt>t</dt>\n<dd><p>d</p>\n<p>a</p>\n</dd>\n</dl>\n</li>\n</ul>\n")]
    [InlineData("- t\n  :   d\n- x\n", "<ul>\n<li>\n<dl>\n<dt>t</dt>\n<dd>d</dd>\n</dl>\n</li>\n<li>x</li>\n</ul>\n")]
    [InlineData("- t\n  :   d\n      > q\n- x\n", "<ul>\n<li>\n<dl>\n<dt>t</dt>\n<dd><p>d</p>\n<blockquote>\n<p>q</p>\n</blockquote>\n</dd>\n</dl>\n</li>\n<li>x</li>\n</ul>\n")]
    [InlineData("- t\n  :   d\n\n  :   e\n- x\n", "<ul>\n<li>\n<dl>\n<dt>t</dt>\n<dd><p>d</p>\n</dd>\n<dd>e</dd>\n</dl>\n</li>\n<li>\n<p>x</p>\n</li>\n</ul>\n")]
    [InlineData("- t\n  :   d\n\n  u\n  :   e\n- x\n", "<ul>\n<li>\n<dl>\n<dt>t</dt>\n<dd>d</dd>\n<dt>u</dt>\n<dd>e</dd>\n</dl>\n</li>\n<li>x</li>\n</ul>\n")]
    [InlineData("- - t\n    :   d\n\n        a\n- x\n", "<ul>\n<li>\n<ul>\n<li>\n<dl>\n<dt>t</dt>\n<dd><p>d</p>\n<p>a</p>\n</dd>\n</dl>\n</li>\n</ul>\n</li>\n<li>\n<p>x</p>\n</li>\n</ul>\n")]
    public void TheParagraphsOfADefinitionInATightListKeepTheirTags(string text, string expected)
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.DefinitionLists | MarkdownExtensions.PipeTables };
        var tree = MarkdownSyntaxTree.ParseText(text, options);

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(MarkdownFormatter.FormatText(tree, options: null), options)));
    }

    // A note that only an unused note refers to is written
    [Fact]
    public void ANoteThatAnUnusedNoteRefersToIsWritten()
    {
        var html = AllHtmlRenderers.ToHtml("a[^a]\n\n[^a]: A\n\n[^d]: D [^e]\n\n[^e]: E\n\n[^f]: F\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.Footnotes });

        Assert.Contains("<li id=\"fn:2\">\n<p>E<a href=\"#fnref:2\"", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<p>D", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<p>F", html, StringComparison.Ordinal);
        Assert.DoesNotContain("id=\"fnref:2\"", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Text\n\n   - a\n   - b\n", "Text\n\n# New\n\n   - a\n   - b\n")]
    [InlineData("Text\n\n   ```\n   a\n   ```\n", "Text\n\n# New\n\n   ```\n   a\n   ```\n")]
    [InlineData("Text\n\n  - \tind\n", "Text\n\n# New\n\n  - \tind\n")]
    [InlineData("> Text\n>\n>- \tx\n", "> Text\n>\n># New\n>\n>- \tx\n")]
    [InlineData("- Text\n\n     - a\n     - b\n", "- Text\n\n  # New\n\n     - a\n     - b\n")]
    public void InsertsBlocksBeforeAnIndentedBlock(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text);
        var block = tree.GetRoot().DescendantNodes().OfType<MarkdownParagraphSyntax>().First().Parent!.ChildNodes().OfType<MarkdownBlockSyntax>().ElementAt(1);

        var updated = tree.InsertBlocksBefore(block, "# New\n\n");

        Assert.Equal(expected, updated.GetRoot().ToFullString());
        Assert.Equal(AllHtmlRenderers.ToHtml(tree), AllHtmlRenderers.ToHtml(updated).Replace("<h1>New</h1>\n", "", StringComparison.Ordinal));
    }

    [Fact]
    public void InsertsBlocksBeforeTheFirstBlockOfNestedItems()
    {
        var tree = MarkdownSyntaxTree.ParseText(">- - \tx\n");
        var list = tree.GetRoot().DescendantNodes().OfType<MarkdownListSyntax>().Last();

        Assert.Equal(">- # New\n>\n>   - \tx\n", tree.InsertBlocksBefore(list, "# New\n\n").GetRoot().ToFullString());
    }

    [Fact]
    public void AttributesOfAnIndentedListAreWrittenBeforeItsIndentation()
    {
        var tree = MarkdownSyntaxTree.ParseText("Text\n\n   - a\n   - b\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes });

        var updated = tree.WithGenericAttributes(tree.GetRoot().Blocks[1], MarkdownGenericAttributes.Empty with { Classes = ["x"] });

        Assert.Equal("Text\n\n{.x}\n   - a\n   - b\n", updated.GetRoot().ToFullString());
        Assert.Equal("<p>Text</p>\n<ul class=\"x\">\n<li>a</li>\n<li>b</li>\n</ul>\n", AllHtmlRenderers.ToHtml(updated));
    }

    [Theory]
    [InlineData("> a\n>\n\nb", "new\n\nb", "> a\n>\nnew\n\nb")]
    [InlineData("> a\n>\n>", "new", "> a\n>\n>\nnew")]
    [InlineData("> a\n> \n^^ b\n", "new\n^^ b\n", "> a\n> \nnew\n^^ b\n")]
    [InlineData("^^ a\n> \n> b\n", "new\n> \n> b\n", "^^ a\nnew\n> \n> b\n")]
    public void EditsOfABlockQuoteIncludeItsLastEmptyLines(string text, string replaced, string inserted)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.Footers });
        var quote = tree.GetRoot().Blocks[0];

        Assert.Equal(replaced, tree.ReplaceBlock(quote, "new").GetRoot().ToFullString());
        Assert.Equal(inserted, tree.InsertBlocksAfter(quote, "new").GetRoot().ToFullString());
    }

    [Theory]
    [InlineData(@"\begin{pmatrix}[x]\\ y\end{pmatrix}", "[x]y")]
    [InlineData(@"\begin{pmatrix}[1]&2\end{pmatrix}", "[1]2")]
    [InlineData(@"\begin{pmatrix*}[r]1&2\end{pmatrix*}", "12")]
    [InlineData(@"\begin{matrix}[r]&2\end{matrix}", "[r]2")]
    [InlineData(@"\begin{align}a&=b\\*[1em]c&=d\end{align}", "a=bc=d")]
    [InlineData(@"\begin{aligned}[t]a&=b\end{aligned}", "a=b")]
    [InlineData(@"\begin{gathered}[b]a\end{gathered}", "a")]
    [InlineData(@"\begin{array}[t]{cc}a&b\end{array}", "ab")]
    [InlineData(@"\begin{array}{@{}c@{}}a\end{array}", "a")]
    [InlineData(@"\begin{array}{*{3}{c}}a&b&c\end{array}", "abc")]
    [InlineData(@"\begin{array}{|*{2}{r|}l}a&b&c\end{array}", "abc")]
    [InlineData(@"\text{a\,b}", "ab")]
    [InlineData(@"\text{a \quad b}", "a\u00A0b")]
    [InlineData(@"\ulcorner x \urcorner \llcorner x \lrcorner", "\u231Cx\u231D\u231Ex\u231F")]
    public void ConvertsTheTextOfTheFormula(string math, string expected)
    {
        foreach (var rendering in (MarkdownMathRendering[])[MarkdownMathRendering.MathML, MarkdownMathRendering.MathMLStrict])
        {
            var html = ToMathML("$$\n" + math + "\n$$\n", rendering);
            Assert.DoesNotContain("<merror>", html, StringComparison.Ordinal);
            var text = System.Xml.Linq.XElement.Parse(html).Value;
            Assert.Equal(expected, math.Contains("pmatrix", StringComparison.Ordinal) ? text.Trim('(', ')') : text);
        }
    }

    // The style of a column is written on each of its cells: a short formula gave a huge output
    [Fact]
    public void ARepeatedColumnSeparatorIsWrittenOnce()
    {
        const string Rows = @"a&b\\c&d\end{array}$";

        Assert.Equal(ToMathML(@"$\begin{array}{c@{}c}" + Rows), ToMathML(@"$\begin{array}{c*{900}{@{}}c}" + Rows));
        Assert.Equal(ToMathML(@"$\begin{array}{@{}c|@{}c@{}}" + Rows), ToMathML(@"$\begin{array}{@{}@{}c|@{}@{}c@{}@{}}" + Rows));
    }

    [Fact]
    public void ARepeatedColumnIsLimited()
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var html = ToMathML(@"$\begin{array}{*{1000000}{c}}a\end{array} \begin{array}{*{900}{*{900}{*{900}{c}}}}a\end{array}$");
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        Assert.HasCount(3, html.Split("<merror>"));
        Assert.True(allocated < 10_000_000, $"{allocated} bytes are allocated");
    }

    [Theory]
    [InlineData(@"\begin{aligned}a&=b\\&+c\end{aligned}", "<mo form=\"infix\">+</mo><mi>c</mi>")]
    [InlineData(@"x \color{red} + y", "<mi>x</mi><mstyle mathcolor=\"red\"><mo form=\"infix\">+</mo><mi>y</mi></mstyle>")]
    [InlineData(@"a = \, -b", "<mspace width=\"0.1667em\"></mspace><mo form=\"prefix\">\u2212</mo><mi>b</mi>")]
    [InlineData(@"\color{red} - y", "<mstyle mathcolor=\"red\"><mo>\u2212</mo><mi>y</mi></mstyle>")]
    [InlineData(@"\color{red}a\;\color{blue}\;+\;b", "<mspace width=\"0.2778em\"></mspace><mo>+</mo><mspace width=\"0.2778em\"></mspace><mi>b</mi>")]
    [InlineData(@"\color{red}a\;\color{blue}+b", "<mstyle mathcolor=\"blue\"><mo form=\"infix\">+</mo><mi>b</mi></mstyle>")]
    [InlineData(@"\color{red}a=\;\color{blue}\;-b", "<mspace width=\"0.2778em\"></mspace><mo form=\"prefix\">\u2212</mo><mi>b</mi>")]
    [InlineData(@"\color{red}\;\color{blue}\;-b", "<mspace width=\"0.2778em\"></mspace><mo form=\"prefix\">\u2212</mo><mi>b</mi>")]
    [InlineData(@"\overset{a}{\;}+b", "</mover><mo>+</mo><mi>b</mi>")]
    [InlineData(@"a = ~ -b", "<mo form=\"prefix\">\u2212</mo><mi>b</mi>")]
    public void WritesTheFormOfTheOperatorsWhosePositionDoesNotGiveIt(string math, string expected)
    {
        Assert.Contains(expected, ToMathML("$$\n" + math + "\n$$\n", MarkdownMathRendering.MathMLStrict), StringComparison.Ordinal);
    }

    [Fact]
    public void ALengthOfAFormulaIsAFiniteNumber()
    {
        foreach (var length in (string[])["NaNem", "Infinityem", "-Infinityem", "\u221Eem"])
        {
            var html = ToMathML(@"$\hspace{" + length + "}$");
            Assert.Contains("<merror>", html, StringComparison.Ordinal);
            Assert.DoesNotContain("<mspace", html, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheSizesOfAFormulaDoNotMultiply()
    {
        // A size is relative to the one around it in MathML: 1 / 1.2
        Assert.Equal("<math class=\"math\" display=\"block\"><mstyle mathsize=\"1.2em\"><mi>a</mi><mstyle mathsize=\"0.8333em\"><mi>b</mi></mstyle></mstyle></math>\n", ToMathML("$$\n\\large a {\\normalsize b}\n$$\n"));
    }

    [Fact]
    public void AnEscapedPipeOfACellIsAPipeInAFormula()
    {
        var options = MarkdownParseOptions.GitHubFlavored with { Extensions = MarkdownParseOptions.GitHubFlavored.Extensions | MarkdownExtensions.Mathematics };
        var tree = MarkdownSyntaxTree.ParseText("| $a\\|b$ | `a\\|b` |\n|-|-|\n", options);

        Assert.Equal("a|b", tree.GetRoot().DescendantNodes().OfType<MarkdownMathInlineSyntax>().Single().Math);
        Assert.Contains("\\(a|b\\)", AllHtmlRenderers.ToHtml(tree), StringComparison.Ordinal);
    }

    // The stack of a thread is 1 MB by default on Windows, and a stack overflow stops the process
    [Theory]
    [InlineData(@"\begin{CD}@>")]
    [InlineData(@"\begin{matrix}")]
    [InlineData(@"\left(\begin{matrix}\sqrt")]
    [InlineData(@"\sqrt{")]
    [InlineData(@"\text{$")]
    [InlineData(@"\color{red}{")]
    [InlineData("x^{")]
    public void NestedFormulasDoNotOverflowAStackOf1MB(string construct)
    {
        var formula = "$" + Repeat(construct, 256) + "$";
        string[] texts = [formula, Repeat("> ", 126) + formula, Repeat("- ", 126) + Repeat("*", 126) + formula + Repeat("*", 126), Repeat("- ", 60) + Repeat("> ", 60) + formula];
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Mathematics };
        var count = 0;
        var thread = new Thread(() =>
        {
            foreach (var text in texts)
            {
                count += MarkdownConverter.ToHtml(text, options, new MarkdownHtmlRendererOptions { MathRendering = MarkdownMathRendering.MathML }).Contains("<merror>", StringComparison.Ordinal) ? 1 : 0;
            }
        }, maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();

        Assert.Equal(texts.Length, count);
    }

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));

    // Compares two sizes instead of using a fixed time limit, which depends on the speed of the machine. The CPU time of the thread does
    // not include the time spent waiting for a core on a busy CI runner, the fastest of two runs of each size reduces the remaining
    // noise, and a large size that runs fast enough passes anyway.
    private static void AssertLinearTime(int count, Action<int> action)
    {
        action(100);
        var small = Measure(count);
        var large = Measure(count * 4);
        Assert.True(large < small * 8 || large < TimeSpan.FromSeconds(2), $"{count} repetitions took {small}, {count * 4} repetitions took {large}");

        TimeSpan Measure(int count)
        {
            var fastest = TimeSpan.MaxValue;
            for (var i = 0; i < 2; i++)
            {
                var stopwatch = ThreadCpuStopwatch.StartNew();
                action(count);
                var elapsed = stopwatch.Elapsed;
                fastest = elapsed < fastest ? elapsed : fastest;
            }

            return fastest;
        }
    }

    private static void AssertLinearMemory(int count, Action<int> action)
    {
        action(100);
        var small = Measure(count);
        var large = Measure(count * 4);
        Assert.True(large < small * 7, $"{count} repetitions allocate {small} bytes, {count * 4} repetitions {large} bytes");

        long Measure(int count)
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            action(count);
            return GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
    }

    [Fact]
    public void TheAdvancedExtensionsAreTheOnesOfMarkdig()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Advanced };
        var tree = MarkdownSyntaxTree.ParseText("| a |\n|---|\n| www.example.com |\n\n+---+\n| b |\n+---+\n", options);

        Assert.Equal("<table>\n<thead>\n<tr>\n<th>a</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td><a href=\"http://www.example.com\">www.example.com</a></td>\n</tr>\n</tbody>\n</table>\n<table>\n<col style=\"width:100%\" />\n<tbody>\n<tr>\n<td>b</td>\n</tr>\n</tbody>\n</table>\n", AllHtmlRenderers.ToHtml(tree));
    }

    [Fact]
    public void FormatsADocument()
    {
        #region MarkdownFormatter_Usage
        var tree = MarkdownSyntaxTree.ParseText("""
            Title
            =====
            * one
            *   two

            3) a
            7) b

            Code:

                var x = 1;

            > quote
            continued

            | a | b |
            |-|:-:|
            | long cell | x |
            """, MarkdownParseOptions.GitHubFlavored);

        var formatted = MarkdownFormatter.Format(tree);

        Assert.Equal("""
            # Title

            - one
            - two

            3) a
            4) b

            Code:

            ```
            var x = 1;
            ```

            > quote
            > continued

            | a         | b   |
            | --------- | :-: |
            | long cell | x   |

            """, formatted.GetRoot().ToFullString());
        Assert.Equal(MarkdownHtmlRenderer.ToHtml(tree), MarkdownHtmlRenderer.ToHtml(formatted));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
        _ = AllHtmlRenderers.ToHtml(formatted);
    }

    [Fact]
    public void FormatsADocumentWithTheOptions()
    {
        #region MarkdownFormattingOptions_Usage
        var tree = MarkdownSyntaxTree.ParseText("Title\n=====\n\n- a\n- b\n\n```cs\nvar x = 1;\n```\n\n***\n");
        var options = new MarkdownFormattingOptions
        {
            NewLine = "\r\n",
            BulletListMarker = '*',
            UseAtxHeadings = false,
            UseFencedCodeBlocks = false,
            CodeFenceCharacter = '~',
            ThematicBreakCharacter = '_',
        };

        var text = MarkdownFormatter.FormatText(tree, options);

        Assert.Equal("Title\r\n===\r\n\r\n* a\r\n* b\r\n\r\n~~~cs\r\nvar x = 1;\r\n~~~\r\n\r\n___\r\n", text);
        #endregion
    }

    [Theory]
    [InlineData("a\n    # b\n", "a\n    # b\n")]
    [InlineData("> a\n    # b\n", "> a\n>     # b\n")]
    [InlineData("> a\n===\n", "> a\n>     ===\n")]
    [InlineData("> a\nb\n===\n", "> a\n> b\n>     ===\n")]
    [InlineData("a\nb\n===\n", "a\nb\n===\n")]
    [InlineData("- a\n* b\n", "- a\n\n* b\n")]
    [InlineData("* --\n", "* --\n")]
    [InlineData("* a\n  ***\n", "- a\n  ***\n")]
    [InlineData("a\n***\n", "a\n\n---\n")]
    [InlineData("# a #\n", "# a\n")]
    [InlineData("# a \\# #\n", "# a \\# #\n")]
    [InlineData("a\nb\n---\n", "a\nb\n---\n")]
    [InlineData("````\n```\n````\n", "````\n```\n````\n")]
    [InlineData("~~~ a`b\nx\n~~~\n", "~~~a`b\nx\n~~~\n")]
    [InlineData("~~~ ~a\nx\n~~~\n", "```~a\nx\n```\n")]
    [InlineData("~~~ `a\nx\n~~~\n", "~~~`a\nx\n~~~\n")]
    [InlineData(" -    one\n\n     two\n", "- one\n\n```\n two\n```\n")]
    [InlineData("a  \nb\\\nc\n", "a  \nb\\\nc\n")]
    [InlineData("[a]: /a\n[b]: /b\n", "[a]: /a\n[b]: /b\n")]
    [InlineData("", "")]
    [InlineData("a\r\nb\r\n", "a\r\nb\r\n")]
    public void FormatsTheBlocks(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text);

        var formatted = MarkdownFormatter.FormatText(tree, options: null);

        Assert.Equal(expected, formatted);
        Assert.Equal(AllHtmlRenderers.ToHtml(tree), AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(formatted)));
    }

    [Theory]
    [InlineData("[^]:|\n+-\n\t\tI) x", "[^]:|\n+-\n\t\tI) x")]
    [InlineData("[^a]: *b*\nc\n", "[^a]: *b*\n    c\n")]
    public void FormatterKeepsTheContentOfTheFootnotesThatAreNotReferredTo(string text, string expected)
    {
        // The HTML does not show these footnotes: their content is compared too, so a table of one does not become a paragraph
        var options = new MarkdownParseOptions
        {
            Extensions = Enum.GetValues<MarkdownExtensions>().Aggregate(MarkdownExtensions.None, (all, extension) => all | extension),
            PipeTableOptions = new MarkdownPipeTableOptions { RequireHeaderSeparator = false, UseHeaderForColumnCount = true },
        };
        var tree = MarkdownSyntaxTree.ParseText(text, options);

        var formatted = MarkdownFormatter.FormatText(tree, options: null);

        Assert.Equal(expected, formatted);
        Assert.Equal(formatted, MarkdownFormatter.FormatText(MarkdownSyntaxTree.ParseText(formatted, options), options: null));
    }

    [Fact]
    public void FormatterParsesTheFirstBlockOfTheItemsOfNestedLists()
    {
        // The marker of a list is checked with the first block of each item, not with the lists nested in it
        var calls = 0;
        var options = new MarkdownParseOptions { SyntaxExtensions = [new ParseHandlerExtension("count", "\u00A7", (ref MarkdownInlineParseContext context) =>
        {
            calls++;
            return false;
        })] };
        var text = string.Concat(Enumerable.Range(0, 50).Select(i => new string(' ', 2 * i) + "- \u00A7\n"));
        var tree = MarkdownSyntaxTree.ParseText(text, options);
        calls = 0;

        var formatted = MarkdownFormatter.FormatText(tree, options: null);

        Assert.Equal(text, formatted);
        Assert.InRange(calls, 0, 500, "The formatter parses the trigger characters of the text a few times each");
    }

    [Fact]
    public void FormatterWritesTheContainersNestedAfterListsOnce()
    {
        // Each custom container that is not closed contains the next list and the next container: the indentation of the
        // container after a list is the one of its opening fence, without writing its blocks
        var calls = 0;
        var options = new MarkdownParseOptions
        {
            Extensions = MarkdownExtensions.CustomContainers,
            SyntaxExtensions = [new ParseHandlerExtension("count", "§", (ref MarkdownInlineParseContext context) =>
            {
                calls++;
                return false;
            })],
        };
        var text = string.Concat(Enumerable.Range(0, 40).Select(i => "1. §\nb\n  :::spoiler\n"));
        var tree = MarkdownSyntaxTree.ParseText(text, options);
        calls = 0;

        var formatted = MarkdownFormatter.FormatText(tree, options: null);

        Assert.StartsWith("1. §\n   b\n\n:::spoiler\n1. §\n   b\n:::spoiler\n", formatted, StringComparison.Ordinal);
        Assert.InRange(calls, 0, 2000, "The formatter parses the trigger characters of the text a few times each");
    }

    [Theory]
    [InlineData("| a | b |\n|-|-|\n| `x \\| y` | z |\n", MarkdownExtensions.GitHubFlavored, "| a        | b   |\n| -------- | --- |\n| `x \\| y` | z   |\n")]
    [InlineData("| a {.c} | b |\n|-|-|\n| x | y |\n", MarkdownExtensions.Advanced, "| a {.c} | b |\n|-|-|\n| x | y |\n")]
    [InlineData("| a | b |\n|-|-|\n| [x\ny](u) | z |\n", MarkdownExtensions.Advanced, "| a | b |\n|-|-|\n| [x\ny](u) | z |\n")]
    [InlineData("Title {#id}\n===\n", MarkdownExtensions.Advanced, "Title {#id}\n===\n")]
    [InlineData("# Title {#id}\n", MarkdownExtensions.Advanced, "# Title {#id}\n")]
    [InlineData("Title\n===\n", MarkdownExtensions.Advanced, "# Title\n")]
    public void FormatterKeepsTheTablesAndHeadingsWithAttributesOrLineBreaks(string text, MarkdownExtensions extensions, string expected)
    {
        var options = new MarkdownParseOptions { Extensions = extensions };
        var tree = MarkdownSyntaxTree.ParseText(text, options);

        var formatted = MarkdownFormatter.FormatText(tree, options: null);

        Assert.Equal(expected, formatted);
        Assert.Equal(AllHtmlRenderers.ToHtml(tree), AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(formatted, options)));
    }

    [Fact]
    public void ParsesTheSameWithTheNodesThatThePreviousParsesOfTheThreadReuse()
    {
        // The inlines of a pipe table of Markdig are those of its whole paragraph: the hundreds of rows need more nodes than a
        // parse makes for itself, and the next parses of the thread reuse them
        var table = new StringBuilder("| a | b |\n|-|-|\n");
        for (var i = 0; i < 300; i++)
        {
            table.Append(CultureInfo.InvariantCulture, $"| *x{i}* [l](u{i}) | `c` **y** |\n");
        }

        var text = table.ToString();
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Advanced };
        string? expected = null;
        var thread = new Thread(() => expected = MarkdownConverter.ToHtml(text, options));
        thread.Start();
        thread.Join();

        Assert.Equal(expected, MarkdownConverter.ToHtml(text, options));
        Assert.Equal("<p><em>a</em> b</p>\n", MarkdownConverter.ToHtml("*a* b\n", options));
        Assert.Equal(expected, MarkdownConverter.ToHtml(text, options));
        Assert.Equal(text, MarkdownSyntaxTree.ParseText(text, options).GetRoot().ToFullString());
    }

    [Fact]
    public void FormatterAlignsTheTablesWithTheDisplayWidthOfTheCells()
    {
        // A wide character, an emoji and a flag use two columns of a monospace editor, and a combining mark none
        var tree = MarkdownSyntaxTree.ParseText("| a | b |\n|-|-|\n| \u6F22\u5B57 | x |\n| e\u0301 | \U0001F600 |\n| \U0001F1EB\U0001F1F7 | \u2764\uFE0F |\n| a\u200Bb | \uFF21 |\n", MarkdownParseOptions.GitHubFlavored);

        var formatted = MarkdownFormatter.FormatText(tree, options: null);

        Assert.Equal("| a    | b   |\n| ---- | --- |\n| \u6F22\u5B57 | x   |\n| e\u0301    | \U0001F600  |\n| \U0001F1EB\U0001F1F7   | \u2764\uFE0F  |\n| a\u200Bb   | \uFF21  |\n", formatted);
        Assert.Equal(AllHtmlRenderers.ToHtml(tree), AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(formatted, MarkdownParseOptions.GitHubFlavored)));
    }

    [Theory]
    [InlineData("", "", true)]
    [InlineData("a\nb", "a\nb", true)]
    [InlineData("a\r\nb", "a\nb", true)]
    [InlineData("a\rb", "a\r\nb", true)]
    [InlineData("a\r\r\nb", "a\n\nb", true)]
    [InlineData("a\r\n", "a\r", true)]
    [InlineData("\r\n", "\r\r\n", false)]
    [InlineData("a\r\n", "a\n\n", false)]
    [InlineData("a\n", "a", false)]
    [InlineData("a\nb", "a b", false)]
    [InlineData("ab", "a", false)]
    public void ComparesTheHtmlIgnoringLineEndings(string text, string other, bool expected)
    {
        Assert.Equal(expected, MarkdownHtmlRenderer.EqualsIgnoringLineEndings(text, other));
        Assert.Equal(expected, MarkdownHtmlRenderer.EqualsIgnoringLineEndings(other, text));
        Assert.Equal(expected, text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n') == other.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
    }

    [Theory]
    [InlineData("a\nb", "", true)]
    [InlineData("`a`\n*b*", "", true)]
    [InlineData("a\n===", "", false)]
    [InlineData("a\n- b", "", false)]
    [InlineData("a\n> b", "", false)]
    [InlineData("[a]: /url\nb", "", false)]
    [InlineData("[a]: /url", "", false)]
    [InlineData("", "", false)]
    [InlineData("a\n\nb", "", false)]
    [InlineData("a | b\n- | -", "", false)]
    [InlineData("a | b\n--- | ---", "gfm", false)]
    [InlineData("a | b", "gfm", true)]
    [InlineData("a | b\n- | -", "advanced", null)]
    [InlineData("a\nb", "advanced", true)]
    [InlineData("a\n:   b", "advanced", false)]
    [InlineData("a\n: b", "advanced", false)]
    [InlineData("a\n:b", "advanced", true)]
    [InlineData("---\na: b\n---", "advanced", false)]
    public void FindsASingleParagraphFromTheBlocks(string text, string options, bool? expected)
    {
        var parseOptions = options switch
        {
            "gfm" => MarkdownParseOptions.GitHubFlavored,
            "advanced" => new MarkdownParseOptions { Extensions = MarkdownExtensions.Advanced },
            _ => MarkdownParseOptions.Default,
        };

        var single = Parsing.BlockParser.IsSingleParagraph(text, parseOptions);

        Assert.Equal(expected, single);
        if (single is not null)
        {
            Assert.Equal(single, MarkdownSyntaxTree.ParseText(text, parseOptions).GetRoot().Blocks is [MarkdownParagraphSyntax]);
        }
    }

    [Theory]
    [InlineData("a *b* c\nd **e**\nf")]
    [InlineData("*a*\n_b_ c")]
    [InlineData("www.example.com\nwww.example.com")]
    [InlineData("$x$ and $y$\n$z$")]
    [InlineData("# a\n{g}\n\"|{.c}|-|\n|:-|")]
    [InlineData("{.c} a | b\n- | -\n{.d} c | d")]
    [InlineData("x\n\ny\n\n| a {.c} | b |\n| - {.e} | -: |\n| c | d {.f} |\n{.g}\n\n{.h} a | b\n{.i} - | -\nc | d")]
    [InlineData("# a {#b}\nc {.d}\n")]
    [InlineData("a\n\n  b\n  c\n\n> d\n> e")]
    [InlineData("<a@b.c>\na@b.c\n:smile: x")]
    public void LineEndingsDoNotChangeTheTree(string text)
    {
        // The inlines of the lines that follow each other with \n are read in the text itself, and the others in a copy
        var options = new MarkdownParseOptions { Extensions = Enum.GetValues<MarkdownExtensions>().Aggregate(MarkdownExtensions.None, (all, extension) => all | extension) };
        foreach (var parseOptions in new[] { MarkdownParseOptions.Default, MarkdownParseOptions.GitHubFlavored, options })
        {
            var lfTree = MarkdownSyntaxTree.ParseText(text, parseOptions);
            var crlfTree = MarkdownSyntaxTree.ParseText(text.Replace("\n", "\r\n", StringComparison.Ordinal), parseOptions);

            Assert.Equal(AllHtmlRenderers.ToHtml(lfTree), AllHtmlRenderers.ToHtml(crlfTree).Replace("\r\n", "\n", StringComparison.Ordinal));
            Assert.Equal(GetKindsAndValues(lfTree), GetKindsAndValues(crlfTree));
        }

        static List<string> GetKindsAndValues(MarkdownSyntaxTree tree) => [.. tree.GetRoot().DescendantTokens().Select(token => $"{token.RawKind} {(token.Value is int value ? value : null)}")];
    }

    [Fact]
    public void RepeatedTokensKeepTheirPositionsAndTrivia()
    {
        // The green tokens of the same kind and text are shared, in a tree and between trees, and the ones with trivia are not
        const string Text = "```cs\ncode\n```\n\n  ```cs\n  code\n  ```\n\n**bold** and **bold**\n";

        foreach (var tree in new[] { MarkdownSyntaxTree.ParseText(Text), MarkdownSyntaxTree.ParseText(Text) })
        {
            Assert.Equal(Text, tree.GetRoot().ToFullString());
            var position = 0;
            foreach (var token in tree.GetRoot().DescendantTokens())
            {
                Assert.Equal(position, token.FullSpan.Start);
                Assert.Equal(Text.Substring(token.FullSpan.Start, token.FullSpan.Length), token.ToFullString());
                position = token.FullSpan.End;
            }

            Assert.Equal(Text.Length, position);
            Assert.Equal(["```", "```", "```", "```"], tree.GetRoot().DescendantTokens().Where(token => token.RawKind == (int)SyntaxKind.CodeFenceToken).Select(token => token.Text));
        }
    }

    [Theory]
    [InlineData("> \n>\f\n``<|<ba", "> \f\n> ``<|<ba\n")]
    [InlineData("aaa\n\n\nbb\n>\u001D\n> bar>\n\f|-|", "aaa\n\nbb\n\n> \u001D\n> bar>\n> \f|-|\n")]
    [InlineData("- foo\n\n\u0012      bar\n a\n  > b\n\f </style> >||\n*", "- foo\n\n\u0012      bar\na\n\n> b\n> \f </style> >||\n\n-\n")]
    public void FormatterKeepsTheWhitespaceOtherThanSpacesInBlockQuotes(string text, string expected)
    {
        // A form feed is whitespace around the cells of a pipe table: on the line of the marker of a quote, or after its space
        var options = new MarkdownParseOptions
        {
            Extensions = Enum.GetValues<MarkdownExtensions>().Aggregate(MarkdownExtensions.None, (all, extension) => all | extension),
            PipeTableOptions = new MarkdownPipeTableOptions { RequireHeaderSeparator = false, UseHeaderForColumnCount = true, InferColumnWidthsFromSeparator = true },
        };
        var tree = MarkdownSyntaxTree.ParseText(text, options);
        var formatted = MarkdownFormatter.Format(tree);

        Assert.Equal(expected, formatted.GetRoot().ToFullString());
        Assert.Equal(expected, MarkdownFormatter.FormatText(formatted, MarkdownFormattingOptions.Default));
        Assert.Equal(AllHtmlRenderers.ToHtml(tree), AllHtmlRenderers.ToHtml(formatted));
    }

    [Fact]
    public void FormatterWritesNoEmptyQuoteLineBeforeASetextHeadingWrittenAsAnAtxHeading()
    {
        // In a figure, the blocks are written without a blank line between them: the setext heading after the block quote needs
        // an empty line of the quote, which ends its paragraph, but the ATX heading it is written as interrupts the paragraph
        // (fuzz regression: the empty line was written, then removed by formatting the text again)
        var options = new MarkdownParseOptions { Extensions = Enum.GetValues<MarkdownExtensions>().Aggregate(MarkdownExtensions.None, (all, extension) => all | extension) };
        var tree = MarkdownSyntaxTree.ParseText(" ^^^\n>!\n+-\n-", options);
        var formatted = MarkdownFormatter.Format(tree);

        Assert.Equal("^^^\n> !\n## +-\n", formatted.GetRoot().ToFullString());
        Assert.Equal("^^^\n> !\n## +-\n", MarkdownFormatter.FormatText(formatted, MarkdownFormattingOptions.Default));
        Assert.Equal(AllHtmlRenderers.ToHtml(tree), AllHtmlRenderers.ToHtml(formatted));
    }

    [Theory]
    [InlineData("[^1]: 1.  \n   <!-- --> - L    bar", "[^1]:\n    1.\n\n       <!-- --> - L    bar\n")]
    [InlineData("a[^1]\n\n[^1]: 1.  \n   <!-- --> b\n", "a[^1]\n\n[^1]:\n    1.\n\n       <!-- --> b\n")]
    public void FormatterKeepsTheBlockAfterAnEmptyListItemOutOfIt(string text, string expected)
    {
        // The content of an empty item starts after its marker and one space: the HTML block, indented as much, would be its content
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Footnotes };
        var tree = MarkdownSyntaxTree.ParseText(text, options);
        var formatted = MarkdownFormatter.Format(tree);
        var footnote = formatted.GetRoot().Blocks.OfType<MarkdownFootnoteDefinitionSyntax>().Single();

        Assert.Equal(expected, formatted.GetRoot().ToFullString());
        Assert.Equal(expected, MarkdownFormatter.FormatText(formatted, MarkdownFormattingOptions.Default));
        Assert.Equal(AllHtmlRenderers.ToHtml(tree), AllHtmlRenderers.ToHtml(formatted));
        Assert.IsType<MarkdownHtmlBlockSyntax>(footnote.Blocks[^1]);
    }

    [Theory]
    [InlineData("+-\na |\n-|", MarkdownExtensions.GridTables | MarkdownExtensions.PipeTables, "+-\na |\n-|\n")]
    [InlineData("[^1]\n\n[^1]:+-\na |\n-|", MarkdownExtensions.Footnotes | MarkdownExtensions.GridTables | MarkdownExtensions.PipeTables, "[^1]\n\n[^1]: +-\n    a |\n    -|\n")]
    [InlineData("[^]:+-\na |\n-|", MarkdownExtensions.Footnotes | MarkdownExtensions.GridTables | MarkdownExtensions.PipeTables, "[^]: +-\n    a |\n    -|\n")]
    [InlineData("- y\n+-\r-|", MarkdownExtensions.GridTables | MarkdownExtensions.Tables, "- y\n+-\n-|\n")]
    [InlineData("[^1]\n\n[^1]:- y\n+-\r-|", MarkdownExtensions.Footnotes | MarkdownExtensions.GridTables | MarkdownExtensions.Tables, "[^1]\n\n[^1]:\n    - y\n    +-\n    -|\n")]
    public void FormatterKeepsTheTableAfterTheBlockBeforeIt(string text, MarkdownExtensions extensions, string expected)
    {
        // The aligned rows would be lazy lines of the list item, or make a grid table of the paragraph that starts with +: the rows
        // are written as they are in the text
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = extensions });
        var formatted = MarkdownFormatter.Format(tree);

        Assert.Equal(expected, formatted.GetRoot().ToFullString());
        Assert.Equal(expected, MarkdownFormatter.FormatText(formatted, MarkdownFormattingOptions.Default));
        Assert.Equal(AllHtmlRenderers.ToHtml(tree), AllHtmlRenderers.ToHtml(formatted));
        Assert.IsType<MarkdownTableSyntax>(GetLastBlock(formatted.GetRoot().Blocks[^1]));

        static MarkdownBlockSyntax GetLastBlock(MarkdownBlockSyntax block) => block is MarkdownFootnoteDefinitionSyntax footnote ? footnote.Blocks[^1] : block;
    }

    [Fact]
    public void FormatterEndsABlockQuoteBeforeARowOfTextWithOneBlankLine()
    {
        // The rows would be lazy lines of the paragraph of the block quote: a blank line ends it, not also an empty line of the
        // block quote, which formatting the text again removes (fuzz regression)
        var extensions = Enum.GetValues<MarkdownExtensions>().Aggregate(MarkdownExtensions.None, (all, extension) => all | extension);
        var tree = MarkdownSyntaxTree.ParseText(">t\n>\nx|\n|-\nc", new MarkdownParseOptions { Extensions = extensions });
        var formatted = MarkdownFormatter.Format(tree);

        Assert.Equal("> t\n\nx|\n|-\nc\n", formatted.GetRoot().ToFullString());
        Assert.Equal("> t\n\nx|\n|-\nc\n", MarkdownFormatter.FormatText(formatted, MarkdownFormattingOptions.Default));
        Assert.Equal(AllHtmlRenderers.ToHtml(tree), AllHtmlRenderers.ToHtml(formatted));
    }

    [Theory]
    [InlineData(":::\n[^]:\n +\ta\no", ":::\n[^]:\n+\ta\n    o\n")]
    [InlineData("> :::\n> [^]:\n>  +\ta\n> o", "> :::\n> [^]:\n> +\ta\n>   o\n")]
    [InlineData("- :::\n  [^]:\n   +\ta\n  o", "- :::\n  [^]:\n  +\ta\n    o\n")]
    public void FormatterIndentsTheItemsWithATabAfterTheMarkerFromTheColumnOfTheMarker(string text, string expected)
    {
        // No marker followed by a space keeps the item a list item after the paragraph: the tab is kept, and the content of the item
        // starts at the next tab stop from the column the marker is written at, not the one of the text (fuzz regression)
        var extensions = Enum.GetValues<MarkdownExtensions>().Aggregate(MarkdownExtensions.None, (all, extension) => all | extension);
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = extensions });
        var formatted = MarkdownFormatter.Format(tree);

        Assert.Equal(expected, formatted.GetRoot().ToFullString());
        Assert.Equal(expected, MarkdownFormatter.FormatText(formatted, MarkdownFormattingOptions.Default));
        Assert.Equal(AllHtmlRenderers.ToHtml(tree), AllHtmlRenderers.ToHtml(formatted));
    }

    [Theory]
    [InlineData("- intro\n- Title\n  ===\n  | a |\n  | --- |\n", "- intro\n- # Title\n  | a   |\n  | --- |\n")]
    [InlineData("- x\n-     code\n  | a |\n  | --- |\n", "- x\n- ```\n  code\n  ```\n  | a   |\n  | --- |\n")]
    [InlineData("    code\n| a |\n| --- |\n", "```\ncode\n```\n| a   |\n| --- |\n")]
    public void FormatterWritesTheTableAfterTheBlockAsItIsWritten(string text, string expected)
    {
        // The setext heading is written as an ATX heading and the indented code block as a fenced one: the table follows them
        // without a blank line, which would make the list loose
        var tree = MarkdownSyntaxTree.ParseText(text, MarkdownParseOptions.GitHubFlavored);
        var formatted = MarkdownFormatter.Format(tree);

        Assert.Equal(expected, formatted.GetRoot().ToFullString());
        Assert.Equal(expected, MarkdownFormatter.FormatText(formatted, MarkdownFormattingOptions.Default));
        Assert.Equal(AllHtmlRenderers.ToHtml(tree), AllHtmlRenderers.ToHtml(formatted));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void FormatterKeepsTheLinesOfAParagraphWhateverItsLineEndings(string newLine)
    {
        // Alone, the lines are a pipe table, as [ref] is not a link without its definition: they stay as they are in the document
        var options = new MarkdownParseOptions
        {
            Extensions = MarkdownExtensions.PipeTables | MarkdownExtensions.GenericAttributes,
            PipeTableOptions = new MarkdownPipeTableOptions { RequireHeaderSeparator = false },
        };
        var text = $"a *[{newLine}|{{.c}}foo*][ref]{newLine}{newLine}[ref]: /url{newLine}";
        var tree = MarkdownSyntaxTree.ParseText(text, options);

        Assert.Equal(text, MarkdownFormatter.FormatText(tree, new MarkdownFormattingOptions { NewLine = newLine }));
    }

    [Fact]
    public void FormatterReturnsTheTreeOfAFormattedDocument()
    {
        var text = "# Title\n\nSome text\non two lines.\n\n- a\n- b\n";
        var tree = MarkdownSyntaxTree.ParseText(text);

        Assert.Same(tree, MarkdownFormatter.Format(tree));
        Assert.Equal(text, MarkdownFormatter.FormatText(tree, options: null));
    }

    [Fact]
    public void FormatterKeepsTheTextWhenTheHtmlWouldChange()
    {
        // The lazy line |-|-| of the paragraph of the list item would not be lazy with the indentation of the item, and the
        // table after it would be text
        var text = "* a\n|-|-|\n  b\n  |H|I|\n  |-|-|\n";
        var tree = MarkdownSyntaxTree.ParseText(text, MarkdownParseOptions.GitHubFlavored);

        Assert.Equal(text, MarkdownFormatter.FormatText(tree, options: null));
        Assert.Same(tree, MarkdownFormatter.Format(tree));
    }

    [Theory]
    [InlineData('x', '`', '-', "\n")]
    [InlineData('-', 'x', '-', "\n")]
    [InlineData('-', '`', '=', "\n")]
    [InlineData('-', '`', '-', "\n\n")]
    public void FormatterRejectsInvalidOptions(char bulletListMarker, char codeFenceCharacter, char thematicBreakCharacter, string newLine)
    {
        var options = new MarkdownFormattingOptions { BulletListMarker = bulletListMarker, CodeFenceCharacter = codeFenceCharacter, ThematicBreakCharacter = thematicBreakCharacter, NewLine = newLine };

        Assert.Throws<ArgumentException>(() => MarkdownFormatter.Format(MarkdownSyntaxTree.ParseText("a"), options));
    }

    [Fact]
    public void ConvertsText()
    {
        #region MarkdownConverter_Usage
        Assert.Equal("<p>Some <strong>bold</strong> text</p>\n", MarkdownConverter.ToHtml("Some **bold** text"));
        Assert.Equal("<p><del>Old</del> new</p>\n", MarkdownConverter.ToHtml("~~Old~~ new", MarkdownParseOptions.GitHubFlavored));
        Assert.Equal("Some bold text\n", MarkdownConverter.ToPlainText("Some **bold** text"));
        #endregion

        _ = AllHtmlRenderers.ToHtml("Some **bold** text");
        _ = AllHtmlRenderers.ToHtml("~~Old~~ new", MarkdownParseOptions.GitHubFlavored);
    }

    [Fact]
    public void RendersPlainText()
    {
        #region MarkdownPlainTextRenderer_Usage
        var tree = MarkdownSyntaxTree.ParseText("# Title\n\nSome **bold** text and [a link](https://example.com).\n\n- First\n- Second");

        Assert.Equal("Title\nSome bold text and a link.\nFirst\nSecond\n", MarkdownPlainTextRenderer.ToPlainText(tree));
        #endregion
    }

    // The references of a document can have the same long destination and title, which plain text does not write
    [Theory]
    [InlineData("[a] [b][a] [c](/u \"t\")\n\n[a]: /url \"title\"\n", "a b c\n")]
    [InlineData("![a] ![*b*][a] ![c](/u \"t\")\n\n[a]: /url \"title\"\n", "a b c\n")]
    [InlineData("[![a]][a]\n\n[a]: /url \"title\"\n", "a\n")]
    [InlineData("# Some title\n\n[Some title] ![Some title] [a][Some title]\n", "Some title\nSome title Some title a\n")]
    [InlineData("<https://example.com> <a@example.com> https://example.com www.example.com\n", "https://example.com a@example.com https://example.com www.example.com\n")]
    [InlineData("![a](/video.mp4) ABC-12\n", "a ABC-12\n")]
    public void PlainTextDoesNotFormatTheUrls(string text, string expected)
    {
        var parseOptions = new MarkdownParseOptions
        {
            Extensions = MarkdownExtensions.Advanced | MarkdownExtensions.JiraLinks,
            JiraLinks = new MarkdownJiraLinkOptions { BaseUrl = "https://example.com" },
        };
        var tree = MarkdownSyntaxTree.ParseText(text, parseOptions);
        var urlCount = 0;
        var options = new MarkdownHtmlRendererOptions
        {
            LinkRewriter = url =>
            {
                urlCount++;
                return url;
            },
        };

        Assert.Equal(expected, MarkdownPlainTextRenderer.ToPlainText(tree, options));
        Assert.Equal(0, urlCount);

        _ = MarkdownHtmlRenderer.ToHtml(tree, options);
        Assert.NotEqual(0, urlCount);
    }

    [Fact]
    public void RendersNodesWithNodeRenderers()
    {
        #region MarkdownHtmlRenderer_NodeRenderers
        var tree = MarkdownSyntaxTree.ParseText("```chart\nbar: 1, 2, 3\n```\n\n```cs\nvar a = 1;\n```\n");
        var options = new MarkdownHtmlRendererOptions { NodeRenderers = [new ChartRenderer()] };

        // The chart is written by the node renderer, the other code block as usual
        Assert.Equal("<canvas class=\"chart\" data-spec=\"bar: 1, 2, 3\n\"></canvas>\n<pre><code class=\"language-cs\">var a = 1;\n</code></pre>\n", MarkdownHtmlRenderer.ToHtml(tree, options));

        // The plain text has the text of the chart, without its HTML
        Assert.Equal("bar: 1, 2, 3\nvar a = 1;\n", MarkdownPlainTextRenderer.ToPlainText(tree, options));
        #endregion
    }

    [Fact]
    public void RendersNodesWithTheDefaultRendering()
    {
        #region MarkdownHtmlRenderer_NodeRenderersDefault
        var parseOptions = new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables | MarkdownExtensions.CustomContainers };
        var tree = MarkdownSyntaxTree.ParseText(":::details Show the prices\n| Fruit | Price |\n|---|---|\n| Apple | *1* |\n:::\n", parseOptions);
        var options = new MarkdownHtmlRendererOptions { NodeRenderers = [new DetailsRenderer(), new ScrollableTableRenderer()] };

        Assert.Equal("<details><summary>Show the prices</summary>\n<div class=\"table-scroll\">\n<table>\n<thead>\n<tr>\n<th>Fruit</th>\n<th>Price</th>\n</tr>\n</thead>\n<tbody>\n<tr>\n<td>Apple</td>\n<td><em>1</em></td>\n</tr>\n</tbody>\n</table>\n</div>\n</details>\n", MarkdownHtmlRenderer.ToHtml(tree, options));
        #endregion
    }

    [Theory]
    [InlineData("- [x] done\n- [ ] todo\n\n  more\n")]
    [InlineData("A[^1] and B[^1].\n\n[^1]: The note.\n\n    Its code.\n\n[^2]: Second.\n")]
    [InlineData("# Title {#id .c}\n\n{.d}\n> quote *a* **b** `c` <span>d</span> [e](f \"g\") ![h](i)\n\n1. one\n2. two\n\n| a | b |\n|---|---|\n| 1 | 2 |\n")]
    [InlineData("Term\n:   Definition\n\n:::note\ntext\n:::\n\n> [!NOTE]\n> Alert\n\n$$\nx\n$$\n\n<div>html</div>\n\n---\n")]
    [InlineData("+---+---+\n| a | *b* |\n+===+===+\n| c | d |\n+---+---+\n")]
    [InlineData(":::x\n[a]: /url\nb [a]\n:::\n\n:::\n[^1]: c\n:::\n")]
    [InlineData("^^ This is a footer\n^^ <title>multi-line")]
    public void NodeRenderersThatDeclineOrWriteTheDefaultRenderingChangeNothing(string text)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, AllExtensionsWithoutMarkdigTables);
        foreach (var options in (MarkdownHtmlRendererOptions[])[new(), new() { PragmaLines = true }])
        {
            var html = AllHtmlRenderers.ToHtml(tree, options);
            var plainText = MarkdownPlainTextRenderer.ToPlainText(tree, options);
            foreach (var renderer in (MarkdownHtmlNodeRenderer[])[new DecliningRenderer(), new DefaultRenderer()])
            {
                var withRenderer = options with { NodeRenderers = [renderer] };
                Assert.Equal(html, AllHtmlRenderers.ToHtml(tree, withRenderer));
                Assert.Equal(plainText, MarkdownPlainTextRenderer.ToPlainText(tree, withRenderer));
            }
        }
    }

    [Theory]
    [InlineData("+---+\n| a |\n+---+\n", "<table>\n<col style=\"width:100%\" />\n<tbody>\n<tr>\n<td><div class=\"p\">a</div>\n</td>\n</tr>\n</tbody>\n</table>\n")]
    [InlineData("Term\n:   a\n", "<dl>\n<dt>Term</dt>\n<dd>\n<div class=\"p\">a</div>\n</dd>\n</dl>\n")]
    public void NodeRenderersAreOfferedTheParagraphsOfCellsAndDefinitions(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.GridTables | MarkdownExtensions.DefinitionLists });
        var html = AllHtmlRenderers.ToHtml(tree);
        foreach (var renderer in (MarkdownHtmlNodeRenderer[])[new DecliningRenderer(), new DefaultRenderer()])
        {
            Assert.Equal(html, AllHtmlRenderers.ToHtml(tree, new MarkdownHtmlRendererOptions { NodeRenderers = [renderer] }));
        }

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree, new MarkdownHtmlRendererOptions { NodeRenderers = [new ParagraphRenderer()] }));
    }

    [Fact]
    public void NodeRenderersThatWriteAfterTheDefaultRenderingEndTheirLine()
    {
        var tree = MarkdownSyntaxTree.ParseText("^^ a\n^^ <title>b\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.Footers });
        var options = new MarkdownHtmlRendererOptions { NodeRenderers = [new CommentAfterParagraphRenderer()] };

        Assert.Equal("<footer>a<!--x-->\n<title>b\n</footer>\n", AllHtmlRenderers.ToHtml(tree, options));
    }

    [Fact]
    public void NodeRenderersAreOfferedEveryBlockAndInline()
    {
        var tree = MarkdownSyntaxTree.ParseText("# a *b*\n\n- c\n- d **e**\n\n> f `g`\n");
        var renderer = new DecliningRenderer();
        _ = AllHtmlRenderers.ToHtml(tree, new MarkdownHtmlRendererOptions { NodeRenderers = [renderer] });

        Assert.Equal(["Heading", "Emphasis", "List", "Paragraph", "Paragraph", "Emphasis", "BlockQuote", "Paragraph", "CodeSpan"], renderer.Offered);
    }

    [Fact]
    public void NodeRenderersWriteTheCheckboxOfTaskListItemsBeforeTheParagraph()
    {
        var tree = MarkdownSyntaxTree.ParseText("- [x] a\n\n- [ ] b\n", MarkdownParseOptions.GitHubFlavored);
        var options = new MarkdownHtmlRendererOptions { NodeRenderers = [new ParagraphRenderer()] };

        Assert.Equal("<ul>\n<li>\n<input checked=\"\" disabled=\"\" type=\"checkbox\"> <div class=\"p\">a</div>\n</li>\n<li>\n<input disabled=\"\" type=\"checkbox\"> <div class=\"p\">b</div>\n</li>\n</ul>\n", AllHtmlRenderers.ToHtml(tree, options));
    }

    [Fact]
    public void NodeRenderersWriteTheBackLinksOfFootnotesAfterTheLastParagraph()
    {
        var tree = MarkdownSyntaxTree.ParseText("A[^1].\n\n[^1]: Note.\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.Footnotes });
        var options = new MarkdownHtmlRendererOptions { NodeRenderers = [new ParagraphRenderer()] };

        Assert.Equal("<div class=\"p\">A<a id=\"fnref:1\" href=\"#fn:1\" class=\"footnote-ref\"><sup>1</sup></a>.</div>\n<div class=\"footnotes\">\n<hr />\n<ol>\n<li id=\"fn:1\">\n<div class=\"p\">Note.</div>\n<p><a href=\"#fnref:1\" class=\"footnote-back-ref\">&#8617;</a></p>\n</li>\n</ol>\n</div>\n", AllHtmlRenderers.ToHtml(tree, options));
    }

    [Fact]
    public void NodeRenderersWriteUrlsAndAttributesAsTheRenderer()
    {
        var tree = MarkdownSyntaxTree.ParseText("Hi @octo-cat {.mention}\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes });
        var options = new MarkdownHtmlRendererOptions
        {
            BaseUrl = new Uri("https://example.com/"),
            LinkRewriter = url => url + "?ref=md",
            NodeRenderers = [new MentionParagraphRenderer()],
        };

        Assert.Equal("<p class=\"text mention\">Hi <a href=\"https://example.com/users/octo-cat%C3%A9?ref=md\">@octo-cat&lt;&gt;</a></p>\n", AllHtmlRenderers.ToHtml(tree, options));
        Assert.Equal("Hi @octo-cat<>\n", MarkdownPlainTextRenderer.ToPlainText(tree, options));
    }

    [Fact]
    public void ParsesInlineExtensions()
    {
        #region MarkdownSyntaxTree_InlineExtension
        var options = new MarkdownParseOptions { SyntaxExtensions = [new MentionExtension()] };
        var tree = MarkdownSyntaxTree.ParseText("Thanks @octo-cat, and *@hubot*!", options);
        var mention = tree.GetRoot().DescendantNodes().OfType<MarkdownExtensionInlineSyntax>().First();

        Assert.Equal("mention", mention.Name);
        Assert.Equal(["@"], mention.Markers.Select(marker => marker.Text));
        Assert.Equal("octo-cat", mention.Text);

        // By default, the text of the construct is written without its markers
        Assert.Equal("<p>Thanks octo-cat, and <em>hubot</em>!</p>\n", MarkdownHtmlRenderer.ToHtml(tree));

        // A node renderer writes other HTML
        var rendererOptions = new MarkdownHtmlRendererOptions { NodeRenderers = [new MentionRenderer()] };
        Assert.Equal("<p>Thanks <a class=\"mention\" href=\"/users/octo-cat\">@octo-cat</a>, and <em><a class=\"mention\" href=\"/users/hubot\">@hubot</a></em>!</p>\n", MarkdownHtmlRenderer.ToHtml(tree, rendererOptions));

        // An email address is not a mention: the extension reads the character before the @
        Assert.Equal("<p>Mail me@example.com</p>\n", MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText("Mail me@example.com", options), rendererOptions));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void ParsesDelimiterExtensions()
    {
        #region MarkdownSyntaxTree_DelimiterExtension
        var options = new MarkdownParseOptions { SyntaxExtensions = [new MarkdownDelimiterExtension("highlight", '%')] };
        var tree = MarkdownSyntaxTree.ParseText("Some %%important *and* urgent%% text, *nested %%both* ways%%.", options);
        var highlight = tree.GetRoot().DescendantNodes().OfType<MarkdownExtensionInlineSyntax>().Single();

        Assert.Equal("highlight", highlight.Name);
        Assert.Equal(["%%", "%%"], highlight.Markers.Select(marker => marker.Text));

        // The runs take part in the emphasis: the second highlight is text, as the second == would be
        var rendererOptions = new MarkdownHtmlRendererOptions { NodeRenderers = [new HighlightRenderer()] };
        Assert.Equal("<p>Some <mark>important <em>and</em> urgent</mark> text, <em>nested %%both</em> ways%%.</p>\n", MarkdownHtmlRenderer.ToHtml(tree, rendererOptions));
        #endregion
    }

    [Theory]
    [InlineData("a ==b== c")]
    [InlineData("*a ==b* c==")]
    [InlineData("==a *b== c*")]
    [InlineData("===a=== ==b ==c== d==")]
    [InlineData("==a **b==** c=")]
    [InlineData("x==y==z and == a == and ==\nb==")]
    public void DelimiterExtensionsMatchAsTheBuiltInExtraEmphasis(string text)
    {
        var marked = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.Marked });
        var extension = MarkdownSyntaxTree.ParseText(text.Replace('=', '%'), new MarkdownParseOptions { SyntaxExtensions = [new MarkdownDelimiterExtension("marked", '%')] });
        var rendererOptions = new MarkdownHtmlRendererOptions { NodeRenderers = [new HighlightRenderer()] };

        Assert.Equal(AllHtmlRenderers.ToHtml(marked), AllHtmlRenderers.ToHtml(extension, rendererOptions).Replace('%', '='));
        Assert.Equal(text.Replace('=', '%'), extension.GetRoot().ToFullString());
    }

    [Fact]
    public void DelimiterExtensionsCanUseTheCharactersOfDisabledExtensions()
    {
        var options = new MarkdownParseOptions { SyntaxExtensions = [new MarkdownDelimiterExtension("sub", '~', minimumCount: 1, maximumCount: 1), new MarkdownDelimiterExtension("sup", '^', minimumCount: 1, maximumCount: 1), new MarkdownDelimiterExtension("quote", '"')] };
        var tree = MarkdownSyntaxTree.ParseText("H~2~O, x^2^ and \"\"a quote\"\"", options);

        Assert.Equal(["sub", "sup", "quote"], tree.GetRoot().DescendantNodes().OfType<MarkdownExtensionInlineSyntax>().Select(node => node.Name));
        Assert.Equal("<p>H2O, x2 and a quote</p>\n", AllHtmlRenderers.ToHtml(tree));
    }

    [Theory]
    [InlineData("a {{*b* [c](d)}} e", "<p>a <span><em>b</em> <a href=\"d\">c</a></span> e</p>\n")]
    [InlineData("[a {{b]}}(c)", "<p>[a <span>b]</span>(c)</p>\n")]
    [InlineData("*a {{b* c}}", "<p>*a <span>b* c</span></p>\n")]
    [InlineData("[a {{b}} c](d)", "<p><a href=\"d\">a <span>b</span> c</a></p>\n")]
    [InlineData("{{a {{b}} c}}", "<p><span>a <span>b</span> c</span></p>\n")]
    [InlineData("{{a", "<p>{{a</p>\n")]
    [InlineData("`{{a}}` \\{{b}}", "<p><code>{{a}}</code> {{b}}</p>\n")]
    [InlineData("> {{a\n> *b*}} c", "<blockquote>\n<p><span>a\n<em>b</em></span> c</p>\n</blockquote>\n")]
    public void InlineExtensionsParseTheirContentOnItsOwn(string text, string html)
    {
        var options = new MarkdownParseOptions { SyntaxExtensions = [new SpanExtension()] };
        var tree = MarkdownSyntaxTree.ParseText(text, options);

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(html, AllHtmlRenderers.ToHtml(tree, new MarkdownHtmlRendererOptions { NodeRenderers = [new SpanRenderer()] }));
    }

    [Fact]
    public void InlineExtensionsEndTheBacktickRunsOfTheirContent()
    {
        // The search of the unclosed ``` reads `` at the end, which the content of the extension ends after one backtick
        var text = "a ``` @`x``";
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { SyntaxExtensions = [new LastCharacterSpanExtension()] });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal("<p>a ``` <span><code>x</code></span></p>\n", AllHtmlRenderers.ToHtml(tree, new MarkdownHtmlRendererOptions { NodeRenderers = [new SpanRenderer()] }));
    }

    [Fact]
    public void InlineExtensionsAreTriedBeforeTheBuiltInSyntaxes()
    {
        var options = new MarkdownParseOptions { SyntaxExtensions = [new WikiLinkExtension()] };
        var tree = MarkdownSyntaxTree.ParseText("[[Home page]] and [a link](b)", options);

        Assert.Equal("<p>Home page and <a href=\"b\">a link</a></p>\n", AllHtmlRenderers.ToHtml(tree));
        Assert.Equal("Home page and a link\n", MarkdownPlainTextRenderer.ToPlainText(tree));
        Assert.Equal("Home page", tree.GetRoot().DescendantNodes().OfType<MarkdownExtensionInlineSyntax>().Single().GetPlainText());
    }

    [Fact]
    public void InlineExtensionsKeepTheirTextOnSeveralLines()
    {
        var options = new MarkdownParseOptions { SyntaxExtensions = [new WikiLinkExtension()] };
        var tree = MarkdownSyntaxTree.ParseText("- [[Home\n  page]] x\n", options);
        var link = tree.GetRoot().DescendantNodes().OfType<MarkdownExtensionInlineSyntax>().Single();

        Assert.Equal("Home\npage", link.Text);
        Assert.Equal(["Home", "page"], link.Texts.Select(token => token.Text));
        Assert.Equal("- [[Home\n  page]] x\n", tree.GetRoot().ToFullString());
    }

    [Fact]
    public void InlineExtensionsHaveAHeadingIdentifier()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.AutoIdentifiers, SyntaxExtensions = [new WikiLinkExtension()] };

        Assert.Equal("<h1 id=\"see-home\">See Home</h1>\n", AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText("# See [[Home]]", options)));
    }

    [Fact]
    public void InlineExtensionsNestedDeeplyAreText()
    {
        var text = new string('{', 200) + "a" + new string('}', 200);
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { SyntaxExtensions = [new SpanExtension()] });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.HasCount(33, tree.GetRoot().DescendantNodes().OfType<MarkdownExtensionInlineSyntax>());
    }

    [Theory]
    [InlineData(">>>> a", "<blockquote>\n<blockquote>\n<blockquote>\n<p>&gt; a</p>\n</blockquote>\n</blockquote>\n</blockquote>\n")]
    [InlineData("- - - a", "<ul>\n<li>\n<ul>\n<li>- a</li>\n</ul>\n</li>\n</ul>\n")]
    [InlineData("*a *b *c *d* c* b* a*", "<p><em>a <em>b <em>c *d* c</em> b</em> a</em></p>\n")]
    [InlineData("![a ![b ![c ![d](u) c](u) b](u) a](u)", "<p><img src=\"u\" alt=\"a b c ![d](u) c b a\" /></p>\n")]
    public void ConstructsNestedInMoreConstructsThanTheLimitAreText(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { MaximumNestingDepth = 2 });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
    }

    [Theory]
    [InlineData("*a **b@c.de** a*", MarkdownExtensions.Autolinks, "<p><em>a <strong>b@c.de</strong> a</em></p>\n")]
    [InlineData("*[HTML]: Hyper\n\n*a **HTML** a*", MarkdownExtensions.Abbreviations, "<p><em>a <strong>HTML</strong> a</em></p>\n")]
    public void EmailAddressesAndAbbreviationsNestedInMoreInlinesThanTheLimitAreText(string text, MarkdownExtensions extensions, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = extensions, MaximumNestingDepth = 1 });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
        Assert.DoesNotContain(tree.GetRoot().DescendantNodes(), node => node is MarkdownAutolinkSyntax or MarkdownAbbreviationSyntax);
    }

    [Theory]
    [InlineData(1, "<blockquote>\n<ul>\n<li>a\n:   b</li>\n</ul>\n</blockquote>\n")]
    [InlineData(3, "<blockquote>\n<ul>\n<li>\n<dl>\n<dt>a</dt>\n<dd>b</dd>\n</dl>\n</li>\n</ul>\n</blockquote>\n")]
    public void DefinitionOnALazyLineNestedInMoreBlocksThanTheLimitIsText(int limit, string expected)
    {
        // The definition marker is on a line that the list item does not continue: the definition list would go in the item
        var tree = MarkdownSyntaxTree.ParseText("> - a\n:   b\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.DefinitionLists, MaximumNestingDepth = limit });

        Assert.Equal(expected, AllHtmlRenderers.ToHtml(tree));
    }

    [Theory]
    [InlineData(">", " a")]
    [InlineData("- ", "a")]
    [InlineData("> - ", "a")]
    [InlineData("*a ", "b")]
    [InlineData("~~a ", "b")]
    [InlineData("![", "a")]
    public void DeeplyNestedConstructsDoNotExhaustTheStack(string open, string content)
    {
        var close = open switch
        {
            "*a " => " a*",
            "~~a " => " a~~",
            "![" => "](u)",
            _ => "",
        };
        var text = string.Concat(Enumerable.Repeat(open, 50_000)) + content + string.Concat(Enumerable.Repeat(close, 50_000));
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = MarkdownExtensions.Advanced | MarkdownExtensions.GitHubFlavored });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.NotEmpty(AllHtmlRenderers.ToHtml(tree));
        Assert.NotEmpty(MarkdownPlainTextRenderer.ToPlainText(tree));
        Assert.NotEmpty(MarkdownFormatter.FormatText(tree, options: null));
    }

    [Fact]
    public void MaximumNestingDepthReadsDeeperBlocksAsText()
    {
        #region MarkdownParseOptions_MaximumNestingDepth
        var markdown = new string('>', 10_000) + " text";

        // The block quotes nested in more than 2 block quotes are text: the tree is 3 block quotes deep
        var options = new MarkdownParseOptions { MaximumNestingDepth = 2 };
        var tree = MarkdownSyntaxTree.ParseText(markdown, options);
        Assert.HasCount(3, tree.GetRoot().DescendantNodes().OfType<MarkdownBlockQuoteSyntax>());
        Assert.Equal(markdown, tree.GetRoot().ToFullString());
        #endregion
    }

    [Fact]
    public void MaximumNestingDepthMustBePositive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MarkdownParseOptions { MaximumNestingDepth = 0 });
    }

    [Fact]
    public void MaximumNestingDepthIsAtMost256()
    {
        Assert.Equal(256, new MarkdownParseOptions { MaximumNestingDepth = int.MaxValue }.MaximumNestingDepth);
        Assert.Equal(256, new MarkdownParseOptions { MaximumNestingDepth = 257 }.MaximumNestingDepth);
        Assert.Equal(200, new MarkdownParseOptions { MaximumNestingDepth = 200 }.MaximumNestingDepth);
    }

    // The largest limit keeps the stack within 1 MB in a release build: the stack of a debug build is larger
    [Fact]
    public void LargestMaximumNestingDepthDoesNotOverflowTheStack()
    {
        var text = new string('>', 10_000) + " " + new string('*', 10_000) + "a" + new string('*', 10_000) + "\n";
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Footnotes | MarkdownExtensions.CustomContainers, MaximumNestingDepth = int.MaxValue };
        string? html = null;
        var thread = new Thread(() => html = MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText(text, options)), maxStackSize: 4 * 1024 * 1024);
        thread.Start();
        thread.Join();

        // 257 block quotes: the ones nested in more than 256 are text
        Assert.HasCount(258, html!.Split("<blockquote>"));
    }

    [Fact]
    public void InlineExtensionsAreVisited()
    {
        var tree = MarkdownSyntaxTree.ParseText("a [[b]] c", new MarkdownParseOptions { SyntaxExtensions = [new WikiLinkExtension()] });
        var walker = new CountingWalker();
        walker.Visit(tree.GetRoot());

        Assert.Equal(3, walker.Count);
    }

    [Fact]
    public void InlineExtensionsMustCompleteTheirConstructs()
    {
        var options = new MarkdownParseOptions { SyntaxExtensions = [new ParseHandlerExtension("bad", "@", (ref MarkdownInlineParseContext context) => true)] };

        Assert.Throws<InvalidOperationException>(() => MarkdownSyntaxTree.ParseText("a @b", options));
    }

    [Fact]
    public void InlineExtensionsReportValidParts()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Parse((ref MarkdownInlineParseContext context) => context.AddInlines(0, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Parse((ref MarkdownInlineParseContext context) => context.AddText(0, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Parse((ref MarkdownInlineParseContext context) => context.AddText(0, 4)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Parse((ref MarkdownInlineParseContext context) =>
        {
            context.AddMarker(0, 2);
            context.AddText(1, 1);
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Parse((ref MarkdownInlineParseContext context) =>
        {
            context.AddMarker(0, 2);
            context.Complete(1);
        }));
        Assert.Throws<InvalidOperationException>(() => Parse((ref MarkdownInlineParseContext context) =>
        {
            context.Complete(1);
            context.AddText(1, 1);
        }));

        static void Parse(ParseHandler handler) => MarkdownSyntaxTree.ParseText("@ab", new MarkdownParseOptions { SyntaxExtensions = [new ParseHandlerExtension("bad", "@", (ref MarkdownInlineParseContext context) =>
        {
            handler(ref context);
            return true;
        })] });
    }

    [Fact]
    public void SyntaxExtensionsAreValidated()
    {
        Assert.Throws<ArgumentException>(() => new MentionExtension("", "@"));
        Assert.Throws<ArgumentException>(() => new MentionExtension("a", ""));
        Assert.Throws<ArgumentException>(() => new MentionExtension("a", "@ "));
        Assert.Throws<ArgumentException>("character", () => new MarkdownDelimiterExtension("a", '*'));
        Assert.Throws<ArgumentException>("character", () => new MarkdownDelimiterExtension("a", 'a'));
        Assert.Throws<ArgumentException>("character", () => new MarkdownDelimiterExtension("a", 'é'));
        Assert.Throws<ArgumentOutOfRangeException>("maximumCount", () => new MarkdownDelimiterExtension("a", '%', minimumCount: 2, maximumCount: 1));

        var mention = new MentionExtension();
        Assert.Throws<ArgumentException>("value", () => new MarkdownParseOptions { SyntaxExtensions = [mention, mention] });
        Assert.Throws<ArgumentException>("value", () => new MarkdownParseOptions { SyntaxExtensions = [mention, new MentionExtension()] });
        Assert.Throws<ArgumentException>("value", () => new MarkdownParseOptions { SyntaxExtensions = [new MarkdownDelimiterExtension("a", '%'), new MarkdownDelimiterExtension("b", '%')] });
        Assert.Throws<ArgumentException>("value", () => new MarkdownParseOptions { SyntaxExtensions = [null!] });

        // A delimiter extension cannot use a character of an enabled extension
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Marked, SyntaxExtensions = [new MarkdownDelimiterExtension("a", '=')] };
        Assert.Throws<ArgumentException>("options", () => MarkdownSyntaxTree.ParseText("a", options));
        Assert.Equal("<p>a</p>\n", AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText("a", options with { Extensions = MarkdownExtensions.None })));
    }

    [Fact]
    public void FormatterKeepsInlineExtensions()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables, SyntaxExtensions = [new MentionExtension(), new MarkdownDelimiterExtension("highlight", '%')] };
        var tree = MarkdownSyntaxTree.ParseText("* @a %%b%%\n\n|x|y|\n|-|-|\n|@c|%%d%%|\n", options);
        var formatted = MarkdownFormatter.Format(tree);

        Assert.Equal(AllHtmlRenderers.ToHtml(tree), AllHtmlRenderers.ToHtml(formatted));
        Assert.HasCount(2, formatted.GetRoot().DescendantNodes().OfType<MarkdownExtensionInlineSyntax>().Where(node => node.Name == "mention"));
    }

    [Fact]
    public void ParsesFencedBlockExtensions()
    {
        #region MarkdownSyntaxTree_FencedBlockExtension
        var options = new MarkdownParseOptions { SyntaxExtensions = [new AdmonitionExtension()] };
        var tree = MarkdownSyntaxTree.ParseText("!!! warning\nDo not *push* on Friday.\n\n- Really.\n!!!\n", options);
        var admonition = Assert.IsType<MarkdownExtensionBlockSyntax>(tree.GetRoot().Blocks.Single());

        Assert.Equal("admonition", admonition.Name);
        Assert.Equal("warning", admonition.Info);
        Assert.Equal(["!!!", "!!!"], admonition.Markers.Select(marker => marker.Text));

        // By default, the blocks are written without the fences
        Assert.Equal("<p>Do not <em>push</em> on Friday.</p>\n<ul>\n<li>Really.</li>\n</ul>\n", MarkdownHtmlRenderer.ToHtml(tree));

        var rendererOptions = new MarkdownHtmlRendererOptions { NodeRenderers = [new AdmonitionRenderer()] };
        Assert.Equal("<div class=\"admonition warning\">\n<p>Do not <em>push</em> on Friday.</p>\n<ul>\n<li>Really.</li>\n</ul>\n</div>\n", MarkdownHtmlRenderer.ToHtml(tree, rendererOptions));
        #endregion

        _ = AllHtmlRenderers.ToHtml(tree);
    }

    [Fact]
    public void ParsesFencedBlockExtensionsOfRawLines()
    {
        var options = new MarkdownParseOptions { SyntaxExtensions = [new RawFenceExtension()] };
        var tree = MarkdownSyntaxTree.ParseText("> %%% chart\n>   bar: <1>\n> *2*\n> %%%\n\nafter\n", options);
        var block = tree.GetRoot().DescendantNodes().OfType<MarkdownExtensionBlockSyntax>().Single();

        Assert.Equal("chart", block.Info);
        Assert.Equal("  bar: <1>\n*2*\n", block.Content);
        Assert.HasCount(2, block.Lines);
        Assert.Equal("> %%% chart\n>   bar: <1>\n> *2*\n> %%%\n\nafter\n", tree.GetRoot().ToFullString());
        Assert.Equal("<blockquote>\n<pre><code>  bar: &lt;1&gt;\n*2*\n</code></pre>\n</blockquote>\n<p>after</p>\n", AllHtmlRenderers.ToHtml(tree));
        Assert.Equal("  bar: <1>\n*2*\nafter\n", MarkdownPlainTextRenderer.ToPlainText(tree));
    }

    [Theory]
    [InlineData("%%%\na\n", "<pre><code>a\n</code></pre>\n")]
    [InlineData("> %%%\n> a\nb\n", "<blockquote>\n<pre><code>a\n</code></pre>\n</blockquote>\n<p>b</p>\n")]
    [InlineData("  %%%\n    a\n %%%\n", "<pre><code>  a\n</code></pre>\n")]
    [InlineData("%%%\n%%% x\n%%%\n", "<pre><code>%%% x\n</code></pre>\n")]
    [InlineData("text\n%%%\na\n%%%\n", "<p>text</p>\n<pre><code>a\n</code></pre>\n")]
    [InlineData("    %%%\n", "<pre><code>%%%\n</code></pre>\n")]
    public void FencedBlockExtensionsEndAsFencedCodeBlocks(string text, string html)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { SyntaxExtensions = [new RawFenceExtension()] });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(html, AllHtmlRenderers.ToHtml(tree));
    }

    [Fact]
    public void FencedBlockExtensionsOfRawLinesKeepTheirBlankLinesInDefinitions()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.DefinitionLists, SyntaxExtensions = [new RawFenceExtension()] };
        var extension = MarkdownSyntaxTree.ParseText("Term\n:   %%%\n    a\n\n    b\n    %%%\n", options);
        var code = MarkdownSyntaxTree.ParseText("Term\n:   ```\n    a\n\n    b\n    ```\n", options);

        // The blank line is a line of the block, not a blank line of the definition
        Assert.Equal(0, code.GetRoot().DescendantNodes().OfType<MarkdownDefinitionItemSyntax>().Single().BlankLineCount);
        Assert.Equal(0, extension.GetRoot().DescendantNodes().OfType<MarkdownDefinitionItemSyntax>().Single().BlankLineCount);
        Assert.Equal(AllHtmlRenderers.ToHtml(code), AllHtmlRenderers.ToHtml(extension));
    }

    [Fact]
    public void InlineExtensionsDoNotSpanTheRowsOfPipeTables()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables, SyntaxExtensions = [new WikiLinkExtension()] };
        var tree = MarkdownSyntaxTree.ParseText("| [[a | b |\n|---|---|\n| c]] | [[d]] |\n", options);

        Assert.Single(tree.GetRoot().Blocks.OfType<MarkdownTableSyntax>());
        Assert.Equal("| [[a | b |\n|---|---|\n| c]] | [[d]] |\n", tree.GetRoot().ToFullString());
    }

    [Fact]
    public void FencedBlockExtensionsCloseTheirBlocks()
    {
        var tree = MarkdownSyntaxTree.ParseText("!!! note\n```\ncode\n!!!\nafter\n", new MarkdownParseOptions { SyntaxExtensions = [new AdmonitionExtension()] });

        Assert.Equal("<pre><code>code\n</code></pre>\n<p>after</p>\n", AllHtmlRenderers.ToHtml(tree));
    }

    [Fact]
    public void FencedBlockExtensionsCanLeaveParagraphs()
    {
        var options = new MarkdownParseOptions { SyntaxExtensions = [new RawFenceExtension { CanInterruptParagraph = false }] };

        Assert.Equal("<p>text\n%%%\na</p>\n", AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText("text\n%%%\na\n", options)));
        Assert.Equal("<p>text</p>\n<pre><code>a\n</code></pre>\n", AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText("text\n\n%%%\na\n", options)));
    }

    [Fact]
    public void FencedBlockExtensionsReadTheirInfoAsInlines()
    {
        var tree = MarkdownSyntaxTree.ParseText("!!! A *warning* \nb\n!!!\n", new MarkdownParseOptions { SyntaxExtensions = [new AdmonitionExtension { ParseInfoAsInlines = true }] });
        var block = Assert.IsType<MarkdownExtensionBlockSyntax>(tree.GetRoot().Blocks.Single());

        Assert.Equal("A *warning*", block.Info);
        Assert.Single(block.Inlines.Select(inline => inline.AsNode()).OfType<MarkdownEmphasisSyntax>());
        Assert.Equal("!!! A *warning* \nb\n!!!\n", tree.GetRoot().ToFullString());
        Assert.Equal("<div class=\"admonition A warning\">\n<p>b</p>\n</div>\n", AllHtmlRenderers.ToHtml(tree, new MarkdownHtmlRendererOptions { NodeRenderers = [new AdmonitionRenderer()] }));
    }

    [Fact]
    public void ParsesParagraphExtensions()
    {
        #region MarkdownSyntaxTree_ParagraphExtension
        var options = new MarkdownParseOptions { SyntaxExtensions = [new TranscriptExtension()] };
        var tree = MarkdownSyntaxTree.ParseText("The meeting went like this:\nAlice: Can we ship on *Friday*?\nBob: Only if the tests pass.\nThen we went for lunch.\n", options);
        var blocks = tree.GetRoot().Blocks;

        // The converter took the lines of the transcript: the lines around them are paragraphs
        Assert.HasCount(3, blocks);
        var transcript = Assert.IsType<MarkdownExtensionBlockSyntax>(blocks[1]);
        Assert.Equal("transcript", transcript.Name);
        Assert.Equal(["Alice", "Bob"], transcript.Texts.Select(speaker => speaker.Text));

        var rendererOptions = new MarkdownHtmlRendererOptions { NodeRenderers = [new TranscriptRenderer()] };
        Assert.Equal("<p>The meeting went like this:</p>\n<dl class=\"transcript\">\n<dt>Alice</dt><dd>Can we ship on <em>Friday</em>?</dd>\n<dt>Bob</dt><dd>Only if the tests pass.</dd>\n</dl>\n<p>Then we went for lunch.</p>\n", MarkdownHtmlRenderer.ToHtml(tree, rendererOptions));
        #endregion
    }

    [Theory]
    [InlineData("Alice: a\nBob: b\n", "<p>Alicea\nBobb</p>\n")]
    [InlineData("x\nAlice: a\n", "<p>x\nAlice: a</p>\n")]
    [InlineData("Alice: a\nBob: b\nx\nCarol: c\nDan: d\ny\n", "<p>Alicea\nBobb</p>\n<p>x</p>\n<p>Carolc\nDand</p>\n<p>y</p>\n")]
    [InlineData("[r]: /u\nAlice: [r]\nBob: b\n", "<p>Alice<a href=\"/u\">r</a>\nBobb</p>\n")]
    [InlineData("Alice: a\nBob: b\n===\n", "<h1>Alice: a\nBob: b</h1>\n")]
    [InlineData("[r]:/u\n===\nAlice: a\nBob: b\n", "<p>===</p>\n<p>Alicea\nBobb</p>\n")]
    [InlineData("> Alice: a\nBob:   *b*  \n", "<blockquote>\n<p>Alicea\nBob<em>b</em></p>\n</blockquote>\n")]
    [InlineData("- Alice: a\n  Bob: b\n", "<ul>\n<li>Alicea\nBobb</li>\n</ul>\n")]
    [InlineData("no speakers\n", "<p>no speakers</p>\n")]
    public void ParagraphExtensionsSplitParagraphs(string text, string html)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { SyntaxExtensions = [new TranscriptExtension()] });

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(html, AllHtmlRenderers.ToHtml(tree));
    }

    [Fact]
    public void ParagraphExtensionsReportValidParts()
    {
        Assert.Throws<InvalidOperationException>(() => Parse((ref MarkdownParagraphConvertContext context) => context.AddInlines(0, 0, 1)));
        Assert.Throws<InvalidOperationException>(() => Parse((ref MarkdownParagraphConvertContext context) => context.Complete(0, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Parse((ref MarkdownParagraphConvertContext context) => context.AddText(0, 0, 4)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Parse((ref MarkdownParagraphConvertContext context) => context.AddText(2, 0, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => Parse((ref MarkdownParagraphConvertContext context) =>
        {
            context.AddText(1, 0, 1);
            context.AddText(0, 0, 1);
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Parse((ref MarkdownParagraphConvertContext context) =>
        {
            context.AddText(1, 0, 1);
            context.Complete(0, 1);
        }));
        Assert.Throws<InvalidOperationException>(() => MarkdownSyntaxTree.ParseText("abc\nd", new MarkdownParseOptions { SyntaxExtensions = [new ConvertHandlerExtension((ref MarkdownParagraphConvertContext context) => true)] }));

        static void Parse(ConvertHandler handler) => MarkdownSyntaxTree.ParseText("abc\nd", new MarkdownParseOptions { SyntaxExtensions = [new ConvertHandlerExtension((ref MarkdownParagraphConvertContext context) =>
        {
            handler(ref context);
            return true;
        })] });
    }

    [Fact]
    public void BlockExtensionsShareTheirStateWithInlineExtensions()
    {
        #region MarkdownSyntaxTree_ExtensionState
        var glossary = new GlossaryExtension();
        var options = new MarkdownParseOptions { SyntaxExtensions = [glossary, new GlossaryTermExtension(glossary)] };
        var tree = MarkdownSyntaxTree.ParseText("Call the [API] from a [link](https://example.com).\n\n%%% glossary\nAPI: Application programming interface\n%%%\n", options);

        // The glossary is read before the inlines, so a term can be used before its definition
        var rendererOptions = new MarkdownHtmlRendererOptions { NodeRenderers = [new GlossaryRenderer()] };
        Assert.Equal("<p>Call the <abbr title=\"Application programming interface\">API</abbr> from a <a href=\"https://example.com\">link</a>.</p>\n", MarkdownHtmlRenderer.ToHtml(tree, rendererOptions));
        #endregion
    }

    [Fact]
    public void ExtensionStatesAreCreatedOncePerDocument()
    {
        var counting = new CountingStateExtension();
        var options = new MarkdownParseOptions { SyntaxExtensions = [counting] };
        _ = MarkdownSyntaxTree.ParseText("a\n\nb\n\n> c", options);
        _ = MarkdownSyntaxTree.ParseText("d", options);

        Assert.Equal(2, counting.StateCount);
        Assert.Equal(4, counting.ParagraphCount);

        var glossary = new GlossaryExtension();
        Assert.Throws<ArgumentException>("extension", () => MarkdownSyntaxTree.ParseText("[A]", new MarkdownParseOptions { SyntaxExtensions = [new GlossaryTermExtension(glossary)] }));
    }

    [Fact]
    public void BlockExtensionsAreVisitedAndFormatted()
    {
        var options = new MarkdownParseOptions { SyntaxExtensions = [new AdmonitionExtension(), new RawFenceExtension(), new TranscriptExtension()] };
        var tree = MarkdownSyntaxTree.ParseText("!!! note\n* a\n!!!\n%%%\n  b\n%%%\nx\nAlice: *c*\nBob: d\n", options);
        var walker = new CountingWalker();
        walker.Visit(tree.GetRoot());
        var formatted = MarkdownFormatter.Format(tree);

        Assert.HasCount(3, tree.GetRoot().DescendantNodes().OfType<MarkdownExtensionBlockSyntax>());

        // The document, the admonition, its list, item and paragraph, the raw block, the paragraph, the transcript and its emphasis
        Assert.Equal(9, walker.Count);
        Assert.Equal(AllHtmlRenderers.ToHtml(tree), AllHtmlRenderers.ToHtml(formatted));
        Assert.Equal(tree.GetRoot().GetPlainText(), formatted.GetRoot().GetPlainText());
    }

    [Fact]
    public void NodeRenderersCanOnlyWriteTheDefaultRenderingOfBlocksAndInlines()
    {
        var tree = MarkdownSyntaxTree.ParseText("| a |\n|---|\n| b |\n", MarkdownParseOptions.GitHubFlavored);
        var options = new MarkdownHtmlRendererOptions { NodeRenderers = [new RowRenderer()] };

        Assert.Throws<ArgumentException>("node", () => AllHtmlRenderers.ToHtml(tree, options));
    }

    [Theory]
    [InlineData("foo bar", "foo bar\n")]
    [InlineData("foo\nbar", "foo\nbar\n")]
    [InlineData("*foo\nbar*", "foo\nbar\n")]
    [InlineData("[foo\nbar](http://example.com)", "foo\nbar\n")]
    [InlineData("[\nfoo](/url)", "foo\n")]
    [InlineData("<http://foo.bar.baz>", "http://foo.bar.baz\n")]
    [InlineData("<http://foo.bar/?a&b>", "http://foo.bar/?a&b\n")]
    [InlineData("# foo bar", "foo bar\n")]
    [InlineData("# foo\nbar", "foo\nbar\n")]
    [InlineData("> foo", "foo\n")]
    [InlineData("> foo\nbar\n> baz", "foo\nbar\nbaz\n")]
    [InlineData("`foo`", "foo\n")]
    [InlineData("`foo\nbar`", "foo bar\n")]
    [InlineData("```\nfoo bar\n```", "foo bar\n")]
    [InlineData("```\nConsole.WriteLine(\"Hello, World!\");\n```", "Console.WriteLine(\"Hello, World!\");\n")]
    [InlineData("- foo\n- bar\n- baz", "foo\nbar\nbaz\n")]
    [InlineData("- foo<baz", "foo<baz\n")]
    [InlineData("- foo&lt;baz", "foo<baz\n")]
    [InlineData("## foo `bar::baz >`", "foo bar::baz >\n")]
    [InlineData("<div>\nx\n</div>\n\nfoo", "foo\n")]
    [InlineData("a <b>c</b>\n\n---\n\n![alt *text*](a.png)", "a c\nalt text\n")]
    [InlineData("a  \nb\\\nc", "a\nb\nc\n")]
    public void RendersThePlainTextOfCommonMark(string text, string expected)
    {
        Assert.Equal(expected, MarkdownPlainTextRenderer.ToPlainText(MarkdownSyntaxTree.ParseText(text)));
    }

    // As Meziantou.Framework.Markdown 1.x, except that the text after a table starts on a new line, and that the characters of
    // SmartyPants and the alerts have no HTML
    [Theory]
    [InlineData(":::\nfoo\n:::", "foo\n", MarkdownExtensions.CustomContainers)]
    [InlineData(":::bar\nfoo\n:::", "foo\n", MarkdownExtensions.CustomContainers | MarkdownExtensions.GenericAttributes)]
    [InlineData("```mermaid\nA --> B & C <x> \"q\"\n```", "A --> B & C <x> \"q\"\n", MarkdownExtensions.Diagrams)]
    [InlineData("| Header1 | Header2 | Header3 |\n|--|--|--|\nt**es**t|value2|value3", "Header1 Header2 Header3 \ntest value2 value3 \n", MarkdownExtensions.PipeTables)]
    [InlineData("| a | b |\n|---|---|\n| c | d |\n\ne", "a b \nc d \ne\n", MarkdownExtensions.Tables)]
    [InlineData("+---+---+\n| a | b |\n+===+===+\n| c | d |\n+---+---+\n\ne", "a b \nc d \ne\n", MarkdownExtensions.GridTables)]
    [InlineData("Term 1\nTerm 2\n:   Definition 1\n:   Definition 2\n\n    More", "Term 1\nTerm 2\nDefinition 1\nDefinition 2\nMore\n", MarkdownExtensions.DefinitionLists)]
    [InlineData("^^^\n![alt](a.png)\n^^^ The *caption*", "alt\nThe caption\n", MarkdownExtensions.Figures)]
    [InlineData("a\n\n^^ The *footer*\n^^ on two lines", "a\nThe footer\non two lines\n", MarkdownExtensions.Footers)]
    [InlineData("a[^1] b[^2]\n\n[^1]: First *note*\n[^2]: Second note", "a1 b2\nFirst note\nSecond note\n", MarkdownExtensions.Footnotes)]
    [InlineData("- [x] done\n- [ ] todo", "[x] done\n[ ] todo\n", MarkdownExtensions.TaskLists)]
    [InlineData("\"Quote\" -- it's <<here>>...", "\u201CQuote\u201D \u2013 it's \u00ABhere\u00BB\u2026\n", MarkdownExtensions.SmartyPants)]
    [InlineData("> [!NOTE]\n> Read this.", "Read this.\n", MarkdownExtensions.Alerts)]
    [InlineData("$$a < b$$ and *HTML*\n\n*[HTML]: Hyper Text", "a < b and HTML\n", MarkdownExtensions.Mathematics | MarkdownExtensions.Abbreviations)]
    [InlineData(":smile: ![](https://youtu.be/x)", "\U0001F604 \n", MarkdownExtensions.Emoji | MarkdownExtensions.MediaLinks)]
    public void RendersThePlainTextOfTheExtensions(string text, string expected, MarkdownExtensions extensions)
    {
        Assert.Equal(expected, MarkdownPlainTextRenderer.ToPlainText(MarkdownSyntaxTree.ParseText(text, new MarkdownParseOptions { Extensions = extensions })));
    }

    [Fact]
    public void EscapesTextWithMarkdownEscaper()
    {
        #region MarkdownEscaper_Usage
        // Escape the text so that Markdown displays it as is: every ASCII punctuation character is escaped
        Assert.Equal(@"\*Note\* \[docs\]\!", MarkdownEscaper.Escape("*Note* [docs]!"));

        // The delimiters of code are longer than the runs of backticks of the content
        Assert.Equal("``a`b``", MarkdownEscaper.CreateCodeSpan("a`b"));
        Assert.Equal("`` `code` ``", MarkdownEscaper.CreateCodeSpan("`code`"));
        Assert.Equal("```csharp\nvar a = 1;\n```\n", MarkdownEscaper.CreateFencedCodeBlock("var a = 1;", "csharp"));

        // Build a link from untrusted parts
        var text = MarkdownEscaper.Escape("Docs [v2]");
        var destination = MarkdownEscaper.EscapeLinkDestination("https://example.com/a b");
        var title = MarkdownEscaper.EscapeLinkTitle("Say \"hi\"");
        Assert.Equal("<https://example.com/a b>", destination);
        Assert.Equal("\"Say \\\"hi\\\"\"", title);

        var html = MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText($"[{text}]({destination} {title})"));
        Assert.Equal("<p><a href=\"https://example.com/a%20b\" title=\"Say &quot;hi&quot;\">Docs [v2]</a></p>\n", html);

        // The label of a reference link
        Assert.Equal(@"see \[1\]", MarkdownEscaper.EscapeLinkLabel("see [1]"));

        // A cell of a pipe table cannot contain a pipe or a line ending
        Assert.Equal(@"a \| b c", MarkdownEscaper.EscapeTableCell("a | b\nc"));
        #endregion

        _ = AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText($"[{text}]({destination} {title})"));
    }

    [Theory]
    [InlineData("plain text")]
    [InlineData("*test* **test** ***test*** _test_ ~test~")]
    [InlineData("1. test")]
    [InlineData("- test")]
    [InlineData("> test")]
    [InlineData("# header")]
    [InlineData("---")]
    [InlineData("===")]
    [InlineData("[test](url) ![test](url)")]
    [InlineData("&quot; &#35; &amp")]
    [InlineData("<div> <https://example.com> <a@b.c>")]
    [InlineData("`code` ``code``")]
    [InlineData(@"C:\path\file.txt \\ \")]
    [InlineData("a | b")]
    [InlineData("https://example.com www.example.com")]
    [InlineData("a\n# b\n- c\n> d")]
    [InlineData("é ✓ 😀")]
    [InlineData("    indented text")]
    [InlineData("\ttab")]
    [InlineData("a  \nb")]
    [InlineData("a\t\n  b  ")]
    [InlineData(" a ")]
    [InlineData("a\n \nb")]
    [InlineData("  ")]
    public void EscapedTextIsParsedBackToTheText(string text)
    {
        var escaped = MarkdownEscaper.Escape(text);

        foreach (var options in new[] { MarkdownParseOptions.Default, MarkdownParseOptions.GitHubFlavored, new MarkdownParseOptions { Extensions = MarkdownExtensions.Advanced } })
        {
            var paragraph = Assert.IsType<MarkdownParagraphSyntax>(MarkdownSyntaxTree.ParseText(escaped, options).GetRoot().Blocks.Single());
            Assert.Equal(text, paragraph.GetPlainText());
        }
    }

    [Fact]
    public void EscapeReturnsTheTextWhenThereIsNothingToEscape()
    {
        var text = "plain text";
        Assert.Same(text, MarkdownEscaper.Escape(text));
    }

    [Theory]
    [InlineData("    indented text", "<p>    indented text</p>\n")]
    [InlineData("a\n\n\tb", "<p>a</p>\n<p>\tb</p>\n")]
    [InlineData("a  \nb", "<p>a  \nb</p>\n")]
    public void EscapedTextKeepsTheWhitespaceAroundItsLines(string text, string expected)
    {
        // The parser would strip the whitespace, which would start an indented code block or end the line with a hard line break
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(MarkdownEscaper.Escape(text))));
    }

    [Theory]
    [InlineData("Thanks \u00A7alice and Tom")]
    [InlineData("\u00B6\u00B6\u00B6 note\nb \u00B6\u00B6\u00B6")]
    [InlineData("xD and :) and (y)")]
    [InlineData("a\u00A7\U0001F600\u00A7")]
    public void EscapedTextIsParsedBackToTheTextWithTheExtensions(string text)
    {
        var options = new MarkdownParseOptions
        {
            Extensions = Enum.GetValues<MarkdownExtensions>().Aggregate(MarkdownExtensions.None, (all, extension) => all | extension),
            EmojiMapping = new MarkdownEmojiMapping(new Dictionary<string, string> { [":laughing:"] = "\U0001F606", [":ok:"] = "\u2705" }, new Dictionary<string, string> { ["xD"] = ":laughing:", ["(y)"] = ":ok:" }),
            SyntaxExtensions = [new MentionExtension("section", "\u00A7"), new MentionExtension("tag", "T"), new PilcrowFenceExtension()],
        };

        var escaped = MarkdownEscaper.Escape(text, options);

        var paragraph = Assert.IsType<MarkdownParagraphSyntax>(MarkdownSyntaxTree.ParseText(escaped, options).GetRoot().Blocks.Single());
        Assert.Equal(text, paragraph.GetPlainText());
        Assert.NotEqual(escaped, MarkdownEscaper.Escape(text));
    }

    [Fact]
    public void EscapeWritesTheTriggerCharactersOfTheExtensionsAsEntities()
    {
        var options = new MarkdownParseOptions { SyntaxExtensions = [new MentionExtension("section", "\u00A7"), new PilcrowFenceExtension()] };

        Assert.Equal("&#167;a \\@b", MarkdownEscaper.Escape("\u00A7a @b", options));

        // The trigger character of a fenced block starts a line
        Assert.Equal("&#182;\u00B6 a \u00B6\n&#182;", MarkdownEscaper.Escape("\u00B6\u00B6 a \u00B6\n\u00B6", options));
        Assert.Same("plain text", MarkdownEscaper.Escape("plain text", options));
        Assert.Throws<ArgumentNullException>("options", () => MarkdownEscaper.Escape("a", options: null!));
    }

    [Theory]
    [InlineData("a \U0001F600", "a &#128512;")]
    [InlineData("a \uD83D", "a \uD83D")]
    [InlineData("\uDE00 \uD83D\uD83D\uDE00", "\uDE00 \uD83D&#128512;")]
    public void EscapeWritesATriggerCharacterOutsideTheBasicMultilingualPlaneAsOneEntity(string text, string expected)
    {
        // An entity cannot write a lone surrogate, which the parser would decode to U+FFFD
        var options = new MarkdownParseOptions { SyntaxExtensions = [new MentionExtension("smile", "\U0001F600")] };

        Assert.Equal(expected, MarkdownEscaper.Escape(text, options));
    }

    [Theory]
    [InlineData("test")]
    [InlineData("te`st")]
    [InlineData("`test")]
    [InlineData("test`")]
    [InlineData("`")]
    [InlineData("```")]
    [InlineData("` ` `")]
    [InlineData("`teste```testr`")]
    [InlineData("`tes````te```testr`")]
    [InlineData(" a ")]
    [InlineData(" a")]
    [InlineData("a ")]
    [InlineData(" ")]
    [InlineData("  ")]
    [InlineData("a | b")]
    [InlineData(@"a\b\`")]
    [InlineData("*a* <b> &amp;")]
    public void CodeSpanIsParsedBackToItsContent(string content)
    {
        var paragraph = Assert.IsType<MarkdownParagraphSyntax>(MarkdownSyntaxTree.ParseText(MarkdownEscaper.CreateCodeSpan(content)).GetRoot().Blocks.Single());

        var code = Assert.IsType<MarkdownCodeSpanSyntax>(paragraph.Inlines.Single().AsNode());
        Assert.Equal(content, code.Code);
    }

    [Fact]
    public void CodeSpanConvertsTheLineEndingsToSpaces()
    {
        var code = MarkdownSyntaxTree.ParseText(MarkdownEscaper.CreateCodeSpan("a\nb\r\nc")).GetRoot().DescendantNodes().OfType<MarkdownCodeSpanSyntax>().Single();

        Assert.Equal("a b c", code.Code);
    }

    [Theory]
    [InlineData("a\n# b")]
    [InlineData("a\n- b")]
    [InlineData("a\r\n> b")]
    [InlineData("a\r<div>")]
    [InlineData("a\n\nb")]
    [InlineData("\na\n")]
    public void CodeSpanStaysInItsParagraph(string content)
    {
        // A line of the content could start a block, so the line endings are written as the spaces the parser makes them
        var paragraph = Assert.IsType<MarkdownParagraphSyntax>(MarkdownSyntaxTree.ParseText("x " + MarkdownEscaper.CreateCodeSpan(content)).GetRoot().Blocks.Single());

        var code = Assert.IsType<MarkdownCodeSpanSyntax>(paragraph.Inlines.Last().AsNode());
        Assert.Equal(content.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' '), code.Code);
    }

    [Fact]
    public void CodeSpanCannotBeEmpty()
    {
        Assert.Throws<ArgumentException>("content", () => MarkdownEscaper.CreateCodeSpan(""));
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("var a = 1;", null)]
    [InlineData("var a = 1;", "csharp")]
    [InlineData("var a = 1;\n", "csharp")]
    [InlineData("a\n\nb", "csharp")]
    [InlineData("```\ncode\n```", "md")]
    [InlineData("````\n  ```  \n```````", "md")]
    [InlineData("~~~\n    ```", null)]
    [InlineData("a\r\nb", null)]
    [InlineData("  indented\n\ttab", null)]
    [InlineData("x", "c`s")]
    [InlineData("x", "a&amp;b")]
    [InlineData("x", @"a\*b\")]
    [InlineData("x", "js title=\"a b\"")]
    [InlineData("x", "`js")]
    public void FencedCodeBlockIsParsedBackToItsCode(string code, string? infoString)
    {
        var blocks = MarkdownSyntaxTree.ParseText(MarkdownEscaper.CreateFencedCodeBlock(code, infoString) + "after").GetRoot().Blocks;

        var block = Assert.IsType<MarkdownCodeBlockSyntax>(blocks[0]);
        var expectedCode = code.ReplaceLineEndings("\n");
        if (expectedCode.Length > 0 && expectedCode[^1] != '\n')
        {
            expectedCode += "\n";
        }

        Assert.True(block.IsFenced);
        Assert.Equal(expectedCode, block.Code.ReplaceLineEndings("\n"));
        Assert.Equal(string.IsNullOrWhiteSpace(infoString) ? null : infoString.Trim(), block.Info);
        Assert.Equal("after", Assert.IsType<MarkdownParagraphSyntax>(blocks[1]).GetPlainText());
    }

    [Fact]
    public void FencedCodeBlockInfoStringCannotHaveLineEndings()
    {
        Assert.Throws<ArgumentException>("infoString", () => MarkdownEscaper.CreateFencedCodeBlock("x", "a\nb"));
    }

    [Fact]
    public void FencedCodeBlockInfoStringIsNotReadAsGenericAttributes()
    {
        var fence = MarkdownEscaper.CreateFencedCodeBlock("x", "csharp {title=a}");
        var block = MarkdownSyntaxTree.ParseText(fence, new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes }).GetRoot().Blocks.OfType<MarkdownCodeBlockSyntax>().Single();

        Assert.Equal("```csharp &#123;title=a}\nx\n```\n", fence);
        Assert.Equal("csharp {title=a}", block.Info);
        Assert.True(block.GetGenericAttributes().IsEmpty);
    }

    [Theory]
    [InlineData("https://example.com")]
    [InlineData("https://example.com/a b")]
    [InlineData("")]
    [InlineData("test)test")]
    [InlineData("a(b)c")]
    [InlineData("a(b")]
    [InlineData("<a>")]
    [InlineData("a<b>c")]
    [InlineData(@"a\b\)")]
    [InlineData("a&amp;b")]
    [InlineData("a\"b'c")]
    [InlineData("a\nb")]
    [InlineData("a\0b\\")]
    [InlineData("a(((((((((((((((((((((((((((((((((b)))))))))))))))))))))))))))))))))")]
    [InlineData("é ✓")]
    public void LinkDestinationIsParsedBackToTheUrl(string url)
    {
        var link = MarkdownSyntaxTree.ParseText($"[x]({MarkdownEscaper.EscapeLinkDestination(url)})").GetRoot().DescendantNodes().OfType<MarkdownLinkSyntax>().Single();

        Assert.Equal(url, link.Destination);
    }

    [Fact]
    public void LinkDestinationInAngleBracketsDoesNotCloseALinkOfTheText()
    {
        // The no-break space puts the destination in angle brackets, but does not end a destination without them: the
        // destination of [b](c would continue into this one. Its unbalanced parenthesis is escaped, else it would balance the
        // parentheses of that destination, which would then end at the last one: the link of the text would take precedence.
        const string Url = "x\u00A0y)z";
        var destination = MarkdownEscaper.EscapeLinkDestination(Url);
        var link = MarkdownSyntaxTree.ParseText($"[a [b](c]({destination})").GetRoot().DescendantNodes().OfType<MarkdownLinkSyntax>().Single();

        Assert.Equal(Url, link.Destination);
    }

    [Theory]
    [InlineData("title")]
    [InlineData("")]
    [InlineData("Say \"hi\"")]
    [InlineData("it's (here)")]
    [InlineData("a&amp;b")]
    [InlineData(@"a\b\")]
    [InlineData("a\nb")]
    [InlineData("a\n\nb")]
    [InlineData("a\n \nb")]
    [InlineData("a\n# b\n- c\n> d")]
    public void LinkTitleIsParsedBackToTheTitle(string title)
    {
        var link = MarkdownSyntaxTree.ParseText($"[x](/url {MarkdownEscaper.EscapeLinkTitle(title)})").GetRoot().DescendantNodes().OfType<MarkdownLinkSyntax>().Single();

        Assert.Equal(title, link.Title);
    }

    [Theory]
    [InlineData("label")]
    [InlineData("see [1]")]
    [InlineData(@"a\b")]
    [InlineData(@"a\")]
    [InlineData("]")]
    [InlineData("*a* `b`")]
    [InlineData("a&amp;b")]
    [InlineData("a\n# b")]
    [InlineData("a\r\n- b")]
    [InlineData("a\n\nb")]
    public void LinkLabelMatchesItsDefinition(string label)
    {
        var escaped = MarkdownEscaper.EscapeLinkLabel(label);
        var link = MarkdownSyntaxTree.ParseText($"[x][{escaped}]\n\n[{escaped}]: /url").GetRoot().DescendantNodes().OfType<MarkdownLinkSyntax>().Single();

        Assert.NotNull(link.Definition);
        Assert.Equal("/url", link.Destination);
    }

    // The labels are matched with the Unicode full case folding, as cmark does
    [Theory]
    [InlineData("[ﬀ]\n\n[FF]: /url", "<p><a href=\"/url\">ﬀ</a></p>\n")]
    [InlineData("[ẞ]\n\n[SS]: /url", "<p><a href=\"/url\">ẞ</a></p>\n")]
    [InlineData("[ss]\n\n[ẞ]: /url", "<p><a href=\"/url\">ss</a></p>\n")]
    [InlineData("[Straße]\n\n[STRASSE]: /url", "<p><a href=\"/url\">Straße</a></p>\n")]
    [InlineData("[STRASSE]\n\n[straße]: /url", "<p><a href=\"/url\">STRASSE</a></p>\n")]
    [InlineData("[\U00010400]\n\n[\U00010428]: /u", "<p><a href=\"/u\">\U00010400</a></p>\n")]
    [InlineData("[a \n ﬀ\tb]\n\n[A  FF B]: /u", "<p><a href=\"/u\">a\nﬀ\tb</a></p>\n")]
    [InlineData("[ı]\n\n[I]: /u", "<p>[ı]</p>\n")]
    public void LinkLabelMatchesItsDefinitionWithTheFullCaseFolding(string text, string expected)
    {
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(text)));
    }

    [Theory]
    [InlineData(" \t Foo \r\n\t Bar\n", "foo bar")]
    [InlineData("ﬀ ẞ", "ff ss")]
    [InlineData("İ", "i̇")]
    [InlineData("\U00010400\U0001E900", "\U00010428\U0001E922")]
    [InlineData("A\uD800B\uDC00", "a\uD800b\uDC00")]
    [InlineData("\uDBFF", "\uDBFF")]
    public void LinkLabelIsNormalizedWithTheFullCaseFolding(string label, string expected)
    {
        Assert.Equal(expected, Scanners.NormalizeLabel(label));
    }

    [Theory]
    [InlineData("^1", @"\^1")]
    [InlineData(" \t^1", " \t\\^1")]
    [InlineData("\n^1", @" \^1")]
    [InlineData("a^1", "a^1")]
    public void LinkLabelIsNotAFootnote(string label, string expected)
    {
        var escaped = MarkdownEscaper.EscapeLinkLabel(label);
        var root = MarkdownSyntaxTree.ParseText($"[x][{escaped}]\n\n[{escaped}]: /url", new MarkdownParseOptions { Extensions = MarkdownExtensions.Footnotes }).GetRoot();

        Assert.Equal(expected, escaped);
        Assert.Equal("/url", root.DescendantNodes().OfType<MarkdownLinkSyntax>().Single().Destination);
        Assert.Empty(root.DescendantNodes().OfType<MarkdownFootnoteDefinitionSyntax>());
    }

    [Theory]
    [InlineData("")]
    [InlineData("  \n")]
    public void LinkLabelCannotBeBlank(string label)
    {
        Assert.Throws<ArgumentException>(nameof(label), () => MarkdownEscaper.EscapeLinkLabel(label));
    }

    [Fact]
    public void LinkLabelHasAtMost999Characters()
    {
        Assert.HasCount(999, MarkdownEscaper.EscapeLinkLabel(new string('a', 999)));
        Assert.Throws<ArgumentException>("label", () => MarkdownEscaper.EscapeLinkLabel(new string('a', 1000)));
        Assert.Throws<ArgumentException>("label", () => MarkdownEscaper.EscapeLinkLabel(new string('[', 500)));
    }

    [Theory]
    [InlineData("text", "text")]
    [InlineData("a | b", "a | b")]
    [InlineData("a\nb", "a b")]
    [InlineData("a\r\nb\rc", "a b c")]
    [InlineData(@"a\|b", @"a\|b")]
    [InlineData("*a* `b` [c](d)", "*a* `b` [c](d)")]
    [InlineData("---", "---")]
    [InlineData("a\u0085b", "a\u0085b")]
    [InlineData(" a ", " a ")]
    [InlineData("\na", " a")]
    [InlineData("\v(b", "\v(b")]
    [InlineData("\v&q@", "\v&q@")]
    [InlineData("a\f", "a\f")]
    [InlineData("\f \ta \v", "\f \ta \v")]
    [InlineData(" \v ", " \v ")]
    public void TableCellIsParsedBackToTheText(string text, string expected)
    {
        foreach (var extensions in new[] { MarkdownExtensions.PipeTables, MarkdownExtensions.Tables })
        {
            var tree = MarkdownSyntaxTree.ParseText($"| a | b |\n|---|---|\n| {MarkdownEscaper.EscapeTableCell(text)} | z |", new MarkdownParseOptions { Extensions = extensions });

            var table = tree.GetRoot().Blocks.OfType<MarkdownTableSyntax>().Single();
            var row = Assert.Single(table.Rows);
            Assert.HasCount(2, row.Cells);
            Assert.Equal(expected, row.Cells[0].GetPlainText());
        }
    }

    [Fact]
    public void AlertHasItsKind()
    {
        var alert = Assert.IsType<MarkdownAlertSyntax>(MarkdownSyntaxTree.ParseText("> [!Warning]  \n> Be *careful*\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.Alerts }).GetRoot().Blocks.Single());

        Assert.Equal("Warning", alert.AlertKind);
        Assert.Equal("[!Warning]", alert.KindToken.Text);
        Assert.Equal("Be careful", alert.GetPlainText());
    }

    [Fact]
    public void MathHasItsContent()
    {
        var root = MarkdownSyntaxTree.ParseText("- $$  a \\$ b  $$\n\n  $$\n  x < y\n  $$\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.Mathematics }).GetRoot();
        var inline = root.DescendantNodes().OfType<MarkdownMathInlineSyntax>().Single();
        var block = root.DescendantNodes().OfType<MarkdownMathBlockSyntax>().Single();

        Assert.Equal("a \\$ b", inline.Math);
        Assert.Equal("$$", inline.ClosingDelimiterToken.Text);
        Assert.Equal("x < y\n", block.Math);
        Assert.Equal("$$", block.ClosingFenceToken.Text);
        Assert.Equal("<ul>\n<li>\n<p><span class=\"math\">\\(a \\$ b\\)</span></p>\n<div class=\"math\">\n\\[\nx &lt; y\n\\]</div>\n</li>\n</ul>\n", AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(root.ToFullString(), new MarkdownParseOptions { Extensions = MarkdownExtensions.Mathematics })));
    }

    [Fact]
    public void EmphasisExtraHasItsStyle()
    {
        var styles = MarkdownSyntaxTree.ParseText("~a~ ^b^ ++c++ ==d==\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.EmphasisExtras })
            .GetRoot().DescendantNodes().OfType<MarkdownEmphasisExtraSyntax>().ToList();

        Assert.Equal([MarkdownEmphasisExtraStyle.Subscript, MarkdownEmphasisExtraStyle.Superscript, MarkdownEmphasisExtraStyle.Inserted, MarkdownEmphasisExtraStyle.Marked], styles.Select(style => style.Style).ToArray());
        Assert.Equal("++", styles[2].OpeningDelimiterToken.Text);
        Assert.Equal("d", styles[3].GetPlainText());
    }

    [Fact]
    public void PipesOfATableAreTokensOfItsRows()
    {
        var root = MarkdownSyntaxTree.ParseText("| a\\|b | c |\n|:-| -: |\n", MarkdownParseOptions.GitHubFlavored).GetRoot();
        var table = Assert.Single(root.ChildNodes().Cast<MarkdownSyntaxNode>());
        var rows = table.ChildNodes().Cast<MarkdownSyntaxNode>().ToList();

        Assert.Equal(SyntaxKind.Table, table.Kind());
        Assert.Equal([SyntaxKind.TableHeaderRow, SyntaxKind.TableDelimiterRow], rows.Select(row => row.Kind()).ToArray());
        Assert.Equal(["|", "|", "|"], rows[0].ChildTokens().Select(token => token.Text).ToArray());

        // The backslash of an escaped pipe is in the token of the cell
        Assert.Equal(["a\\|b", "c"], rows[0].ChildNodes().Select(cell => string.Concat(cell.DescendantTokens().Select(token => token.Text))).ToArray());
        Assert.Equal(["|", ":-", "|", "-:", "|"], rows[1].ChildTokens().Select(token => token.Text).ToArray());
    }

    [Fact]
    public void TaskListItemMarkerIsATokenOfTheListItem()
    {
        var root = MarkdownSyntaxTree.ParseText("- [x] a\n", MarkdownParseOptions.GitHubFlavored).GetRoot();
        var item = root.DescendantNodes().Cast<MarkdownSyntaxNode>().Single(node => node.Kind() == SyntaxKind.ListItem);

        Assert.Equal([SyntaxKind.ListMarkerToken, SyntaxKind.TaskListItemMarkerToken], item.ChildTokens().Select(token => (SyntaxKind)token.RawKind).ToArray());
    }

    [Fact]
    public void LoneSurrogateInADestinationIsEncodedAsTheReplacementCharacter()
    {
        // Built in code: the strings of InlineData go through UTF-8, which replaces a lone surrogate
        var text = "[a](" + '\uD800' + ")\n";

        Assert.Equal("<p><a href=\"%EF%BF%BD\">a</a></p>\n", AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText(text)));
    }

    [Fact]
    public void ReadmeExample_TypedApi()
    {
        #region MarkdownSyntaxTree_TypedApi
        var tree = MarkdownSyntaxTree.ParseText("""
            # Install *the* tool

            See [the guide][guide] or ![logo](/logo.png "Logo").

            [guide]: https://example.com/guide
            """);
        var root = tree.GetRoot();

        var heading = Assert.IsType<MarkdownHeadingSyntax>(root.Blocks[0]);
        Assert.Equal(1, heading.Level);
        Assert.Equal("Install the tool", heading.GetPlainText());

        // A reference link gets its destination from its definition
        var links = root.DescendantNodes().OfType<MarkdownLinkSyntax>().ToList();
        Assert.Equal(MarkdownLinkKind.Full, links[0].LinkKind);
        Assert.Equal("https://example.com/guide", links[0].Destination);
        Assert.True(links[1].IsImage);
        Assert.Equal("Logo", links[1].Title);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Rewriter()
    {
        #region MarkdownSyntaxRewriter_Usage
        var tree = MarkdownSyntaxTree.ParseText("<div>\nhidden\n</div>\n\nText with <b>tags</b>.\n");

        var root = new RemoveHtml().Visit(tree.GetRoot())!;

        Assert.Equal("\nText with tags.\n", root.ToFullString());
        #endregion
    }

    #region MarkdownSyntaxRewriter_RemoveHtml
    private sealed class RemoveHtml : MarkdownSyntaxRewriter
    {
        public override SyntaxNode? VisitMarkdownHtmlBlock(MarkdownHtmlBlockSyntax node) => null;

        public override SyntaxNode? VisitMarkdownRawHtml(MarkdownRawHtmlSyntax node) => null;
    }
    #endregion

    [Fact]
    public void ReadmeExample_InsertBlocks()
    {
        #region MarkdownSyntaxTree_InsertBlocks
        var tree = MarkdownSyntaxTree.ParseText("> - first\n> - second\n");
        var first = tree.GetRoot().DescendantNodes().OfType<MarkdownListItemSyntax>().First();

        // The markers of the block quote are added to the new line
        var updated = tree.InsertBlocksAfter(first, "- inserted");

        Assert.Equal("> - first\n> - inserted\n> - second\n", updated.GetRoot().ToFullString());
        Assert.HasCount(3, updated.GetRoot().DescendantNodes().OfType<MarkdownListItemSyntax>());
        #endregion
    }

    [Theory]
    [InlineData("# a #\n", 1, false)]
    [InlineData("###### a\n", 6, false)]
    [InlineData("a\n===\n", 1, true)]
    [InlineData("a\n---\n", 2, true)]
    public void HeadingHasItsLevel(string text, int level, bool setext)
    {
        var heading = Assert.IsType<MarkdownHeadingSyntax>(MarkdownSyntaxTree.ParseText(text).GetRoot().Blocks.Single());

        Assert.Equal(level, heading.Level);
        Assert.Equal(setext, heading.IsSetext);
        Assert.Equal("a", heading.GetPlainText());
    }

    [Fact]
    public void ListHasItsMarkersAndTightness()
    {
        var blocks = MarkdownSyntaxTree.ParseText("3) a\n4) b\n\n- c\n\n- d\n", MarkdownParseOptions.GitHubFlavored).GetRoot().Blocks;
        var ordered = Assert.IsType<MarkdownListSyntax>(blocks[0]);
        var bullet = Assert.IsType<MarkdownListSyntax>(blocks[1]);

        Assert.True(ordered.IsOrdered);
        Assert.Equal(3, ordered.StartNumber);
        Assert.Equal(')', ordered.MarkerCharacter);
        Assert.True(ordered.IsTight);
        Assert.HasCount(2, ordered.Items);
        Assert.False(bullet.IsOrdered);
        Assert.Null(bullet.StartNumber);
        Assert.Equal('-', bullet.MarkerCharacter);
        Assert.False(bullet.IsTight);
    }

    [Theory]
    [InlineData("- a\n- b\n", "T")]
    [InlineData("- a\n\n- b\n", "L")]
    [InlineData("- a\r\n- b\r\n", "T")]
    [InlineData("- a\r\n\r\n- b\r\n", "L")]
    [InlineData("- a\r- b\r", "T")]
    [InlineData("- a\r\r- b\r", "L")]
    [InlineData("- a\n \t\n- b\n", "L")]
    [InlineData("> - a\n> - b\n", "T")]
    [InlineData("> - a\n>\n> - b\n", "L")]
    [InlineData("> > - a\n> >\n> > - b\n", "L")]
    [InlineData("> > - a\n>\n> > - b\n", "T,T")]
    [InlineData("- a\n  > b\n  >\n  > c\n- d\n", "T")]
    [InlineData("- a\n\n  b\n- c\n", "L")]
    [InlineData("- a\n  ```\n  x\n\n  ```\n- b\n", "T")]
    [InlineData("- a\n\f\n- b\n", "T")]
    [InlineData("- a\n\u2028\n- b\n", "T")]
    [InlineData("- a \v\n\n- b\n", "L")]
    [InlineData("1. a\n   - b\n\n   - c\n2. d\n", "T,L")]
    public void ListTightnessReadsTheBlankLinesBetweenItsBlocks(string text, string expected)
    {
        var lists = MarkdownSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<MarkdownListSyntax>();

        Assert.Equal(expected, string.Join(',', lists.Select(list => list.IsTight ? "T" : "L")));
    }

    // The expected values are the ones of GitHub
    [Theory]
    [InlineData("- |a|\n  |-|\n- b\n", "L")]
    [InlineData("- |a|\n  |-|\f\n- b\n", "L")]
    [InlineData("- |a|\r\n  |-|\r\n- b\r\n", "L")]
    [InlineData("- b\n- |a|\n  |-|\n", "T")]
    [InlineData("- b\n- |a|\n  |-|\n- c\n", "L")]
    [InlineData("- b\n- x\n  |a|\n  |-|\n- c\n", "L")]
    [InlineData("- b\n- |a|\n  |-|\n  # h\n", "L")]
    [InlineData("- |a|\n  |-|\n  |c|\n- b\n", "T")]
    [InlineData("> - |a|\n>   |-|\n> - b\n", "L")]
    [InlineData("- > |a|\n  > |-|\n- b\n", "T")]
    [InlineData("- - |a|\n    |-|\n- b\n", "L,T")]
    [InlineData("- - - |a|\n      |-|\n- b\n", "L,T,T")]
    [InlineData("- - |a|\n    |-|\n  - c\n- b\n", "T,L")]
    [InlineData("- b\n  - |a|\n    |-|\n", "T,T")]
    [InlineData("- b\n  - c\n    - |a|\n      |-|\n- d\n", "L,T,T")]
    public void ATableWithOnlyAHeaderMakesTheListLoose(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, MarkdownParseOptions.GitHubFlavored);
        var formatted = MarkdownFormatter.FormatText(tree, options: null);

        Assert.Equal(expected, GetTightness(tree));
        Assert.Equal(expected, GetTightness(MarkdownSyntaxTree.ParseText(formatted, MarkdownParseOptions.GitHubFlavored)));
        Assert.Equal(formatted, MarkdownFormatter.FormatText(MarkdownSyntaxTree.ParseText(formatted, MarkdownParseOptions.GitHubFlavored), options: null));

        static string GetTightness(MarkdownSyntaxTree tree) => string.Join(',', tree.GetRoot().DescendantNodes().OfType<MarkdownListSyntax>().Select(list => list.IsTight ? "T" : "L"));
    }

    [Fact]
    public void APipeTableWithOnlyAHeaderKeepsTheListTight()
    {
        var html = AllHtmlRenderers.ToHtml("- |a|\n  |-|\n- b\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables });

        Assert.Contains("<li>b</li>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void TaskListItemIsChecked()
    {
        var items = MarkdownSyntaxTree.ParseText("- [x] a\n- [ ] b\n- c\n", MarkdownParseOptions.GitHubFlavored).GetRoot().DescendantNodes().OfType<MarkdownListItemSyntax>().ToList();

        Assert.Equal([true, true, false], items.Select(item => item.IsTask).ToArray());
        Assert.Equal([true, false, false], items.Select(item => item.IsChecked).ToArray());
        Assert.Equal("[x]", items[0].TaskListItemMarkerToken.Text);
    }

    [Fact]
    public void CodeBlockHasItsCodeAndLanguage()
    {
        var blocks = MarkdownSyntaxTree.ParseText("> ```c\\# extra\n> a\n>\tb\n> ```\n\n    code\n").GetRoot().DescendantNodes().OfType<MarkdownCodeBlockSyntax>().ToList();

        Assert.True(blocks[0].IsFenced);
        Assert.Equal("c# extra", blocks[0].Info);
        Assert.Equal("c#", blocks[0].Language);
        Assert.Equal("a\n  b\n", blocks[0].Code);
        Assert.Equal("```", blocks[0].ClosingFenceToken.Text);
        Assert.False(blocks[1].IsFenced);
        Assert.Null(blocks[1].Language);
        Assert.Equal("code\n", blocks[1].Code);
        Assert.Equal(0, blocks[1].OpeningFenceToken.RawKind);
    }

    [Fact]
    public void HtmlBlockAndRawHtmlHaveTheirHtml()
    {
        var root = MarkdownSyntaxTree.ParseText("<div>\r\na\r\n</div>\r\n\r\nb <span\r\nid=\"x\">\r\n").GetRoot();

        Assert.Equal("<div>\na\n</div>", Assert.IsType<MarkdownHtmlBlockSyntax>(root.Blocks[0]).Html);
        Assert.Equal("<span\nid=\"x\">", root.DescendantNodes().OfType<MarkdownRawHtmlSyntax>().Single().Html);
    }

    [Theory]
    [InlineData("[a](</my url> 'the \\'title\\'')\n", MarkdownLinkKind.Inline, "/my url", "the 'title'", null)]
    [InlineData("[a][B]\n\n[b]: /u \"t\"\n", MarkdownLinkKind.Full, "/u", "t", "B")]
    [InlineData("[a][]\n\n[A]: /u\n", MarkdownLinkKind.Collapsed, "/u", null, "a")]
    [InlineData("[*a*]\n\n[*A*]: /u&amp;v\n", MarkdownLinkKind.Shortcut, "/u&v", null, "*a*")]
    public void LinkHasItsDestination(string text, MarkdownLinkKind kind, string destination, string? title, string? label)
    {
        var link = MarkdownSyntaxTree.ParseText(text).GetRoot().DescendantNodes().OfType<MarkdownLinkSyntax>().Single();

        Assert.Equal(kind, link.LinkKind);
        Assert.Equal(destination, link.Destination);
        Assert.Equal(title, link.Title);
        Assert.Equal(label, link.Label);
        Assert.Equal("a", link.GetPlainText());
    }

    [Fact]
    public void LinkReferenceDefinitionsAreFoundByLabel()
    {
        var root = MarkdownSyntaxTree.ParseText("> [Foo  Bar]: /first\n\n[foo bar]: /second\n").GetRoot();

        // The first definition of a label wins, and labels are compared without case and extra whitespace
        Assert.HasCount(2, root.LinkReferenceDefinitions);
        Assert.Equal("/first", root.GetLinkReferenceDefinition("FOO BAR")!.Destination);
        Assert.Equal("Foo  Bar", root.GetLinkReferenceDefinition("foo bar")!.Label);
        Assert.Null(root.GetLinkReferenceDefinition("other"));
    }

    [Theory]
    [InlineData("<https://a.b/c>", false, false, "https://a.b/c", "https://a.b/c")]
    [InlineData("<a@b.c>", false, true, "a@b.c", "mailto:a@b.c")]
    [InlineData("www.a.b", true, false, "www.a.b", "http://www.a.b")]
    [InlineData("a\\_b@c.d", true, true, "a_b@c.d", "mailto:a_b@c.d")]
    public void AutolinkHasItsDestination(string text, bool extended, bool email, string expectedText, string destination)
    {
        var autolink = MarkdownSyntaxTree.ParseText(text, MarkdownParseOptions.GitHubFlavored).GetRoot().DescendantNodes().OfType<MarkdownAutolinkSyntax>().Single();

        Assert.Equal(extended, autolink.IsExtended);
        Assert.Equal(email, autolink.IsEmail);
        Assert.Equal(expectedText, autolink.Text);
        Assert.Equal(destination, autolink.Destination);
    }

    [Fact]
    public void InlinesHaveTheirContent()
    {
        var root = MarkdownSyntaxTree.ParseText("**a** _b_ ~~c~~ ``  ` d ` `` e\\*&lt;\n", MarkdownParseOptions.GitHubFlavored).GetRoot();
        var emphases = root.DescendantNodes().OfType<MarkdownEmphasisSyntax>().ToList();

        Assert.True(emphases[0].IsStrong);
        Assert.Equal("**", emphases[0].OpeningDelimiterToken.Text);
        Assert.False(emphases[1].IsStrong);
        Assert.Equal("~~", root.DescendantNodes().OfType<MarkdownStrikethroughSyntax>().Single().ClosingDelimiterToken.Text);
        Assert.Equal(" ` d `", root.DescendantNodes().OfType<MarkdownCodeSpanSyntax>().Single().Code);
        Assert.Equal("a b c  ` d ` e*<", root.Blocks[0].GetPlainText());
    }

    [Fact]
    public void TableHasItsRowsAndAlignments()
    {
        var table = Assert.IsType<MarkdownTableSyntax>(MarkdownSyntaxTree.ParseText("| a | b | c | d |\n|---|:--|:-:|--:|\n| `x\\|y` | [l](/u\\|v) |\n", MarkdownParseOptions.GitHubFlavored).GetRoot().Blocks.Single());

        Assert.Equal([MarkdownTableAlignment.None, MarkdownTableAlignment.Left, MarkdownTableAlignment.Center, MarkdownTableAlignment.Right], table.Alignments.ToArray());
        Assert.True(table.HeaderRow!.IsHeader);
        Assert.True(table.DelimiterRow!.IsDelimiter);
        Assert.HasCount(4, table.DelimiterRow.DelimiterTokens);
        Assert.Equal(["a", "b", "c", "d"], table.HeaderRow.Cells.Select(cell => cell.GetPlainText()).ToArray());

        // In a cell, \| is a pipe, even in a code span and a link destination
        var row = Assert.Single(table.Rows);
        Assert.Equal("x|y", row.DescendantNodes().OfType<MarkdownCodeSpanSyntax>().Single().Code);
        Assert.Equal("/u|v", row.DescendantNodes().OfType<MarkdownLinkSyntax>().Single().Destination);
    }

    [Fact]
    public void WalkerVisitsEveryNode()
    {
        var root = MarkdownSyntaxTree.ParseText(CommonMarkSpec.Examples[300].Markdown + "\n" + CommonMarkSpec.GfmExamples[0].Markdown, MarkdownParseOptions.GitHubFlavored).GetRoot();
        var walker = new CountingWalker();

        walker.Visit(root);

        Assert.Equal(root.DescendantNodesAndSelf().Count(), walker.Count);
    }

    [Fact]
    public void WalkerVisitsTheGridTableCellsWhenAsked()
    {
        #region MarkdownSyntaxWalker_GridTableCells
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GridTables };
        var tree = MarkdownSyntaxTree.ParseText("[a](/u)\n\n+---------+---------+\n| [b](/v) | [c](/w) |\n+---------+---------+\n", options);

        var collector = new LinkCollector();
        collector.Visit(tree.GetRoot());

        Assert.Equal(["/u", "/v", "/w"], collector.Links.Select(link => link.Destination));
        #endregion

        var walker = new CountingWalker();
        walker.Visit(tree.GetRoot());
        Assert.Equal(tree.GetRoot().DescendantNodesAndSelf().Count(), walker.Count);
    }

    #region MarkdownSyntaxWalker_LinkCollector
    // Finds the links of a document, the ones of the content of its grid table cells included
    private sealed class LinkCollector() : MarkdownSyntaxWalker(SyntaxWalkerDepth.Node, visitGridTableCells: true)
    {
        public List<MarkdownLinkSyntax> Links { get; } = [];

        public override void VisitMarkdownLink(MarkdownLinkSyntax node)
        {
            Links.Add(node);
            base.VisitMarkdownLink(node);
        }
    }
    #endregion

    [Fact]
    public void RewriterThatChangesNothingKeepsTheNodes()
    {
        var root = MarkdownSyntaxTree.ParseText("> - a *b*\n", MarkdownParseOptions.GitHubFlavored).GetRoot();

        Assert.Same(root, new MarkdownSyntaxRewriter().Visit(root));
    }

    [Fact]
    public void RewriterReplacesTokens()
    {
        var root = MarkdownSyntaxTree.ParseText("> # old\n>\n> *old*\n").GetRoot();

        var rewritten = new ReplaceText().Visit(root)!;

        Assert.Equal("> # new\n>\n> *new*\n", rewritten.ToFullString());
        Assert.IsType<MarkdownDocumentSyntax>(rewritten);
        Assert.Equal("new\nnew", ((MarkdownDocumentSyntax)rewritten).GetPlainText());
    }

    [Fact]
    public void WithRootRefusesANodeOfAnotherLanguage()
    {
        var tree = MarkdownSyntaxTree.ParseText("a\n");

        Assert.Throws<ArgumentException>("root", () => tree.WithRoot(Language.Ini.IniSyntaxTree.ParseText("b = 1\n").GetRoot()));
        Assert.Equal("b", tree.WithRoot(MarkdownSyntaxTree.ParseText("b").GetRoot().Blocks.Single()).GetText().Text);
    }

    [Fact]
    public void WithRootParsesTheTextAgain()
    {
        var tree = MarkdownSyntaxTree.ParseText("a\n\nb\n");
        var blankLine = tree.GetRoot().DescendantTokens().Last(token => token.Text == "b");

        // Without the blank line, the two paragraphs are one
        var root = tree.GetRoot().ReplaceToken(blankLine, blankLine.WithLeadingTrivia());
        var updated = (MarkdownSyntaxTree)tree.WithRoot(root);

        Assert.Equal("a\nb\n", updated.GetRoot().ToFullString());
        Assert.Single(updated.GetRoot().Blocks);
        Assert.Equal(AllHtmlRenderers.ToHtml(MarkdownSyntaxTree.ParseText("a\nb\n")), AllHtmlRenderers.ToHtml(updated));
        Assert.Same(tree, tree.WithRoot(tree.GetRoot()));
    }

    [Theory]
    [InlineData("- a\n- b\n", true, 1, "- c\n", "- a\n- c\n- b\n")]
    [InlineData("- a\n\n  b\n", false, 0, "c\n\n", "- c\n\n  a\n\n  b\n")]
    [InlineData("> a\r\n", false, 0, "b\n\nc", "> b\r\n>\r\n> c\r\n> a\r\n")]
    public void InsertsBlocksBefore(string text, bool listItem, int blockIndex, string markdown, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text);
        var nodes = tree.GetRoot().DescendantNodes();
        var block = listItem ? (MarkdownBlockSyntax)nodes.OfType<MarkdownListItemSyntax>().ElementAt(blockIndex) : nodes.OfType<MarkdownParagraphSyntax>().ElementAt(blockIndex);

        Assert.Equal(expected, tree.InsertBlocksBefore(block, markdown).GetRoot().ToFullString());
    }

    [Theory]
    [InlineData(" a\n    | b |\n|---|\n| c |\n", " a\n# h\n\n| b |\n|---|\n| c |\n", "| b |\n|---|\n| c |\n")]
    [InlineData("a\n\t| b |\n|---|\n", "a\n# h\n\n| b |\n|---|\n", "| b |\n|---|\n")]
    [InlineData("> a\n>     | b |\n> |---|\n", "> a\n> # h\n>\n> | b |\n> |---|\n", "> | b |\n> |---|\n")]
    [InlineData("- a\n      | b |\n  |---|\n", "- a\n  # h\n\n  | b |\n  |---|\n", "- | b |\n  |---|\n")]
    [InlineData("[a]: /u\n    b\n", "[a]: /u\n# h\n\nb\n", "b\n")]
    [InlineData("- [a]: /u\n      b\n", "- [a]: /u\n  # h\n\n  b\n", "- b\n")]
    public void EditsBeforeABlockThatIsIndentedAsItContinuesTheOneBeforeIt(string markdown, string inserted, string removed)
    {
        foreach (var tables in new[] { MarkdownExtensions.Tables, MarkdownExtensions.PipeTables })
        {
            // Without the block before it, the indentation of the first line would make it an indented code block
            var tree = MarkdownSyntaxTree.ParseText(markdown, new MarkdownParseOptions { Extensions = tables });
            var blocks = tree.GetRoot().DescendantNodes().OfType<MarkdownBlockSyntax>().Where(block => block is MarkdownParagraphSyntax or MarkdownTableSyntax or MarkdownLinkReferenceDefinitionSyntax).ToList();
            Assert.HasCount(2, blocks);
            Assert.Equal(inserted, tree.InsertBlocksBefore(blocks[1], "# h\n\n").GetRoot().ToFullString());
            Assert.Equal(removed, tree.RemoveBlock(blocks[0]).GetRoot().ToFullString());
        }
    }

    [Theory]
    [InlineData("a", "\nb\n", "a\n\nb")]
    [InlineData("```\ncode\n```\nc\n", "# t", "```\ncode\n```\n# t\nc\n")]
    [InlineData("> - a\n>   b\n", "\n  c", ">   b\n>\n>     c\n")]
    [InlineData("```\ncode\n", "# t", "```\ncode\n```\n# t\n")]
    [InlineData("````md\ncode", "# t", "````md\ncode\n````\n# t")]
    [InlineData("> - ~~~\n>   code\n", "# t", ">   code\n>   ~~~\n>   # t\n")]
    [InlineData(">- a\n", "\nb", ">- a\n>\n>   b\n")]
    [InlineData(" 1.  a\n", "\nb", " 1.  a\n\n     b\n")]
    public void InsertsBlocksAfter(string text, string markdown, string expectedEnd)
    {
        var tree = MarkdownSyntaxTree.ParseText(text);
        var block = tree.GetRoot().DescendantNodes().OfType<MarkdownBlockSyntax>().First(node => node is MarkdownParagraphSyntax or MarkdownCodeBlockSyntax);

        Assert.EndsWith(expectedEnd, tree.InsertBlocksAfter(block, markdown).GetRoot().ToFullString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a\n\nb\n\nc\n", 1, "a\n\n\nc\n")]
    [InlineData("> a\n>\n> b\n", 0, ">\n> b\n")]
    [InlineData("- a\n- b\n", 0, "- b\n")]
    [InlineData("1. a\n", 1, "1. \n")]
    [InlineData("a\r\n\r\nb", 1, "a\r\n\r\n")]
    [InlineData("para1\n# h\npara2\n", 1, "para1\n\npara2\n")]
    [InlineData("a\n***\n---\n", 1, "a\n\n---\n")]
    [InlineData("> a\n> # h\nb\n", 1, "> a\n>\nb\n")]
    [InlineData("- a\n- b\n- c\n", 2, "- a\n- c\n")]
    [InlineData("- a\n\n  b\n", 1, "- b\n")]
    [InlineData("- a\n\n      code\n", 1, "-     code\n")]
    [InlineData("> - # a\n>   b\n", 1, "> - b\n")]
    [InlineData("para1\r\n# h\r\npara2\r\n", 1, "para1\r\n\r\npara2\r\n")]
    [InlineData("> a\n# h\n> b\n", 1, "> a\n\n> b\n")]
    [InlineData("- \n  a\n\n  b\n", 1, "- \n  b\n")]
    [InlineData("- a\n  - -\n", 1, "- \n  - -\n")]
    [InlineData("> [a]: /u\nb\n", 0, "> b\n")]
    [InlineData("* a\n  > b\n  >\n* c\n", 0, "* c\n")]
    public void RemovesBlocks(string text, int blockIndex, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text);
        var block = tree.GetRoot().DescendantNodes().OfType<MarkdownBlockSyntax>().Where(node => node is not (MarkdownBlockQuoteSyntax or MarkdownListSyntax)).ToList()[blockIndex];

        Assert.Equal(expected, tree.RemoveBlock(block).GetRoot().ToFullString());
    }

    [Fact]
    public void ReadmeExample_ReplaceBlock()
    {
        #region MarkdownSyntaxTree_ReplaceBlock
        var tree = MarkdownSyntaxTree.ParseText("> - first\n> - second\n");
        var paragraph = tree.GetRoot().DescendantNodes().OfType<MarkdownParagraphSyntax>().First();

        // The markers of the block quote and the indentation of the list item are added to the new lines
        var updated = tree.ReplaceBlock(paragraph, "Paragraph\n\n```\ncode\n```");

        Assert.Equal("> - Paragraph\n>\n>   ```\n>   code\n>   ```\n> - second\n", updated.GetRoot().ToFullString());
        #endregion
    }

    [Theory]
    [InlineData("a\n\nb\n", 0, "c", "c\n\nb\n")]
    [InlineData("a\n\nb\n", 1, "c\n", "a\n\nc\n")]
    [InlineData("a\r\nb\r\n\r\nc", 0, "x\ny", "x\r\ny\r\n\r\nc")]
    [InlineData("```\ncode\n```\nafter\n", 0, "# t", "# t\nafter\n")]
    [InlineData("- a\n- b\n", 0, "x\n\ny", "- x\n\n  y\n- b\n")]
    [InlineData("p\n\n    code\n    more\n", 1, "X\n\nY", "p\n\nX\n\nY\n")]
    [InlineData("> -     code\n", 0, "X\n\nY", "> - X\n>\n>   Y\n")]
    [InlineData(">\t\tcode\n", 0, "X", "> X\n")]
    [InlineData("> [a]: /u\nb\n", 0, "# x", "> [a]: /u\n> # x\n")]
    public void ReplacesBlocks(string text, int blockIndex, string markdown, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text);
        var block = tree.GetRoot().DescendantNodes().OfType<MarkdownBlockSyntax>().Where(node => node is MarkdownParagraphSyntax or MarkdownCodeBlockSyntax).ToList()[blockIndex];

        Assert.Equal(expected, tree.ReplaceBlock(block, markdown).GetRoot().ToFullString());
    }

    [Fact]
    public void EditsOfAnIndentedCodeBlockAreNotInTheCode()
    {
        var tree = MarkdownSyntaxTree.ParseText("p\n\n    code\n    more\n");
        var code = tree.GetRoot().Blocks.OfType<MarkdownCodeBlockSyntax>().Single();

        var replaced = tree.ReplaceBlock(code, "X\n\nY");
        var before = tree.InsertBlocksBefore(code, "X\n\nY\n");
        var after = tree.InsertBlocksAfter(code, "\nX\n\nY");

        Assert.Equal("<p>p</p>\n<p>X</p>\n<p>Y</p>\n", AllHtmlRenderers.ToHtml(replaced));
        Assert.Equal("p\n\nX\n\nY\n    code\n    more\n", before.GetRoot().ToFullString());
        Assert.Equal("p\n\n    code\n    more\n\nX\n\nY\n", after.GetRoot().ToFullString());
        Assert.Equal(["Paragraph", "IndentedCodeBlock", "Paragraph", "Paragraph"], after.GetRoot().Blocks.Select(block => block.Kind().ToString()));
    }

    [Theory]
    [InlineData("^^ footer text\n", "^^ line1\n^^\n^^ line2\n")]
    [InlineData("> ^^ footer text\n", "> ^^ line1\n> ^^\n> ^^ line2\n")]
    [InlineData("[^1]: text\n", "[^1]: line1\n\n    line2\n")]
    [InlineData("[^longlabel]: text\n", "[^longlabel]: line1\n\n    line2\n")]
    [InlineData("Term\n:   text\n", "Term\n:   line1\n\n    line2\n")]
    public void EditsInAContainerWriteItsMarkersOnEachLine(string text, string expected)
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Footers | MarkdownExtensions.Footnotes | MarkdownExtensions.DefinitionLists };
        var tree = MarkdownSyntaxTree.ParseText(text, options);
        var paragraph = tree.GetRoot().DescendantNodes().OfType<MarkdownParagraphSyntax>().Last();
        var container = paragraph.Parent!;

        var updated = tree.ReplaceBlock(paragraph, "line1\n\nline2");

        Assert.Equal(expected, updated.GetRoot().ToFullString());
        var updatedContainer = updated.GetRoot().DescendantNodes().Single(node => node.RawKind == container.RawKind);
        Assert.HasCount(2, updatedContainer.ChildNodes().OfType<MarkdownParagraphSyntax>());
    }

    [Theory]
    [InlineData("[^1]: ```\n    code\n", "[^1]: ```\n    code\n    ```\n\n# t\n")]
    [InlineData("::: a\nc\n", "::: a\nc\n:::\n\n# t\n")]
    [InlineData("::: a\n::: b\n```\nc\n", "::: a\n::: b\n```\nc\n:::\n\n# t\n")]
    [InlineData("::: a\n::: b\nc\n:::\n", "::: a\n::: b\nc\n:::\n\n# t\n")]
    public void InsertsBlocksAfterTheBlocksThatAreNotClosed(string text, string expected)
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Footnotes | MarkdownExtensions.CustomContainers };
        var tree = MarkdownSyntaxTree.ParseText(text, options);

        var updated = tree.InsertBlocksAfter(tree.GetRoot().Blocks[0], "\n# t");

        Assert.Equal(expected, updated.GetRoot().ToFullString());
        Assert.IsType<MarkdownHeadingSyntax>(updated.GetRoot().Blocks[^1]);
    }

    [Fact]
    public void EditsOfTheFirstParagraphOfAnAlertKeepItsKind()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Alerts };
        var tree = MarkdownSyntaxTree.ParseText("> [!NOTE]\n> text\n>\n> more\n", options);
        var paragraph = tree.GetRoot().DescendantNodes().OfType<MarkdownParagraphSyntax>().First();

        var replaced = tree.ReplaceBlock(paragraph, "# t");
        var before = tree.InsertBlocksBefore(paragraph, "# t\n");
        var removed = tree.RemoveBlock(paragraph);

        Assert.Equal("> [!NOTE]\n> # t\n>\n> more\n", replaced.GetRoot().ToFullString());
        Assert.Equal("> [!NOTE]\n> # t\n> text\n>\n> more\n", before.GetRoot().ToFullString());
        Assert.Equal("> [!NOTE]\n> more\n", removed.GetRoot().ToFullString());
        Assert.All([replaced, before, removed], updated => Assert.IsType<MarkdownAlertSyntax>(updated.GetRoot().Blocks.Single()));
    }

    [Fact]
    public void EditorParsesTheTextOnce()
    {
        var tree = MarkdownSyntaxTree.ParseText("# a\n\nb\n\n- c\n- d\n\ne\n");
        var blocks = tree.GetRoot().Blocks;
        var items = tree.GetRoot().DescendantNodes().OfType<MarkdownListItemSyntax>().ToList();

        // The blocks are the ones of the original tree, whatever the changes before
        var editor = new MarkdownSyntaxTreeEditor(tree);
        editor.ReplaceBlock(blocks[0], "## A");
        editor.InsertBlocksAfter(blocks[0], "\nx");
        editor.RemoveBlock(blocks[1]);
        editor.RemoveBlock(items[0]);
        editor.InsertBlocksBefore(items[1], "- y");
        editor.InsertBlocksAfter(blocks[3], "\nz");

        Assert.Equal("# a\n\nb\n\n- c\n- d\n\ne\n", tree.GetRoot().ToFullString());
        Assert.Equal("## A\n\nx\n\n\n- y\n- d\n\ne\n\nz\n", editor.GetChangedTree().GetRoot().ToFullString());
        Assert.Same(tree, new MarkdownSyntaxTreeEditor(tree).GetChangedTree());
    }

    [Fact]
    public void EditorRemovesTheBlocksThatFollowEachOther()
    {
        var tree = MarkdownSyntaxTree.ParseText("- a\n\n  b\n\n  c\n\n  d\n");
        var paragraphs = tree.GetRoot().DescendantNodes().OfType<MarkdownParagraphSyntax>().ToList();

        var editor = new MarkdownSyntaxTreeEditor(tree);
        editor.RemoveBlock(paragraphs[0]);
        editor.RemoveBlock(paragraphs[1]);
        editor.RemoveBlock(paragraphs[2]);

        Assert.Equal("- d\n", editor.GetChangedTree().GetRoot().ToFullString());
    }

    [Fact]
    public void EditorChangesTheBlocksAroundARemovedBlock()
    {
        var tree = MarkdownSyntaxTree.ParseText("> [a]: /u\nb\n");
        var editor = new MarkdownSyntaxTreeEditor(tree);
        editor.RemoveBlock(tree.GetRoot().DescendantNodes().OfType<MarkdownLinkReferenceDefinitionSyntax>().Single());
        editor.ReplaceBlock(tree.GetRoot().DescendantNodes().OfType<MarkdownParagraphSyntax>().Single(), "# x");

        Assert.Equal("> # x\n", editor.GetChangedTree().GetRoot().ToFullString());
    }

    [Fact]
    public void EditorKeepsTheLineEndingsApart()
    {
        var tree = MarkdownSyntaxTree.ParseText("# a\n# b\r# c\n", AttributeOptions);
        var headings = tree.GetRoot().Blocks;
        var editor = new MarkdownSyntaxTreeEditor(tree);
        editor.InsertBlocksAfter(headings[1], "\n# x");
        editor.SetGenericAttributes(headings[2], new MarkdownGenericAttributes("id", [], []));

        var updated = editor.GetChangedTree();

        Assert.Equal("# a\n# b\r\n\n# x\n# c {#id}\n", updated.GetRoot().ToFullString());
        Assert.Equal("id", updated.GetRoot().Blocks[^1].GetGenericAttributes().Id);
    }

    [Fact]
    public void EditorThrowsWhenChangesOverlap()
    {
        var tree = MarkdownSyntaxTree.ParseText("- a\n- b\n");
        var editor = new MarkdownSyntaxTreeEditor(tree);
        editor.ReplaceBlock(tree.GetRoot().Blocks[0], "x");
        editor.ReplaceBlock(tree.GetRoot().DescendantNodes().OfType<MarkdownParagraphSyntax>().First(), "y");

        Assert.Throws<InvalidOperationException>(() => editor.GetChangedTree());
        Assert.Throws<ArgumentException>("block", () => editor.RemoveBlock(MarkdownSyntaxTree.ParseText("a").GetRoot().Blocks[0]));
    }

    [Fact]
    public void EditorSetsTheAttributesOfSeveralBlocks()
    {
        var tree = MarkdownSyntaxTree.ParseText("# a\n\nb\n\n- c\n", AttributeOptions);
        var editor = new MarkdownSyntaxTreeEditor(tree);
        foreach (var block in tree.GetRoot().Blocks)
        {
            editor.SetGenericAttributes(block, new MarkdownGenericAttributes(null, ["old"], []));
            editor.SetGenericAttributes(block, new MarkdownGenericAttributes(block.Kind().ToString(), [], []));
        }

        var updated = editor.GetChangedTree();

        Assert.Equal("# a {#AtxHeading}\n\nb {#Paragraph}\n\n{#List}\n- c\n", updated.GetRoot().ToFullString());
        Assert.Equal(["AtxHeading", "Paragraph", null, "List"], updated.GetRoot().Blocks.Select(block => block.GetGenericAttributes().Id));
    }

    [Fact]
    public void ReadmeExample_WithGenericAttributes()
    {
        #region MarkdownSyntaxTree_WithGenericAttributes
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes | MarkdownExtensions.AutoIdentifiers };
        var tree = MarkdownSyntaxTree.ParseText("# Steps {.lead}\n\n> - Install\n> - Run\n", options);

        // Add a property to the attributes of the heading, which keeps its class, and give the list an id
        var heading = tree.GetRoot().Blocks.OfType<MarkdownHeadingSyntax>().Single();
        var attributes = heading.GetGenericAttributes();
        tree = tree.WithGenericAttributes(heading, attributes with { Properties = [.. attributes.Properties, new("data-level", "1")] });

        var list = tree.GetRoot().DescendantNodes().OfType<MarkdownListSyntax>().Single();
        tree = tree.WithGenericAttributes(list, new MarkdownGenericAttributes("steps", ["compact"], []));

        // The attributes of a list are on the line before it, with the markers of the block quote
        Assert.Equal("# Steps {.lead data-level=1}\n\n> {#steps .compact}\n> - Install\n> - Run\n", tree.GetRoot().ToFullString());
        Assert.Equal("steps", tree.GetRoot().DescendantNodes().OfType<MarkdownListSyntax>().Single().GetGenericAttributes().Id);
        #endregion
    }

    [Fact]
    public void ReadmeExample_HeadingIdentifiers()
    {
        #region MarkdownSyntaxTree_HeadingIdentifiers
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes | MarkdownExtensions.AutoIdentifiers };
        var tree = MarkdownSyntaxTree.ParseText("# Introduction\n\nGetting started {.lead}\n===\n", options);

        // Write the identifier of every heading as its id, so that the links to it keep working when its text changes. The editor
        // parses the text once, after all the changes: the headings are the ones of the original tree.
        var editor = new MarkdownSyntaxTreeEditor(tree);
        foreach (var heading in tree.GetRoot().DescendantNodes().OfType<MarkdownHeadingSyntax>())
        {
            editor.SetGenericAttributes(heading, heading.GetGenericAttributes() with { Id = heading.Identifier });
        }

        tree = editor.GetChangedTree();

        Assert.Equal("# Introduction {#introduction}\n\nGetting started {#getting-started .lead}\n===\n", tree.GetRoot().ToFullString());
        #endregion
    }

    [Fact]
    public void ReadmeExample_HeadingIdentifiersWithRewriter()
    {
        #region MarkdownBlockSyntax_WithGenericAttributes
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes | MarkdownExtensions.AutoIdentifiers };
        var tree = MarkdownSyntaxTree.ParseText("# Introduction\n\nGetting started {.lead}\n===\n\n> ## Introduction\n", options);

        // The rewriter changes all the headings in one pass, without parsing the document again
        var root = new HeadingIdentifiers().Visit(tree.GetRoot())!;

        Assert.Equal("# Introduction {#introduction}\n\nGetting started {#getting-started .lead}\n===\n\n> ## Introduction {#introduction-1}\n", root.ToFullString());
        #endregion
    }

    #region MarkdownSyntaxRewriter_HeadingIdentifiers
    private sealed class HeadingIdentifiers : MarkdownSyntaxRewriter
    {
        // The heading is the one of the tree, whose identifier and attributes are known
        public override SyntaxNode? VisitMarkdownHeading(MarkdownHeadingSyntax node)
            => node.Identifier is { } identifier ? node.WithGenericAttributes(node.GetGenericAttributes() with { Id = identifier }) : node;
    }
    #endregion

    [Theory]
    [InlineData("# Title\n", "# Title {#x .c data-a=1 title=\"a b\" hidden}\n")]
    [InlineData("## Title {#old .k} ##\n", "## Title {#x .c data-a=1 title=\"a b\" hidden}\n")]
    [InlineData("## Title ##\n", "## Title ## {#x .c data-a=1 title=\"a b\" hidden}\n")]
    [InlineData("Title {.k}\n===\n", "Title {#x .c data-a=1 title=\"a b\" hidden}\n===\n")]
    [InlineData("```cs\ncode\n```\n", "```cs {#x .c data-a=1 title=\"a b\" hidden}\ncode\n```\n")]
    [InlineData("$$\nx\n$$\n", "$$ {#x .c data-a=1 title=\"a b\" hidden}\nx\n$$\n")]
    [InlineData("::: note\nx\n:::\n", "::: note {#x .c data-a=1 title=\"a b\" hidden}\nx\n:::\n")]
    [InlineData("text\r\nmore\r\n", "text\r\nmore {#x .c data-a=1 title=\"a b\" hidden}\r\n")]
    [InlineData("- a\n- b\n", "{#x .c data-a=1 title=\"a b\" hidden}\n- a\n- b\n")]
    [InlineData("{.old}\n- a\n", "{#x .c data-a=1 title=\"a b\" hidden}\n- a\n")]
    [InlineData("> quote\n", "{#x .c data-a=1 title=\"a b\" hidden}\n> quote\n")]
    [InlineData("    code\n", "{#x .c data-a=1 title=\"a b\" hidden}\n\n    code\n")]
    [InlineData("| a |\n|---|\n", "{#x .c data-a=1 title=\"a b\" hidden}\n\n| a |\n|---|\n")]
    [InlineData("+---+\n| a |\n+---+\n", "{#x .c data-a=1 title=\"a b\" hidden}\n+---+\n| a |\n+---+\n")]
    public void WithGenericAttributes(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, AttributeOptions);
        var block = tree.GetRoot().Blocks.Single(block => block is not MarkdownParagraphSyntax || tree.GetRoot().Blocks.Length == 1);
        var attributes = new MarkdownGenericAttributes("x", ["c"], [new("data-a", "1"), new("title", "a b"), new("hidden", null)]);

        var updated = tree.WithGenericAttributes(block, attributes);

        Assert.Equal(expected, updated.GetRoot().ToFullString());
        Assert.Equal(attributes, updated.GetRoot().DescendantNodes().OfType<MarkdownBlockSyntax>().Single(node => node.RawKind == block.RawKind).GetGenericAttributes());
    }

    [Theory]
    [InlineData("para\n- a\n", "para\n\n{#x}\n- a\n")]
    [InlineData("para\n\n---\n", "para\n\n{#x}\n\n---\n")]
    [InlineData("> - a\n>   b\n", "> {#x}\n> - a\n>   b\n")]
    [InlineData("- a\n\n  > q\n", "- a\n\n  {#x}\n  > q\n")]
    public void WithGenericAttributesSeparatesTheLineOfTheAttributes(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, AttributeOptions);
        var block = tree.GetRoot().DescendantNodes().OfType<MarkdownBlockSyntax>().Last(node => node is MarkdownListSyntax or MarkdownThematicBreakSyntax or MarkdownBlockQuoteSyntax);

        Assert.Equal(expected, tree.WithGenericAttributes(block, new MarkdownGenericAttributes("x", [], [])).GetRoot().ToFullString());
    }

    [Theory]
    [InlineData("# a {#x .c}\n", "# a\n")]
    [InlineData("Title {#x}\n===\n", "Title\n===\n")]
    [InlineData("{.c}\n- a\n", "- a\n")]
    [InlineData("> {.c}\n> - a\n", "> - a\n")]
    [InlineData("```cs {.c}\nx\n```\n", "```cs\nx\n```\n")]
    [InlineData("text {.c}\n", "text\n")]
    [InlineData("hello {.x}\nworld\n", "hello\nworld\n")]
    [InlineData("hello {.x}\r\nworld\r\n", "hello\r\nworld\r\n")]
    [InlineData("# a\n", "# a\n")]
    public void WithGenericAttributesRemovesTheAttributes(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, AttributeOptions);
        var block = tree.GetRoot().DescendantNodes().OfType<MarkdownBlockSyntax>().FirstOrDefault(node => !node.GetGenericAttributes().IsEmpty) ?? tree.GetRoot().Blocks[0];

        var updated = tree.WithGenericAttributes(block, null);

        Assert.Equal(expected, updated.GetRoot().ToFullString());
        Assert.DoesNotContain(updated.GetRoot().DescendantNodes().OfType<MarkdownBlockSyntax>(), node => !node.GetGenericAttributes().IsEmpty);
    }

    [Fact]
    public void GetGenericAttributesMergesTheAttributesOfTheBlock()
    {
        var tree = MarkdownSyntaxTree.ParseText("{#a .b k=1}\n``` cs {#c .d k=2 j}\nx\n```\n", AttributeOptions);

        var attributes = tree.GetRoot().Blocks.OfType<MarkdownCodeBlockSyntax>().Single().GetGenericAttributes();

        // The id of the last attributes wins, the classes of the first line come first, and the first value of a property is kept
        Assert.Equal(new MarkdownGenericAttributes("a", ["d", "b"], [new("k", "2"), new("j", null)]), attributes);
        Assert.Same(MarkdownGenericAttributes.Empty, MarkdownSyntaxTree.ParseText("# a {#x}\n").GetRoot().Blocks[0].GetGenericAttributes());
    }

    [Theory]
    [InlineData("a b", null, null)]
    [InlineData(null, "", null)]
    [InlineData(null, "a}", null)]
    [InlineData(null, null, "1a")]
    [InlineData(null, null, "a b")]
    public void WithInvalidGenericAttributesThrows(string? id, string? cssClass, string? propertyName)
    {
        var tree = MarkdownSyntaxTree.ParseText("# a\n", AttributeOptions);
        var attributes = new MarkdownGenericAttributes(id, cssClass is null ? [] : [cssClass], propertyName is null ? [] : [new(propertyName, "v")]);

        Assert.Throws<ArgumentException>(nameof(attributes), () => tree.WithGenericAttributes(tree.GetRoot().Blocks[0], attributes));
    }

    [Fact]
    public void WithGenericAttributesQuotesTheValues()
    {
        var tree = MarkdownSyntaxTree.ParseText("# a\n", AttributeOptions);
        var attributes = new MarkdownGenericAttributes(null, [], [new("a", "x\"y"), new("b", ""), new("c", "}")]);

        var updated = tree.WithGenericAttributes(tree.GetRoot().Blocks[0], attributes);

        Assert.Equal("# a {a='x\"y' b=\"\" c=\"}\"}\n", updated.GetRoot().ToFullString());
        Assert.Equal(attributes, updated.GetRoot().Blocks[0].GetGenericAttributes());
        Assert.Throws<ArgumentException>("attributes", () => tree.WithGenericAttributes(tree.GetRoot().Blocks[0], new MarkdownGenericAttributes(null, [], [new("a", "'\"")])));
    }

    [Fact]
    public void WithGenericAttributesOnABlockWithoutAttributesThrows()
    {
        var tree = MarkdownSyntaxTree.ParseText("- a\n", AttributeOptions);
        var withoutExtension = MarkdownSyntaxTree.ParseText("# a\n");

        // Markdig gives no attributes to a list item
        Assert.Throws<InvalidOperationException>(() => tree.WithGenericAttributes(tree.GetRoot().DescendantNodes().OfType<MarkdownListItemSyntax>().Single(), new MarkdownGenericAttributes("x", [], [])));
        Assert.Throws<InvalidOperationException>(() => withoutExtension.WithGenericAttributes(withoutExtension.GetRoot().Blocks[0], attributes: null));
    }

    [Theory]
    [InlineData("# Title\n", "# Title {#x .c data-a=1}\n")]
    [InlineData("## Title {#old .k} ##\n", "## Title {#x .c data-a=1}\n")]
    [InlineData("## Title ##\n", "## Title ## {#x .c data-a=1}\n")]
    [InlineData("> # Title {#old}\n", "> # Title {#x .c data-a=1}\n")]
    [InlineData("Title {.k}\n===\n", "Title {#x .c data-a=1}\n===\n")]
    [InlineData("> a [b](c)\n> continued\n> ---\n", "> a [b](c)\n> continued {#x .c data-a=1}\n> ---\n")]
    [InlineData("# See [docs]\n\n[docs]: /docs\n", "# See [docs] {#x .c data-a=1}\n\n[docs]: /docs\n")]
    [InlineData("```cs\ncode\n```\n", "```cs {#x .c data-a=1}\ncode\n```\n")]
    [InlineData("```\ncode\n```\n", "``` {#x .c data-a=1}\ncode\n```\n")]
    [InlineData("$$\nx\n$$\n", "$$ {#x .c data-a=1}\nx\n$$\n")]
    [InlineData("::: note\nx\n:::\n", "::: note {#x .c data-a=1}\nx\n:::\n")]
    [InlineData("text\r\nmore\r\n", "text\r\nmore {#x .c data-a=1}\r\n")]
    [InlineData("- a\n  *b*\n", "- a\n  *b* {#x .c data-a=1}\n")]
    [InlineData("text\n\n| a |\n|---|\n", "text {#x .c data-a=1}\n\n| a |\n|---|\n")]
    [InlineData("[docs]{.link}\n\nmiddle\n\nend\n\n[docs]: /docs\n", "[docs]{.link} {#x .c data-a=1}\n\nmiddle\n\nend\n\n[docs]: /docs\n")]
    [InlineData("a[^1]{.n}\n\nmiddle\n\nend\n\n[^1]: note\n", "a[^1]{.n} {#x .c data-a=1}\n\nmiddle\n\nend\n\n[^1]: note\n")]
    public void BlockWithGenericAttributes(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, AttributeOptions);
        var block = tree.GetRoot().DescendantNodes().OfType<MarkdownBlockSyntax>().First(node => node is MarkdownHeadingSyntax or MarkdownParagraphSyntax or MarkdownCodeBlockSyntax or MarkdownMathBlockSyntax or MarkdownCustomContainerSyntax);
        var attributes = new MarkdownGenericAttributes("x", ["c"], [new("data-a", "1")]);

        var updated = block.WithGenericAttributes(attributes);
        var root = tree.GetRoot().ReplaceNode(block, updated);

        Assert.Null(updated.Parent);
        Assert.Equal(expected, root.ToFullString());

        // The copy is the block that parsing the text gives
        var parsed = MarkdownSyntaxTree.ParseText(expected, AttributeOptions).GetRoot();
        Assert.True(parsed.IsEquivalentTo(root));
        Assert.Equal(attributes, parsed.DescendantNodes().OfType<MarkdownBlockSyntax>().Single(node => node.RawKind == block.RawKind && node.SpanStart == block.SpanStart).GetGenericAttributes());
    }

    [Theory]
    [InlineData("# a {#x .c}\n", "# a\n")]
    [InlineData("# a {#x} rest\n", "# a\n")]
    [InlineData("Title {#x}\n===\n", "Title\n===\n")]
    [InlineData("```cs {.c}\nx\n```\n", "```cs\nx\n```\n")]
    [InlineData("text {.c}\r\n", "text\r\n")]
    [InlineData("hello\nworld {.x}\n", "hello\nworld\n")]
    public void BlockWithGenericAttributesRemovesTheAttributes(string text, string expected)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, AttributeOptions);
        var block = tree.GetRoot().Blocks[0];

        var root = tree.GetRoot().ReplaceNode(block, block.WithGenericAttributes(attributes: null));

        Assert.Equal(expected, root.ToFullString());
        Assert.True(MarkdownSyntaxTree.ParseText(expected, AttributeOptions).GetRoot().IsEquivalentTo(root));
    }

    [Fact]
    public void BlockWithTheSameGenericAttributesReturnsTheBlock()
    {
        var heading = MarkdownSyntaxTree.ParseText("# a {#x .c}\n", AttributeOptions).GetRoot().Blocks[0];
        var paragraph = MarkdownSyntaxTree.ParseText("- a\n", AttributeOptions).GetRoot().DescendantNodes().OfType<MarkdownParagraphSyntax>().Single();

        Assert.Same(heading, heading.WithGenericAttributes(new MarkdownGenericAttributes("x", ["c"], [])));
        Assert.Same(paragraph, paragraph.WithGenericAttributes(attributes: null));
    }

    [Theory]
    [InlineData("- a\n", 0)]
    [InlineData("> a\n", 0)]
    [InlineData("{#pre}\n# T\n", 1)]
    [InlineData("{#pre}\n# T\n", 0)]
    [InlineData("# a { b\n", 0)]
    [InlineData("a {.x} b\nc\n", 0)]
    [InlineData("hello {.x}\nworld\n", 0)]
    [InlineData("text\n| a |\n|---|\n", 0)]
    // The attributes of the setext heading would let the paragraph before it continue on its line
    [InlineData("foo\n+---+---+\n---\n", 1)]
    public void BlockWithGenericAttributesThatCannotBeWrittenInTheBlockThrows(string text, int blockIndex)
    {
        var tree = MarkdownSyntaxTree.ParseText(text, AttributeOptions);
        var block = tree.GetRoot().Blocks[blockIndex];

        Assert.Throws<InvalidOperationException>(() => block.WithGenericAttributes(new MarkdownGenericAttributes("x", [], [])));
    }

    [Fact]
    public void BlockWithGenericAttributesThatWouldCloseTheFrontMatterThrows()
    {
        var tree = MarkdownSyntaxTree.ParseText("---\ntitle\n\n... {.x}\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes | MarkdownExtensions.YamlFrontMatter });
        var paragraph = tree.GetRoot().Blocks.OfType<MarkdownParagraphSyntax>().Last();

        // Without its attributes, the line is ..., which would close a front matter that the --- of the first line opens
        Assert.Throws<InvalidOperationException>(() => paragraph.WithGenericAttributes(attributes: null));
    }

    [Theory]
    [InlineData("---\n", true)]
    [InlineData("--- \t\r\ntext", true)]
    [InlineData("----\n", false)]
    [InlineData("---a\n", false)]
    [InlineData("--\n", false)]
    [InlineData("---", false)]
    public void StartsWithFrontMatterFence(string text, bool expected)
    {
        Assert.Equal(expected, BlockParser.StartsWithFrontMatterFence(text));
    }

    [Fact]
    public void BlockWithGenericAttributesThrows()
    {
        var heading = (MarkdownHeadingSyntax)MarkdownSyntaxTree.ParseText("# a\n", AttributeOptions).GetRoot().Blocks[0];
        var withoutExtension = MarkdownSyntaxTree.ParseText("# a\n").GetRoot().Blocks[0];

        Assert.Throws<ArgumentException>("attributes", () => heading.WithGenericAttributes(new MarkdownGenericAttributes("a b", [], [])));
        Assert.Throws<InvalidOperationException>(() => withoutExtension.WithGenericAttributes(new MarkdownGenericAttributes("x", [], [])));

        // A copy is in no tree: its attributes are not known
        Assert.Throws<InvalidOperationException>(() => heading.WithLevel(2).WithGenericAttributes(new MarkdownGenericAttributes("x", [], [])));
    }

    private static readonly MarkdownParseOptions AttributeOptions = new() { Extensions = MarkdownExtensions.GenericAttributes | MarkdownExtensions.Mathematics | MarkdownExtensions.CustomContainers | MarkdownExtensions.PipeTables | MarkdownExtensions.GridTables | MarkdownExtensions.Footnotes };

    [Theory]
    [InlineData("# a #\n", 3, "### a #\n")]
    [InlineData("> ###### a\n", 1, "> # a\n")]
    [InlineData("a\n===\n", 2, "a\n---\n")]
    [InlineData("> a\n> -\n", 1, "> a\n> =\n")]
    [InlineData("a\n===\n", 3, "### a\n")]
    [InlineData("\n  a {#x}\n===\n\nb\n", 6, "\n  ###### a {#x}\n\nb\n")]
    [InlineData("> a  \n> *b\n> c*\n> ---", 4, "> #### a *b c*")]
    [InlineData("a [b](\n/u\n\"t\") `c\nd`\n===\n", 5, "##### a [b]( /u \"t\") `c d`\n")]
    [InlineData("a #\n===\n", 3, "### a # #\n")]
    [InlineData("a\\#\n===\n", 3, "### a\\#\n")]
    [InlineData("a\nb  c \n---\n", 3, "### a b  c\n")]
    public void HeadingWithLevel(string text, int level, string expected)
    {
        var root = MarkdownSyntaxTree.ParseText(text).GetRoot();
        var heading = root.DescendantNodes().OfType<MarkdownHeadingSyntax>().Single();

        var updated = root.ReplaceNode(heading, heading.WithLevel(level)).ToFullString();

        Assert.Equal(expected, updated);
        Assert.Equal(level, MarkdownSyntaxTree.ParseText(updated).GetRoot().DescendantNodes().OfType<MarkdownHeadingSyntax>().Single().Level);
    }

    [Fact]
    public void SetextHeadingWithLevelIsTheAtxHeadingOfItsText()
    {
        var heading = MarkdownSyntaxTree.ParseText("a\nb  c \n---\n").GetRoot().Blocks.OfType<MarkdownHeadingSyntax>().Single();

        var atx = heading.WithLevel(3);

        Assert.False(atx.IsSetext);
        Assert.Equal(3, atx.Level);
        Assert.Equal("### a b  c", atx.ToString());
        Assert.Equal("a b  c", atx.GetPlainText());

        // The line ending of a title is a space of the title
        var link = MarkdownSyntaxTree.ParseText("[x](/u \"a\nb\")\n===\n").GetRoot().Blocks.OfType<MarkdownHeadingSyntax>().Single().WithLevel(3).DescendantNodes().OfType<MarkdownLinkSyntax>().Single();
        Assert.Equal("a b", link.Title);

        // A space between two escaped characters is text
        var escaped = MarkdownSyntaxTree.ParseText("\\*\n\\*\n===\n").GetRoot().Blocks.OfType<MarkdownHeadingSyntax>().Single().WithLevel(3);
        Assert.Equal("* *", escaped.GetPlainText());

        // A line ending in generic attributes is a space of the attributes
        var withAttributes = MarkdownSyntaxTree.ParseText("text {title=\"a\nb\"}\n===\n", AttributeOptions).GetRoot().Blocks.OfType<MarkdownHeadingSyntax>().Single().WithLevel(3);
        Assert.Equal("a b", withAttributes.DescendantNodes().OfType<MarkdownGenericAttributesSyntax>().Single().Properties.Single().Value);
    }

    [Theory]
    [InlineData("+---  \n-----\n", 6, "###### +---", "  \n")]
    [InlineData("+---+\n| a |\n+\n| b |\n+===+\n| c-z*\t\n====\n", 5, "##### +---+ | a | + | b | +===+ | c-z*", "\t\n")]
    public void SetextHeadingWithLevelEndsWithTrailingWhitespaceAsTrivia(string text, int level, string expected, string trailingTrivia)
    {
        // A line that a grid table could start keeps the whitespace at the end of the heading as a text token of its own, as Markdig
        // keeps the text of the line
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GridTables | MarkdownExtensions.SmartyPants };
        var heading = MarkdownSyntaxTree.ParseText(text, options).GetRoot().Blocks.OfType<MarkdownHeadingSyntax>().Single();

        var atx = heading.WithLevel(level);

        Assert.Equal(expected, atx.ToString());
        Assert.Equal(expected + trailingTrivia, atx.ToFullString());
        var read = MarkdownSyntaxTree.ParseText(expected, options).GetRoot().Blocks.OfType<MarkdownHeadingSyntax>().Single();
        Assert.Equal(level, read.Level);
        Assert.Equal(expected.Length, read.Span.End);
    }

    [Theory]
    [InlineData("# a\n", 0)]
    [InlineData("# a\n", 7)]
    [InlineData("a\n===\n", 7)]
    public void HeadingWithInvalidLevelThrows(string text, int level)
    {
        var heading = MarkdownSyntaxTree.ParseText(text).GetRoot().Blocks.OfType<MarkdownHeadingSyntax>().Single();

        Assert.Throws<ArgumentOutOfRangeException>(nameof(level), () => heading.WithLevel(level));
    }

    [Fact]
    public void ReadmeExample_LinkWithDestination()
    {
        #region MarkdownLinkSyntax_WithDestination
        var tree = MarkdownSyntaxTree.ParseText("See [the docs](http://example.com/docs \"Docs\") and ![logo](logo.png).\n");

        // The destinations are escaped: a space needs angle brackets
        var links = tree.GetRoot().DescendantNodes().OfType<MarkdownLinkSyntax>();
        var root = tree.GetRoot().ReplaceNodes(links, (link, rewritten) => link.IsImage
            ? rewritten.WithDestination("images/my logo.png").WithTitle("Logo")
            : rewritten.WithDestination(link.Destination.Replace("http://", "https://", StringComparison.Ordinal)).WithTitle(null));

        Assert.Equal("See [the docs](https://example.com/docs) and ![logo](<images/my logo.png> \"Logo\").\n", root.ToFullString());
        #endregion
    }

    [Theory]
    [InlineData("[a](b)", "c d", "[a](<c d>)")]
    [InlineData("[a]()", "/u", "[a](/u)")]
    [InlineData("[a](b \"t\")", "(x", "[a](\\(x \"t\")")]
    [InlineData("[a](b)", "p|q", "[a](p\\|q)")]
    [InlineData("> [a](\n> b)", "c", "> [a](\n> c)")]
    public void LinkWithDestination(string text, string destination, string expected)
    {
        var root = MarkdownSyntaxTree.ParseText(text).GetRoot();
        var link = root.DescendantNodes().OfType<MarkdownLinkSyntax>().Single();

        var updated = root.ReplaceNode(link, link.WithDestination(destination)).ToFullString();

        Assert.Equal(expected, updated);
        Assert.Equal(destination, MarkdownSyntaxTree.ParseText(updated).GetRoot().DescendantNodes().OfType<MarkdownLinkSyntax>().Single().Destination);
    }

    [Theory]
    [InlineData("[a](b)", "new \"t\"", "[a](b \"new \\\"t\\\"\")")]
    [InlineData("[a]( b  \"t\" )", null, "[a]( b )")]
    [InlineData("[a]()", "t", "[a](<> \"t\")")]
    [InlineData("[a](b \"x\ny\")", "z", "[a](b \"z\")")]
    [InlineData("> [a](b \"x\n> y\") c", null, "> [a](b) c")]
    [InlineData("[a](b\\ \"t\")", null, "[a](b\\\\)")]
    [InlineData("| a |\n|---|\n| [x](y) |\n", "t|u", "| a |\n|---|\n| [x](y \"t\\|u\") |\n")]
    public void LinkWithTitle(string text, string? title, string expected)
    {
        var root = MarkdownSyntaxTree.ParseText(text, MarkdownParseOptions.GitHubFlavored).GetRoot();
        var link = root.DescendantNodes().OfType<MarkdownLinkSyntax>().Single();

        var updated = root.ReplaceNode(link, link.WithTitle(title)).ToFullString();

        Assert.Equal(expected, updated);
        Assert.Equal(title, MarkdownSyntaxTree.ParseText(updated, MarkdownParseOptions.GitHubFlavored).GetRoot().DescendantNodes().OfType<MarkdownLinkSyntax>().Single().Title);
    }

    [Fact]
    public void ReferenceLinkWithDestinationThrows()
    {
        var link = MarkdownSyntaxTree.ParseText("[a][r]\n\n[r]: /u\n").GetRoot().DescendantNodes().OfType<MarkdownLinkSyntax>().Single();

        Assert.Throws<InvalidOperationException>(() => link.WithDestination("x"));
        Assert.Throws<InvalidOperationException>(() => link.WithTitle("x"));
    }

    [Theory]
    [InlineData("[l]: /u \"t\"\n", "/v", "t", "[l]: /v \"t\"\n")]
    [InlineData("[l]:\n  /u\n  \"t\"\n", "/u", null, "[l]:\n  /u\n")]
    [InlineData("[l]: /u\n", "/u", "t", "[l]: /u \"t\"\n")]
    [InlineData("> [l]: /u\n> \"t\"\n>\n> x", "<v>", "nt", "> [l]: \\<v>\n> \"nt\"\n>\n> x")]
    public void LinkReferenceDefinitionWithDestinationAndTitle(string text, string destination, string? title, string expected)
    {
        var root = MarkdownSyntaxTree.ParseText(text).GetRoot();
        var definition = root.DescendantNodes().OfType<MarkdownLinkReferenceDefinitionSyntax>().Single();

        var updated = root.ReplaceNode(definition, definition.WithDestination(destination).WithTitle(title)).ToFullString();

        Assert.Equal(expected, updated);
        var reparsed = MarkdownSyntaxTree.ParseText(updated).GetRoot().DescendantNodes().OfType<MarkdownLinkReferenceDefinitionSyntax>().Single();
        Assert.Equal(destination, reparsed.Destination);
        Assert.Equal(title, reparsed.Title);
    }

    [Theory]
    [InlineData("```\ncode\n```\n", "cs", "```cs\ncode\n```\n")]
    [InlineData("``` cs\ncode\n```\n", null, "```\ncode\n```\n")]
    [InlineData("```cs title\ncode\n```\n", "a`b", "```a&#96;b\ncode\n```\n")]
    [InlineData("> ~~~\n> x\n> ~~~\n", " py ", "> ~~~py\n> x\n> ~~~\n")]
    [InlineData("```cs\ncode\n```\n", "  ", "```\ncode\n```\n")]
    [InlineData("~~~cs\ncode\n~~~\n\nafter\n", "~", "~~~&#126;\ncode\n~~~\n\nafter\n")]
    [InlineData("~~~\ncode\n~~~\n\nafter\n", "~x", "~~~&#126;x\ncode\n~~~\n\nafter\n")]
    public void CodeBlockWithInfo(string text, string? info, string expected)
    {
        var root = MarkdownSyntaxTree.ParseText(text).GetRoot();
        var codeBlock = root.DescendantNodes().OfType<MarkdownCodeBlockSyntax>().Single();

        var updated = root.ReplaceNode(codeBlock, codeBlock.WithInfo(info)).ToFullString();

        Assert.Equal(expected, updated);
        var reparsed = MarkdownSyntaxTree.ParseText(updated).GetRoot().DescendantNodes().OfType<MarkdownCodeBlockSyntax>().Single();
        Assert.Equal(string.IsNullOrWhiteSpace(info) ? null : info.Trim(), reparsed.Info);
        Assert.Equal(codeBlock.Code, reparsed.Code);
    }

    [Fact]
    public void CodeBlockWithInfoIsNotReadAsGenericAttributes()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.GenericAttributes };
        var root = MarkdownSyntaxTree.ParseText("```\ncode\n```\n", options).GetRoot();
        var codeBlock = root.Blocks.OfType<MarkdownCodeBlockSyntax>().Single();

        var updated = root.ReplaceNode(codeBlock, codeBlock.WithInfo("cs {#sample}")).ToFullString();

        Assert.Equal("```cs &#123;#sample}\ncode\n```\n", updated);
        var reparsed = MarkdownSyntaxTree.ParseText(updated, options).GetRoot().Blocks.OfType<MarkdownCodeBlockSyntax>().Single();
        Assert.Equal("cs {#sample}", reparsed.Info);
        Assert.True(reparsed.GetGenericAttributes().IsEmpty);
    }

    [Fact]
    public void CodeBlockWithInvalidInfoThrows()
    {
        var blocks = MarkdownSyntaxTree.ParseText("```\ncode\n```\n\n    indented\n").GetRoot().Blocks.OfType<MarkdownCodeBlockSyntax>().ToList();

        Assert.Throws<ArgumentException>("info", () => blocks[0].WithInfo("a\nb"));
        Assert.Throws<InvalidOperationException>(() => blocks[1].WithInfo("cs"));
    }

    [Fact]
    public void WithMethodsKeepAnnotations()
    {
        var annotation = new SyntaxAnnotation("test");
        var root = MarkdownSyntaxTree.ParseText("# a\n\n[b](c)\n").GetRoot();
        var heading = root.DescendantNodes().OfType<MarkdownHeadingSyntax>().Single();
        var link = root.DescendantNodes().OfType<MarkdownLinkSyntax>().Single();
        root = root.ReplaceNodes(new MarkdownSyntaxNode[] { heading, link }, (_, rewritten) => rewritten.WithAdditionalAnnotations(annotation));

        heading = root.DescendantNodes().OfType<MarkdownHeadingSyntax>().Single();
        link = root.DescendantNodes().OfType<MarkdownLinkSyntax>().Single();

        Assert.True(heading.WithLevel(2).HasAnnotation(annotation));
        Assert.True(link.WithDestination("d").HasAnnotation(annotation));
    }

    [Fact]
    public void EditingABlockOfAnotherTreeThrows()
    {
        var tree = MarkdownSyntaxTree.ParseText("a\n");
        var other = MarkdownSyntaxTree.ParseText("b\n").GetRoot().Blocks[0];

        Assert.Throws<ArgumentException>("block", () => tree.RemoveBlock(other));
    }

    private sealed class CountingWalker : MarkdownSyntaxWalker
    {
        public int Count { get; private set; }

        public override void DefaultVisit(MarkdownSyntaxNode node)
        {
            Count++;
            base.DefaultVisit(node);
        }
    }

    private sealed class ReplaceText : MarkdownSyntaxRewriter
    {
        public override SyntaxToken VisitToken(SyntaxToken token)
        {
            if (token.RawKind == (int)SyntaxKind.TextToken && token.Text == "old")
            {
                return MarkdownSyntaxTree.ParseText("new").GetRoot().DescendantTokens().First().WithTriviaFrom(token);
            }

            return base.VisitToken(token);
        }
    }

    private static readonly MarkdownParseOptions AllExtensionsWithoutMarkdigTables = new() { Extensions = Enum.GetValues<MarkdownExtensions>().Aggregate(MarkdownExtensions.None, (all, extension) => all | extension) & ~MarkdownExtensions.PipeTables };

    #region MarkdownHtmlNodeRenderer_Chart
    // Writes the code blocks of the language "chart" as a <canvas> that a script draws
    private sealed class ChartRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            if (node is not MarkdownCodeBlockSyntax { Info: "chart" } code)
            {
                return false;
            }

            writer.EnsureNewLine();
            writer.WriteRawHtml("<canvas class=\"chart\" data-spec=\"");
            writer.WriteAttributeValue(code.Code);
            writer.WriteRawHtml("\"></canvas>");

            // Plain text has the text of the chart
            if (writer.IsPlainText)
            {
                writer.WriteText(code.Code);
            }

            writer.EnsureNewLine();
            return true;
        }
    }
    #endregion

    #region MarkdownHtmlNodeRenderer_Default
    // Writes the custom containers named "details" as a <details> element, whose arguments are the summary
    private sealed class DetailsRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            if (node is not MarkdownCustomContainerSyntax { Name: "details" } container)
            {
                return false;
            }

            writer.EnsureNewLine();
            writer.WriteRawHtml("<details");
            writer.WriteAttributes(container);
            writer.WriteRawHtml("><summary>");
            writer.WriteText(container.Arguments);
            writer.WriteRawHtml("</summary>\n");
            writer.WriteBlocks(container.Blocks);
            writer.EnsureNewLine();
            writer.WriteRawHtml("</details>\n");
            return true;
        }
    }

    // Writes the tables as usual, in a <div> that scrolls
    private sealed class ScrollableTableRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            if (node is not MarkdownTableSyntax)
            {
                return false;
            }

            writer.EnsureNewLine();
            writer.WriteRawHtml("<div class=\"table-scroll\">\n");
            writer.WriteDefault(node);
            writer.EnsureNewLine();
            writer.WriteRawHtml("</div>\n");
            return true;
        }
    }
    #endregion

    [Fact]
    public void NodeRenderersWriteTheNodesOfOtherPlacesAsTheyAreWhereTheyAre()
    {
        var parseOptions = new MarkdownParseOptions { Extensions = MarkdownExtensions.Advanced & ~MarkdownExtensions.PipeTables | MarkdownExtensions.Tables };
        var other = MarkdownSyntaxTree.ParseText("- z {.other}\n\n> quoted\n", parseOptions).GetRoot();
        var tree = MarkdownSyntaxTree.ParseText("::: moved\n:::\n\n- tight\n- *b* {.k}\n\n| h |\n| - |\n| `p\\|q` |\n\n- loose\n\n- item\n", parseOptions);
        var options = new MarkdownHtmlRendererOptions { NodeRenderers = [new MovingRenderer(other)] };

        // The paragraphs of a tight list have no <p>, the pipe of a cell is not escaped, the attributes are the ones of the node, and
        // the nodes of another document have no attributes
        var moved = "tight<em>b</em>\n<p>loose</p>\n<code>p|q</code><i class=\"k\"></i>\n<ul>\n<li>z</li>\n</ul>\n<blockquote>\n<p>quoted</p>\n</blockquote>\n";
        var html = MarkdownHtmlRenderer.ToHtml(tree, options);
        Assert.StartsWith(moved, html, StringComparison.Ordinal);

        // What the renderer wrote does not change what comes after
        var withoutContainer = MarkdownSyntaxTree.ParseText(tree.GetRoot().ToFullString()["::: moved\n:::\n\n".Length..], parseOptions);
        Assert.Equal(MarkdownHtmlRenderer.ToHtml(withoutContainer), html[moved.Length..]);
    }

    private sealed class MovingRenderer(MarkdownDocumentSyntax other) : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            if (node is not MarkdownCustomContainerSyntax { Parent: MarkdownDocumentSyntax document })
            {
                return false;
            }

            var paragraphs = document.DescendantNodes().OfType<MarkdownParagraphSyntax>().ToArray();
            writer.WriteDefault(paragraphs[0]);
            writer.WriteDefault(paragraphs[1]);
            writer.WriteDefault(paragraphs[2]);
            writer.WriteInlines(document.DescendantNodes().OfType<MarkdownTableCellSyntax>().Last().Inlines);
            writer.WriteRawHtml("<i");
            writer.WriteAttributes(paragraphs[1]);
            writer.WriteRawHtml("></i>");
            writer.WriteBlocks(other.Blocks);
            return true;
        }
    }

    [Fact]
    public void NodeRenderersWriteACellInAnotherOne()
    {
        var tree = MarkdownSyntaxTree.ParseText("| [ x ](u) |\n|---|\n\n| <br> |\n|---|\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables });
        var html = MarkdownHtmlRenderer.ToHtml(tree, new MarkdownHtmlRendererOptions { NodeRenderers = [new CellInCellRenderer()] });

        // The text of a link that starts a cell is trimmed in this cell only: the second table, in a cell of the first one, writes the
        // link of the first one
        Assert.StartsWith("<table>\n<thead>\n<tr>\n<th>\n<table>\n<thead>\n<tr>\n<th><a href=\"u\"> x </a></th>\n", html, StringComparison.Ordinal);
    }

    // Writes the second table instead of the link of the first one, and this link instead of the HTML of the second table
    private sealed class CellInCellRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            if (node is not (MarkdownLinkSyntax or MarkdownRawHtmlSyntax))
            {
                return false;
            }

            var tables = node.FirstAncestorOrSelf<MarkdownDocumentSyntax>()!.Blocks.OfType<MarkdownTableSyntax>().ToArray();
            writer.WriteDefault(node is MarkdownLinkSyntax ? tables[1] : tables[0].DescendantNodes().OfType<MarkdownLinkSyntax>().First());
            return true;
        }
    }

    private sealed class CommentAfterParagraphRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            if (node is not MarkdownParagraphSyntax)
            {
                return false;
            }

            writer.WriteDefault(node);
            writer.WriteRawHtml("<!--x-->");
            return true;
        }
    }

    private sealed class DecliningRenderer : MarkdownHtmlNodeRenderer
    {
        public List<string> Offered { get; } = [];

        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            Offered.Add(node.GetType().Name["Markdown".Length..^"Syntax".Length]);
            return false;
        }
    }

    private sealed class DefaultRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            writer.WriteDefault(node);
            return true;
        }
    }

    private sealed class ParagraphRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            if (node is not MarkdownParagraphSyntax paragraph)
            {
                return false;
            }

            writer.EnsureNewLine();
            writer.WriteRawHtml("<div class=\"p\">");
            writer.WriteInlines(paragraph.Inlines);
            writer.WriteRawHtml("</div>\n");
            return true;
        }
    }

    // Writes "@name" at the end of a paragraph as a link to the user, with a name that needs escaping
    private sealed class MentionParagraphRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            if (node is not MarkdownParagraphSyntax paragraph)
            {
                return false;
            }

            var text = paragraph.GetPlainText().Trim();
            var at = text.IndexOf('@', StringComparison.Ordinal);
            writer.WriteRawHtml("<p");
            writer.WriteAttributes(paragraph, "text");
            writer.WriteRawHtml(">");
            writer.WriteText(text.AsSpan(0, at));
            writer.WriteRawHtml("<a href=\"");
            writer.WriteUrl("users/" + text[(at + 1)..] + "é");
            writer.WriteRawHtml("\">");
            writer.WriteText(text[at..] + "<>");
            writer.WriteRawHtml("</a></p>");
            writer.EnsureNewLine();
            return true;
        }
    }

    private sealed class RowRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            if (node is MarkdownTableSyntax table)
            {
                writer.WriteDefault(table.Rows[0]);
                return true;
            }

            return false;
        }
    }

    #region MarkdownInlineExtension_Mention
    // Reads @name, where the name is letters, digits and dashes, unless the @ follows a letter or a digit, as in an email address
    private sealed class MentionExtension(string name = "mention", string triggerCharacters = "@") : MarkdownInlineExtension(name, triggerCharacters)
    {
        public override bool TryParse(ref MarkdownInlineParseContext context)
        {
            if (char.IsLetterOrDigit(context.PreviousCharacter))
            {
                return false;
            }

            var length = 1;
            while (length < context.Text.Length && (char.IsAsciiLetterOrDigit(context.Text[length]) || context.Text[length] == '-'))
            {
                length++;
            }

            if (length == 1)
            {
                return false;
            }

            context.AddMarker(0, 1);
            context.AddText(1, length - 1);
            context.Complete(length);
            return true;
        }
    }

    // Writes the mentions as links to the page of the user
    private sealed class MentionRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            if (node is not MarkdownExtensionInlineSyntax { Name: "mention" } mention)
            {
                return false;
            }

            writer.WriteRawHtml("<a class=\"mention\" href=\"");
            writer.WriteUrl("/users/" + mention.Text);
            writer.WriteRawHtml("\">");
            writer.WriteText("@" + mention.Text);
            writer.WriteRawHtml("</a>");
            return true;
        }
    }
    #endregion

    #region MarkdownDelimiterExtension_Highlight
    // Writes the constructs of the delimiter extensions as <mark> elements
    private sealed class HighlightRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            if (node is not MarkdownExtensionInlineSyntax highlight || highlight.Markers is not [{ Text: ['%', ..] }, ..])
            {
                return false;
            }

            writer.WriteRawHtml("<mark>");
            writer.WriteInlines(highlight.Inlines);
            writer.WriteRawHtml("</mark>");
            return true;
        }
    }
    #endregion

    // {{content}}, whose content is inlines
    private sealed class SpanExtension() : MarkdownInlineExtension("span", "{")
    {
        public override bool TryParse(ref MarkdownInlineParseContext context)
        {
            var text = context.Text;
            if (!text.StartsWith("{{", StringComparison.Ordinal))
            {
                return false;
            }

            // The closing braces that balance the opening ones
            var depth = 0;
            for (var i = 0; i < text.Length - 1; i++)
            {
                if (text[i] == '{' && text[i + 1] == '{')
                {
                    depth++;
                    i++;
                }
                else if (text[i] == '}' && text[i + 1] == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        context.AddMarker(0, 2);
                        if (i > 2)
                        {
                            context.AddInlines(2, i - 2);
                        }

                        context.AddMarker(i, 2);
                        context.Complete(i + 2);
                        return true;
                    }

                    i++;
                }
            }

            return false;
        }
    }

    // A span from @ to the last character of the text, which is its closing marker
    private sealed class LastCharacterSpanExtension() : MarkdownInlineExtension("span", "@")
    {
        public override bool TryParse(ref MarkdownInlineParseContext context)
        {
            var length = context.Text.Length;
            if (length < 3)
            {
                return false;
            }

            context.AddMarker(0, 1);
            context.AddInlines(1, length - 2);
            context.AddMarker(length - 1, 1);
            context.Complete(length);
            return true;
        }
    }

    private sealed class SpanRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            if (node is not MarkdownExtensionInlineSyntax { Name: "span" } span)
            {
                return false;
            }

            writer.WriteRawHtml("<span>");
            writer.WriteInlines(span.Inlines);
            writer.WriteRawHtml("</span>");
            return true;
        }
    }

    // [[page]], whose text is the name of a page
    private sealed class WikiLinkExtension() : MarkdownInlineExtension("wiki", "[")
    {
        public override bool TryParse(ref MarkdownInlineParseContext context)
        {
            var text = context.Text;
            var end = text.IndexOf("]]", StringComparison.Ordinal);
            if (!text.StartsWith("[[", StringComparison.Ordinal) || end < 3)
            {
                return false;
            }

            context.AddMarker(0, 2);
            context.AddText(2, end - 2);
            context.AddMarker(end, 2);
            context.Complete(end + 2);
            return true;
        }
    }

    private delegate void ParseHandler(ref MarkdownInlineParseContext context);

    private delegate bool TryParseHandler(ref MarkdownInlineParseContext context);

    private sealed class ParseHandlerExtension(string name, string triggerCharacters, TryParseHandler handler) : MarkdownInlineExtension(name, triggerCharacters)
    {
        public override bool TryParse(ref MarkdownInlineParseContext context) => handler(ref context);
    }

    #region MarkdownFencedBlockExtension_Admonition
    // !!! kind, the blocks of the admonition, then !!!
    private sealed class AdmonitionExtension() : MarkdownFencedBlockExtension("admonition", "!", MarkdownFencedBlockContent.Blocks)
    {
        public override int TryOpen(ReadOnlySpan<char> line) => line.StartsWith("!!!", StringComparison.Ordinal) ? 3 : 0;

        public override int TryClose(ReadOnlySpan<char> line, ReadOnlySpan<char> openingFence) => line.StartsWith(openingFence, StringComparison.Ordinal) ? openingFence.Length : 0;
    }

    // Writes the admonitions as a <div> whose classes are the kind of the admonition
    private sealed class AdmonitionRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            if (node is not MarkdownExtensionBlockSyntax { Name: "admonition" } admonition)
            {
                return false;
            }

            writer.EnsureNewLine();
            writer.WriteRawHtml("<div");
            writer.WriteAttributes(admonition, "admonition " + admonition.Info.Replace("*", "", StringComparison.Ordinal));
            writer.WriteRawHtml(">\n");
            writer.WriteBlocks(admonition.Blocks);
            writer.EnsureNewLine();
            writer.WriteRawHtml("</div>\n");
            return true;
        }
    }
    #endregion

    // A fence of pilcrows, which a backslash cannot escape: the blocks are between two lines that start with three of them
    private sealed class PilcrowFenceExtension() : MarkdownFencedBlockExtension("pilcrow", "\u00B6", MarkdownFencedBlockContent.Blocks)
    {
        public override int TryOpen(ReadOnlySpan<char> line) => line.StartsWith("\u00B6\u00B6\u00B6", StringComparison.Ordinal) ? 3 : 0;

        public override int TryClose(ReadOnlySpan<char> line, ReadOnlySpan<char> openingFence) => line.StartsWith(openingFence, StringComparison.Ordinal) ? openingFence.Length : 0;
    }

    // %%% info, raw lines, then %%%
    private sealed class RawFenceExtension() : MarkdownFencedBlockExtension("raw", "%", MarkdownFencedBlockContent.RawLines)
    {
        public override int TryOpen(ReadOnlySpan<char> line) => line.StartsWith("%%%", StringComparison.Ordinal) ? 3 : 0;

        public override int TryClose(ReadOnlySpan<char> line, ReadOnlySpan<char> openingFence) => line.StartsWith(openingFence, StringComparison.Ordinal) ? openingFence.Length : 0;
    }

    #region MarkdownParagraphExtension_Transcript
    // The lines "Speaker: message" of a paragraph: the first run of them is a transcript, whose speakers are text and whose
    // messages are inlines
    private sealed class TranscriptExtension() : MarkdownParagraphExtension("transcript")
    {
        public override bool TryConvert(ref MarkdownParagraphConvertContext context)
        {
            var first = -1;
            var count = 0;
            for (var i = 0; i < context.LineCount; i++)
            {
                var line = context.GetLine(i);
                var colon = line.IndexOf(": ", StringComparison.Ordinal);
                var speaker = colon > 0 ? line[..colon] : [];
                if (speaker.IsEmpty || speaker.ContainsAnyExceptInRange('A', 'z') || speaker.ContainsAnyInRange('[', '`'))
                {
                    if (first >= 0)
                    {
                        break;
                    }

                    continue;
                }

                if (first < 0)
                {
                    first = i;
                }

                context.AddText(i, 0, colon);
                context.AddMarker(i, colon, 1);
                context.AddInlines(i, colon + 2, line.Length - colon - 2);
                count++;
            }

            // A transcript has two lines or more
            if (count < 2)
            {
                return false;
            }

            context.Complete(first, count);
            return true;
        }
    }

    // Writes a transcript as a <dl>: the speakers are the terms, and the messages the definitions
    private sealed class TranscriptRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            if (node is not MarkdownExtensionBlockSyntax { Name: "transcript" } transcript)
            {
                return false;
            }

            writer.EnsureNewLine();
            writer.WriteRawHtml("<dl class=\"transcript\">\n");
            var message = new List<SyntaxNodeOrToken>();
            foreach (var child in transcript.ChildNodesAndTokens())
            {
                if (child.IsToken && child.AsToken().RawKind == (int)SyntaxKind.ExtensionTextToken)
                {
                    WriteMessage(writer, message);
                    writer.WriteRawHtml("<dt>");
                    writer.WriteText(child.AsToken().Text);
                    writer.WriteRawHtml("</dt>");
                }
                else if (!(child.IsToken && child.AsToken().RawKind == (int)SyntaxKind.ExtensionMarkerToken))
                {
                    message.Add(child);
                }
            }

            WriteMessage(writer, message);
            writer.WriteRawHtml("</dl>\n");
            return true;
        }

        private static void WriteMessage(MarkdownHtmlWriter writer, List<SyntaxNodeOrToken> message)
        {
            if (message.Count > 0)
            {
                writer.WriteRawHtml("<dd>");
                writer.WriteInlines(message);
                writer.WriteRawHtml("</dd>\n");
                message.Clear();
            }
        }
    }
    #endregion

    #region MarkdownSyntaxExtension_Glossary
    // %%% glossary, then lines "Term: definition": the definitions are recorded in the state of the document
    private sealed class GlossaryExtension() : MarkdownFencedBlockExtension("glossary", "%", MarkdownFencedBlockContent.RawLines)
    {
        public override object? CreateState() => new Dictionary<string, string>(StringComparer.Ordinal);

        public override int TryOpen(ReadOnlySpan<char> line) => line.StartsWith("%%% glossary", StringComparison.Ordinal) ? 3 : 0;

        public override int TryClose(ReadOnlySpan<char> line, ReadOnlySpan<char> openingFence) => line.StartsWith("%%%", StringComparison.Ordinal) ? 3 : 0;

        public override void OnClosed(ref MarkdownFencedBlockContext context)
        {
            var definitions = (Dictionary<string, string>)context.State!;
            for (var i = 0; i < context.LineCount; i++)
            {
                var line = context.GetLine(i);
                if (line.IndexOf(": ", StringComparison.Ordinal) is > 0 and var colon)
                {
                    definitions[line[..colon].ToString()] = line[(colon + 2)..].ToString();
                }
            }
        }
    }

    // [Term], when the glossary defines the term: other brackets are read as usual, such as the ones of a link
    private sealed class GlossaryTermExtension(GlossaryExtension glossary) : MarkdownInlineExtension("glossary-term", "[")
    {
        public override bool TryParse(ref MarkdownInlineParseContext context)
        {
            var end = context.Text.IndexOf(']');
            var definitions = (Dictionary<string, string>)context.GetState(glossary)!;
            if (end < 2 || (end + 1 < context.Text.Length && context.Text[end + 1] is '(' or '[') || !definitions.ContainsKey(context.Text[1..end].ToString()))
            {
                return false;
            }

            context.AddMarker(0, 1);
            context.AddText(1, end - 1);
            context.AddMarker(end, 1);
            context.Complete(end + 1);
            return true;
        }
    }

    // Writes the terms as <abbr> elements, and nothing for the glossary
    private sealed class GlossaryRenderer : MarkdownHtmlNodeRenderer
    {
        public override bool TryWrite(MarkdownSyntaxNode node, MarkdownHtmlWriter writer)
        {
            switch (node)
            {
                case MarkdownExtensionBlockSyntax { Name: "glossary" }:
                    return true;

                case MarkdownExtensionInlineSyntax { Name: "glossary-term" } term:
                    var glossary = term.SyntaxTree!.GetRoot().DescendantNodes().OfType<MarkdownExtensionBlockSyntax>().Where(block => block.Name == "glossary");
                    var definition = glossary.SelectMany(block => block.Content.Split('\n')).FirstOrDefault(line => line.StartsWith(term.Text + ": ", StringComparison.Ordinal));
                    writer.WriteRawHtml("<abbr title=\"");
                    writer.WriteAttributeValue(definition is null ? "" : definition[(term.Text.Length + 2)..]);
                    writer.WriteRawHtml("\">");
                    writer.WriteText(term.Text);
                    writer.WriteRawHtml("</abbr>");
                    return true;

                default:
                    return false;
            }
        }
    }
    #endregion

    // Counts the states it creates, and the paragraphs it is offered, through its state
    private sealed class CountingStateExtension() : MarkdownParagraphExtension("counting")
    {
        public int StateCount { get; private set; }

        public int ParagraphCount { get; private set; }

        public override object? CreateState()
        {
            StateCount++;
            return new object();
        }

        public override bool TryConvert(ref MarkdownParagraphConvertContext context)
        {
            Assert.NotNull(context.State);
            ParagraphCount++;
            return false;
        }
    }

    private delegate void ConvertHandler(ref MarkdownParagraphConvertContext context);

    private delegate bool TryConvertHandler(ref MarkdownParagraphConvertContext context);

    private sealed class ConvertHandlerExtension(TryConvertHandler handler) : MarkdownParagraphExtension("convert")
    {
        public override bool TryConvert(ref MarkdownParagraphConvertContext context) => handler(ref context);
    }

    [Theory]
    [InlineData(MarkdownExtensions.None)]
    [InlineData(MarkdownExtensions.GitHubFlavored)]
    [InlineData(MarkdownExtensions.Advanced)]
    [InlineData(MarkdownExtensions.Advanced | MarkdownExtensions.Emoji | MarkdownExtensions.SmartyPants | MarkdownExtensions.MediaLinks | MarkdownExtensions.HardLineBreaks | MarkdownExtensions.TagFilter | MarkdownExtensions.YamlFrontMatter)]
    public void FastRenderers_WriteTheSameHtmlAcrossFeaturesAndOptions(MarkdownExtensions extensions)
    {
        var markdown = """
            ---
            title: Sample
            ---

            # Heading One & <tag>

            ## Heading One

            Paragraph with *em*, **strong**, ~~del~~, `code <x> & "y"`, &amp; &#x2603; :smile: "quotes" -- --- ...
            Line two with hard break\
            and [inline link](/rel/path "line1
            line2") and [ref][def] and [Heading One] and https://example.com/a?b=1&c=2

            [def]: <https://example.org/foo%20bar> "ref &quot;title&quot;"

            > [!NOTE]
            > Alert body with **bold** and `inline`.

            - [x] Task one
            - [ ] Task two

              Loose paragraph inside list

            1. Ordered one
            2. Ordered two

            a. Alpha item

            ```csharp
            var html = "<p class=\"x\">a & b</p>";
            ```

            ```mermaid
            graph TD
              A --> B
            ```

            | Col A | Col B | Col C |
            | :--- | :---: | ---: |
            | a \| b | [link](https://example.com) | `x` |
            | 1 | 2 |

            Term
            : Definition paragraph

            :::note
            Container text
            :::

            ^^^
            Figure content
            ^^^ Caption

            ^^ Footer line

            ""Citation"" and ~sub~ ^sup^ ++ins++ ==mark== $x + y$

            ![](video.mp4)
            """;

        var parseOptions = new MarkdownParseOptions { Extensions = extensions };
        var tree = MarkdownSyntaxTree.ParseText(markdown, parseOptions);

        MarkdownHtmlRendererOptions[] rendererOptionSets =
        [
            MarkdownHtmlRendererOptions.Default,
            new()
            {
                BaseUrl = new Uri("https://docs.example.com/base/"),
                LinkRewriter = static url => url + "?v=1",
                LinkRel = "noopener",
                IdPrefix = "doc-",
                EscapeNonAsciiUrlCharacters = false,
            },
            new()
            {
                AllowedUrlSchemes = ["https", "mailto"],
                LinkRel = "nofollow",
            },
        ];

        foreach (var rendererOptions in rendererOptionSets)
        {
            var expected = AllHtmlRenderers.ToHtmlWithNodeRenderer(tree, rendererOptions);
            var greenFirst = MarkdownHtmlRenderer.ToHtml(tree, rendererOptions);
            var greenCached = MarkdownHtmlRenderer.ToHtml(tree, rendererOptions);
            var direct = MarkdownConverter.ToHtml(markdown, parseOptions, rendererOptions);

            Assert.Equal(expected, greenFirst);
            Assert.Equal(expected, greenCached);
            Assert.Equal(expected, direct);
        }
    }

    [Theory]
    [InlineData("Paragraph {#id .cls}\n", MarkdownExtensions.GenericAttributes)]
    [InlineData("Text[^1]\n\n[^1]: Footnote body\n", MarkdownExtensions.Footnotes)]
    [InlineData("*[HTML]: HyperText Markup Language\n\nHTML\n", MarkdownExtensions.Abbreviations)]
    [InlineData("+---+---+\n| a | b |\n+===+===+\n| 1 | 2 |\n+---+---+\n", MarkdownExtensions.GridTables)]
    [InlineData("$$x^2$$\n", MarkdownExtensions.Mathematics)]
    [InlineData("| a |\n| - |\n| 1 |\n", MarkdownExtensions.Bootstrap | MarkdownExtensions.PipeTables)]
    [InlineData("Hello\n", MarkdownExtensions.Globalization)]
    public void FastRenderers_ConstructsThatTheDirectRendererDoesNotWriteMatch(string markdown, MarkdownExtensions extensions)
    {
        var parseOptions = new MarkdownParseOptions { Extensions = extensions };
        var tree = MarkdownSyntaxTree.ParseText(markdown, parseOptions);

        MarkdownHtmlRendererOptions[] optionSets =
        [
            MarkdownHtmlRendererOptions.Default,
            new() { MathRendering = MarkdownMathRendering.MathML },
            new() { PragmaLines = true },
        ];

        foreach (var rendererOptions in optionSets)
        {
            var expected = AllHtmlRenderers.ToHtmlWithNodeRenderer(tree, rendererOptions);
            var fromTree = MarkdownHtmlRenderer.ToHtml(tree, rendererOptions);
            var fromConverter = MarkdownConverter.ToHtml(markdown, parseOptions, rendererOptions);

            Assert.Equal(expected, fromTree);
            Assert.Equal(expected, fromConverter);
        }
    }

    [Fact]
    public void GreenRenderer_ConcurrentRendersOnSharedTreeProduceIdenticalHtml()
    {
        var markdown = string.Join("\n\n", Enumerable.Range(1, 30).Select(i => $"## Section {i % 5}\n\nLink to [Section {i % 5}] and [ref-{i}].\n\n[ref-{i}]: https://example.com/{i} \"Title {i}\""));
        var parseOptions = new MarkdownParseOptions { Extensions = MarkdownExtensions.Advanced };
        var tree = MarkdownSyntaxTree.ParseText(markdown, parseOptions);
        var expected = AllHtmlRenderers.ToHtmlWithNodeRenderer(tree, options: null);

        var results = new string[16];
        Parallel.For(0, results.Length, i =>
        {
            results[i] = MarkdownHtmlRenderer.ToHtml(tree);
        });

        foreach (var result in results)
        {
            Assert.Equal(expected, result);
        }
    }

    [Theory]
    [InlineData("| a |\n|---|\n| [a](x\\|y \"t\\|u\") |\n", "<a href=\"x%7Cy\" title=\"t|u\">a</a>")]
    [InlineData("| a |\n|---|\n| ![a](x\\|y \"t\\|u\") |\n", "<img src=\"x%7Cy\" alt=\"a\" title=\"t|u\" />")]
    public void FastRenderers_TableCellLinkAndImageWithEscapedPipesInDestinationAndTitle(string markdown, string expectedFragment)
    {
        foreach (var parseOptions in new[] { MarkdownParseOptions.GitHubFlavored, new MarkdownParseOptions { Extensions = MarkdownExtensions.Advanced } })
        {
            var tree = MarkdownSyntaxTree.ParseText(markdown, parseOptions);
            var expected = AllHtmlRenderers.ToHtmlWithNodeRenderer(tree, options: null);
            var green = MarkdownHtmlRenderer.ToHtml(tree);
            var direct = MarkdownConverter.ToHtml(markdown, parseOptions);

            Assert.Contains(expectedFragment, expected, StringComparison.Ordinal);
            Assert.Equal(expected, green);
            Assert.Equal(expected, direct);
        }
    }

    [Theory]
    [InlineData("a | b\n--- | ---\n[ a ](x) b [ a ](y) c | d\n", "<a href=\"y\"> a </a>")]
    [InlineData("a | b\n--- | ---\n[ a *b* a ](x) | d\n", "<a href=\"x\">a <em>b</em> a</a>")]
    [InlineData("a | b\n--- | ---\n[ a ](x) b [ a ](y) | d\n", "<a href=\"x\">a </a> b <a href=\"y\"> a</a>")]
    [InlineData(" | a | b | c | \n | --- | --- | --- | \n | 1 | 2 | 3 | \n", "<table>")]
    public void FastRenderers_PipeTableWithRepeatedShortTokensWritesTheSameHtml(string markdown, string expectedFragment)
    {
        var parseOptions = new MarkdownParseOptions
        {
            Extensions = MarkdownExtensions.PipeTables,
            PipeTableOptions = new MarkdownPipeTableOptions { InferColumnWidthsFromSeparator = true },
        };
        var tree = MarkdownSyntaxTree.ParseText(markdown, parseOptions);
        var expected = AllHtmlRenderers.ToHtmlWithNodeRenderer(tree, options: null);
        var green = MarkdownHtmlRenderer.ToHtml(tree);
        var direct = MarkdownConverter.ToHtml(markdown, parseOptions);

        Assert.Contains(expectedFragment, expected, StringComparison.Ordinal);
        Assert.Equal(expected, green);
        Assert.Equal(expected, direct);
    }

    [Fact]
    public void FastRenderers_HeadingAutoLinkWithRepeatedTokensAndEditedDuplicateHeadingWritesTheSameHtml()
    {
        var parseOptions = new MarkdownParseOptions
        {
            Extensions = MarkdownExtensions.AutoIdentifiers,
            AutoIdentifierOptions = MarkdownAutoIdentifierOptions.AutoLink,
        };
        var markdown = "# [ a ](x) [ a ](y)\n\nSee [[ a ](x) [ a ](y)].\n";
        var tree = MarkdownSyntaxTree.ParseText(markdown, parseOptions);
        var expected = AllHtmlRenderers.ToHtmlWithNodeRenderer(tree, options: null);
        Assert.Equal(expected, MarkdownHtmlRenderer.ToHtml(tree));
        Assert.Equal(expected, MarkdownConverter.ToHtml(markdown, parseOptions));

        var headingTree = MarkdownSyntaxTree.ParseText("# Section\n\nLink to [Section].\n", parseOptions);
        var root = headingTree.GetRoot();
        var heading = root.ChildNodes().OfType<MarkdownHeadingSyntax>().First();
        var editedRoot = root.InsertNodesAfter(heading, [heading]);
        var editedTree = (MarkdownSyntaxTree)headingTree.WithRoot(editedRoot);
        var editedExpected = AllHtmlRenderers.ToHtmlWithNodeRenderer(editedTree, options: null);
        var editedGreen = MarkdownHtmlRenderer.ToHtml(editedTree);

        Assert.Contains("id=\"section\"", editedExpected, StringComparison.Ordinal);
        Assert.Contains("id=\"section-1\"", editedExpected, StringComparison.Ordinal);
        Assert.Equal(editedExpected, editedGreen);
    }

    [Theory]
    [InlineData(MarkdownExtensions.Tables)]
    [InlineData(MarkdownExtensions.PipeTables)]
    public void TableRows_ExcludesHeaderAndDelimiterAfterInsertBeforeHeader(MarkdownExtensions extensions)
    {
        var options = new MarkdownParseOptions { Extensions = extensions };
        var tree = MarkdownSyntaxTree.ParseText("| a |\n|---|\n| b |\n", options);
        var root = tree.GetRoot();
        var table = root.ChildNodes().OfType<MarkdownTableSyntax>().First();
        var editedRoot = root.InsertNodesBefore(table.HeaderRow!, [table.Rows[0]]);
        var editedTable = editedRoot.ChildNodes().OfType<MarkdownTableSyntax>().First();

        Assert.HasCount(2, editedTable.Rows);
        Assert.All(editedTable.Rows, row =>
        {
            Assert.False(row.IsHeader);
            Assert.False(row.IsDelimiter);
        });

        if (extensions == MarkdownExtensions.PipeTables)
        {
            var editedTree = (MarkdownSyntaxTree)tree.WithRoot(editedRoot);
            Assert.Equal(AllHtmlRenderers.ToHtmlWithNodeRenderer(editedTree, options: null), AllHtmlRenderers.ToHtml(editedTree));
        }
    }

    [Fact]
    public void RemoveNode_LeavesSingleTokenWithEquivalentShapeToParsedTree()
    {
        var root = MarkdownSyntaxTree.ParseText("b</a>?>").GetRoot();
        var html = root.DescendantNodes().OfType<MarkdownRawHtmlSyntax>().First();
        var edited = root.RemoveNode(html, SyntaxRemoveOptions.KeepNoTrivia)!;

        Assert.Equal("b", edited.ToFullString());
        Assert.True(edited.IsEquivalentTo(MarkdownSyntaxTree.ParseText("b").GetRoot()));
    }

    [Fact]
    public void FastRenderers_MergedUpstreamEdgeCasesWriteTheSameHtml()
    {
        (string Markdown, MarkdownParseOptions Parse, MarkdownHtmlRendererOptions Render)[] cases =
        [
            ("[a]: /" + new string('u', 99_990) + "\n\n[a] [*x*][a] ![*y*][a] [a][] [a]\n", MarkdownParseOptions.Default, MarkdownHtmlRendererOptions.Default),
            ("a | b\n--- | ---\n[ x ][a] | y\n\n[a]: /" + new string('u', 100_010) + "\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.PipeTables }, MarkdownHtmlRendererOptions.Default),
            ("- <pre>\n\ta\n  </pre>\n", MarkdownParseOptions.GitHubFlavored, MarkdownHtmlRendererOptions.Default),
            ("<div>\n<script", MarkdownParseOptions.GitHubFlavored, MarkdownHtmlRendererOptions.Default),
            ("![a \"onerror=alert(1) x\" b](u)\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.SmartyPants }, new MarkdownHtmlRendererOptions
            {
                SmartyPants = new Dictionary<MarkdownSmartyPant, string>
                {
                    [MarkdownSmartyPant.LeftDoubleQuote] = "<q>\"&laquo;",
                    [MarkdownSmartyPant.RightDoubleQuote] = "\"</q>",
                },
            }),
            ("- | a |\n  |---|\n- b\n", MarkdownParseOptions.GitHubFlavored, MarkdownHtmlRendererOptions.Default),
            ("- term\n  : def1\n\n  def2\n- item2\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.DefinitionLists }, MarkdownHtmlRendererOptions.Default),
            ("> [!NOTE]\n> - a\n>\n> - b\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.Alerts }, MarkdownHtmlRendererOptions.Default),
            ("| a |\n|---|\n| $x \\| y$ ![alt $a \\| b$](u) |\n", new MarkdownParseOptions { Extensions = MarkdownExtensions.Tables | MarkdownExtensions.Mathematics }, MarkdownHtmlRendererOptions.Default),
        ];

        foreach (var (markdown, parseOptions, rendererOptions) in cases)
        {
            var tree = MarkdownSyntaxTree.ParseText(markdown, parseOptions);
            var expected = AllHtmlRenderers.ToHtmlWithNodeRenderer(tree, rendererOptions);

            Assert.Equal(expected, MarkdownHtmlRenderer.ToHtml(tree, rendererOptions));
            Assert.Equal(expected, MarkdownConverter.ToHtml(markdown, parseOptions, rendererOptions));
        }
    }

    [Theory]
    [InlineData("*", "*")]
    [InlineData("![", "](u)")]
    [InlineData("[", "](u)")]
    public void FastRenderers_DeeplyNestedDocumentFitsInOneMegabyteStack(string openInline, string closeInline)
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Advanced, MaximumNestingDepth = 256 };
        var text = Repeat("> - ", 128) + Repeat(openInline, 255) + "x" + Repeat(closeInline, 255) + "\n";

        Exception? exception = null;
        string? greenHtml = null;
        string? directHtml = null;
        var thread = new Thread(() =>
        {
            try
            {
                var tree = MarkdownSyntaxTree.ParseText(text, options);
                greenHtml = MarkdownHtmlRenderer.ToHtml(tree);
                directHtml = MarkdownConverter.ToHtml(text, options);
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        }, maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();

        if (exception is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(exception);
        }

        Assert.NotNull(greenHtml);
        Assert.Equal(greenHtml, directHtml);
    }

    [Theory]
    [InlineData("# A {#x .k title=v}\n", "<h1 id=\"x\" class=\"k\" title=\"v\">A</h1>\n")]
    [InlineData("{.k}\n\n- a\n", "<ul class=\"k\">\n<li>a</li>\n</ul>\n")]
    [InlineData("*[HTML]: Hyper\n\nHTML\n", "<p><abbr title=\"Hyper\">HTML</abbr></p>\n")]
    public void GreenRendererWritesTheExtensions(string text, string expected)
    {
        Assert.Equal(expected, AllHtmlRenderers.ToHtml(text, new() { Extensions = MarkdownExtensions.Advanced }));
    }

    [Fact]
    public void GreenRendererWritesTheAttributesOfBootstrapAndOfTheDirectionOfTheText()
    {
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Advanced | MarkdownExtensions.Bootstrap | MarkdownExtensions.Globalization };
        Assert.Equal("<div class=\"markdown-alert markdown-alert-note alert alert-primary\" role=\"alert\" dir=\"rtl\">", AllHtmlRenderers.ToHtml("> [!NOTE]\n> \u05D0\n", options).Split('\n')[0]);
    }

    [Fact]
    public void GreenRendererWritesThePragmaLines()
    {
        var html = AllHtmlRenderers.ToHtml("[a]: b\nc\n\nd\n==\n\n# {#e}\n", new() { Extensions = MarkdownExtensions.GenericAttributes }, new() { PragmaLines = true });
        Assert.Equal("<p id=\"pragma-line-0\">c</p>\n<h1 id=\"pragma-line-4\">d</h1>\n<a id=\"pragma-line-6\"></a>\n<h1 id=\"e\"></h1>\n", html);
    }

    [Fact]
    public void GreenRendererWritesTheGridTables()
    {
        var html = AllHtmlRenderers.ToHtml("# a\n\n+-----+\n| # a |\n+-----+\n| [^1]|\n+-----+\n\n[^1]: b\n", new() { Extensions = MarkdownExtensions.Advanced });
        Assert.Contains("<td><h1 id=\"a-1\">a</h1>\n</td>", html, StringComparison.Ordinal);
        Assert.Contains("<td><a id=\"fnref:1\" href=\"#fn:1\" class=\"footnote-ref\"><sup>1</sup></a></td>", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(MarkdownMathRendering.MathML)]
    [InlineData(MarkdownMathRendering.MathMLStrict)]
    public void GreenRendererWritesMathML(MarkdownMathRendering rendering)
    {
        var html = AllHtmlRenderers.ToHtml("$x$\n\n$$\ny\n$$\n", new() { Extensions = MarkdownExtensions.Advanced }, new() { MathRendering = rendering });
        Assert.Equal("<p><math class=\"math\"><mi>x</mi></math></p>\n<math class=\"math\" display=\"block\"><mi>y</mi></math>\n", html);
    }

    [Fact]
    public void ThreadsThatRenderTheSameTreeWriteTheSameHtml()
    {
        var text = Repeat("# a {.b}\n\n+-----+\n| # a |\n+-----+\n| [^1]|\n+-----+\n\n", 20) + "[^1]: b\n";
        var options = new MarkdownParseOptions { Extensions = MarkdownExtensions.Advanced };
        var expected = MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText(text, options));
        for (var i = 0; i < 20; i++)
        {
            var tree = MarkdownSyntaxTree.ParseText(text, options);
            Parallel.For(0, 4, _ => Assert.Equal(expected, MarkdownHtmlRenderer.ToHtml(tree)));
        }
    }

    [Fact]
    public void TheIdentifierOfAHeadingWithALongRunOfMarksIsLinear()
    {
        Assert.True(ThreadCpuStopwatch.IsLinear(Measure, 25_000, TimeSpan.FromMilliseconds(100), out var message), message);

        static TimeSpan Measure(int count)
        {
            // The marks are in the opposite of the canonical order
            var text = "a" + string.Concat(Enumerable.Repeat("\u0301\u0327", count / 2));
            var stopwatch = ThreadCpuStopwatch.StartNew();
            var html = MarkdownHtmlRenderer.ToHtml(MarkdownSyntaxTree.ParseText("# " + text, new MarkdownParseOptions { Extensions = MarkdownExtensions.AutoIdentifiers }));
            var elapsed = stopwatch.Elapsed;
            Assert.StartsWith("<h1 id=\"a\">", html, StringComparison.Ordinal);
            return elapsed;
        }
    }
}
