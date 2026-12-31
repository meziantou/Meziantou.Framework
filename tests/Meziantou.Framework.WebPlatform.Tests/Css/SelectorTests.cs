using System.Globalization;
using Meziantou.Framework.WebPlatform.Css.Selectors;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Tests.Css;

public sealed class SelectorTests
{
    [Theory]
    [InlineData("div", true)]
    [InlineData("*", true)]
    [InlineData("*|div", true)]
    [InlineData("|div", true)]
    [InlineData("ns|div", false)] // undeclared namespace prefix
    [InlineData("div > p + a ~ span b", true)]
    [InlineData("div >", false)]
    [InlineData("> div", false)]
    [InlineData("", false)]
    [InlineData("div,", false)]
    [InlineData("#id.class[attr=value i]:hover::before", true)]
    [InlineData("::before div", false)]
    [InlineData("::before:hover", true)]
    [InlineData("::before:first-child", false)]
    [InlineData(":before", true)]
    [InlineData("::view-transition-group(*.class):only-child", true)]
    [InlineData("::view-transition-group(*.*)", false)]
    [InlineData("::view-transition-new(name):hover", false)]
    [InlineData("::scroll-button(up):disabled", true)]
    [InlineData("::scroll-button(north)", false)]
    [InlineData("::before::column::scroll-marker", true)]
    [InlineData("::column:hover", false)]
    [InlineData("::-webkit-scrollbar", true)]
    [InlineData("::-webkit-input-placeholder", true)]
    [InlineData("::unknown", false)]
    [InlineData(":unknown", false)]
    [InlineData(":is()", true)]
    [InlineData(":is(::before, div)", true)]
    [InlineData(":not(::before)", false)]
    [InlineData(":not()", false)]
    [InlineData(":has(> a, + b, ~ c, d)", true)]
    [InlineData(":has()", false)]
    [InlineData(":has(:has(a))", false)]
    [InlineData(":is(:has(a))", true)]
    [InlineData(":nth-child(2n+1 of .a, .b)", true)]
    [InlineData(":nth-of-type(2n of .a)", false)]
    [InlineData(":nth-child(+ n)", false)]
    [InlineData(":lang(en, \"fr-CA\", \"*-CH\")", true)]
    [InlineData(":lang(*-CH)", false)]
    [InlineData("#123", false)]
    [InlineData("a||b", false)]
    [InlineData("[attr|=en]", true)]
    [InlineData("[*|attr]", true)]
    [InlineData("[attr=value x]", false)]
    [InlineData("::part(a b)", true)]
    [InlineData("::part()", false)]
    [InlineData("::part(a):hover:state(x):checked", true)]
    [InlineData("::part(a):first-child", false)]
    [InlineData("::part(a):host", false)]
    [InlineData("::part(a):not(:hover)", true)]
    [InlineData("::part(a):not(.b)", false)]
    [InlineData("::part(a)::first-line", true)]
    [InlineData("::part(a)::part(b)", false)]
    [InlineData("::part(a) + ::part(b)", false)]
    [InlineData("::slotted(a):hover", false)]
    [InlineData("::slotted(a)::picker-icon", true)]
    [InlineData("::slotted(a)::backdrop", true)]
    [InlineData("::slotted(a)::part(b)", false)]
    [InlineData("::picker(SELECT)::before", true)]
    [InlineData("::picker(foo)", false)]
    [InlineData("::picker(select)::slotted(a)", false)]
    [InlineData("::picker(select)::selection", true)]
    [InlineData("::picker(select)::highlight(a)", true)]
    [InlineData("::picker(select)::target-text", true)]
    [InlineData("::picker(select)::spelling-error", true)]
    [InlineData("::picker(select)::search-text:current", true)]
    [InlineData("::picker(select)::selection:hover", false)]
    [InlineData("::picker(select)::selection::before", false)]
    [InlineData("::selection:hover", false)]
    [InlineData("::highlight(a):is(:hover)", true)]
    [InlineData("::search-text:current", true)]
    [InlineData("::search-text:not(:current)", true)]
    [InlineData("::search-text:past", false)]
    [InlineData(":is(# x[y)", false)] // the invalid selector contains an unterminated block
    [InlineData(".foo-*", true)]
    [InlineData("p.foo-*.bar--*:hover", true)]
    [InlineData(":has(> .foo-*)", true)]
    [InlineData(".foo- *", true)] // a descendant combinator
    [InlineData(".foo*", false)]
    [InlineData(".foo-**", false)]
    public void Validity(string selector, bool valid)
    {
        Assert.Equal(valid, SelectorParser.ParseSelector(selector) is not null);
    }

    [Theory]
    [InlineData("odd", 2, 1)]
    [InlineData("EVEN", 2, 0)]
    [InlineData("5", 0, 5)]
    [InlineData("n", 1, 0)]
    [InlineData("-n+3", -1, 3)]
    [InlineData("+n - 2", 1, -2)]
    [InlineData("2n+1", 2, 1)]
    [InlineData("2n + 1", 2, 1)]
    [InlineData("2n- 1", 2, -1)]
    [InlineData("2n-1", 2, -1)]
    [InlineData("-2n-1", -2, -1)]
    [InlineData("n-1", 1, -1)]
    [InlineData("-n-1", -1, -1)]
    [InlineData("3n +2", 3, 2)]
    public void AnB(string value, int a, int b)
    {
        var list = SelectorParser.ParseSelector($":nth-child({value})");
        Assert.NotNull(list);
        var pseudoClass = (PseudoClassSelector)list.Selectors[0].Compounds[0].Selectors[0];
        Assert.Equal(new AnB(a, b), pseudoClass.Nth);
    }

    [Theory]
    [InlineData("2n + +1")]
    [InlineData("n +")]
    [InlineData("1.5")]
    [InlineData("+ 2n")]
    [InlineData("2 n")]
    public void AnB_Invalid(string value)
    {
        Assert.Null(SelectorParser.ParseSelector($":nth-child({value})"));
    }

    [Theory]
    [InlineData("*", 0, 0, 0)]
    [InlineData("li", 0, 0, 1)]
    [InlineData("ul li", 0, 0, 2)]
    [InlineData("ul ol+li", 0, 0, 3)]
    [InlineData("h1 + *[rel=up]", 0, 1, 1)]
    [InlineData("ul ol li.red", 0, 1, 3)]
    [InlineData("li.red.level", 0, 2, 1)]
    [InlineData("#x34y", 1, 0, 0)]
    [InlineData("#s12:not(FOO)", 1, 0, 1)]
    [InlineData(".foo :is(.bar, #baz)", 1, 1, 0)]
    [InlineData(":where(#a, .b) span", 0, 0, 1)]
    [InlineData(":nth-child(2 of #a, .b)", 1, 1, 0)]
    [InlineData("div::before", 0, 0, 2)]
    public void Specificity(string selector, int a, int b, int c)
    {
        var list = SelectorParser.ParseSelector(selector);
        Assert.NotNull(list);
        Assert.Equal(new Specificity(a, b, c), list.Selectors[0].Specificity);
    }

    [Fact]
    public void Tokenizer_Escapes()
    {
        var tokens = CssTokenizer.Tokenize("#\\31 23 \\10FFFF\\0  url( a\\)b ) 'str\\\nx' 1.5e2px -.5% +3 u+1F?");
        Assert.Equal(CssTokenType.Hash, tokens[0].Type);
        Assert.Equal("123", tokens[0].Value);
        Assert.True(tokens[0].IsIdHash); // an escape starts an identifier
        Assert.Equal(char.ConvertFromUtf32(0x10FFFF) + (char)0xFFFD, tokens[2].Value);
        Assert.Equal(CssTokenType.Url, tokens[4].Type);
        Assert.Equal("a)b", tokens[4].Value);
        Assert.Equal("strx", tokens[6].Value);
        Assert.Equal(CssTokenType.Dimension, tokens[8].Type);
        Assert.Equal(150, tokens[8].NumericValue);
        Assert.Equal("px", tokens[8].Value);
        Assert.Equal(CssTokenType.Percentage, tokens[10].Type);
        Assert.Equal(-0.5, tokens[10].NumericValue);
        Assert.Equal('+', tokens[12].Sign);
        Assert.Equal(CssTokenType.Ident, tokens[14].Type); // unicode-range tokens are not allowed by default
    }

    private static Document Parse(string html) => HtmlDocumentParser.ParseDocument(html);

    [Fact]
    public void QuerySelector_CaseSensitivity()
    {
        var document = Parse("<!DOCTYPE html><div id=a class=Foo lang=EN-us type=TEXT><svg><foreignObject/></svg></div>");
        Assert.NotNull(document.QuerySelector("DIV"));
        Assert.Null(document.QuerySelector(".foo"));
        Assert.NotNull(document.QuerySelector(".Foo"));
        Assert.NotNull(document.QuerySelector("[TYPE=text]")); // "type" values are case-insensitive in HTML
        Assert.Null(document.QuerySelector("[type=text s]"));
        Assert.NotNull(document.QuerySelector("[class=foo i]"));
        Assert.Null(document.QuerySelector("[class=foo]"));
        Assert.NotNull(document.QuerySelector("foreignObject"));
        Assert.Null(document.QuerySelector("foreignobject")); // SVG element names are case-sensitive
        Assert.NotNull(document.QuerySelector(":lang(en)"));
        Assert.NotNull(document.QuerySelector(":lang(\"*-US\")"));
    }

    [Fact]
    public void QuerySelector_Quirks()
    {
        var document = Parse("<div id=Foo class=Bar></div>");
        Assert.Equal(DocumentMode.Quirks, document.Mode);
        Assert.NotNull(document.QuerySelector("#foo"));
        Assert.NotNull(document.QuerySelector(".bar"));
        Assert.Null(document.QuerySelector("[class=bar]"));
    }

