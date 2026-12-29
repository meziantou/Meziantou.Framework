using Meziantou.Framework.WebPlatform.Formatting;

namespace Meziantou.Framework.WebPlatform.Tests.Formatting;

public sealed class CssMinifyFormatterTests
{
    private static string Minify(string css, CssMinifyFormatter? formatter = null)
        => CssFormatterTests.Parse(css).ToCss(formatter ?? new CssMinifyFormatter());

    [Theory]
    // Selectors
    [InlineData("a > b, c ~ d, e + f, g h { color: red }", "a>b,c~d,e+f,g h{color:red}")]
    [InlineData("a :hover, a:is(b, c) * { color: red }", "a :hover,a:is(b,c) *{color:red}")]
    [InlineData("li:nth-child(2n + 1 of .a) { color: red }", "li:nth-child(2n+1 of .a){color:red}")]
    [InlineData("a[title = \"a  b\"] { color: red }", "a[title=\"a  b\"]{color:red}")]
    [InlineData("-- > p, a-- > p, --x > p { color: red }", "-- >p,a-->p,--x>p{color:red}")] // "-->" is the CDC token
    [InlineData("a :is(calc(2px + 2em), b + .5, c + d) { color: red }", "a :is(calc(2px + 2em),b + .5,c+d){color:red}")] // "+2em" is a dimension (fuzz regression)
    [InlineData("a > b:is(()(m  +  ()), c + d) { color: red }", "a>b:is(()(m  +  ()),c+d){color:red}")] // An invalid selector is serialized as written (fuzz regression)
    [InlineData("a:where(c + d, :not(e > f) ( g ~ h )) { color: red }", "a:where(c+d,:not(e > f) ( g ~ h )){color:red}")]
    [InlineData("@scope (:is(.a > b, m  +  ())) to (:where(c ~ d, e  +  ())) { b { color: red } }", "@scope (:is(.a>b,m  +  ())) to (:where(c ~ d,e  +  ())){b{color:red}}")]
    // Declarations
    [InlineData("a { color: red; margin: 0 auto !important; }", "a{color:red;margin:0px auto!important}")]
    [InlineData("a { font: 12px / 1.5 \"Times New Roman\", serif }", "a{font:12px/1.5 Times New Roman,serif}")]
    [InlineData("a { width: calc(1px + 2em); height: calc(2 * var(--x)) }", "a{width:calc(2em + 1px);height:calc(2*var(--x))}")]
    [InlineData("a { --x:  { a  b } ; color: var(--x,  red) }", "a{--x:{ a  b };color:var(--x,red)}")]
    [InlineData("a { background: url( 'x y.png' ) no-repeat }", "a{background:url(\"x y.png\") no-repeat}")]
    [InlineData("a { margin: var(--m); margin-top: 1px }", "a{margin:var(--m);margin-top:1px}")]
    [InlineData("a { border: var(--w) solid !important; border-color: red; border-left-color: blue !important }", "a{border:var(--w) solid!important;border-left-color:blue!important}")]
    [InlineData("a { color: red; all: var(--x); color: blue }", "a{all:var(--x);color:blue}")]
    [InlineData("a { font: menu; font-style: italic }", "a{font:menu;font-style:italic}")]
    [InlineData("a { margin: var(--a); padding: var(--b); margin-left: 0; padding-left: 0 }", "a{margin:var(--a);padding:var(--b);margin-left:0px;padding-left:0px}")]
    [InlineData("a { margin: var(--m) \"b\n  c; color: red }", "a{color:red}")] // A bad string is invalid, in quirks mode too
    // Colors and numbers
    [InlineData("a { color: #ff0000; background-color: rgb(18, 52, 86); border-color: rgba(0, 0, 0, 0.5) }", "a{color:#f00;background-color:#123456;border-color:rgba(0,0,0,.5)}")]
    [InlineData("a { transition: opacity 0.5s, color -0.25s; opacity: 0.5 }", "a{transition:opacity .5s,color 0s -.25s;opacity:.5}")]
    [InlineData("a { width: calc(0.5px + var(--x)); color: rgb(255, 0, 0, var(--a)); background: rgb(255, 0, 0) var(--x) }", "a{width:calc(0.5px + var(--x));color:rgb(255,0,0,var(--a));background:rgb(255,0,0) var(--x)}")]
    // rgb() followed by an identifier code point or an escape is not shortened: "#8040bfr" would be a single hash token (fuzz regression)
    [InlineData("a { background-image: url(\"a.svg\" param(--c: f(hsl(990deg 50% 50%)r, rgb(1, 2, 3)5, rgb(1, 2, 3)\\61, rgb(1, 2, 3) r, rgb(1, 2, 3)%))) }", "a{background-image:url(\"a.svg\" param(--c: f(rgb(128,64,191)r,rgb(1,2,3)5,rgb(1,2,3)a,#010203 r,#010203%)))}")]
    // A "\" delimiter is followed by a newline: without it, "\)" would be an identifier and the parenthesis would not close the function (fuzz regression)
    [InlineData("a { background-image: url(\"a.svg\" param(--c: f(b\\\n ) \\\n)) }", "a{background-image:url(\"a.svg\" param(--c: f(b\\\n) \\\n))}")]
    // The whitespace between "url(" and a string is removed: the "url(" token includes all of it but the last code point (fuzz regression)
    [InlineData("a { background-image: \"\" url(\n\n\n\"a\" --(", "a{background-image:\"\" url(\"a\" --())}")]
    // At-rules
    [InlineData("@media screen and (min-width: 100px), print { a { color: red } }", "@media screen and (min-width:100px),print{a{color:red}}")]
    [InlineData("@media (400px <= width <= 700px) { a { color: red } }", "@media (400px<=width<=700px){a{color:red}}")]
    [InlineData("@media (width > =600px) { a { color: red } }", "@media (width> =600px){a{color:red}}")]
    [InlineData("@import url(a.css) screen; @layer a, b;", "@import url(\"a.css\") screen;@layer a,b;")]
    [InlineData("@keyframes k { from { opacity: 0 } 50%, to { opacity: 1 } }", "@keyframes k{0%{opacity:0}50%,100%{opacity:1}}")]
    [InlineData("@page :first { margin: 1in; @top-left { } }", "@page :first{margin:1in;@top-left{}}")]
    [InlineData("a { color: red; .b { color: blue } }", "a{color:red;& .b{color:blue}}")]
    // The result descriptor of @function is kept as specified, as a custom property (fuzz regression)
    [InlineData("@function --f() { result: calc(0.5px + -0.2px) #ff0000 }", "@function --f(){result:calc(0.5px + -0.2px) #ff0000}")]
    // A shorthand whose longhands are only known through it: the custom properties whose name is escaped and the descriptors named as a shorthand are kept
    [InlineData("a { --a\\:b: 1px; margin: var(--m); margin-top: 1px }", "a{--a\\:b:1px;margin:var(--m);margin-top:1px}")]
    [InlineData("@page { size: 10px 20px; margin: var(--m); margin-top: 1px }", "@page{size:10px 20px;margin:var(--m);margin-top:1px}")]
    // The comment between two tokens that would be parsed as one is kept: the shorthand is parsed as the same longhands (fuzz regression)
    [InlineData("a { background: url('' param(--x: \\-/**/-:y)) }", "a{background:url(\"\" param(--x: \\-/**/-:y))}")]
    // Empty rules
    [InlineData("a { } b { .c { } } @media print { d { } } @supports (display: grid) { } e { color: red }", "e{color:red}")]
    [InlineData("@layer a { } @keyframes k { } @font-face { }", "@layer a{}@keyframes k{}@font-face{}")]
    // The declarations around a removed rule are parsed as one block: they are merged, as the parser does
    [InlineData("c { --empty: ; d { } --empty: ; }", "c{--empty: }")]
    [InlineData("a { color: red !important; margin: 1px; .b { } color: blue; @media print { } margin: 0 }", "a{color:red!important;margin:0px}")]
    [InlineData("a { @media print { color: red; .b { } color: blue; .c { color: green } color: black } }", "a{@media print{color:blue;& .c{color:green}color:black}}")]
    public void Minify_Theory(string css, string expected)
    {
        Assert.Equal(expected, Minify(css));
    }

