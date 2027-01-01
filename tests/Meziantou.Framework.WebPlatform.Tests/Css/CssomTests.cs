using System.Globalization;
using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Formatting;

namespace Meziantou.Framework.WebPlatform.Tests.Css;

public sealed class CssomTests
{
    private static HtmlElement CreateElement(string style)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div style='" + style + "'></div>");
        return (HtmlElement)document.QuerySelector("div")!;
    }

    [Theory]
    [InlineData("color: RED", "color: red;")]
    [InlineData("color: #FF0000", "color: rgb(255, 0, 0);")]
    [InlineData("color: rgba(0, 0, 255, 0.5) !important", "color: rgba(0, 0, 255, 0.5) !important;")]
    [InlineData("margin: 1px", "margin: 1px;")]
    [InlineData("margin: 1px 2px", "margin: 1px 2px;")]
    [InlineData("margin: 1px 2px 3px", "margin: 1px 2px 3px;")]
    [InlineData("margin: 1px 2px 1px 2px", "margin: 1px 2px;")]
    [InlineData("margin-top: 1px; margin-right: 1px; margin-bottom: 1px; margin-left: 1px", "margin: 1px;")]
    [InlineData("margin-top: 1px; margin-right: 1px; margin-bottom: 1px", "margin-top: 1px; margin-right: 1px; margin-bottom: 1px;")]
    [InlineData("border-top: 1px solid red", "border-top: 1px solid red;")]
    [InlineData("border: 1px solid red", "border: 1px solid red;")]
    [InlineData("color: red; color: blue", "color: blue;")]
    [InlineData("color: red !important; color: blue", "color: red !important;")]
    [InlineData("color: foo", "")]
    [InlineData("unknown: red", "")]
    [InlineData("--foo:  bar baz ", "--foo: bar baz;")]
    [InlineData("width: calc(1px + 2%)", "width: calc(2% + 1px);")]
    [InlineData("margin: var(--x)", "margin: var(--x);")]
    [InlineData("margin-top: var(--x); margin-right: 1px; margin-bottom: 1px; margin-left: 1px", "margin-top: var(--x); margin-right: 1px; margin-bottom: 1px; margin-left: 1px;")]
    [InlineData("margin-top: v\\61 r(--x); margin-right: 1px; margin-bottom: 1px; margin-left: 1px", "margin-top: v\\61 r(--x); margin-right: 1px; margin-bottom: 1px; margin-left: 1px;")]
    [InlineData("color: inherit", "color: inherit;")]
    [InlineData("margin: initial", "margin: initial;")]
    [InlineData("background-image: url(foo.png)", "background-image: url(\"foo.png\");")]
    [InlineData("font-family: Arial, \"Times New Roman\"", "font-family: Arial, Times New Roman;")]
    [InlineData("font-family: \"serif\", \"34J\", \"A  B\", sans-serif", "font-family: \"serif\", \"34J\", \"A  B\", sans-serif;")]
    [InlineData("content: counter(a, decimal) counters(b, \".\", DECIMAL) counter(c, upper-roman)", "content: counter(a) counters(b, \".\") counter(c, upper-roman);")]
    [InlineData("margin: 10px; margin-inline: 10px; margin-block: 10px; margin-inline-end: 10px; margin-bottom: 10px", "margin-top: 10px; margin-right: 10px; margin-left: 10px; margin-inline-start: 10px; margin-block: 10px; margin-inline-end: 10px; margin-bottom: 10px;")]
    [InlineData("border: 1px; border-top: 1px !important", "border-right: 1px; border-bottom: 1px; border-left: 1px; border-image: none; border-top: 1px !important;")]
    [InlineData("width: 1px; height: 2px", "width: 1px; height: 2px;")]
    [InlineData("min-size: 1px 2px", "min-width: 1px; min-height: 2px;")]
    [InlineData("max-width: 1px; max-height: 1px", "max-width: 1px; max-height: 1px;")]
    [InlineData("width: var({--x})", "width: var({--x});")]
    [InlineData("width: var(--x", "width: var(--x;")]
    [InlineData("width: calc(var(--x)", "width: calc(var(--x);")]
    [InlineData("width: calc(1px + (var(--x) * 2)", "width: calc(1px + (var(--x) * 2);")]
    [InlineData("width: calc(var(--x) )", "width: calc(var(--x) );")]
    public void CssText(string style, string expected)
    {
        var element = CreateElement(style);
        Assert.Equal(expected, element.Style.CssText);
    }

    [Theory]
    [InlineData("@counter-style foo { range: infinite 0, 5 10, 100 infinite; }", "@counter-style foo { range: infinite 0, 5 10, 100 infinite; }")]
    [InlineData("@counter-style foo { range: 0 -1; }", "@counter-style foo { }")]
    [InlineData("@counter-style foo { pad: \"X\" 10; }", "@counter-style foo { pad: 10 \"X\"; }")]
    [InlineData("@counter-style foo { additive-symbols: \"V\" 5, 1 \"I\"; }", "@counter-style foo { additive-symbols: 5 \"V\", 1 \"I\"; }")]
    [InlineData("@counter-style foo { additive-symbols: 1 \"I\", 5 \"V\"; }", "@counter-style foo { }")]
    [InlineData("@counter-style foo { additive-symbols: 1 \"I\", 1 \"V\"; }", "@counter-style foo { }")]
    [InlineData("@counter-style foo { fallback: none; speak-as: none; system: extends none; }", "@counter-style foo { }")]
    [InlineData("@font-face { font-weight: 500 500; font-stretch: 50% 50%; font-style: oblique 0rad; }", "@font-face { font-weight: 500; font-width: 50%; font-style: normal; }")]
    [InlineData("@font-face { font-weight: 400 500; font-style: oblique 10deg 20deg; }", "@font-face { font-weight: 400 500; font-style: oblique 10deg 20deg; }")]
    public void DescriptorValues(string css, string expected)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><style>" + css + "</style>");
        var sheet = (CssStyleSheet)document.StyleSheets[0]!;
        Assert.Equal(expected, sheet.CssRules[0]!.CssText);
    }

    [Theory]
    // Math functions are simplified, the relative units are kept (https://drafts.csswg.org/css-values-4/#serialize-a-math-function)
    [InlineData("width", "calc(2em * 3)", "calc(6em)")]
    [InlineData("width", "calc(10px - 0.5em)", "calc(-0.5em + 10px)")]
    [InlineData("width", "calc(1in)", "calc(96px)")]
    [InlineData("width", "min(1px, 2px)", "calc(1px)")]
    [InlineData("font-weight", "calc(100 + (sign(20cqw - 10px) * 5))", "calc(100 + (5 * sign(20cqw - 10px)))")]
    [InlineData("width", "calc(10px + 1deg)", "")]
    [InlineData("background-image", "conic-gradient(from calc(50% + 30deg), red, blue)", "")]

    // Gradients (https://drafts.csswg.org/css-images-4/#gradients): the default interpolation method is omitted
    [InlineData("background-image", "linear-gradient(in lab 30deg, red, blue)", "linear-gradient(30deg in lab, red, blue)")]
    [InlineData("background-image", "linear-gradient(in srgb, red, blue)", "linear-gradient(red, blue)")]
    [InlineData("background-image", "linear-gradient(in oklab, color(srgb 1 0 0), blue)", "linear-gradient(color(srgb 1 0 0), blue)")]
    [InlineData("background-image", "radial-gradient(at bottom 10% right 20%, red, blue)", "radial-gradient(at right 20% bottom 10%, red, blue)")]
    [InlineData("background-image", "conic-gradient(, red, blue)", "")]

    // Colors (https://drafts.csswg.org/css-color-4/#serializing-color-values, https://drafts.csswg.org/css-color-5/)
    [InlineData("color", "hwb(120 30% 50%)", "rgb(77, 128, 77)")]
    [InlineData("color", "hsl(120deg 500% 50%)", "rgb(0, 255, 0)")]
    [InlineData("color", "hsl(120 100 150)", "rgb(255, 255, 255)")]
    [InlineData("color", "rgb(128 none none)", "color(srgb 0.501961 none none)")]
    [InlineData("color", "hsl(120 none 50)", "hsl(120 none 50%)")]
    [InlineData("color", "color-mix(in srgb, 70% red, 50% blue)", "color-mix(in srgb, red 70%, blue 50%)")]
    [InlineData("color", "color-mix(in hsl, red 50%, blue)", "color-mix(in hsl, red, blue)")]
    [InlineData("color", "color-mix(in srgb, red 75%, blue 75%)", "color-mix(in srgb, red, blue)")]
    [InlineData("color", "color-mix(in srgb, red 30%, blue 30%)", "color-mix(in srgb, red 30%, blue 30%)")]
    [InlineData("font-palette", "palette-mix(in srgb, dark 75%, light 75%)", "palette-mix(in srgb, dark 75%, light 75%)")]
    [InlineData("font-palette", "palette-mix(in srgb, dark 50%, light 50%)", "palette-mix(in srgb, dark, light)")]
    [InlineData("color", "color-mix(in srgb, red 150%, blue)", "")]
    [InlineData("color", "rgba(from rebeccapurple r calc(g * 2) 10)", "rgb(from rebeccapurple r calc(2 * g) 10)")]
    [InlineData("color", "hsl(from rebeccapurple calc(h + 1deg) s l)", "")]
    [InlineData("color", "color-layers(normal, red, blue)", "color-layers(red, blue)")]

    // Shorthands and canonical order (https://drafts.csswg.org/cssom/#serialize-a-css-value)
    [InlineData("font", "normal normal normal small-caps 20%/1.2 serif", "small-caps 20% / 1.2 serif")]
    [InlineData("text-decoration-line", "overline underline", "underline overline")]
    [InlineData("grid-row-start", "8 auto", "")]
    [InlineData("grid-row-start", "span 2", "span 2")]
    [InlineData("text-spacing", "space-all no-autospace", "none")]

    // https://drafts.csswg.org/css-flexbox-1/#flex-property: "A unitless zero that is not already preceded by two flex factors
    // must be interpreted as a flex factor"; none is serialized as 0 0 auto, as in the browsers
    [InlineData("flex", "0 1 1", "")]
    [InlineData("flex", "0 0 4", "")]
    [InlineData("flex", "1 2 0", "1 2 0px")]
    [InlineData("flex", "0 1 10px", "0 1 10px")]
    [InlineData("flex", "none", "0 0 auto")]

    // https://drafts.csswg.org/css-flexbox-2/#flex-wrap-property: balance behaves as wrap, which is omitted next to it
    [InlineData("flex-wrap", "wrap balance", "balance")]
    [InlineData("flex-wrap", "BALANCE wrap", "balance")]
    [InlineData("flex-wrap", "balance wrap-reverse", "wrap-reverse balance")]
    [InlineData("flex-wrap", "nowrap balance", "")]
    [InlineData("-webkit-flex-wrap", "balance wrap", "balance")]
    [InlineData("flex-flow", "balance wrap row", "balance")]
    [InlineData("flex-flow", "balance wrap-reverse column", "column wrap-reverse balance")]
    [InlineData("flex-flow", "wrap row balance", "")]
    [InlineData("flex-line-count", "3", "3")]
    [InlineData("flex-line-count", "0", "")]

    // Custom properties (https://drafts.csswg.org/css-variables/#defining-variables)
    [InlineData("--x", " a /* c */ ", "a")]
    [InlineData("--x", "a/* c */b", "a/* c */b")]
    [InlineData("--x", " ", " ")] // An empty custom property is serialized as a space (https://github.com/w3c/csswg-drafts/issues/9847)
    [InlineData("--x", " /* c */ ", " ")]
    [InlineData("--x", "", "")]
    [InlineData("--x y", "a", "a")] // The name is the unescaped one: it can contain any code point
    public void SpecifiedValue(string property, string value, string expected)
    {
        var element = CreateElement("");
        element.Style.SetProperty(property, value);
        Assert.Equal(expected, element.Style.GetPropertyValue(property));
    }

    [Fact]
    public void SetPropertyUpdatesAttribute()
    {
        var element = CreateElement("color: red");
        element.Style.SetProperty("margin", "1px 2px");
        Assert.Equal("color: red; margin: 1px 2px;", element.GetAttribute("style"));
        Assert.Equal("2px", element.Style.GetPropertyValue("margin-left"));
        Assert.Equal("2px", element.Style.MarginRight);
        Assert.Equal(5u, element.Style.Length);

        element.Style.MarginLeft = "3px";
        Assert.Equal("1px 2px 1px 3px", element.Style.Margin);

        Assert.Equal("1px 2px 1px 3px", element.Style.RemoveProperty("margin"));
        Assert.Equal("color: red;", element.GetAttribute("style"));

        element.SetAttribute("style", "float: left");
        Assert.Equal("left", element.Style.CssFloat);
        Assert.Equal(1u, element.Style.Length);
        Assert.Equal("float", element.Style.Item(0));
    }

    [Fact]
    public void Priority()
    {
        var element = CreateElement("");
        element.Style.SetProperty("color", "red", "IMPORTANT");
        Assert.Equal("important", element.Style.GetPropertyPriority("color"));
        element.Style.SetProperty("color", "red", "invalid");
        Assert.Equal("important", element.Style.GetPropertyPriority("color"));
        element.Style.SetProperty("margin", "0", "important");
        Assert.Equal("important", element.Style.GetPropertyPriority("margin"));
        Assert.Equal("color: red !important; margin: 0px !important;", element.Style.CssText);
    }

    [Fact]
    public void StyleSheets_TreeChanges()
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><style>a {}</style><div><style>b {}</style></div>");
        var div = document.QuerySelector("div")!;
        var head = document.Head!;
        var body = document.Body!;
        Assert.Equal(["a", "b"], Selectors(document.StyleSheets));

        var style = document.CreateElement("style");
        style.TextContent = "c {}";
        div.InsertBefore(style, div.FirstChild);
        Assert.Equal(["a", "c", "b"], Selectors(document.StyleSheets));

        // The style sheets also change with the texts and the attributes of the elements
        style.TextContent = "d {}";
        Assert.Equal(["a", "d", "b"], Selectors(document.StyleSheets));
        style.SetAttribute("type", "text/plain");
        Assert.Equal(["a", "b"], Selectors(document.StyleSheets));
        style.RemoveAttribute("type");
        Assert.Equal(["a", "d", "b"], Selectors(document.StyleSheets));

        head.AppendChild(div);
        Assert.Equal(["a", "d", "b"], Selectors(document.StyleSheets));
        head.InsertBefore(div, head.FirstChild);
        Assert.Equal(["d", "b", "a"], Selectors(document.StyleSheets));
        div.Remove();
        Assert.Equal(["a"], Selectors(document.StyleSheets));

        // A shadow tree has its own style sheets
        var host = body.AppendChild(document.CreateElement("div"));
        var shadow = ((Element)host).AttachShadow(new ShadowRootInit { Mode = ShadowRootMode.Open });
        shadow.AppendChild(div);
        Assert.Equal(["a"], Selectors(document.StyleSheets));
        Assert.Equal(["d", "b"], Selectors(shadow.StyleSheets));

        // The host is moved to another document, and back
        var other = HtmlDocumentParser.ParseDocument("<!DOCTYPE html>");
        other.Body!.AppendChild(host);
        Assert.Equal(["d", "b"], Selectors(shadow.StyleSheets));
        div.RemoveChild(style);
        Assert.Equal(["b"], Selectors(shadow.StyleSheets));
        body.AppendChild(host);
        shadow.AppendChild(style);
        Assert.Equal(["b", "d"], Selectors(shadow.StyleSheets));

        static IEnumerable<string> Selectors(StyleSheetList sheets) => sheets.Select(sheet => ((CssStyleRule)sheet.CssRules[0]).SelectorText);
    }

    [Fact]
    public void StyleSheets()
    {
        var document = HtmlDocumentParser.ParseDocument("""
            <!DOCTYPE html>
            <style media="screen">
            @import url(foo.css) screen;
            @namespace svg url(http://www.w3.org/2000/svg);
            div > p, .a:hover { color: red; margin: 0 }
            @media (min-width:100px) and (max-width: 200PX) { a { color: blue } }
            @supports (display:flex) { b { display: flex } }
            @font-face { font-family: foo; src: url(foo.woff) }
            @keyframes spin { from { opacity: 0 } 50% { opacity: 0.5 } to { opacity: 1 } }
            .parent { color: red; & .child { color: blue } > .x { color: green } }
            @layer a, b.c;
            </style>
            """);
        Assert.Equal(1u, document.StyleSheets.Length);
        var sheet = document.StyleSheets[0];
        Assert.Equal("screen", sheet.Media.MediaText);
        var rules = sheet.CssRules;
        Assert.Equal(9u, rules.Length);
        Assert.Equal("@import url(\"foo.css\") screen;", rules[0].CssText);
        Assert.Equal("@namespace svg url(\"http://www.w3.org/2000/svg\");", rules[1].CssText);
        Assert.Equal("div > p, .a:hover { color: red; margin: 0px; }", rules[2].CssText);
        Assert.Equal("@media (min-width: 100px) and (max-width: 200px) {\n  a { color: blue; }\n}", rules[3].CssText);
        Assert.Equal("@supports (display:flex) {\n  b { display: flex; }\n}", rules[4].CssText);
        Assert.Equal("@font-face { font-family: foo; src: url(\"foo.woff\"); }", rules[5].CssText);
        Assert.Equal("@keyframes spin {\n  0% { opacity: 0; }\n  50% { opacity: 0.5; }\n  100% { opacity: 1; }\n}", rules[6].CssText);
        Assert.Equal(".parent {\n  color: red;\n  & .child { color: blue; }\n  & > .x { color: green; }\n}", rules[7].CssText);
        Assert.Equal("@layer a, b.c;", rules[8].CssText);

        var styleRule = (CssStyleRule)rules[2];
        styleRule.SelectorText = "SPAN.b";
        Assert.Equal("SPAN.b", styleRule.SelectorText);
        styleRule.SelectorText = "invalid[";
        Assert.Equal("SPAN.b", styleRule.SelectorText);
        Assert.Same(sheet, styleRule.ParentStyleSheet);
    }

    // The order of the @import and @namespace rules is checked as they are appended, not from the first rule for each of them
    [Fact(DisableParallelization = true)]
    public void StyleSheets_ManyNamespaceRules_ParsedInLinearTime()
    {
        const int Count = 200_000;
        var css = new System.Text.StringBuilder("@layer x; @import url(a.css);");
        for (var i = 0; i < Count; i++)
        {
            css.Append("@namespace p").Append(i).Append(" url(u);");
        }

        css.Append("a { color: red } @namespace late url(x); @import url(late.css); @layer y;");
        var rules = CpuTimeBudget.Run("Parsing many @namespace rules", TimeSpan.FromSeconds(5), () => HtmlDocumentParser.ParseDocument("<!DOCTYPE html><style>" + css + "</style>").StyleSheets[0].CssRules);

        Assert.Equal((uint)Count + 4, rules.Length);
        Assert.IsType<CssLayerStatementRule>(rules[0]);
        Assert.IsType<CssImportRule>(rules[1]);
        Assert.IsType<CssNamespaceRule>(rules[Count + 1]);
        Assert.IsType<CssStyleRule>(rules[Count + 2]);
        Assert.IsType<CssLayerStatementRule>(rules[Count + 3]);
    }

    // The declarations of a block are found by name while it is parsed: a block of many distinct properties is parsed in linear time
    [Fact(DisableParallelization = true)]
    public void DeclarationBlock_ManyDistinctCustomProperties_ParsedInLinearTime()
    {
        const int Count = 100_000;
        var text = string.Concat(Enumerable.Range(0, Count).Select(i => $"--p{i}: {i};")) + "--p0: last; color: red !important; color: blue; --p1: x";
        var blocks = CpuTimeBudget.Run("Parsing blocks of many distinct custom properties", TimeSpan.FromSeconds(10), () =>
        {
            var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><style>a { " + text + " } @keyframes k { from { " + text + " } }</style><p style='" + text + "'></p>");
            var rule = (CssStyleRule)document.StyleSheets[0].CssRules[0];
            var keyframe = (CssKeyframeRule)((CssKeyframesRule)document.StyleSheets[0].CssRules[1]).CssRules[0];
            var element = (HtmlElement)document.QuerySelector("p")!;
            rule.Style.CssText = text;
            return new CssStyleDeclaration[] { rule.Style, element.Style, keyframe.Style }
                .Select(style => (style.Length, Items: new[] { style.Item(0), style.Item(Count - 2), style.Item(Count - 1), style.Item(Count) }, P0: style.GetPropertyValue("--p0"), Color: style.GetPropertyValue("color")))
                .ToArray();
        });

        foreach (var block in blocks)
        {
            // A declaration replaced by a later one is moved to the end of the block, unless the replaced one is important
            Assert.Equal((uint)Count + 1, block.Length);
            Assert.Equal(new[] { "--p2", "--p0", "color", "--p1" }, block.Items);
            Assert.Equal("last", block.P0);
        }

        // (the important declarations are ignored in the keyframe, the last block)
        Assert.Equal(new[] { "red", "red", "blue" }, blocks.Select(block => block.Color));
    }

    [Theory]
    [InlineData("(width:100px)", "(width: 100px)", "", "(width: 100px)")]
    [InlineData("NAMe   (inline-sizE  < 1300px )", "NAMe (inline-size < 1300px)", "NAMe", "(inline-size < 1300px)")]
    [InlineData("(100px>WIDTH>10px)", "(100px > width > 10px)", "", "(100px > width > 10px)")]
    [InlineData("card", "card", "card", "")]
    [InlineData("(width),(height) ,--foo", "(width), (height), --foo", "", "")]
    [InlineData("STyle(--foo:bar   baz)", "style(--foo: bar   baz)", "", "style(--foo: bar   baz)")]
    [InlineData("style(( (--a: b) or ( prop: val  ) ))", "style(((--a: b) or ( prop: val  )))", "", "style(((--a: b) or ( prop: val  )))")]
    public void ContainerRule(string prelude, string conditionText, string containerName, string containerQuery)
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("@container " + prelude + " { a { color: red } }");
        var rule = Assert.IsType<CssContainerRule>(sheet.CssRules[0]);
        Assert.Equal(conditionText, rule.ConditionText);
        Assert.Equal(containerName, rule.ContainerName);
        Assert.Equal(containerQuery, rule.ContainerQuery);
        Assert.Equal("@container " + conditionText + " {\n  a { color: red; }\n}", rule.CssText);
    }

    [Theory]
    [InlineData("")]
    [InlineData("none")]
    [InlineData("and (width)")]
    [InlineData("name name")]
    [InlineData("(width),")]
    [InlineData("screen and (width: 100px)")]
    [InlineData("not (width) and (height)")]
    [InlineData("(width) and (height) or (inline-size)")]
    public void ContainerRule_Invalid(string prelude)
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("@container " + prelude + " { a { color: red } }");
        Assert.Equal(0u, sheet.CssRules.Length);
    }

    [Theory]
    [InlineData("@scope (.a) to (.b) { div { color: red } }", "@scope (.a) to (.b) {\n  div { color: red; }\n}")]
    [InlineData("@scope to (> .b) { > .c { color: red } }", "@scope to (> .b) {\n  > .c { color: red; }\n}")]
    [InlineData("@scope (.a) { @scope (> .b) { :scope { color: red } } }", "@scope (.a) {\n  @scope (> .b) {\n  :scope { color: red; }\n}\n}")]
    [InlineData(".a { @scope (.b) { & { color: red } } }", ".a {\n  @scope (.b) {\n  & { color: red; }\n}\n}")]
    public void ScopeRule(string text, string expected)
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync(text);
        Assert.Equal(expected, sheet.CssRules[0].CssText);
    }

    [Theory]
    [InlineData("override-colors: 0 red", "0 red")]
    [InlineData("override-colors: 0 currentcolor", "")]
    [InlineData("override-colors: 0 color-mix(in lch, red, canvas)", "")]
    [InlineData("override-colors: 0 light-dark(white, black)", "")]
    public void FontPaletteValuesOverrideColors(string declaration, string expected)
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("@font-palette-values --a { " + declaration + " }");
        Assert.Equal(expected, ((CssFontPaletteValuesRule)sheet.CssRules[0]).OverrideColors);
    }

    [Theory]
    [InlineData("A4", "a4")]
    [InlineData("letter portrait", "letter")]
    [InlineData("landscape JIS-B5", "jis-b5 landscape")]
    public void PageSize(string value, string expected)
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("@page { size: " + value + "; @top-center { content: \"a\" } }");
        var rule = (CssPageRule)sheet.CssRules[0];
        Assert.Equal(expected, rule.Style.GetPropertyValue("size"));
        Assert.Equal("\"a\"", ((CssMarginRule)rule.CssRules[0]).Style.GetPropertyValue("content"));
    }

    [Fact]
    public void Serialization_DimensionWhoseUnitLooksLikeAnExponent_EscapesTheUnit()
    {
        // 1e0e4 is the number 1 with the unit "e4": written 1e4, it would be read back as the number 10000
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("a { background: url(\"a.svg\" param(--x: 1e0e4)) }");
        var text = sheet.CssRules[0].CssText;

        Assert.Contains("param(--x: 1\\65 4)", text, StringComparison.Ordinal);
        var reparsed = new CssStyleSheet();
        reparsed.ReplaceSync(text);
        Assert.Equal(text, reparsed.CssRules[0].CssText);

        // The number after an identifier that ends with an escaped character is not read as a part of it
        sheet.ReplaceSync("a { background: url(\"a.svg\" param(--x: \\+.2)) }");
        text = sheet.CssRules[0].CssText;
        Assert.Contains("param(--x: \\+/**/0.2)", text, StringComparison.Ordinal);
        reparsed.ReplaceSync(text);
        Assert.Equal(text, reparsed.CssRules[0].CssText);

        // A number written with a minus sign is not read as a part of the name before it: "-" is a name code point
        sheet.ReplaceSync("a { background: url(\"a.svg\" param(--x: \"\"a/**/-.2 1px/**/-2)) }");
        text = sheet.CssRules[0].CssText;
        Assert.Contains("param(--x: \"\"a/**/-0.2 1px/**/-2)", text, StringComparison.Ordinal);
        reparsed.ReplaceSync(text);
        Assert.Equal(text, reparsed.CssRules[0].CssText);

        // A unit, an exponent or a fraction after a number written without its own unit ("2%" written ".02") is separated
        sheet.ReplaceSync("a { background: url(\"a.svg\" param(--x: scale(2%V) scale(2%/**/e3))) }");
        text = sheet.CssRules[0].CssText;
        Assert.Contains("param(--x: scale(0.02/**/V) scale(0.02/**/e3))", text, StringComparison.Ordinal);
        reparsed.ReplaceSync(text);
        Assert.Equal(text, reparsed.CssRules[0].CssText);

        // In a media query, 0e0 is not an <integer>: it is written 0.0
        sheet.ReplaceSync("@media (0e0e1) { a { color: red } }");
        Assert.Equal("(0.0\\65 1)", ((CssMediaRule)sheet.CssRules[0]).Media.MediaText);
    }

    [Theory]
    [InlineData("conic-gradient(in \\  , red, blue)", "conic-gradient(in \\ , red, blue)")]
    [InlineData("linear-gradient(in \\  , red, blue)", "linear-gradient(in \\ , red, blue)")]
    [InlineData("color-mix(in \\  , red, blue)", "color-mix(in \\ , red, blue)")]
    [InlineData("color-mix(in srgb \\  hue, red, blue)", "color-mix(in srgb \\  hue, red, blue)")]
    [InlineData("radial-gradient(at>in, red, blue)", "radial-gradient(at>in, red, blue)")]
    public void Serialization_InvalidGradientOrColorMixInUrlModifier_IsReadBackAsTheSameValue(string value, string expected)
    {
        // The argument of a url() modifier is not validated: the color space of an interpolation method may be any identifier,
        // such as a space ("\ "), which is written escaped, and the first argument of a gradient may be invalid, which is
        // written as is, so that the text is read back as the same value
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("a { background: url(\"a.svg\" param(--x: " + value + ")) }");
        var text = sheet.CssRules[0].CssText;

        Assert.Contains("param(--x: " + expected + ")", text, StringComparison.Ordinal);
        var reparsed = new CssStyleSheet();
        reparsed.ReplaceSync(text);
        Assert.Equal(text, reparsed.CssRules[0].CssText);

        // The minified style sheet is minified: minifying it again does not change it
        var minify = new CssMinifyFormatter();
        var minified = sheet.ToCss(minify);
        var minifiedSheet = new CssStyleSheet();
        minifiedSheet.ReplaceSync(minified);
        Assert.Equal(minified, minifiedSheet.ToCss(minify));
    }

    [Theory]
    [InlineData("red", "red", false)]
    [InlineData("red", "red", true)]
    [InlineData("rotate(1e-28)", "rotate(0deg)", false)] // A rounded number: the value is serialized twice
    [InlineData("rotate(1e-28)", "rotate(0deg)", true)]
    public void Serialization_DeeplyNestedUrlParamModifiers_IsNotExponential(string value, string expectedValue, bool closed)
    {
        // The serialization of a url() parsed its param() modifiers twice, and the value of a param() with a rounded number was
        // serialized twice: each serialization serializes the url() nested in the value, so the cost doubled with each level of
        // nesting (fuzz regression). 40 levels would take days.
        const int Depth = 40;
        // The functions and the rule left open are closed at the end of the input
        var input = "a { background-image: " + string.Concat(Enumerable.Repeat("url(\"a.svg\" param(--a: " + value + " ", Depth)) + (closed ? string.Concat(Enumerable.Repeat("))", Depth)) + " }" : "");
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync(input);
        var text = sheet.CssRules[0].CssText;

        var expected = "a { background-image: " + string.Join(' ', Enumerable.Repeat("url(\"a.svg\" param(--a: " + expectedValue, Depth)) + string.Concat(Enumerable.Repeat("))", Depth)) + "; }";
        Assert.Equal(expected, text);
        var reparsed = new CssStyleSheet();
        reparsed.ReplaceSync(text);
        Assert.Equal(expected, reparsed.CssRules[0].CssText);
    }

    [Fact]
    public void PageRule_RejectsCss21PropertiesThatDoNotApplyToPages()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("@page { display: grid; float: left; column-count: 7; color: red; margin-left: 7px; @top-center { widows: 2; } }");
        var rule = (CssPageRule)sheet.CssRules[0];
        Assert.Equal("", rule.Style.GetPropertyValue("display"));
        Assert.Equal("", rule.Style.GetPropertyValue("float"));
        Assert.Equal("7", rule.Style.GetPropertyValue("column-count"));
        Assert.Equal("red", rule.Style.GetPropertyValue("color"));
        Assert.Equal("7px", rule.Style.GetPropertyValue("margin-left"));
        Assert.Equal("2", ((CssMarginRule)rule.CssRules[0]).Style.GetPropertyValue("widows"));
    }

    [Theory]
    [InlineData("@scope (div::before) {}")]
    [InlineData("@scope (.a) to (div::after) {}")]
    public void ScopeRule_Invalid(string text)
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync(text);
        Assert.Equal(0u, sheet.CssRules.Length);
    }

    [Fact]
    public void ScopeRule_InsertRuleParsesScopedSelectors()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("@scope (.a) {}");
        var scope = (CssScopeRule)sheet.CssRules[0];
        scope.InsertRule("> .b { color: red }");
        Assert.Equal("> .b", ((CssStyleRule)scope.CssRules[0]).SelectorText);
    }

    [Fact]
    public void ImportRule_InvalidLayerIsAMediaQuery()
    {
        var document = HtmlDocumentParser.ParseDocument("<style>@import url(a.css) layer(A B);</style>");
        var rule = (CssImportRule)document.StyleSheets[0].CssRules[0];
        Assert.Null(rule.LayerName);
        Assert.Equal(1u, rule.Media.Length);
    }

    [Fact]
    public void StyleAttribute_IsSerializedWhenItIsRead()
    {
        var element = CreateElement("color: red");
        var document = element.OwnerDocument!;
        var style = element.Style;
        style.SetProperty("color", "green");
        style.SetProperty("--a", "1");
        Assert.Equal("green", style.Color);
        Assert.Equal(2u, style.Length);
        Assert.True(element.HasAttribute("style"));
        Assert.Equal("color: green; --a: 1;", element.GetAttribute("style"));

        style.RemoveProperty("--a");
        Assert.Equal("<div style=\"color: green;\"></div>", element.OuterHtml);

        style.SetProperty("width", "1px");
        var clone = (HtmlElement)element.CloneNode();
        Assert.Equal("color: green; width: 1px;", clone.GetAttribute("style"));
        Assert.Equal("1px", clone.Style.Width);
        Assert.True(clone.IsEqualNode(element));

        style.SetProperty("width", "2px");
        Assert.False(clone.IsEqualNode(element));
        Assert.Same(element, document.QuerySelector("[style*='width: 2px']"));

        style.SetProperty("width", "3px");
        var attribute = element.GetAttributeNode("style")!;
        Assert.Equal("color: green; width: 3px;", attribute.Value);
        style.SetProperty("width", "4px");
        Assert.Equal("color: green; width: 4px;", attribute.Value);

        // The node keeps the last value once it is removed
        style.SetProperty("width", "5px");
        Assert.Same(attribute, element.RemoveAttributeNode(attribute));
        Assert.Equal("color: green; width: 5px;", attribute.Value);
        Assert.Equal(0u, style.Length);

        style.SetProperty("height", "1px");
        style.SetProperty("height", "2px");
        element.SetAttribute("style", "color: blue");
        Assert.Equal("color: blue;", style.CssText);
        style.SetProperty("color", "red");
        style.CssText = "top: 0px";
        Assert.Equal("top: 0px;", element.GetAttribute("style"));
        style.RemoveProperty("top");
        Assert.Equal("", element.GetAttribute("style"));
    }

    [Fact]
    public void StyleAttribute_MutationObservers()
    {
        var element = CreateElement("color: red");
        var style = element.Style;
        style.SetProperty("--a", "1");

        // The observer without old value does not need the values
        var observer = new MutationObserver((_, _) => { });
        observer.Observe(element, new MutationObserverInit { Attributes = true });
        style.SetProperty("--a", "2");
        style.SetProperty("--a", "3");
        style.RemoveProperty("--b");
        var records = observer.TakeRecords();
        Assert.Equal(["style", "style"], records.Select(record => record.AttributeName));
        Assert.All(records, record => Assert.Null(record.OldValue));

        // An observer of an ancestor, added while the value of the attribute is not serialized
        var ancestorObserver = new MutationObserver((_, _) => { });
        ancestorObserver.Observe(element.OwnerDocument!, new MutationObserverInit { AttributeOldValue = true, AttributeFilter = ["style"], Subtree = true });
        style.SetProperty("--a", "4");
        style.SetProperty("--a", "5");
        style.RemoveProperty("--a");
        Assert.Equal(["color: red; --a: 3;", "color: red; --a: 4;", "color: red; --a: 5;"], ancestorObserver.TakeRecords().Select(record => record.OldValue));
        ancestorObserver.Disconnect();

        var otherObserver = new MutationObserver((_, _) => { });
        otherObserver.Observe(element, new MutationObserverInit { AttributeOldValue = true, AttributeFilter = ["class"] });
        style.SetProperty("--a", "6");
        Assert.Empty(otherObserver.TakeRecords());
        Assert.Equal(4, observer.TakeRecords().Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StyleAttribute_TimeOfAChangeDoesNotDependOnTheNumberOfDeclarations(bool observed)
    {
        // The write of the theme variables on the root element
        long GetAllocatedBytesPerChange(int count)
        {
            var element = CreateElement("color: red");
            if (observed)
            {
                new MutationObserver((_, _) => { }).Observe(element, new MutationObserverInit { Attributes = true });
            }

            for (var i = 0; i < count; i++)
            {
                element.Style.SetProperty("--p" + i.ToString(CultureInfo.InvariantCulture), "#123456");
            }

            var allocated = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 64; i++)
            {
                element.Style.SetProperty("--p1", (i & 1) == 0 ? "red" : "blue");
            }

            return (GC.GetAllocatedBytesForCurrentThread() - allocated) / 64;
        }

        GetAllocatedBytesPerChange(4);
        var small = GetAllocatedBytesPerChange(50);
        var large = GetAllocatedBytesPerChange(2000);
        Assert.InRange(large, 0, small + 2048);
    }

    [Fact]
    public void ParsedValueCache_LongNamesAndValuesAreNotCached()
    {
        // The cache lives as long as its thread: it does not keep the texts of any length that a page chooses
        var longText = new string('a', 1000);
        var style = CreateElement("--" + longText + ": b; --parsed-value-cache: " + longText + "; --parsed-value-cache-2: b").Style;
        style.SetProperty("--b" + longText, "b");
        Assert.Equal(4u, style.Length);

        var cache = Meziantou.Framework.WebPlatform.Css.Values.ParsedValueCache.Declarations;
        Assert.False(cache.TryGetValue(atRule: null, "--" + longText, "b", out _));
        Assert.False(cache.TryGetValue(atRule: null, "--b" + longText, "b", out _));
        Assert.False(cache.TryGetValue(atRule: null, "--parsed-value-cache", longText, out _));
        Assert.True(cache.TryGetValue(atRule: null, "--parsed-value-cache-2", "b", out _));
    }

    [Fact]
    public void InsertAndDeleteRules()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("a { color: red }");
        Assert.Equal(1u, sheet.InsertRule("b { color: blue }", 1));
        Assert.Equal(2u, sheet.CssRules.Length);
        Assert.Throws<DomException>(() => sheet.InsertRule("a {} b {}", 0));
        Assert.Throws<DomException>(() => sheet.InsertRule("c {}", 5));
        sheet.DeleteRule(0);
        Assert.Equal("b { color: blue; }", sheet.CssRules[0].CssText);
        Assert.Null(sheet.OwnerNode);
    }

    [Fact]
    public void InsertRule_OrderOfTheRules()
    {
        // Every rule inserted at every position of every list of up to 4 rules: the order is the one that the parser accepts
        // (https://drafts.csswg.org/cssom/#insert-a-css-rule), except for @namespace, which cannot be inserted next to a rule that is not
        // @import or @namespace
        string[] rules = ["@import 'a.css';", "@layer a;", "@namespace url(b);", ".a { }"];
        for (var length = 0; length <= 4; length++)
        {
            for (var code = 0; code < 1 << (2 * length); code++)
            {
                var list = Enumerable.Range(0, length).Select(i => (code >> (2 * i)) & 3).ToList();
                if (!IsValid(list))
                    continue;

                for (var index = 0; index <= length; index++)
                {
                    for (var rule = 0; rule < rules.Length; rule++)
                    {
                        var expected = list.ToList();
                        expected.Insert(index, rule);
                        var document = HtmlDocumentParser.ParseDocument("<style>" + string.Concat(list.Select(r => rules[r])) + "</style>");
                        var sheet = document.StyleSheets[0];
                        Assert.Equal((uint)length, sheet.CssRules.Length);
                        string? error = null;
                        try
                        {
                            sheet.InsertRule(rules[rule], (uint)index);
                        }
                        catch (DomException exception)
                        {
                            error = exception.Name;
                        }

                        // The position is checked before the other rules of the list
                        var expectedError = !IsValid(expected) ? "HierarchyRequestError" : rule == 2 && list.Exists(r => r is not (0 or 2)) ? "InvalidStateError" : null;
                        Assert.True(expectedError == error, string.Join(' ', list) + " <- " + rule + " at " + index + ": " + error);
                        Assert.Equal((uint)(error is null ? length + 1 : length), sheet.CssRules.Length);
                    }
                }
            }
        }

        // The @layer statements, then the @import rules, then the @namespace rules, then the other rules, including the @layer
        // statements (https://drafts.csswg.org/css-cascade-5/#layer-empty)
        static bool IsValid(List<int> list)
        {
            var state = 0;
            foreach (var rule in list)
            {
                if ((rule == 0 && state > 1) || (rule == 2 && state > 2))
                    return false;

                state = rule switch { 0 => 1, 1 => state == 0 ? 0 : 3, 2 => 2, _ => 3 };
            }

            return true;
        }
    }

    [Theory]
    [InlineData("@layer a; @import 'a.css'; @import 'b.css'; @namespace x url(u); x|x { }", "@layer a;|@import url(\"a.css\");|@import url(\"b.css\");|@namespace x url(\"u\");|x|x { }")]
    [InlineData("@import 'a.css'; @layer a; @import 'b.css'; b { }", "@import url(\"a.css\");|@layer a;|b { }")]
    [InlineData("@import 'a.css'; @layer a; @namespace x url(u); x|x { }", "@import url(\"a.css\");|@layer a;")]
    [InlineData("@namespace x url(u); @layer a; @namespace y url(v); x|x { } y|y { }", "@namespace x url(\"u\");|@layer a;|x|x { }")]
    public void StyleSheets_LayerStatementAfterAnImportOrNamespaceRule(string css, string expected)
    {
        var rules = HtmlDocumentParser.ParseDocument("<style>" + css + "</style>").StyleSheets[0].CssRules;
        Assert.Equal(expected, string.Join('|', rules.Select(rule => rule.CssText)));
    }

    [Fact]
    public void InsertRule_NamespaceAfterAStyleRule()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("div { }");
        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => sheet.InsertRule("@namespace url(u);", 1)).Name);
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => sheet.InsertRule("@namespace url(u);", 0)).Name);
        Assert.Equal(1u, sheet.CssRules.Length);
    }

    [Fact]
    public void InsertRule_DoesNotCopyTheRules()
    {
        // The append of the CSS-in-JS libraries
        const int Count = 4000;
        var sheet = new CssStyleSheet();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0u; i < Count; i++)
        {
            sheet.InsertRule("a { }", i);
        }

        // A copy of the rules at each insertion allocates 64 MB
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 24 * 1024 * 1024);
        Assert.Equal((uint)Count, sheet.CssRules.Length);
    }

    [Fact]
    public void MediaListParsing()
    {
        var list = new MediaList("  SCREEN  ,  print and (COLOR), bad$, (width >= 100px), not all and (monochrome)");
        Assert.Equal("screen, print and (color), not all, (width >= 100px), not all and (monochrome)", list.MediaText);
        list.AppendMedium("screen");
        Assert.Equal(5u, list.Length);
        list.DeleteMedium("SCREEN");
        Assert.Equal(4u, list.Length);
        Assert.Equal("NotFoundError", Assert.Throws<DomException>(() => list.DeleteMedium("tv")).Name);

        // A list of media queries, including the empty one, is not a media query
        var text = list.MediaText;
        list.AppendMedium("screen");
        list.DeleteMedium("print, screen");
        list.DeleteMedium("tv, screen");
        list.DeleteMedium("");
        Assert.Equal(text + ", screen", list.MediaText);
    }

    [Theory]
    [InlineData("--theme:button", "--theme\\:button")]
    [InlineData("--a b", "--a\\ b")]
    [InlineData("--a;b", "--a\\;b")]
    [InlineData("--\\", "--\\\\")]
    [InlineData("--1.5/2", "--1\\.5\\/2")]
    [InlineData("--a}{\n", "--a\\}\\{\\a ")]
    public void CustomPropertyNameThatNeedsEscaping(string name, string escapedName)
    {
        using var context = new BrowsingContext();
        var document = context.Navigate(_ => "<!DOCTYPE html><div></div>");
        var element = (HtmlElement)document.QuerySelector("div")!;
        var style = element.Style;
        style.SetProperty(name, "green", "important");
        Assert.Equal(1u, style.Length);
        Assert.Equal(name, style.Item(0));
        Assert.Equal("green", style.GetPropertyValue(name));
        Assert.Equal("important", style.GetPropertyPriority(name));
        Assert.Equal(escapedName + ": green !important;", style.CssText);
        Assert.Equal(style.CssText, element.GetAttribute("style"));

        // The serialization is parsed as the same declaration
        var other = document.CreateElement<HtmlElement>("p");
        other.SetAttribute("style", element.GetAttribute("style")!);
        Assert.Equal(name, other.Style.Item(0));
        Assert.Equal("green", other.Style.GetPropertyValue(name));
        Assert.Equal(style.CssText, other.Style.CssText);

        style.SetProperty("color", "var(" + escapedName + ")");
        Assert.Equal("rgb(0, 128, 0)", document.DefaultView!.GetComputedStyle(element).Color);
        Assert.Equal("green", style.RemoveProperty(name));
        Assert.Equal("", style.GetPropertyValue(name));
        Assert.Equal(1u, style.Length);
    }

    // An unknown feature, an invalid value or a function is a <general-enclosed>: it is serialized as specified
    [Theory]
    [InlineData("(--FOO: bar)", "(--FOO: bar)")]
    [InlineData("\\{screen and (--\\(FOO: bar)", "\\{screen and (--\\(FOO: bar)")]
    [InlineData("(prefers-color-scheme: light/dark)", "(prefers-color-scheme: light/dark)")]
    [InlineData("(prefers-contrast > increase)", "(prefers-contrast > increase)")]
    [InlineData("(min-orientation:  portrait)", "(min-orientation: portrait)")]
    [InlineData("(color: 1.0)", "(color: 1.0)")]
    [InlineData("(display-mode: 1%)", "(display-mode: 1%)")]
    [InlineData("(resolution: -3dpi)", "(resolution: -3dpi)")]
    [InlineData("not unknown(width)", "not unknown(width)")]
    [InlineData("(unknown) or (COLOR)", "(unknown) or (color)")]
    [InlineData("(width < env(safe-area-inset-top, 1px))", "(width < env(safe-area-inset-top, 1px))")]
    [InlineData("(a #.5)", "(a #/**/0.5)")]
    [InlineData("(a: #0.5)", "(a: #\\30 /**/0.5)")]
    [InlineData("(a/**/b)", "(a/**/b)")]
    [InlineData("(color]", "not all")]
    [InlineData("unknown(\"a\nb)", "not all")]
    [InlineData("(orientation) and not (orientation)", "not all")]
    public void MediaListGeneralEnclosed(string mediaText, string expected) => Assert.Equal(expected, new MediaList(mediaText).MediaText);

    [Fact]
    public void CustomMediaRule()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("@custom-media --narrow (max-width: 30em), (hover); @custom-media --yes TRUE; @custom-media --empty; @custom-media --a true!; @custom-media b (color); @custom-media --c(color);");
        Assert.Equal(3u, sheet.CssRules.Length);

        var narrow = Assert.IsType<CssCustomMediaRule>(sheet.CssRules[0]);
        Assert.Equal("--narrow", narrow.Name);
        Assert.Equal("(max-width: 30em), (hover)", narrow.Query.MediaList!.MediaText);
        Assert.Equal("@custom-media --narrow (max-width: 30em), (hover);", narrow.CssText);

        var yes = Assert.IsType<CssCustomMediaRule>(sheet.CssRules[1]);
        Assert.True(yes.Query.BooleanValue);
        Assert.Equal("@custom-media --yes true;", yes.CssText);

        var empty = Assert.IsType<CssCustomMediaRule>(sheet.CssRules[2]);
        Assert.Equal(0u, empty.Query.MediaList!.Length);
        Assert.Equal("@custom-media --empty;", empty.CssText);
    }

    [Theory]
    [InlineData("display", "flex", true)]
    [InlineData("display", "nope", false)]
    [InlineData("--x", "anything", true)]
    [InlineData("color", "red !important", false)]

    // The legacy name alias and the property that only the browsers define
    [InlineData("-webkit-tap-highlight-color", "rgb(0 0 0 / 0)", true)]
    [InlineData("-webkit-tap-highlight-color", "none", false)]
    [InlineData("-webkit-text-emphasis-color", "red", true)]
    [InlineData("-webkit-box-decoration-break", "clone", true)]

    // The -webkit- prefixed gradients (https://compat.spec.whatwg.org/#css-gradient-functions) and -webkit-gradient()
    [InlineData("background-image", "-webkit-linear-gradient(left, red, blue)", true)]
    [InlineData("background-image", "-webkit-linear-gradient(top left, red 10%, blue)", true)]
    [InlineData("background-image", "-webkit-linear-gradient(45deg, red, blue)", true)]
    [InlineData("background-image", "-webkit-repeating-linear-gradient(red, blue 20px)", true)]
    [InlineData("background-image", "-webkit-linear-gradient(to left, red, blue)", false)]
    [InlineData("background-image", "-webkit-linear-gradient(red)", false)]
    [InlineData("background-image", "-webkit-radial-gradient(center, circle cover, red, blue)", true)]
    [InlineData("background-image", "-webkit-radial-gradient(1px 2px, 3% 4%, red, blue)", true)]
    [InlineData("background-image", "-webkit-repeating-radial-gradient(ellipse, red, blue)", true)]
    [InlineData("background-image", "-webkit-radial-gradient(1px 2px, 3% 4% red, blue)", false)]
    [InlineData("background-image", "-webkit-radial-gradient(1px 2px, -3% 4%, red, blue)", false)]
    [InlineData("background-image", "-webkit-radial-gradient(circle at center, red, blue)", false)]
    [InlineData("background-image", "-webkit-gradient(linear, left top, left bottom, from(red), to(blue))", true)]
    [InlineData("background-image", "-webkit-gradient(radial, 50% 50%, 0, 50% 50%, 10, color-stop(0.5, red))", true)]
    [InlineData("background-image", "-webkit-gradient(linear, left top, left bottom, color-stop(calc(0.5 + 0.001 * sign(1em - 1px)), blue))", true)]
    [InlineData("background-image", "-webkit-gradient(linear, left top, left bottom)", true)]
    [InlineData("background-image", "-webkit-gradient(conic, left top, left bottom)", false)]
    [InlineData("background-image", "-webkit-gradient(radial, 50% 50%, -1, 50% 50%, 10)", false)]

    // A circle takes one length and an ellipse two (https://drafts.csswg.org/css-images-3/#radial-gradient-syntax)
    [InlineData("background-image", "radial-gradient(circle 10px, red, blue)", true)]
    [InlineData("background-image", "radial-gradient(10px circle, red, blue)", true)]
    [InlineData("background-image", "radial-gradient(closest-side circle, red, blue)", true)]
    [InlineData("background-image", "radial-gradient(ellipse 10px 20%, red, blue)", true)]
    [InlineData("background-image", "radial-gradient(10px 20%, red, blue)", true)]
    [InlineData("background-image", "radial-gradient(circle 10px 10px, red, blue)", false)]
    [InlineData("background-image", "radial-gradient(ellipse 10px, red, blue)", false)]
    [InlineData("background-image", "image(url(a.png))", true)]
    [InlineData("background-image", "image(url(a.png), red)", true)]
    [InlineData("cursor", "image-set(\"a.png\" 1x, url(b.png) 2x) 1 2, pointer", true)]
    [InlineData("cursor", "image-set(linear-gradient(red) 1x), pointer", false)]
    [InlineData("filter", "drop-shadow(1px 2px 0 red)", true)]
    [InlineData("filter", "drop-shadow(1px 2px -1px red)", false)]
    public void SupportsDeclaration(string property, string value, bool expected) => Assert.Equal(expected, WebPlatform.Css.Om.Css.Supports(property, value));

    [Theory]
    [InlineData("(display: flex)", true)]
    [InlineData("display: flex", true)]
    [InlineData("not (display: nope)", true)]
    [InlineData("(display: flex) and (color: nope)", false)]
    [InlineData("(display: flex) or (color: nope)", true)]
    [InlineData("selector(a > b)", true)]
    [InlineData("selector(a >)", false)]
    [InlineData("(display: flex) and (color: red) or (width: 1px)", false)]
    [InlineData("selector(:is(.a, :unknown))", false)]
    [InlineData("selector(:where(.a))", true)]
    [InlineData("at-rule(@media)", true)]
    [InlineData("at-rule( @supports )", true)]
    [InlineData("at-rule(@charset)", false)]
    [InlineData("at-rule(@unknown) or (color: red)", true)]
    [InlineData("named-feature(anchor-position-follows-transforms)", true)]
    [InlineData("named-feature( Single-Axis-Scroll-Container )", true)]
    [InlineData("named-feature(unknown)", false)]
    [InlineData("font-format(woff2)", true)]
    [InlineData("font-format(TrueType)", true)]
    [InlineData("font-format(svg)", false)]
    [InlineData("font-format('woff')", false)]
    [InlineData("font-tech(color-COLRv1)", true)]
    [InlineData("font-tech(features-graphite)", false)]
    [InlineData("font-tech(variations, palettes)", false)]
    public void SupportsCondition(string condition, bool expected) => Assert.Equal(expected, WebPlatform.Css.Om.Css.Supports(condition));

    [Theory]
    [InlineData("a", "a")]
    [InlineData("0a", "\\30 a")]
    [InlineData("-", "\\-")]
    [InlineData("a b", "a\\ b")]
    [InlineData("a\u00BAb", "a\u00BAb")] // CSS.escape() keeps the characters of at least U+0080, even the ones that are not ident code points
    public void Escape(string value, string expected) => Assert.Equal(expected, WebPlatform.Css.Om.Css.Escape(value));

    [Fact]
    public void AllShorthand()
    {
        var element = CreateElement("");
        element.Style.CssText = "margin: 10px; all: revert";
        Assert.Equal("revert", element.Style.GetPropertyValue("margin-top"));
        Assert.Equal("revert", element.Style.GetPropertyValue("margin"));
        Assert.Equal("revert", element.Style.GetPropertyValue("font"));
        Assert.Equal("all: revert;", element.Style.CssText);
    }

    [Theory]
    [InlineData("background-position: top", "background-position: center top;")]
    [InlineData("background-position: top 10px left", "background-position: left top 10px;")]
    [InlineData("background-repeat: repeat no-repeat", "background-repeat: repeat-x;")]
    [InlineData("background: url(a.png) red", "background: url(\"a.png\") red;")]
    [InlineData("flex: 0", "flex: 0 1 0%;")]
    [InlineData("flex: none", "flex: 0 0 auto;")]
    [InlineData("white-space: pre", "white-space: pre;")]
    [InlineData("font: 10px/1 Ahem", "font: 10px / 1 Ahem;")]
    [InlineData("border-top: 1px", "border-top: 1px;")]
    [InlineData("border: 1px solid red", "border: 1px solid red;")]
    public void ShorthandSerialization(string style, string expected)
    {
        var element = CreateElement(style);
        Assert.Equal(expected, element.Style.CssText);
    }

    [Theory]
    [InlineData("transform: scale(250%) scaleX(720%) scale3d(50%, 250%, 300%)", "transform: scale(2.5) scalex(7.2) scale3d(0.5, 2.5, 3);")]
    [InlineData("transform: rotate(0) skew(0, -90deg) skewX(0) rotate3d(0, 0, 1, 0)", "transform: rotate(0deg) skew(0deg, -90deg) skewx(0deg) rotate3d(0, 0, 1, 0deg);")]
    [InlineData("transform: translate3d(0, 0, -50px) perspective(0)", "transform: translate3d(0px, 0px, -50px) perspective(0px);")]
    [InlineData("scale: 100% 100% 1", "scale: 1;")]
    [InlineData("scale: 100% 200% 1", "scale: 1 2;")]
    [InlineData("scale: 100 100 2", "scale: 100 100 2;")]
    [InlineData("scale: calc(200%) calc(3)", "scale: calc(200%) calc(3);")]
    [InlineData("translate: 100px 0px 0px", "translate: 100px;")]
    [InlineData("translate: 100px 0% 0", "translate: 100px 0%;")]
    [InlineData("translate: 0em 0em 100px", "translate: 0em 0em 100px;")]
    [InlineData("rotate: 400grad 100 200 300", "rotate: 100 200 300 400grad;")]
    [InlineData("rotate: -0.5 0 0 400grad", "rotate: x -400grad;")]
    [InlineData("rotate: 0 1 0 400grad", "rotate: y 400grad;")]
    [InlineData("rotate: 400grad z", "rotate: 400grad;")]
    [InlineData("rotate: 0 0 0 400grad", "rotate: 0 0 0 400grad;")]
    [InlineData("transform-origin: top", "transform-origin: center top;")]
    [InlineData("transform-origin: -4%", "transform-origin: -4% center;")]
    [InlineData("perspective-origin: left", "perspective-origin: left center;")]
    public void TransformSerialization(string style, string expected)
    {
        var element = CreateElement(style);
        Assert.Equal(expected, element.Style.CssText);
    }

    [Theory]
    [InlineData("z-index: 123450000000000000000000001")] // A large integer is not written with an exponent: it would not be an <integer>
    [InlineData("link-parameters: param(--a: ++1 -+1 .+1 +-.5)")] // A delimiter followed by a signed number written without its sign
    [InlineData("link-parameters: param(--a: a.2 1px+5 1+2 #+3)")] // A name or a number followed by a number written with a leading digit
    [InlineData("container-name: sid\\bar")] // A character that is not an ident code point, which an escape gives, written escaped
    [InlineData("link-parameters: param(--a: 1000000000000000000000x 1000000000000000000000% 1000000000000000000000)")] // Large numbers of dimensions, percentages and integers
    [InlineData("link-parameters: param(--a: 999999999999999918052x 999999999999999918052 1234567890123456.5)")] // Numbers just below 1e21, with more than 15 significant digits
    [InlineData("link-parameters: param(--a: p(-->(x) <!-- y))")] // The CDO and CDC tokens are serialized as their text
    [InlineData("link-parameters: param(--a: 1e400rotate(0) -1e400x 1e400)")] // Numbers too large for a double, not serialized as an identifier (Infinity)
    [InlineData("width: 1e400px")]
    [InlineData("link-parameters: param(--a: a\\ )")] // An escaped space at the end of the value is not trimmed: the backslash would escape the )
    [InlineData("link-parameters: param(--a: f(a\\ ) [a\\ ] (a\\ ))")] // An escaped space at the end of a function or a block
    [InlineData("link-parameters: param(--a: var(--b, a\\ ))")] // An escaped space at the end of the fallback of var()
    [InlineData("link-parameters: param(--a: \\\n)")] // A \ delimiter is followed by a newline
    [InlineData("link-parameters: param(--a: linear-gradient(red 1e-28, blue) rotate(1e-28))")] // A number rounded to 0 makes the function valid: it is written in its canonical form
    [InlineData("background-image: url(\"a.svg\" param(--a: linear-gradient(red 0.0000001, blue)))")]
    public void Serialization_IsParsedAsTheSameValue(string style)
    {
        var element = CreateElement(style);
        var serialized = element.Style.CssText;
        Assert.NotEqual("", serialized);
        Assert.Equal(serialized, CreateElement(serialized).Style.CssText);
    }

    [Theory]
    [InlineData("--/**/>")]
    [InlineData("-/**/->")]
    [InlineData("-->")]
    [InlineData("a-->")]
    [InlineData("-- >")]
    public void Serialization_KeepsTheTokensOfACommentEnd(string value)
    {
        Assert.Equal($"link-parameters: param(--a: {value});", CreateElement($"link-parameters: param(--a: {value})").Style.CssText);
    }

    [Fact]
    public void Hue_MathFunctionWithPercentage_IsInvalid()
    {
        // A percentage cannot be resolved in the hue (a <number> or an <angle>), even in sign()
        Assert.Equal("", CreateElement("color: hsl(calc(sign(50%) * 1deg) 82% 43%)").Style.Color);
        Assert.NotEqual("", CreateElement("color: hsl(calc(sign(1em - 1px) * 1deg) 82% 43%)").Style.Color);
        Assert.NotEqual("", CreateElement("color: hsl(120deg calc(50% * sign(1em - 1px)) 43%)").Style.Color);
    }

    [Fact]
    public void ShorthandWithVariableReference_OverriddenLonghand_SerializesTheEmptyLonghands()
    {
        var element = CreateElement("margin: var(--a); margin-top: 10px");
        Assert.Equal("margin-right: ; margin-bottom: ; margin-left: ; margin-top: 10px;", element.Style.CssText);
    }

    [Fact]
    public void NestedRule_RelativeSelectorStartingWithACombinator()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync(".a { > & .b { color: green } }");
        Assert.Equal("& > & .b", ((CssStyleRule)((CssStyleRule)sheet.CssRules[0]!).CssRules[0]!).SelectorText);
    }

    [Fact]
    public void NestedRule_InsertRuleValidAtTopLevel_ThrowsHierarchyRequestError()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync(".a { }");
        var exception = Assert.Throws<DomException>(() => ((CssStyleRule)sheet.CssRules[0]!).InsertRule("@font-face {}", 0));
        Assert.Equal("HierarchyRequestError", exception.Name);
    }

    [Fact]
    public void GroupingRule_InsertRuleNestedDeeperThanTheParserNestsRules_ThrowsHierarchyRequestError()
    {
        using var context = new BrowsingContext();
        var document = context.Navigate(_ => "<!DOCTYPE html><style></style><div></div>");
        var sheet = (CssStyleSheet)document.StyleSheets[0];
        sheet.InsertRule("@media all { }", 0);
        var rule = (CssGroupingRule)sheet.CssRules[0]!;
        var count = 1;
        DomException? exception = null;
        for (; count < 100_000; count++)
        {
            try
            {
                rule.InsertRule("@media all { }", 0);
            }
            catch (DomException ex)
            {
                exception = ex;
                break;
            }

            rule = (CssGroupingRule)rule.CssRules[0]!;
        }

        Assert.Equal("HierarchyRequestError", exception?.Name);
        Assert.Equal(257, count);

        // The parser nests the rules as deeply
        var parsed = new CssStyleSheet();
        parsed.ReplaceSync(string.Concat(Enumerable.Repeat("@media all { ", 300)) + new string('}', 300));
        var parsedCount = 0;
        for (var parsedRule = parsed.CssRules.Item(0); parsedRule is not null; parsedRule = ((CssGroupingRule)parsedRule).CssRules.Item(0))
        {
            parsedCount++;
        }

        Assert.Equal(count, parsedCount);

        // A rule whose own child rules would go deeper than the limit cannot be inserted either
        var parent = (CssGroupingRule)rule.ParentRule!;
        parent.DeleteRule(0);
        Assert.Equal("HierarchyRequestError", Assert.Throws<DomException>(() => parent.InsertRule("@media all { div { color: red } }", 0)).Name);

        // The rules at the deepest level apply
        parent.InsertRule("div { color: green }", 0);
        var div = document.QuerySelector("div")!;
        Assert.Equal("rgb(0, 128, 0)", document.DefaultView!.GetComputedStyle(div).Color);
    }

    [Theory]
    [InlineData("@function --f() { }", "@function --f() { }")]
    [InlineData("@function --f(--x, --y <length>: 1px) returns type(<length> | auto) { result: var(--x); }", "@function --f(--x, --y <length>: 1px) returns type(<length> | auto) { result: var(--x); }")]
    [InlineData("@function --f(--x type(*)) returns type(*) { --a: 1; result: 2; result: 3; }", "@function --f(--x) { --a: 1; result: 3; }")]
    [InlineData("@function --f() { color: red; result: 1 !important; --a: 2; }", "@function --f() { --a: 2; }")]
    public void FunctionRule(string text, string expected)
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync(text);
        Assert.Equal(expected, sheet.CssRules[0].CssText);
    }

    [Theory]
    [InlineData("@function --f () {}")]
    [InlineData("@function f() {}")]
    [InlineData("@function --f(--x, --x) {}")]
    [InlineData("@function --f(--x <length>: red) {}")]
    [InlineData("@function --f(--x <length> | auto) {}")]
    [InlineData("@function --f(--x <transform-list>+) {}")]
    [InlineData("@function --f(--x) returns * {}")]
    [InlineData(".a { @function --f() {} }")]
    public void FunctionRule_Invalid(string text)
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync(text);
        Assert.True(sheet.CssRules.Length == 0 || sheet.CssRules[0] is CssStyleRule { CssRules.Length: 0 });
    }

    [Theory]
    [InlineData("@mixin --m { }", "@mixin --m {\n}")]
    [InlineData("@mixin --m() { color: green; & { --b: 2; } }", "@mixin --m {\n  color: green;\n  & { --b: 2; }\n}")]
    [InlineData("@mixin --m(--x type(<length>): 1em, --y) { @contents }", "@mixin --m(--x <length>: 1em, --y) {\n  @contents;\n}")]
    [InlineData("@mixin --m { color: red !important; @layer a; .a { @layer b; } @result { color: blue; } result: red; @contents { color: red; } }", "@mixin --m {\n  color: red !important;\n  & .a { }\n  @contents { color: red; }\n}")]
    [InlineData("@mixin --m { @private { --a: 1; } @media (width) { > div { @apply --n; } } }", "@mixin --m {\n  @private { --a: 1; }\n  @media (width) {\n  & > div {\n  @apply --n;\n}\n}\n}")]
    [InlineData("#a { color: red; @apply --m; @apply --n(1, { 2, 3 }) { color: green; } }", "#a {\n  color: red;\n  @apply --m;\n  @apply --n(1, { 2, 3 }) { color: green; }\n}")]
    [InlineData("#a { @apply --m { } }", "#a {\n  @apply --m { }\n}")]
    [InlineData("@mixin --m(--empty: ) { }", "@mixin --m(--empty: ) {\n}")]
    [InlineData("#a { @apply --m(url(red\\)", "#a {\n  @apply --m(url(red\\)));\n}")]
    [InlineData("#a { @private { --a: 1px; --b <color>: red; --c type(<length>): 2px; --d; color: red; --e: 1 !important; } }", "#a {\n  @private { --a: 1px; --b <color>: red; --c <length>: 2px; }\n}")]
    public void MixinRules(string text, string expected)
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync(text);
        Assert.Equal(expected, sheet.CssRules[sheet.CssRules.Length - 1]!.CssText);
    }

    [Theory]
    [InlineData("@mixin m() { }")]
    [InlineData("@mixin --m(x) { }")]
    [InlineData("@mixin --m(--x: red !important) { }")]
    [InlineData("@mixin --m(--x <length>: ) { }")]
    [InlineData("@apply --m;")]
    [InlineData("@private { --x: 1; }")]
    [InlineData("@media all { @apply --m; }")]
    [InlineData("#a { @mixin --m { } }")]
    [InlineData("#a { @apply --m(red !important); }")]
    [InlineData("#a { @apply m; }")]
    [InlineData("#a { @contents; }")]
    public void MixinRules_Invalid(string text)
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync(text);
        Assert.True(sheet.CssRules.Length == 0 || sheet.CssRules[0] is CssGroupingRule { CssRules.Length: 0 });
    }

    [Fact]
    public void MixinRules_ObjectModel()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("@mixin --m(--x <length>: 1px, --y) { color: red; & { @contents; } } #a { @apply --m(1px, { a, b }) { color: red; } @apply --m; }");
        var mixin = Assert.IsType<CssMixinRule>(sheet.CssRules[0]);
        Assert.Equal("--m", mixin.Name);
        Assert.True(mixin.Contents);
        Assert.Equal(("--x", "<length>", "1px"), (mixin.GetParameters()[0].Name, mixin.GetParameters()[0].Type, mixin.GetParameters()[0].DefaultValue));
        var rule = Assert.IsType<CssStyleRule>(sheet.CssRules[1]);
        var block = Assert.IsType<CssApplyBlockRule>(rule.CssRules[0]);
        Assert.Equal("--m", block.Name);
        Assert.Equal(["1px", "a, b"], block.GetArguments());
        Assert.IsType<CssNestedDeclarations>(block.CssRules[0]);
        var statement = Assert.IsType<CssApplyStatementRule>(rule.CssRules[1]);
        Assert.Empty(statement.GetArguments());
        Assert.Throws<DomException>(() => sheet.InsertRule("@apply --m;"));
        Assert.Throws<DomException>(() => mixin.InsertRule("@layer a;"));
        mixin.InsertRule("#a { }");
        Assert.IsType<CssStyleRule>(mixin.CssRules[0]);
        mixin.InsertRule("--z: 1");
        Assert.IsType<CssNestedDeclarations>(mixin.CssRules[0]);
        Assert.Equal(4u, mixin.CssRules.Length);
        ((CssStyleRule)mixin.CssRules[3]!).InsertRule("@contents { color: red; }", 1);
        Assert.IsType<CssContentsBlockRule>(((CssStyleRule)mixin.CssRules[3]!).CssRules[1]);
        rule.InsertRule("@private { --p: 1; }");
        Assert.IsType<CssPrivateRule>(rule.CssRules[0]);
    }

    [Fact]
    public void FunctionRule_ObjectModel()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("@function --f(--x type(<length> | auto): 10px, --y) returns <length>+ { --a: 1; @media (width > 0px) { result: 2; } result: 3; }");
        var rule = Assert.IsType<CssFunctionRule>(sheet.CssRules[0]);
        Assert.Equal("--f", rule.Name);
        Assert.Equal("<length>+", rule.ReturnType);
        var parameters = rule.GetParameters();
        Assert.Equal(2, parameters.Count);
        Assert.Equal(("--x", "<length> | auto", "10px"), (parameters[0].Name, parameters[0].Type, parameters[0].DefaultValue));
        Assert.Equal(("--y", "*", null), (parameters[1].Name, parameters[1].Type, parameters[1].DefaultValue));
        Assert.Equal(3u, rule.CssRules.Length);
        var declarations = Assert.IsType<CssFunctionDeclarations>(rule.CssRules[0]);
        Assert.Equal("1", declarations.Style.GetPropertyValue("--a"));
        Assert.Equal("", declarations.Style.Result);
        Assert.IsType<CssMediaRule>(rule.CssRules[1]);
        var last = Assert.IsType<CssFunctionDeclarations>(rule.CssRules[2]);
        Assert.Equal("3", last.Style.Result);
        last.Style.Result = "4";
        last.Style.CssText = "color: red; --b: 5; result: 6";
        Assert.Equal("--b: 5; result: 6;", last.Style.CssText);
    }

    [Fact]
    public void SupportsRule_ConditionTextNormalizesAtRuleFunctions()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("@supports at-rule( @--\\31 23 ) and (color: red) { }");
        Assert.Equal("at-rule(@--123) and (color: red)", ((CssSupportsRule)sheet.CssRules[0]!).ConditionText);
    }

    // A bad string, a bad URL or an unmatched closing bracket is not an <any-value>: the condition is not a <general-enclosed>
    [Theory]
    [InlineData("@supports (a \"b\n) { }")]
    [InlineData("@supports (display: grid) or (a ]) { }")]
    [InlineData("@supports unknown(url(a b)) { }")]
    [InlineData("@supports selector(\"a\n) { }")]
    public void SupportsRule_InvalidGeneralEnclosed(string css)
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync(css);
        Assert.Equal(0u, sheet.CssRules.Length);
    }

    [Fact]
    public void SetProperty_MovesTheDeclarationAfterTheDeclarationsOfItsLogicalGroupWithAnotherMappingLogic()
    {
        var element = CreateElement("padding-top: 1px; padding-left: 2px; padding-block-start: 3px");
        element.Style.SetProperty("padding-top", "1px");
        Assert.Equal("padding-left: 2px; padding-block-start: 3px; padding-top: 1px;", element.Style.CssText);

        // The declaration is updated in place when it is the last one of its group with its mapping logic
        element.Style.SetProperty("padding-top", "4px");
        Assert.Equal("padding-left: 2px; padding-block-start: 3px; padding-top: 4px;", element.Style.CssText);
    }

    [Fact]
    public void FontFeatureValuesRule()
    {
        var sheet = new CssStyleSheet(HtmlDocumentParser.ParseDocument("<!DOCTYPE html>"));
        sheet.ReplaceSync("""
            @font-feature-values Font One, "Font Two" {
              font-display: swap;
              @styleset { nice-style: 12 4; invalid: -1; }
              @swash { fancy: 1; too-many: 1 2; }
              @styleset { other: 3; }
              @unknown { a: 1; }
              @historical-forms { old: 1; }
            }
            """);

        var rule = Assert.IsType<CssFontFeatureValuesRule>(sheet.CssRules[0]);
        Assert.Equal(CssRule.FontFeatureValuesRule, rule.Type);
        Assert.Equal("Font One, Font Two", rule.FontFamily);
        Assert.Equal([12u, 4u], rule.Styleset.Get("nice-style"));
        Assert.Equal(["nice-style", "other"], rule.Styleset.Select(entry => entry.Key));
        Assert.Equal(["fancy"], rule.Swash.Select(entry => entry.Key));
        Assert.Empty(rule.Annotation);
        Assert.Equal("@font-feature-values Font One, Font Two {\n  font-display: swap;\n  @styleset { nice-style: 12 4; other: 3; }\n  @swash { fancy: 1; }\n}", rule.CssText);

        rule.FontFamily = "serif";
        Assert.Equal("Font One, Font Two", rule.FontFamily);
        rule.FontFamily = "'Other'";
        Assert.Equal("Other", rule.FontFamily);

        rule.Swash.Set("fancy", 2);
        Assert.Equal([2u], rule.Swash.Get("fancy"));
        Assert.Equal("InvalidAccessError", Assert.Throws<DomException>(() => rule.Swash.Set("fancy", [1u, 2u])).Name);
        rule.CharacterVariant.Set("cv", [1u, 2u]);
        Assert.True(rule.Styleset.Delete("other"));
        rule.Swash.Clear();
        Assert.Equal("@font-feature-values Other {\n  font-display: swap;\n  @styleset { nice-style: 12 4; }\n  @character-variant { cv: 1 2; }\n}", rule.CssText);
    }

    [Fact]
    public void Documentation_StyleSheets()
    {
        #region WebPlatform_StyleSheets
        var document = HtmlDocumentParser.ParseDocument("""
            <style>
              .button { color: white; background-color: #2563eb }
              @media (min-width: 800px) { .button { padding: 8px 16px } }
            </style>
            """);

        var sheet = document.StyleSheets[0];
        var button = sheet.CssRules.OfType<CssStyleRule>().Single(rule => rule.SelectorText == ".button");
        Assert.Equal("rgb(37, 99, 235)", button.Style.GetPropertyValue("background-color"));

        var media = sheet.CssRules.OfType<CssMediaRule>().Single();
        Assert.Equal("(min-width: 800px)", media.Media.MediaText);

        // Edit the rules: the documents that use the style sheet see the changes
        button.Style.SetProperty("border-radius", "6px");
        sheet.InsertRule(".button:hover { opacity: 0.8 }", index: 2); // at the end
        Assert.Equal(".button { color: white; background-color: rgb(37, 99, 235); border-radius: 6px; }", button.CssText);

        // A style sheet without document (a constructable style sheet)
        var standalone = new CssStyleSheet();
        standalone.ReplaceSync("p { margin: 0 } h1 { font-size: 2em }");
        Assert.Equal(2, standalone.CssRules.Count);
        #endregion
    }

    [Theory]
    [InlineData("top: 1px; left: 2px", "top: 1px; left: 2px;")]
    [InlineData("inset: 1px / 2px", "")]
    [InlineData("inset-left: 1px", "")]
    [InlineData("position: spatial-absolute", "")]
    [InlineData("position-area: origin", "")]
    [InlineData("place-items: center / front", "")]
    public void SpatialLayout_DoesNotAffectTheOtherProperties(string style, string expected)
    {
        Assert.Equal(expected, CreateElement(style).Style.CssText);
    }

    // The parsed values of the declarations are cached by text, per thread: each scenario runs on a new thread, so that the
    // cache is empty before its first declaration
    [Theory]
    [InlineData("display:none")]
    [InlineData("border:1px solid blue")]
    [InlineData("color:red;margin:0 auto;font-size:12px")]
    [InlineData("margin: 1px 2px !important")]
    [InlineData("width:calc(1px + 2%)")]
    [InlineData("color:rgb(0 128 0)")]
    [InlineData("grid-template-areas:\"a b\"")]
    [InlineData("background-image:url(a.png)")]
    [InlineData("background-image:url(\"a.png\")")]
    [InlineData("font-family:A\\42")]
    [InlineData("--x:{a}")]
    [InlineData("--x:var(--y)")]
    [InlineData("--x:[a]")]
    [InlineData("width:10")]
    [InlineData("color:ff0000")]
    [InlineData("display:none/* comment */")]
    [InlineData("display:none /* unclosed comment")]
    public void StyleAttribute_LastDeclarationWithoutSemicolon(string style)
    {
        var terminated = style + ";";
        var expected = DescribeStyleOnNewThread(terminated)[0];
        Assert.Equal(expected, DescribeStyleOnNewThread(style)[0]);
        Assert.Equal([expected, expected], DescribeStyleOnNewThread(style, terminated));
        Assert.Equal([expected, expected], DescribeStyleOnNewThread(terminated, style));
    }

    // A value that the end of the input closes (a string, a url, a function or a block), or that ends with an escaped EOF, is
    // not parsed as the same text followed by ";": its declarations are the same whether or not the closed value was parsed
    // before or after it
    [Theory]
    [InlineData("content:\"abc", "content:\"abc\"")]
    [InlineData("content:'abc\\", "content:'abc'")]
    [InlineData("content:\"", "content:\"\"")]
    [InlineData("content:\"a\\\"", "content:\"a\\\"\"")]
    [InlineData("content:a\\", "content:a�")]
    [InlineData("background-image:url(a.png", "background-image:url(a.png)")]
    [InlineData("background-image:url(a.png\\", "background-image:url(a.png�)")]
    [InlineData("background-image:url(a\\)", "background-image:url(a\\))")]
    [InlineData("background-image:url(a b", "background-image:url(a b)")]
    [InlineData("width:calc(1px + 2%", "width:calc(1px + 2%)")]
    [InlineData("width:calc(1px + (2%", "width:calc(1px + (2%))")]
    [InlineData("color:rgb(0 128 0", "color:rgb(0 128 0)")]
    [InlineData("--x:var(--y", "--x:var(--y)")]
    [InlineData("--x:{a", "--x:{a}")]
    [InlineData("--x:[a", "--x:[a]")]
    [InlineData("--x:f(\"a", "--x:f(\"a\")")]
    [InlineData("--x:f(a /* )", "--x:f(a /* )*/)")]
    public void StyleAttribute_LastDeclarationClosedByTheEndOfTheInput(string style, string closed)
    {
        var expected = DescribeStyleOnNewThread(style)[0];
        var expectedClosed = DescribeStyleOnNewThread(closed)[0];
        Assert.Equal([expectedClosed, expected], DescribeStyleOnNewThread(closed, style));
        Assert.Equal([expectedClosed, expected], DescribeStyleOnNewThread(closed + ";", style));
        Assert.Equal([expected, expectedClosed], DescribeStyleOnNewThread(style, closed));
        Assert.Equal([expected, expectedClosed], DescribeStyleOnNewThread(style, closed + ";"));
    }

    // setProperty shares the parsed values with the declarations of the same text
    [Theory]
    [InlineData("display", "none")]
    [InlineData("border", "1px solid blue")]
    [InlineData("border", " 1px solid blue ")]
    [InlineData("border", "1px solid blue /* comment */")]
    [InlineData("border", "/* comment */1px solid blue/* unclosed comment")]
    [InlineData("width", "calc(1px + 2%)")]
    [InlineData("width", "calc(1px + 2%")]
    [InlineData("width", "10")]
    [InlineData("color", "red !important")]
    [InlineData("color", "red; color: blue")]
    [InlineData("content", "\"abc\"")]
    [InlineData("content", "\"abc")]
    [InlineData("content", "a\\")]
    [InlineData("background-image", "url(a.png)")]
    [InlineData("background-image", "url(a.png")]
    [InlineData("--x", "var(--y)")]
    [InlineData("--x", "var(--y")]
    [InlineData("--x", "{a}")]
    [InlineData("--x", "{a")]
    [InlineData("--x", " ")]
    public void SetProperty_SharesParsedValuesWithDeclarations(string property, string value)
    {
        var setProperty = "setProperty:" + property + "|" + value;
        var expected = DescribeStyleOnNewThread(setProperty)[0];
        Assert.Equal([expected, expected], DescribeStyleOnNewThread(setProperty, setProperty));
        foreach (var style in new[] { property + ":" + value, property + ":" + value + ";", property + ":" + value.Trim() + ";" })
        {
            var expectedStyle = DescribeStyleOnNewThread(style)[0];
            Assert.Equal([expectedStyle, expected], DescribeStyleOnNewThread(style, setProperty));
            Assert.Equal([expected, expectedStyle], DescribeStyleOnNewThread(setProperty, style));
        }
    }

    /// <summary>
    /// Describes the declarations of the style attribute of an element in a standards mode document and a quirks mode document
    /// (their serialization, and the specified and computed values of their properties), each scenario after the previous ones
    /// on a new thread. A scenario <c>setProperty:name|value</c> sets a property instead of the style attribute.
    /// </summary>
    private static string[] DescribeStyleOnNewThread(params string[] scenarios)
    {
        var results = new string[scenarios.Length];
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                for (var i = 0; i < scenarios.Length; i++)
                {
                    results[i] = DescribeStyle(scenarios[i], quirks: false) + "\n--- quirks ---\n" + DescribeStyle(scenarios[i], quirks: true);
                }
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        });
        thread.Start();
        thread.Join();
        if (exception is not null)
            throw new InvalidOperationException("The scenario failed", exception);

        return results;
    }

    private static string DescribeStyle(string scenario, bool quirks)
    {
        using var context = new BrowsingContext();
        var document = context.Navigate(_ => (quirks ? "" : "<!DOCTYPE html>") + "<div></div>");
        var element = (HtmlElement)document.QuerySelector("div")!;
        if (scenario.StartsWith("setProperty:", StringComparison.Ordinal))
        {
            var separator = scenario.IndexOf('|', StringComparison.Ordinal);
            element.Style.SetProperty(scenario["setProperty:".Length..separator], scenario[(separator + 1)..]);
        }
        else
        {
            element.SetAttribute("style", scenario);
        }

        var declarations = element.Style;
        var computed = document.DefaultView!.GetComputedStyle(element);
        var result = new System.Text.StringBuilder();
        result.Append(declarations.CssText).Append('\n');
        for (var i = 0; i < declarations.Length; i++)
        {
            var name = declarations[i];
            result.Append(name).Append(": ").Append(declarations.GetPropertyValue(name)).Append(' ').Append(declarations.GetPropertyPriority(name))
                .Append(" -> ").Append(computed.GetPropertyValue(name)).Append('\n');
        }

        return result.ToString();
    }
}
