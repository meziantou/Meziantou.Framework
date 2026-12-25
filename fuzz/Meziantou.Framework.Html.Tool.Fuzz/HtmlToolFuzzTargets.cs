using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Formatting;

namespace Meziantou.Framework.Html.Tool.Fuzz;

/// <summary>
/// A file that the tool writes is read with the same values: the texts, the doctype, the inlined scripts and style sheets. The
/// URLs only give access to the files of the root folder.
/// </summary>
public static class HtmlToolFuzzTargets
{
    private static readonly string[] Charsets = ["utf-8", "windows-1252", "iso-8859-16", "shift_jis", "iso-2022-jp", "gbk", "big5", "euc-kr", "x-user-defined"];

    private static readonly string[] MarkupTokens = ["<!DOCTYPE html>", "<!DOCTYPE html PUBLIC \"", "SYSTEM '", "<html>", "<head>", "<body>", "<!--", "-->", "<script>", "</script>", "<style>", "<textarea>", "<title>", "<pre>\n\n", "<tr>", "<td>", "<col>", "<template>", "<svg>", "<![CDATA[", "<plaintext>", "<meta charset=\"iso-8859-16\">", "<?xml version=\"1.0\" encoding=\"iso-8859-2\"?>", "<?xmlfoo encoding=\"iso-8859-2\"?>"];
    private static readonly string[] TextTokens = ["&", "<", ">", "\"", "\n", "&#", ";", "é", "日", "😀", "ș", "\u00A0", "\uFFFD"];
    private static readonly string[] ScriptTokens = ["</script>", "</SCRIPT", "<script>", "<!--", "-->", "\"", "日", "\n"];
    private static readonly string[] StyleTokens = ["</style>", "</STYLE", "\\", "\"", "'", "/*", "*/", "url(", ")", "{", "}", ":", ";", "content", "a", "日", "😀", "é", "\n", " "];
    private static readonly string[] UrlTokens = ["../", "..\\", "%2e%2e/", "%2F", "%5C", "%00", "//", "\\\\", "/", "?", "#", "?v=1", "&v=2", "a.txt", "secret.txt", "sub", ":", "https:", "C:", "~1", "\t", " "];

    private static readonly LocalFileResolver Resolver = CreateResolver(out RootDirectory);
    private static readonly FullPath RootDirectory;

    private static LocalFileResolver CreateResolver(out FullPath rootDirectory)
    {
        var directory = FullPath.FromPath(AppContext.BaseDirectory) / "html-tool-url";
        rootDirectory = directory / "root";
        var subDirectory = rootDirectory / "sub";
        Directory.CreateDirectory(subDirectory);
        foreach (var file in new[] { directory / "secret.txt", rootDirectory / "a.txt", subDirectory / "a.txt" })
        {
            if (!File.Exists(file))
            {
                File.WriteAllText(file, "");
            }
        }

        return new LocalFileResolver(HtmlFile.Parse([]), subDirectory / "index.html", rootDirectory);
    }

    private static HtmlFile ParsePage(byte charset, string body) => HtmlFile.Parse(Encoding.ASCII.GetBytes($"<!DOCTYPE html><html><head><meta charset=\"{FuzzReader.Pick(Charsets, charset)}\"></head><body>{body}</body></html>"));

    private static Element GetElement(HtmlFile file, string name)
    {
        var elements = ((Document)file.Root).GetElementsByTagName(name);
        FuzzAssert.Equal(1u, elements.Length, $"The number of {name} elements is not valid");
        return elements[0];
    }

