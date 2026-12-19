using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Formatting;

namespace Meziantou.Framework.WebPlatform.Tests.Formatting;

public sealed class HtmlMinifyFormatterTests
{
    private static string Minify(string html, HtmlMinifyFormatter? formatter = null, HtmlParserOptions? options = null)
        => HtmlDocumentParser.ParseDocument(html, options).ToHtml(formatter ?? new HtmlMinifyFormatter());

    [Theory]
    // Attribute quotes
    [InlineData("<!DOCTYPE html><html><head><title>a</title></head><body><div class='test'></div></body></html>", "<!DOCTYPE html><title>a</title><div class=test></div>")]
    [InlineData("<!DOCTYPE html><title>a</title><div class=\"test/\"></div>", "<!DOCTYPE html><title>a</title><div class=test/ ></div>")]
    [InlineData("<a href='/' a='b'></a>", "<a href=/ a=b></a>")]
    [InlineData("<div class=\"=\"></div>", "<div class=\"=\"></div>")]
    [InlineData("<div class=\"`\"></div>", "<div class=\"`\"></div>")]
    [InlineData("<div class=\"<\"></div>", "<div class=\"&lt;\"></div>")]
    [InlineData("<div class=\">\"></div>", "<div class=\"&gt;\"></div>")]
    [InlineData("<div title=\"</style><img src=x>\">a > b</div>", "<div title=\"&lt;/style&gt;&lt;img src=x&gt;\">a > b</div>")]
    [InlineData("<div class=\"'\"></div>", "<div class=\"'\"></div>")]
    [InlineData("<div class=\"&quot;\"></div>", "<div class='\"'></div>")]
    [InlineData("<div a=\"b\" b=\"&quot;1\" c=\"&quot;'\"></div>", "<div a=b b='\"1' c=\"&quot;'\"></div>")]
    [InlineData("<div class=\"test test\"></div>", "<div class=\"test test\"></div>")]
    [InlineData("<div class=\"  a \n  b \"></div>", "<div class=\"a b\"></div>")]
    [InlineData("<script defer src='test'></script>", "<script defer src=test></script>")]
    [InlineData("<a href='?a=1&b=2&amp;c=3&#=4'>x</a>", "<a href=\"?a=1&amp;b=2&amp;c=3&amp;#=4\">x</a>")]
    [InlineData("<div><input type=text /></div>", "<div><input type=text></div>")]
    // Whitespace
    [InlineData("<div>   <i> test </i><i>test</i>  </div>", "<div><i>test </i><i>test</i></div>")]
    [InlineData("<div><i>a</i><i> b </i> </div>", "<div><i>a</i><i> b</i></div>")]
    [InlineData("<i>a </i> <i> b</i>", "<i>a </i><i>b</i>")]
    [InlineData("<span>a </span> <span> <span> b</span></span>", "<span>a </span><span><span>b</span></span>")]
    [InlineData("<span>a &nbsp; &nbsp; </span>b", "<span>a \U000000A0 \U000000A0 </span>b")]
    [InlineData("<p>a <strong>b</strong></p>", "<p>a <strong>b</strong>")]
    [InlineData("<p>a <a>b</a> <strong>c</strong></p>", "<p>a <a>b</a> <strong>c</strong>")]
    [InlineData("<p>a <a>b</a>\t<strong>c</strong></p>", "<p>a <a>b</a> <strong>c</strong>")]
    [InlineData("<p>a\n\n  b</p>", "<p>a b")]
    [InlineData("<head></head> <header><a><p class=site-title>Meziantou's blog</p></a></header> ", "<header><a><p class=site-title>Meziantou's blog</p></a></header>")]
    [InlineData("<p>a</p> <p>b</p>", "<p>a<p>b")]
    [InlineData("<head><title>a</title> \n <link rel=apple-touch-icon sizes=180x180 href=test></head>", "<title>a</title><link rel=apple-touch-icon sizes=180x180 href=test>")]
    [InlineData("<title>  a   b </title>", "<title>a b</title>")]
    [InlineData("<footer>a </footer>", "<footer>a</footer>")]
    [InlineData("<footer>a </footer><script>a</script>", "<footer>a</footer><script>a</script>")]
    [InlineData("<p>a <button>b</button> c</p>", "<p>a <button>b</button> c")]
    [InlineData("<p>a <img src=x> b</p>", "<p>a <img src=x> b")]
    [InlineData("<p>a <br> b</p>", "<p>a<br>b")]
    [InlineData("<p>a <span hidden> b </span> c</p>", "<p>a <span hidden> b </span>c")]
    [InlineData("<p>a <q>b</q> c</p>", "<p>a <q>b</q> c")]
    [InlineData("<p>a <script>x</script> b</p>", "<p>a <script>x</script>b")]
    // Preformatted text
    [InlineData("<pre>a\n b</pre>", "<pre>a\n b</pre>")]
    [InlineData("<pre>a \n b </pre>", "<pre>a\n b</pre>")]
    [InlineData("<pre>a\n <span>b</span> <span>c</span></pre>", "<pre>a\n <span>b</span> <span>c</span></pre>")]
    [InlineData("<pre><span>a </span>b </pre>", "<pre><span>a </span>b</pre>")]
    [InlineData("<pre><code>a \nb \n</code></pre>", "<pre><code>a\nb\n</code></pre>")]
    [InlineData("<p>a <span style='white-space:pre'>  b  </span> c</p>", "<p>a <span style=white-space:pre>  b  </span> c")]
    [InlineData("<textarea> a  \n b </textarea>", "<textarea> a  \n b </textarea>")]
    [InlineData("<style>pre{white-space:normal;}</style><pre>a\n b</pre>", "<style>pre{white-space:normal;}</style><pre>a b</pre>")]
    // CSS
    [InlineData("<style>a{content:\", \"}</style>", "<style>a{content:\", \"}</style>")]
    [InlineData("<style>li { display: inline; } li::after { content: ', '; }</style><ul><li>a</li> <li>b</li></ul>", "<style>li { display: inline; } li::after { content: ', '; }</style><ul><li>a<li>b</ul>")]
    [InlineData("<style>li { display: inline; }</style><ul><li>a</li> <li>b</li></ul>", "<style>li { display: inline; }</style><ul><li>a</li> <li>b</ul>")]
    [InlineData("<style>@media print { li { display: inline; } }</style><ul><li>a</li> <li>b</li></ul>", "<style>@media print { li { display: inline; } }</style><ul><li>a</li> <li>b</ul>")]
    [InlineData("<style>div{ display:inline-block } ul{ display:inline } li { display:inline }</style><div><i></i> <ul style='display:inline'><li style=display:inline>a</li> </ul>", "<style>div{ display:inline-block } ul{ display:inline } li { display:inline }</style><div><i></i><ul style=display:inline><li style=display:inline>a</ul></div>")]
    // Optional tags
    [InlineData("<img />", "<img>")]
    [InlineData("<ul><li></li><li></li></ul>", "<ul><li><li></ul>")]
    [InlineData("<a><p>test</p><p>test</p></a>", "<a><p>test<p>test</p></a>")]
    [InlineData("<my-element><p>test</p></my-element>", "<my-element><p>test</p></my-element>")]
    [InlineData("<div><p>a</p><search></search></div>", "<div><p>a<search></search></div>")]
    [InlineData("<dl><dt>a</dt><dd>b</dd><dt>c</dt><dd>d</dd></dl>", "<dl><dt>a<dd>b<dt>c<dd>d</dl>")]
    [InlineData("<table><caption>c</caption><colgroup><col></colgroup><thead><tr><th>a</th></tr></thead><tbody><tr><td>b</td><td>c</td></tr></tbody></table>", "<table><caption>c<col><thead><tr><th>a<tbody><tr><td>b<td>c</table>")]
    [InlineData("<table><tbody><tr><td>a</td></tr></tbody><tbody><tr><td>b</td></tr></tbody></table>", "<table><tr><td>a<tbody><tr><td>b</table>")]
    [InlineData("<select><optgroup label=a><option>a</option><option>b</option></optgroup></select>", "<select><optgroup label=a><option>a<option>b</select>")]
    [InlineData("<ruby>a<rt>b</rt><rp>c</rp></ruby>", "<ruby>a<rt>b<rp>c</ruby>")]
    [InlineData("<body class=a><p>x</p>", "<body class=a><p>x")]
    [InlineData("<body><script>a</script>", "<body><script>a</script>")]
    [InlineData("<body><noscript>a</noscript>", "<body><noscript>a</noscript>")]
    [InlineData("<head><meta charset=utf-8></head>", "<meta charset=utf-8>")]
    [InlineData("<template><p>a  b</p></template>", "<template><p>a b</template>")]
    // Escaping
    [InlineData("&nbsp; &amp; &amp &quot; &Agrave;&agrave &agrave", "\U000000A0 & & \" Àà à")]
    [InlineData("a &lt; b &gt; c &amp;copy; &amp;#1; d&amp;", "a &lt; b > c &amp;copy; &amp;#1; d&amp;")]
    [InlineData("<svg><use xlink:href=#a /></svg>", "<svg><use xlink:href=#a></use></svg>")]
    [InlineData("<p a =b c=\"\" =d>", "<p a=b c=\"\" =d>")]
    // Comments
    [InlineData("<p>a<!--c-->b</p>", "<p>ab")]
    public void Minify_Default(string html, string expected)
    {
        Assert.Equal(expected, Minify(html));
    }