    [Fact]
    public void QuerySelectorAll_StructuralAndLogical()
    {
        var document = Parse("<!DOCTYPE html><ul><li>1<li class=x>2<li>3<li class=x>4<li>5</ul><p></p><p> </p>");
        Assert.Equal(["1", "3", "5"], document.QuerySelectorAll("li:nth-child(odd)").Select(n => n.TextContent));
        Assert.Equal(["4"], document.QuerySelectorAll("li:nth-child(2 of .x)").Select(n => n.TextContent));
        Assert.Equal(["2"], document.QuerySelectorAll("li:nth-last-child(4)").Select(n => n.TextContent));
        Assert.Equal(["1", "3"], document.QuerySelectorAll("li:has(+ .x)").Select(n => n.TextContent));
        Assert.Equal(["ul"], document.QuerySelectorAll(":has(> li.x)").Select(n => ((Element)n).LocalName));
        Assert.Equal(["3", "5"], document.QuerySelectorAll("li.x ~ li:not(.x)").Select(n => n.TextContent));
        Assert.Single(document.QuerySelectorAll("p:empty"));
        Assert.Equal(5, document.QuerySelectorAll(":is(ul, ol) > :where(li)").Count);
    }

    [Theory]
    [InlineData(":is(,,,)", ":is(, , , )")]
    [InlineData(":is(::before:HOVER  , .a)", ":is(::before:HOVER, .a)")]
    [InlineData(":where(.a, .b+.c, :nonsense)", ":where(.a, .b + .c, :nonsense)")]
    [InlineData(":host(:is(.a, .b+.c))", ":host(:is(.a, .b+.c))")]
    [InlineData("::part(a):is(:hover, [attr='value'])", "::part(a):is(:hover, [attr='value'])")]
    [InlineData("::slotted(a):is(:hover)", "::slotted(a):is(:hover)")]
    public void ForgivingSelectorList_InvalidSelectorsAreSerializedAsWritten(string selector, string expected)
    {
        Assert.Equal(expected, SelectorParser.ParseSelector(selector)!.ToString());
    }

    [Fact]
    public void Muted_MatchesTheMutedMediaElements()
    {
        var document = Parse("<!DOCTYPE html><audio muted></audio><video></video>");
        var audio = (HtmlMediaElement)document.QuerySelector("audio")!;
        var video = (HtmlMediaElement)document.QuerySelector("video")!;
        Assert.Equal([audio], document.QuerySelectorAll(":muted"));

        // The muted state replaces the muted content attribute, and an extreme playbackRate mutes the element
        audio.Muted = false;
        video.PlaybackRate = 16;
        Assert.Equal([video], document.QuerySelectorAll(":muted"));
        Assert.True(video.Muted);
        video.PlaybackRate = 0.0625;
        Assert.True(video.Muted);
        video.PlaybackRate = 1;
        Assert.False(video.Muted);
        Assert.Empty(document.QuerySelectorAll(":muted"));
    }

    [Fact]
    public void ForgivingSelectorList_InvalidSelectorsDoNotMatch()
    {
        var document = Parse("<!DOCTYPE html><div class=a></div><div class=b></div>");
        Assert.Single(document.QuerySelectorAll(":is(:nonsense, .a)"));
        Assert.Empty(document.QuerySelectorAll(":is(:nonsense)"));
    }

    [Fact]
    public void Host_MatchesInTheShadowTree()
    {
        // https://drafts.csswg.org/css-shadow-1/#host-element-in-tree: the DOM APIs match the shadow host in its shadow tree
        var document = Parse("<!DOCTYPE html><div id=host></div>");
        var host = document.GetElementById("host")!;
        var shadow = host.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        shadow.SetHtmlUnsafe("<p></p>");
        var p = shadow.QuerySelector("p")!;
        Assert.False(host.Matches(":host"));
        Assert.True(p.Matches(":host > p"));
        Assert.False(p.Matches("body p"));
        Assert.Same(p, shadow.QuerySelector(":host p"));
    }

    [Fact]
    public void QuerySelector_LargeSelectorThenSmallSelector()
    {
        // The buffers of a large selector are not kept by the thread, and the next selectors still parse
        var document = Parse("<!DOCTYPE html><p class='a b'>x</p><span class='a'>y</span>");
        var large = string.Join(", ", Enumerable.Range(0, 2000).Select(i => "p" + string.Concat(Enumerable.Repeat(".a", 3)) + " > span.c" + i.ToString(CultureInfo.InvariantCulture)));
        Assert.Null(document.QuerySelector(large));
        Assert.Equal("x", document.QuerySelector(string.Concat(Enumerable.Repeat(".a", 2000)) + ".b")!.TextContent);
        Assert.Equal("y", document.QuerySelector("span.a")!.TextContent);
        Assert.Equal("x", document.QuerySelector("p.a.b")!.TextContent);
    }

    [Fact]
    public void QuerySelectorAll_NthChild_LargeParent()
    {
        var document = Parse("<!DOCTYPE html><ul>" + string.Concat(Enumerable.Range(1, 100).Select(i => $"<li>{i}</li> ")) + "</ul>");
        var ul = document.QuerySelector("ul")!;
        Assert.Equal(["1", "4", "7"], document.QuerySelectorAll("li:nth-child(3n+1)").Take(3).Select(n => n.TextContent));
        Assert.Equal(["100"], document.QuerySelectorAll("li:nth-last-child(1)").Select(n => n.TextContent));
        Assert.Equal("50", document.QuerySelector("li:nth-child(50)")!.TextContent);

        // The indexes follow the mutations of the children
        ul.RemoveChild(ul.FirstElementChild!);
        Assert.Equal("51", document.QuerySelector("li:nth-child(50)")!.TextContent);
        ul.InsertBefore(document.CreateElement("li"), ul.FirstChild);
        Assert.Equal("51", document.QuerySelector("li:nth-child(51)")!.TextContent);
        Assert.Equal("2", document.QuerySelector("li:nth-last-child(99)")!.TextContent);
        Assert.Equal("", document.QuerySelector("li:nth-child(1)")!.TextContent);
        Assert.True(ul.LastElementChild!.Matches(":nth-last-child(1)"));
        Assert.True(ul.LastElementChild!.Matches(":nth-child(100)"));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(100)]
    public void QuerySelectorAll_OfType(int count)
    {
        // The children of a large parent are indexed by type once (see SelectorMatcher.GetCachedTypeIndexes)
        var document = Parse("<!DOCTYPE html><div>" + string.Concat(Enumerable.Range(0, count).Select(i => (i % 3) switch { 0 => $"<p>{i}</p>", 1 => $"<span>{i}</span>", _ => $"<i>{i}</i> " })) + "<b>b</b></div>");
        var div = document.QuerySelector("div")!;
        AssertOfType(div);

        // The indexes follow the mutations of the children
        div.RemoveChild(div.FirstElementChild!);
        AssertOfType(div);
        div.InsertBefore(document.CreateElement("span"), div.FirstChild);
        div.AppendChild(document.CreateElement("p"));
        AssertOfType(div);

        // The cached indexes of a moved element are not used in its new parent
        var other = document.CreateElement("section");
        document.Body!.AppendChild(other);
        other.AppendChild(div.QuerySelector("b")!);
        AssertOfType(div);
        Assert.True(other.FirstElementChild!.Matches(":only-of-type"));

        static void AssertOfType(Element parent)
        {
            var children = parent.Children.Cast<Element>().ToArray();
            foreach (var (child, index) in children.Select((child, index) => (child, index)))
            {
                var before = children.Take(index).Count(e => e.LocalName == child.LocalName);
                var after = children.Skip(index + 1).Count(e => e.LocalName == child.LocalName);
                Assert.Equal(before == 0, child.Matches(":first-of-type"));
                Assert.Equal(after == 0, child.Matches(":last-of-type"));
                Assert.Equal(before == 0 && after == 0, child.Matches(":only-of-type"));
                Assert.Equal(before % 2 == 0, child.Matches(":nth-of-type(odd)"));
                Assert.Equal(after == 2, child.Matches(":nth-last-of-type(3)"));
            }

            Assert.Equal(children.Where(e => e.LocalName == "p").Take(1), parent.QuerySelectorAll("p:first-of-type"));
            Assert.Equal(children.Where(e => e.LocalName == "span").TakeLast(1), parent.QuerySelectorAll("span:last-of-type"));
        }
    }

    [Fact]
    public void QuerySelectorAll_OfType_RootElement()
    {
        // The root element has no siblings: it is the first, last and only element of its type (https://drafts.csswg.org/selectors-4/#child-index)
        var document = Parse("<!DOCTYPE html><p></p>");
        Assert.True(document.DocumentElement!.Matches(":first-of-type:last-of-type:only-of-type:only-child"));
        Assert.Equal(["html", "head", "body", "p"], document.QuerySelectorAll("*:last-of-type").Select(n => ((Element)n).LocalName));
    }

