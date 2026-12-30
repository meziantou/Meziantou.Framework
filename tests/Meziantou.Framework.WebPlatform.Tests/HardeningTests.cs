using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Css.Selectors;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Formatting;

namespace Meziantou.Framework.WebPlatform.Tests;

/// <summary>Pathological inputs (deep nesting, many siblings) found by fuzzing: no stack overflow and no quadratic behavior.</summary>
public sealed class HardeningTests
{
    private const int Depth = 100_000;

    [Theory]
    [InlineData("a{")]
    [InlineData("(")]
    [InlineData("[")]
    [InlineData("f(")]
    public void Css_DeeplyNestedBlocks_DoNotOverflowTheStack(string block)
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("a { b: " + string.Concat(Enumerable.Repeat(block, Depth)));
        sheet.ReplaceSync(string.Concat(Enumerable.Repeat(block, Depth)));

        var element = HtmlDocumentParser.ParseDocument("").CreateElement<HtmlElement>("div");
        element.Style.CssText = "color: " + string.Concat(Enumerable.Repeat(block, Depth));
    }

    [Fact]
    public void Css_BlocksDeeperThanTheLimit_HaveNoContent()
    {
        var values = CssParser.ParseListOfComponentValues(new string('(', CssParser.MaxNestingDepth + 10) + "a" + new string(')', CssParser.MaxNestingDepth + 10) + " b");

        var depth = 0;
        var block = (CssSimpleBlock)values[0];
        while (block.Value is [CssSimpleBlock child])
        {
            block = child;
            depth++;
        }

        Assert.Equal(CssParser.MaxNestingDepth, depth);
        Assert.Empty(block.Value);

        // The tokens after the skipped blocks are parsed
        Assert.Equal("b", ((CssPreservedToken)values[^1]).Value);
    }

    [Theory]
    [InlineData("(width > calc(1px", " * 1", "))")]
    [InlineData("(width < calc(1px", " + 1px", "))")]
    [InlineData("(width > calc(1px", " - 1px", " + 1px * 1 * 1))")]
    public void MediaQuery_LongCalcExpression_DoesNotOverflowTheStack(string start, string operation, string end)
    {
        // Each operator is a level of the tree of the expression
        var query = start + string.Concat(Enumerable.Repeat(operation, Depth)) + end;
        Assert.True(MediaQueryEvaluator.Matches(query, MediaEnvironment.Default));
    }

    [Theory]
    [InlineData(":is(")]
    [InlineData(":not(")]
    [InlineData(":has(")]
    [InlineData(":nth-child(2n of ")]
    public void Selectors_DeeplyNested_DoNotOverflowTheStack(string pseudoClass)
    {
        var document = HtmlDocumentParser.ParseDocument("<p>a</p>");
        var exception = Record.Exception(() => document.QuerySelectorAll(string.Concat(Enumerable.Repeat(pseudoClass, Depth)) + "p"));
        Assert.True(exception is null or DomException, exception?.ToString());
    }

    [Fact(Timeout = 60_000)]
    public async Task Css_DeeplyNestedRulesWithSeveralNestingSelectors_HaveTheirSpecificityComputedInLinearTime()
    {
        await Task.Yield();

        // Each nesting selector stands for the two selectors of its parent rule: the specificity is computed once per rule
        const int NestingDepth = 40;
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync(".a {" + string.Concat(Enumerable.Repeat("& b, & {", NestingDepth)) + "color: red" + new string('}', NestingDepth + 1));

        var collector = new CascadeRuleCollector(new MediaEnvironment(), CascadeOrigin.Author, treeRoot: null);
        collector.AddStyleSheet(sheet, baseUrl: null);
        collector.Complete();
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();

        var rule = (CssStyleRule)sheet.CssRules[0]!;
        for (var i = 0; i < NestingDepth; i++)
        {
            rule = (CssStyleRule)rule.CssRules[0]!;
        }

        Assert.Equal(new Specificity(0, 1, NestingDepth), rule.Selectors.Selectors[0].Specificity);
        Assert.Equal(new Specificity(0, 1, NestingDepth - 1), rule.Selectors.Selectors[1].Specificity);
    }

    [Fact(Timeout = 60_000)]
    public async Task Css_DeeplyNestedRulesWithSeveralNestingSelectors_HaveTheirInvalidationFeaturesCollectedInLinearTime()
    {
        await Task.Yield();

        // Each nesting selector stands for the two selectors of its parent rule: the features of a parent selector list are
        // collected once per scope
        const int NestingDepth = 40;
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync(".a {" + string.Concat(Enumerable.Repeat("& b, & {", NestingDepth)) + "color: red" + new string('}', NestingDepth + 1));

        var collector = new CascadeRuleCollector(new MediaEnvironment(), CascadeOrigin.Author, treeRoot: null);
        collector.AddStyleSheet(sheet, baseUrl: null);
        var features = StyleInvalidationFeatures.Create(collector.Complete());
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();

        Assert.Equal(InvalidationScope.Self | InvalidationScope.Subtree, features.GetClassScope("a"));
    }

    [Fact(Timeout = 60_000)]
    public async Task Selectors_DeeplyNestedRulesWithSeveralNestingSelectors_AreMatchedInPolynomialTime()
    {
        await Task.Yield();

        // Each "& &" matches the selector of the parent rule against the element and its ancestors: the results are
        // remembered during a match, otherwise the work doubles at each level
        const int NestingDepth = 40;
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("div {" + string.Concat(Enumerable.Repeat("& & {", NestingDepth)) + "color: red" + new string('}', NestingDepth + 1));

        var collector = new CascadeRuleCollector(new MediaEnvironment(), CascadeOrigin.Author, treeRoot: null);
        collector.AddStyleSheet(sheet, baseUrl: null);
        collector.Complete();

        var rule = (CssStyleRule)sheet.CssRules[0]!;
        for (var i = 0; i < NestingDepth; i++)
        {
            rule = (CssStyleRule)rule.CssRules[0]!;
        }

        // The selector of the innermost rule matches the divs that have at least NestingDepth div ancestors
        var document = HtmlDocumentParser.ParseDocument(string.Concat(Enumerable.Repeat("<div>", NestingDepth + 1)));
        var divs = document.QuerySelectorAll<Element>("div");
        var selector = rule.Selectors.Selectors[0];
        Assert.True(SelectorMatcher.MatchesComplex(selector, divs[NestingDepth], document));
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.False(SelectorMatcher.MatchesComplex(selector, divs[NestingDepth - 1], document));
    }

    // The parser keeps 256 levels of nested blocks, and the rules and the selectors are parsed, matched and serialized by
    // recursion: the levels do not fit in a small stack
    [Theory]
    [InlineData("@media all {", "p { width: 7px }", "}", true)]
    [InlineData("@supports (width: 1px) {", "p { width: 7px }", "}", true)]
    [InlineData("@container (width > 0px) {", "p { width: 7px }", "}", false)]
    [InlineData("@layer a {", "p { width: 7px }", "}", true)]
    [InlineData("@scope (p) {", ":scope { width: 7px }", "}", false)]
    [InlineData("@scope {", "p { width: 7px }", "}", false)]
    [InlineData("p {", "width: 7px", "}", false)]
    [InlineData("& {", "width: 7px", "}", false)]
    [InlineData(":is(", "p", ")", true)]
    [InlineData(":not(", "p", ")", true)]
    [InlineData(":nth-child(n of ", "p", ")", true)]
    [InlineData(":where(*, ", "p", ")", true)]
    [InlineData(":host(", "p", ")", false)]
    [InlineData("::slotted(", "p", ")", false)]
    [InlineData(":is(:is(:is(:is(:is(:is(:is(:is(:is(:is(p, &)))))))))) {", "width: 7px", "}", true)]
    public void Css_DeeplyNestedRulesAndSelectors_DoNotOverflowTheStack(string before, string innermost, string after, bool applies)
    {
        foreach (var levels in new[] { 10, 240, Depth })
        {
            var css = string.Concat(Enumerable.Repeat(before, levels)) + innermost + string.Concat(Enumerable.Repeat(after, levels));
            if (after == ")")
            {
                css += " { width: 7px }";
            }

            string? width = null;
            string? text = null;
            var thread = new Thread(() =>
            {
                var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><style>" + css + "</style><p>");
                var p = document.QuerySelector("p")!;
                _ = document.GetStyleEngine().GetStyle(p).GetComputedValue("width");

                // The features of the selectors tell which styles the change invalidates
                p.ClassName = "a";
                width = document.GetStyleEngine().GetStyle(p).GetComputedValue("width");
                text = string.Concat(document.StyleSheets[0]!.CssRules.Select(rule => rule.CssText));
            }, 512 * 1024);
            thread.Start();
            thread.Join();

            Assert.NotNull(text);
            if (applies && levels <= 240)
            {
                Assert.Equal("7px", width);
            }
        }
    }

    [Theory(DisableParallelization = true)]
    [InlineData("")]
    [InlineData("container: n3999 / inline-size")]
    [InlineData("container: n0 n1 n2 n3 n4 n5 n6 n7 n8 n9 n10 n11 n12 n13 n14 n15 n16 n17 n18 n19 n20 n21 n22 n23 n24 n25 n26 n27 n28 n29 n3999 / inline-size")]
    public void Css_ManyNamedContainerQueries_AreEvaluatedInLinearTime(string container)
    {
        const int QueryCount = 4000;
        var html = $"<style>#c {{ {container} }}" + string.Concat(Enumerable.Range(0, QueryCount).Select(i => $"@container n{i.ToString(CultureInfo.InvariantCulture)} {{ .c {{ --v: {i.ToString(CultureInfo.InvariantCulture)} }} }}"))
            + "</style><div id=c>" + string.Concat(Enumerable.Repeat("<div><p class=c></p></div>", 500));
        CpuTimeBudget.Run("Evaluating the queries", TimeSpan.FromSeconds(3), () =>
        {
            var document = HtmlDocumentParser.ParseDocument(html);
            foreach (var element in document.QuerySelectorAll<Element>("p"))
            {
                Assert.Equal(container.Length > 0 ? "3999" : null, document.GetStyleEngine().GetStyle(element).GetCustomPropertyValue("--v"));
            }

            return true;
        });
    }

    // The boxes whose contents are fragmented apart (the items of a row, the boxes with a definite block size) are visited by recursion
    [Theory]
    [InlineData("display: flex; flex-direction: column", true)]
    [InlineData("display: flex", true)]
    [InlineData("display: grid", true)]
    [InlineData("display: grid", false)]
    [InlineData("display: table", true)]
    [InlineData("height: 50px", true)]
    [InlineData("display: grid; box-decoration-break: clone", true)]
    public void Layout_DeeplyNestedParallelFlows_DoNotOverflowTheStack(string style, bool prints)
    {
        var html = $"<!DOCTYPE html><style>i {{ {style} }}</style><div style='columns: 2'>" + string.Concat(Enumerable.Repeat("<i>", 500)) + string.Concat(Enumerable.Repeat("a<br>", 100));
        var hasContent = false;
        var thread = new Thread(() =>
        {
            using var contexts = new BrowsingContextScope();
            var document = contexts.Create(new BrowsingContextOptions()).Navigate("https://example.com/", _ => html);
            if (prints)
            {
                using var session = document.BeginPrint(new() { PageWidth = 400, PageHeight = 275 });
                hasContent = session.GetPages().Count > 1;
            }
            else
            {
                hasContent = ((HtmlElement)document.QuerySelector("div")!).OffsetHeight > 0;
            }
        }, 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.True(hasContent);
    }

    [Theory]
    [InlineData("@container ", "((width > 0px) or ", "(width > 0px)")]
    [InlineData("@container style", "((--a: 1) and ", "(--a: 1)")]
    [InlineData("@supports ", "((width: 1px) and ", "(width: 1px)")]
    [InlineData("@supports selector", "(:is", "(p)")]
    [InlineData("@media ", "((width > 0px) and ", "(width > 0px)")]
    public void Css_DeeplyNestedConditions_DoNotOverflowTheStack(string rule, string before, string innermost)
    {
        foreach (var levels in new[] { 10, 240, Depth })
        {
            var css = rule + string.Concat(Enumerable.Repeat(before, levels)) + innermost + new string(')', levels) + " { p { width: 7px } }";
            string? text = null;
            var thread = new Thread(() =>
            {
                var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><style>" + css + "</style><p>");
                _ = document.GetStyleEngine().GetStyle(document.QuerySelector("p")!).GetComputedValue("width");
                text = string.Concat(document.StyleSheets[0]!.CssRules.Select(rule => rule.CssText));
            }, 512 * 1024);
            thread.Start();
            thread.Join();

            Assert.NotNull(text);
        }
    }

    [Theory]
    [InlineData("", "p ~ ", "p { width: 7px }", 300_000)]
    [InlineData("", "p + ", "p { width: 7px }", 300_000)]
    [InlineData("@function --f() { result: 1px; ", "--a{0}: 1px; ", "}", 50_000)]
    [InlineData("@property --a { inherits: false; ", "--a{0}: 1px; ", "}", 50_000)]
    public void Css_LongRules_AreProcessedInLinearTime(string before, string repeated, string after, int count)
    {
        var css = before + string.Concat(Enumerable.Range(0, count).Select(i => repeated.Replace("{0}", i.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))) + after;
        CpuTimeBudget.Run("a long rule", TimeSpan.FromSeconds(15), () =>
        {
            var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><style>" + css + "</style><p><b></b>");
            var element = document.QuerySelector("p")!;
            var width = document.GetStyleEngine().GetStyle(element).GetComputedValue("width");
            element.SetAttribute("class", "a");
            Assert.Equal("auto", document.GetStyleEngine().GetStyle(element).GetComputedValue("width"));
            return width;
        });
    }

    // The colors are parsed, serialized and computed by recursion
    [Theory]
    [InlineData("color", "color-mix(in srgb, ", "blue", ", blue)", "color(srgb 0 0 1)")]
    [InlineData("color", "rgb(from ", "blue", " r g b)", "color(srgb 0 0 1)")]
    [InlineData("color", "light-dark(", "blue", ", red)", "rgb(0, 0, 255)")]
    [InlineData("width", "attr(data-a type(<length>), ", "7px", ")", null)]
    [InlineData("width", "calc(1px + ", "7px", ")", null)]
    public void Css_NestedValueFunctions_DoNotOverflowTheStack(string property, string before, string innermost, string after, string? expected)
    {
        foreach (var levels in new[] { 10, 240, Depth })
        {
            var value = string.Concat(Enumerable.Repeat(before, levels)) + innermost + string.Concat(Enumerable.Repeat(after, levels));
            string? computed = null;
            var thread = new Thread(() =>
            {
                var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><p style=\"" + property + ": " + value + "\">");
                var element = document.QuerySelector<HtmlElement>("p")!;
                _ = element.Style.CssText;
                computed = document.GetStyleEngine().GetStyle(element).GetComputedValue(property);
            }, 512 * 1024);
            thread.Start();
            thread.Join();

            Assert.NotNull(computed);
            if (levels <= 240 && expected is not null)
            {
                Assert.Equal(expected, computed);
            }
        }
    }

    [Fact]
    public void Selectors_LongChainOfCompounds_DoNotOverflowTheStack()
    {
        var siblings = HtmlDocumentParser.ParseDocument(string.Concat(Enumerable.Repeat("<i></i>", Depth)));
        Assert.True(siblings.Body!.LastElementChild!.Matches(string.Join('+', Enumerable.Repeat("i", Depth))));
        Assert.True(siblings.Body.LastElementChild.Matches(string.Join('~', Enumerable.Repeat("i", Depth))));
        Assert.False(siblings.Body.LastElementChild.Matches(string.Join('+', Enumerable.Repeat("i", Depth + 1))));
        Assert.True(siblings.Body.FirstElementChild!.Matches(":has(" + string.Concat(Enumerable.Repeat("+ i", Depth - 1)) + ")"));

        var nested = HtmlDocumentParser.ParseDocument(string.Concat(Enumerable.Repeat("<div>", Depth)) + "<p>");
        var leaf = nested.QuerySelector("p")!;
        Assert.True(leaf.Matches(string.Concat(Enumerable.Repeat("div > ", Depth)) + "p"));
        Assert.False(leaf.Matches(string.Concat(Enumerable.Repeat("div > ", Depth + 1)) + "p"));
        Assert.True(nested.Body!.Matches(":has(" + string.Concat(Enumerable.Repeat("> div ", Depth)) + "> p)"));
        Assert.False(nested.Body.Matches(":has(" + string.Concat(Enumerable.Repeat("> div ", Depth + 1)) + "> p)"));
    }

    [Fact]
    public void Html_DeeplyNestedElements_AreSerializedAndFormatted()
    {
        var document = HtmlDocumentParser.ParseDocument(string.Concat(Enumerable.Repeat("<div>", Depth)));

        Assert.Equal((Depth * 11) + 39, document.DocumentElement!.OuterHtml.Length);
        Assert.Equal(Depth * 11, document.Body!.ToHtml(new HtmlMinifyFormatter()).Length - "<body></body>".Length);

        // The indentation is limited: the output is linear in the size of the input
        var pretty = document.ToHtml(new HtmlPrettyFormatter());
        Assert.InRange(pretty.Length, Depth * 11, Depth * 11 * 30);
    }

    [Theory]
    [InlineData("", "a\0", "a")]
    [InlineData("", "a</x>", "a")]
    [InlineData("<svg>", "a\0", "a�")]
    public void Html_TextOfManyCharacterTokens_IsAppendedInLinearTime(string prefix, string unit, string text)
    {
        // Each NULL character and each ignored tag ends a character token: the characters of the next token are appended to the
        // same text node (copying its data for each token took minutes)
        const int Count = 200_000;
        var html = prefix + string.Concat(Enumerable.Repeat(unit, Count));
        var expected = string.Concat(Enumerable.Repeat(text, Count));

        var fragment = new HtmlDocumentParser().ParseFragment(html, HtmlDocumentParser.ParseDocument("").Body!);
        var fragmentParent = prefix.Length == 0 ? fragment : fragment.FirstChild!;
        Assert.Equal(expected, Assert.IsType<Text>(Assert.Single(fragmentParent.ChildNodes)).Data);

        var body = HtmlDocumentParser.ParseDocument(html).Body!;
        var documentParent = prefix.Length == 0 ? body : body.FirstChild!;
        Assert.Equal(expected, Assert.IsType<Text>(Assert.Single(documentParent.ChildNodes)).Data);
    }

    [Fact]
    public void Html_ManyAttributes_DuplicatesAreFoundInLinearTime()
    {
        // The tokenizer compared the name of each attribute with the previous ones (quadratic in the number of attributes):
        // the duplicates after the first attributes are found with a set
        const int Count = 80_000;
        var html = "<p " + string.Join(' ', Enumerable.Range(0, Count).Select(i => $"a{i}=1")) + " a0=2 a20=2 a79999=2 b=3>";

        var errors = 0;
        var element = HtmlDocumentParser.ParseDocument(html, new HtmlParserOptions { ParseErrorHandler = error => errors += error.Code is "duplicate-attribute" ? 1 : 0 }).QuerySelector("p")!;
        Assert.Equal(3, errors);
        Assert.Equal(Count + 1, element.AttributeCount);
        Assert.Equal("1", element.GetAttribute("a0"));
        Assert.Equal("1", element.GetAttribute("a20"));
        Assert.Equal("1", element.GetAttribute("a79999"));
        Assert.Equal("3", element.GetAttribute("b"));

        // The set of the names is cleared for the next tag
        var second = (Element)HtmlDocumentParser.ParseDocument(html + "<p a0=1 a1=1 a2=1 a3=1 a4=1 a5=1 a6=1 a7=1 a8=1 a9=1 a10=1 a11=1 a12=1 a13=1 a14=1 a15=1 a16=1 a20=4 a79999=4>").QuerySelectorAll("p")[1];
        Assert.Equal("4", second.GetAttribute("a20"));
        Assert.Equal("4", second.GetAttribute("a79999"));
    }

    [Theory(Timeout = 60_000)]
    [InlineData("", "")]
    [InlineData("<textarea>", "")]
    [InlineData("<style>", "")]
    [InlineData("<script>", "")]
    [InlineData("<plaintext>", "")]
    [InlineData("<p a", ">")]
    [InlineData("<p a=\"", "\">")]
    [InlineData("<p a='", "'>")]
    [InlineData("<p a=", ">")]
    [InlineData("<!--", "-->")]
    [InlineData("<p", ">")]
    public async Task Html_ManyCharactersWithInputStreamErrors_AreTokenizedInLinearTime(string prefix, string suffix)
    {
        await Task.Yield();

        // When errors are reported, the fast path of the tokenizer stops at each character that produces an error: the
        // search for these characters must not scan the rest of the input each time, and the line and column of each error
        // must not be computed from the start of the input
        const int Count = 4_000_000;
        var errors = 0;
        HtmlDocumentParser.ParseDocument(prefix + new string('\u0001', Count) + suffix, new HtmlParserOptions { ParseErrorHandler = error => errors += error.Code is "control-character-in-input-stream" ? 1 : 0 });
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.Equal(Count, errors);
    }

    [Fact(Timeout = 60_000)]
    public async Task Html_RepeatedHtmlAndBodyTagsWithManyAttributes_AddTheMissingAttributesInLinearTime()
    {
        await Task.Yield();

        // A repeated <html> or <body> tag adds its attributes that the element does not have: searching the attributes of the
        // element for each attribute of the tag was quadratic
        const int Count = 100_000;
        static string Attributes(string prefix, string value) => string.Join(' ', Enumerable.Range(0, Count).Select(i => $"{prefix}{i}={value}"));
        var html = $"<html {Attributes("a", "1")}><body {Attributes("c", "1")}><html a0=2 a99999=2 {Attributes("b", "2")}><body c0=2 {Attributes("d", "2")} c99999=2>";

        var document = HtmlDocumentParser.ParseDocument(html);
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();

        var root = document.DocumentElement!;
        Assert.Equal(2 * Count, root.AttributeCount);
        Assert.Equal("1", root.GetAttribute("a0"));
        Assert.Equal("1", root.GetAttribute("a99999"));
        Assert.Equal("2", root.GetAttribute("b0"));
        Assert.Equal("2", root.GetAttribute("b99999"));

        var body = document.Body!;
        Assert.Equal(2 * Count, body.AttributeCount);
        Assert.Equal("1", body.GetAttribute("c0"));
        Assert.Equal("1", body.GetAttribute("c99999"));
        Assert.Equal("2", body.GetAttribute("d0"));
        Assert.Equal("2", body.GetAttribute("d99999"));
    }

    [Fact(DisableParallelization = true)]
    public void Html_ManyHtmlAndBodyTagsWithNewAttributes_AreParsedInLinearTime()
    {
        const int Count = 100_000;
        var html = string.Concat(Enumerable.Range(0, Count).Select(i => $"<html a{i}=1><body b{i}=1>")) + "<html a0=2 a99999=2><body b0=2 b99999=2>";

        var document = CpuTimeBudget.Run("Parsing many html and body tags", TimeSpan.FromSeconds(3), () => HtmlDocumentParser.ParseDocument(html));

        var root = document.DocumentElement!;
        Assert.Equal(Count, root.AttributeCount);
        Assert.Equal("1", root.GetAttribute("a0"));
        Assert.Equal("1", root.GetAttribute("a99999"));
        Assert.Equal(Count, document.Body!.AttributeCount);
        Assert.Equal("1", document.Body.GetAttribute("b0"));
        Assert.Equal("1", document.Body.GetAttribute("b99999"));
    }

    // The searches in the list of active formatting elements, and the descendants of the current form
    [Theory(DisableParallelization = true)]
    [InlineData("<b><div>x</b>", "div", 40_000)]
    [InlineData("<b class=c{0}><div>x</b>", "div", 40_000)]
    [InlineData("<font color=c{0}>", "font", 40_000)]
    [InlineData("<form><div><input>", "input", 60_000)]
    [InlineData("<table><form></table><div><input>", "input", 60_000)]
    public void Html_ManyMisnestedElements_AreParsedInLinearTime(string repeated, string selector, int count)
    {
        var html = "<!DOCTYPE html>" + string.Concat(Enumerable.Range(0, count).Select(i => repeated.Replace("{0}", i.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)));

        var document = CpuTimeBudget.Run($"Parsing many {repeated}", TimeSpan.FromSeconds(3), () => HtmlDocumentParser.ParseDocument(html));

        Assert.Equal((uint)count, document.QuerySelectorAll(selector).Length);
    }

    [Theory(DisableParallelization = true)]
    [InlineData("<svg>", "<g>", "</x>")]
    [InlineData("<math>", "<mrow>", "</x>")]
    [InlineData("", "<span>", "</x>")]
    [InlineData("<x-a><div>", "<span>", "</x-a>")]
    [InlineData("", "<div>", "<li>")]
    [InlineData("", "<div>", "<dd>")]
    [InlineData("<li><address>", "<span>", "<li>")]
    [InlineData("<p><object>", "<span>", "<hr>")]
    [InlineData("<h1><object>", "<span>", "</h2>")]
    [InlineData("<b>", "<div>", "a<br>")]
    [InlineData("", "<span>", "<table></table>")]
    [InlineData("", "<span>", "</body>")]
    [InlineData("<table>", "<span>", "a<tr>")]
    [InlineData("", "<template>", "<html>")]
    [InlineData("", "<div>", "<a>")]
    [InlineData("", "<div>", "<b><p></b>")]
    [InlineData("", "<div>", "<option>")]
    [InlineData("", "<div>", "<span><option></option>")]
    [InlineData("", "<div>", "<b><p><option></option></b></p>")]
    [InlineData("<select>", "<div>", "<option>")]
    [InlineData("<select><optgroup disabled>", "<div>", "<option>")]
    [InlineData("", "<div>", "<selectedcontent></selectedcontent>")]
    [InlineData("<select><option>a</option>", "<div>", "<selectedcontent></selectedcontent>")]
    [InlineData("<select><option>a</option>", "<table><tr><td>", "<selectedcontent></selectedcontent>")]
    [InlineData("<select>", "<datalist>", "<selectedcontent></selectedcontent>")]
    [InlineData("", "<optgroup><div>", "<selectedcontent></selectedcontent>")]
    public void Html_ManyTokensInDeepElements_AreParsedInLinearTime(string prefix, string open, string token)
    {
        // Each token searches an element in the stack of open elements, or in the ancestors of the inserted element, whose
        // depth is not limited
        const int Count = 100_000;
        var html = prefix + string.Concat(Enumerable.Repeat(open, Count)) + string.Concat(Enumerable.Repeat(token, Count));
        var document = CpuTimeBudget.Run($"Parsing many {token} in deep {open}", TimeSpan.FromSeconds(4), () => HtmlDocumentParser.ParseDocument(html));
        Assert.NotNull(document.Body);
    }

    [Theory(DisableParallelization = true)]
    [InlineData("", "<?a>")]
    [InlineData("", "<?marker name=\"a\">")]
    [InlineData("<!DOCTYPE html><body></body></html>", "<?a>")]
    public void Html_ManyProcessingInstructionsInTheDocument_AreParsedInLinearTime(string prefix, string instruction)
    {
        const int Count = 100_000;
        var html = prefix + string.Concat(Enumerable.Repeat(instruction, Count));
        var document = CpuTimeBudget.Run("Parsing many processing instructions", TimeSpan.FromSeconds(2), () => HtmlDocumentParser.ParseDocument(html));
        Assert.Equal(Count, document.ChildNodes.OfType<ProcessingInstruction>().Count());
    }

    [Fact(DisableParallelization = true)]
    public void Html_SetHtmlWithManyDeepElements_IsParsedInLinearTime()
    {
        const int Count = 50_000;
        var element = HtmlDocumentParser.ParseDocument("<div>").QuerySelector("div")!;
        CpuTimeBudget.Run("Setting nested details elements", TimeSpan.FromSeconds(4), () =>
        {
            element.SetHtml(string.Concat(Enumerable.Repeat("<details name=a open><summary>a", Count)));
            return true;
        });
        Assert.Null(element.FirstElementChild);

        CpuTimeBudget.Run("Setting nested elements replaced by their children", TimeSpan.FromSeconds(10), () =>
        {
            element.SetHtml(string.Concat(Enumerable.Repeat("<a><div>", Count)), new SetHtmlOptions { Sanitizer = new SanitizerConfig { ReplaceWithChildrenElements = ["a"] } });
            return true;
        });
        Assert.Null(element.QuerySelector("a"));
        Assert.Equal("div", element.FirstElementChild!.LocalName);
    }

    [Theory(DisableParallelization = true)]
    [InlineData("<li><nobr><dd>", 10_000)]
    [InlineData("<b><a href=x><h1>", 10_000)]
    [InlineData("<div>", 100_000)]
    [InlineData("<table><tr><td>", 20_000)]
    public void Html_FragmentOfDeepElements_IsParsedInLinearTime(string repeated, int count)
    {
        // The insertion of an element does not walk its ancestors
        var html = string.Concat(Enumerable.Repeat(repeated, count));
        var element = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div>").QuerySelector("div")!;
        CpuTimeBudget.Run("Setting deep elements", TimeSpan.FromSeconds(4), () =>
        {
            element.InnerHtml = html;
            return true;
        });
        Assert.NotNull(element.FirstElementChild);
        CpuTimeBudget.Run("Setting deep elements that are sanitized", TimeSpan.FromSeconds(4), () =>
        {
            element.SetHtml(html);
            return true;
        });
        Assert.NotNull(element.FirstElementChild);
    }

    [Fact(DisableParallelization = true)]
    public void Dom_NormalizeDeepElements_InLinearTime()
    {
        const int Count = 100_000;
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div></div>");
        var root = document.QuerySelector("div")!;
        var parent = root;
        for (var i = 0; i < Count; i++)
        {
            var child = document.CreateElement("p");
            child.AppendChild(document.CreateTextNode("a"));
            child.AppendChild(document.CreateTextNode(""));
            child.AppendChild(document.CreateTextNode("b"));
            parent.AppendChild(child);
            parent = child;
        }

        CpuTimeBudget.Run("Normalizing deep elements", TimeSpan.FromSeconds(4), () =>
        {
            root.Normalize();
            return true;
        });
        Assert.Equal("ab", parent.TextContent);
        Assert.Equal("ab", Assert.Single(parent.ChildNodes).TextContent);
    }

    [Theory(DisableParallelization = true)]
    [InlineData("<b></b>", ":has(i) b", 0)]
    [InlineData("<b></b>", "body:not(:has(i)) b", 1)]
    [InlineData("<b></b>", ":has(> i) b", 0)]
    [InlineData("<b></b>", ":has(b i) b", 0)]
    [InlineData("<b></b>", ":has(+ b i)", 0)]
    [InlineData("<b></b>", ":has(> p i) b", 0)]
    [InlineData("<div>", ":has(b)", 0)]
    [InlineData("<div>", "div:not(:has(b))", 1)]
    [InlineData("<div>", ":has(div b)", 0)]
    [InlineData("<div>", ":has(> p b)", 0)]
    public void Selectors_HasInLargeDocuments_IsMatchedInLinearTime(string repeated, string selector, int ratio)
    {
        const int Count = 40_000;
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><body>" + string.Concat(Enumerable.Repeat(repeated, Count)));
        var matches = CpuTimeBudget.Run("Matching " + selector, TimeSpan.FromSeconds(2), () => document.QuerySelectorAll(selector).Count);
        Assert.Equal(ratio * Count, matches);
    }

    [Fact(DisableParallelization = true)]
    public void Html_MinifyManyListItemsInDeepElements_InLinearTime()
    {
        const int Count = 50_000;
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>" + string.Concat(Enumerable.Repeat("<div>", Count)) + string.Concat(Enumerable.Repeat("<li>a", Count)));
        var html = CpuTimeBudget.Run("Minifying many list items in deep elements", TimeSpan.FromSeconds(6), () => document.ToHtml(new HtmlMinifyFormatter()));
        Assert.Contains("<li>a<li>a", html, StringComparison.Ordinal);
    }

    [Fact(Timeout = 60_000)]
    public async Task Html_ManyRepeatedHtmlAndBodyTags_AddTheMissingAttributesInLinearTime()
    {
        await Task.Yield();

        // The names of the attributes of the element were read again for each tag: 70,000 tags took more than a minute
        const int Count = 70_000;
        var html = "<html><body>" + string.Concat(Enumerable.Range(0, Count).Select(i => $"<html a{i}=1 a0=2><body b{i}=1 b0=2>"));

        var document = HtmlDocumentParser.ParseDocument(html);
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Check(document.DocumentElement!, "a");
        Check(document.Body!, "b");

        // The context of a fragment does not get the attributes
        var context = HtmlDocumentParser.ParseDocument("").Body!;
        Assert.Equal("x", new HtmlDocumentParser().ParseFragment(html + "x", context).ToHtml());
        Assert.Equal(0, context.AttributeCount);

        static void Check(Element element, string prefix)
        {
            Assert.Equal(Count, element.AttributeCount);
            Assert.Equal("1", element.GetAttribute(prefix + "0"));
            Assert.Equal("1", element.GetAttribute(prefix + "69999"));
        }
    }

    [Fact]
    public void Html_ForeignEndTag_IgnoresTheAsciiCaseOfTheOpenElements()
    {
        // The names of the SVG elements are adjusted (linearGradient), and only the ASCII letters are compared without their case
        var body = HtmlDocumentParser.ParseDocument("<svg><linearGradient><stop></LINEARGRADIENT><g></g></svg>").Body!;
        Assert.Equal("<svg><linearGradient><stop></stop></linearGradient><g></g></svg>", body.InnerHtml);

        body = HtmlDocumentParser.ParseDocument("<svg><g\u00C9><b2></g\u00E9><c></G\u00C9><d>").Body!;
        Assert.Equal("<svg><g\u00C9><b2><c></c></b2></g\u00C9><d></d></svg>", body.InnerHtml);
    }

    [Fact(Timeout = 60_000)]
    public async Task Html_FormattingElementsWithManyAttributes_AreComparedInLinearTime()
    {
        await Task.Yield();

        // When a formatting element is pushed, the Noah's Ark clause compares it with the elements of the list of active
        // formatting elements: comparing their attributes pairwise was quadratic in the number of attributes
        const int Count = 600;
        var attributes = string.Join(' ', Enumerable.Range(0, Count).Select(i => $"x{i}"));
        var document = HtmlDocumentParser.ParseDocument(string.Concat(Enumerable.Range(0, Count).Select(i => $"<b {attributes} y={i}>")));
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.Equal(Count, document.QuerySelectorAll("b").Count);

        // Elements with the same attributes in another order are identical: only the last 3 are reconstructed
        const int AttributeCount = 50_000;
        var ordered = string.Join(' ', Enumerable.Range(0, AttributeCount).Select(i => $"x{i}={i}"));
        var reversed = string.Join(' ', Enumerable.Range(0, AttributeCount).Reverse().Select(i => $"x{i}={i}"));
        document = HtmlDocumentParser.ParseDocument($"<p><b {ordered}><b {reversed}><b {ordered}><b {reversed}></p><p>x");
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        var reconstructed = document.QuerySelectorAll("p + p b");
        Assert.Equal(3, reconstructed.Count);
        Assert.Equal(AttributeCount, ((Element)reconstructed[0]).AttributeCount);

        // An element with a different attribute value is not identical
        document = HtmlDocumentParser.ParseDocument($"<p><b {ordered}><b {reversed}><b {ordered}><b {reversed.Replace("x100=100", "x100=0", StringComparison.Ordinal)}></p><p>x");
        Assert.Equal(4, document.QuerySelectorAll("p + p b").Count);
    }

    [Fact]
    public void Html_ManyOptions_AreParsed()
    {
        var select = (HtmlSelectElement)HtmlDocumentParser.ParseDocument("<select>" + string.Concat(Enumerable.Repeat("<option>a", Depth))).QuerySelector("select")!;
        Assert.Equal((uint)Depth, select.Options.Length);
        Assert.Equal(0, select.SelectedIndex);
    }

    [Fact(DisableParallelization = true)]
    public void Html_ManySelectedContents_AreParsedInLinearTime()
    {
        const int Count = 50_000;
        var html = "<select><option>a</option><button>" + string.Concat(Enumerable.Repeat("<selectedcontent></selectedcontent>", Count)) + "</button></select>";
        var document = CpuTimeBudget.Run("Parsing many selectedcontent elements", TimeSpan.FromSeconds(10), () => HtmlDocumentParser.ParseDocument(html));
        Assert.Equal((uint)Count, document.GetElementsByTagName("selectedcontent").Length);
    }

    [Theory(DisableParallelization = true)]
    [InlineData("<select>", "<option selected>a</option>")]
    [InlineData("<select>", "<option selected></option>")]
    [InlineData("<select>", "<option selected><script></script></option>")]
    [InlineData("<select>", "<selectedcontent>a</selectedcontent><option selected></option>")]
    [InlineData("<select multiple>", "<option selected>a</option>")]
    public void Html_ManyOptionsAfterManySelectedContents_AreParsedInLinearTime(string select, string token)
    {
        // Each selected option updates all the selectedcontent elements
        const int Count = 50_000;
        var html = select + string.Concat(Enumerable.Repeat("<selectedcontent></selectedcontent>", Count)) + string.Concat(Enumerable.Repeat(token, Count));
        var document = CpuTimeBudget.Run($"Parsing many {token} after many selectedcontent elements", TimeSpan.FromSeconds(6), () => HtmlDocumentParser.ParseDocument(html));
        Assert.Equal((uint)Count, document.GetElementsByTagName("option").Length);
        Assert.All(document.GetElementsByTagName("selectedcontent").OfType<Element>(), selectedContent => Assert.Null(selectedContent.FirstChild));
    }

    [Fact(DisableParallelization = true)]
    public void Html_ManyOptionsAfterDeeplyNestedSelectedContents_AreParsedInLinearTime()
    {
        const int Count = 50_000;
        var html = "<select>" + string.Concat(Enumerable.Repeat("<div>", Count)) + string.Concat(Enumerable.Repeat("<selectedcontent></selectedcontent>", 50)) + string.Concat(Enumerable.Repeat("<option selected>a</option>", Count));
        var document = CpuTimeBudget.Run("Parsing many options after nested selectedcontent elements", TimeSpan.FromSeconds(6), () => HtmlDocumentParser.ParseDocument(html));
        Assert.Equal((uint)Count, document.GetElementsByTagName("option").Length);
    }

    [Fact(DisableParallelization = true)]
    public void Html_ManyScriptsInAnOptionWithManySelectedContents_AreParsedInLinearTime()
    {
        // The scripts are not copied
        const int Count = 50_000;
        var html = "<select><option selected>a" + string.Concat(Enumerable.Repeat("<script></script>", Count)) + "</option>" + string.Concat(Enumerable.Repeat("<selectedcontent></selectedcontent>", Count));
        var document = CpuTimeBudget.Run("Copying an option that contains many scripts", TimeSpan.FromSeconds(6), () => HtmlDocumentParser.ParseDocument(html));
        Assert.Equal((uint)Count, document.GetElementsByTagName("selectedcontent").Length);
    }

    [Fact(DisableParallelization = true)]
    public void SelectOptions_InManyDeeplyNestedOptgroups_AreEnumeratedInLinearTime()
    {
        const int Count = 100_000;
        var html = "<select>" + string.Concat(Enumerable.Repeat("<div>", Count)) + string.Concat(Enumerable.Repeat("<optgroup><option></option></optgroup>", Count));
        var select = (HtmlSelectElement)HtmlDocumentParser.ParseDocument(html).QuerySelector("select")!;
        var length = CpuTimeBudget.Run("Enumerating the options of nested optgroups", TimeSpan.FromSeconds(4), () => select.Options.Length);
        Assert.Equal((uint)Count, length);
    }

    [Theory(DisableParallelization = true)]
    [InlineData("<select><selectedcontent></selectedcontent><option>a</option></select>")]
    [InlineData("<option>")]
    public void Html_ManyOptionsInDeeplyNestedElements_AreInsertedInLinearTime(string token)
    {
        var html = string.Concat(Enumerable.Repeat("<div>", Depth)) + "x" + string.Concat(Enumerable.Repeat(token, Depth));
        var body = CpuTimeBudget.Run("Inserting many options in nested elements", TimeSpan.FromSeconds(6), () =>
        {
            var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
            document.Body!.InnerHtml = html;
            return document.Body;
        });
        Assert.Equal((uint)Depth, body.GetElementsByTagName("option").Length);
    }

    // The clone of the option into the selectedcontent contains a selected option, which is an option of the select
    private const string SelectedContentCloningASelectedOption = "<select><button><selectedcontent></selectedcontent></button><option>X<span><option selected>Y</option></span></option></select>";

    [Fact]
    public void Html_SelectedContentCloningASelectedOption_Terminates()
    {
        var document = HtmlDocumentParser.ParseDocument(SelectedContentCloningASelectedOption);
        var selectedContent = document.QuerySelector("selectedcontent")!;
        Assert.Equal("X<span><option selected=\"\">Y</option></span>", selectedContent.InnerHtml);

        var select = (HtmlSelectElement)document.QuerySelector("select")!;
        select.InnerHtml = SelectedContentCloningASelectedOption["<select>".Length..^"</select>".Length];
        Assert.Equal("X<span><option selected=\"\">Y</option></span>", select.QuerySelector("selectedcontent")!.InnerHtml);
        Assert.Equal(1u, select.Options.Length);
    }

    [Fact]
    public void Html_SelectedContentCloningASelectedOption_TerminatesWithEventLoop()
    {
        using var scope = new BrowsingContextScope();
        var document = scope.Create().Navigate("https://example.com/", _ => SelectedContentCloningASelectedOption);
        var select = (HtmlSelectElement)document.QuerySelector("select")!;
        select.InnerHtml = SelectedContentCloningASelectedOption["<select>".Length..^"</select>".Length];
        scope.EventLoop.PerformMicrotaskCheckpoint();
        Assert.Equal("X<span><option selected=\"\">Y</option></span>", select.QuerySelector("selectedcontent")!.InnerHtml);
        Assert.Equal(1u, select.Options.Length);
    }

    [Fact]
    public void Html_DeeplyNestedTemplates_AreParsed()
    {
        var document = HtmlDocumentParser.ParseDocument(string.Concat(Enumerable.Repeat("<template>", Depth)));
        var template = (HtmlTemplateElement)document.QuerySelector("template")!;
        Assert.IsType<HtmlTemplateElement>(template.Content.FirstChild);
    }

    [Fact]
    public void Dom_DeeplyNestedElements_AreClonedAndCompared()
    {
        var document = HtmlDocumentParser.ParseDocument(string.Concat(Enumerable.Repeat("<div>", Depth)) + "<p>a</p>");
        var root = document.Body!.FirstChild!;

        var clone = root.CloneNode(subtree: true);
        Assert.True(root.IsEqualNode(clone));
        Assert.Equal("a", clone.TextContent);

        ((Element)document.QuerySelector("p")!).SetAttribute("class", "b");
        Assert.False(root.IsEqualNode(clone));
        Assert.False(clone.IsEqualNode(root));
    }

    [Fact]
    public void Dom_DeeplyNestedTemplatesAndShadowRoots_AreCloned()
    {
        var templates = HtmlDocumentParser.ParseDocument(string.Concat(Enumerable.Repeat("<template>", Depth)) + "a");
        var template = templates.QuerySelector("template")!;
        var templateClone = (HtmlTemplateElement)template.CloneNode(subtree: true);
        Assert.True(template.IsEqualNode(templateClone));

        var depth = 1;
        var innermost = templateClone;
        while (innermost.Content.FirstChild is HtmlTemplateElement child)
        {
            innermost = child;
            depth++;
        }

        Assert.Equal(Depth, depth);
        Assert.Equal("a", innermost.Content.TextContent);

        var shadowRoots = HtmlDocumentParser.ParseDocument(string.Concat(Enumerable.Repeat("<div><template shadowrootmode=open shadowrootclonable>", Depth)) + "a");
        var host = (Element)shadowRoots.Body!.FirstChild!;
        var hostClone = (Element)host.CloneNode();
        depth = 1;
        while (hostClone.ShadowRoot?.FirstChild is Element child)
        {
            hostClone = child;
            depth++;
        }

        Assert.Equal(Depth, depth);
        Assert.Equal("a", hostClone.ShadowRoot!.TextContent);
    }

    [Fact]
    public void Dom_RangeBetweenDeeplyNestedBranches_IsClonedAndExtracted()
    {
        // The subrange of a partially contained child is cloned or extracted once per level between the common ancestor and
        // the boundary points: on a small stack, the subranges of a few hundred levels overflow the stack when processed recursively
        const int NestingDepth = 500;
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                var start = string.Concat(Enumerable.Repeat("<div>", NestingDepth));
                var end = string.Concat(Enumerable.Repeat("</div>", NestingDepth));
                var document = HtmlDocumentParser.ParseDocument(start + "ab" + end + start + "cd" + end);
                var body = document.Body!;
                var range = document.CreateRange();
                range.SetStart(GetLeaf(body.FirstChild!), 1);
                range.SetEnd(GetLeaf(body.LastChild!), 1);

                var clone = range.CloneContents();
                Assert.Equal("bc", clone.TextContent);
                Assert.Equal(NestingDepth, GetDepth(clone.FirstChild!));
                Assert.Equal(NestingDepth, GetDepth(clone.LastChild!));
                Assert.Equal("abcd", body.TextContent);

                var extracted = range.ExtractContents();
                Assert.True(extracted.IsEqualNode(clone));
                Assert.Equal("ad", body.TextContent);
                Assert.True(range.Collapsed);
                Assert.Same(body, range.StartContainer);
                Assert.Equal(1u, range.StartOffset);
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        }, 128 * 1024);
        thread.Start();
        thread.Join();
        if (exception is not null)
            throw new InvalidOperationException("The range operation failed", exception);

        static Node GetLeaf(Node node)
        {
            while (node.FirstChild is { } child)
            {
                node = child;
            }

            return node;
        }

        static int GetDepth(Node node)
        {
            var depth = 0;
            for (; node is Element; node = node.FirstChild!)
            {
                depth++;
            }

            return depth;
        }
    }

    [Fact]
    public void HtmlPrettyFormatter_MaxIndentationDepth()
    {
        var document = HtmlDocumentParser.ParseDocument("<div><div><div><p>a</p></div></div></div>");
        var expected = """
            <body>
             <div>
              <div>
              <div>
              <p>a</p>
              </div>
              </div>
             </div>
            </body>
            """;
        Assert.Equal(expected.ReplaceLineEndings("\n"), document.Body!.ToHtml(new HtmlPrettyFormatter { Indentation = " ", MaxIndentationDepth = 2 }));
    }

    [Fact]
    public void CssPrettyFormatter_MaxIndentationDepth()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("@media print { a { color: red; & b { color: blue } } }");
        var expected = """
            @media print {
             a {
             color: red;
             & b {
             color: blue;
             }
             }
            }
            """;
        Assert.Equal(expected.ReplaceLineEndings("\n"), sheet.ToCss(new CssPrettyFormatter { Indentation = " ", MaxIndentationDepth = 1 }));
    }

    [Fact]
    public void Select_AppendingOptions_KeepsTheSelectedOption()
    {
        var document = HtmlDocumentParser.ParseDocument("<select><option>a<option selected>b<option>c</select>");
        var select = (HtmlSelectElement)document.QuerySelector("select")!;
        Assert.Equal(1, select.SelectedIndex);

        select.Append(document.CreateElement("option"));
        Assert.Equal(1, select.SelectedIndex);

        // The selected option is no longer selected: the first enabled option is selected when an option is appended
        ((HtmlOptionElement)select.Options[1]!).Selected = false;
        select.Append(document.CreateElement("option"));
        Assert.Equal(0, select.SelectedIndex);

        // An appended selected option becomes the selected option
        var selected = (HtmlOptionElement)document.CreateElement("option");
        selected.Selected = true;
        select.Append(selected);
        Assert.Equal(5, select.SelectedIndex);
        Assert.Single(select.Options.Cast<HtmlOptionElement>(), option => option.Selected);
    }

    [Fact]
    public void GetRootNode_MovedBetweenTheDocumentAndAShadowTree()
    {
        var document = HtmlDocumentParser.ParseDocument("<div id=host></div><p id=a><b>b</b></p>");
        var shadowRoot = document.GetElementById("host")!.AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        var p = document.GetElementById("a")!;
        var b = p.FirstChild!;
        Assert.Same(document, b.GetRootNode());

        shadowRoot.MoveBefore(p, null);
        Assert.Same(shadowRoot, b.GetRootNode());
        Assert.Null(document.GetElementById("a"));
        Assert.Same(p, shadowRoot.GetElementById("a"));

        document.Body!.MoveBefore(p, null);
        Assert.Same(document, b.GetRootNode());

        p.Remove();
        Assert.Same(p, b.GetRootNode());
    }

    [Theory]
    [InlineData("(", ")")]
    [InlineData("(?:", ")")]
    [InlineData("(?<=", ")")]
    [InlineData("[", "]")]
    public void EcmaScriptRegex_DeeplyNested_IsInvalid(string open, string close)
    {
        Assert.Null(Infra.EcmaScriptRegex.Translate(string.Concat(Enumerable.Repeat(open, 20_000)) + "a" + string.Concat(Enumerable.Repeat(close, 20_000))));

        // The patterns that are not nested deeply are valid
        Assert.NotNull(Infra.EcmaScriptRegex.Create(string.Concat(Enumerable.Repeat(open, 100)) + "a" + string.Concat(Enumerable.Repeat(close, 100)), ignoreCase: false));
    }

    [Fact]
    public void EcmaScriptRegex_ManyUnterminatedGroupNames_IsInvalidInLinearMemory()
    {
        var pattern = string.Concat(Enumerable.Repeat("(?<a", 2_000)) + ">";
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.Null(Infra.EcmaScriptRegex.Translate(pattern));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 1024 * 1024);

        // The names are still collected before the groups are parsed, so a backreference may precede its group
        Assert.NotNull(Infra.EcmaScriptRegex.Translate("\\k<b$\u200C>(?<a>x)(?<b$\u200C>y)"));
        Assert.Matches(Infra.EcmaScriptRegex.Create(@"(?<a>x)\k<a>(?<b>y)", ignoreCase: false)!, "xxy");
        Assert.Null(Infra.EcmaScriptRegex.Translate("(?<a-b>x)"));
        Assert.Null(Infra.EcmaScriptRegex.Translate("(?<>x)"));
        Assert.Null(Infra.EcmaScriptRegex.Translate("(?<1a>x)"));
    }

    [Fact]
    public void InputPattern_DeeplyNested_IsIgnored()
    {
        var document = HtmlDocumentParser.ParseDocument("<input>");
        var input = (HtmlInputElement)document.QuerySelector("input")!;
        input.SetAttribute("pattern", new string('(', 20_000) + "a" + new string(')', 20_000));
        Assert.True(input.CheckValidity());

        input.Value = "b";
        Assert.True(input.CheckValidity());
    }

    [Fact]
    public void UrlPattern_DeeplyNestedRegExpGroup_IsInvalid()
    {
        var pathname = "/(" + string.Concat(Enumerable.Repeat("(?:", 20_000)) + "a" + new string(')', 20_000) + ")";
        Assert.Throws<TypeErrorException>(() => new UrlPattern(pathname, "https://example.com/"));
    }

    [Fact]
    public void StackGuard_DeepRecursion_ChainsALimitedNumberOfThreads()
    {
        // A recursion continues on a new thread when the stack is nearly exhausted, and all these threads wait with a full
        // stack until it completes: a recursion stops once it has chained the maximum number of threads (the test starts near
        // the limit, so it can start only two new threads)
        const int RemainingThreads = 2;
        var exhaustedStacks = 0;
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            Infra.StackGuard.ChainedThreads = Infra.StackGuard.MaxChainedThreads - RemainingThreads;
            exception = Record.Exception(() => Recurse());
        }, 1024 * 1024);
        thread.Start();
        thread.Join();

        Assert.IsType<InsufficientExecutionStackException>(exception);
        Assert.Equal(RemainingThreads + 1, exhaustedStacks);

        int Recurse()
        {
            if (Infra.StackGuard.HasSufficientStack)
                return Recurse() + 1;

            // The stack of the last thread is exhausted too: the guard does not start another one (the test stops the
            // recursion if the guard does not)
            if (++exhaustedStacks > RemainingThreads + 1)
                return 0;

            return Infra.StackGuard.RunOnNewStack(Recurse);
        }
    }

    [Theory]
    [InlineData("9", null)]
    [InlineData("0x", null)]
    public void Url_LongIPv4Number_IsParsedInLinearTime(string prefix, string? expected)
    {
        // A number of the host is parsed with a fixed-size integer: its digits after 2^32 do not change the result
        Assert.Equal(expected, WebPlatform.Urls.UrlParser.Parse("http://" + prefix + new string('9', 1_000_000) + "/", baseUrl: null)?.Host?.Serialized);
        Assert.Equal("127.0.0.1", WebPlatform.Urls.UrlParser.Parse("http://0x" + new string('0', 1_000_000) + "7f000001/", baseUrl: null)?.Host?.Serialized);
        Assert.Equal("1.2.3.4", WebPlatform.Urls.UrlParser.Parse("http://1.2." + new string('0', 1_000_000) + "3.4/", baseUrl: null)?.Host?.Serialized);
    }

    [Fact(Timeout = 60_000)]
    public async Task Url_ManyAtSignsInAuthority_AreParsedInLinearTime()
    {
        await Task.Yield();

        // Each '@' after the first one adds "%40" to the userinfo: copying the whole username and password at each '@' was quadratic
        const int Count = 200_000;
        var url = WebPlatform.Urls.UrlParser.Parse("http://" + new string('@', Count) + "x/", baseUrl: null);
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.NotNull(url);
        Assert.Equal(string.Concat(Enumerable.Repeat("%40", Count - 1)), url.Username);
        Assert.Equal("", url.Password);
        Assert.Equal("x", url.Host?.Serialized);

        url = WebPlatform.Urls.UrlParser.Parse("http://a:b" + new string('@', Count) + "x/", baseUrl: null);
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.NotNull(url);
        Assert.Equal("a", url.Username);
        Assert.Equal("b" + string.Concat(Enumerable.Repeat("%40", Count - 1)), url.Password);
        Assert.Equal("x", url.Host?.Serialized);
    }
}