    [Fact]
    public void Minify_BadStringInADeeplyNestedValue_KeepsTheNewlineThatEndsIt()
    {
        // The content of the blocks nested deeper than the parser keeps is written as specified, bad strings included
        var nesting = new string('(', 300);
        var minified = Minify("a { margin: var(--m) " + nesting + "\"b\n  c }");

        // ("}" is in the parentheses: it does not end the rule)
        Assert.Equal("a{margin:var(--m) " + nesting + "\"b\nc }" + new string(')', 300) + "}", minified);
        Assert.Equal(minified, Minify(minified));

        // A bad url left open at the end of the style sheet is closed before the blocks
        minified = Minify("a { margin: var(--m) " + nesting + "url(a\n@");
        Assert.Equal("a{margin:var(--m) " + nesting + "url(a\n@)" + new string(')', 300) + "}", minified);
        Assert.Equal(minified, Minify(minified));
    }

    [Fact]
    public void Minify_Options()
    {
        var formatter = new CssMinifyFormatter { RemoveEmptyRules = false, ShortenColors = false, RemoveLeadingZeros = false };
        Assert.Equal("a{}b{color:rgb(255,0,0);opacity:0.5}", Minify("a { } b { color: red; color: #f00; opacity: 0.5 }", formatter));
    }