    [Fact]
    public void QuerySelectorAll_HasSiblings()
    {
        var document = Parse("<!DOCTYPE html><div><a id=a1></a><a id=a2></a><p id=p1><a id=a3></a></p><a id=a4></a><span id=s1><p id=p2></p></span><a id=a5></a></div>");
        string[] Ids(string selector) => [.. document.QuerySelectorAll(selector).Select(n => ((Element)n).Id)];

        Assert.Equal(["a1", "a2"], Ids("a:has(~ p)"));
        Assert.Equal(["a2"], Ids("a:has(+ p)"));
        Assert.Equal(["a1"], Ids("a:has(+ a + p)"));
        Assert.Equal(["a1", "a2", "p1"], Ids("div > :has(~ a + span)"));
        Assert.Equal(["a1", "a2", "p1"], Ids("div > :has(~ a ~ span)"));
        Assert.Equal(["a1", "a2", "p1", "a4"], Ids("div > :has(~ span > p)"));
        Assert.Equal(["a1", "a2", "p1", "a4"], Ids("div > :has(~ * p)"));
        Assert.Equal(["a4"], Ids("div > :has(+ span p)"));
        Assert.Empty(Ids("a:has(+ a + a + p)"));
        Assert.Empty(Ids("#a5:has(~ *)"));
        Assert.Equal(["a1", "a2"], Ids("a:has(~ p + a ~ a)"));
        Assert.Equal(["a1"], Ids("a:has(+ a ~ a + span)"));
        Assert.Equal(["a1", "a2"], Ids("div > :has(~ p ~ * + span)"));
        Assert.True(document.GetElementById("a1")!.Matches(":has(~ p + a ~ a)"));
        Assert.False(document.GetElementById("a4")!.Matches(":has(~ a ~ a)"));
        Assert.True(document.GetElementById("p1")!.Matches(":has(+ a ~ * ~ a)"));
        Assert.False(document.GetElementById("p1")!.Matches(":has(+ a + * ~ span)"));
    }

    [Fact]
    public void Matches_HasSiblings_LargeParent()
    {
        // The following siblings of the anchor are matched once against the compound selectors of a :has() with only sibling
        // combinators: trying the previous siblings of each candidate is quadratic for each anchor
        var document = Parse("<!DOCTYPE html><div>" + string.Concat(Enumerable.Repeat("<i></i>", 2000)) + "<b></b><i></i></div>");
        var children = document.QuerySelector("div")!.Children.Cast<Element>().ToArray();
        Assert.All(children[..^2], child => Assert.True(child.Matches(":has(~ b ~ i)")));
        Assert.All(children[^2..], child => Assert.False(child.Matches(":has(~ b ~ i)")));
        Assert.All(children[..^3], child => Assert.False(child.Matches(":has(~ i + i ~ b + b)")));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(100)]
    public void QuerySelectorAll_SiblingsInLargeParent(int count)
    {
        // A query shares the results of the siblings of the children of a large parent (see SelectorMatchingCache): it matches
        // the same elements as matches(), which matches each element on its own
        var document = Parse("<!DOCTYPE html><div>" + string.Concat(Enumerable.Range(0, count).Select(i => (i % 4) switch { 0 => "<p></p>", 1 => "<span></span>", 2 => "<i></i> ", _ => i % 8 == 3 ? "<p><span></span></p>" : "<b></b>" })) + "</div>");
        var div = document.QuerySelector("div")!;
        AssertSiblings(div);

        // The results are not kept after the query
        div.InsertBefore(document.CreateElement("b"), div.FirstChild);
        div.AppendChild(document.CreateElement("p"));
        AssertSiblings(div);
        div.RemoveChild(div.LastElementChild!);
        div.LastElementChild!.AppendChild(document.CreateElement("span"));
        AssertSiblings(div);

        static void AssertSiblings(Element parent)
        {
            string[] selectors =
            [
                "p ~ span", "i ~ p ~ span", "b ~ i ~ *", "div > p ~ i",
                ":nth-child(odd of p, i)", ":nth-last-child(3n of span)", "p:nth-child(2 of p)", "span:nth-last-child(1 of span)",
                "div > :has(~ b)", ":has(~ p span)", "span:has(~ i ~ p)", "div > :has(~ p > span)", ":not(:has(~ span))",
            ];
            foreach (var selector in selectors)
            {
                var expected = parent.Children.Cast<Element>().SelectMany(e => (Element[])[e, .. e.Children.Cast<Element>()]).Where(e => e.Matches(selector));
                Assert.Equal(expected, parent.QuerySelectorAll(selector).Cast<Element>());
            }
        }
    }

    [Fact]
    public void QuerySelectorAll_HasInALargeDocument()
    {
        // The results of the descendants searched by :has() are shared by the anchors of a query (see SelectorMatchingCache): the
        // query matches the same elements as the elements matched one by one
        var random = new Random(42);
        string[] names = ["a", "b", "i", "p", "span"];
        for (var iteration = 0; iteration < 5; iteration++)
        {
            var document = Parse("<!DOCTYPE html><body>" + string.Concat(Enumerable.Repeat("<u></u>", 600)));
            var elements = new List<Element> { document.Body! };
            for (var i = 0; i < 150; i++)
            {
#pragma warning disable CA5394 // The tree is reproducible (seeded), not secret
                var element = document.CreateElement(names[random.Next(names.Length)]);
                elements[Math.Max(0, elements.Count - 1 - random.Next(12))].AppendChild(element);
#pragma warning restore CA5394
                elements.Add(element);
            }

            var allElements = document.QuerySelectorAll("*").Cast<Element>().ToArray();
            string[] selectors =
            [
                ":has(a)", ":has(a b)", ":has(a > b)", ":has(> a)", ":has(> a b)", ":has(> a > b)", ":has(a + b)", ":has(a ~ b i)", ":has(+ a b)", ":has(~ a b)", ":has(+ a + b i)", ":has(+ a ~ b i)",
                ":not(:has(a)) b", ":has(i) b", "p:has(a):has(b)", ":has(a, > b i)", ":has(a b i)", ":has(:is(p a) b)", ":has(a:not(p b))", ":has(> a b > i)",
            ];
            foreach (var selector in selectors)
            {
                Assert.Equal(allElements.Where(e => e.Matches(selector)), document.QuerySelectorAll(selector).Cast<Element>());
            }
        }
    }

    [Fact]
    public void QuerySelectorAll_DirAuto()
    {
        // A query computes the auto directionality of a dir=auto element once for all its descendants (see SelectorMatchingCache)
        var document = Parse("<!DOCTYPE html><div dir=auto>" + string.Concat(Enumerable.Repeat("<div>1", 50)) + "א" + string.Concat(Enumerable.Repeat("</div>", 50)) + "</div><p dir=auto>a</p>");
        Assert.Equal(51, document.QuerySelectorAll("div:dir(rtl)").Count);
        Assert.Empty(document.QuerySelectorAll("div:dir(ltr)"));
        Assert.Single(document.QuerySelectorAll("p:dir(ltr)"));

        // The directionality follows the mutations between the queries
        document.QuerySelector("div")!.InsertBefore(document.CreateTextNode("a"), document.QuerySelector("div")!.FirstChild);
        Assert.Equal(51, document.QuerySelectorAll("div:dir(ltr)").Count);
    }

    [Fact]
    public void QuerySelectorAll_Combinators()
    {
        var document = Parse("<!DOCTYPE html><section><p class=a></p><div class=b><span class=c id=s1></span></div><div class=b><i><span class=c id=s2></span></i></div></section><div class=b><span class=c id=s3></span></div>");
        Assert.Equal(["s1", "s2"], document.QuerySelectorAll(".a ~ .b .c").Select(n => ((Element)n).Id));
        Assert.Equal(["s1"], document.QuerySelectorAll(".a + .b > .c").Select(n => ((Element)n).Id));
        Assert.Equal(["s2"], document.QuerySelectorAll(".a ~ .b ~ .b .c").Select(n => ((Element)n).Id));
        Assert.Equal(["s1", "s2"], document.QuerySelectorAll("section .b .c").Select(n => ((Element)n).Id));
        Assert.Equal(["s2"], document.QuerySelectorAll("section > .b > i > .c").Select(n => ((Element)n).Id));
        Assert.Equal(["s3"], document.QuerySelectorAll("section ~ .b .c").Select(n => ((Element)n).Id));
        Assert.Equal(["s1", "s2", "s3"], document.QuerySelectorAll("body .b .c").Select(n => ((Element)n).Id));
        Assert.Empty(document.QuerySelectorAll("p .b .c"));
        Assert.Empty(document.QuerySelectorAll(".a > .b .c"));

        // Many descendant combinators in a deep tree (the failures are not retried for each ancestor)
        var deep = Parse("<!DOCTYPE html>" + string.Concat(Enumerable.Repeat("<div>", 60)) + "<span></span>");
        Assert.Empty(deep.QuerySelectorAll("p div div div div div div div div div div span"));
        Assert.Single(deep.QuerySelectorAll("body div div div div div div div div div div span"));
        Assert.Empty(deep.QuerySelectorAll("div ~ div div div div div div div div div div span"));
    }

