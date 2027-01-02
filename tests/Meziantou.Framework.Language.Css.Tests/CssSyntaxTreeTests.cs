using System.Text;

namespace Meziantou.Framework.Language.Css.Tests;

public sealed class CssSyntaxTreeTests
{
    [Fact]
    public void ReadmeExample_Overview()
    {
        #region CssSyntaxTree_Overview
        var tree = CssSyntaxTree.ParseText("""
            .card {
              color: red; /* the brand color */
              &:hover { color: blue; }
              @media (width >= 600px) { padding: 2rem; }
            }
            """);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(tree.GetText().Text, tree.GetRoot().ToFullString());
        #endregion
    }

    [Fact]
    public void ReadmeExample_Selectors()
    {
        #region CssSyntaxTree_Selectors
        var rule = (CssQualifiedRuleSyntax)CssSyntaxTree.ParseText("nav > a.active:hover, [href^='https' i] {}").GetRoot().Statements[0];

        var parts = new List<string>();
        foreach (var selector in rule.Selectors!.Selectors.OfType<CssComplexSelectorSyntax>())
        {
            foreach (var part in selector.Parts)
            {
                parts.Add($"{part.CombinatorKind}: {part.Compound}");
            }
        }

        Assert.Equal(["None: nav", "Child: a.active:hover", "None: [href^='https' i]"], parts);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Editing()
    {
        #region CssSyntaxTree_Editing
        var root = CssSyntaxTree.ParseText("a { color: red; /* keep */ }").GetRoot();
        var value = (CssTokenValueSyntax)root.DescendantNodes().OfType<CssDeclarationSyntax>().Single().Values[0];

        var updated = root.ReplaceNode(value, value.WithToken(SyntaxFactory.Identifier("blue").WithTriviaFrom(value.Token)));
        Assert.Equal("a { color: blue; /* keep */ }", updated.ToFullString());
        #endregion
    }

    [Fact]
    public void ReadmeExample_Diagnostics()
    {
        #region CssSyntaxTree_Diagnostics
        var messages = new List<string>();
        foreach (var diagnostic in CssSyntaxTree.ParseText("a { color: }").GetDiagnostics())
        {
            var line = diagnostic.Location.GetLineSpan().Start;
            messages.Add($"{diagnostic.Id} ({line.Line},{line.Character}): {diagnostic.Message}");
        }

        Assert.Equal(["CSS0011 (0,4): The declaration 'color' has no value."], messages);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Rewriter()
    {
        #region CssSyntaxTree_RewriterUsage
        var root = CssSyntaxTree.ParseText(".old, .other .old { color: red; }").GetRoot();

        var updated = new RenameClass().Visit(root);
        Assert.Equal(".new, .other .new { color: red; }", updated?.ToFullString());
        #endregion
    }

    [Fact]
    public void DocumentationExample_DeclarationList()
    {
        #region CssSyntaxTree_DeclarationList
        // The content of a style attribute is a list of declarations, not a style sheet
        var options = new CssParseOptions { SourceKind = CssSourceKind.DeclarationList };
        var tree = CssSyntaxTree.ParseText("color: red; margin: 0 auto !important", options);
        Assert.Empty(tree.GetDiagnostics());

        var declarations = new List<string>();
        foreach (var declaration in tree.GetRoot().Declarations)
        {
            declarations.Add($"{declaration.Name}: {declaration.GetValueText()} (important: {declaration.IsImportant})");
        }

        Assert.Equal(["color: red (important: False)", "margin: 0 auto (important: True)"], declarations);
        #endregion
    }

    [Fact]
    public void DocumentationExample_WalkerUsage()
    {
        #region CssSyntaxTree_WalkerUsage
        var counter = new DeclarationCounter();
        counter.Visit(CssSyntaxTree.ParseText("a { color: red; &:hover { color: blue; } } b { margin: 0 }").GetRoot());

        Assert.Equal(3, counter.Count);
        #endregion
    }

    private const string ModernStyleSheet = """
        @charset "utf-8";
        @import url("theme.css") layer(theme) supports(display: grid) screen and (min-width: 600px);
        @namespace svg url(http://www.w3.org/2000/svg);
        @layer reset, base, components.cards;

        :root {
          --brand: oklch(70% 0.1 200);
          --spacing: { a: b };
          color-scheme: light dark;
        }

        /* Nesting */
        .card {
          padding: var(--spacing, 1rem) !important;
          & > .title { font-weight: bold; }
          &:hover, &:focus-visible { outline: 2px solid currentColor; }
          .dark & { background: black; }
          > img + p ~ span { margin: 0; }
          @media (width >= 600px) and (orientation: landscape) {
            padding: 2rem;
            & .title { font-size: 1.5em; }
          }
          @container sidebar (inline-size > 30em) or style(--compact: true) {
            display: grid;
          }
          @supports not (display: grid) { float: left; }
        }

        @layer components.cards {
          .card:has(> img:not([alt=""])) { border: 1px solid; }
          .card:is(.a, .b):where(:nth-child(2n+1 of .visible)) { color: red; }
        }

        @scope (.card) to (> .content) {
          img { border-radius: 50%; }
        }

        @container (400px <= width < 800px) { .x { y: z; } }

        @media screen and (16 / 9 <= aspect-ratio), print, not all and (monochrome) {
          a[href^="https:" i]::after { content: " \2197"; }
        }

        @supports selector(:has(a)) and font-tech(color-COLRv1) and at-rule(@starting-style) {
          dialog[open] { opacity: 1; @starting-style { opacity: 0; } }
        }

        @keyframes fade { from { opacity: 0; } 50% { opacity: .5; } to { opacity: 1; } }
        @keyframes reveal { entry 0%, exit 100% { opacity: 0; } }

        @font-face { font-family: "Inter"; src: url(inter.woff2) format("woff2"); unicode-range: U+0000-00FF, U+0131, u+4??; }
        @property --angle { syntax: "<angle>"; inherits: false; initial-value: 0deg; }
        @counter-style thumbs { system: cyclic; symbols: "👍"; suffix: " "; }
        @font-feature-values Font One, "Font Two" { font-display: swap; @swash { fancy: 1; } }
        @font-palette-values --identifier { font-family: Bixa; }
        @page wide:first { margin: 1in; @top-left { content: "Title"; } }
        @position-try --custom-bottom { top: anchor(bottom); }
        @view-transition { navigation: auto; }
        ::view-transition-group(*.card) { animation-duration: .5s; }
        ::part(label)::before, ::slotted(span.x), :host(.dark) ::highlight(search) { color: red; }
        svg|circle, *|*, |rect, [svg|href], a || b { fill: none; }
        :lang(en, "fr-*"):dir(rtl):state(checked) {}
        input:user-invalid, video:playing, ::details-content, ::scroll-marker {}
        @custom-media --narrow-window (max-width: 30em);
        @function --double(--x) { result: calc(var(--x) * 2); }
        """;

    public static TheoryData<string> RoundTripSamples =>
    [
        "",
        " ",
        "/* comment */",
        "/* unterminated",
        "\n\r\n\r\f",
        "a{}",
        "a { color: red }",
        ModernStyleSheet,
        "a { content: \"abc",
        "a { content: 'abc\ndef' }",
        "a { b: url(a b) }",
        "a { b: url( a ) url(\"x\") url(a\\)b) }",
        "a { color: }",
        "a { color: red !imp }",
        "a b; c {}",
        "a; b {} ; c {}",
        ".a { foo bar; x: y }",
        "--x:hover { }",
        "a { --x:hover { } }",
        "a {",
        "a { b {",
        "a { b: c } }",
        "}}}",
        "{{{",
        "((([[[",
        ")))]]]",
        "a::before:hover.x {}",
        "#1a {}",
        "a:hoverr {}",
        ":is(a, 1b) {}",
        ":not() {}",
        "a > {}",
        "> a {}",
        "@media screen and (min-width: 1px) or (x) {}",
        "@media (a) and (b) or (c) {}",
        "@supports (display) {}",
        "@layer a b;",
        "a { @font-face { } }",
        "@font-face { a { } }",
        "@foo bar;",
        "@foo { bar",
        "@foo [ bar",
        "@ media screen {}",
        " @charset \"utf-8\";",
        "@import \"a.css\" {}",
        "@media screen",
        "@media (",
        "@media (width",
        "@supports selector(",
        "@container style(",
        ":nth-child(",
        ":is(:is(:is(",
        "a[",
        "a[href",
        "a[href=",
        "a[href='x' i",
        "a:",
        "a::",
        "a|",
        "|",
        "a ||",
        "a { b: c\\",
        "a\\",
        "\\",
        "\\\n",
        "@",
        "@-",
        "#",
        "--",
        "-->",
        "<!--",
        "<!-- a {} -->",
        "a { <!-- b: c }",
        "a { x: {} y }",
        "a { x: { y }; z: w }",
        "a { --x: { a: b }; --y: [ ( ] ); }",
        "a { b: c !important !important }",
        "a { b: ! important }",
        "a { b: c ! /* x */ IMPORTANT ; }",
        ".a{&:hover}",
        "a { & {} } }",
        "@media (400px < width > 800px) {}",
        "@media (width >= ) {}",
        "@media not (color) {}",
        "@media only screen and (color), not print {}",
        "@media (min-resolution: 2dppx), (-webkit-min-device-pixel-ratio: 2) {}",
        "@container card {}",
        "@container {}",
        "@scope {}",
        "@scope to (.a) {}",
        "@scope (.a) to {}",
        "@keyframes x { 120% {} from, to {} }",
        "@page :middle {}",
        "@page { margin: 0 }",
        "@layer {}",
        "@layer a { @layer b { } }",
        "@import url(x.css) layer supports(not (display: grid)) print;",
        "@namespace url(x);",
        "@property --x { syntax: '*'; }",
        "@font-feature-values A { @styleset { x: 1 2; } }",
        "@unicode-range U+0-7F;",
        "a { unicode-range: u+0-7F, U+4??, U+1????? ; }",
        "a{b:c;;;d:e;}",
        "a\u0000b { c: \u0000 }",
        "a { b: \"\uD800\" }",
        "😀 { 😀: 😀 }",
        "a { width: calc(100% - (2 * var(--gap))) }",
        "a{b:c}/**/d{e:f}",
        "a/**/b {}",
        "a/**/.b {}",
        "a\r\n{\r\n  b: c;\r\n}\r\n",
        "a { b: 1e3 1e+3 1e-3 .5 +.5 -.5 1E3 10e3px 1em 1e 1e+ 12%  }",
        "a { b: U+1234 }",
        "@media (aspect-ratio: 16 / 9) {}",
        "@supports (display: flex) and (not (display: inline-grid)) {}",
        "@supports (--x: { a }) {}",
        "@supports font-format(woff2) {}",
        "@container style(--x) and style((--y: 1) or (--z)) {}",
        "@container scroll-state(stuck: top) {}",
        ":host-context(.dark) ::cue(b), ::picker(select), ::scroll-button(*), :heading(1, 2) {}",
        ":nth-col(odd) :nth-last-of-type(3n) :nth-of-type(+n-1) {}",
        "::view-transition-old(card), ::view-transition-new(.a.b), ::view-transition-image-pair(*) {}",
        ":unknown-function(a b c) ::unknown-element {}",
        "a { @unknown { b: c } }",
        "@unknown { a: b; c { d: e } }",
        "@-webkit-keyframes x { from {} }",
        "a::-webkit-scrollbar, :-moz-any(a) {}",
    ];

    public static TheoryData<string> ValidSamples =>
    [
        "",
        "a{}",
        "a { color: red }",
        ModernStyleSheet,
        "a { b: c; ; ; }",
        "<!-- a {} -->",
        "@media (min-width: 1px) and ((x) or (y)) {}",
        "@media {}",
        "@-webkit-keyframes x {}",
        "a::-webkit-scrollbar {}",
        ":-moz-any(a) {}",
        "a { --x: ; --y: {}; --z: { a } b; }",
        "a { & {} }",
        "a { > b {} + c {} ~ d {} || e {} }",
        "@scope { color: red; a { b: c } }",
        "a { @scope (.x) { b: c } }",
        "@layer a { @layer b { } }",
        "@page { margin: 0; @bottom-center { content: counter(page) } }",
        "@container card {}",
        "@container card (width > 1px), (height > 1px), other {}",
        "a/**/.b {}",
        "a { width: calc(100% - (2 * var(--gap))) }",
        "@media (min-resolution: 2dppx), (-webkit-min-device-pixel-ratio: 2) {}",
        "@layer x; @import 'a.css'; @import url(b.css) layer; @layer y;",
        "@layer x; @namespace a 'b'; a|c {}",
        "@keyframes a { entry 150% {} entry -10%, scroll 10%, 0% {} }",
        "@color-profile --a { src: url(a.icc) } @color-profile Device-CMYK { rendering-intent: auto }",
        "@custom-selector :--heading h1, h2; :--heading:hover {}",
        ":heading, a:target-before, a:target-after, a:interest-source, :local-link(1), meter:low-value {}",
        "::slider-thumb, ::first-letter::prefix, ::field-component:hover, ::view-transition-group-children(card) {}",
        "@container style(--x > 10px) and (width > 1px) {}",
        "@container style((--x >= 10px) and (not (--y = a b))) {}",
        "@container style(10px < --x <= 20px), style(calc(1px + 2px) < var(--x)), style((calc(1px) > --x)), style((--x) = 1) {}",
        "@container style(10px < 20px <= 30px) or style(--x > 16 / 9) or style(--x > --y) or style(--x: a) {}",
        "a { unicode-range: u+0-7F, U+4??, U+1????? ; }",
        "a{b:c}/**/d{e:f}",
        "@supports (--x: { a }) {}",
        "@supports font-format(woff2) {}",
        "@container style(--x) and style((--y: 1) or (--z)) {}",
        "@container scroll-state(stuck: top) {}",
        ":host-context(.dark) ::cue(b), ::picker(select), ::scroll-button(*), :heading(1, 2) {}",
        ":nth-col(odd) :nth-last-of-type(3n) :nth-of-type(+n-1) {}",
        "::view-transition-old(card), ::view-transition-new(.a.b), ::view-transition-image-pair(*) {}",
        ":heading(0, -1), :heading(+2), :local-link(0), ::picker(SELECT), ::picker(s\\65 lect) {}",
        "div& {}",
        "a::before::marker, ::part(x)::before, ::slotted(a)::after, ::details-content::before, ::picker(select)::before, ::column::scroll-marker {}",
        "a:hover ::before, ::before, b, ::-webkit-foo::before, ::-webkit-foo b, :nth-child(1 of :has(b)), a:has(b) c:has(d), :not(:has(a)):is(b) {}",
        "&.a {}",
        "a { color: red !important }",
        ":is() :where() {}",
        "@layer reset, default, components.default; @import url(x.css) layer(default); @layer default {}",
    ];

    [Theory]
    [MemberData(nameof(RoundTripSamples))]
    public void ParseText_KeepsEveryCharacter(string text)
    {
        var tree = ParseWithTimeout(text);

        CssSyntaxAssert.TextIsFaithful(text, tree);
        Assert.HasCountLessThanOrEqual((text.Length * 2) + 1, tree.GetDiagnostics(), "Expected a bounded number of diagnostics.");
    }

    [Theory]
    [MemberData(nameof(RoundTripSamples))]
    public void ParseText_DeclarationList_KeepsEveryCharacter(string text)
    {
        var options = new CssParseOptions { SourceKind = CssSourceKind.DeclarationList };
        var tree = CssSyntaxTree.ParseText(text, options);

        CssSyntaxAssert.TextIsFaithful(text, tree);
    }

    [Theory]
    [MemberData(nameof(ValidSamples))]
    public void ParseText_Valid_HasNoDiagnostics(string text)
    {
        var tree = CssSyntaxAssert.TextIsFaithful(text);

        Assert.Equal("", CssSyntaxAssert.Diagnostics(tree));
        Assert.False(tree.GetRoot().ContainsSkippedText);
    }

    [Theory]
    [InlineData("/* unterminated", "CSS0001@0:15")]
    [InlineData("a { content: \"abc", "CSS0002@13:4 CSS0010@17:0")]
    [InlineData("a { content: \"abc\ndef\" }", "CSS0002@13:4 CSS0002@21:3 CSS0010@24:0")]
    [InlineData("a { b: url(a b) }", "CSS0003@13:1")]
    [InlineData("a { b: url(a", "CSS0003@7:5 CSS0010@12:0")]
    [InlineData("a { b: \\\n }", "CSS0004@7:1")]
    [InlineData("a { color: }", "CSS0011@4:5")]
    [InlineData("a { color: red !imp }", "CSS0018@15:1")]
    [InlineData("a{x:f(!) !; }", "CSS0018@9:1")]
    [InlineData("a{x:f(!) !important}", "")]
    [InlineData("a{x: a !important !important}", "CSS0018@7:1")]
    [InlineData("a{--x: a ! b}", "CSS0018@9:1")]
    [InlineData("a{--x: ! ; --y: (!) !important}", "CSS0018@7:1")]
    [InlineData("a{color:calc(1px + 2px)); margin:0}", "CSS0012@23:1")]
    [InlineData("a{b:c]}", "CSS0012@5:1")]
    [InlineData("a{--x: ) }", "CSS0012@7:1")]
    [InlineData("a{--x: ( ] ) ] !important; --y: { ) } }", "CSS0012@9:1 CSS0012@13:1 CSS0012@34:1")]
    [InlineData("a{b: ) ! ] c}", "CSS0012@5:1 CSS0018@7:1 CSS0012@9:1")]
    [InlineData("@supports (a: f(])) {}", "CSS0012@16:1")]
    [InlineData("a b; c {}", "CSS0021@3:1")]
    [InlineData(".a { foo bar; x: y }", "CSS0011@5:7")]
    [InlineData(".a{&:hover}", "CSS0011@3:7")]
    [InlineData("--x:hover { }", "CSS0011@0:9")]
    [InlineData("a { x: {} y }", "CSS0010@6:0 CSS0011@10:1")]
    [InlineData("a {", "CSS0010@3:0")]
    [InlineData("a", "CSS0010@1:0")]
    [InlineData("a { b: c } }", "CSS0012@11:1")]
    [InlineData("a::before:hover.x {}", "CSS0023@15:1")]
    [InlineData(".a div& {}", "")]
    [InlineData("&div {}", "CSS0023@1:3")]
    [InlineData("#1a {}", "CSS0026@0:3")]
    [InlineData("a:hoverr {}", "CSS0028@2:6")]
    [InlineData("a::befor {}", "CSS0028@3:5")]
    [InlineData("a::befor b {}", "CSS0028@3:5")]
    [InlineData("a:first, a:left, a:right {}", "CSS0028@2:5 CSS0028@11:4 CSS0028@19:5")]
    [InlineData("a:not(::before) {}", "CSS0031@8:6")]
    [InlineData("a:not(b:before) {}", "CSS0031@8:6")]
    [InlineData("a:not(::-webkit-foo) {}", "CSS0031@8:11")]
    [InlineData("a:is(::before) {}", "CSS0030@5:8")]
    [InlineData("a:where(b, ::part(x)) {}", "CSS0030@11:9")]
    [InlineData("a:not(:is(::before)) {}", "CSS0030@10:8")]
    [InlineData("a:has(::before) {}", "CSS0031@8:6")]
    [InlineData(":host(::before) {}", "CSS0031@8:6")]
    [InlineData("::slotted(a::before) {}", "CSS0031@13:6")]
    [InlineData("::cue(::before) {}", "CSS0031@8:6")]
    [InlineData("@scope (a::before) {}", "CSS0031@11:6")]
    [InlineData("a:has(:has(b)) {} b::before, c:has(d) {}", "CSS0031@7:4")]
    [InlineData("a:is(::before, :has(:has(b))), b::before, c:has(d) {}", "CSS0030@5:8 CSS0030@15:13")]
    [InlineData("a:has(:not(:has(b))) {}", "CSS0031@12:4")]
    [InlineData("a:has(:is(:has(b))) {}", "CSS0030@10:7")]
    [InlineData("a::before b {}", "CSS0031@10:1")]
    [InlineData("a:before > b {}", "CSS0031@9:1")]
    [InlineData("a::part(x) + b {}", "CSS0031@11:1")]
    [InlineData("a { &::after b {} }", "CSS0031@13:1")]
    [InlineData("a::before::before {}", "CSS0031@11:6")]
    [InlineData("a:before:after {}", "CSS0031@9:5")]
    [InlineData("a::selection::part(x) {}", "CSS0031@14:5")]
    [InlineData("a::before::marker::marker {}", "CSS0031@19:6")]
    [InlineData(":is(a, 1b) {}", "CSS0030@7:2")]
    [InlineData(":is(:is(a b!)) {}", "CSS0030@8:4")]
    [InlineData(":not() {}", "CSS0020@5:0")]
    [InlineData("a > {}", "CSS0020@3:0")]
    [InlineData("> a {}", "CSS0027@0:1")]
    [InlineData("a: hover {}", "CSS0022@3:5")]
    [InlineData("a. b {}", "CSS0022@3:1")]
    [InlineData("a[href=] {}", "CSS0024@7:0")]
    [InlineData("a[x y] {}", "CSS0024@4:1")]
    [InlineData(":nth-child(2n+) {}", "CSS0025@11:2")]
    [InlineData(":nth-child(2n+1 of) {}", "CSS0020@18:0")]
    [InlineData(":nth-of-type(2n of a) {}", "CSS0029@16:2")]
    [InlineData(":dir(ltr rtl) {}", "CSS0029@9:3")]
    [InlineData(":heading(1.4) {}", "CSS0029@9:3")]
    [InlineData(":heading(1.0) {}", "CSS0029@9:3")]
    [InlineData(":heading(1, 1e0) {}", "CSS0029@12:3")]
    [InlineData(":heading(1,) {}", "CSS0029@11:0")]
    [InlineData(":local-link(1.5) {}", "CSS0029@12:3")]
    [InlineData(":local-link(-1) {}", "CSS0029@12:2")]
    [InlineData("select::picker(foo) {}", "CSS0029@15:3")]
    [InlineData("select::picker(select select) {}", "CSS0029@22:6")]
    [InlineData("@media screen and (min-width: 1px) or (x) {}", "CSS0041@7:34")]
    [InlineData("@media (a) and (b) or (c) {}", "CSS0041@7:18")]
    [InlineData("@media foo bar {}", "CSS0041@7:7")]
    [InlineData("@media screen, {}", "CSS0041@14:0")]
    [InlineData("@media (width >= ) {}", "CSS0045@7:11")]
    [InlineData("@media (400px < width > 800px) {}", "CSS0045@7:23")]
    [InlineData("@container style(--x > ) {}", "CSS0045@11:13")]
    [InlineData("@container style(--x > = 1) {}", "CSS0045@11:16")]
    [InlineData("@container style(1 < --x > 2) {}", "CSS0045@11:18")]
    [InlineData("@container style(1 = --x = 2) {}", "CSS0045@11:18")]
    [InlineData("@container style(1 < --x < 2 < 3) {}", "CSS0045@11:22")]
    [InlineData("@container style((--x > a ! b)) {}", "CSS0045@17:13")]
    [InlineData("@container style(--x 1) {}", "CSS0045@11:12")]
    [InlineData("@supports (display) {}", "CSS0045@10:9")]
    [InlineData("@supports display: grid {}", "CSS0044@10:7")]
    [InlineData("@layer a b;", "CSS0046@9:1")]
    [InlineData("@layer initial;", "CSS0046@7:7")]
    [InlineData("@layer a.initial;", "CSS0046@9:7")]
    [InlineData("@layer a.b.REVERT-rule {}", "CSS0046@11:11")]
    [InlineData("@import 'a' layer(a.unset);", "CSS0046@20:5")]
    [InlineData("@layer a, b {}", "CSS0040@8:1")]
    [InlineData("a{color:\u00A0red}", "CSS0005@8:1")]
    [InlineData("a\u2014b\u2014c{}", "CSS0005@1:1")]
    [InlineData(" .\u201Ca\u201D{}", "CSS0005@2:1")]
    [InlineData("a{ b:f\u00D7(#a\u200B) 1p\u2212x; c: \"\u00A0\" url(\u00A0) }", "CSS0005@6:1 CSS0005@10:1 CSS0005@15:1")]
    [InlineData("@\u2212a;", "CSS0019@0:3 CSS0005@1:1")]
    [InlineData(".caf\u00E9, .\u65E5\u672C, .\uD83D\uDE00, .a\u00B7b, .\\\u00A0, .\\a0 , .\uD83D {}", "")]
    [InlineData("@supports not(display: grid) {}", "CSS0045@10:18")]
    [InlineData("@media not(color) {}", "CSS0045@7:10")]
    [InlineData("@container OR(width > 1px) {}", "CSS0045@11:15")]
    [InlineData("@supports not (and(a)) {}", "CSS0045@15:6")]
    [InlineData("@supports foo(a) {}", "")]
    [InlineData("@keyframes a { 150% {} }", "CSS0047@15:4")]
    [InlineData("@keyframes a { -10% {} }", "CSS0047@15:4")]
    [InlineData("@keyframes a { foo 10% {} }", "CSS0047@15:3")]
    [InlineData("@keyframes a { entry from {} }", "CSS0047@15:5")]
    [InlineData("@color-profile a { src: url(a) }", "CSS0050@15:1")]
    [InlineData("@color-profile --a;", "CSS0015@18:0")]
    [InlineData("@color-profile {}", "CSS0040@14:0")]
    [InlineData("@custom-selector;", "CSS0040@0:16")]
    [InlineData("@custom-selector --a b;", "CSS0040@0:16")]
    [InlineData("@custom-selector :--a b {}", "CSS0015@0:16")]
    [InlineData("a::--foo {}", "CSS0028@3:5")]
    [InlineData("a::first-letter::before {}", "CSS0031@17:6")]
    [InlineData("@layer;", "CSS0040@6:0")]
    [InlineData("@import \"a.css\"; @namespace svg url(x); a{} @import \"b.css\";", "CSS0017@44:7")]
    [InlineData("a{} @namespace svg url(x);", "CSS0017@4:10")]
    [InlineData("a!b{} @import 'x';", "CSS0021@1:1")]
    [InlineData("a!b{} @namespace ns url(x); ns|a{}", "CSS0021@1:1")]
    [InlineData("--x:hover{} @import 'x';", "CSS0011@0:9")]
    [InlineData("@import 'a'; @keyframes none{} @import 'b';", "CSS0050@24:4")]
    [InlineData("@namespace 12; @import 'b';", "CSS0040@11:2")]
    [InlineData("@namespace x url(y) {} @import 'b'; x|a {}", "CSS0015@0:10 CSS0052@36:1")]
    [InlineData("@media print; @import 'b';", "CSS0015@12:0")]
    [InlineData("@keyframes {} @import 'b';", "CSS0040@10:0")]
    [InlineData("@layer a b; @import 'b';", "CSS0046@9:1")]
    [InlineData("@font-face x {} @import 'b';", "CSS0040@11:1")]
    [InlineData("@foo {} @import 'b';", "CSS0019@0:4")]
    [InlineData("@media foo bar {} @import 'b';", "CSS0041@7:7 CSS0017@18:7")]
    [InlineData(":is(!) {} @import 'b';", "CSS0030@4:1 CSS0017@10:7")]
    [InlineData("@layer {} @import 'b';", "CSS0017@10:7")]
    [InlineData("@import 'a'; @layer x; @import 'b';", "CSS0017@23:7")]
    [InlineData("@import 'a'; @layer x; @namespace y 'b'; y|a {}", "CSS0017@23:10 CSS0052@41:1")]
    [InlineData("@namespace y 'b'; @layer x; @namespace z 'b';", "CSS0017@28:10")]
    [InlineData("@import 'a' {} @layer x; @import 'b';", "CSS0015@0:7")]
    [InlineData("a { @font-face { } }", "CSS0014@4:10")]
    [InlineData("@font-face { a { } }", "CSS0014@13:1")]
    [InlineData("@media screen { @import 'a'; }", "CSS0014@16:7")]
    [InlineData("@keyframes x { a: b }", "CSS0013@15:4")]
    [InlineData("@keyframes none {}", "CSS0050@11:4")]
    [InlineData("@keyframes default {}", "CSS0050@11:7")]
    [InlineData("@counter-style Default {}", "CSS0050@15:7")]
    [InlineData("@container default (width > 1px) {}", "CSS0050@11:7")]
    [InlineData("@container revert-rule (width > 1px) {}", "CSS0050@11:11")]
    [InlineData("@keyframes x { 120% {} }", "CSS0047@15:4")]
    [InlineData("@property color {}", "CSS0050@10:5")]
    [InlineData("@counter-style decimal {}", "CSS0050@15:7")]
    [InlineData("@container none {}", "CSS0050@11:4")]
    [InlineData("@container {}", "CSS0040@10:0")]
    [InlineData("@page :middle {}", "CSS0048@7:6")]
    [InlineData("@scope (.a) to {}", "CSS0010@14:0")]
    [InlineData("@starting-style foo {}", "CSS0040@16:3")]
    [InlineData("@foo bar;", "CSS0019@0:4")]
    [InlineData("@import \"a.css\" {}", "CSS0015@0:7")]
    [InlineData("@media screen", "CSS0015@13:0")]
    [InlineData("ns|a {}", "CSS0052@0:2")]
    [InlineData("[ns|a] {}", "CSS0052@1:2")]
    [InlineData("@namespace NS url(x); ns|a {}", "CSS0052@22:2")]
    [InlineData("a {} @namespace ns url(x); ns|a {}", "CSS0017@5:10 CSS0052@27:2")]
    [InlineData(":is(ns|a, b) {}", "CSS0030@4:4")]
    [InlineData("@namespace ns url(x); ns|a, *|b, |c, [ns|d] {} @media all { ns|e {} }", "")]
    [InlineData(" @charset \"utf-8\";", "CSS0051@1:8")]
    [InlineData("@charset 'utf-8';", "CSS0051@0:8")]
    [InlineData("a { @charset \"utf-8\"; }", "CSS0014@4:8")]
    [InlineData("\uFEFF@charset \"utf-8\";a{}", "")]
    [InlineData("\uFEFF\n@charset \"utf-8\";", "CSS0051@2:8")]
    public void ParseText_ReportsDiagnostics(string text, string expected)
    {
        var tree = CssSyntaxAssert.TextIsFaithful(text);

        Assert.Equal(expected, CssSyntaxAssert.Diagnostics(tree));
    }

    [Fact]
    public void ParseText_ErrorsAreErrorsAndWarningsAreWarnings()
    {
        var tree = CssSyntaxTree.ParseText("a:hoverr {} @foo; @media (foo bar) {} a { b: }");

        Assert.Equal([DiagnosticSeverity.Warning, DiagnosticSeverity.Warning, DiagnosticSeverity.Warning, DiagnosticSeverity.Error], tree.GetDiagnostics().Select(diagnostic => diagnostic.Severity).ToArray());
    }

    [Fact]
    public void ParseText_SelectorStructure()
    {
        Assert.Equal(
            "SelectorList[ComplexSelector[ComplexSelectorPart[CompoundSelector[TypeSelector[a] ClassSelector[. b]]] ComplexSelectorPart[ChildCombinator[>] CompoundSelector[TypeSelector[c] PseudoClassSelector[: hover]]]] , ComplexSelector[ComplexSelectorPart[CompoundSelector[TypeSelector[d]]]]]",
            DumpPrelude("a.b > c:hover, d {}"));
        Assert.Equal(
            "SelectorList[ComplexSelector[ComplexSelectorPart[CompoundSelector[TypeSelector[NamespacePrefix[ns |] a]]] ComplexSelectorPart[CompoundSelector[UniversalSelector[NamespacePrefix[* |] *]]] ComplexSelectorPart[CompoundSelector[TypeSelector[NamespacePrefix[|] b]]] ComplexSelectorPart[CompoundSelector[AttributeSelector[[ NamespacePrefix[svg |] href ]]]]]]",
            DumpPrelude("@namespace ns url(x); @namespace svg url(y); ns|a *|* |b [svg|href] {}", statementIndex: 2));
        Assert.Equal(
            "SelectorList[ComplexSelector[ComplexSelectorPart[CompoundSelector[TypeSelector[a]]] ComplexSelectorPart[NextSiblingCombinator[+] CompoundSelector[TypeSelector[b]]] ComplexSelectorPart[SubsequentSiblingCombinator[~] CompoundSelector[TypeSelector[c]]] ComplexSelectorPart[ColumnCombinator[| |] CompoundSelector[TypeSelector[d]]] ComplexSelectorPart[CompoundSelector[TypeSelector[e]]]]]",
            DumpPrelude("a + b ~ c || d e {}"));
        Assert.Equal(
            "SelectorList[ComplexSelector[ComplexSelectorPart[CompoundSelector[FunctionalPseudoClassSelector[: is( SelectorList[ComplexSelector[ComplexSelectorPart[CompoundSelector[TypeSelector[a]]]] , ComplexSelector[ComplexSelectorPart[CompoundSelector[ClassSelector[. b]]]]] )]]] ComplexSelectorPart[CompoundSelector[FunctionalPseudoClassSelector[: where( )]]] ComplexSelectorPart[CompoundSelector[FunctionalPseudoClassSelector[: has( SelectorList[ComplexSelector[ComplexSelectorPart[ChildCombinator[>] CompoundSelector[TypeSelector[img]]]] , ComplexSelector[ComplexSelectorPart[NextSiblingCombinator[+] CompoundSelector[TypeSelector[p]]]]] )]]]]]",
            DumpPrelude(":is(a, .b) :where() :has(> img, + p) {}"));
        Assert.Equal(
            "SelectorList[ComplexSelector[ComplexSelectorPart[CompoundSelector[TypeSelector[li] FunctionalPseudoClassSelector[: nth-last-child( NthArgument[AnPlusB[-n +3] of SelectorList[ComplexSelector[ComplexSelectorPart[CompoundSelector[ClassSelector[. x]]]]]] )]]]]]",
            DumpPrelude("li:nth-last-child(-n+3 of .x) {}"));
        Assert.Equal(
            "SelectorList[ComplexSelector[ComplexSelectorPart[CompoundSelector[FunctionalPseudoElementSelector[: : part( NameList[label active] )] FunctionalPseudoElementSelector[: : slotted( CompoundSelector[TypeSelector[span] ClassSelector[. x]] )] FunctionalPseudoClassSelector[: host( CompoundSelector[ClassSelector[. dark]] )]]]]]",
            DumpPrelude("::part(label active)::slotted(span.x):host(.dark) {}"));
        Assert.Equal(
            "SelectorList[ComplexSelector[ComplexSelectorPart[CompoundSelector[FunctionalPseudoElementSelector[: : view-transition-group( ViewTransitionPartSelector[* ClassSelector[. card]] )]]]] , ComplexSelector[ComplexSelectorPart[CompoundSelector[FunctionalPseudoClassSelector[: lang( NameList[en , \"fr\"] )]]] ComplexSelectorPart[CompoundSelector[FunctionalPseudoClassSelector[: dir( NameList[rtl] )]]] ComplexSelectorPart[CompoundSelector[FunctionalPseudoClassSelector[: state( NameList[checked] )]]]]]",
            DumpPrelude("::view-transition-group(*.card), :lang(en, \"fr\") :dir(rtl) :state(checked) {}"));
    }

    [Fact]
    public void ParseText_DocumentationExample()
    {
        #region CssSyntaxTree_ParseText
        var tree = CssSyntaxTree.ParseText(".card { color: red; &:hover { color: blue } }");
        var rule = (CssQualifiedRuleSyntax)tree.GetRoot().Statements[0];
        var selectors = (CssSelectorListSyntax)rule.Prelude!;
        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(".card", selectors.Selectors.Single().ToString());
        #endregion
    }

    [Fact]
    public void DescendantNodes_DocumentationExample()
    {
        #region CssSyntaxNode_DescendantNodes
        var tree = CssSyntaxTree.ParseText("a { color: red }");

        var kinds = new List<SyntaxKind>();
        foreach (var node in tree.GetRoot().DescendantNodes())
        {
            kinds.Add(node.Kind());
        }

        Assert.Equal([SyntaxKind.StyleRule, SyntaxKind.SelectorList, SyntaxKind.ComplexSelector, SyntaxKind.ComplexSelectorPart, SyntaxKind.CompoundSelector, SyntaxKind.TypeSelector, SyntaxKind.Block, SyntaxKind.Declaration, SyntaxKind.TokenValue], kinds);
        #endregion
    }

    [Fact]
    public void ParseText_AtRulePreludeStructure()
    {
        Assert.Equal(
            "MediaQueryList[MediaTypeQuery[not print and BooleanFeature[( color )]] , MediaConditionQuery[AndCondition[PlainFeature[( orientation : FeatureValue[TokenValue[landscape]] )] and RangeFeature[( FeatureValue[TokenValue[16] TokenValue[/] TokenValue[9]] LessThanOrEqualComparison[< =] FeatureValue[TokenValue[aspect-ratio]] )]]]]",
            DumpPrelude("@media not print and (color), (orientation: landscape) and (16/9 <= aspect-ratio) {}"));
        Assert.Equal(
            "ContainerPrelude[ContainerCondition[sidebar AndCondition[StyleQuery[style( DeclarationCondition[Declaration[--theme : TokenValue[dark]]] )] and ScrollStateQuery[scroll-state( PlainFeature[stuck : FeatureValue[TokenValue[top]]] )]]] , ContainerCondition[RangeFeature[( FeatureValue[TokenValue[inline-size]] GreaterThanComparison[>] FeatureValue[TokenValue[30em]] )]]]",
            DumpPrelude("@container sidebar style(--theme: dark) and scroll-state(stuck: top), (inline-size > 30em) {}"));
        Assert.Equal(
            "ConditionPrelude[OrCondition[SelectorFunction[selector( ComplexSelector[ComplexSelectorPart[CompoundSelector[FunctionalPseudoClassSelector[: has( SelectorList[ComplexSelector[ComplexSelectorPart[CompoundSelector[TypeSelector[a]]]]] )]]]] )] or FontTechFunction[font-tech( NameList[color-COLRv1] )] or AtRuleFunction[at-rule( NameList[@starting-style] )]]]",
            DumpPrelude("@supports selector(:has(a)) or font-tech(color-COLRv1) or at-rule(@starting-style) {}"));
        Assert.Equal(
            "ContainerPrelude[ContainerCondition[OrCondition[StyleQuery[style( RangeFeature[FeatureValue[TokenValue[1px]] LessThanComparison[<] FeatureValue[TokenValue[--x]] LessThanOrEqualComparison[< =] FeatureValue[Function[f( )] TokenValue[a]]] )] or StyleQuery[style( RangeFeature[( FeatureValue[TokenValue[--x]] EqualComparison[=] FeatureValue[TokenValue[1px]] )] )]]]]",
            DumpPrelude("@container style(1px < --x <= f() a) or style((--x = 1px)) {}"));
        Assert.Equal(
            "SelectorList[ComplexSelector[ComplexSelectorPart[CompoundSelector[FunctionalPseudoElementSelector[: : view-transition-group-children( ViewTransitionPartSelector[card ClassSelector[. a]] )]]]]]",
            DumpPrelude("::view-transition-group-children(card.a) {}"));
        Assert.Equal("NamePrelude[--a]", DumpPrelude("@color-profile --a {}"));
        Assert.Equal("PageSelectorList[PageSelector[wide PseudoPage[: left]] , PageSelector[PseudoPage[: first]]]", DumpPrelude("@page wide:left, :first {}"));
        Assert.Equal("NameList[Font One , \"Two\"]", DumpPrelude("@font-feature-values Font One, \"Two\" { @swash { fancy: 1 } }"));
        Assert.Equal("CustomMediaPrelude[--narrow MediaQueryList[MediaConditionQuery[RangeFeature[( FeatureValue[TokenValue[width]] LessThanComparison[<] FeatureValue[TokenValue[30em]] )]]]]", DumpPrelude("@custom-media --narrow (width < 30em);"));
        Assert.Equal("NamespacePrelude[svg TokenValue[url(http://www.w3.org/2000/svg)]]", DumpPrelude("@namespace svg url(http://www.w3.org/2000/svg);"));
        Assert.Equal("ImportPrelude[TokenValue[url(x.css)] ImportLayer[layer]]", DumpPrelude("@import url(x.css) layer;"));
        Assert.Equal("ScopePrelude[ScopeBoundary[( SelectorList[ComplexSelector[ComplexSelectorPart[CompoundSelector[ClassSelector[. a]]]]] )] to ScopeBoundary[( SelectorList[ComplexSelector[ComplexSelectorPart[ChildCombinator[>] CompoundSelector[ClassSelector[. b]]]]] )]]", DumpPrelude("@scope (.a) to (> .b) {}"));
        Assert.Equal("LayerPrelude[LayerName[a] , LayerName[b . c]]", DumpPrelude("@layer a, b.c;"));
        Assert.Equal("null", DumpPrelude("@layer {}"));
        Assert.Equal("GenericPrelude[TokenValue[bar] ParenthesizedBlock[( TokenValue[baz] )]]", DumpPrelude("@foo bar (baz);"));
    }

    [Fact]
    public void ParseText_RuleKinds()
    {
        var root = CssSyntaxTree.ParseText("""
            @charset "utf-8"; @import "a"; @namespace x "b"; @media x {} @supports (a: b) {} @container x {} @layer x; @scope {}
            @starting-style {} @keyframes x { from {} } @font-face {} @page { @top-left {} } @property --x {} @counter-style x {}
            @font-feature-values x { @swash {} } @font-palette-values --x {} @position-try --x {} @view-transition {}
            @custom-media --x x; @function --x() {} @top-left {} @swash {} a {}
            """).GetRoot();

        Assert.Equal(
            [
                SyntaxKind.CharsetRule, SyntaxKind.ImportRule, SyntaxKind.NamespaceRule, SyntaxKind.MediaRule, SyntaxKind.SupportsRule, SyntaxKind.ContainerRule, SyntaxKind.LayerRule, SyntaxKind.ScopeRule,
                SyntaxKind.StartingStyleRule, SyntaxKind.KeyframesRule, SyntaxKind.FontFaceRule, SyntaxKind.PageRule, SyntaxKind.PropertyRule, SyntaxKind.CounterStyleRule,
                SyntaxKind.FontFeatureValuesRule, SyntaxKind.FontPaletteValuesRule, SyntaxKind.PositionTryRule, SyntaxKind.ViewTransitionRule,
                SyntaxKind.CustomMediaRule, SyntaxKind.FunctionRule, SyntaxKind.UnknownAtRule, SyntaxKind.UnknownAtRule, SyntaxKind.StyleRule,
            ],
            root.Rules.Select(rule => rule.Kind()).ToArray());

        var keyframes = root.Rules.OfType<CssAtRuleSyntax>().Single(rule => rule.Kind() == SyntaxKind.KeyframesRule);
        Assert.Equal(SyntaxKind.KeyframeRule, Assert.Single(keyframes.Block!.Rules).Kind());

        var page = root.Rules.OfType<CssAtRuleSyntax>().Single(rule => rule.Kind() == SyntaxKind.PageRule);
        Assert.Equal(SyntaxKind.PageMarginRule, Assert.Single(page.Block!.Rules).Kind());

        var featureValues = root.Rules.OfType<CssAtRuleSyntax>().Single(rule => rule.Kind() == SyntaxKind.FontFeatureValuesRule);
        Assert.Equal(SyntaxKind.FontFeatureValueBlockRule, Assert.Single(featureValues.Block!.Rules).Kind());
    }

    [Theory]
    [InlineData("a:hover { }", SyntaxKind.StyleRule)]
    [InlineData("a:hover b { }", SyntaxKind.StyleRule)]
    [InlineData("font: bold;", SyntaxKind.Declaration)]
    [InlineData("font: { a };", SyntaxKind.Declaration)]
    [InlineData("font: { a } !important;", SyntaxKind.Declaration)]
    [InlineData("font: { a } b;", SyntaxKind.StyleRule)]
    [InlineData("font: { a } b !important;", SyntaxKind.StyleRule)]
    [InlineData("font: b { a } !important;", SyntaxKind.StyleRule)]
    [InlineData("font: { a } ! important c;", SyntaxKind.StyleRule)]
    [InlineData("font: { a } ! important { b };", SyntaxKind.StyleRule)]
    [InlineData("--x: { a } b;", SyntaxKind.Declaration)]
    [InlineData("--x:hover { }", SyntaxKind.Declaration)]
    [InlineData("foo bar;", SyntaxKind.BadDeclaration)]
    [InlineData("& > a { }", SyntaxKind.StyleRule)]
    [InlineData("div { }", SyntaxKind.StyleRule)]
    [InlineData("@media x { }", SyntaxKind.MediaRule)]
    [InlineData(";", SyntaxKind.IgnoredToken)]
    public void ParseText_NestedBlockItem_IsDeclarationOrRule(string item, SyntaxKind expected)
    {
        var rule = Assert.IsType<CssQualifiedRuleSyntax>(CssSyntaxAssert.TextIsFaithful(".parent { " + item + " }").GetRoot().Statements[0]);

        Assert.Equal(expected, rule.Block.Statements[0].Kind());
    }

    [Fact]
    public void ParseText_TopLevelSemicolon_IsPartOfTheNextRule()
    {
        var root = CssSyntaxAssert.TextIsFaithful("a; b {} c {}").GetRoot();

        Assert.Equal(2, root.Statements.Count);
        var dropped = Assert.IsType<CssQualifiedRuleSyntax>(root.Statements[0]);
        Assert.IsType<CssGenericPreludeSyntax>(dropped.Prelude);
        Assert.True(dropped.ContainsSkippedText);
        Assert.IsType<CssSelectorListSyntax>(((CssQualifiedRuleSyntax)root.Statements[1]).Prelude);
    }

    [Fact]
    public void ParseText_InvalidSelector_KeepsThePreludeAsComponentValues()
    {
        var tree = CssSyntaxAssert.TextIsFaithful("a!b { color: red } c { }");
        var rules = tree.GetRoot().Rules.Cast<CssQualifiedRuleSyntax>().ToArray();

        Assert.IsType<CssGenericPreludeSyntax>(rules[0].Prelude);
        Assert.Null(rules[0].Selectors);
        Assert.Equal("color", Assert.Single(rules[0].Block.Declarations).Name);
        Assert.NotNull(rules[1].Selectors);
        Assert.Equal("CSS0021@1:1", CssSyntaxAssert.Diagnostics(tree));
    }

    [Fact]
    public void ParseText_ByteOrderMark_IsTrivia()
    {
        var root = CssSyntaxAssert.TextIsFaithful("\uFEFF.card{}").GetRoot();
        Assert.Equal("SelectorList[ComplexSelector[ComplexSelectorPart[CompoundSelector[ClassSelector[. card]]]]]", CssSyntaxAssert.Dump(((CssQualifiedRuleSyntax)root.Statements[0]).Prelude));
        Assert.Equal("\uFEFF", root.GetFirstToken().LeadingTrivia.ToFullString());

        Assert.Equal(SyntaxKind.ImportRule, CssSyntaxAssert.TextIsFaithful("\uFEFF@import 'a.css';").GetRoot().Statements[0].Kind());

        // Only the first character of the text is a byte order mark
        Assert.Equal("a\uFEFF", CssSyntaxAssert.TextIsFaithful("a\uFEFF{}").GetRoot().GetFirstToken().Text);
        Assert.Equal("\uFEFFa", CssSyntaxAssert.TextIsFaithful(" \uFEFFa{}").GetRoot().GetFirstToken().Text);
    }

    [Fact]
    public void ParseText_InvalidMediaQuery_LeavesTheOtherQueriesAlone()
    {
        var tree = CssSyntaxAssert.TextIsFaithful("@media screen, foo bar, print {}");
        var queries = Assert.IsType<CssMediaQueryListSyntax>(Assert.IsType<CssAtRuleSyntax>(tree.GetRoot().Statements[0]).Prelude).Queries;

        Assert.Equal([SyntaxKind.MediaTypeQuery, SyntaxKind.InvalidMediaQuery, SyntaxKind.MediaTypeQuery], queries.Select(query => query.Kind()).ToArray());
    }

    [Fact]
    public void ParseText_ForgivingSelectorList_KeepsTheValidSelectors()
    {
        var tree = CssSyntaxAssert.TextIsFaithful(":is(a, !, .b) {}");
        var pseudo = tree.GetRoot().DescendantNodes().OfType<CssFunctionalPseudoSelectorSyntax>().Single();

        Assert.Equal([SyntaxKind.ComplexSelector, SyntaxKind.InvalidSelector, SyntaxKind.ComplexSelector], pseudo.Selectors!.Selectors.Select(selector => selector.Kind()).ToArray());
        Assert.Equal(DiagnosticSeverity.Warning, Assert.Single(tree.GetDiagnostics()).Severity);
    }

    [Fact]
    public void ParseText_Declaration()
    {
        var tree = CssSyntaxAssert.TextIsFaithful("a { --Main-Color : rgb( 0 0 0 ) /* x */ ! IMPORTANT ; c\\6f lor: red }");
        var declarations = tree.GetRoot().DescendantNodes().OfType<CssDeclarationSyntax>().ToArray();

        Assert.Equal("--Main-Color", declarations[0].Name);
        Assert.True(declarations[0].IsCustomProperty);
        Assert.True(declarations[0].IsImportant);
        Assert.Equal("rgb( 0 0 0 )", declarations[0].GetValueText());
        Assert.Equal("rgb", Assert.IsType<CssFunctionSyntax>(Assert.Single(declarations[0].Values)).Name);
        Assert.Equal("color", declarations[1].Name);
        Assert.Equal("c\\6f lor", declarations[1].NameToken.Text);
        Assert.False(declarations[1].IsImportant);
        Assert.False(declarations[1].SemicolonToken.IsPresent());
    }

    [Fact]
    public void ParseText_CommentsAreTrivia()
    {
        var tree = CssSyntaxAssert.TextIsFaithful("/* a */\na { /* b */ color: red; /* c */\n}");
        var comments = tree.GetRoot().DescendantComments().Select(comment => comment.ToFullString()).ToArray();

        Assert.Equal(["/* a */", "/* b */", "/* c */"], comments);
    }

    [Fact]
    public void ParseText_TrailingTriviaEndsAtTheLineBreak()
    {
        var tree = CssSyntaxAssert.TextIsFaithful("a { color: red; /* same line */\n  /* next line */ b: c }");
        var declarations = tree.GetRoot().DescendantNodes().OfType<CssDeclarationSyntax>().ToArray();

        Assert.Equal(" /* same line */\n", declarations[0].SemicolonToken.TrailingTrivia.ToFullString());
        Assert.Equal("  /* next line */ ", declarations[1].NameToken.LeadingTrivia.ToFullString());
    }

    [Theory]
    [InlineData("a { b: c /* x */\n d: e }", SyntaxKind.IdentToken, "c", "c", " /* x */\n", " ")]
    [InlineData("a { b: 1px /* x */\r\n\n d: e }", SyntaxKind.DimensionToken, "1px", "1px", " /* x */\r\n", "\n ")]
    [InlineData("a { b: url(x) /* x */\n}", SyntaxKind.UrlToken, "url(x)", "x", " /* x */\n", "")]
    [InlineData("a { b: \"x\"/* x */\n}", SyntaxKind.StringToken, "\"x\"", "x", "/* x */\n", "")]
    [InlineData("a { b: \"\" }", SyntaxKind.StringToken, "\"\"", "", " ", "")]
    [InlineData("a { b: 'a\"b' }", SyntaxKind.StringToken, "'a\"b'", "a\"b", " ", "")]
    [InlineData("a { b: \"abc\\41 d\" }", SyntaxKind.StringToken, "\"abc\\41 d\"", "abcAd", " ", "")]
    [InlineData("a { b: \"ab\\\ncd\" }", SyntaxKind.StringToken, "\"ab\\\ncd\"", "abcd", " ", "")]
    [InlineData("a { b: \"ab\0c\" }", SyntaxKind.StringToken, "\"ab\0c\"", "ab�c", " ", "")]
    [InlineData("a { b: \"ab😀c\" }", SyntaxKind.StringToken, "\"ab😀c\"", "ab😀c", " ", "")]
    [InlineData("a { b: \"abc", SyntaxKind.StringToken, "\"abc", "abc", "", "")]
    [InlineData("a { b: \"abc\\", SyntaxKind.StringToken, "\"abc\\", "abc", "", "")]
    [InlineData("a { b: \"abc\n }", SyntaxKind.BadStringToken, "\"abc", "\"abc", "\n", " ")]
    [InlineData("a { b: \"abc\r\n }", SyntaxKind.BadStringToken, "\"abc", "\"abc", "\r\n", " ")]
    public void ParseText_TokenAndTrivia(string text, SyntaxKind kind, string expectedText, string expectedValue, string expectedTrailingTrivia, string expectedNextLeadingTrivia)
    {
        var tree = CssSyntaxAssert.TextIsFaithful(text);
        var tokens = tree.GetRoot().DescendantTokens().ToArray();
        var index = Array.FindIndex(tokens, token => token.IsKind(kind) && token.Text == expectedText);
        var token = tokens[index];

        Assert.Equal(expectedText, token.Text);
        Assert.Equal(expectedValue, token.ValueText);
        Assert.Equal(" ", tokens[index - 1].TrailingTrivia.ToFullString());
        Assert.Equal("", token.LeadingTrivia.ToFullString());
        Assert.Equal(expectedTrailingTrivia, token.TrailingTrivia.ToFullString());
        Assert.Equal(expectedNextLeadingTrivia, tokens[index + 1].LeadingTrivia.ToFullString());
    }

    [Fact]
    public void ParseText_Tokens()
    {
        var tree = CssSyntaxAssert.TextIsFaithful("a { b: 10px 1.5e2% -3 #fff #1a \"\\41 b\" url( x\\)y ) \\@x @y }");
        var tokens = tree.GetRoot().DescendantTokens().ToArray();

        var dimension = tokens.Single(token => token.IsKind(SyntaxKind.DimensionToken));
        Assert.Equal(10, dimension.GetNumericValue());
        Assert.Equal("px", dimension.GetUnit());
        Assert.True(dimension.IsInteger());

        var percentage = tokens.Single(token => token.IsKind(SyntaxKind.PercentageToken));
        Assert.Equal(150, percentage.GetNumericValue());
        Assert.False(percentage.IsInteger());

        Assert.Equal(-3, tokens.Single(token => token.IsKind(SyntaxKind.NumberToken)).GetNumericValue());

        var hashes = tokens.Where(token => token.IsKind(SyntaxKind.HashToken)).ToArray();
        Assert.True(hashes[0].IsIdHash());
        Assert.Equal("fff", hashes[0].ValueText);
        Assert.False(hashes[1].IsIdHash());

        Assert.Equal("Ab", tokens.Single(token => token.IsKind(SyntaxKind.StringToken)).ValueText);
        Assert.Equal("x)y", tokens.Single(token => token.IsKind(SyntaxKind.UrlToken)).ValueText);
        Assert.Equal("@x", tokens.Single(token => token.IsKind(SyntaxKind.IdentToken) && token.Text == "\\@x").ValueText);
        Assert.Equal("y", tokens.Single(token => token.IsKind(SyntaxKind.AtKeywordToken)).ValueText);

        // Outside the value of unicode-range, U+1F?? is an identifier, a dimension, and question marks.
        Assert.Equal(
            [SyntaxKind.IdentToken, SyntaxKind.DimensionToken, SyntaxKind.DelimToken, SyntaxKind.DelimToken],
            CssSyntaxTree.ParseText("a { b: U+1F?? }").GetRoot().DescendantTokens().Skip(4).Take(4).Select(token => token.Kind()).ToArray());
    }

    [Fact]
    public void ParseText_UnicodeRange()
    {
        var tree = CssSyntaxAssert.TextIsFaithful("@font-face { unicode-range: U+0-7F, u+4??, U+1F600; }");
        var ranges = tree.GetRoot().DescendantTokens().Where(token => token.IsKind(SyntaxKind.UnicodeRangeToken)).Select(token => token.GetUnicodeRange()).ToArray();

        Assert.Equal([(0x0, 0x7F), (0x400, 0x4FF), (0x1F600, 0x1F600)], ranges.Select(range => range!.Value).ToArray());
        Assert.Equal("", CssSyntaxAssert.Diagnostics(tree));
    }

    [Theory]
    [InlineData("odd", 2, 1)]
    [InlineData("EVEN", 2, 0)]
    [InlineData("3", 0, 3)]
    [InlineData("-n+3", -1, 3)]
    [InlineData("2n + 1", 2, 1)]
    [InlineData("2n- 1", 2, -1)]
    [InlineData("+n-1", 1, -1)]
    [InlineData("-2n -1", -2, -1)]
    [InlineData("n-2147483648", 1, int.MinValue)]
    [InlineData("n- 2147483648", 1, int.MinValue)]
    [InlineData("n - 2147483648", 1, int.MinValue)]
    [InlineData("n -2147483648", 1, int.MinValue)]
    [InlineData("n-99999999999", 1, int.MinValue)]
    [InlineData("n- 99999999999", 1, int.MinValue)]
    [InlineData("n - 99999999999", 1, int.MinValue)]
    [InlineData("n -99999999999", 1, int.MinValue)]
    [InlineData("2n-2147483647", 2, -2147483647)]
    [InlineData("2n- 2147483647", 2, -2147483647)]
    [InlineData("n+2147483648", 1, int.MaxValue)]
    public void AnPlusB_ComputesAAndB(string expression, int a, int b)
    {
        var tree = CssSyntaxAssert.TextIsFaithful(":nth-child(" + expression + ") {}");
        var anPlusB = tree.GetRoot().DescendantNodes().OfType<CssAnPlusBSyntax>().Single();

        Assert.True(anPlusB.IsValid);
        Assert.Equal(a, anPlusB.A);
        Assert.Equal(b, anPlusB.B);
    }

    [Fact]
    public void Selectors_ComputedMembers()
    {
        var tree = CssSyntaxAssert.TextIsFaithful("a.b > c + d ~ e || f g::before:hover, [x~='y' I], [x], [x|=y s] {}");
        var root = tree.GetRoot();
        var parts = root.DescendantNodes().OfType<CssComplexSelectorPartSyntax>().Select(part => part.CombinatorKind).ToArray();

        Assert.Equal(
            [CssCombinatorKind.None, CssCombinatorKind.Child, CssCombinatorKind.NextSibling, CssCombinatorKind.SubsequentSibling, CssCombinatorKind.Column, CssCombinatorKind.Descendant, CssCombinatorKind.None, CssCombinatorKind.None, CssCombinatorKind.None],
            parts);

        var attributes = root.DescendantNodes().OfType<CssAttributeSelectorSyntax>().ToArray();
        Assert.Equal([CssAttributeOperator.Includes, CssAttributeOperator.None, CssAttributeOperator.DashMatch], attributes.Select(attribute => attribute.Operator).ToArray());
        Assert.Equal(["y", null, "y"], attributes.Select(attribute => attribute.Value).ToArray());
        Assert.Equal([true, null, false], attributes.Select(attribute => attribute.IsCaseInsensitive).ToArray());

        var pseudo = root.DescendantNodes().OfType<CssPseudoSelectorSyntax>().ToArray();
        Assert.Equal(["before", "hover"], pseudo.Select(selector => selector.Name).ToArray());
        Assert.Equal([true, false], pseudo.Select(selector => selector.IsPseudoElement).ToArray());

        var list = Assert.IsType<CssSelectorListSyntax>(((CssQualifiedRuleSyntax)root.Statements[0]).Prelude);
        Assert.False(list.IsRelative);
        Assert.Equal(["b"], root.DescendantNodes().OfType<CssClassSelectorSyntax>().Select(selector => selector.Name).ToArray());
    }

    [Fact]
    public void Selectors_RelativeInNestedRule()
    {
        var root = CssSyntaxAssert.TextIsFaithful("a { > b {} }").GetRoot();
        var nested = root.DescendantNodes().OfType<CssQualifiedRuleSyntax>().Last();

        Assert.True(nested.Selectors!.IsRelative);
    }

    [Fact]
    public void Selectors_LegacyPseudoElementsWithOneColon()
    {
        var root = CssSyntaxAssert.TextIsFaithful("a:before, a:first-line, a:hover {}").GetRoot();

        Assert.Equal([true, true, false], root.DescendantNodes().OfType<CssPseudoSelectorSyntax>().Select(selector => selector.IsPseudoElement).ToArray());
    }

    [Fact]
    public void AtRules_ComputedMembers()
    {
        var root = CssSyntaxAssert.TextIsFaithful("@layer a.b.c; @keyframes x { from, 50%, to {} } @MEDIA print {} @container (width > 1px) { }").GetRoot();
        var rules = root.Rules.Cast<CssAtRuleSyntax>().ToArray();

        Assert.Equal(["a", "b", "c"], Assert.Single(Assert.IsType<CssLayerPreludeSyntax>(rules[0].Prelude).Names).Parts);
        Assert.Equal("a.b.c", Assert.IsType<CssLayerPreludeSyntax>(rules[0].Prelude).Names[0].Name);
        Assert.Equal("x", Assert.IsType<CssNamePreludeSyntax>(rules[1].Prelude).Name);
        Assert.Equal([0, 50, 100], root.DescendantNodes().OfType<CssKeyframeSelectorSyntax>().Select(selector => selector.Offset).ToArray());
        Assert.Equal("MEDIA", rules[2].Name);
        Assert.Equal(SyntaxKind.MediaRule, rules[2].Kind());
        Assert.Equal("width", root.DescendantNodes().OfType<CssRangeFeatureSyntax>().Single().Name);
    }

    [Theory]
    [InlineData("(1px < width)", "width")]
    [InlineData("(1px < width < 2px)", "width")]
    [InlineData("style(--x > a)", "--x")]
    [InlineData("style(a < --x)", "--x")]
    [InlineData("style(1 < 2 < --x)", "--x")]
    [InlineData("style(1 < 2)", "")]
    public void RangeFeature_Name(string condition, string expected)
    {
        var root = CssSyntaxAssert.TextIsFaithful("@container " + condition + " {}").GetRoot();

        Assert.Equal(expected, root.DescendantNodes().OfType<CssRangeFeatureSyntax>().Single().Name);
    }

    [Fact]
    public void ParseText_DeclarationList()
    {
        var tree = CssSyntaxAssert.TextIsFaithful("color: red; margin: 0 auto !important", new CssParseOptions { SourceKind = CssSourceKind.DeclarationList });

        Assert.Equal(["color", "margin"], tree.GetRoot().Declarations.Select(declaration => declaration.Name).ToArray());
        Assert.Equal("", CssSyntaxAssert.Diagnostics(tree));
        Assert.Equal(CssSourceKind.DeclarationList, tree.Options.SourceKind);
    }

    [Fact]
    public void ParseText_DeclarationList_ReportsRulesAndStrayBraces()
    {
        var tree = CssSyntaxAssert.TextIsFaithful("a: b; } c { }", new CssParseOptions { SourceKind = CssSourceKind.DeclarationList });

        Assert.Equal("CSS0012@6:1 CSS0014@8:1", CssSyntaxAssert.Diagnostics(tree));
    }

    [Fact]
    public void ParseText_DeepNesting_ReportsInsteadOfOverflowingTheStack()
    {
        var text = new string('{', 100_000) + new string('}', 100_000) + string.Concat(Enumerable.Repeat("a{", 100_000)) + string.Concat(Enumerable.Repeat(":is(", 50_000)) + "@media " + new string('(', 50_000);
        CssSyntaxTree? tree = null;

        var thread = new Thread(() => tree = CssSyntaxTree.ParseText(text, new CssParseOptions { MaxDepth = int.MaxValue }), maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();

        Assert.NotNull(tree);
        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Contains(tree.GetDiagnostics(), diagnostic => diagnostic.Id == "CSS0016");
    }

    [Theory]
    [InlineData("a{b{c{d{e{}}}}}")]
    [InlineData("a{b:f(g(h(i(j()))))}")]
    [InlineData(":is(:is(:is(:is(:is(a))))){}")]
    [InlineData("@media ((((((a)))))){}")]
    public void ParseText_MaxDepth_KeepsTheRestAsSkippedText(string text)
    {
        var tree = CssSyntaxAssert.TextIsFaithful(text, new CssParseOptions { MaxDepth = 3 });

        Assert.Contains(tree.GetDiagnostics(), diagnostic => diagnostic.Id == "CSS0016");
    }

    [Theory]
    [InlineData("p{", "a:b{}", "}", CssSourceKind.StyleSheet)]
    [InlineData("p{", "b:{}", "}", CssSourceKind.StyleSheet)]
    [InlineData("@foo{", "a:hover{color:red}", "}", CssSourceKind.StyleSheet)]
    [InlineData("", "a:b{}", "", CssSourceKind.DeclarationList)]
    public void ParseText_ManyNestedRulesThatStartLikeDeclarations_IsLinear(string start, string rule, string end, CssSourceKind sourceKind)
    {
        // Looking for the end of the block from each rule takes minutes
        const int Count = 200_000;
        var tree = CssSyntaxTree.ParseText(start + string.Concat(Enumerable.Repeat(rule, Count)) + end, new CssParseOptions { SourceKind = sourceKind });

        var statements = tree.GetRoot().Statements;
        if (sourceKind == CssSourceKind.StyleSheet)
        {
            statements = ((CssRuleSyntax)statements[0]).GetBlock()!.Statements;
        }

        Assert.Equal(Count, statements.Count);
        Assert.IsType<CssQualifiedRuleSyntax>(statements[0]);
    }

    [Theory]
    [InlineData("@media ", "(", "(", " x)", "{}")]
    [InlineData("@supports ", "(", "(", " x)", "{}")]
    [InlineData("@container ", "(", "(", " x)", "{}")]
    [InlineData("@container ", "style(", "(", " x)", "{}")]
    [InlineData("", ":is(", ":is(", " !)", "{}")]
    [InlineData("", ":is(", ":not(:is(", " !))", "{}")]
    [InlineData("@supports selector(", ":is(", ":is(", " !)", "){}")]
    public void ParseText_NestedFailedConstructs_AreNotBuiltAgainAtEachLevel(string start, string inner, string open, string close, string end)
    {
        // Each level fails on its last token, after everything in it was read. Reading it again at each level multiplies the
        // allocations by the depth.
        var content = string.Concat(Enumerable.Repeat("a ", 10_000));
        var shallow = Measure(1);
        var deep = Measure(50);

        Assert.True(deep < shallow * 4, $"{deep} bytes were allocated for 50 levels, and {shallow} for one.");

        long Measure(int depth)
        {
            var text = start + string.Concat(Enumerable.Repeat(open, depth)) + inner + content + ")" + string.Concat(Enumerable.Repeat(close, depth)) + end;
            var before = GC.GetAllocatedBytesForCurrentThread();
            var tree = CssSyntaxTree.ParseText(text);
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

            Assert.Equal(text, tree.GetRoot().ToFullString());
            Assert.NotEmpty(tree.GetDiagnostics());
            return allocated;
        }
    }

    [Theory]
    [InlineData("@media ((((a) x) x) x) {}", "MediaQueryList[MediaConditionQuery[GeneralEnclosed[ParenthesizedBlock[( ParenthesizedBlock[( ParenthesizedBlock[( ParenthesizedBlock[( TokenValue[a] )] TokenValue[x] )] TokenValue[x] )] TokenValue[x] )]]]]")]
    [InlineData("@supports (f([a (b] c) x] y) z) {}", "ConditionPrelude[GeneralEnclosed[ParenthesizedBlock[( Function[f( BracketedBlock[[ TokenValue[a] ParenthesizedBlock[( TokenValue[b] TokenValue[]] TokenValue[c] )] TokenValue[x] ]] TokenValue[y] )] TokenValue[z] )]]]")]
    [InlineData(":is(:is((a !) !) !) {}", "SelectorList[ComplexSelector[ComplexSelectorPart[CompoundSelector[FunctionalPseudoClassSelector[: is( SelectorList[InvalidSelector[TokenValue[:] Function[is( ParenthesizedBlock[( TokenValue[a] TokenValue[!] )] TokenValue[!] )] TokenValue[!]]] )]]]]]")]
    public void ParseText_NestedFailedConstructs_KeepTheValues(string text, string expected)
        => Assert.Equal(expected, DumpPrelude(text));

    [Fact]
    public void ParseText_RepeatedTexts_AreShared()
    {
        // The cache of the lexer grows with the text: this one is long enough for each text to have its place
        var root = CssSyntaxTree.ParseText(string.Concat(Enumerable.Repeat(".card {\n  margin: 10px calc(1px);\n  color: #abc;\n}\n", 500))).GetRoot();
        var first = root.Statements[0].DescendantTokens().ToArray();
        var last = root.Statements[^1].DescendantTokens().ToArray();

        Assert.HasCount(first.Length, last);
        for (var i = 0; i < first.Length; i++)
        {
            Assert.Equal(first[i].Text, last[i].Text);
            Assert.Same(first[i].Text, last[i].Text);
            if (first[i].Kind() is SyntaxKind.OpenBraceToken or SyntaxKind.ColonToken or SyntaxKind.SemicolonToken)
            {
                Assert.True(first[i].IsIncrementallyIdenticalTo(last[i]));
            }
        }
    }

    [Fact]
    public void ParseOptions_Validate()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CssParseOptions { MaxDepth = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new CssParseOptions { SourceKind = (CssSourceKind)42 });
        Assert.Equal(CssParseOptions.DefaultMaxDepth, CssParseOptions.Default.MaxDepth);
    }

    [Fact]
    public void ParseText_EveryPrefixAndEveryDeletion_StillRoundTrips()
    {
        const string Text = """
            @import url("a.css") layer(x) supports(display: grid) screen;
            @media (400px <= width < 800px), print { .a:is(.b, #c) > d::before { e: f(g) !important; } }
            .x { &:hover { y: z } @container s style(--v: 1) { w: "q\"" } }
            @keyframes k { from { o: 0 } 50% {} } :nth-child(2n+1 of [a|=b i]) {}
            """;

        for (var length = 0; length <= Text.Length; length++)
        {
            Check(Text[..length]);
        }

        for (var index = 0; index < Text.Length; index++)
        {
            Check(Text.Remove(index, 1));
        }

        static void Check(string candidate)
        {
            var tree = ParseWithTimeout(candidate);
            CssSyntaxAssert.TextIsFaithful(candidate, tree);
        }
    }

    [Fact]
    public void ParseText_RandomFragments_StillRoundTrip()
    {
        string[] fragments =
        [
            "{", "}", "(", ")", "[", "]", ";", ":", "::", ",", ">", "+", "~", "||", "|", "&", "*", ".", "#", "#a", "@media", "@supports",
            "@container", "@layer", "@scope", "@import", "@keyframes", "@page", "@font-face", "@foo", "and", "or", "not", "only", "of", "to",
            "url(", "url(a)", "\"", "'", "\"s\"", "/*", "*/", "<!--", "-->", "\\", "\n", " ", "!important", "!", "--x", "2n+1", "odd", "a",
            "div", ".b", ":hover", "::before", ":is(", ":not(", ":has(", ":nth-child(", "selector(", "style(", "(width", ">=", "<", "=", "600px",
            "16/9", "50%", "from", "U+0-7F", "unicode-range:", "calc(", "var(--x)", "😀", "\u0000",
        ];

        var random = new DeterministicRandom(42);
        var builder = new StringBuilder();
        for (var iteration = 0; iteration < 2000; iteration++)
        {
            builder.Clear();
            var count = random.Next(30);
            for (var i = 0; i < count; i++)
            {
                builder.Append(fragments[random.Next(fragments.Length)]);
                if (random.Next(3) == 0)
                {
                    builder.Append(' ');
                }
            }

            var text = builder.ToString();
            var tree = ParseWithTimeout(text);
            CssSyntaxAssert.TextIsFaithful(text, tree);
            CssSyntaxAssert.TextIsFaithful(text, CssSyntaxTree.ParseText(text, new CssParseOptions { SourceKind = CssSourceKind.DeclarationList }));
        }
    }

    [Fact]
    public void ReplaceNode_KeepsTheRestOfTheText()
    {
        var tree = CssSyntaxTree.ParseText("a {\n  color: red; /* keep */\n  margin: 0;\n}\n");
        var root = tree.GetRoot();
        var color = root.DescendantNodes().OfType<CssDeclarationSyntax>().First();
        var value = Assert.IsType<CssTokenValueSyntax>(Assert.Single(color.Values));

        var newRoot = root.ReplaceNode(value, value.WithToken(SyntaxFactory.Identifier("blue").WithTriviaFrom(value.Token)));

        Assert.Equal("a {\n  color: blue; /* keep */\n  margin: 0;\n}\n", newRoot.ToFullString());
        Assert.Equal("", CssSyntaxAssert.Diagnostics(tree.WithRoot(newRoot)));
    }

    [Fact]
    public void RemoveNode_RemovesTheDeclaration()
    {
        var root = CssSyntaxTree.ParseText("a {\n  color: red;\n  margin: 0;\n}\n").GetRoot();
        var color = root.DescendantNodes().OfType<CssDeclarationSyntax>().First();

        var newRoot = root.RemoveNode(color, SyntaxRemoveOptions.KeepNoTrivia);

        Assert.Equal("a {\n  margin: 0;\n}\n", newRoot.ToFullString());
    }

    [Fact]
    public void InsertNodesAfter_AddsADeclaration()
    {
        var root = CssSyntaxTree.ParseText("a { color: red; }").GetRoot();
        var color = root.DescendantNodes().OfType<CssDeclarationSyntax>().First();

        var newRoot = root.InsertNodesAfter(color, [SyntaxFactory.Declaration("margin", SyntaxFactory.CssTokenValue(SyntaxFactory.Number(0)))]);

        // The space after "red;" is the trailing trivia of its semicolon, so it stays where it is.
        Assert.Equal("a { color: red; margin: 0;}", newRoot.ToFullString());
        Assert.Equal("", CssSyntaxAssert.Diagnostics(CssSyntaxTree.Create(newRoot)));
    }

    [Theory]
    [InlineData("a > b {}", 1, ">", "+", SyntaxKind.NextSiblingCombinator)]
    [InlineData("a || b {}", 1, "|", ">", SyntaxKind.ChildCombinator)]
    [InlineData("a + b {}", 1, "+", "~", SyntaxKind.SubsequentSiblingCombinator)]
    [InlineData("a:hover {}", 2, "hover", "before", SyntaxKind.PseudoElementSelector)]
    [InlineData("a:before {}", 2, "before", "hover", SyntaxKind.PseudoClassSelector)]
    [InlineData("a::hover {}", 3, "hover", "before", SyntaxKind.PseudoElementSelector)]
    [InlineData("@media (width >= 1px) {}", 3, ">", "<", SyntaxKind.LessThanOrEqualComparison)]
    [InlineData("@media (width > 1px) {}", 3, ">", "=", SyntaxKind.EqualComparison)]
    [InlineData("@media (a) and (b) {}", 4, "and", "or", SyntaxKind.OrCondition)]
    [InlineData("@container style(--a: b) {}", 1, "style(", "scroll-state(", SyntaxKind.ScrollStateQuery)]
    [InlineData("@media print {}", 0, "@media", "@layer", SyntaxKind.LayerRule)]
    [InlineData("@media print {}", 0, "@media", "@foo", SyntaxKind.UnknownAtRule)]
    [InlineData("@page { @top-left {} }", 2, "@top-left", "@bottom-left", SyntaxKind.PageMarginRule)]
    [InlineData("@page { @top-left {} }", 2, "@top-left", "@foo", SyntaxKind.UnknownAtRule)]
    [InlineData("@font-feature-values a { @swash {} }", 3, "@swash", "@ornaments", SyntaxKind.FontFeatureValueBlockRule)]
    public void ReplaceToken_KindIsTheOneOfTheTokens(string text, int tokenIndex, string oldText, string newText, SyntaxKind expected)
    {
        var root = CssSyntaxTree.ParseText(text).GetRoot();
        var token = root.DescendantTokens().ElementAt(tokenIndex);
        Assert.Equal(oldText, token.Text);
        var replacement = CssSyntaxTree.ParseText(newText).GetRoot().DescendantTokens().First();

        var byToken = root.ReplaceToken(token, replacement.WithTriviaFrom(token));
        var byRewriter = (CssStyleSheetSyntax)new TokenRewriter(token, replacement.WithTriviaFrom(token)).Visit(root)!;

        Assert.Equal(expected, byToken.DescendantTokens().ElementAt(tokenIndex).Parent!.Kind());
        Assert.Equal(byToken.ToFullString(), byRewriter.ToFullString());
        Assert.Equal(byToken.DescendantNodes().Select(node => node.Kind()), byRewriter.DescendantNodes().Select(node => node.Kind()));
    }

    private sealed class TokenRewriter(SyntaxToken oldToken, SyntaxToken newToken) : CssSyntaxRewriter
    {
        public override SyntaxToken VisitToken(SyntaxToken token) => token == oldToken ? newToken : token;
    }

    [Fact]
    public void With_KindIsTheOneOfTheTokens()
    {
        var root = CssSyntaxTree.ParseText("a > b:hover:is(c) { d: (e) } @media (width >= 1px) {}").GetRoot();

        var part = root.DescendantNodes().OfType<CssComplexSelectorPartSyntax>().Single(node => node.Combinator is not null);
        Assert.Equal(CssCombinatorKind.NextSibling, part.WithCombinator(part.Combinator!.WithToken(SyntaxFactory.Token(SyntaxKind.PlusToken))).CombinatorKind);

        var pseudo = root.DescendantNodes().OfType<CssPseudoSelectorSyntax>().Single();
        Assert.False(pseudo.IsPseudoElement);
        Assert.True(pseudo.WithSecondColonToken(SyntaxFactory.Token(SyntaxKind.ColonToken)).WithNameToken(SyntaxFactory.Identifier("before")).IsPseudoElement);

        var function = root.DescendantNodes().OfType<CssFunctionalPseudoSelectorSyntax>().Single();
        Assert.Equal(SyntaxKind.FunctionalPseudoElementSelector, function.WithSecondColonToken(SyntaxFactory.Token(SyntaxKind.ColonToken)).Kind());

        var block = root.DescendantNodes().OfType<CssSimpleBlockSyntax>().Single();
        Assert.Equal(SyntaxKind.BracketedBlock, block.WithOpenToken(SyntaxFactory.Token(SyntaxKind.OpenBracketToken)).Kind());

        var comparison = root.DescendantNodes().OfType<CssComparisonSyntax>().Single();
        Assert.Equal(SyntaxKind.LessThanOrEqualComparison, comparison.WithOperatorToken(SyntaxFactory.Token(SyntaxKind.LessThanToken)).Kind());
        Assert.Equal(SyntaxKind.GreaterThanComparison, comparison.WithEqualsToken(default).Kind());

        var atRule = root.DescendantNodes().OfType<CssAtRuleSyntax>().Single();
        Assert.Equal(SyntaxKind.SupportsRule, atRule.WithAtKeywordToken(SyntaxFactory.AtKeyword("supports")).Kind());
    }

    [Theory]
    [MemberData(nameof(ValidSamples))]
    public void Rewriter_ChangingTrivia_KeepsTheKinds(string text)
    {
        var root = CssSyntaxTree.ParseText(text).GetRoot();
        var rewritten = new TriviaRewriter().Visit(root)!;

        Assert.Equal(root.DescendantNodes().Select(node => node.Kind()), rewritten.DescendantNodes().Select(node => ((CssSyntaxNode)node).Kind()));
    }

    private sealed class TriviaRewriter : CssSyntaxRewriter
    {
        public override SyntaxToken VisitToken(SyntaxToken token) => token.WithTrailingTrivia(SyntaxFactory.Space);
    }

    [Fact]
    public void SyntaxFactory_DocumentationExample()
    {
        #region SyntaxFactory_Declaration
        var declaration = SyntaxFactory.Declaration("color", SyntaxFactory.CssTokenValue(SyntaxFactory.Identifier("red")));
        Assert.Equal("color: red;", declaration.ToFullString());
        #endregion
    }

    [Theory]
    [InlineData("@media (a) and (b) {}", "@media (a) and (b) and (c) {}")]
    [InlineData("@media (a) or (b) {}", "@media (a) or (b) or (c) {}")]
    public void InsertNodesAfter_SeparatesConditionsWithTheKeywordOfTheChain(string text, string expected)
    {
        var root = CssSyntaxTree.ParseText(text).GetRoot();
        var chain = root.DescendantNodes().OfType<CssConditionChainSyntax>().Single();
        var condition = CssSyntaxTree.ParseText("@media (c) {}").GetRoot().DescendantNodes().OfType<CssBooleanFeatureSyntax>().Single();

        var newRoot = root.InsertNodesAfter(chain.Operands[1], [condition]);

        Assert.Equal(expected, newRoot.ToFullString());
        Assert.Equal("", CssSyntaxAssert.Diagnostics(CssSyntaxTree.Create(newRoot)));
    }

    [Theory]
    [InlineData("} body { display: none")]
    [InlineData("a")]
    [InlineData(" /* */")]
    [InlineData("\u00A0")]
    public void SyntaxFactory_Trivia_RejectsOtherText(string text)
    {
        Assert.Throws<ArgumentException>(() => SyntaxFactory.Whitespace(text));
        Assert.Throws<ArgumentException>(() => SyntaxFactory.EndOfLine(text));
    }

    [Fact]
    public void SyntaxFactory_Trivia_AcceptsWhitespace()
    {
        Assert.Equal(" \t\r\n\f", SyntaxFactory.Whitespace(" \t\r\n\f").ToFullString());
        Assert.Equal("\r\n", SyntaxFactory.EndOfLine("\r\n").ToFullString());
        Assert.Throws<ArgumentException>(() => SyntaxFactory.EndOfLine(" "));
    }

    [Theory]
    [InlineData("a.png")]
    [InlineData("a b\")\\(")]
    [InlineData("a\nb")]
    [InlineData("")]
    public void SyntaxFactory_Url_ReadsBackAsItself(string url)
    {
        var text = "a{" + SyntaxFactory.Declaration("b", SyntaxFactory.Url(url)).ToFullString() + "}";
        var root = CssSyntaxAssert.TextIsFaithful(text).GetRoot();
        Assert.Empty(root.GetDiagnostics());

        var function = root.DescendantNodes().OfType<CssFunctionSyntax>().Single();
        Assert.Equal("url", function.Name);
        Assert.Equal(url, function.DescendantTokens().Single(token => token.IsKind(SyntaxKind.StringToken)).ValueText);
    }

    [Fact]
    public void SyntaxFactory_Identifier_EscapesUnusualCharacters()
    {
        Assert.Equal("\\a0 red", SyntaxFactory.Identifier("\u00A0red").Text);
        Assert.Equal("a\\2014 b", SyntaxFactory.Identifier("a\u2014b").Text);
        Assert.Equal("caf\u00E9\uD83D\uDE00", SyntaxFactory.Identifier("caf\u00E9\uD83D\uDE00").Text);
        Assert.False(SyntaxFacts.IsValidIdentifier("a\u2014b"));
        Assert.True(SyntaxFacts.IsValidIdentifier("caf\u00E9"));
    }

    [Fact]
    public void SyntaxFactory_TokensReadBackAsThemselves()
    {
        var tokens = new[]
        {
            SyntaxFactory.Identifier("a b"),
            SyntaxFactory.Identifier("1st"),
            SyntaxFactory.Identifier("-"),
            SyntaxFactory.Identifier("--x"),
            SyntaxFactory.Identifier("\0nul"),
            SyntaxFactory.Identifier("1\uDC00\uDC00x"),
            SyntaxFactory.Identifier("x\uDC00y\uD83D\uDE00"),
            SyntaxFactory.StringToken("\0\uD800", '"'),
            SyntaxFactory.Hash("a\0"),
            SyntaxFactory.AtKeyword("\uD800x"),
            SyntaxFactory.FunctionToken("f\0"),
            SyntaxFactory.StringToken("it's \"quoted\"\n", '"'),
            SyntaxFactory.StringToken("it's", '\''),
            SyntaxFactory.Number(-1.5),
            SyntaxFactory.Number(1e21),
            SyntaxFactory.Percentage(50),
            SyntaxFactory.Dimension(10, "px"),
            SyntaxFactory.Dimension(1, "e3"),
            SyntaxFactory.Hash("1a"),
            SyntaxFactory.AtKeyword("media"),
            SyntaxFactory.FunctionToken("rgb"),
        };

        foreach (var token in tokens)
        {
            var reparsed = CssSyntaxTree.ParseText("a { b: " + token.Text + (token.IsKind(SyntaxKind.FunctionToken) ? ")" : "") + " }").GetRoot().DescendantTokens().ElementAt(4);

            Assert.Equal(token.Kind(), reparsed.Kind());
            Assert.Equal(token.ValueText, reparsed.ValueText);
            Assert.Equal(token.Value, reparsed.Value);
        }

        Assert.Equal("\uFFFDnul", SyntaxFactory.Identifier("\0nul").ValueText);
        Assert.Equal("x\uFFFDy\uD83D\uDE00", SyntaxFactory.Identifier("x\uDC00y\uD83D\uDE00").ValueText);
        Assert.Equal("1\uFFFD\uFFFDx", CssSyntaxTree.ParseText("a { b: \\31 \uDC00\uDC00x }").GetRoot().DescendantTokens().ElementAt(4).ValueText);
        Assert.Equal("e3", SyntaxFactory.Dimension(1, "e3").GetUnit());
        Assert.Throws<ArgumentOutOfRangeException>(() => SyntaxFactory.Number(double.NaN));
        Assert.Throws<ArgumentException>(() => SyntaxFactory.Comment("a */ b"));
        Assert.Equal("/* note */", SyntaxFactory.Comment("note").ToFullString());
    }

    [Theory]
    [InlineData("inherit", true)]
    [InlineData("INITIAL", true)]
    [InlineData("unset", true)]
    [InlineData("revert", true)]
    [InlineData("revert-layer", true)]
    [InlineData("revert-rule", true)]
    [InlineData("default", false)]
    [InlineData("none", false)]
    public void SyntaxFacts_IsCssWideKeyword(string name, bool expected)
        => Assert.Equal(expected, SyntaxFacts.IsCssWideKeyword(name));

    [Fact]
    public void Walker_VisitsEveryNode()
    {
        var root = CssSyntaxTree.ParseText(ModernStyleSheet).GetRoot();
        var walker = new CountingWalker();

        walker.Visit(root);

        Assert.Equal(root.DescendantNodes().OfType<CssDeclarationSyntax>().Count(), walker.Declarations);
        Assert.Equal(root.DescendantTrivia().Count(trivia => trivia.IsComment()), walker.Comments);
    }

    [Fact]
    public void Rewriter_RenamesClasses()
    {
        var root = CssSyntaxTree.ParseText(".old, .other > .old { } :is(.old) { }").GetRoot();

        var rewritten = (CssStyleSheetSyntax)new RenameClassRewriter().Visit(root)!;

        Assert.Equal(".new, .other > .new { } :is(.new) { }", rewritten.ToFullString());
    }

    [Fact]
    public void Rewriter_DocumentationExample()
    {
        var root = CssSyntaxTree.ParseText(".old, .other > .old { }").GetRoot();

        var rewritten = new RenameClass().Visit(root);

        Assert.Equal(".new, .other > .new { }", rewritten?.ToFullString());
    }

    [Fact]
    public void Walker_DocumentationExample()
    {
        var root = CssSyntaxTree.ParseText("a { color: red; margin: 0 } @media print { b { color: black } }").GetRoot();
        var counter = new DeclarationCounter();

        counter.Visit(root);

        Assert.Equal(3, counter.Count);
    }

    [Fact]
    public void Rewriter_ChangingNothing_ReturnsTheSameNodes()
    {
        var root = CssSyntaxTree.ParseText(ModernStyleSheet).GetRoot();

        Assert.Same(root, new CssSyntaxRewriter().Visit(root));
    }

    [Fact]
    public void Rewriter_ThrowsRatherThanOverflowingTheStack()
    {
        var text = string.Concat(Enumerable.Repeat("a{", 20_000));
        var root = CssSyntaxTree.ParseText(text, new CssParseOptions { MaxDepth = int.MaxValue }).GetRoot();
        Exception? exception = null;

        var thread = new Thread(() => exception = Record.Exception(() => new ChangingRewriter().Visit(root)), maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();

        Assert.IsType<InsufficientExecutionStackException>(exception);
    }

    [Fact]
    public void Create_ReportsTheDiagnosticsOfTheText()
    {
        var root = CssSyntaxTree.ParseText("a { } b { }").GetRoot();
        var first = (CssQualifiedRuleSyntax)root.Statements[0];
        var type = first.DescendantNodes().OfType<CssTypeSelectorSyntax>().Single();

        // The factory escapes what an identifier cannot hold, so the edit reads back as the name it was given.
        var edited = root.ReplaceNode(type, type.WithNameToken(SyntaxFactory.Identifier("a!").WithTriviaFrom(type.NameToken)));
        var tree = CssSyntaxTree.Create(edited);

        Assert.Equal("a\\! { } b { }", tree.GetText().Text);
        Assert.Equal("", CssSyntaxAssert.Diagnostics(tree));
        Assert.Equal("CSS0021@1:1", CssSyntaxAssert.Diagnostics(CssSyntaxTree.ParseText("a! { } b { }")));
    }

    [Fact]
    public void WithChanges_Reparses()
    {
        var tree = CssSyntaxTree.ParseText("a { color: red }");

        var changed = tree.WithChanges(new TextChange(new TextSpan(11, 3), "blue"));

        Assert.Equal("a { color: blue }", changed.GetRoot().ToFullString());
        Assert.Equal("blue", changed.GetRoot().DescendantNodes().OfType<CssDeclarationSyntax>().Single().GetValueText());
    }

    [Fact]
    public void GetDiagnostics_OfANode_FindsTheDiagnosticsWithinIt()
    {
        var tree = CssSyntaxTree.ParseText("a { b: } c { d: }");
        var rules = tree.GetRoot().Rules.ToArray();

        Assert.Single(tree.GetDiagnostics(rules[0]));
        Assert.Single(tree.GetDiagnostics(rules[1]));
        Assert.HasCount(2, tree.GetDiagnostics());
    }

    private static string DumpPrelude(string text, int statementIndex = 0)
    {
        var rule = (CssRuleSyntax)CssSyntaxAssert.TextIsFaithful(text).GetRoot().Statements[statementIndex];

        return CssSyntaxAssert.Dump(rule.GetPrelude());
    }

    /// <summary>Parses <paramref name="text"/> on a dedicated thread so a parser that fails to make progress fails the test instead of hanging the test run.</summary>
    private static CssSyntaxTree ParseWithTimeout(string text)
    {
        CssSyntaxTree? tree = null;
        var thread = new Thread(() => tree = CssSyntaxTree.ParseText(text)) { IsBackground = true };
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), $"Parsing '{text}' did not complete; the parser is likely stuck on a token it never consumes.");

        return tree!;
    }

    private sealed class CountingWalker() : CssSyntaxWalker(SyntaxWalkerDepth.Trivia)
    {
        public int Declarations { get; private set; }

        public int Comments { get; private set; }

        public override void VisitDeclaration(CssDeclarationSyntax node)
        {
            Declarations++;
            base.VisitDeclaration(node);
        }

        public override void VisitTrivia(SyntaxTrivia trivia)
        {
            if (trivia.IsComment())
            {
                Comments++;
            }
        }
    }

    private sealed class RenameClassRewriter : CssSyntaxRewriter
    {
        public override SyntaxNode? VisitClassSelector(CssClassSelectorSyntax node)
            => node.Name == "old" ? node.WithNameToken(SyntaxFactory.Identifier("new").WithTriviaFrom(node.NameToken)) : base.VisitClassSelector(node);
    }

    private sealed class ChangingRewriter : CssSyntaxRewriter
    {
        public override SyntaxNode? VisitTypeSelector(CssTypeSelectorSyntax node) => node.WithNameToken(SyntaxFactory.Identifier("b").WithTriviaFrom(node.NameToken));
    }

    #region CssSyntaxRewriter_RenameClass
    private sealed class RenameClass : CssSyntaxRewriter
    {
        public override SyntaxNode? VisitClassSelector(CssClassSelectorSyntax node)
            => node.Name == "old" ? node.WithNameToken(SyntaxFactory.Identifier("new").WithTriviaFrom(node.NameToken)) : base.VisitClassSelector(node);
    }
    #endregion

    #region CssSyntaxWalker_DeclarationCounter
    private sealed class DeclarationCounter : CssSyntaxWalker
    {
        public int Count { get; private set; }

        public override void VisitDeclaration(CssDeclarationSyntax node)
        {
            Count++;
            base.VisitDeclaration(node);
        }
    }
    #endregion

    /// <summary>A small generator whose sequence does not change between runtimes, so a failure can be reproduced from its seed.</summary>
    private sealed class DeterministicRandom(int seed)
    {
        private uint _state = (uint)seed | 1;

        public int Next(int exclusiveMax)
        {
            _state ^= _state << 13;
            _state ^= _state >> 17;
            _state ^= _state << 5;

            return exclusiveMax <= 0 ? 0 : (int)(_state % (uint)exclusiveMax);
        }
    }

    [Theory]
    [InlineData("@media,")]
    [InlineData("@media;")]
    [InlineData("color: red; @media,")]
    public void DeclarationList_TokenNavigation_VisitsEveryToken(string text)
    {
        var root = CssSyntaxTree.ParseText(text, new CssParseOptions { SourceKind = CssSourceKind.DeclarationList }).GetRoot();
        var tokens = root.DescendantTokens().ToArray();

        var forward = new List<SyntaxToken>();
        for (var token = root.GetFirstToken(); token != default; token = token.GetNextToken())
        {
            forward.Add(token);
        }

        var backward = new List<SyntaxToken>();
        for (var token = root.GetLastToken(); token != default; token = token.GetPreviousToken())
        {
            backward.Add(token);
        }

        Assert.Equal(tokens, forward);
        Assert.Equal(tokens.Reverse(), backward);
    }

    [Theory]
    [InlineData("a, .b, c{}", "a, c{}")]
    [InlineData(".b, c{}", "c{}")]
    [InlineData("a, .b{}", "a{}")]
    public void Rewriter_NullRemovesASelectorWithItsComma(string text, string expected)
    {
        var rewritten = new SelectorRemover().Visit(CssSyntaxTree.ParseText(text).GetRoot());

        Assert.Equal(expected, rewritten?.ToFullString());
    }

    [Fact]
    public void Rewriter_ANodeOfAnotherTypeThrows()
    {
        var root = CssSyntaxTree.ParseText("a{x:y; z:w}").GetRoot();

        Assert.Throws<InvalidOperationException>(() => new DeclarationReplacer().Visit(root));
    }

    private sealed class SelectorRemover : CssSyntaxRewriter
    {
        public override SyntaxNode? VisitComplexSelector(CssComplexSelectorSyntax node) => node.ToString().Trim() == ".b" ? null : base.VisitComplexSelector(node);
    }

    private sealed class DeclarationReplacer : CssSyntaxRewriter
    {
        public override SyntaxNode? VisitDeclaration(CssDeclarationSyntax node) => node.DescendantNodes().First();
    }
}