    /// <summary>The text as the parser reads it: the line breaks are normalized, and an unpaired surrogate is not a character.</summary>
    private static string Normalize(string text)
    {
        return string.Concat<Rune>(text.EnumerateRunes()).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    [FuzzTarget("html-tool-file")]
    [FuzzSeedSource(nameof(GetFileSeeds))]
    [FuzzDictionary(nameof(MarkupTokens))]
    internal static void RoundTrip(ReadOnlySpan<byte> bytes)
    {
        HtmlFile file;
        byte[] output;
        try
        {
            file = HtmlFile.Parse(bytes);
            output = file.ToBytes();
        }
        catch (HtmlToolException)
        {
            return;
        }

        // Checked before the encodings are compared, as a new declaration can change the encoding of the file
        FuzzAssert.Equal(HasXmlDeclaration(bytes), HasXmlDeclaration(output), "The XML declaration changed");

        // An element that is not closed, such as a script in an SVG, can hide the encoding declaration of the source. Once the element
        // is closed, the declaration is visible.
        HtmlFile result;
        try
        {
            result = HtmlFile.Parse(output);
        }
        catch (HtmlToolException)
        {
            return;
        }

        if (result.Encoding.Name != file.Encoding.Name)
            return;

        // In SVG and MathML, a html tag is an element as any other: a style element that is not closed hides it in the source only
        var text = file.Encoding.Decode(bytes);
        var hasForeignElement = text.Contains("<svg", StringComparison.OrdinalIgnoreCase) || text.Contains("<math", StringComparison.OrdinalIgnoreCase);
        FuzzAssert.True(file.Root is not Document || result.Root is Document, "A document stays a document");
        FuzzAssert.True(file.Root is Document || result.Root is not Document || hasForeignElement, "A fragment stays a fragment");
        FuzzAssert.False(file.Root is Document { CompatMode: "CSS1Compat" } && result.Root is Document { CompatMode: "BackCompat" }, "The page is now in quirks mode");
        if (file.Root is Document { Doctype: { } expected })
        {
            var actual = ((Document)result.Root).Doctype;
            FuzzAssert.Equal((expected.Name, expected.PublicId, expected.SystemId), (actual?.Name, actual?.PublicId, actual?.SystemId), "The doctype changed");
        }

        // The parser ignores a declaration without its end
        bool HasXmlDeclaration(ReadOnlySpan<byte> bytes) => file.Encoding.Decode(bytes) is var content && content.StartsWith("<?xml", StringComparison.Ordinal) && content.Contains('>', StringComparison.Ordinal);
    }

    [FuzzTarget("html-tool-document-markup")]
    [FuzzSeedSource(nameof(GetMarkupSeeds))]
    [FuzzDictionary(nameof(MarkupTokens))]
    internal static void DocumentMarkup(string text)
    {
        var hasMarkup = HtmlFile.HasDocumentMarkup(text, out _);
        var hasTag = new[] { "<!doctype", "<html", "<head", "<body" }.Any(tag => text.Contains(tag, StringComparison.OrdinalIgnoreCase));
        FuzzAssert.True(hasTag || !hasMarkup, "A fragment is read as a document");
        FuzzAssert.False(HtmlFile.HasDocumentMarkup("<!--" + text.Replace("-", "", StringComparison.Ordinal).TrimStart('>') + "-->", out _), "The markup of a comment is read");
        FuzzAssert.True(hasTag is false || HtmlFile.HasDocumentMarkup("<body>" + text, out _), "The first tag is ignored");
    }

    /// <summary>The input is the encoding of the page, then the text of the elements and of the attribute.</summary>
    [FuzzTarget("html-tool-text")]
    [FuzzSeedSource(nameof(GetTextSeeds))]
    [FuzzDictionary(nameof(TextTokens))]
    internal static void Text(byte charset, string text)
    {
        // The parser removes U+0000, and a character reference cannot represent the C1 control characters
        text = string.Concat(Normalize(text).Where(c => c is not ('\0' or (>= '\u0080' and <= '\u009F'))));
        var file = ParsePage(charset, "<p title=\"\"></p><pre></pre><textarea></textarea>");
        GetElement(file, "p").SetAttribute("title", text);
        foreach (var name in new[] { "p", "pre", "textarea" })
        {
            GetElement(file, name).TextContent = text;
        }

        var result = HtmlFile.Parse(file.ToBytes());
        FuzzAssert.Equal(text, GetElement(result, "p").GetAttribute("title"), "The attribute changed");
        foreach (var name in new[] { "p", "pre", "textarea" })
        {
            FuzzAssert.Equal(text, GetElement(result, name).TextContent, $"The text of the {name} element changed");
        }
    }

    /// <summary>The input is the encoding of the page, the attributes of the element, then the script.</summary>
    [FuzzTarget("html-tool-inline-script")]
    [FuzzSeedSource(nameof(GetScriptSeeds))]
    [FuzzDictionary(nameof(ScriptTokens))]
    internal static void InlineScript(byte charset, byte options, string script)
    {
        var attributes = ((options & 1) is 0 ? "" : " defer") + ((options & 2) is 0 ? "" : " type=module");
        var file = ParsePage(charset, $"<script src=\"a.js\"{attributes}></script><p>end</p>");
        script = Normalize(script).Replace("\0", "", StringComparison.Ordinal);
        var content = Encoding.UTF8.GetBytes(script);
        ResourceInliner.Inline(GetElement(file, "script").GetAttributeNode("src")!, "a.js", content, "", file.Encoding);

        var result = HtmlFile.Parse(file.ToBytes());
        FuzzAssert.Equal("end", GetElement(result, "p").TextContent, "The script ends after its element");
        var element = GetElement(result, "script");
        if (element.GetAttribute("src") is { } url)
        {
            FuzzAssert.Equal("data:text/javascript;charset=utf-8;base64," + Convert.ToBase64String(content), url, "The content of the data URL is not valid");
            FuzzAssert.Equal("", element.TextContent, "The script has a source and a text");
        }
        else
        {
            FuzzAssert.False(options % 4 is 1, "The script is not deferred anymore");
            FuzzAssert.Equal(script.TrimStart('\uFEFF'), element.TextContent!.TrimStart('\uFEFF'), "The script changed");
        }
    }

    /// <summary>The input is the encoding of the page, then the style sheet.</summary>
    [FuzzTarget("html-tool-inline-style")]
    [FuzzSeedSource(nameof(GetStyleSeeds))]
    [FuzzDictionary(nameof(StyleTokens))]
    internal static void InlineStyle(byte charset, string css)
    {
        var file = ParsePage(charset, "<link href=\"a.css\"><p>end</p>");
        // ISO-2022-JP cannot represent U+000E, U+000F and U+001B. They are not valid outside of the strings, where their escape is an identifier.
        css = string.Concat(Normalize(css).Where(c => c is not ('\0' or '\u000E' or '\u000F' or '\u001B' or '\uFEFF')));
        ResourceInliner.Inline(GetElement(file, "link").GetAttributeNode("href")!, "a.css", Encoding.UTF8.GetBytes(css), "", file.Encoding);

        var result = HtmlFile.Parse(file.ToBytes());
        FuzzAssert.Equal("end", GetElement(result, "p").TextContent, "The style sheet ends after its element");

        // The escapes are not equivalent in a custom property, which keeps its text, and outside of the strings for the end tag
        if (css.Contains("--", StringComparison.Ordinal) || css.Contains("</style", StringComparison.OrdinalIgnoreCase))
            return;

        FuzzAssert.Equal(Format(css), Format(GetElement(result, "style").TextContent!), "The style sheet changed");

        // The formatter keeps the text of some values, such as the ones that contain attr(): an escape and its character are the same

        static string Format(string css)
        {
            var styleSheet = new Meziantou.Framework.WebPlatform.Css.Om.CssStyleSheet();
            styleSheet.ReplaceSync(css);
            return Regex.Replace(new CssMinifyFormatter().Format(styleSheet), @"\\(?:(?<code>[0-9a-fA-F]{1,6})[ \t\n\f\r]?|(?<char>.))", Unescape, RegexOptions.ExplicitCapture | RegexOptions.Singleline | RegexOptions.NonBacktracking);
        }
    }

    private static string Unescape(Match match)
    {
        if (!match.Groups["code"].Success)
            return match.Groups["char"].Value;

        var value = int.Parse(match.Groups["code"].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return value is not 0 && Rune.TryCreate(value, out var rune) ? rune.ToString() : "\uFFFD";
    }

    [FuzzTarget("html-tool-url")]
    [FuzzSeedSource(nameof(GetUrlSeeds))]
    [FuzzDictionary(nameof(UrlTokens))]
    internal static void Url(string text)
    {
        var url = ResourceUrl.Parse(text);
        FuzzAssert.Equal(text.Trim([' ', '\t', '\n', '\f', '\r']), url.ToString(), "The URL changed");

        var versioned = url.WithVersion("abcdef");
        FuzzAssert.Equal((url.Path, url.Fragment), (versioned.Path, versioned.Fragment), "The version changes another part of the URL");
        FuzzAssert.Equal(versioned, versioned.WithVersion("abcdef"), "The version is added twice");
        FuzzAssert.True(versioned.Query[1..].Split('&').Contains("v=abcdef", StringComparer.Ordinal), "The version is not a parameter");

        var result = Resolver.TryGetFile(url.Path, out var path);
        FuzzAssert.True(result is not LocalFileResult.Found || path.IsChildOf(RootDirectory), $"A file outside of the root folder is found: {path}");
        FuzzAssert.True(result is not LocalFileResult.OutsideRootDirectory || !path.IsChildOf(RootDirectory), $"A file of the root folder is ignored: {path}");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds(int prefixLength, string[] texts)
    {
        for (var i = 0; i < texts.Length; i++)
        {
            for (byte charset = 0; charset < (prefixLength > 0 ? Charsets.Length : 1); charset++)
            {
                var prefix = new byte[prefixLength];
                if (prefixLength > 0)
                {
                    prefix[0] = charset;
                }

                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"{i}-{charset}"), prefix, texts[i]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFileSeeds() => GetMarkupSeeds();

    private static IEnumerable<(string Name, byte[] Data)> GetMarkupSeeds() => GetSeeds(0,
    [
        "", "<tr class=\"row\"><td>{{name}}</td></tr>", "<td>a</td><td>b</td>", "<col><col>", "<caption>a</caption>", "<!-- in <body> --><div class=\"x\">a</div>",
        "<script>var a = \"<html><head>\";</script>", "<textarea><body></textarea>x", "<div title=\"<body>\">a</div>", "<svg><style/></svg><body>a</body>", "a<col>b", "<!--?xml version=\"1.0\" encoding=\"iso-8859-2\"?--><p>a</p>", "<pre>\n\n\n\nx</pre>", "<script><!-- <script></script> <body> --></script>",
        "<!DOCTYPE HTML PUBLIC \"-//W3C//DTD HTML 4.01 Transitional//EN\"><title>t</title>", "<!DOCTYPE HTML PUBLIC \"-//W3C//DTD HTML 4.01 Transitional//EN\" \"\"><title>t</title>", "<!DOCTYPE html SYSTEM 'a\"b'>",
        "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0 Strict//EN\" \"http://www.w3.org/TR/xhtml1/DTD/xhtml1-strict.dtd\"><html><head></head><body></body></html>",
        "<?xml version=\"1.0\" encoding=\"iso-8859-2\"?><!DOCTYPE html><html><head></head><body><p>a</p></body></html>", "<meta charset=\"iso-8859-16\"><p>&#26085;</p>", "<meta charset=\"iso-2022-kr\"><p>a</p>",
        "\0<?xmlfoo encoding=\"iso-8859-2\"?><p>é</p>", " <?xmlfoo encoding=\"iso-8859-2\"?><!DOCTYPE html><p>é</p>", "<?xmlfoo encoding=\"iso-8859-2\"?><p>a</p>",
    ]);

    private static IEnumerable<(string Name, byte[] Data)> GetTextSeeds() => GetSeeds(1, ["", "日本 é😀&", "\n\nx", "&#26085;", "<b title=\"a\">\u00A0</b>", "ȘșȚț", "\u000E\u001B", "\uFFFD"]);

    private static IEnumerable<(string Name, byte[] Data)> GetScriptSeeds() =>
    [
        .. GetSeeds(2, ["document.write(\"<script>alert(1)</script>\"); var ok = 1;", "a = '</SCRIPT'", "a = '<!-- <script>'", "a = '<!--'", "a = '<script> <!--'", "a = '日'"]),
        FuzzSeed.FromText("defer", [0, 1], "a"),
        FuzzSeed.FromText("module", [0, 2], "a"),
        FuzzSeed.FromText("module-defer", [0, 3], "a"),
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetStyleSeeds() => GetSeeds(1,
    [
        "a::after { content: \"</style>\" } /* </STYLE */", "a::after { content: \"日😀\\é\\日\\\\日\" }", ".日本, #é { color: red }", "a { background: url(日.png) }", "a { font-family: 日 }",
    ]);

    private static IEnumerable<(string Name, byte[] Data)> GetUrlSeeds() => GetSeeds(0,
    [
        "a.txt", "../a.txt", "/a.txt", "\\a.txt", "/sub/a.txt", "../../secret.txt", "..\\..\\secret.txt", "%2e%2e/%2e%2e/secret.txt", "..%2F..%2Fsecret.txt", "..%5C..%5Csecret.txt", ".\t./../secret.txt", "/../secret.txt",
        "a%00.txt", "a.txt/", "a.txt?", "a.txt?#a?b", "a.txt?a=1&v=2&b=3#c", "a.txt?v=2&b=3", "a.txt?a=1", "https://example.com/a.txt", "https:a.txt", "#a.txt", "?a.txt", " a.txt ",
    ]);
}