    [Fact]
    public void QuerySelectorAll_AncestorFilter()
    {
        var document = Parse("<!DOCTYPE html><div id=a class='x y'><section><p id=p1></p></section></div><svg><foreignObject><p id=p2></p></foreignObject></svg>");
        Assert.Equal(["p1"], document.QuerySelectorAll("#a p").Select(n => ((Element)n).Id));
        Assert.Equal(["p1"], document.QuerySelectorAll(".y > section > p").Select(n => ((Element)n).Id));
        Assert.Equal(["p1"], document.QuerySelectorAll("DIV.x P").Select(n => ((Element)n).Id)); // HTML element names are case-insensitive
        Assert.Equal(["p2"], document.QuerySelectorAll("foreignObject p").Select(n => ((Element)n).Id));
        Assert.Empty(document.QuerySelectorAll("foreignobject p")); // SVG element names are case-sensitive
        Assert.Empty(document.QuerySelectorAll(".X p"));
        Assert.Empty(document.QuerySelectorAll("#a ~ section p, .z p"));
        Assert.Equal(["p2"], document.QuerySelectorAll("#a ~ * p").Select(n => ((Element)n).Id));
        Assert.Equal(["p1", "p2"], document.QuerySelectorAll("#a p, svg p").Select(n => ((Element)n).Id));

        // The ancestors of the root of the query are matched too
        var section = document.QuerySelector("section")!;
        Assert.Equal(["p1"], section.QuerySelectorAll("body .x p").Select(n => ((Element)n).Id));
        Assert.Same(document.GetElementById("p1"), section.QuerySelector("#a section > p"));

        // The features of the ancestors follow the mutations
        document.GetElementById("a")!.ClassName = "z";
        Assert.Equal(["p1"], document.QuerySelectorAll(".z p").Select(n => ((Element)n).Id));
        Assert.Empty(document.QuerySelectorAll(".x p"));

        // In quirks mode, the IDs and the classes of the ancestors match ASCII case-insensitively
        var quirks = Parse("<div id=Q class=Foo><p></p></div>");
        Assert.Single(quirks.QuerySelectorAll("#q p"));
        Assert.Single(quirks.QuerySelectorAll(".FOO > p"));
    }

    [Fact]
    public void QuerySelectorAll_SubjectKey()
    {
        var document = Parse("<!DOCTYPE html><div id=a class='x y' title=t></div><DIV-X class=x></DIV-X><svg><foreignObject class=x></foreignObject></svg>");
        Assert.Equal(["a"], document.QuerySelectorAll("div.y#a[title=t]").Select(n => ((Element)n).Id));
        Assert.Equal(["div", "div-x", "foreignObject"], document.QuerySelectorAll(".x").Select(n => ((Element)n).LocalName));
        Assert.Equal(["div-x"], document.QuerySelectorAll("DIV-X.x").Select(n => ((Element)n).LocalName));
        Assert.Equal(["foreignObject"], document.QuerySelectorAll("foreignObject.x").Select(n => ((Element)n).LocalName));
        Assert.Empty(document.QuerySelectorAll("FOREIGNOBJECT.x"));
        Assert.Empty(document.QuerySelectorAll("div.X"));

        // An HTML element whose local name is not lowercase only matches a type selector of the same case
        var element = document.CreateElementNS("http://www.w3.org/1999/xhtml", "DIV");
        element.ClassName = "x";
        document.Body!.AppendChild(element);
        Assert.Equal(["div"], document.QuerySelectorAll("div.x").Select(n => ((Element)n).LocalName));
        Assert.Empty(document.QuerySelectorAll("DIV.x:not(#a)"));
    }

    [Fact]
    public void QuerySelectorAll_NthChild_MovedElement()
    {
        var document = Parse("<!DOCTYPE html><ul id=a><li>a1<li>a2<li>a3</ul><ul id=b><li>b1<li>b2</ul>");
        var a = document.GetElementById("a")!;
        var b = document.GetElementById("b")!;
        Assert.Equal(["a2", "b2"], document.QuerySelectorAll("li:nth-child(2)").Select(n => n.TextContent));

        // The cached index of a moved element is not used in its new parent
        b.InsertBefore(a.LastElementChild!, b.FirstChild);
        Assert.Equal(["a2", "b1"], document.QuerySelectorAll("li:nth-child(2)").Select(n => n.TextContent));
        Assert.Equal(["a2", "b2"], document.QuerySelectorAll("li:nth-last-child(1)").Select(n => n.TextContent));
        Assert.Equal(["a3"], document.QuerySelectorAll("#b > li:first-child").Select(n => n.TextContent));
    }

    [Fact]
    public void QuerySelectorAll_Id()
    {
        var document = Parse("<!DOCTYPE html><div id=a><p id=x class=c>1</p><div id=b><p id=x>2</p></div></div><p id=x class=c>3</p>");
        var a = document.GetElementById("a")!;
        var b = document.GetElementById("b")!;
        Assert.Equal(["1", "2", "3"], document.QuerySelectorAll("#x").Select(n => n.TextContent));
        Assert.Equal(["1", "3"], document.QuerySelectorAll("p#x.c").Select(n => n.TextContent));
        Assert.Equal(["1", "2"], a.QuerySelectorAll("#x").Select(n => n.TextContent));
        Assert.Equal(["2"], b.QuerySelectorAll("#x").Select(n => n.TextContent));
        Assert.Equal(["2"], document.QuerySelectorAll("#b > #x").Select(n => n.TextContent));
        Assert.Empty(a.QuerySelectorAll("#a"));
        Assert.Empty(document.QuerySelectorAll("#X"));

        // The ID map follows the mutations
        b.AppendChild(document.GetElementsByTagName("p")[2]!);
        Assert.Equal(["1", "2", "3"], a.QuerySelectorAll("#x").Select(n => n.TextContent));
        Assert.Equal(["2", "3"], b.QuerySelectorAll("#x").Select(n => n.TextContent));
        b.GetElementsByTagName("p")[0]!.Id = "y";
        Assert.Equal(["1", "3"], document.QuerySelectorAll("#x").Select(n => n.TextContent));

        // In quirks mode, the IDs match ASCII case-insensitively
        var quirks = Parse("<div id=Q></div>");
        Assert.Single(quirks.QuerySelectorAll("#q"));
    }

    [Fact]
    public void Scope()
    {
        var document = Parse("<!DOCTYPE html><div id=a><div id=b><div id=c></div></div></div>");
        var a = document.GetElementById("a")!;
        Assert.Equal(["b"], a.QuerySelectorAll(":scope > div").Select(n => ((Element)n).Id));
        Assert.Empty(a.QuerySelectorAll(":scope"));
        Assert.Same(document.DocumentElement, document.QuerySelector(":scope"));
        Assert.True(a.Matches(":scope"));
        Assert.Same(a, document.GetElementById("c")!.Closest("#a"));
    }

    [Fact]
    public void InvalidSelector_ThrowsSyntaxError()
    {
        var document = Parse("<!DOCTYPE html>");
        var exception = Assert.Throws<DomException>(() => document.QuerySelector("div["));
        Assert.Equal("SyntaxError", exception.Name);
    }

    // Each level matches the selector of the previous one against several elements: the results are remembered, otherwise the
    // work is multiplied at each level
    [Theory]
    [InlineData(":is({0} div)")]
    [InlineData(":where({0} div)")]
    [InlineData(":is({0}) div")]
    [InlineData(":not(:not({0} div))")]
    [InlineData("div:is(:is(:is({0}) div), p)")]
    [InlineData(":is({0} > div)")]
    [InlineData("div:nth-child(1 of :is({0}) div)")]
    public void NestedPseudoClasses_AreMatchedInLinearTime(string format)
    {
        // The elements nested in at least n other ones match the selector of n levels
        const int Depth = 60;
        CpuTimeBudget.Run(format + " with 32 levels", TimeSpan.FromSeconds(10), () =>
        {
            var document = Parse("<!DOCTYPE html><style></style>" + string.Concat(Enumerable.Repeat("<div>", Depth)));
            var elements = document.QuerySelectorAll("div").Cast<Element>().ToArray();
            foreach (var levels in new[] { 1, 2, 8, 16, 32 })
            {
                var selector = Nest(format, "div", levels);
                document.QuerySelector("style")!.TextContent = selector + " { order: 1 } :has(" + selector + ") { flex-grow: 1 }";
                Assert.Equal(elements[levels..], document.QuerySelectorAll(selector).Cast<Element>());
                Assert.Equal(elements[levels..], elements.Where(element => element.Matches(selector)));
                Assert.Equal(elements[levels..], GetStyledElements("order"));
                Assert.Same(elements[^1], elements[^1].Closest(selector));

                // In the argument of :has(), the first compound selector of a selector is a descendant of the anchor
                Assert.Equal(format[^1] == ')' ? Depth - 1 : Depth - 2, GetStyledElements("flex-grow").Length);
            }

            // The styles after a change of the first element: its descendants have one matching ancestor less
            document.QuerySelector("style")!.TextContent = Nest(format, "div:not(.a)", 32) + " { order: 1 }";
            Assert.Equal(elements[32..], GetStyledElements("order"));
            elements[0].ClassName = "a";
            Assert.Equal(elements[33..], GetStyledElements("order"));
            elements[0].ClassName = "";
            Assert.Equal(elements[32..], GetStyledElements("order"));
            return true;

            Element[] GetStyledElements(string property) => [.. elements.Where(element => document.GetStyleEngine().GetStyle(element).GetComputedValue(property) == "1")];
        });

    }

    private static string Nest(string format, string selector, int levels)
    {
        for (var i = 0; i < levels; i++)
        {
            selector = format.Replace("{0}", selector, StringComparison.Ordinal);
        }

        return selector;
    }

