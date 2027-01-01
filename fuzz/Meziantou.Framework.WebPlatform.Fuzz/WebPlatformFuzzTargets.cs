using System.Globalization;
using System.Xml;
using Meziantou.Framework.Fuzzing;
using CssApi = Meziantou.Framework.WebPlatform.Css.Om.Css;
using DomUrl = Meziantou.Framework.WebPlatform.Dom.Url;
using TagId = Meziantou.Framework.WebPlatform.Html.TagId;
using TagNames = Meziantou.Framework.WebPlatform.Html.TagNames;
using Meziantou.Framework.WebPlatform.Css.Fonts;
using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Formatting;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Unicode;
using Meziantou.Framework.WebPlatform.Urls;
using Meziantou.Framework.WebPlatform.XPath;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The fuzzing targets. A target processes any input without throwing, except for the exceptions that the API documents
/// for invalid input (e.g. a <see cref="DomException"/> for an invalid selector): any other exception, a crash (stack
/// overflow, out of memory) or a hang is a bug.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const string QueryDocumentMarkup = """
        <!DOCTYPE html>
        <html lang="en" dir="ltr"><head><title>Document</title><style>p { color: red }</style></head>
        <body class="a b" id="body">
        <div id="main" data-x="1" data-y="a b c"><p class="a">Text <b>bold</b> <i lang="fr">it</i><!-- comment --></p>
        <ul><li>1<li class="odd">2<li><a href="https://example.com/a?b#c" hreflang="en">3</a></ul>
        <table><caption>c</caption><tr><th scope="col">h<td>d</table>
        <form name="f"><input name="q" required value="x"><input type="checkbox" checked><select><option>a<option selected disabled>b</select>
        <textarea placeholder="p"></textarea><button type="submit" disabled>Go</button><fieldset disabled><input></fieldset></form>
        <svg viewBox="0 0 10 10"><g><circle r="1"/><text xml:space="preserve">t</text></g><foreignObject><p>f</p></foreignObject></svg>
        <math><mi>x</mi><annotation-xml encoding="text/html"><b>a</b></annotation-xml></math>
        <template><p>in template</p></template><details open><summary>s</summary>d</details><dialog open>d</dialog>
        <div hidden></div><span lang="en-US"></span><a name="anchor"></a><img alt="" src="x.png"><video controls></video>
        </div>
        </body></html>
        """;

    // The cost of an XPath expression is polynomial in the size of the document, with the nesting of the predicates as the
    // exponent (e.g. //*[//*[//*]]), as in every XPath 1.0 engine: the document of the XPath target is small, so that the
    // fuzzer explores the expressions instead of reporting their inherent cost as timeouts
    private const string XPathDocumentMarkup = """
        <!DOCTYPE html><html lang=en><head><title>Document</title></head><body id=body class="a b"><!--c-->
        <div id=main data-x=1><p class=a>Text <b>1</b></p><svg><circle r=1 /></svg><math><mi>x</mi></math>
        <template><i>t</i></template><input name=q value=2></div></body></html>
        """;

    // The documents of the queries are shared: the queries do not mutate them
    private static readonly Lazy<Document> QueryDocument = new(() => HtmlDocumentParser.ParseDocument(QueryDocumentMarkup));
    private static readonly Lazy<Document> XPathDocument = new(() => HtmlDocumentParser.ParseDocument(XPathDocumentMarkup));
    private static readonly Lazy<Document> XPathXmlDocument = new(() => XmlDocumentParser.ParseDocument("""
        <r a="1"><b id="b1">x</b><p>1</p>y<b/><!--c--><p><b/><p>2</p> <b>3</b></p><![CDATA[z]]>t<?pi d?><b id="b2"/><p/></r>
        """));

    // The cost of an expression grows with its nesting (see XPathDocumentMarkup): the longer inputs are truncated
    private const int XPathMaxLength = 256;

    // The cost is exponential in the nesting of the predicates (each one may evaluate a path from the root for each node): the
    // expressions nested deeper are not evaluated (6 levels of //.//*[...] take seconds, which slows down the campaigns)
    private const int XPathMaxPredicateDepth = 4;

    // The number of round trips (parse, serialize) after which the serialization of an HTML document is the same markup
    private const int HtmlMaxRoundTrips = 16;

    /// <summary>The tokens of the HTML streaming target.</summary>
    private static readonly string[] HtmlStreamingTokens =
    [
        "<", ">", "</", "/>", "<!--", "-->", "<!DOCTYPE html>", "&amp;", "&lt", "\r", "\r\n", "=", "\"", "'",
        "<template for=\"p\">", "<template for=p>", "</template>", "<?start name=\"p\">", "<?start name=p>", "<?end>", "<?marker name=\"p\">", "<template shadowrootmode=open>",
        "<style>", "</style>", "<script>", "</script>", "<svg>", "<script/>", "</svg>", "<math>", "<noscript>", "</noscript>", "<textarea>", "<plaintext>",
        "<table>", "<tr>", "<td>", "</table>", "<select>", "<option>", "<p>", "</p>", "<head>", "<body>", "<html>", "<frameset>",
    ];

    /// <summary>The tokens of the HTML target: tags, attributes, character references and the markup of the parser states.</summary>
    private static readonly string[] HtmlTokens =
    [
        "<", ">", "</", "/>", "<!--", "-->", "<!DOCTYPE html>", "<!DOCTYPE html PUBLIC \"-//W3C//DTD HTML 4.01//EN\">", "<![CDATA[", "]]>", "<?",
        "&amp;", "&lt;", "&#x41;", "&#65;", "&notin;", "&not", "=", "\"", "'", "\r\n", "\u0000",
        "<html>", "<head>", "<body>", "<title>", "<style>", "</style>", "<script>", "</script>", "<template>", "</template>",
        "<template shadowrootmode=open>", "<table>", "<tr>", "<td>", "<caption>", "<select>", "<option>", "<optgroup>", "<selectedcontent>",
        "<form>", "<input>", "<textarea>", "<button>", "<p>", "<b>", "<i>", "<a href=x>", "<li>", "<dd>", "<frameset>", "<noscript>",
        "<plaintext>", "<xmp>", "<iframe>", "<svg>", "<math>", "<foreignObject>", "<annotation-xml encoding=text/html>", "<mi>", "<desc>",
    ];

    /// <summary>The tokens of the XML target.</summary>
    private static readonly string[] XmlTokens =
    [
        "<?xml version=\"1.0\"?>", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>", "<!DOCTYPE r [", "]>", "<!ENTITY e \"v\">",
        "<!ELEMENT r ANY>", "<!ATTLIST r a CDATA #IMPLIED>", "&e;", "&amp;", "&#x10FFFF;", "<![CDATA[", "]]>", "<!--", "-->", "<?pi data?>",
        "<r>", "</r>", "<a/>", "xmlns=\"http://www.w3.org/1999/xhtml\"", "xmlns:svg=\"http://www.w3.org/2000/svg\"", "xmlns:p=\"urn:p\"",
        "p:a=\"1\"", "xml:space=\"preserve\"", "xml:lang=\"en\"",
        "<!ENTITY % p \"v\">", "%p;", "<!ATTLIST r a CDATA \"v\" b CDATA #FIXED \"w\">", "<!ATTLIST r xmlns:p CDATA \"urn:p\">",
    ];

    /// <summary>The tokens of the CSS target: at-rules, functions and the tokens of the CSS syntax.</summary>
    private static readonly string[] CssTokens =
    [
        "{", "}", "(", ")", "[", "]", ";", ":", ",", "/*", "*/", "!important", "url(", "\\", "\"", "'", "<!--", "-->", "#", ".", "%", "e+1", "--x",
        "@media", "@supports", "@import", "@layer", "@container", "@font-face", "@keyframes", "@page", "@namespace", "@property", "@scope",
        "@starting-style", "@counter-style", "@font-feature-values", "@position-try", "@view-transition", "@charset \"utf-8\";",
        "@private", "@function --f(", "@mixin --m(", "result:",
        "var(", "calc(", "min(", "max(", "clamp(", "attr(", "env(", "if(", "rgb(", "color-mix(", "light-dark(", "linear-gradient(", "image-set(",
        "&", ">", "+", "~", "*", "::before", ":hover", ":is(", ":has(", ":nth-child(2n+1 of", "U+0-7F",
    ];

    /// <summary>The tokens of the selectors target.</summary>
    private static readonly string[] SelectorsTokens =
    [
        "*", "#", ".", "[", "]", "=", "~=", "|=", "^=", "$=", "*=", " i]", " s]", "|", "*|", ",", " ", ">", "+", "~", "&", "(", ")", "\\",
        ":is(", ":where(", ":not(", ":has(", ":nth-child(", ":nth-last-child(", ":nth-of-type(", "2n+1", "odd", "even", " of ",
        ":first-child", ":last-child", ":only-child", ":empty", ":root", ":scope", ":checked", ":disabled", ":required", ":valid",
        ":invalid", ":placeholder-shown", ":lang(", ":dir(", ":defined", ":host", ":host(", ":open", ":popover-open", ":target",
        "::before", "::after", "::part(", "::slotted(", "::placeholder", "::selection", "::picker(select)", "div", "p", "svg|*",
    ];

    /// <summary>The tokens of the URL targets.</summary>
    private static readonly string[] UrlTokens =
    [
        "http://", "https://", "file:///", "file://host/", "data:", "blob:", "javascript:", "mailto:", "ws://", "about:blank", "//", "\\\\",
        "@", ":", "user:pass@", ":8080", ":0", ":65536", "/", "/.", "/..", "/%2e%2E/", "?", "#", "%", "%00", "%25", "%FF", "%C3%A9",
        "[", "]", "[::1]", "[1:2::3]", "[::ffff:192.168.0.1]", "127.0.0.1", "0x7f.1", "0300.0250.0.1", "4294967295", "4294967296", "xn--", "xn--nxasmq6b",
        "é", "\u00AD", "\u200B", "\uFF0E", "\t", "\n", " ", "C|", "c:/",
    ];

    /// <summary>The tokens of the URL pattern target: the syntax of the patterns and of their regular expressions.</summary>
    private static readonly string[] UrlPatternTokens =
    [
        ":id", ":name*", ":name+", ":name?", "*", "{", "}", "}?", "}*", "}+", "(", ")", "(\\d+)", "(.*)", "(?:", "(?=", "(?!", "(?<=", "(?<n>",
        "[", "]", "[^", "[a-z]", "\\", "|", "^", "$", "\\p{L}", "\\q{", "--", "&&", "?", "#", "https://", "*://", "https://*.example.com/",
        "/:path*", "?q=:value", "#:hash", "{-:tag}+", "{:pair&}*",
    ];

    /// <summary>The tokens of the cookies target: the attributes of the Set-Cookie header.</summary>
    private static readonly string[] CookieTokens =
    [
        "=", ";", "; ", "\n", "Domain=", "Domain=.example.com", "Domain=windows.net", "Domain=kawasaki.jp", "Domain=github.io", "Path=/", "Path=", "Expires=Wed, 21 Oct 2015 07:28:00 GMT", "Max-Age=0",
        "Max-Age=-1", "Max-Age=99999999999", "Secure", "HttpOnly", "SameSite=Strict", "SameSite=Lax", "SameSite=None", "Partitioned",
        "Priority=High", "__Secure-", "__Host-", "__Http-", "__Host-Http-", "\"", "\t", "\u0000", "%",
    ];

    /// <summary>The tokens of the font target: the signatures and the tags of the tables (binary).</summary>
    private static readonly byte[][] FontTokens =
    FuzzDictionary.Binary([
        "\u0000\u0001\u0000\u0000", "OTTO", "true", "ttcf", "wOFF", "wOF2", "head", "hhea", "hmtx", "maxp", "cmap", "name", "OS/2", "post",
        "glyf", "loca", "CFF ", "CFF2", "GPOS", "GSUB", "GDEF", "BASE", "MATH", "kern", "fvar", "gvar", "avar", "HVAR", "MVAR", "STAT",
        "COLR", "CPAL", "SVG ", "sbix", "CBDT", "CBLC", "\u00FF\u00FF", "\u0000\u0000", "\u0080\u0000",
    ]);

    /// <summary>The tokens of the text decoder target: the byte order marks and the escapes of the encodings (binary).</summary>
    private static readonly byte[][] TextDecoderTokens =
    FuzzDictionary.Binary([
        "\u00EF\u00BB\u00BF", "\u00FE\u00FF", "\u00FF\u00FE", "\u001B$B", "\u001B$@", "\u001B(B", "\u001B(J", "\u001B(I", "\u001B$)C",
        "\u008E", "\u008F", "\u0081\u0030\u0081\u0030", "\u0084\u0031\u00A4\u0039", "\u00A1\u00A1", "\u0082\u00A0", "\u00C3\u00A9",
        "\u00F0\u009F\u0098\u0080", "\u00ED\u00A0\u0080", "\u00F4\u0090\u0080\u0080", "\u00D8\u0000\u00DC\u0000", "\u0000\u00D8",
    ]);

    /// <summary>The tokens of the inflate target: the headers and the block headers of the formats (binary).</summary>
    private static readonly byte[][] InflateTokens =
    FuzzDictionary.Binary([
        "\u001F\u008B\u0008\u0000", "\u001F\u008B\u0008\u001F", "\u0078\u009C", "\u0078\u0001", "\u0078\u00DA", "\u0078\u00BB",
        "\u0001\u0000\u0000\u00FF\u00FF", "\u0000\u0000\u00FF\u00FF", "\u0003\u0000", "\u0004\u00C0", "\u0005\u00C1",
        "\u0000\u0000\u0000\u0000", "\u00FF\u00FF\u00FF\u00FF", "\u000B\u0002\u0080", "\u0006",
    ]);

    /// <summary>The tokens of the WebAssembly target: the header, the section ids and the names of the custom sections (binary).</summary>
    private static readonly byte[][] WasmTokens =
    FuzzDictionary.Binary([
        "\u0000asm\u0001\u0000\u0000\u0000", "\u0000asm", "\u0001\u0000\u0000\u0000", "\u0000\u0004name", "\u0000\u000FsourceMappingURL",
        "\u0001", "\u0002", "\u0003", "\u0004", "\u0005", "\u0006", "\u0007", "\u0008", "\u0009", "\u000A", "\u000B", "\u000C", "\u000D",
        "\u0060", "\u007F", "\u007E", "\u007D", "\u007C", "\u0070", "\u006F", "\u0000\u0001memory", "\u0080\u0080\u0080\u0080\u0000", "\u00FF\u00FF\u00FF\u00FF\u000F",
    ]);

    private static IEnumerable<(string Name, byte[] Data)> GetHtmlSeeds() => GetSeeds("html");

    private static IEnumerable<(string Name, byte[] Data)> GetHtmlStreamingSeeds() => GetSeeds("html-streaming");

    private static IEnumerable<(string Name, byte[] Data)> GetXmlSeeds() => GetSeeds("xml");

    private static IEnumerable<(string Name, byte[] Data)> GetCssSeeds() => GetSeeds("css");

    private static IEnumerable<(string Name, byte[] Data)> GetSelectorsSeeds() => GetSeeds("selectors");

    [FuzzTarget("webplatform-style")]
    [FuzzSeedSource(nameof(GetStyleSeeds))]
    [FuzzDictionary(nameof(StyleTokens))]
    internal static void WebplatformStyle(string text) => Style(text);

    private static IEnumerable<(string Name, byte[] Data)> GetStyleSeeds() => GetSeeds("style");

    [FuzzTarget("webplatform-layout-style-groups", MaxLength = LayoutStyleGroupsMaxLength)]
    [FuzzSeedSource(nameof(GetLayoutStyleGroupsSeeds))]
    [FuzzDictionary(nameof(LayoutStyleGroupsTokens))]
    internal static void WebplatformLayoutStyleGroups(string text) => LayoutStyleGroups(text);

    [FuzzTarget("webplatform-link-parameters", MaxLength = LinkParametersMaxLength)]
    [FuzzSeedSource(nameof(GetLinkParametersSeeds))]
    [FuzzDictionary(nameof(LinkParametersTokens))]
    internal static void WebplatformLinkParameters(string text) => LinkParameters(text);

    private static IEnumerable<(string Name, byte[] Data)> GetLinkParametersSeeds() => GetSeeds("link-parameters");

    [FuzzTarget("webplatform-xpath", MaxLength = XPathMaxLength)]
    [FuzzSeedSource(nameof(GetXpathSeeds))]
    internal static void WebplatformXpath(string text) => XPath(text);

    private static IEnumerable<(string Name, byte[] Data)> GetXpathSeeds() => GetSeeds("xpath");

    private static IEnumerable<(string Name, byte[] Data)> GetUrlSeeds() => GetSeeds("url");

    private static IEnumerable<(string Name, byte[] Data)> GetUrlPatternSeeds() => GetSeeds("url").Concat(GetSeeds("urlpattern"));

    [FuzzTarget("webplatform-font", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetFontSeeds))]
    [FuzzDictionary(nameof(FontTokens))]
    internal static void WebplatformFont(ReadOnlySpan<byte> data) => Font(data.ToArray());

    private static IEnumerable<(string Name, byte[] Data)> GetFontSeeds() => GetSeeds("font");

    private static IEnumerable<(string Name, byte[] Data)> GetTextDecoderSeeds() => GetSeeds("text-decoder");

    private static IEnumerable<(string Name, byte[] Data)> GetCookiesSeeds() => GetSeeds("cookies");

    private static IEnumerable<(string Name, byte[] Data)> GetWasmSeeds() => GetSeeds("wasm");

    private static IEnumerable<(string Name, byte[] Data)> GetWebVttFileSeeds() => GetSeeds("webvtt").Select((seed, index) => seed with { Data = (byte[])[(byte)index, .. seed.Data] });

    // The limit of the campaigns (eng/run-fuzz.ps1), instead of the 10 s of the tests: some inputs lay out 10,000 columns
    // several times, which can take more than 10 s on a CI agent that runs several fuzz projects at once
    [FuzzTarget("webplatform-canvas-drawables", TimeoutMs = 30_000)]
    [FuzzSeedSource(nameof(GetCanvasDrawableSeeds))]
    [FuzzDictionary(nameof(CanvasDrawablesTokens))]
    internal static void WebplatformCanvasDrawables(string text) => CanvasDrawElements(text);

    private static IEnumerable<(string Name, byte[] Data)> GetCanvasDrawableSeeds() => GetSeeds("canvas-drawable");

    [FuzzTarget("webplatform-svg-length", MaxLength = SvgLengthMaxLength)]
    [FuzzSeedSource(nameof(GetSvgLengthSeeds))]
    [FuzzDictionary(nameof(SvgLengthTokens))]
    internal static void WebplatformSvgLength(string text) => SvgLengthValue(text);

    [FuzzTarget("webplatform-svg-minify")]
    [FuzzSeedSource(nameof(GetSvgMinifySeeds))]
    [FuzzDictionary(nameof(SvgMinifyTokens))]
    internal static void WebplatformSvgMinify(string text) => SvgMinify(text);

    [FuzzTarget("webplatform-svg-minify-html")]
    [FuzzSeedSource(nameof(GetSvgMinifyHtmlSeeds))]
    [FuzzDictionary(nameof(SvgMinifyHtmlTokens))]
    internal static void WebplatformSvgMinifyHtml(string text) => SvgMinifyHtml(text);

    [FuzzTarget("webplatform-svg-minify-lossy")]
    [FuzzSeedSource(nameof(GetSvgMinifyLossySeeds))]
    [FuzzDictionary(nameof(SvgMinifyLossyTokens))]
    internal static void WebplatformSvgMinifyLossy(string text) => SvgMinifyLossy(text);

    [FuzzTarget("webplatform-svg-minify-html-lossy")]
    [FuzzSeedSource(nameof(GetSvgMinifyHtmlLossySeeds))]
    [FuzzDictionary(nameof(SvgMinifyLossyTokens))]
    internal static void WebplatformSvgMinifyHtmlLossy(string text) => SvgMinifyHtmlLossy(text);

    [FuzzTarget("webplatform-svg-minify-value", MaxLength = SvgMinifyValueMaxLength)]
    [FuzzSeedSource(nameof(GetSvgMinifyValueSeeds))]
    [FuzzDictionary(nameof(SvgMinifyTokens))]
    internal static void WebplatformSvgMinifyValue(ReadOnlySpan<byte> data) => SvgMinifyValue(data);

    [FuzzTarget("webplatform-counter-styles", MaxLength = CounterStylesMaxLength)]
    [FuzzSeedSource(nameof(GetCounterStylesSeeds))]
    [FuzzDictionary(nameof(CounterStylesTokens))]
    internal static void WebplatformCounterStyles(string text) => CounterStyles(text);

    [FuzzTarget("webplatform-view-timeline-inset", MaxLength = ViewTimelineInsetMaxLength)]
    [FuzzSeedSource(nameof(GetViewTimelineInsetSeeds))]
    [FuzzDictionary(nameof(ViewTimelineInsetTokens))]
    internal static void WebplatformViewTimelineInset(string text) => ViewTimelineInset(text);

    [FuzzTarget("webplatform-display-color", MaxLength = DisplayColorMaxLength)]
    [FuzzSeedSource(nameof(GetDisplayColorSeeds))]
    [FuzzDictionary(nameof(DisplayColorTokens))]
    internal static void WebplatformDisplayColor(string text) => DisplayColorParse(text);

    [FuzzTarget("webplatform-token-list", MaxLength = TokenListMaxLength)]
    [FuzzSeedSource(nameof(GetTokenListSeeds))]
    [FuzzDictionary(nameof(TokenListTokens))]
    internal static void WebplatformTokenList(string text) => TokenListMutations(text);

    private static IEnumerable<(string Name, byte[] Data)> GetHttpCacheSeeds() => GetSeeds("http-cache");

    private static IEnumerable<(string Name, byte[] Data)> GetOpaqueResponseBlockingSeeds() => GetSeeds("opaque-response-blocking");

    private static IEnumerable<(string Name, byte[] Data)> GetHttpCacheNoVarySearchSeeds() => GetSeeds("http-cache-no-vary-search");

    private static IEnumerable<(string Name, byte[] Data)> GetHttpCacheRangesSeeds() => GetSeeds("http-cache-ranges");

    [FuzzTarget("webplatform-window-find")]
    [FuzzSeedSource(nameof(GetWindowFindSeeds))]
    [FuzzDictionary(nameof(WindowFindTokens))]
    internal static void WebplatformWindowFind(string text) => WindowFind(text);

    private static IEnumerable<(string Name, byte[] Data)> GetGlslSeeds() => GetSeeds("glsl");

    private static IEnumerable<(string Name, byte[] Data)> GetWgslSeeds() => GetSeeds("wgsl");

    [FuzzTarget("webplatform-accessibility", MaxLength = AccessibilityMaxLength)]
    [FuzzSeedSource(nameof(GetAccessibilitySeeds))]
    [FuzzDictionary(nameof(AccessibilityTokens))]
    internal static void WebplatformAccessibility(string text) => AccessibilityProperties(text);

    /// <summary>
    /// The labels of the text decoder target and the name of their encoding (null when the label is not supported): a label
    /// of every encoding, a few aliases (in any case, with the whitespace the labels are stripped of), and unsupported labels
    /// (the replacement encoding is not supported by TextDecoder).
    /// </summary>
    private static readonly (string Label, string? Encoding)[] TextDecoderLabels =
    [
        ("utf-8", "utf-8"), ("ibm866", "ibm866"), ("iso-8859-2", "iso-8859-2"), ("iso-8859-3", "iso-8859-3"), ("iso-8859-4", "iso-8859-4"),
        ("iso-8859-5", "iso-8859-5"), ("iso-8859-6", "iso-8859-6"), ("iso-8859-7", "iso-8859-7"), ("iso-8859-8", "iso-8859-8"),
        ("iso-8859-8-i", "iso-8859-8-i"), ("iso-8859-10", "iso-8859-10"), ("iso-8859-13", "iso-8859-13"), ("iso-8859-14", "iso-8859-14"),
        ("iso-8859-15", "iso-8859-15"), ("iso-8859-16", "iso-8859-16"), ("koi8-r", "koi8-r"), ("koi8-u", "koi8-u"), ("macintosh", "macintosh"),
        ("windows-874", "windows-874"), ("windows-1250", "windows-1250"), ("windows-1251", "windows-1251"), ("windows-1252", "windows-1252"),
        ("windows-1253", "windows-1253"), ("windows-1254", "windows-1254"), ("windows-1255", "windows-1255"), ("windows-1256", "windows-1256"),
        ("windows-1257", "windows-1257"), ("windows-1258", "windows-1258"), ("x-mac-cyrillic", "x-mac-cyrillic"), ("gbk", "gbk"),
        ("gb18030", "gb18030"), ("big5", "big5"), ("euc-jp", "euc-jp"), ("iso-2022-jp", "iso-2022-jp"), ("shift_jis", "shift_jis"),
        ("euc-kr", "euc-kr"), ("utf-16be", "utf-16be"), ("utf-16le", "utf-16le"), ("x-user-defined", "x-user-defined"),
        ("UTF8", "utf-8"), (" unicode-1-1-utf-8\t", "utf-8"), ("\nlatin1\f", "windows-1252"), ("ascii", "windows-1252"), ("utf-16", "utf-16le"),
        ("x-sjis", "shift_jis"), ("csiso2022jp", "iso-2022-jp"), ("x-x-big5", "big5"), ("ks_c_5601-1987", "euc-kr"), ("x-gbk", "gbk"),
        ("replacement", null), ("csiso2022kr", null), ("hz-gb-2312", null), ("iso-2022-cn", null), ("utf-7", null), ("utf-32", null), ("", null), ("utf\u00A0-8", null),
    ];

    /// <summary>The URLs of the cookie target: secure and non-secure, with paths, IP addresses, an IDN, a public suffix, and a URL without host.</summary>
    private static readonly string[] CookieUrls =
    [
        "https://example.com/",
        "http://example.com/dir/page",
        "https://www.example.com/a/b/c?q=1#f",
        "https://xn--lve-6lad.example.com/dir/",
        "http://127.0.0.1:8080/x/y",
        "https://[::1]/",
        "http://localhost/path",
        "https://sub.example.co.uk/",
        "file:///C:/dir/file",
        "https://a.blob.core.windows.net/x",
        "https://city.kawasaki.jp/",
        "https://a.b.kawasaki.jp/",
        "https://github.io/",
    ];

    /// <summary>The embedded seeds of a target (the resources <c>Seeds/&lt;directory&gt;/*</c>).</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetSeeds(string directory)
    {
        var assembly = typeof(WebPlatformFuzzTargets).Assembly;
        var prefix = "Seeds/" + directory + "/";
        // The names of the resources use the directory separator of the OS that built the project (%(RecursiveDir))
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.Replace('\\', '/').StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (name[prefix.Length..], memory.ToArray());
        }
    }

    /// <summary>Parses an HTML document and fragments, serializes and formats them, and parses the serialization.</summary>
    [FuzzTarget("webplatform-html")]
    [FuzzSeedSource(nameof(GetHtmlSeeds))]
    [FuzzDictionary(nameof(HtmlTokens))]
    public static void Html(string input)
    {
        var document = HtmlDocumentParser.ParseDocument(input);
        CheckParsedNodes(document);
        CheckSelectedContentsOfMultipleSelects(document);
        var html = document.DocumentElement?.OuterHtml ?? "";
        _ = document.ToHtml(new HtmlPrettyFormatter());
        _ = document.ToHtml(new HtmlMinifyFormatter());
        _ = document.TextContent;
        _ = HtmlDocumentParser.ParseDocument(html).DocumentElement?.OuterHtml;

        // The serialization of a document is not always parsed as the same tree: the parser fixes up the trees that the markup
        // cannot express (e.g. the elements that it moves out of a table, or the form that a misnested end tag leaves open, so
        // that the next form is nested in it), and fixing up a tree can create another one (the nested form is dropped, which
        // closes its parent elements differently). The round trips reach a fixed point after a few rounds: the serialization of
        // the parsed serialization is the same markup. Except after a plaintext element: its end tag is serialized, but the
        // parser reads the rest of the markup as its text, so each round trip adds the end tags to the text
        // (https://html.spec.whatwg.org/multipage/parsing.html#serialising-html-fragments). The parser only creates a
        // plaintext element (in a template too) for a "<plaintext" start tag of the markup. The same goes for a script whose
        // text ends in the "double escaped" state ("<!--" then "<script", left open at the end of the input): its end tag
        // does not end it. And the parser drops the line feed that follows a pre, listing or textarea start tag, which the
        // serialization does not add back, so each round trip removes one of the leading line feeds of their text
        // (https://github.com/whatwg/html/pull/1815): the leading line feeds are removed before the round trips. And the
        // selectedcontent element of a select without the multiple attribute that follows an option of the select: its
        // insertion steps and post-connection steps clone the option selected at that time into it, and the parser then
        // appends its serialized children (the previous clone) after the new clone, so each round trip adds a copy
        // (https://html.spec.whatwg.org/multipage/form-elements.html#the-selectedcontent-element; the content model of
        // selectedcontent is nothing, so such a document is not conforming). And the selectedcontent element of a select whose
        // clones contain a button, select or input element (e.g. an option that contains a button, cloned into a
        // selectedcontent in a button): the start tag of the clone closes the button or the select that contains the
        // selectedcontent, so the rest of the clones are parsed as options and selectedcontent elements of the select, each of
        // them cloned again by the next round trip. The markup grows exponentially (fuzz regression). The same goes for the clones
        // that contain an a (or nobr) element when the selectedcontent element is in an a (or nobr) element: the start tag of the
        // clone runs the adoption agency algorithm, which closes the elements up to the outer one, the selectedcontent included,
        // so the rest of the clones are parsed as options of the select (fuzz regression). This holds in the contents
        // of a template too: the children parsed steps of a multiple select clone its options whether it is connected or not
        // (fuzz regression).
        var markup = document.ToHtml();
        if (!markup.Contains("<plaintext", StringComparison.OrdinalIgnoreCase) && PrepareHtmlRoundTrips(document))
        {
            markup = document.ToHtml();

            // A round trip can drop a nested form, which can nest another form: each form can take a round trip (fuzz regression)
            var maxRoundTrips = HtmlMaxRoundTrips + document.QuerySelectorAll("form").Length;
            var rounds = new List<string> { markup };
            while (true)
            {
                // A round trip can enable a selectedcontent element: e.g. the parser nests a select in another select (the start
                // tag of a select in a table is foster parented), which disables the selectedcontent elements of the inner select,
                // but the start tag of the inner select closes the outer select when the serialization is parsed. The enabled
                // selectedcontent element then grows on each round trip, as above (fuzz regression).
                var parsed = HtmlDocumentParser.ParseDocument(rounds[^1]);
                if (ContainsSelectedContentGrowingOnRoundTrips(parsed))
                    break;

                var serialized = parsed.ToHtml();
                if (string.Equals(serialized, rounds[^1], StringComparison.Ordinal))
                    break;

                rounds.Add(serialized);
                if (rounds.Count > maxRoundTrips)
                    FuzzAssert.Fail($"The serialization does not reach a fixed point after {maxRoundTrips} round trips:{Environment.NewLine}{string.Join(Environment.NewLine, rounds.Select(FuzzAssert.Format))}");
            }
        }

        var parser = new HtmlDocumentParser();
        foreach (var context in new[] { "body", "template", "table", "select", "svg", "textarea" })
        {
            var element = context == "svg" ? document.CreateElementNS("http://www.w3.org/2000/svg", "svg") : document.CreateElement(context);
            var fragment = parser.ParseFragment(input, element);

            // The children can be removed while they are enumerated
            var childCount = fragment.ChildNodes.Count;
            foreach (var child in fragment.ChildNodes)
            {
                fragment.RemoveChild(child);
                childCount--;
            }

            FuzzAssert.Equal(0, childCount, "The enumeration does not return each child");
            FuzzAssert.True(fragment.FirstChild is null, "The enumeration does not return each child");
        }

        // The tag id of each element is the one of a linear search of the well-known names (the parser looks up the name in a
        // hash table, from the token, the string or the characters), and the child text content of each node is the
        // concatenation of the data of its Text children (the parser does not copy the data of a single child)
        // https://html.spec.whatwg.org/multipage/form-elements.html#clone-multiple-options-into-a-selectedcontent: once parsed,
        // the selectedcontent elements of a connected multiple select contain a clone of each of its options, in order, with
        // their selectedness (a document without an event loop clones them again after each mutation of its options)
        static void CheckSelectedContentsOfMultipleSelects(Document document)
        {
            foreach (var select in document.QuerySelectorAll("select[multiple]").OfType<HtmlSelectElement>())
            {
                // The copies of nested selects stop at a number of nodes
                if (select.SelectedContentCopyBudget is { IsExhausted: true })
                    continue;

                var options = select.GetListOfOptions();
                foreach (var selectedContent in select.QuerySelectorAll("selectedcontent").OfType<HtmlSelectedContentElement>())
                {
                    if (selectedContent.Disabled)
                        continue;

                    var clones = selectedContent.ChildNodes.OfType<HtmlOptionElement>().ToList();
                    FuzzAssert.Equal(options.Count, selectedContent.ChildNodes.Count, "The number of children of the selectedcontent element of a multiple select");
                    for (var i = 0; i < clones.Count; i++)
                    {
                        FuzzAssert.True(ReferenceEquals(options[i], clones[i].SourceOption), $"The source option of the clone #{i}");
                        FuzzAssert.Equal(options[i].Selectedness, clones[i].Selectedness, $"The selectedness of the clone #{i}");
                    }
                }
            }
        }

        static void CheckParsedNodes(Document document)
        {
            var nodes = new Stack<Node>();
            nodes.Push(document);
            while (nodes.TryPop(out var node))
            {
                if (node is Element element)
                {
                    var expected = (TagId)Math.Max(0, Array.IndexOf(TagNames.Names, element.LocalName, 1));
                    if (element.NamespaceUri is "http://www.w3.org/1999/xhtml" or "http://www.w3.org/1998/Math/MathML")
                    {
                        FuzzAssert.Equal(expected, element.TagId, $"The tag id of the element {FuzzAssert.Format(element.LocalName)}");
                    }

                    FuzzAssert.Equal(expected, TagNames.GetTagId(new string(element.LocalName)), $"The tag id of the string {FuzzAssert.Format(element.LocalName)}");
                    FuzzAssert.Equal(expected, TagNames.GetTagId(element.LocalName.AsSpan()), $"The tag id of the characters {FuzzAssert.Format(element.LocalName)}");
                }

                var text = new System.Text.StringBuilder();
                for (var child = node.FirstChild; child is not null; child = child.NextSibling)
                {
                    if (child is Text childText)
                    {
                        text.Append(childText.Data);
                    }

                    nodes.Push(child);
                }

                FuzzAssert.Equal(text.ToString(), node.GetChildTextContent(), "The child text content");
                if (node is HtmlTemplateElement template)
                {
                    nodes.Push(template.Content);
                }
            }
        }

        // Removes the leading line feeds of the pre, listing and textarea elements, and returns false when a script
        // element has a text that its end tag does not end, or when an enabled selectedcontent element of a select without the
        // multiple attribute follows an option of the select, or when the clones of an enabled selectedcontent element (in the
        // document or in the contents of a template) contain an element whose start tag closes it. The tree is walked without recursion: it can be deep.
        static bool PrepareHtmlRoundTrips(Document document)
        {
            var nodes = new Stack<Node>();
            nodes.Push(document);
            while (nodes.TryPop(out var node))
            {
                if (node is Element { NamespaceUri: "http://www.w3.org/1999/xhtml" } element)
                {
                    switch (element.LocalName)
                    {
                        case "pre" or "listing" or "textarea" when element.FirstChild is Text text:
                            text.Data = text.Data.TrimStart('\n');
                            break;

                        case "script":
                            var script = element.TextContent ?? "";
                            var parsed = HtmlDocumentParser.ParseDocument("<script>" + script + "</script>");
                            if (parsed.Head?.FirstChild?.TextContent != script)
                                return false;

                            break;

                        case "selectedcontent" when element is HtmlSelectedContentElement selectedContent && GrowsOnRoundTrips(selectedContent):
                            return false;
                    }

                    if (element is HtmlTemplateElement template)
                    {
                        nodes.Push(template.Content);
                    }
                }

                for (var child = node.FirstChild; child is not null; child = child.NextSibling)
                {
                    nodes.Push(child);
                }
            }

            return true;
        }

        // Returns true when the tree (or the contents of a template) contains an enabled selectedcontent element that grows on
        // each round trip. The tree is walked without recursion: it can be deep.
        static bool ContainsSelectedContentGrowingOnRoundTrips(Document document)
        {
            var nodes = new Stack<Node>();
            nodes.Push(document);
            while (nodes.TryPop(out var node))
            {
                if (node is HtmlSelectedContentElement selectedContent && GrowsOnRoundTrips(selectedContent))
                    return true;

                if (node is HtmlTemplateElement template)
                {
                    nodes.Push(template.Content);
                }

                for (var child = node.FirstChild; child is not null; child = child.NextSibling)
                {
                    nodes.Push(child);
                }
            }

            return false;
        }

        // An enabled selectedcontent element of a select without the multiple attribute that follows an option of the select,
        // or an enabled selectedcontent element whose clones contain an element whose start tag closes it
        static bool GrowsOnRoundTrips(HtmlSelectedContentElement selectedContent)
        {
            if (selectedContent.Disabled)
                return false;

            switch (selectedContent.Closest("select"))
            {
                case null:
                    return false;

                case not null when ContainsTagClosingSelectedContent(selectedContent):
                    return true;

                case HtmlSelectElement { IsMultiple: false } select when selectedContent.IsConnected:
                    foreach (var option in select.GetListOfOptions())
                    {
                        if ((option.CompareDocumentPosition(selectedContent) & Node.DocumentPositionFollowing) is not 0)
                            return true;
                    }

                    return false;

                default:
                    return false;
            }
        }

        // The start tag of a button closes the button that contains the selectedcontent element, and the start tags of a select
        // and of an input close the select (https://html.spec.whatwg.org/multipage/parsing.html#parsing-main-inbody). The start
        // tag of an a (or nobr) element in an a (or nobr) element runs the adoption agency algorithm, which closes the elements
        // up to the outer one: an element containing the selectedcontent element.
        static bool ContainsTagClosingSelectedContent(Element selectedContent) =>
            selectedContent.QuerySelector("button, select, input") is not null ||
            (selectedContent.Closest("a") is not null && selectedContent.QuerySelector("a") is not null) ||
            (selectedContent.Closest("nobr") is not null && selectedContent.QuerySelector("nobr") is not null);
    }

    // The document into which the HTML streaming target streams its input: markers in the head and in the body (for the
    // template for elements), and the elements whose context changes the tokenizer and the scripting flag
    private const string HtmlStreamingDocumentMarkup = """
        <!DOCTYPE html><html><head><?start name="p"><?end></head>
        <body><div id="target"><?start name="p">old<?end></div><template id="template"></template><style id="style">p { color: r</style>
        <table id="table"><tr><td>cell</td></tr></table><noscript id="noscript"></noscript><p id="anchor">anchor</p></body></html>
        """;

    /// <summary>
    /// Streams HTML (https://github.com/whatwg/html/pull/12758) into several targets, at once and in chunks: the first byte
    /// sets the length of the chunks. The tree does not depend on where the chunks end (unless a write is rejected: each
    /// write checks the reference node, which a template for element of a previous chunk can remove), and a streamed style
    /// element has its style sheet once the stream is closed. The mutation records of the templates that patch content expose the
    /// attributes of the filter only, and each template starts (or is aborted) before its other records.
    /// </summary>
    [FuzzTarget("webplatform-html-streaming")]
    [FuzzSeedSource(nameof(GetHtmlStreamingSeeds))]
    [FuzzDictionary(nameof(HtmlStreamingTokens))]
    public static void HtmlStreaming(byte chunkLengthByte, string input)
    {
        var chunkLength = chunkLengthByte % 16 + 1;
        foreach (var method in new[] { "html", "append", "prepend", "before", "after" })
        {
            foreach (var target in new[] { "target", "template", "style", "table", "noscript", "anchor", "body" })
            {
                var (whole, _) = StreamHtml(method, target, [input]);
                var (chunked, rejected) = StreamHtml(method, target, SplitIntoChunks(input, chunkLength));
                if (rejected)
                    continue;

                FuzzAssert.Equal(whole, chunked, $"Streaming the HTML in chunks of {chunkLength} characters ({method}, #{target}) creates another tree than streaming it at once");
            }
        }

        static (string Html, bool Rejected) StreamHtml(string method, string target, IEnumerable<string> chunks)
        {
            var document = HtmlDocumentParser.ParseDocument(HtmlStreamingDocumentMarkup, new HtmlParserOptions { ScriptingEnabled = true });
            var element = target == "body" ? document.Body! : document.GetElementById(target)!;
            var observer = new MutationObserver((_, _) => { });
            observer.Observe(document, new MutationObserverInit { Subtree = true, CharacterData = true, ActiveTemplateAttributeFilter = ["for", "id"] });
            HtmlStreamWriter writer;
            try
            {
                writer = method switch
                {
                    "html" => element.StreamHtmlUnsafe(),
                    "append" => element.StreamAppendHtmlUnsafe(),
                    "prepend" => element.StreamPrependHtmlUnsafe(),
                    "before" => element.StreamBeforeHtmlUnsafe(),
                    _ => element.StreamAfterHtmlUnsafe(),
                };
            }
            catch (DomException ex)
            {
                // The context of a stream cannot be a script element, and the parent of the reference node cannot be a template
                return (ex.Name, false);
            }

            try
            {
                foreach (var chunk in chunks)
                {
                    writer.Write(chunk);
                }

                writer.Close();
            }
            catch (DomException ex) when (ex.Name == "HierarchyRequestError")
            {
                // A template for element removed the reference node of the stream
                return (document.ToHtml(), true);
            }

            var startedTemplates = new HashSet<object>(ReferenceEqualityComparer.Instance);
            foreach (var record in observer.TakeRecords())
            {
                FuzzAssert.True(record.ActiveTemplateStatus is null == record.ActiveTemplateAttributes is null, "A record has a status and attributes, or none");
                if (record.ActiveTemplateAttributes is not { } attributes)
                    continue;

                FuzzAssert.True(attributes.Keys.All(name => name is "for" or "id"), "The attributes of a template are the ones of the filter");
                FuzzAssert.True(!startedTemplates.Add(attributes) || record.ActiveTemplateStatus is "start" or "abort", "The first record of a template is its start or its abort");
            }

            FuzzAssert.True(ActiveTemplate.Current.Template is null, "No template is active once the stream is closed");
            if (target == "style" && method is "html" or "append" or "prepend")
            {
                var style = (HtmlStyleElement)element;
                FuzzAssert.True(!style.IsConnected || style.Sheet is not null, "A style element into which HTML was streamed has no style sheet once the stream is closed");
            }

            return (document.ToHtml(), false);
        }

        static IEnumerable<string> SplitIntoChunks(string input, int length)
        {
            var start = 0;
            while (start < input.Length)
            {
                // A surrogate pair is not split: its halves would be inserted as two lone surrogates
                var end = Math.Min(start + length, input.Length);
                if (end < input.Length && char.IsHighSurrogate(input[end - 1]) && char.IsLowSurrogate(input[end]))
                {
                    end++;
                }

                yield return input[start..end];
                start = end;
            }
        }
    }

    /// <summary>Parses an XML document with the parser and with DOMParser, and serializes it.</summary>
    [FuzzTarget("webplatform-xml")]
    [FuzzSeedSource(nameof(GetXmlSeeds))]
    [FuzzDictionary(nameof(XmlTokens))]
    public static void Xml(string input)
    {
        try
        {
            var document = XmlDocumentParser.ParseDocument(input);
            Serialize(document);
        }
        catch (XmlException)
        {
            // Not namespace-well-formed
        }

        Serialize(new DomParser().ParseFromString(input, DomParserSupportedType.ApplicationXml));
        Serialize(new DomParser().ParseFromString(input, DomParserSupportedType.ImageSvgXml));

        // A CDATA section that the well-formed serialization accepts is parsed as the same text, except its newlines
        var cdataDocument = XmlDocumentParser.ParseDocument("<root/>");
        var cdata = cdataDocument.CreateCDataSection("");
        cdata.Data = input;
        cdataDocument.DocumentElement!.AppendChild(cdata);
        string? markup = null;
        try
        {
            markup = cdataDocument.DocumentElement.OuterHtml;
        }
        catch (DomException)
        {
            // The data has "]]>" or characters that are not allowed in XML
        }

        if (markup is not null)
        {
            var expected = input.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            FuzzAssert.Equal(expected, XmlDocumentParser.ParseDocument(markup).DocumentElement!.TextContent, $"The CDATA section of {FuzzAssert.Format(input)}");
        }

        static void Serialize(Document document)
        {
            try
            {
                _ = new XmlSerializer().SerializeToString(document);
                _ = document.DocumentElement?.OuterHtml;
            }
            catch (DomException)
            {
                // The document is not well-formed (e.g. a comment with "--"): outerHTML requires a well-formed XML document
            }
        }
    }

    /// <summary>
    /// Sets a custom property of a parsed block, whose name can contain any code point (they are escaped in the style sheet), in
    /// an empty block: it has the same value, and the serialization of the block is parsed as the same name.
    /// </summary>
    private static void CssCustomProperty(string name, string value)
    {
        var element = CreateDocument().CreateElement<HtmlElement>("div");
        if (value.Length > 0)
        {
            element.Style.SetProperty(name, value);
            FuzzAssert.Equal(value, element.Style.GetPropertyValue(name), $"The value of the custom property {FuzzAssert.Format(name)} changes when it is set");
        }

        // (not with the value, which can be left open at the end of the input)
        element.Style.SetProperty(name, "a", "important");
        var parsed = CreateDocument().CreateElement<HtmlElement>("div");
        parsed.SetAttribute("style", element.GetAttribute("style") ?? "");
        FuzzAssert.Equal(1u, parsed.Style.Length, $"The serialization of the custom property {FuzzAssert.Format(name)} is not parsed as one declaration");
        FuzzAssert.Equal(name, parsed.Style.Item(0), "The serialization of a custom property is parsed as another name");
        FuzzAssert.Equal("a", parsed.Style.GetPropertyValue(name), $"The serialization of the custom property {FuzzAssert.Format(name)} is parsed as another value");
    }

    /// <summary>
    /// The @layer statements that follow an @import or @namespace rule, and the other rules, end the @import and @namespace rules
    /// of a style sheet (https://drafts.csswg.org/css-cascade-5/#layer-empty). A constructed style sheet has no @import rule, so
    /// the rules are the ones of a style element.
    /// </summary>
    private static void CssRuleOrder(string input)
    {
        var hasImport = false;
        var hasNamespace = false;
        var hasOtherRule = false;
        foreach (var rule in new CssRuleParser(sheet: null).ParseStylesheet(input))
        {
            if (rule is CssImportRule)
            {
                FuzzAssert.False(hasNamespace || hasOtherRule, "An @import rule follows a @namespace rule or another rule");
                hasImport = true;
            }
            else if (rule is CssNamespaceRule)
            {
                FuzzAssert.False(hasOtherRule, "A @namespace rule follows another rule");
                hasNamespace = true;
            }
            else if (rule is not CssLayerStatementRule || hasImport || hasNamespace)
            {
                hasOtherRule = true;
            }
        }
    }

    /// <summary>Parses a style sheet, a declaration block and a condition, and serializes them.</summary>
    [FuzzTarget("webplatform-css")]
    [FuzzSeedSource(nameof(GetCssSeeds))]
    [FuzzDictionary(nameof(CssTokens))]
    public static void Css(string input)
    {
        CssNumbers(input);
        CssUrlsAndStrings(input);
        CssRuleOrder(input);
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync(input);
        var text = Serialize(sheet.CssRules);

        // The serialization is parsed again (it must be valid CSS)
        var reparsed = new CssStyleSheet();
        reparsed.ReplaceSync(text);
        if (Serialize(reparsed.CssRules) != text)
        {
            // A value left open at the end of the input (e.g. "a { width: var(--x") is serialized as written, as in the
            // browsers, so the serialization is not parsed as the same rules. The formatters close it: their output is
            // compared with the rules of the closed text, which is parsed as the same rules when it is formatted again
            var closedSheet = new CssStyleSheet();
            closedSheet.ReplaceSync(sheet.ToCss(new CssPrettyFormatter()));
            text = Serialize(closedSheet.CssRules);
            var closedAgain = new CssStyleSheet();
            closedAgain.ReplaceSync(closedSheet.ToCss(new CssPrettyFormatter()));
            FuzzAssert.Equal(text, Serialize(closedAgain.CssRules), "The output of the pretty formatter is not stable");
        }

        // The formatters only change the whitespace and the notation of the values: their output is parsed as the same rules.
        // The minifier removes the rules that have no effect, which changes the rules, unless RemoveEmptyRules is false. Some
        // texts are kept as specified (the condition of @supports, the unknown media features, the values with var()), so the
        // minifier changes their serialization: the rules are compared without the whitespace that the minifier may remove
        var formatted = sheet.ToCss(new CssPrettyFormatter());
        var formattedSheet = new CssStyleSheet();
        formattedSheet.ReplaceSync(formatted);
        FuzzAssert.Equal(text, Serialize(formattedSheet.CssRules), $"The output of the pretty formatter is parsed as different rules: {FuzzAssert.Format(formatted)}");

        formatted = sheet.ToCss(new CssMinifyFormatter { RemoveEmptyRules = false });
        formattedSheet = new CssStyleSheet();
        formattedSheet.ReplaceSync(formatted);
        FuzzAssert.Equal(NormalizeWhitespace(text), NormalizeWhitespace(Serialize(formattedSheet.CssRules)), $"The output of the minify formatter is parsed as different rules: {FuzzAssert.Format(formatted)}");

        // The minified output is minified: minifying it again does not change it
        var minify = new CssMinifyFormatter();
        var minified = sheet.ToCss(minify);
        var minifiedSheet = new CssStyleSheet();
        minifiedSheet.ReplaceSync(minified);
        FuzzAssert.Equal(minified, minifiedSheet.ToCss(minify), "Minifying the minified style sheet changes it");

        var element = CreateDocument().CreateElement<HtmlElement>("div");
        element.Style.CssText = input;
        _ = element.Style.CssText;
        for (var i = 0u; i < element.Style.Length; i++)
        {
            var property = element.Style.Item(i);
            var value = element.Style.GetPropertyValue(property);
            if (property.StartsWith("--", StringComparison.Ordinal))
            {
                CssCustomProperty(property, value);
            }
        }

        _ = CssApi.Supports(input);

        // The parsed values of the declarations are cached by text, including the value of the last declaration that the end of
        // the input ends when the end of the input does not change it: the declarations are the same whether the values of the
        // same text followed by ";" are cached or not
        var terminated = input + ";";
        Meziantou.Framework.WebPlatform.Css.Values.ParsedValueCache.Declarations.Clear();
        var cold = DescribeInlineStyle(input);
        var warmTerminated = DescribeInlineStyle(terminated);
        Meziantou.Framework.WebPlatform.Css.Values.ParsedValueCache.Declarations.Clear();
        FuzzAssert.Equal(DescribeInlineStyle(terminated), warmTerminated, "The declarations followed by \";\" differ when the values of the declarations are cached");
        FuzzAssert.Equal(cold, DescribeInlineStyle(input), "The declarations differ when the values of the declarations followed by \";\" are cached");

        static string DescribeInlineStyle(string text)
        {
            var style = CreateDocument().CreateElement<HtmlElement>("div").Style;
            style.CssText = text;
            var result = new System.Text.StringBuilder(style.CssText);
            for (var i = 0u; i < style.Length; i++)
            {
                var property = style.Item(i);
                result.Append('\n').Append(property).Append(':').Append(style.GetPropertyValue(property)).Append(style.GetPropertyPriority(property));
            }

            return result.ToString();
        }

        // Collapses the whitespace, and removes it where the minifier may remove it (after punctuation, and before the
        // punctuation other than "(", ":" and "["): the whitespace between two words (identifiers, numbers, strings, the
        // operators of calc()) is significant, and so is the whitespace before a parenthesis (a function), a colon (a
        // pseudo-class) or a bracket (an attribute selector)
        static string NormalizeWhitespace(string text)
        {
            var result = new System.Text.StringBuilder();
            var pendingSpace = false;
            foreach (var c in text)
            {
                if (c is ' ' or '\t' or '\n' or '\r' or '\f')
                {
                    pendingSpace = result.Length > 0;
                    continue;
                }

                if (pendingSpace && IsWord(result[^1]) && (IsWord(c) || c is '(' or ':' or '['))
                {
                    result.Append(' ');
                }

                pendingSpace = false;
                result.Append(c);
            }

            return result.ToString();

            static bool IsWord(char c) => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '%' or '#' or '\\' or '"' or '\'' or '+' or '@' or '&' || c > '\x7F';
        }

        static string Serialize(CssRuleList rules)
        {
            var result = new System.Text.StringBuilder();
            for (var i = 0; i < rules.Length; i++)
            {
                result.Append(rules[i].CssText).Append('\n');
            }

            return result.ToString();
        }
    }

    /// <summary>Parses selectors and matches them against a document.</summary>
    [FuzzTarget("webplatform-selectors")]
    [FuzzSeedSource(nameof(GetSelectorsSeeds))]
    [FuzzDictionary(nameof(SelectorsTokens))]
    public static void Selectors(string input)
    {
        var document = QueryDocument.Value;
        try
        {
            _ = document.QuerySelectorAll(input).Length;
            _ = document.GetElementById("main")!.Matches(input);
            _ = document.QuerySelector("b")!.Closest(input);
        }
        catch (DomException)
        {
            // Invalid selector (SyntaxError)
        }
    }

    /// <summary>Evaluates an XPath expression against a document.</summary>
    public static void XPath(string input)
    {
        if (GetXPathPredicateDepth(input) > XPathMaxPredicateDepth)
            return;

        CheckRewrittenXPath(input);
        var document = XPathDocument.Value;
        try
        {
            var result = document.Evaluate(input, document.Body ?? (Node)document);
            switch (result.ResultType)
            {
                case XPathResult.NumberType:
                    _ = result.NumberValue;
                    break;
                case XPathResult.StringType:
                    _ = result.StringValue;
                    break;
                case XPathResult.BooleanType:
                    _ = result.BooleanValue;
                    break;
                default:
                    while (result.IterateNext() is not null)
                    {
                    }

                    break;
            }

            var snapshot = document.Evaluate(input, document, type: XPathResult.OrderedNodeSnapshotType);

            // The iterator, the snapshot and the first node of the same expression return the same nodes in the same order
            var iterator = document.Evaluate(input, document, type: XPathResult.OrderedNodeIteratorType);
            var first = document.Evaluate(input, document, type: XPathResult.FirstOrderedNodeType);
            FuzzAssert.True(ReferenceEquals(first.SingleNodeValue, snapshot.SnapshotItem(0)), "The first ordered node is the first node of the snapshot");
            for (var i = 0u; i < snapshot.SnapshotLength; i++)
            {
                FuzzAssert.True(ReferenceEquals(snapshot.SnapshotItem(i), iterator.IterateNext()), "The iterator and the snapshot return the same nodes");
                FuzzAssert.True(i == 0 || snapshot.SnapshotItem(i) is not { } node || snapshot.SnapshotItem(i - 1) is not { } previous || (node.CompareDocumentPosition(previous) & Node.DocumentPositionPreceding) != 0, "The snapshot is in document order");
            }

            FuzzAssert.True(snapshot.SnapshotItem(snapshot.SnapshotLength) is null, "The snapshot has no node past its length");
            FuzzAssert.True(iterator.IterateNext() is null, "The iterator and the snapshot have the same length");
        }
        catch (DomException)
        {
            // Invalid expression (SyntaxError, NamespaceError)
        }
        catch (TypeErrorException)
        {
            // The result cannot be converted to the requested type
        }
    }

    /// <summary>
    /// Checks that the expression that is rewritten before its evaluation (the string functions, the steps that select a sibling
    /// by its position) has the result of the original one, evaluated by System.Xml.XPath.
    /// </summary>
    private static void CheckRewrittenXPath(string input)
    {
        // The name tests of an XML document are not changed. The namespace prefixes have no resolver
        var document = XPathXmlDocument.Value;
        object expected;
        try
        {
            var expression = System.Xml.XPath.XPathExpression.Compile(input);
            expression.SetContext(new DomXsltContext(resolver: null, htmlPrefix: null, functionPrefix: null));
            expected = new DomXPathNavigator(document.DocumentElement!).Evaluate(expression);
            if (expected is System.Xml.XPath.XPathNodeIterator iterator)
            {
                var nodes = new List<object?>();
                while (iterator.MoveNext())
                {
                    nodes.Add(iterator.Current!.UnderlyingObject);
                }

                expected = nodes.Where(node => node is not null).ToList();
            }
        }
        catch (Exception ex) when (ex is System.Xml.XPath.XPathException or XPathDomException)
        {
            // Some errors depend on the nodes that System.Xml.XPath visits
            return;
        }

        object actual;
        try
        {
            actual = Read(document.Evaluate(input, document.DocumentElement!));
        }
        catch (TypeErrorException ex) when (ex.Message.Contains("node-set", StringComparison.Ordinal))
        {
            // A path from the result of a string function (concat('a', 'b')//c) is an error that is reported when it is evaluated
            return;
        }

        FuzzAssert.True(expected is List<object?> expectedNodes ? actual is List<object?> actualNodes && expectedNodes.SequenceEqual(actualNodes) : expected.Equals(actual), "The rewritten expression has the result of the original one");

        static object Read(XPathResult result)
        {
            switch (result.ResultType)
            {
                case XPathResult.NumberType:
                    return result.NumberValue;
                case XPathResult.StringType:
                    return result.StringValue;
                case XPathResult.BooleanType:
                    return result.BooleanValue;
                default:
                    var nodes = new List<object?>();
                    while (result.IterateNext() is { } node)
                    {
                        nodes.Add(node);
                    }

                    return nodes;
            }
        }
    }

    /// <summary>Returns the maximum nesting of the predicates ([...]) of an XPath expression, outside of its string literals.</summary>
    private static int GetXPathPredicateDepth(string expression)
    {
        var depth = 0;
        var maxDepth = 0;
        var quote = '\0';
        foreach (var c in expression)
        {
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c is '\'' or '"')
            {
                quote = c;
            }
            else if (c == '[')
            {
                maxDepth = Math.Max(maxDepth, ++depth);
            }
            else if (c == ']')
            {
                depth = Math.Max(0, depth - 1);
            }
        }

        return maxDepth;
    }

    /// <summary>Parses a URL, and checks that parsing its serialization returns the same URL.</summary>
    [FuzzTarget("webplatform-url", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetUrlSeeds))]
    [FuzzDictionary(nameof(UrlTokens))]
    public static void Url(string input)
    {
        // An opaque path is read in runs of characters, or one code point at a time when the URL has a character outside the BMP
        var opaque = "x:" + input.Replace("#", "", StringComparison.Ordinal) + "#";
        FuzzAssert.Equal(
            Urls.UrlParser.Parse(opaque, baseUrl: null)?.Serialize(excludeFragment: true),
            Urls.UrlParser.Parse(opaque + "\U0001F600", baseUrl: null)?.Serialize(excludeFragment: true),
            $"The URL {FuzzAssert.Format(opaque)} depends on its fragment");

        foreach (var @base in new string?[] { null, "https://user:pass@example.com:8080/a/b/c?d#e", "file:///C:/a/b", "data:text/plain,a", "web+demo:/a/b" })
        {
            var url = DomUrl.Parse(input, @base);
            if (url is null)
                continue;

            var href = url.Href;
            _ = url.Origin;
            _ = url.SearchParams.ToString();
            var reparsed = DomUrl.Parse(href) ?? throw new InvalidOperationException($"The serialization of a URL is not a valid URL: '{href}' (input '{input}', base '{@base}')");
            if (!string.Equals(reparsed.Href, href, StringComparison.Ordinal))
                throw new InvalidOperationException($"The serialization of a URL is not idempotent: '{href}' is parsed as '{reparsed.Href}' (input '{input}', base '{@base}')");

            CheckHostAndUpgrade(url.Record);
        }
    }

    /// <summary>
    /// Checks the public suffix of the host of a URL against its registrable domain and its uniqueness (the exemptions of the
    /// HTTPS upgrades), and the <c>https:</c> upgrade of an <c>http:</c> URL against the parse of its serialization with the
    /// <c>https</c> scheme.
    /// </summary>
    private static void CheckHostAndUpgrade(Urls.UrlRecord record)
    {
        if (record.Host is { } host)
        {
            var publicSuffix = Urls.PublicSuffixList.GetPublicSuffix(host);
            var registrableDomain = Urls.PublicSuffixList.GetRegistrableDomain(host);
            if (Urls.PublicSuffixList.IsUniqueDomain(host))
            {
                FuzzAssert.True(publicSuffix is not null && registrableDomain is not null && registrableDomain.EndsWith(publicSuffix, StringComparison.Ordinal) && registrableDomain.Length > publicSuffix.Length, $"The unique host {FuzzAssert.Format(host.Serialized)} has the registrable domain {FuzzAssert.Format(registrableDomain ?? "(null)")} and the public suffix {FuzzAssert.Format(publicSuffix ?? "(null)")}");
            }
        }

        if (record.Scheme == "http")
        {
            var serialized = record.Serialize();
            var upgraded = Dom.UpgradeInsecureRequests.Upgrade(record).Serialize();
            var expected = Urls.UrlParser.Parse("https" + serialized["http".Length..], baseUrl: null)?.Serialize();
            FuzzAssert.Equal(expected ?? "(null)", upgraded, $"The https: upgrade of {FuzzAssert.Format(serialized)}");
            FuzzAssert.Equal(serialized, record.Serialize(), $"The upgrade of {FuzzAssert.Format(serialized)} changed it");
        }
    }

    /// <summary>
    /// Compiles a URL pattern (its regular expressions), and matches it. <c>test</c> agrees with <c>exec</c>, and a component
    /// decides as its regular expression does and returns the same groups: the trivial components (a lone wildcard, a fixed
    /// text) decide without their regular expression, and the other ones reject the inputs with the non-backtracking engine
    /// when they can. The regular expression matches as the one of the specification, which nests the quantifiers of the
    /// repeated wildcards.
    /// </summary>
    [FuzzTarget("webplatform-urlpattern", MaxLength = 128 * 1024)]
    [FuzzSeedSource(nameof(GetUrlPatternSeeds))]
    [FuzzDictionary(nameof(UrlPatternTokens))]
    public static void UrlPattern(string input)
    {
        try
        {
            var pattern = new UrlPattern(input, "https://example.com/a/b");
            CheckUrlPatternTestAgreesWithExec(pattern, "https://example.com/a/b?c#d", baseUrl: null);
            CheckUrlPatternTestAgreesWithExec(pattern, input, "https://example.com/");
            _ = pattern.HasRegExpGroups;
            CheckUrlPatternComponents(pattern, input);
        }
        catch (TypeErrorException)
        {
            // Invalid pattern
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            // Catastrophic backtracking of the regular expression of the pattern (see Program.cs)
        }
    }

    private static void CheckUrlPatternTestAgreesWithExec(UrlPattern pattern, string url, string? baseUrl)
    {
        // test() and exec() do not match a URL when a match of a component takes more than its match timeout, so they only
        // agree when they match quickly (the components check that they agree with their regular expressions)
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var exec = pattern.Exec(url, baseUrl);
        var test = pattern.Test(url, baseUrl);
        if (stopwatch.Elapsed < TimeSpan.FromMilliseconds(500))
        {
            FuzzAssert.Equal(exec is not null, test, $"test() does not agree with exec() on {FuzzAssert.Format(url)}");
        }
    }

    private static void CheckUrlPatternComponents(UrlPattern pattern, string input)
    {
        var components = Enum.GetValues<UrlPatternComponentName>();
        var values = new List<string>();
        foreach (var name in components)
        {
            values.Add(pattern.GetComponent(name).PatternString);
        }

        var baseUrl = UrlParser.Parse("https://example.com/", baseUrl: null);
        foreach (var url in new[] { UrlParser.Parse("https://example.com/a/b?c#d", baseUrl: null), UrlParser.Parse(InfraString.ToScalarValueString(input), baseUrl) })
        {
            if (url is null)
                continue;

            var matchInput = UrlPatternMatchInput.FromUrl(url);
            values.AddRange([matchInput.Protocol, matchInput.Username, matchInput.Password, matchInput.Hostname, matchInput.Port, matchInput.Pathname, matchInput.Search, matchInput.Hash]);
        }

        foreach (var name in components)
        {
            var component = pattern.GetComponent(name);

            // The backtracking regular expression writes some repeated segment wildcards without nested quantifiers: it matches as
            // the regular expression of the specification, whose matches can take exponential time (the component is not checked
            // against it after a match times out)
            var (specificationRegularExpressionString, _) = UrlPatternParser.GenerateRegularExpressionAndNameList(component.Parts, component.Options);
            var specificationRegularExpression = EcmaScriptRegex.Create(specificationRegularExpressionString, component.Options.IgnoreCase, TimeSpan.FromMilliseconds(100), preferNonBacktracking: false);
            FuzzAssert.True(specificationRegularExpression is not null, $"The regular expression of the specification of {FuzzAssert.Format(component.PatternString)} is not valid");
            var checkSpecificationRegularExpression = true;
            foreach (var value in values)
            {
                // The line terminators are the only code points "." does not match, and a fixed text matches neither a prefix nor another case
                foreach (var candidate in new[] { value, value + "\n", "\r" + value, value + (char)0x2028, (char)0x2029 + value, value + "x", value.Length > 0 ? value[..^1] : "", value.ToUpperInvariant() })
                {
                    var expected = component.RegularExpression.Match(candidate);
                    checkSpecificationRegularExpression = checkSpecificationRegularExpression
                        && CheckUrlPatternSpecificationRegularExpression(specificationRegularExpression, expected, candidate, component.PatternString, component.GroupNameList.Length);
                    FuzzAssert.Equal(expected.Success, component.IsMatch(candidate), $"The {name} {FuzzAssert.Format(candidate)} does not match {FuzzAssert.Format(component.PatternString)} as its regular expression does");
                    if (expected.Success)
                    {
                        FuzzAssert.True(component.TryMatch(candidate, out var execResult), $"The {name} {FuzzAssert.Format(candidate)} matches {FuzzAssert.Format(component.PatternString)} without TryMatch");
                        FuzzAssert.Equal(FormatGroups(component.CreateMatchResult(candidate, expected)), FormatGroups(component.CreateMatchResult(candidate, execResult)), $"The {name} groups of {FuzzAssert.Format(candidate)} differ from the ones of the regular expression");
                    }
                }
            }
        }

        static string FormatGroups(UrlPatternComponentResult result) => string.Join(", ", result.Groups.Select(group => group.Key + "=" + FuzzAssert.Format(group.Value)));
    }

    /// <summary>Checks that a match of a component is the one of the regular expression of the specification, and returns false if its match times out.</summary>
    private static bool CheckUrlPatternSpecificationRegularExpression(System.Text.RegularExpressions.Regex specificationRegularExpression, System.Text.RegularExpressions.Match actual, string input, string patternString, int groupCount)
    {
        System.Text.RegularExpressions.Match expected;
        try
        {
            expected = specificationRegularExpression.Match(input);
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            return false;
        }

        FuzzAssert.Equal(expected.Success, actual.Success, $"{FuzzAssert.Format(input)} does not match {FuzzAssert.Format(patternString)} as the regular expression of the specification does");
        if (!expected.Success)
            return true;

        for (var group = 1; group <= groupCount; group++)
        {
            var expectedGroup = expected.Groups[group];
            var actualGroup = actual.Groups[group];
            FuzzAssert.Equal(expectedGroup.Success ? expectedGroup.Value : null, actualGroup.Success ? actualGroup.Value : null, $"The group {group} of {FuzzAssert.Format(input)} differs from the one of the regular expression of the specification of {FuzzAssert.Format(patternString)}");
        }

        return true;
    }

    /// <summary>
    /// Loads a font file (OpenType, collection, WOFF, WOFF2) with the managed font reader, and reads the metrics, the
    /// names, the glyphs, the advances, the kerning and the variations of its faces.
    /// </summary>
    public static void Font(byte[] input)
    {
        if (FontFile.Load(input) is not { } file)
            return;

        foreach (var font in file.Faces)
        {
            _ = font.Metrics;
            _ = font.FullName;
            _ = font.GetName(OpenTypeFont.NameId.License);
            var settings = new List<FontVariationSetting>();
            foreach (var axis in font.Variations.Axes)
            {
                settings.Add(new FontVariationSetting(axis.Tag, axis.MaxValue));
            }

            var instance = font.Variations.CreateInstance(settings.ToArray());
            _ = font.GetMetrics(instance);
            var previous = (ushort)0;
            foreach (var c in "AVTo0x H\u00E9\u03B1\u0416\u4E00\U0001F600")
            {
                var glyph = font.GetGlyphId(c);
                _ = font.GetAdvanceWidth(glyph, instance);
                _ = font.GetLeftSideBearing(glyph);
                _ = font.GetAdvanceHeight(glyph);
                _ = font.GetTopSideBearing(glyph);
                _ = font.TryGetGlyphBounds(glyph, out _);
                _ = font.TryGetGlyphId(c, 0xFE00, out _);
                _ = font.GetKerning(previous, glyph, instance);
                _ = font.GetPairAdjustment(previous, glyph, OpenTypeTag.VerticalKerning);
                previous = glyph;
            }

            for (var glyph = 0; glyph < Math.Min(font.GlyphCount, 256); glyph++)
            {
                _ = font.GetAdvanceWidth((ushort)glyph, instance);
                _ = font.GetKerning((ushort)glyph, previous, instance);
            }

            // The shaper (GSUB, GPOS, GDEF) with the default and the Arabic shapers: a malformed layout table is reported as such
            Shape(font, "office AVAT\u0301a\u00E9 fi\u200D", UnicodeScript.Latin, isRightToLeft: false, isVertical: false, "tr", instance);
            Shape(font, "\u0644\u0627 \u0628\u0628\u064E\u200C\u0628", UnicodeScript.Arabic, isRightToLeft: true, isVertical: false, "ar", instance);
            Shape(font, "\u1820\u180B\u1821\u180E\u1822", UnicodeScript.Mongolian, isRightToLeft: false, isVertical: true, language: null, instance: null);
            Shape(font, "\u4E00\u3001", UnicodeScript.Han, isRightToLeft: false, isVertical: true, "ja", instance: null);

            static void Shape(OpenTypeFont font, string text, UnicodeScript script, bool isRightToLeft, bool isVertical, string? language, FontVariationInstance? instance)
            {
                try
                {
                    _ = font.Shape(text, script, isRightToLeft, isVertical, language, instance);
                }
                catch (Meziantou.Framework.Fonts.FontException)
                {
                    // The documented failure of a malformed font: the text shaping draws the characters without the layout tables
                }
            }
        }
    }

    /// <summary>
    /// Decodes bytes with TextDecoder: in one pass, and in stream mode over chunks, which returns the same text (or fails
    /// for the same input in fatal mode). The input is the label byte (an index in <see cref="TextDecoderLabels"/>, or a
    /// label read from the input up to a NUL byte), the option byte (fatal, ignoreBOM), the two lengths of the chunks
    /// (alternately), then the bytes to decode.
    /// </summary>
    [FuzzTarget("webplatform-text-decoder")]
    [FuzzSeedSource(nameof(GetTextDecoderSeeds))]
    [FuzzDictionary(nameof(TextDecoderTokens))]
    public static void TextDecoding(byte labelByte, byte options, ReadOnlySpan<byte> data)
    {
        var chunkLength1 = FuzzReader.ReadByte(ref data) % 8;
        var chunkLength2 = FuzzReader.ReadByte(ref data) % 8;
        if (chunkLength1 == 0 && chunkLength2 == 0)
        {
            chunkLength1 = 1;
        }

        var isKnownLabel = labelByte < TextDecoderLabels.Length;
        var (label, expectedEncoding) = isKnownLabel ? TextDecoderLabels[labelByte] : (System.Text.Encoding.Latin1.GetString(FuzzReader.ReadUntil(ref data, 0)), null);
        var decoderOptions = new TextDecoderOptions { Fatal = (options & 1) != 0, IgnoreBom = (options & 2) != 0 };
        TextDecoder decoder;
        try
        {
            decoder = new TextDecoder(label, decoderOptions);
        }
        catch (RangeErrorException)
        {
            FuzzAssert.False(expectedEncoding is not null, $"The label {FuzzAssert.Format(label)} is not supported");
            return;
        }

        if (isKnownLabel)
        {
            FuzzAssert.Equal(expectedEncoding, decoder.Encoding, $"The encoding of the label {FuzzAssert.Format(label)}");
        }

        FuzzAssert.Equal(decoderOptions.Fatal, decoder.Fatal, "The fatal flag");
        FuzzAssert.Equal(decoderOptions.IgnoreBom, decoder.IgnoreBom, "The ignoreBOM flag");

        var expected = Decode(decoder, data);

        // Stream mode: the decoder keeps its state (an incomplete sequence, the mode of ISO-2022-JP) between the chunks
        var streamDecoder = new TextDecoder(label, decoderOptions);
        var streamed = new System.Text.StringBuilder();
        var stream = new TextDecodeOptions { Stream = true };
        string? actual = null;
        var failed = false;
        try
        {
            var remaining = data;
            for (var i = 0; !remaining.IsEmpty; i++)
            {
                var length = Math.Min(remaining.Length, i % 2 == 0 ? chunkLength1 : chunkLength2);
                streamed.Append(streamDecoder.Decode(remaining[..length], stream));
                remaining = remaining[length..];
            }

            streamed.Append(streamDecoder.Decode());
            actual = streamed.ToString();
        }
        catch (TypeErrorException) when (decoder.Fatal)
        {
            // Invalid data in fatal mode
            failed = true;
        }

        FuzzAssert.Equal(expected, actual, $"The streamed decoding (chunks of {chunkLength1} and {chunkLength2} bytes) differs from the decoding in one pass ({decoder.Encoding})");

        if (failed)
        {
            // A decode() that throws resets the decoder (https://encoding.spec.whatwg.org/#dom-textdecoder-decode): decoding again
            // in stream mode does not continue where the error occurred, and fails again
            FuzzAssert.Equal(null, DecodeStreamed(streamDecoder, data), "The streamed decoding after an error in fatal mode");
        }

        // A decode without the stream option resets the state of a decoder that was used in stream mode
        FuzzAssert.Equal(expected, Decode(streamDecoder, data), "The decoding with a decoder that was used in stream mode");

        if (decoder.Fatal)
        {
            // The fatal mode fails exactly when the replacement mode reports an error (with U+FFFD)
            var replaced = new TextDecoder(label, new TextDecoderOptions { IgnoreBom = decoder.IgnoreBom }).Decode(data);
            if (expected is null)
            {
                FuzzAssert.True(replaced.Contains('\uFFFD', StringComparison.Ordinal), $"The decoding fails in fatal mode, but the replacement mode does not report an error: {FuzzAssert.Format(replaced)}");
            }
            else
            {
                FuzzAssert.Equal(expected, replaced, "The decoding in fatal mode differs from the decoding in replacement mode");
            }
        }

        if (expected is null)
            return;

        // The decoded text is made of scalar values: its UTF-8 encoding (TextEncoder) decodes to the same text
        for (var i = 0; i < expected.Length; i++)
        {
            if (char.IsHighSurrogate(expected[i]) && i + 1 < expected.Length && char.IsLowSurrogate(expected[i + 1]))
            {
                i++;
            }
            else
            {
                FuzzAssert.False(char.IsSurrogate(expected[i]), $"The decoded text contains a lone surrogate at {i}: {FuzzAssert.Format(expected)}");
            }
        }

        var encoder = new TextEncoder();
        var encoded = encoder.Encode(expected);
        FuzzAssert.Equal(expected, new TextDecoder("utf-8", new TextDecoderOptions { Fatal = true, IgnoreBom = true }).Decode(encoded), "The UTF-8 round trip of the decoded text");

        var destination = new byte[encoded.Length / 2];
        var result = encoder.EncodeInto(expected, destination);
        FuzzAssert.True(result.Written <= (ulong)destination.Length && result.Read <= (ulong)expected.Length, $"encodeInto reads {result.Read} units and writes {result.Written} bytes");
        FuzzAssert.True(destination.AsSpan(0, (int)result.Written).SequenceEqual(encoded.AsSpan(0, (int)result.Written)), "encodeInto writes a prefix of the result of encode");
        FuzzAssert.Equal(expected[..(int)result.Read], System.Text.Encoding.UTF8.GetString(encoded, 0, (int)result.Written), "encodeInto writes the encoding of the units it reads");

        static string? Decode(TextDecoder decoder, ReadOnlySpan<byte> data)
        {
            try
            {
                return decoder.Decode(data);
            }
            catch (TypeErrorException) when (decoder.Fatal)
            {
                return null;
            }
        }

        static string? DecodeStreamed(TextDecoder decoder, ReadOnlySpan<byte> data)
        {
            try
            {
                return decoder.Decode(data, new TextDecodeOptions { Stream = true }) + decoder.Decode();
            }
            catch (TypeErrorException) when (decoder.Fatal)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Stores the cookies of Set-Cookie headers (one per line, the first byte picks the URL in <see cref="CookieUrls"/>) and
    /// retrieves them: a cookie that is stored and not expired is returned for the URL when its path matches, and its domain has
    /// the registrable domain of the host of the URL.
    /// </summary>
    [FuzzTarget("webplatform-cookies")]
    [FuzzSeedSource(nameof(GetCookiesSeeds))]
    [FuzzDictionary(nameof(CookieTokens))]
    public static void Cookies(byte urlIndex, string text)
    {
        var url = FuzzReader.Pick(CookieUrls, urlIndex);
        var path = DomUrl.Parse(url)!.Pathname;
        var host = HostParser.Parse(DomUrl.Parse(url)!.Hostname);
        var clock = new FixedTimeProvider();
        var now = clock.GetUtcNow();
        var jar = new CookieJar(clock);
        foreach (var header in text.Split('\n').Take(64))
        {
            _ = jar.SetCookie(url, header);

            // Each cookie in a jar of its own too: the cookies of the shared jar replace each other
            var single = new CookieJar(clock);
            var stored = single.SetCookie(url, header);
            var cookies = single.GetCookies();
            FuzzAssert.True(cookies.Count <= (stored ? 1 : 0), $"The jar has {cookies.Count} cookies after the header {FuzzAssert.Format(header)} (stored: {stored})");
            if (cookies.Count == 0)
                continue;

            var cookie = cookies[0];
            FuzzAssert.True(cookie.Expires is null || (cookie.Expires > now && cookie.Expires <= now.AddDays(400)), $"The cookie of the header {FuzzAssert.Format(header)} expires at {cookie.Expires}");
            FuzzAssert.True(cookie.Path.StartsWith('/', StringComparison.Ordinal), $"The path of the cookie is {FuzzAssert.Format(cookie.Path)}");
            if (!cookie.HostOnly)
            {
                FuzzAssert.True(HasSameRegistrableDomain(host, HostParser.Parse(cookie.Domain)), $"The domain of the cookie of the header {FuzzAssert.Format(header)} is {FuzzAssert.Format(cookie.Domain)} for {url}");
            }

            var retrieved = single.GetCookies(url);
            if (PathMatches(path, cookie.Path))
            {
                FuzzAssert.True(retrieved.Count == 1 && IsSameCookie(cookie, retrieved[0]), $"The cookie of the header {FuzzAssert.Format(header)} is not returned for {url}");
            }
            else
            {
                FuzzAssert.Equal(0, retrieved.Count, $"The cookie of the header {FuzzAssert.Format(header)} (path {FuzzAssert.Format(cookie.Path)}) is returned for {url}");
            }
        }

        var all = jar.GetCookies();
        foreach (var other in CookieUrls)
        {
            foreach (var cookie in jar.GetCookies(other))
            {
                FuzzAssert.True(all.Any(item => IsSameCookie(item, cookie)), $"The cookie {FuzzAssert.Format(cookie.Name)} returned for {other} is not in the jar");
            }
        }

        static bool IsSameCookie(StoredCookie a, StoredCookie b) => a.Name == b.Name && a.Value == b.Value && a.Domain == b.Domain && a.Path == b.Path && a.HostOnly == b.HostOnly && a.Secure == b.Secure;

        static bool HasSameRegistrableDomain(UrlHost? host, UrlHost? domain)
            => host is { } a && domain is { } b && (a == b || (PublicSuffixList.GetRegistrableDomain(a) is { } registrableDomain && registrableDomain == PublicSuffixList.GetRegistrableDomain(b)));

        // https://httpwg.org/http-extensions/draft-ietf-httpbis-rfc6265bis.html#name-paths-and-path-match
        static bool PathMatches(string requestPath, string cookiePath)
            => requestPath == cookiePath || (requestPath.StartsWith(cookiePath, StringComparison.Ordinal) && (cookiePath.EndsWith('/', StringComparison.Ordinal) || requestPath[cookiePath.Length] == '/'));
    }

    /// <summary>A clock that does not move, so that the expiry of the cookies does not depend on the time of the run.</summary>
    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    /// <summary>
    /// The value of an url token without escape is its text without the whitespace around it, and a serialized string is parsed as
    /// the same string.
    /// </summary>
    private static void CssUrlsAndStrings(string input)
    {
        var source = CssTokenizer.Preprocess(input);
        foreach (var token in CssTokenizer.Tokenize(input))
        {
            var text = source.AsSpan(token.Start, token.End - token.Start);
            if (token.Type is not CssTokenType.Url || text.Contains('\\'))
                continue;

            text = text[(text.IndexOf('(') + 1)..];
            if (text.EndsWith(")", StringComparison.Ordinal))
            {
                text = text[..^1];
            }

            FuzzAssert.Equal(text.Trim(" \t\n").ToString(), token.Value, $"The value of an url token of {FuzzAssert.Format(input)}");
        }

        var serialized = Meziantou.Framework.WebPlatform.Css.Values.CssSerializer.SerializeString(input);
        if (CssTokenizer.Preprocess(serialized) == serialized) // (it replaces the lone surrogates)
        {
            var tokens = CssTokenizer.Tokenize(serialized);
            FuzzAssert.True(tokens.Count == 1 && tokens[0].Type is CssTokenType.String, $"The serialization of the string {FuzzAssert.Format(input)} is not a string");
            FuzzAssert.Equal(input.Replace('\0', '\uFFFD'), tokens[0].Value, $"The serialization of the string {FuzzAssert.Format(input)}");
        }
    }

    /// <summary>The value of a numeric token has the bits of double.Parse of its number (the tokenizer has a fast path for the short numbers).</summary>
    private static void CssNumbers(string input)
    {
        var source = CssTokenizer.Preprocess(input);
        foreach (var token in CssTokenizer.Tokenize(input))
        {
            if (token.Type is not (CssTokenType.Number or CssTokenType.Percentage or CssTokenType.Dimension))
                continue;

            var text = source.AsSpan(token.Start, token.End - token.Start);
            var length = 0;
            if (text[length] is '+' or '-')
            {
                length++;
            }

            length += CountDigits(text[length..]);
            if (length + 1 < text.Length && text[length] == '.' && char.IsAsciiDigit(text[length + 1]))
            {
                length += 1 + CountDigits(text[(length + 1)..]);
            }

            if (length + 1 < text.Length && text[length] is 'e' or 'E')
            {
                var exponent = length + (text[length + 1] is '+' or '-' ? 2 : 1);
                var digits = exponent < text.Length ? CountDigits(text[exponent..]) : 0;
                if (digits > 0)
                {
                    length = exponent + digits;
                }
            }

            var expected = double.Parse(text[..length], NumberStyles.Float, CultureInfo.InvariantCulture);
            FuzzAssert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(token.NumericValue), $"The value of the number {FuzzAssert.Format(text[..length].ToString())} is not the value of double.Parse");
        }

        static int CountDigits(ReadOnlySpan<char> text)
        {
            var index = text.IndexOfAnyExceptInRange('0', '9');
            return index < 0 ? text.Length : index;
        }
    }

    private static Document CreateDocument() => QueryDocument.Value.Implementation.CreateHtmlDocument("");
}