    // The hidden elements do not walk all their ancestors to know whether they are in the head
    [Fact(DisableParallelization = true)]
    public void Minify_DeeplyNestedHiddenElements_InLinearTime()
    {
        const int Depth = 200_000;
        var html = "<!DOCTYPE html><title>t</title><body>" + string.Concat(Enumerable.Repeat("<div hidden> a ", Depth));
        var minified = CpuTimeBudget.Run("Minifying deeply nested hidden elements", TimeSpan.FromSeconds(30), () => Minify(html));
        Assert.StartsWith("<!DOCTYPE html><title>t</title><div hidden> a <div hidden> a ", minified, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<script>a</script>", "<script>a</script>")]
    [InlineData("<script type=''>a</script>", "<script>a</script>")]
    [InlineData("<script type=text/javascript>a</script>", "<script>a</script>")]
    [InlineData("<script type=' Application/ECMAScript '>a</script>", "<script>a</script>")]
    [InlineData("<script type=module>a</script>", "<script type=module>a</script>")]
    [InlineData("<script type=importmap>{}</script>", "<script type=importmap>{}</script>")]
    [InlineData("<script type=text/javascript language=vbscript>a</script>", "<script type=text/javascript language=vbscript>a</script>")]
    public void Minify_ScriptType(string html, string expected)
    {
        Assert.Equal(expected, Minify(html));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Minify_AttributeValueEscapedLikeSerialization(bool removeAttributeQuotes)
    {
        var document = HtmlDocumentParser.ParseDocument("<div title=\"</style><b>c\"></div>");
        var div = document.QuerySelector("div")!;
        var expected = div.OuterHtml;

        Assert.Equal("<div title=\"&lt;/style&gt;&lt;b&gt;c\"></div>", expected);
        Assert.Equal(expected, div.ToHtml(new HtmlMinifyFormatter { RemoveAttributeQuotes = removeAttributeQuotes }));
    }

    [Fact]
    public void Minify_KeepComments()
    {
        Assert.Equal("<p>a<!--c-->b", Minify("<p>a<!--c-->b</p>", new HtmlMinifyFormatter { RemoveComments = false }));
        Assert.Equal("<!--c--><p>a", Minify("<!--c--><html><p>a</p>", new HtmlMinifyFormatter { RemoveComments = false }));
        Assert.Equal("<p>a</p><!--c--><p>b", Minify("<p>a</p><!--c--><p>b</p>", new HtmlMinifyFormatter { RemoveComments = false }));
        Assert.Equal("<html><!--c--><p>a", Minify("<html><!--c--><p>a</p>", new HtmlMinifyFormatter { RemoveComments = false }));
    }

    [Fact]
    public void Minify_KeepWhitespace()
    {
        var formatter = new HtmlMinifyFormatter { CollapseWhitespace = false };
        Assert.Equal("<p class=\" a  b\"> a \n b </p>\n", Minify("<p class=' a  b'> a \n b </p>\n", formatter));
        Assert.Equal("<pre>a\n b</pre>", Minify("<pre>a \n b </pre>", formatter));
    }

    [Fact]
    public void Minify_KeepTrailingWhitespaceInPreformattedText()
    {
        Assert.Equal("<pre>a \n b </pre>", Minify("<pre>a \n b </pre>", new HtmlMinifyFormatter { TrimTrailingWhitespaceInPreformattedText = false }));
    }

    [Fact]
    public void Minify_KeepOptionalTags()
    {
        var formatter = new HtmlMinifyFormatter { OmitOptionalTags = false };
        Assert.Equal("<!DOCTYPE html><html><head><title>a</title></head><body><ul><li>a</li><li>b</li></ul></body></html>", Minify("<!DOCTYPE html><title>a</title><ul><li>a<li>b</ul>", formatter));
    }

    [Fact]
    public void Minify_PreservedStartTags()
    {
        var formatter = new HtmlMinifyFormatter { PreservedStartTags = ["HTML", "head"] };
        Assert.Equal("<!DOCTYPE html><html><head><title>a</title><script defer src=test></script>", Minify("<!DOCTYPE html><html><head><title>a</title><script defer src='test'></script></head><body></body></html>", formatter));
        Assert.Equal("<html><head><body><script>line1</script>", Minify("<body><script>line1</script>", formatter));
    }

    [Fact]
    public void Minify_KeepAttributeQuotes()
    {
        Assert.Equal("<div class=\"a\" hidden=\"\"></div>", Minify("<div class=a hidden></div>", new HtmlMinifyFormatter { RemoveAttributeQuotes = false }));
    }

    [Fact]
    public void Minify_KeepScriptType()
    {
        Assert.Equal("<script type=text/javascript>a</script>", Minify("<script type=text/javascript>a</script>", new HtmlMinifyFormatter { RemoveScriptTypeAttribute = false }));
    }

    [Fact]
    public void Minify_NoscriptWithScripting_IsRawText()
    {
        var options = new HtmlParserOptions { ScriptingEnabled = true };
        Assert.Equal("<body><noscript><b> x </b>  y &amp;</noscript>", Minify("<body><noscript><b> x </b>  y &amp;</noscript>", options: options));
    }

    [Fact]
    public void Minify_DoesNotModifyTheDocument()
    {
        var document = HtmlDocumentParser.ParseDocument("<!--c--><p>  a  <b> b </b></p><pre>x  \n</pre>");
        var before = document.GetHtml();
        _ = document.ToHtml(new HtmlMinifyFormatter());
        Assert.Equal(before, document.GetHtml());
    }

    [Fact]
    public void Minify_Element_KeepsItsTags()
    {
        var document = HtmlDocumentParser.ParseDocument("<ul><li> a  b </li></ul>");
        Assert.Equal("<li>a b</li>", document.QuerySelector("li")!.ToHtml(new HtmlMinifyFormatter()));
        Assert.Equal("<ul><li>a b</ul>", document.QuerySelector("ul")!.ToHtml(new HtmlMinifyFormatter()));
    }

    [Fact]
    public void Minify_InlineElement_KeepsTheWhitespaceAtItsEdges()
    {
        // The content around the element is unknown
        var document = HtmlDocumentParser.ParseDocument("<p>x<span> a  b </span>y</p>");
        Assert.Equal("<span> a b </span>", document.QuerySelector("span")!.ToHtml(new HtmlMinifyFormatter()));
    }

    [Fact]
    public void Minify_DocumentWithBrowsingContext()
    {
        using var context = new BrowsingContext();
        var document = context.Navigate("https://example.com/", _ => "<style>@media (max-width: 10px) { li { display: inline } }</style><ul><li>a</li> <li>b</li></ul>");
        Assert.Equal("<style>@media (max-width: 10px) { li { display: inline } }</style><ul><li>a</li> <li>b</ul>", document.ToHtml(new HtmlMinifyFormatter()));
    }

    [Theory]
    [InlineData("<p>a<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" viewBox=\"0 0 24.0 24.0\">\n  <path d=\"M 2.0 2.0 L 22.0 2.0\" fill=\"#ff0000\"/>\n</svg>", "<p>a<svg viewBox=\"0 0 24 24\"><path d=\"M2 2H22\" fill=red /></svg>")]
    [InlineData("<svg>\n <g>\n  <rect width=\"10.0\"></rect>\n </g>\n</svg>", "<svg><g><rect width=10 /></g></svg>")]
    [InlineData("<svg><g></g></svg>", "<svg/>")]
    [InlineData("<svg><use xlink:href=#a /><a href=\"/\"></a></svg>", "<svg><use xlink:href=#a /><a href=/ /></svg>")]
    [InlineData("<svg><rect x=\"1\" y=\"1\"/><circle r=\"1.50\" fill=\"none\"/></svg>", "<svg><rect x=1 y=1 /><circle r=1.5 fill=none /></svg>")]
    [InlineData("<svg><g fill=\"red\"><rect fill=\"red\" opacity=\"1\"/></g></svg>", "<svg><g fill=red><rect/></g></svg>")]
    [InlineData("<svg><metadata>m</metadata><!-- c --><rect/></svg>", "<svg><rect/></svg>")]
    [InlineData("<svg><metadata><title><b>m</b></title></metadata><rect/></svg>", "<svg><rect/></svg>")]
    [InlineData("<svg aria-labelledby=a><metadata><title><b id=a>m</b></title></metadata><rect/></svg>", "<svg aria-labelledby=a><metadata><title><b id=a>m</b></title></metadata><rect/></svg>")]
    [InlineData("<svg><text> a  b &lt; c </text><title></title><desc> d </desc></svg>", "<svg><text> a  b &lt; c </text><title/><desc> d </desc></svg>")]
    [InlineData("<svg><foreignObject><svg></svg></foreignObject><foreignObject><p>a</p></foreignObject></svg>", "<svg><foreignObject><svg/></foreignObject><foreignObject><p>a</p></foreignObject></svg>")]
    [InlineData("<svg xmlns:inkscape=\"http://www.inkscape.org/namespaces/inkscape\" xmlns:sodipodi=\"http://sodipodi.sourceforge.net/DTD/sodipodi-0.dtd\" inkscape:version=\"1.3\"><sodipodi:namedview pagecolor=\"#fff\"/><g inkscape:label=\"Layer\"><rect width=\"10\"/></g></svg>", "<svg><g><rect width=10 /></g></svg>")]
    [InlineData("<svg xmlns:a=\"urn:a\"><rect a:b=\"1\" c:d=\"1\"/><a:e/></svg>", "<svg><rect a:b=1 c:d=1 /><a:e/></svg>")]
    [InlineData("<link rel=stylesheet href=a.css><svg><metadata></metadata><path d=\"M 0 0 L 10 0\"/></svg>", "<link rel=stylesheet href=a.css><svg><metadata/><path d=\"M 0 0 L 10 0\"/></svg>")]
    [InlineData("<style>li+li{color:red}</style><svg><metadata></metadata><rect/></svg>", "<style>li+li{color:red}</style><svg><metadata/><rect/></svg>")]
    [InlineData("<style>[fill=\"#ff0000\"]{stroke:blue}</style><svg><rect fill=\"#ff0000\" stroke=\"#0000ff\"/></svg>", "<style>[fill=\"#ff0000\"]{stroke:blue}</style><svg><rect fill=#ff0000 stroke=#00f /></svg>")]
    [InlineData("<svg><path d=\"M 0 0 L 10 0\"><animate attributeName=\"d\" to=\"M 0 0 L 20 0\"/></path></svg>", "<svg><path d=\"M 0 0 L 10 0\"><animate attributeName=d to=\"M 0 0 L 20 0\"/></path></svg>")]
    [InlineData("<math><mi></mi></math>", "<math><mi></mi></math>")]
    [InlineData("<svg xml:space=\"preserve\"><rect/></svg>", "<svg><rect/></svg>")]
    [InlineData("<svg xml:space=\"preserve\"><foreignObject><p> a  b </p></foreignObject></svg>", "<svg xml:space=preserve><foreignObject><p> a  b </p></foreignObject></svg>")]
    [InlineData("<template><svg><foreignObject width=\"1\" height=\"1\"></foreignObject><rect x=\"0\" opacity=\"1\"/><linearGradient gradientUnits=\"objectBoundingBox\"/></svg></template>", "<template><svg><foreignObject width=1 height=1 /><rect x=0 opacity=1 /><linearGradient/></svg></template>")]
    public void Minify_InlineSvg(string html, string expected)
    {
        var formatter = new HtmlMinifyFormatter { SvgElementFormatter = new SvgMinifyFormatter() };
        var minified = Minify(html, formatter);
        Assert.Equal(expected, minified);
        Assert.Equal(minified, Minify(minified, formatter));
    }

    [Fact]
    public void Minify_InlineSvg_Options()
    {
        const string Html = "<svg xmlns=\"http://www.w3.org/2000/svg\"><!--c--><g></g><rect width=\"1.0\"/></svg>";
        Assert.Equal("<svg xmlns=http://www.w3.org/2000/svg><g></g><rect width=1.0></rect></svg>", Minify(Html));
        Assert.Equal("<svg><!--c--><rect width=1 /></svg>", Minify(Html, new HtmlMinifyFormatter { RemoveComments = false, SvgElementFormatter = new SvgMinifyFormatter() }));
        Assert.Equal("<svg xmlns=http://www.w3.org/2000/svg><g/><rect width=1.0 /></svg>", Minify(Html, new HtmlMinifyFormatter
        {
            SvgElementFormatter = new SvgMinifyFormatter { RemoveUnusedNamespaces = false, RemoveEmptyContainers = false, ShortenNumbers = false },
        }));
    }

    [Fact]
    public void Minify_InlineSvg_LossyOptions()
    {
        // The identifiers that the HTML elements have or reference are kept, and the new ones are unique in the page
        const string Html = "<p id=\"a\"><a href=\"#menu\">b</a></p><svg><linearGradient id=\"gradient\"></linearGradient><g id=\"menu\" fill=\"url(#gradient)\"></g></svg><svg><title>c</title><rect width=\"4.001\" height=\"4\"></rect><rect x=\"10\" width=\"4\" height=\"4\"></rect></svg>";
        Assert.Equal("<p id=a><a href=#menu>b</a></p><svg><linearGradient id=b /><g id=menu fill=url(#b) /></svg><svg><path d=\"M0 0h4v4H0zM10 0h4v4h-4z\"/></svg>", Minify(Html, new HtmlMinifyFormatter
        {
            SvgElementFormatter = new SvgMinifyFormatter { Precision = 2, ConvertShapesToPaths = true, MergePaths = true, ShortenIdentifiers = true, RemoveTitles = true },
        }));
    }

    [Fact]
    public void Minify_InlineSvg_ShortenIdentifiers_AnchorName()
    {
        // The fragment of a URL references the first element that has the name when no element has the identifier
        var formatter = new HtmlMinifyFormatter { SvgElementFormatter = new SvgMinifyFormatter { ShortenIdentifiers = true } };
        Assert.Equal("<a name=a></a><svg><g id=b /><use href=#b /></svg>", Minify("<a name=\"a\"></a><svg><g id=\"first\"/><use href=\"#first\"/></svg>", formatter));
    }

    [Fact]
    public void Minify_InlineSvg_StyleFormatters()
    {
        const string Html = "<style> p { color : #ff0000 } </style><svg><style>rect > a { fill : #ff0000 }</style><rect style=\"fill : #ff0000\"/></svg>";
        var css = new CssMinifyFormatter();
        Assert.Equal("<style>p{color:#f00}</style><svg><style>rect>a{fill:#f00}</style><rect style=fill:#f00 /></svg>", Minify(Html, new HtmlMinifyFormatter
        {
            StyleElementFormatter = css,
            StyleAttributeFormatter = css,
            SvgElementFormatter = new SvgMinifyFormatter(),
        }));

        Assert.Equal("<style> p { color : #ff0000 } </style><svg><style>rect>a{fill:#f00}</style><rect style=fill:#f00 /></svg>", Minify(Html, new HtmlMinifyFormatter
        {
            SvgElementFormatter = new SvgMinifyFormatter { StyleElementFormatter = css, StyleAttributeFormatter = css },
        }));
    }

    [Fact]
    public void Minify_InlineSvg_Element()
    {
        var document = HtmlDocumentParser.ParseDocument("<p>a <svg viewBox=\"0 0 10.0 10\">\n  <rect width=\"10\"/>\n</svg> b</p>");
        var formatter = new HtmlMinifyFormatter { SvgElementFormatter = new SvgMinifyFormatter() };
        Assert.Equal("<svg viewBox=\"0 0 10 10\"><rect width=10 /></svg>", document.QuerySelector("svg")!.ToHtml(formatter));
        Assert.Equal("<rect width=10 />", document.QuerySelector("rect")!.ToHtml(formatter));
        Assert.Equal("<body><p>a <svg viewBox=\"0 0 10 10\"><rect width=10 /></svg> b</body>", document.Body!.ToHtml(formatter));
    }

    [Theory]
    [InlineData("<!DOCTYPE html><title> t </title><p>a <b>b</b> <i> c </i></p><ul><li>a</li> <li>b</li></ul><pre> x \n y </pre><table><tr><td>a</td></tr></table>")]
    [InlineData("<p>a &amp;b &lt; c <span hidden> d </span> e</p><select><option>a</option><option>b</option></select>")]
    public void Minify_IsIdempotent(string html)
    {
        var minified = Minify(html);
        Assert.Equal(minified, Minify(minified));
    }
}