    // When nothing matches, each level tries all the ancestors, and the innermost list all the ancestors of each of them: the
    // results are shared by the elements of the query, otherwise the time is the depth to the power of the number of levels (up to 4)
    [Theory]
    [InlineData(":is({0} div)")]
    [InlineData(":where({0} div)")]
    [InlineData(":is({0}) div")]
    [InlineData("div:not(:not({0} div))")]
    public void NestedPseudoClasses_WithoutMatch_ShareTheResultsOfTheQuery(string format)
    {
        const int Depth = 200;
        CpuTimeBudget.Run(format + " without match", TimeSpan.FromSeconds(5), () =>
        {
            var document = Parse("<!DOCTYPE html><style></style>");
            var elements = AppendChain(document.Body!, Depth);
            foreach (var levels in new[] { 2, 3, 5 })
            {
                var selector = Nest(format, ".missing div", levels);
                document.QuerySelector("style")!.TextContent = selector + " { order: 1 }";
                Assert.Empty(document.QuerySelectorAll(selector));
                Assert.Null(document.QuerySelector(selector));
                Assert.False(elements[^1].Matches(selector));
                Assert.Empty(GetStyledElements());

                // The results are not kept after a change
                elements[0].ClassName = "missing";
                Assert.Equal(elements[(levels + 1)..], document.QuerySelectorAll(selector).Cast<Element>());
                Assert.Equal(elements[(levels + 1)..], GetStyledElements());
                elements[0].ClassName = "";
                Assert.Empty(document.QuerySelectorAll(selector));
                Assert.Empty(GetStyledElements());
            }

            return true;

            Element[] GetStyledElements() => [.. elements.Where(element => document.GetStyleEngine().GetStyle(element).GetComputedValue("order") == "1")];
        });
    }

    /// <summary>Appends nested div elements, and returns them from the outermost one.</summary>
    private static Element[] AppendChain(Node parent, int depth)
    {
        var elements = new Element[depth];
        for (var i = 0; i < depth; i++)
        {
            elements[i] = parent.OwnerDocument!.CreateElement("div");
            parent.AppendChild(elements[i]);
            parent = elements[i];
        }

        return elements;
    }

    // The elements of a query share the results of the nested lists: the query matches the same elements as matches(), which
    // matches each element on its own
    [Fact]
    public void NestedPseudoClasses_SeveralElements()
    {
        var random = new Random(42);
        string[] names = ["div", "p", "i"];
        string[] selectors =
        [
            ":is(:is(.a div) div)", ":is(:is(:is(.a > div) div) p, :is(.b i) div)", ":not(:not(.a div) div)", "div:not(:is(.a p) i):not(:is(.b div) div)",
            ":is(:is(.a ~ div) ~ div)", ":is(:is(.a div) + p) i", ":has(:is(:is(.a div) div) p)", ":is(:has(> .b) div) :is(.a p)", ":nth-child(odd of :is(:is(.a div) div))",
            ":where(:not(:is(.a .b) div) p) :is(div, i)", ":is(:is(:is(.a.b div) div) div)",
        ];
        for (var iteration = 0; iteration < 5; iteration++)
        {
            var document = Parse("<!DOCTYPE html><style></style><body>");
            var elements = new List<Element> { document.Body! };
            for (var i = 0; i < 200; i++)
            {
#pragma warning disable CA5394 // The tree is reproducible (seeded), not secret
                var element = document.CreateElement(names[random.Next(names.Length)]);
                element.ClassName = random.Next(8) switch { 0 => "a", 1 => "b", 2 => "b a", _ => "" };
                elements[Math.Max(0, elements.Count - 1 - random.Next(4))].AppendChild(element);
#pragma warning restore CA5394
                elements.Add(element);
            }

            foreach (var selector in selectors)
            {
                var expected = document.QuerySelectorAll("*").Cast<Element>().Where(element => element.Matches(selector)).ToArray();
                Assert.Equal(expected, document.QuerySelectorAll(selector).Cast<Element>());
                Assert.Same(expected.FirstOrDefault(), document.QuerySelector(selector));
                document.QuerySelector("style")!.TextContent = selector + " { order: 1 }";
                Assert.Equal(expected, document.QuerySelectorAll("*").Cast<Element>().Where(element => document.GetStyleEngine().GetStyle(element).GetComputedValue("order") == "1"));
            }
        }
    }

    // The elements of a query share the last result of each combinator (see CombinatorResults): the query matches the same
    // elements as matches(), whatever the shape of the tree, and it does not use the results of the previous query
    [Fact]
    public void NestedPseudoClasses_QueriesAfterChanges()
    {
        var random = new Random(42);
        string[] selectors =
        [
            ".a div", ".a ~ div", ".a div ~ div", ".a ~ div div", ".b .a div > div", "div:not(.a div)", "div:not(.a ~ div)",
            "div:not(:not(.a div))", "div:not(:not(.a ~ div))", "div:not(:not(div:not(:not(.a div)) div))", "div:not(:not(div:not(:not(.a ~ div)) ~ div))",
            ":is(:is(.a ~ div) div)", ":is(:is(.a div) ~ div)", ":not(:is(.b ~ div) div) ~ .a", ":not(.a div, .b ~ div)", ":not(:not(:not(.a div)))", ":scope div:not(:scope > div div)",
            // More combinators than the results that are kept
            Nest("div:not(:not({0} div))", ".a", 40), Nest(":is({0} div, .b ~ div)", ".a", 20),
        ];
        foreach (var maxDistance in new[] { 1, 3, 40 })
        {
            var document = Parse("<!DOCTYPE html><body>");
            var elements = new List<Element> { document.Body! };
            for (var i = 0; i < 60; i++)
            {
                var element = document.CreateElement("div");
#pragma warning disable CA5394 // The tree is reproducible (seeded), not secret
                elements[Math.Max(0, elements.Count - 1 - random.Next(maxDistance))].AppendChild(element);
#pragma warning restore CA5394
                elements.Add(element);
            }

            foreach (var index in new[] { 1, 5, 30, 5, 1, 59 })
            {
                elements[index].ClassName = elements[index].ClassName switch { "" => "a", "a" => "b", _ => "" };
                foreach (var selector in selectors)
                {
                    var expected = document.QuerySelectorAll("*").Cast<Element>().Where(element => SelectorMatcher.Matches(SelectorList.Parse(selector), element, SelectorContext.ForDomApi(document)));
                    Assert.Equal(expected, document.QuerySelectorAll(selector).Cast<Element>());
                }
            }
        }
    }

    // The child and next-sibling combinators are matched by a loop, the other ones by nested calls (see SelectorMatcher.MatchFrom)
    [Theory]
    [InlineData(" > ", " > ")]
    [InlineData(" > ", " ")]
    [InlineData(" ", " > ")]
    [InlineData(" + ", " + ")]
    [InlineData(" + ", " ~ ")]
    [InlineData(" ~ ", " + ")]
    [InlineData(" + ", " > ")]
    [InlineData(" > ", " + ")]
    public void LongChainOfCombinators(string first, string second)
    {
        // Each element is on the right of the previous one: it matches the chains that are not longer than its position
        const int Count = 100;
        var document = Parse("<!DOCTYPE html><body>");
        var elements = new List<Element>();
        for (var i = 0; i < Count; i++)
        {
            var element = document.CreateElement("div");
            element.ClassName = "a";
            if (i == 0)
            {
                document.Body!.AppendChild(element);
            }
            else if ((i % 2 == 1 ? first : second) is " > " or " ")
            {
                elements[^1].AppendChild(element);
            }
            else
            {
                elements[^1].ParentNode!.AppendChild(element);
            }

            elements.Add(element);
        }

        foreach (var length in new[] { 2, 3, 31, 33, 34, 65, 66, 99 })
        {
            // The combinators before an element are the ones that created it: the first compound selector matches the first element
            var selector = string.Concat(Enumerable.Range(0, length).Select(i => (i == 0 ? "" : i % 2 == 1 ? first : second) + (i == 0 ? ".first" : ".a")));
            elements[0].ClassName = "a first";
            Assert.Contains(elements[length - 1], document.QuerySelectorAll(selector).Cast<Element>());
            Assert.Equal(elements.Where(element => element.Matches(selector)), document.QuerySelectorAll(selector).Cast<Element>());

            // Near misses
            elements[0].ClassName = "a";
            Assert.Empty(document.QuerySelectorAll(selector));
        }
    }

    [Theory]
    [InlineData("a", ".a", true)]
    [InlineData("a", ".A", false)]
    [InlineData("a", ".ab", false)]
    [InlineData("ab", ".a", false)]
    [InlineData("", ".a", false)]
    [InlineData(" ", ".a", false)]
    [InlineData(" a", ".a", true)]
    [InlineData("a\n", ".a", true)]
    [InlineData("b a", ".a", true)]
    [InlineData("b\tab", ".a", false)]
    [InlineData("a b", ".a.b", true)]
    [InlineData("a b", ".a\\ b", false)]
    [InlineData("a\u00A0b", ".a\u00A0b", true)]
    [InlineData("a\u00A0b", ".a", false)]
    public void Class_IsOneOfTheClassesOfTheAttribute(string value, string selector, bool expected)
    {
        foreach (var hasAttributeNode in new[] { false, true })
        {
            var document = Parse("<!DOCTYPE html><div><p></p></div>");
            var element = document.QuerySelector("p")!;
            element.SetAttribute("class", "a a b");
            Assert.True(element.Matches(".a"));
            element.SetAttribute("class", value);
            if (hasAttributeNode)
            {
                Assert.NotNull(element.GetAttributeNode("class"));
            }

            foreach (var text in new[] { selector, "p" + selector, "div > " + selector, "div " + selector, $":is({selector})", $":not(:not({selector}))" })
            {
                // (the second query uses the classes that the first one parsed)
                Assert.Equal(expected, document.QuerySelector(text) is not null);
                Assert.Equal(expected, element.Matches(text));
            }
        }
    }

    // A match of an ancestor (or of a previous sibling) is used for the elements after it: it is not used for the other elements
    [Theory]
    [InlineData("div:not(:not({0} div))")]
    [InlineData(":is({0} div)")]
    public void NestedPseudoClasses_MatchesOfAnotherBranch(string format)
    {
        var document = Parse("""
            <!DOCTYPE html><body>
            <div class=a><div><div><div id=x1><p><div id=x2></div></p></div></div></div></div>
            <div id=n1><div id=n2><div id=n3><div id=n4></div></div></div></div>
            <div class=a><p><div><p><div><p><div id=x3></div></p></div></p></div></p></div>
            """);
        var selector = Nest(format, ".a", 3);
        Assert.Equal(["x1", "x2", "x3"], document.QuerySelectorAll(selector).Cast<Element>().Select(element => element.Id));
        document.QuerySelector("#n1")!.ClassName = "a";
        Assert.Equal(["x1", "x2", "n4", "x3"], document.QuerySelectorAll(selector).Cast<Element>().Select(element => element.Id));
    }