    [Fact]
    public void Minify_StyleDeclaration()
    {
        var document = HtmlDocumentParser.ParseDocument("<p style='color: red; margin: 0 1px'>");
        var style = ((Meziantou.Framework.WebPlatform.Dom.HtmlElement)document.QuerySelector("p")!).Style;
        Assert.Equal("color:red;margin:0px 1px", style.ToCss(new CssMinifyFormatter()));
    }

    [Theory]
    [InlineData("margin: var(--m)", "margin-top", "1px", "margin:var(--m);margin-top:1px")]
    [InlineData("color: red; margin: var(--m); top: 0px", "margin-top", "1px", "color:red;margin:var(--m);margin-top:1px;top:0px")]
    [InlineData("margin-top: 2px !important; margin: var(--m)", "margin-right", "1px", "margin-top:2px!important;margin:var(--m);margin-right:1px")]
    [InlineData("border: var(--a)", "border-top", "var(--b)", "border:var(--a);border-top:var(--b)")]
    public void StyleDeclaration_LonghandSetAfterAShorthandWithAVariable_KeepsItsValue(string css, string property, string value, string expected)
    {
        var document = HtmlDocumentParser.ParseDocument("<p style='" + css + "'>");
        var style = ((Meziantou.Framework.WebPlatform.Dom.HtmlElement)document.QuerySelector("p")!).Style;
        style.SetProperty(property, value);
        Assert.Equal(expected, style.ToCss(new CssMinifyFormatter()));

        // The declarations of the output are the same
        document.QuerySelector("p")!.SetAttribute("style", expected);
        Assert.Equal(expected, style.ToCss(new CssMinifyFormatter()));
    }

    [Fact]
    public void Minify_RoundTrips()
    {
        // The condition text of @supports and of supports() is not normalized by the CSSOM: it is not compared here
        const string Css = """
            @import url(a.css) layer(x) screen and (min-width: 100px);
            @namespace svg url(http://www.w3.org/2000/svg);
            a > b, c:hover::before, d   e, svg|rect { color: #f00; background: url(x.png) no-repeat; margin: 0px 0 0 0; width: calc(1px + 2em * 3); font: 12px/1.5 "Arial", sans-serif; transition: color 0.5s; grid-area: 1 / 2; aspect-ratio: 16 / 9; color: rgba(0, 0, 0, 0.5) !important; }
            @media screen and (min-width: 100px), print { a { color: red; .b { color: blue } color: green } }
            @keyframes spin { from { transform: rotate(0deg) } to { transform: rotate(360deg) } }
            @page :first { margin: 1in; @top-left { margin: 0 } }
            @layer a, b;
            @layer a { p { color: red } }
            @container sidebar (min-width: 400px) { p { color: red } }
            @property --p { syntax: "<length>"; inherits: false; initial-value: 0px }
            @scope (.card > a) to (.content) { img { border: 1px solid black } }
            @starting-style { p { opacity: 0 } }
            li:nth-child(2n + 1 of .x) { color: hsl(120deg 100% 50%) }
            """;
        var sheet = CssFormatterTests.Parse(Css);
        var minified = sheet.ToCss(new CssMinifyFormatter());
        Assert.Equal(sheet.ToCss(), CssFormatterTests.Parse(minified).ToCss());
    }