    // The results of a nested list depend on the context: the ones of a context are not used for another one
    [Fact]
    public void NestedPseudoClasses_ContextsDoNotShareTheResults()
    {
        var document = Parse("<!DOCTYPE html>");
        var elements = AppendChain(document.Body!, 60);
        var scope = SelectorList.Parse(":is(:is(:is(:scope div) div) div)");
        var visited = SelectorList.Parse(":is(:is(:is(:visited div) div) div)");
        var host = SelectorParser.ParseSelector(":is(:is(:is(:host div) div) div)")!;
        elements[10].AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        var shadowRoot = elements[10].ShadowRoot!;
        var shadowElements = AppendChain(shadowRoot, 60);
        document.Body!.AppendChild(document.CreateElement("a")).AsElement!.SetAttribute("href", "#");
        var link = (Element)document.Body.LastChild!;
        var linkElements = AppendChain(link, 60);

        var entered = SelectorMatchingCache.Enter();
        try
        {
            // (more contexts than the number that is kept, matched twice in turn)
            for (var iteration = 0; iteration < 2; iteration++)
            {
                for (var i = 0; i < 40; i++)
                {
                    Assert.Equal(elements[(i + 3)..], GetMatches(scope, elements, new SelectorContext(elements[i])));
                    Assert.Empty(GetMatches(scope, elements, new SelectorContext(linkElements[i])));
                }

                Assert.Equal(linkElements[2..], GetMatches(visited, linkElements, new SelectorContext(document) { VisitedLink = link }));
                Assert.Empty(GetMatches(visited, linkElements, new SelectorContext(document)));
                Assert.Equal(shadowElements[2..], GetMatches(host, shadowElements, new SelectorContext(shadowRoot, elements[10])));
                Assert.Empty(GetMatches(host, shadowElements, new SelectorContext(shadowRoot)));
            }
        }
        finally
        {
            SelectorMatchingCache.Exit(entered);
        }

        static Element[] GetMatches(SelectorList selectors, Element[] elements, SelectorContext context) => [.. elements.Where(element => SelectorMatcher.Matches(selectors, element, context))];
    }

    [Fact]
    public void NestedPseudoClasses_ScopedRules()
    {
        // The closest scoping roots are tried first: the selector does not match for them, but it does for the first one
        var document = Parse("<!DOCTYPE html><style>@scope (.scope) { :is(:is(:is(:scope div) div) div) { order: 1 } }</style>");
        var elements = AppendChain(document.Body!, 60);
        for (var i = 5; i < 60; i += 2)
        {
            elements[i].ClassName = "scope";
        }

        Assert.Equal(elements[8..], elements.Where(element => document.GetStyleEngine().GetStyle(element).GetComputedValue("order") == "1"));
    }

    // The matching continues on another thread, which uses the same results
    [Fact]
    public void NestedPseudoClasses_ContinueOnANewStack()
    {
        const int Levels = 200;
        var document = Parse("<!DOCTYPE html>");
        var elements = AppendChain(document.Body!, Levels + 5);
        var matching = SelectorList.Parse(Nest(":is({0} div)", "div", Levels));
        var missing = SelectorList.Parse(Nest(":is({0} div)", ".missing", Levels));
        Element[]? matches = null;
        Element[]? missingMatches = null;
        var lastMatches = false;
        var thread = new Thread(() =>
        {
            matches = [.. document.QuerySelectorAll(matching).Cast<Element>()];
            missingMatches = [.. document.QuerySelectorAll(missing).Cast<Element>()];
            lastMatches = elements[^1].Matches(matching) && !elements[^1].Matches(missing);
        }, 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.Equal(elements[Levels..], matches);
        Assert.Empty(missingMatches!);
        Assert.True(lastMatches);
    }

    [Theory]
    [InlineData(":is(.a div)", "div", null, null)]
    [InlineData(":where(.a div, p > div.b)", "div", null, null)]
    [InlineData(":is(:where(i div.x) p div.x, div.x)", "div", null, "x")]
    [InlineData(":is(#i.a, p .b#i)", null, "i", null)]
    [InlineData("div:is(.a)", "div", null, "a")]
    [InlineData(":is(div:not(.a))", "div", null, null)]
    [InlineData(":is(*|div)", "div", null, null)]
    [InlineData(":is(div, ::before)", "div", null, null)] // the invalid selectors never match
    [InlineData(":is(div, p)", null, null, null)]
    [InlineData(":is(div, .a)", null, null, null)]
    [InlineData(":is(div, :hover)", null, null, null)]
    [InlineData(":is(DIV, div)", null, null, null)]
    [InlineData(":is(div) *", null, null, null)]
    [InlineData(":is()", null, null, null)]
    [InlineData(":not(div)", null, null, null)]
    [InlineData(":is(:not(div))", null, null, null)]
    [InlineData(":has(div)", null, null, null)]
    [InlineData(":nth-child(1 of div)", null, null, null)]
    public void Hints_SubjectOfIsAndWhere(string selector, string? localName, string? id, string? className)
    {
        var hints = SelectorList.Parse(selector).Selectors[0].Hints;
        Assert.Equal(localName, hints.SubjectLocalName);
        Assert.Equal(id, hints.SubjectId);
        Assert.Equal(className, hints.SubjectClass);
    }

    [Theory]
    [InlineData("<!DOCTYPE html>", ":is(BODY DIV)", 2)]
    [InlineData("<!DOCTYPE html>", ":is(body foreignObject)", 1)]
    [InlineData("<!DOCTYPE html>", ":is(body foreignobject)", 0)]
    [InlineData("<!DOCTYPE html>", ":is(body DIV, body div)", 2)]
    [InlineData("<!DOCTYPE html>", ":is(body .a)", 0)]
    [InlineData("<!DOCTYPE html>", ":is(body .A)", 1)]
    [InlineData("<!DOCTYPE html>", ":is(body #i, div #i)", 0)]
    [InlineData("<!DOCTYPE html>", ":is(|div)", 0)]
    [InlineData("<!DOCTYPE html>", ":is(*|div)", 2)]
    [InlineData("", ":is(BODY DIV)", 2)]
    [InlineData("", ":is(body .a)", 1)]
    [InlineData("", ":is(body .a, div .a):is(.A)", 1)]
    [InlineData("", ":is(body #i)", 1)]
    [InlineData("", ":is(body foreignobject)", 0)]
    public void Hints_AreMatchedLikeTheSelector(string doctype, string selector, int count)
    {
        var document = Parse(doctype + "<body><div class=A><div id=I><svg><foreignObject></foreignObject></svg></div></div>");
        var elements = document.QuerySelectorAll("*").Cast<Element>().ToArray();
        Assert.Equal(count, document.QuerySelectorAll(selector).Count);
        Assert.Equal(elements.Where(element => element.Matches(selector)), document.QuerySelectorAll(selector).Cast<Element>());
    }

    // The parsed selectors are cached for the process: the long ones are not kept
    [Fact]
    public void SelectorCache_LongSelectorsAreNotCached()
    {
        var document = Parse("<!DOCTYPE html><p id=a class=x></p>");
        var shortSelector = "p.x:not(#x" + Guid.NewGuid().ToString("N") + ")";
        var longSelector = "p.x:not(" + string.Join(", ", Enumerable.Range(0, SelectorCache.MaxCachedSelectorLength).Select(i => "#i" + i.ToString(CultureInfo.InvariantCulture))) + ")";
        Assert.Equal("a", document.QuerySelector(shortSelector)!.Id);
        Assert.Equal("a", document.QuerySelector(longSelector)!.Id);
        Assert.True(SelectorCache.IsCached(shortSelector));
        Assert.False(SelectorCache.IsCached(longSelector));
    }

    [Fact]
    public void FormPseudoClasses()
    {
        var document = Parse("<!DOCTYPE html><form><fieldset disabled><legend><input id=a></legend><input id=b></fieldset><input id=c required><input id=d type=checkbox checked><button id=e>x</button><button id=f>y</button></form>");
        Assert.Equal(["a", "c", "d", "e", "f"], document.QuerySelectorAll("input:enabled, button:enabled").Select(n => ((Element)n).Id));
        Assert.Equal(["b"], document.QuerySelectorAll("input:disabled").Select(n => ((Element)n).Id));
        Assert.Equal(["c"], document.QuerySelectorAll(":required").Select(n => ((Element)n).Id));
        Assert.Equal(["d", "e"], document.QuerySelectorAll(":default").Select(n => ((Element)n).Id));
        Assert.Equal(["d"], document.QuerySelectorAll(":checked").Select(n => ((Element)n).Id));
    }

    // The children of the fieldset are not walked for each control
    [Fact(DisableParallelization = true)]
    public void Disabled_ManyControlsInADisabledFieldset_MatchedInLinearTime()
    {
        const int Count = 200_000;
        var document = Parse("<!DOCTYPE html><fieldset disabled>" + string.Concat(Enumerable.Repeat("<input>", Count)) + "<legend><input id=a></legend><legend><input id=b></legend></fieldset>");
        var (disabled, enabled) = CpuTimeBudget.Run("Matching :disabled and :enabled in a fieldset of many controls", TimeSpan.FromSeconds(5), () =>
            (document.QuerySelectorAll("input:disabled").Count, document.QuerySelectorAll("input:enabled").Select(n => ((Element)n).Id).ToArray()));

        Assert.Equal(Count + 1, disabled);
        Assert.Equal(["a"], enabled);
    }

    // The children of the fieldset before its first legend are not walked for each control of the legend
    [Fact(DisableParallelization = true)]
    public void Disabled_ManyControlsInTheFirstLegendAfterManyChildren_MatchedInLinearTime()
    {
        const int Count = 100_000;
        var document = Parse("<!DOCTYPE html><fieldset disabled>" + string.Concat(Enumerable.Repeat("<div></div>", Count)) + "<legend>" + string.Concat(Enumerable.Repeat("<input>", Count)) + "</legend><legend><input id=b></legend></fieldset>");
        var fieldset = document.QuerySelector("fieldset")!;
        var counts = CpuTimeBudget.Run("Matching :disabled and :enabled in the first legend after many children", TimeSpan.FromSeconds(5), () =>
        {
            var enabled = document.QuerySelectorAll("input:enabled").Count;
            var disabled = document.QuerySelectorAll("input:disabled").Select(n => ((Element)n).Id).ToArray();

            // The first legend changes when the children of the fieldset change
            fieldset.InsertBefore(document.CreateElement("legend"), fieldset.FirstChild);
            var disabledInNewFirstLegend = document.QuerySelectorAll("input:disabled").Count;
            fieldset.RemoveChild(fieldset.FirstChild!);
            var enabledAfterRemoval = document.QuerySelectorAll("input:enabled").Count;
            return (Enabled: enabled, Disabled: disabled, DisabledInNewFirstLegend: disabledInNewFirstLegend, EnabledAfterRemoval: enabledAfterRemoval);
        });

        Assert.Equal(Count, counts.Enabled);
        Assert.Equal(["b"], counts.Disabled);
        Assert.Equal(Count + 1, counts.DisabledInNewFirstLegend);
        Assert.Equal(Count, counts.EnabledAfterRemoval);
    }

    // The default button of the form is not searched from the root for each button
    [Fact(DisableParallelization = true)]
    public void Default_ManySubmitButtons_MatchedInLinearTime()
    {
        const int Count = 150_000;
        var document = Parse("<!DOCTYPE html><div>" + string.Concat(Enumerable.Repeat("<p></p>", Count)) + "</div><form id=f></form><input type=checkbox id=c checked form=f><button id=b form=f></button>" + string.Concat(Enumerable.Repeat("<input type=submit form=f>", Count)));
        var (defaults, defaultsAfterChange) = CpuTimeBudget.Run("Matching :default with many submit buttons", TimeSpan.FromSeconds(5), () =>
        {
            var defaults = document.QuerySelectorAll(":default").Select(n => (Element)n).ToArray();
            document.GetElementById("b")!.SetAttribute("type", "button");
            return (defaults, document.QuerySelectorAll(":default").Select(n => (Element)n).ToArray());
        });

        Assert.Equal(["c", "b"], defaults.Select(element => element.Id));
        Assert.Equal(2, defaultsAfterChange.Length);
        Assert.Equal("submit", defaultsAfterChange[1].GetAttribute("type"));
    }

    [Fact]
    public void Checked_AttributeAddedAfterClick_DoesNotCheckTheRadio()
    {
        // click() makes the checkedness dirty, as in the browsers (Acid3 test 43): the checked attribute only sets the default
        var document = Parse("<!DOCTYPE html><input id=a type=radio name=r><input id=b type=radio name=r>");
        var a = (HtmlInputElement)document.GetElementById("a")!;
        var b = (HtmlInputElement)document.GetElementById("b")!;
        b.Click();
        a.Checked = true;
        b.SetAttribute("checked", "checked");
        Assert.Equal(["a"], document.QuerySelectorAll(":checked").Select(n => ((Element)n).Id));
        Assert.True(b.DefaultChecked);
    }

    [Fact]
    public void Disabled_OptionsOfADisabledSelect()
    {
        // An optgroup or option is disabled when its nearest ancestor select is disabled (by a fieldset too)
        var document = Parse("<!DOCTYPE html><fieldset disabled><select><optgroup id=a><option id=b></optgroup><option id=c></select></fieldset><select><option id=d></select>");
        Assert.Equal(["a", "b", "c"], document.QuerySelectorAll("optgroup:disabled, option:disabled").Select(n => ((Element)n).Id));
    }

    [Fact]
    public void Optional_InputToWhichRequiredDoesNotApply()
    {
        var document = Parse("<!DOCTYPE html><input id=a type=hidden required><input id=b required><input id=c>");
        Assert.Equal(["a", "c"], document.QuerySelectorAll(":optional").Select(n => ((Element)n).Id));
        Assert.Equal(["b"], document.QuerySelectorAll(":required").Select(n => ((Element)n).Id));
    }

    [Fact]
    public void ClassPrefix()
    {
        // https://drafts.csswg.org/selectors-5/#class-prefix (tentative): a class that starts with the prefix, followed by a
        // character that is not a hyphen
        var document = Parse("<!DOCTYPE html><div id=a class='x foo-bar'></div><div id=b class=foo--bar></div><div id=c class=foo-></div><div id=d class=FOO-bar></div>");
        Assert.Equal(["a"], document.QuerySelectorAll(".foo-*").Select(n => ((Element)n).Id));
        Assert.Equal(["b"], document.QuerySelectorAll(".foo--*").Select(n => ((Element)n).Id));

        var selector = SelectorParser.ParseSelector(".foo-*")!;
        Assert.Equal(".foo-*", selector.ToString());
        Assert.Equal(new Specificity(0, 1, 0), selector.Selectors[0].Specificity);
        Assert.Equal("foo-", Assert.IsType<ClassPrefixSelector>(selector.Selectors[0].Compounds[0].Selectors[0]).Prefix);

        // In quirks mode, the prefix is matched ASCII case-insensitively, like a class
        var quirks = Parse("<div class=FOO-bar></div><div class=Foo--bar></div>");
        Assert.Single(quirks.QuerySelectorAll(".foo-*"));
        Assert.Single(quirks.QuerySelectorAll(".FOO-*"));
    }

    [Fact]
    public void Heading_UsesTheHeadingOffset()
    {
        // https://html.spec.whatwg.org/multipage/sections.html#get-an-element's-computed-heading-level
        var document = Parse("<!DOCTYPE html><h1 id=a></h1><section headingoffset=2><h1 id=b></h1><div headingreset headingoffset=1><h2 id=c></h2></div></section><div headingoffset=8><h6 id=d></h6></div>");
        Assert.Equal(["a"], document.QuerySelectorAll(":heading(1)").Select(n => ((Element)n).Id));
        Assert.Equal(["b", "c"], document.QuerySelectorAll(":heading(3)").Select(n => ((Element)n).Id));
        Assert.Equal(["d"], document.QuerySelectorAll(":heading(9)").Select(n => ((Element)n).Id)); // the level is at most 9
        Assert.Equal(4, document.QuerySelectorAll(":heading").Count);
    }

    [Fact]
    public void AttributeCaseInsensitivity_ComparesTheNonAsciiCharactersExactly()
    {
        // The i flag compares the values ASCII case-insensitively: the other characters (here, a combining diaeresis) are
        // compared exactly
        var diaeresis = (char)0x0308;
        var document = Parse("<!DOCTYPE html><div id=a></div><div id=b></div>");
        document.GetElementById("a")!.SetAttribute("foo", "A" + diaeresis);
        document.GetElementById("b")!.SetAttribute("foo", ((char)0x00C4).ToString());
        Assert.Equal(["a"], document.QuerySelectorAll("[foo='a" + diaeresis + "' i]").Select(n => ((Element)n).Id));
        Assert.Empty(document.QuerySelectorAll("[foo='" + (char)0x00E4 + "' i]"));
        Assert.Equal("[att]", SelectorParser.ParseSelector("[|att]")!.ToString());
    }

    [Fact]
    public void AttributeName_IsCaseInsensitiveOnHtmlElementsWhateverTheNamespace()
    {
        var document = Parse("<!DOCTYPE html><div id=a></div><div id=b></div>");
        document.GetElementById("a")!.SetAttributeNS("http://www.example.org/ns", "title", "");
        document.GetElementById("b")!.SetAttributeNS("http://www.example.org/ns", "TITLE", "");
        Assert.Equal(["a"], document.QuerySelectorAll("[*|TiTlE]").Select(n => ((Element)n).Id));
    }

    [Fact]
    public void Lang_SubtagsLongerThan8CharactersAreNotLanguageTags()
    {
        var document = Parse("<!DOCTYPE html><div id=a lang=fr-standard></div><div id=b lang=fr-ninechars></div>");
        Assert.Equal(["a"], document.QuerySelectorAll(":lang(fr)").Select(n => ((Element)n).Id));
    }

    [Fact]
    public void PlaceholderShown_EmptyPlaceholder()
    {
        var document = Parse("<!DOCTYPE html><input id=a placeholder><input id=b placeholder value=x><input id=c>");
        Assert.Equal(["a"], document.QuerySelectorAll(":placeholder-shown").Select(n => ((Element)n).Id));
    }

    [Fact]
    public void Dir()
    {
        var document = Parse("<!DOCTYPE html><div id=a dir=rtl><span id=b></span></div><div id=c dir=auto>" + (char)0x05D0 + "</div><bdi id=d>x</bdi><input id=e type=tel>");
        Assert.Equal(["a", "b", "c"], document.QuerySelectorAll(":dir(rtl)").Select(n => ((Element)n).Id));
        Assert.True(document.GetElementById("d")!.Matches(":dir(ltr)"));
        Assert.True(document.GetElementById("e")!.Matches(":dir(ltr)"));
    }

    [Fact]
    public void Dir_AutoUsesTheValueOfTheControl()
    {
        // https://html.spec.whatwg.org/multipage/dom.html#auto-directionality: the value, not the value content attribute
        var document = Parse("<!DOCTYPE html><input id=input dir=auto value=ltr><textarea id=textarea dir=auto>ltr</textarea>");
        var input = (HtmlInputElement)document.GetElementById("input")!;
        var textArea = (HtmlTextAreaElement)document.GetElementById("textarea")!;
        input.Value = ((char)0x05D0).ToString();
        textArea.Value = ((char)0x05D0).ToString();
        Assert.True(input.Matches(":dir(rtl)"));
        Assert.True(textArea.Matches(":dir(rtl)"));
        Assert.Equal("ltr", input.GetAttribute("value"));
    }

    [Theory]
    [InlineData("en", "en", true)]
    [InlineData("en", "EN-us", true)]
    [InlineData("en", "eng", false)]
    [InlineData("en-US", "en-Latn-US", true)]
    [InlineData("en-US", "en-x-US", false)] // the subtags after a singleton are not skipped
    [InlineData("en-x-US", "en-x-US", true)]
    [InlineData("en-US", "en", false)]
    [InlineData("*-US", "en-US", true)]
    [InlineData("*-US", "US", false)]
    [InlineData("en-*-US", "en-US", true)]
    [InlineData("en-*", "en", true)]
    [InlineData("de-Latn-DE", "de-Latn-1996-DE-x", true)]
    [InlineData("de-Latn-DE", "de-DE-Latn", false)]
    [InlineData("en-", "en", false)]
    [InlineData("en-", "en-", true)]
    [InlineData("en--US", "en--US", true)]
    [InlineData("en--US", "en-US", false)]
    [InlineData("en-US", "en--US", true)]
    [InlineData("en-US", "en-ninechars-US", false)]
    [InlineData("*", "en", true)]
    [InlineData("*", "", false)]
    [InlineData("", "", true)]
    [InlineData("", "en", false)]
    public void Lang_MatchesTheSubtags(string range, string language, bool expected)
    {
        var document = Parse("<!DOCTYPE html><div id=a><span></span></div>");
        document.GetElementById("a")!.SetAttribute("lang", language);
        var selector = $"span:lang(\"{range}\")";
        Assert.Equal(expected ? 1 : 0, document.QuerySelectorAll(selector).Count);
        Assert.Equal(expected, document.QuerySelector("span")!.Matches(selector));
    }

    // The language was split for each element: 16,000 elements and subtags allocated 12 GB
    [Fact(DisableParallelization = true)]
    public void Lang_ManyElementsWithALongLanguage_MatchedInLinearTime()
    {
        const int Count = 20_000;
        var document = Parse("<!DOCTYPE html><html lang='en-" + string.Concat(Enumerable.Repeat("abcdefgh-", Count)) + "x'>" + string.Concat(Enumerable.Repeat("<p>x", Count)) + "<p id=a lang=fr>");
        var (counts, allocated) = CpuTimeBudget.Run("Matching :lang() with a long language", TimeSpan.FromSeconds(5), () =>
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            int[] result = [document.QuerySelectorAll("p:lang(zh)").Count, document.QuerySelectorAll("p:lang(zh-Hant)").Count, document.QuerySelectorAll("p:lang(en-abcdefgh, fr)").Count];
            return (result, GC.GetAllocatedBytesForCurrentThread() - before);
        });

        Assert.Equal([0, 0, Count + 1], counts);
        Assert.True(allocated < 100_000_000, $"{allocated} bytes allocated");
    }