    [Theory]
    // The CSSOM serialization writes border-block-start-radius and corner-block-start-shape, as border-end-end-radius is between
    // the longhands of corner-block-start: they are adjacent once the serialization is parsed again
    [InlineData("a { corner-block-start: bevel 1px; corner-inline-end: bevel 1px }", "a{corner-block-start:bevel 1px;corner-end-end:bevel 1px}")]
    [InlineData("a { corner-top-right: scoop 20px 5px; corner-block-start: round 10% / 2rem; corner-inline-end: superellipse(-0.5) 4px 2%; corner-top-left: 10px / 5px notch }", "a{corner-top-right:scoop 20px 5px;corner-block-start:round superellipse(-.5) 10% 4px/2rem 4px;corner-end-end:superellipse(-.5) 2%;corner-top-left:notch 10px 5px}")]
    // The longhands of corner that the next declarations do not set are written as the shorthand, before them
    [InlineData("a { corner: var(--c); corner-block-start: bevel 1px; corner-inline-end: bevel 1px }", "a{corner:var(--c);corner-block-start:bevel 1px;corner-end-end:bevel 1px}")]
    [InlineData("a { corner: var(--c); corner-top: 10px 20px / 5px bevel scoop; corner-top-left: 10px / 5px notch; corner-block-start: round; corner-inline-end: superellipse(-0.5) 4px 2% }", "a{corner:var(--c);corner-top:notch scoop 10px 20px/5px;corner-block-start:round superellipse(-.5) 0px 4px;corner-end-end:superellipse(-.5) 2%}")]
    // The declarations of another mapping logic between the longhands are kept between them
    [InlineData("a { margin: 10px; margin-inline: 10px; margin-block: 10px; margin-inline-end: 10px; margin-bottom: 10px }", "a{margin-top:10px;margin-right:10px;margin-left:10px;margin-inline-start:10px;margin-block:10px;margin-inline-end:10px;margin-bottom:10px}")]
    // The string that the end of the style sheet leaves open is closed
    [InlineData("a { @private { --x: 1px \"b; c", "a{@private{--x:1px \"b; c\"}}")]
    [InlineData("a { @private { --x: f(\"b\\\"", "a{@private{--x:f(\"b\\\"\")}}")]
    [InlineData("a { --x: \"b\\\"", "a{--x:\"b\\\"\"}")]
    [InlineData("a { @apply --m(\"b", "a{@apply --m(\"b\");}")]
    // A number of a link parameter rounded to 0 makes the gradient valid: it is written in its canonical form
    [InlineData("a { background-image: url(\"a.svg\" param(--c: linear-gradient(red 1e-28, blue))) }", "a{background-image:url(\"a.svg\" param(--c: linear-gradient(red 0px,blue)))}")]
    // A negative number rounded to 0 keeps its sign, as in Chromium
    [InlineData("a { width: calc(10% - 0.0000001em) }", "a{width:calc(10% - 0em)}")]
    [InlineData("a { width: calc(10% + -0em); height: calc(10% + 0em) }", "a{width:calc(10% - 0em);height:calc(10% + 0em)}")]
    public void Minify_MinifyingTheOutputDoesNotChangeIt(string css, string expected)
    {
        var minified = Minify(css);
        Assert.Equal(expected, minified);
        Assert.Equal(minified, Minify(minified));
    }
}