    // The ancestors were walked for each element
    [Fact(DisableParallelization = true)]
    public void InheritedStates_DeeplyNestedElements_MatchedInLinearTime()
    {
        const int Depth = 200_000;
        var document = Parse("<!DOCTYPE html><style></style><div id=root lang=fr dir=rtl contenteditable></div>");
        var root = document.GetElementById("root")!;
        var parent = root;
        for (var i = 0; i < Depth; i++)
        {
            var child = document.CreateElement("b");
            parent.AppendChild(child);
            parent = child;
        }

        var counts = CpuTimeBudget.Run("Matching the inherited states of deeply nested elements", TimeSpan.FromSeconds(5), () => (int[])
        [
            document.QuerySelectorAll("b:lang(fr)").Count,
            document.QuerySelectorAll("b:dir(rtl)").Count,
            document.QuerySelectorAll("b:read-write").Count,
            document.QuerySelectorAll("b:read-only").Count,
        ]);
        Assert.Equal([Depth, Depth, Depth, 0], counts);

        // A change of an ancestor is visible in the next query
        root.SetAttribute("lang", "en");
        root.SetAttribute("dir", "ltr");
        root.RemoveAttribute("contenteditable");
        Assert.Empty(document.QuerySelectorAll("b:lang(fr)"));
        Assert.Empty(document.QuerySelectorAll("b:dir(rtl)"));
        Assert.Equal(Depth, document.QuerySelectorAll("b:read-only").Count);
    }

    [Fact]
    public void ReadWrite_InheritsThroughTheEditableContent()
    {
        var document = Parse("""
            <!DOCTYPE html>
            <div id=a><i id=b></i></div>
            <div id=c contenteditable><i id=d><svg id=e><foreignObject id=f><i id=g></i></foreignObject></svg></i>
              <div id=h contenteditable=false><i id=i></i><i id=j contenteditable=plaintext-only><i id=k></i></i></div>
              <div id=l inert><i id=m></i></div>
            </div>
            """);
        Assert.Equal(["c", "d", "g", "j", "k"], document.QuerySelectorAll("[id]:read-write").Select(n => ((Element)n).Id));
        foreach (var element in document.QuerySelectorAll("[id]").Cast<Element>())
        {
            Assert.Equal(element.Matches(":read-write"), document.QuerySelectorAll(":read-write").Contains(element));
        }
    }

    [Fact]
    public void ReadWrite_DesignMode_UpdatesTheStyles()
    {
        using var scope = new BrowsingContextScope();
        var document = scope.Create().Navigate("https://example.com/", _ => "<!doctype html><style>p:read-write { order: 1 }</style><p>x</p>");
        var paragraph = document.QuerySelector("p")!;
        Assert.Equal("0", document.DefaultView!.GetComputedStyle(paragraph).GetPropertyValue("order"));
        document.DesignMode = "on";
        Assert.Equal("1", document.DefaultView!.GetComputedStyle(paragraph).GetPropertyValue("order"));
        document.DesignMode = "off";
        Assert.Equal("0", document.DefaultView!.GetComputedStyle(paragraph).GetPropertyValue("order"));
    }

    // The value was compared at each position of the attribute: 512,000 characters took more than 10 seconds
    [Theory(DisableParallelization = true)]
    [InlineData("")]
    [InlineData(" i")]
    public void AttributeOperators_LongPeriodicValue_MatchedInLinearTime(string flag)
    {
        const int Length = 1_000_000;
        var document = Parse("<!DOCTYPE html><p>");
        document.QuerySelector("p")!.SetAttribute("title", new string('a', Length) + "c" + new string('a', Length));
        var half = new string('a', Length / 2);
        string[] selectors =
        [
            $"[title*='{half}b']", $"[title*='b{half}']", $"[title*='{half}b{half}']", $"[title*='{half}c{half}']",
            $"[title^='{half}b']", $"[title$='b{half}']", $"[title~='{half}']", $"[title|='{half}']", $"[title='{half}']",
        ];
        var counts = CpuTimeBudget.Run("Matching a long periodic value" + flag, TimeSpan.FromSeconds(5), () => selectors.Select(selector => document.QuerySelectorAll(selector.Replace("]", flag + "]", StringComparison.Ordinal)).Count).ToArray());
        Assert.Equal([0, 0, 0, 1, 0, 0, 0, 0, 0], counts);
    }

    [Fact]
    public void AttributeSubstring_IsTheOneOfTheSimpleSearch()
    {
        // The letters whose uppercase or lowercase forms are the ones of ASCII letters in Unicode (the Kelvin sign, the long s, the
        // dotless i) are different letters, and the characters next to the letters in ASCII have no case
        const string Alphabet = "aAbB@`[{kK\u212As\u017F\u0131";
#pragma warning disable CA5394 // The inputs are reproducible (seeded), not secret
        var random = new Random(42);
        for (var i = 0; i < 20_000; i++)
        {
            var alphabet = Alphabet.AsSpan(0, random.Next(2, Alphabet.Length + 1));
            var text = random.GetString(alphabet, random.Next(0, 200));
            var value = random.Next(3) == 0 || text.Length == 0 ? random.GetString(alphabet, random.Next(1, 60)) : text[random.Next(text.Length)..];
            if (random.Next(2) == 0)
            {
                value = string.Concat(value.Select(c => char.IsAsciiLetter(c) && random.Next(2) == 0 ? (char)(c ^ 0x20) : c));
            }

            Assert.Equal(text.Contains(value, StringComparison.Ordinal), SubstringSearch.Contains(text, value, ignoreAsciiCase: false));
            Assert.Equal(InfraAscii.ToAsciiLowercase(text).Contains(InfraAscii.ToAsciiLowercase(value), StringComparison.Ordinal), SubstringSearch.Contains(text, value, ignoreAsciiCase: true));
        }
#pragma warning restore CA5394
    }
}
