namespace Meziantou.Framework.Html.Tool.Tests;

public class HtmlToolTests(ITestOutputHelper testOutputHelper)
{
    private static async Task ContentEquals(FullPath path, string expectedContent)
    {
        var content = await File.ReadAllTextAsync(path);
        Assert.Equal(expectedContent, content);
    }

    // The examples of the documentation: the tool updates Examples/<name>/index.html, which must match index.expected.html
    [Theory]
    [InlineData("ReplaceValue", new[] { "replace-value", "--xpath", "//meta[@name='version']/@content | //span[@id='version']", "--new-value", "1.2.0" })]
    [InlineData("AppendVersion", new[] { "append-version" })]
    [InlineData("InlineResources", new[] { "inline-resources", "--resource-patterns", "*.css" })]
    public async Task DocumentationExample(string name, string[] args)
    {
        var examplePath = FullPath.FromPath(AppContext.BaseDirectory) / "Examples" / name;
        await using var temp = TemporaryDirectory.Create();
        foreach (var file in Directory.EnumerateFiles(examplePath, "*", SearchOption.AllDirectories))
        {
            var destination = temp.FullPath / FullPath.FromPath(file).MakePathRelativeTo(examplePath);
            destination.CreateParentDirectory();
            File.Copy(file, destination);
        }

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl([.. args, "--single-file", temp.GetFullPath("index.html")], console.ConfigureConsole);

        Assert.Equal(0, result);
        await ContentEquals(temp.GetFullPath("index.html"), await File.ReadAllTextAsync(examplePath / "index.expected.html", XunitCancellationToken));
    }

    [Fact]
    public async Task AppendVersion_SingleFile()
    {
        await using var temp = TemporaryDirectory.Create();
        var htmlPath = await temp.CreateTextFileAsync("test.html", "<link href='sample.css' />", XunitCancellationToken);
        await temp.CreateTextFileAsync("sample.css", "html { }", XunitCancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["append-version", "--single-file=" + htmlPath], console.ConfigureConsole);
        Assert.Equal(0, result);
        await ContentEquals(htmlPath, "<link href=\"sample.css?v=77a968\">");
    }

    [Fact]
    public async Task AppendVersion_Globbing()
    {
        await using var temp = TemporaryDirectory.Create();
        var htmlPath = await temp.CreateTextFileAsync("test.html", "<link href='sample.css' />", XunitCancellationToken);
        await temp.CreateTextFileAsync("sample.css", "html { }", XunitCancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["append-version", "--file-pattern=**/*.html", "--root-directory=" + temp.FullPath], console.ConfigureConsole);
        Assert.Equal(0, result);
        await ContentEquals(htmlPath, "<link href=\"sample.css?v=77a968\">");
    }

    [Fact]
    public async Task ReplaceValue_Globbing()
    {
        await using var temp = TemporaryDirectory.Create();
        var htmlPath = await temp.CreateTextFileAsync("test.html", "<head><link href='sample.css' /></head>", XunitCancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["replace-value", "--file-pattern=**/*.html", "--root-directory=" + temp.FullPath, "--xpath=//head/link/@href", "--new-value=test"], console.ConfigureConsole);
        Assert.Equal(0, result);
        await ContentEquals(htmlPath, "<html><head><link href=\"test\"></head><body></body></html>");
    }

    [Fact]
    public async Task ReplaceValue_SingleFile()
    {
        await using var temp = TemporaryDirectory.Create();
        var htmlPath = await temp.CreateTextFileAsync("test.html", "<head><link href='sample.css' /></head>", XunitCancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["replace-value", "--single-file=" + htmlPath, "--xpath=//head/link/@href", "--new-value=test"], console.ConfigureConsole);
        Assert.Equal(0, result);
        await ContentEquals(htmlPath, "<html><head><link href=\"test\"></head><body></body></html>");
    }

    [Fact]
    public async Task AppendVersion_FullDocument()
    {
        await using var temp = TemporaryDirectory.Create();
        var htmlPath = await temp.CreateTextFileAsync("test.html", "<!DOCTYPE html>\n<html lang='en'><head><link href='sample.css'></head><body><p>test</p></body></html>\n", XunitCancellationToken);
        await temp.CreateTextFileAsync("sample.css", "html { }", XunitCancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["append-version", "--single-file=" + htmlPath], console.ConfigureConsole);
        Assert.Equal(0, result);
        await ContentEquals(htmlPath, "<!DOCTYPE html><html lang=\"en\"><head><link href=\"sample.css?v=77a968\"></head><body><p>test</p>\n</body></html>");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplaceValue_PreserveUtf8ByteOrderMark(bool byteOrderMark)
    {
        await using var temp = TemporaryDirectory.Create();
        var encoding = new UTF8Encoding(byteOrderMark);
        var htmlPath = temp.GetFullPath("test.html");
        await File.WriteAllTextAsync(htmlPath, "<span>café</span>", encoding, XunitCancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["replace-value", "--single-file=" + htmlPath, "--xpath=//span/text()", "--new-value=thé"], console.ConfigureConsole);
        Assert.Equal(0, result);
        Assert.Equal([.. encoding.GetPreamble(), .. encoding.GetBytes("<span>thé</span>")], await File.ReadAllBytesAsync(htmlPath, XunitCancellationToken));
    }

    [Fact]
    public async Task ReplaceValue_SingleFile_TextElement()
    {
        await using var temp = TemporaryDirectory.Create();
        var htmlPath = await temp.CreateTextFileAsync("test.html", "<span>test</span>", XunitCancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["replace-value", "--single-file=" + htmlPath, "--xpath=//span/text()", "--new-value=replaced"], console.ConfigureConsole);
        Assert.Equal(0, result);
        await ContentEquals(htmlPath, "<span>replaced</span>");
    }

    [Fact]
    public async Task InlineResources()
    {
        await using var temp = TemporaryDirectory.Create();
        var htmlPath = await temp.CreateTextFileAsync("test.html", """
            <link href="style.css" />
            <script src="script.js"></script>
            <img src="img.png" />
            <img src="img.jpg" />
            """, XunitCancellationToken);

        await temp.CreateTextFileAsync("style.css", "a", XunitCancellationToken);
        await temp.CreateTextFileAsync("script.js", "b", XunitCancellationToken);
        await temp.CreateTextFileAsync("img.png", "c", XunitCancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["inline-resources", "--single-file=" + htmlPath, "--resource-patterns=.(png|js|css)$"], console.ConfigureConsole);
        Assert.Equal(0, result);
        await ContentEquals(htmlPath, """
            <style>a</style>
            <script>b</script>
            <img src="data:image/png;base64,Yw==">
            <img src="img.jpg">
            """);
    }

    private async Task<(int ExitCode, string Output, string Error)> Run(params string[] args)
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(args, console.ConfigureConsole);
        return (exitCode, console.Output, console.Error);
    }

    private async Task<string> ReplaceValue(TemporaryDirectory temp, string content, string xpath, string newValue)
    {
        var htmlPath = await temp.CreateTextFileAsync("test.html", content, XunitCancellationToken);
        Assert.Equal(0, (await Run("replace-value", "--single-file", htmlPath, "--xpath", xpath, "--new-value", newValue)).ExitCode);
        return await File.ReadAllTextAsync(htmlPath, XunitCancellationToken);
    }

    // Updates a page that references files, with the two commands that read them
    private async Task<(string AppendVersion, string InlineResources, string Error)> UpdateResources(TemporaryDirectory temp, string path, string content, params string[] args)
    {
        var htmlPath = await temp.CreateTextFileAsync(path, content, XunitCancellationToken);
        var appendVersion = await Run(["append-version", "--single-file", htmlPath, .. args]);
        Assert.Equal(0, appendVersion.ExitCode);
        var appendVersionContent = await File.ReadAllTextAsync(htmlPath, XunitCancellationToken);

        await File.WriteAllTextAsync(htmlPath, content, XunitCancellationToken);
        var inlineResources = await Run(["inline-resources", "--single-file", htmlPath, "--resource-patterns", "*", .. args]);
        Assert.Equal(0, inlineResources.ExitCode);
        Assert.Equal(appendVersion.Error, inlineResources.Error);
        return (appendVersionContent, await File.ReadAllTextAsync(htmlPath, XunitCancellationToken), appendVersion.Error);
    }

    [Theory]
    [InlineData("<tr class=\"row\"><td>{{name}}</td></tr>")]
    [InlineData("<td>a</td><td>b</td>")]
    [InlineData("<th>a</th>\n<td>b</td>")]
    [InlineData("<tbody><tr><td>a</td></tr></tbody>")]
    [InlineData("<thead><tr><th>a</th></tr></thead><tfoot></tfoot>")]
    [InlineData("<caption>a</caption>")]
    [InlineData("<col class=\"a\"><col>")]
    [InlineData("<colgroup><col></colgroup>")]
    [InlineData("<!-- row -->\n<tr>\n  <td>a</td>\n</tr>\n<tr></tr>\n")]
    [InlineData("{{#each}}<tr><td>a</td></tr>{{/each}}")]
    [InlineData("<div>a</div><p>b</p>c")]
    [InlineData("<li>a</li><li>b</li>")]
    [InlineData("<option>a</option>")]
    [InlineData("<table><tbody><tr><td>a</td></tr></tbody></table>")]
    [InlineData("<script>a < b</script><style>a > b</style>")]
    [InlineData("<svg viewBox=\"0 0 1 1\"><path d=\"M0 0\"></path></svg>")]
    [InlineData("<template><td>a</td></template>")]
    [InlineData("<!-- in <body> --><div class=\"x\">a</div>")]
    [InlineData("<script>var a = \"<html><head>\";</script>")]
    [InlineData("<textarea>&lt;body&gt;</textarea>x")]
    [InlineData("<div title=\"&lt;body&gt;\">a</div>")]
    public async Task Fragment_IsPreserved(string content)
    {
        await using var temp = TemporaryDirectory.Create();
        content += "<!--value-->";
        Assert.Equal(content.Replace("<!--value-->", "<!--new-->", StringComparison.Ordinal), await ReplaceValue(temp, content, "//comment()[. = 'value']", "new"));
    }

    [Theory]
    [InlineData("<textarea><body></textarea><i>a</i>", "<textarea>&lt;body&gt;</textarea><i>b</i>")]
    [InlineData("<div title=\"<body>\">a</div><i>a</i>", "<div title=\"&lt;body&gt;\">a</div><i>b</i>")]
    [InlineData("<svg><style><body></style></svg><i>a</i>", "<svg><style></style></svg><i>b</i>")]
    [InlineData("<svg/><title/><body></title><i>a</i>", "<svg></svg><title>&lt;body&gt;</title><i>b</i>")]
    [InlineData("<script><!-- <script></script> <body> --></script><i>a</i>", "<script><!-- <script></script> <body> --></script><i>b</i>")]
    public async Task Fragment_DocumentTagInText(string content, string expected)
    {
        await using var temp = TemporaryDirectory.Create();
        Assert.Equal(expected, await ReplaceValue(temp, content, "//i", "b"));
    }

    [Theory]
    [InlineData("<body class=a>x", "<html><head></head><body class=\"b\">x</body></html>")]
    [InlineData("<!-- a --><HEAD class=a></HEAD>", "<!-- a --><html><head class=\"b\"></head><body></body></html>")]
    public async Task Document_MissingElementsAreAdded(string content, string expected)
    {
        await using var temp = TemporaryDirectory.Create();
        Assert.Equal(expected, await ReplaceValue(temp, content, "//@class", "b"));
    }

    [Theory]
    [InlineData("<!DOCTYPE HTML PUBLIC \"-//W3C//DTD HTML 4.01 Transitional//EN\">", "<!DOCTYPE html PUBLIC \"-//W3C//DTD HTML 4.01 Transitional//EN\">")]
    [InlineData("<!DOCTYPE HTML PUBLIC \"-//W3C//DTD HTML 4.01//EN\" \"http://www.w3.org/TR/html4/strict.dtd\">", "<!DOCTYPE html PUBLIC \"-//W3C//DTD HTML 4.01//EN\" \"http://www.w3.org/TR/html4/strict.dtd\">")]
    [InlineData("<!DOCTYPE html PUBLIC '-//W3C//DTD XHTML 1.0 Transitional//EN' 'http://www.w3.org/TR/xhtml1/DTD/xhtml1-transitional.dtd'>", "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0 Transitional//EN\" \"http://www.w3.org/TR/xhtml1/DTD/xhtml1-transitional.dtd\">")]
    [InlineData("<!DOCTYPE html PUBLIC \"-//W3C//DTD HTML 4.01 Transitional//EN\" \"\">", "<!DOCTYPE html PUBLIC \"-//W3C//DTD HTML 4.01 Transitional//EN\" \"\">")]
    [InlineData("<!DOCTYPE html SYSTEM ''>", "<!DOCTYPE html SYSTEM \"\">")]
    [InlineData("<!DOCTYPE html SYSTEM \"about:legacy-compat\">", "<!DOCTYPE html SYSTEM \"about:legacy-compat\">")]
    [InlineData("<!DOCTYPE html SYSTEM 'a\"b'>", "<!DOCTYPE html SYSTEM 'a\"b'>")]
    [InlineData("<!doctype html>", "<!DOCTYPE html>")]
    public async Task Doctype_IsPreserved(string doctype, string expected)
    {
        await using var temp = TemporaryDirectory.Create();
        Assert.Equal(expected + "<html><head><title>new</title></head><body></body></html>", await ReplaceValue(temp, doctype + "<title>t</title>", "//title", "new"));
    }

    [Theory]
    [InlineData("<pre>\n\n\n\nx</pre>")]
    [InlineData("<textarea>\n\nx</textarea>")]
    [InlineData("<listing>\n\nx</listing>")]
    [InlineData("<pre><b>\nx</b></pre>")]
    [InlineData("<div>\nx</div>")]
    public async Task FirstEmptyLines_ArePreserved(string content)
    {
        await using var temp = TemporaryDirectory.Create();
        Assert.Equal(content + "<i>1</i>", await ReplaceValue(temp, content + "<i>0</i>", "//i", "1"));
        Assert.Equal(content + "<i>1</i>", await ReplaceValue(temp, content + "<i>1</i>", "//i", "1"));
    }

    [Theory]
    [InlineData("<svg><style/></svg><body><i>a</i></body>", "<html><head></head><body><svg><style></style></svg><i>b</i></body></html>")]
    [InlineData("<svg><script/><title/><g></g></svg><body><i>a</i></body>", "<html><head></head><body><svg><script></script><title></title><g></g></svg><i>b</i></body></html>")]
    [InlineData("<math><style/></math><body><i>a</i></body>", "<html><head></head><body><math><style></style></math><i>b</i></body></html>")]
    public async Task Document_TagAfterSelfClosingForeignElement(string content, string expected)
    {
        await using var temp = TemporaryDirectory.Create();
        Assert.Equal(expected, await ReplaceValue(temp, content, "//i", "b"));
    }

    [Theory]
    [InlineData("{{#each}}\n<col style=\"{{width}}\">{{/each}}", "line 2, column")]
    [InlineData("<col style=\"\"><p>a</p>", "line 1, column")]
    public async Task Fragment_ContentAfterCol_Error(string content, string position)
    {
        await using var temp = TemporaryDirectory.Create();
        var htmlPath = await temp.CreateTextFileAsync("test.html", content, XunitCancellationToken);
        var (exitCode, output, error) = await Run("replace-value", "--single-file", htmlPath, "--xpath", "//col/@style", "--new-value", "a");

        Assert.NotEqual(0, exitCode);
        Assert.Equal("", output);
        Assert.Contains(position, error);
        await ContentEquals(htmlPath, content);

        // The file is not written, so nothing is removed
        Assert.Equal(content, await ReplaceValue(temp, content, "//nothing", "a"));
    }

    [Fact]
    public async Task ReplaceValue_NoMatch_FileIsNotWritten()
    {
        await using var temp = TemporaryDirectory.Create();
        Assert.Equal("<P class=a>x", await ReplaceValue(temp, "<P class=a>x", "//nothing", "x"));
    }

    [Fact]
    public async Task Encoding_CharacterReferences()
    {
        await using var temp = TemporaryDirectory.Create();
        var content = await ReplaceValue(temp, "<!DOCTYPE html><html><head><meta charset=\"windows-1252\"><title>x</title></head><body title=\"&#26085;&quot;\">&#26412;&lt;</body></html>", "//title", "日本 é😀&");

        // The file is in windows-1252, not in UTF-8
        Assert.Equal("<!DOCTYPE html><html><head><meta charset=\"windows-1252\"><title>&#26085;&#26412; \uFFFD&#128512;&amp;</title></head><body title=\"&#26085;&quot;\">&#26412;&lt;</body></html>", content);
        Assert.Contains((byte)0xE9, await File.ReadAllBytesAsync(temp.GetFullPath("test.html"), XunitCancellationToken));
    }

    [Theory]
    [InlineData("<script>a</script>", "//script")]
    [InlineData("<style>a</style>", "//style")]
    [InlineData("<!--a-->", "//comment()")]
    public async Task Encoding_RawText_Error(string element, string xpath)
    {
        await using var temp = TemporaryDirectory.Create();
        var content = "<!DOCTYPE html><meta charset=windows-1252>" + element;
        var htmlPath = await temp.CreateTextFileAsync("test.html", content, XunitCancellationToken);
        var (exitCode, output, error) = await Run("replace-value", "--single-file", htmlPath, "--xpath", xpath, "--new-value", "日");

        Assert.NotEqual(0, exitCode);
        Assert.Equal("", output);
        Assert.Contains("U+65E5", error);
        Assert.Contains("windows-1252", error);
        await ContentEquals(htmlPath, content);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<!DOCTYPE html>")]
    public async Task Encoding_NotSupportedByDotnet(string doctype)
    {
        await using var temp = TemporaryDirectory.Create();
        var htmlPath = temp.GetFullPath("test.html");
        await File.WriteAllBytesAsync(htmlPath, [.. Encoding.ASCII.GetBytes(doctype + "<meta charset=\"iso-8859-16\"><p>"), 0xAA, 0xBA, .. "</p><i>0</i>"u8], XunitCancellationToken);
        Assert.Equal(0, (await Run("replace-value", "--single-file", htmlPath, "--xpath", "//i", "--new-value", "ș")).ExitCode);

        ReadOnlySpan<byte> bytes = await File.ReadAllBytesAsync(htmlPath, XunitCancellationToken);
        Assert.True(bytes.IndexOf((ReadOnlySpan<byte>)[.. "<p>"u8, 0xAA, 0xBA, .. "</p><i>"u8, 0xBA, .. "</i>"u8]) >= 0);
    }

    [Fact]
    public async Task Encoding_SimilarCharacters_AreNotReplaced()
    {
        await using var temp = TemporaryDirectory.Create();
        Assert.Equal("<meta charset=\"shift_jis\"><p>&#165;&#8722;</p>", await ReplaceValue(temp, "<meta charset=\"shift_jis\"><p>a</p>", "//p", "\u00A5\u2212"));
    }

    [Fact]
    public async Task Encoding_XmlDeclaration()
    {
        await using var temp = TemporaryDirectory.Create();
        var htmlPath = temp.GetFullPath("test.html");
        await File.WriteAllBytesAsync(htmlPath, [.. "<?xml version=\"1.0\" encoding=\"iso-8859-2\"?><!DOCTYPE html><html><head></head><body><p>"u8, 0xB1, .. "</p><i>0</i></body></html>"u8], XunitCancellationToken);
        Assert.Equal(0, (await Run("replace-value", "--single-file", htmlPath, "--xpath", "//i", "--new-value", "ą")).ExitCode);
        Assert.Equal([.. "<?xml version=\"1.0\" encoding=\"iso-8859-2\"?><!DOCTYPE html><html><head></head><body><p>"u8, 0xB1, .. "</p><i>"u8, 0xB1, .. "</i></body></html>"u8], await File.ReadAllBytesAsync(htmlPath, XunitCancellationToken));
    }

    [Theory]
    [InlineData("<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><p>é</p><i>0</i>", "<?xml version=\"1.0\" encoding=\"iso-8859-1\"?><p>é</p><i>1</i>")]
    [InlineData("<?xml version=\"1.0\"?><tr><td>é</td></tr><!-- a --><i>0</i>", "<?xml version=\"1.0\"?><tr><td>é</td></tr><!-- a --><i>1</i>")]
    [InlineData("<!--?xml version=\"1.0\" encoding=\"iso-8859-1\"?--><!DOCTYPE html><html><head></head><body><p>é</p><i>0</i></body></html>", "<!--?xml version=\"1.0\" encoding=\"iso-8859-1\"?--><!DOCTYPE html><html><head></head><body><p>é</p><i>1</i></body></html>")]
    [InlineData("<!--?xml version=\"1.0\" encoding=\"iso-8859-1\"?--><p>é</p><i>0</i>", "<!--?xml version=\"1.0\" encoding=\"iso-8859-1\"?--><p>é</p><i>1</i>")]
    [InlineData("<p>é</p><?xml version=\"1.0\"?><i>0</i>", "<p>é</p><!--?xml version=\"1.0\"?--><i>1</i>")]
    public async Task Encoding_XmlDeclaration_OnlyTheOneOfTheFile(string content, string expected)
    {
        await using var temp = TemporaryDirectory.Create();
        var htmlPath = temp.GetFullPath("test.html");
        var encoding = content.StartsWith("<?xml version=\"1.0\" encoding", StringComparison.Ordinal) ? Encoding.Latin1 : Encoding.UTF8;
        await File.WriteAllBytesAsync(htmlPath, encoding.GetBytes(content), XunitCancellationToken);
        Assert.Equal(0, (await Run("replace-value", "--single-file", htmlPath, "--xpath", "//i", "--new-value", "1")).ExitCode);
        Assert.Equal(expected, encoding.GetString(await File.ReadAllBytesAsync(htmlPath, XunitCancellationToken)));
    }

    [Theory]
    [InlineData("\0<?xmlfoo encoding=\"iso-8859-2\"?><p>é</p><i>0</i>", "\n<?xmlfoo encoding=\"iso-8859-2\"?><p>é</p><i>1</i>")]
    [InlineData("</b><?xmlfoo?><p>é</p><i>0</i>", "\n<?xmlfoo ?><p>é</p><i>1</i>")]
    [InlineData("\n<?xmlfoo encoding=\"iso-8859-2\"?><p>é</p><i>0</i>", "\n<?xmlfoo encoding=\"iso-8859-2\"?><p>é</p><i>1</i>")]
    [InlineData(" <?xmlfoo encoding=\"iso-8859-2\"?><!DOCTYPE html><html><head></head><body><p>é</p><i>0</i></body></html>", "\n<?xmlfoo encoding=\"iso-8859-2\"?><!DOCTYPE html><html><head></head><body><p>é</p><i>1</i></body></html>")]
    [InlineData("<?xmlfoo encoding=\"utf-8\"?><p>é</p><i>0</i>", "<?xmlfoo encoding=\"utf-8\"?><p>é</p><i>1</i>")]
    [InlineData("\0<?foo?><p>é</p><i>0</i>", "<?foo ?><p>é</p><i>1</i>")]
    public async Task Encoding_ProcessingInstruction_DoesNotBecomeTheXmlDeclaration(string content, string expected)
    {
        await using var temp = TemporaryDirectory.Create();
        Assert.Equal(expected, await ReplaceValue(temp, content, "//i", "1"));
    }

    [Fact]
    public async Task Encoding_NotSupported_Error()
    {
        await using var temp = TemporaryDirectory.Create();
        var content = "<meta charset=\"iso-2022-kr\"><p>a</p>";
        var htmlPath = await temp.CreateTextFileAsync("test.html", content, XunitCancellationToken);
        var (exitCode, _, error) = await Run("replace-value", "--single-file", htmlPath, "--xpath", "//p", "--new-value", "b");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("encoding", error);
        await ContentEquals(htmlPath, content);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Encoding_Utf16(bool bigEndian)
    {
        await using var temp = TemporaryDirectory.Create();
        var encoding = new UnicodeEncoding(bigEndian, byteOrderMark: true);
        var htmlPath = temp.GetFullPath("test.html");
        await File.WriteAllTextAsync(htmlPath, "<p>a</p>", encoding, XunitCancellationToken);
        Assert.Equal(0, (await Run("replace-value", "--single-file", htmlPath, "--xpath", "//p", "--new-value", "日")).ExitCode);
        Assert.Equal([.. encoding.GetPreamble(), .. encoding.GetBytes("<p>日</p>")], await File.ReadAllBytesAsync(htmlPath, XunitCancellationToken));
    }

    [Theory]
    [InlineData("--single-file", "missing.html", "--xpath", "//a")]
    [InlineData("--file-pattern", "*.html", "--root-directory", "missing", "--xpath", "//a")]
    [InlineData("--file-pattern", "[", "--xpath", "//a")]
    [InlineData("--file-pattern", "*.html", "--xpath", "//[")]
    [InlineData("--file-pattern", "*.html", "--xpath", "count(//title)")]
    [InlineData("--file-pattern", "*.html", "--xpath", "//unknown:a")]
    [InlineData("--file-pattern", "*.html", "--xpath", "unknown()")]
    public async Task InvalidOption_Error(params string[] args)
    {
        await using var temp = TemporaryDirectory.Create();
        var (exitCode, output, error) = await Run(["replace-value", "--new-value", "a", .. args.Select(arg => arg.StartsWith("missing", StringComparison.Ordinal) ? temp.GetFullPath(arg) : arg)]);

        Assert.NotEqual(0, exitCode);
        Assert.Equal("", output);
        Assert.Single(error.Trim().Split('\n'));
        Assert.DoesNotContain("exception", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InvalidOption_NoFileIsUpdated()
    {
        await using var temp = TemporaryDirectory.Create();
        var htmlPath = await temp.CreateTextFileAsync("test.html", "<p>a</p>", XunitCancellationToken);
        Assert.NotEqual(0, (await Run("replace-value", "--single-file", htmlPath, "--file-pattern", "[", "--xpath", "//p", "--new-value", "b")).ExitCode);
        await ContentEquals(htmlPath, "<p>a</p>");
    }

    [Fact]
    public async Task FilePattern_ErrorOnAFile_OtherFilesAreUpdated()
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("1.html", "<p>a</p>", XunitCancellationToken);
        await temp.CreateTextFileAsync("2.html", "<meta charset=\"iso-2022-kr\"><p>a</p>", XunitCancellationToken);
        await temp.CreateTextFileAsync("3.html", "<p>a</p>", XunitCancellationToken);
        var (exitCode, _, error) = await Run("replace-value", "--file-pattern", "*.html", "--root-directory", temp.FullPath, "--xpath", "//p", "--new-value", "b");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("2.html", error);
        await ContentEquals(temp.GetFullPath("1.html"), "<p>b</p>");
        await ContentEquals(temp.GetFullPath("2.html"), "<meta charset=\"iso-2022-kr\"><p>a</p>");
        await ContentEquals(temp.GetFullPath("3.html"), "<p>b</p>");
    }

    [Fact]
    public async Task Resources_OutsideRootDirectory_AreIgnored()
    {
        await using var temp = TemporaryDirectory.Create();
        var secretPath = await temp.CreateTextFileAsync("secret.txt", "secret", XunitCancellationToken);
        await temp.CreateTextFileAsync("site-other/a.txt", "secret", XunitCancellationToken);
        string[] urls =
        [
            "../secret.txt", "..\\secret.txt", "%2e%2e/secret.txt", "..%2Fsecret.txt", "..%5Csecret.txt", "x/../../secret.txt", "../site-other/a.txt", ".\t./secret.txt",
            secretPath.Value, secretPath.Value.Replace('\\', '/'), Uri.EscapeDataString(secretPath), new Uri(secretPath).AbsoluteUri, "/../secret.txt",
        ];

        var content = string.Join('\n', urls.Select(url => $"<img src=\"{url}\">"));
        var result = await UpdateResources(temp, "site/index.html", content);
        Assert.Equal(content, result.AppendVersion);
        Assert.Equal(content, result.InlineResources);
        Assert.Contains($"The file '{secretPath}' is ignored", result.Error);
    }

    [Theory]
    [InlineData("//localhost/c$/a.png")]
    [InlineData("\\\\localhost\\c$\\a.png")]
    [InlineData("/\\localhost/c$/a.png")]
    [InlineData("%5C%5Clocalhost%5Cc$/a.png")]
    [InlineData("../../../../../../../../../../../../%5C%5Clocalhost%5Cc$%5C/a~1.png")]
    [InlineData("https://example.com/a.png")]
    [InlineData("https:a.png")]
    [InlineData("data:,a.png")]
    [InlineData("#a.png")]
    [InlineData("?a.png")]
    [InlineData("a.png/")]
    [InlineData("a%00.png")]
    [InlineData(" ")]
    public async Task Resources_NotLocalFiles_AreIgnored(string url)
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("a.png", "a", XunitCancellationToken);
        var content = $"<img src=\"{url}\">";
        Assert.Equal((content, content, ""), await UpdateResources(temp, "index.html", content));
    }

    [Fact]
    public async Task Resources_SymbolicLinkOutsideRootDirectory_IsIgnored()
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("private/secret.txt", "secret", XunitCancellationToken);
        await temp.CreateTextFileAsync("site/files/a.txt", "a", XunitCancellationToken);
        try
        {
            Directory.CreateSymbolicLink(temp.GetFullPath("site/private"), temp.GetFullPath("private"));
            Directory.CreateSymbolicLink(temp.GetFullPath("site/public"), temp.GetFullPath("site/files"));
        }
        catch (IOException ex) when (OperatingSystem.IsWindows())
        {
            global::Xunit.Assert.Skip("This machine does not allow creating symbolic links: " + ex.Message);
        }

        var result = await UpdateResources(temp, "site/index.html", "<img src=\"private/secret.txt\"><img src=\"public/a.txt\">");
        Assert.Equal("<img src=\"private/secret.txt\"><img src=\"data:text/plain;base64,YQ==\">", result.InlineResources);
        Assert.Contains($"The file '{temp.GetFullPath("site/private/secret.txt")}' is ignored", result.Error);
    }

    [Fact]
    public async Task Resources_OutsideRootDirectory_UrlIsNotDisplayed()
    {
        await using var temp = TemporaryDirectory.Create();
        var path = await temp.CreateTextFileAsync("a.css", "a", XunitCancellationToken);
        var content = "<img src=\"../a.css?\n::stop-commands::x\u001B[2J\">";
        var result = await UpdateResources(temp, "site/index.html", content);
        Assert.Equal(content, result.AppendVersion);
        Assert.Contains($"The file '{path}' is ignored", Assert.Single(result.Error.TrimEnd().Split('\n')));
        Assert.DoesNotContain("stop-commands", result.Error);
    }

    [Fact]
    public async Task Resources_RootDirectory()
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("site/img/a.txt", "a", XunitCancellationToken);
        var content = "<img src=\"../img/a.txt\"><img src=\"/img/a.txt\"><img src=\"\\img\\a.txt\">";
        var result = await UpdateResources(temp, "site/pages/index.html", content, "--root-directory", temp.GetFullPath("site"));

        Assert.Equal("<img src=\"../img/a.txt?v=1f40fc\"><img src=\"/img/a.txt?v=1f40fc\"><img src=\"\\img\\a.txt?v=1f40fc\">", result.AppendVersion);
        Assert.Equal("<img src=\"data:text/plain;base64,YQ==\"><img src=\"data:text/plain;base64,YQ==\"><img src=\"data:text/plain;base64,YQ==\">", result.InlineResources);
        Assert.Equal("", result.Error);
    }

    [Fact]
    public async Task Resources_FilePattern_RelativeUrlsStayInRootDirectory()
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("site/a.txt", "a", XunitCancellationToken);
        await temp.CreateTextFileAsync("a.txt", "a", XunitCancellationToken);
        var htmlPath = await temp.CreateTextFileAsync("site/pages/index.html", "<img src=\"../a.txt\"><img src=\"../../a.txt\">", XunitCancellationToken);
        Assert.Equal(0, (await Run("append-version", "--file-pattern", "**/*.html", "--root-directory", temp.GetFullPath("site"))).ExitCode);
        await ContentEquals(htmlPath, "<img src=\"../a.txt?v=1f40fc\"><img src=\"../../a.txt\">");
    }

    [Theory]
    [InlineData("css/my%20file.txt", "css/my%20file.txt?v=1f40fc")]
    [InlineData("css/my file.txt", "css/my file.txt?v=1f40fc")]
    [InlineData(" css/my%20file.txt ", "css/my%20file.txt?v=1f40fc")]
    [InlineData("css/%C3%A9%23.txt", "css/%C3%A9%23.txt?v=1f40fc")]
    [InlineData("css/é%23.txt?", "css/é%23.txt?v=1f40fc")]
    [InlineData("css/é%23.txt?#a?b", "css/é%23.txt?v=1f40fc#a?b")]
    [InlineData("css/é%23.txt?a=1&v=2&b=3#c", "css/é%23.txt?a=1&v=1f40fc&b=3#c")]
    [InlineData("css/é%23.txt?v=2&b=3", "css/é%23.txt?v=1f40fc&b=3")]
    [InlineData("css/é%23.txt?a=1", "css/é%23.txt?a=1&v=1f40fc")]
    public async Task AppendVersion_Url(string url, string expected)
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("css/my file.txt", "a", XunitCancellationToken);
        await temp.CreateTextFileAsync("css/é#.txt", "a", XunitCancellationToken);
        var result = await UpdateResources(temp, "index.html", $"<meta charset=\"utf-8\"><img src=\"{url.Replace("&", "&amp;", StringComparison.Ordinal)}\">");
        Assert.Equal($"<meta charset=\"utf-8\"><img src=\"{expected.Replace("&", "&amp;", StringComparison.Ordinal)}\">", result.AppendVersion);
        Assert.Contains("data:text/plain;base64,YQ==", result.InlineResources);
    }

    [Theory]
    [InlineData("css/", "a.txt", true)]
    [InlineData("css/index.html", "a.txt", true)]
    [InlineData("/css/", "a.txt", true)]
    [InlineData("css/", "/css/a.txt", true)]
    [InlineData("css/", "css/a.txt", false)]
    [InlineData("", "css/a.txt", true)]
    [InlineData("https://example.com/", "css/a.txt", false)]
    [InlineData("//example.com/", "/css/a.txt", false)]
    [InlineData("../", "css/a.txt", false)]
    public async Task Resources_BaseElement(string baseUrl, string url, bool isFound)
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("css/a.txt", "a", XunitCancellationToken);
        await temp.CreateTextFileAsync("css/index.html", "a", XunitCancellationToken);
        var content = $"<base target=\"_top\"><base href=\"{baseUrl}\"><img src=\"{url}\">";
        var result = await UpdateResources(temp, "index.html", content);
        Assert.Equal(isFound ? content.Replace(url + "\">", url + "?v=1f40fc\">", StringComparison.Ordinal) : content, result.AppendVersion);
        Assert.Equal(isFound ? content.Replace($"src=\"{url}\"", "src=\"data:text/plain;base64,YQ==\"", StringComparison.Ordinal) : content, result.InlineResources);
    }

    private static string DataUrl(string mediaType, string content) => $"data:{mediaType};base64,{Convert.ToBase64String(Encoding.UTF8.GetBytes(content))}";

    [Theory]
    [InlineData("document.write(\"<script>alert(1)</script>\"); var ok = 1;", "")]
    [InlineData("a = '</SCRIPT'", "")]
    [InlineData("a = '<!-- <script>'", "")]
    [InlineData("a = '<!-- <script>'", " type=\"module\"")]
    [InlineData("a", " defer=\"\"")]
    [InlineData("a", " async=\"\"")]
    [InlineData("a", " async=\"\" type=\"text/javascript\"")]
    public async Task InlineResources_Script_DataUrl(string script, string attributes)
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("app.js", script, XunitCancellationToken);
        var result = await UpdateResources(temp, "index.html", $"<script src=\"app.js#a\"{attributes}></script>");
        Assert.Equal($"<script src=\"{DataUrl("text/javascript;charset=utf-8", script)}\"{attributes}></script>", result.InlineResources);
    }

    [Theory]
    [InlineData("a = '<!--'", "")]
    [InlineData("a = '<script>'", "")]
    [InlineData("a = '<script> <!--'", "")]
    [InlineData("a", " type=\"module\" defer=\"\"")]
    [InlineData("a", " type=\"module\" async=\"\"")]
    public async Task InlineResources_Script_Text(string script, string attributes)
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("app.js", script, XunitCancellationToken);
        var result = await UpdateResources(temp, "index.html", $"<script src=\"app.js\"{attributes}></script>");
        Assert.Equal($"<script{attributes}>{script}</script>", result.InlineResources);
    }

    [Theory]
    [InlineData("<svg><script href=\"app.js\"></script></svg>", "<svg><script>\"&lt;/script&gt;\"</script></svg>")]
    [InlineData("<svg><script src=\"app.js\"></script></svg>", "<svg><script src=\"app.js\"></script></svg>")]
    [InlineData("<script href=\"app.js\"></script>", "<script href=\"app.js\"></script>")]
    public async Task InlineResources_SvgScript(string content, string expected)
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("app.js", "\"</script>\"", XunitCancellationToken);
        Assert.Equal(expected, (await UpdateResources(temp, "index.html", content)).InlineResources);
    }

    [Fact]
    public async Task InlineResources_SvgSprite()
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("sprite.svg", "a", XunitCancellationToken);
        var result = await UpdateResources(temp, "index.html", "<img src=\"sprite.svg?v=1#i\"><svg><use href=\"sprite.svg#i\"></use></svg>");
        Assert.Equal("<img src=\"data:image/svg+xml;base64,YQ==#i\"><svg><use href=\"sprite.svg#i\"></use></svg>", result.InlineResources);
    }

    [Theory]
    [InlineData("a::after { content: \"</style>\" } /* </STYLE */", "a::after { content: \"<\\/style>\" } /* <\\/STYLE */")]
    [InlineData("a::after { content: \"日😀\\é\\日\\\\日\" }", "a::after { content: \"\\65E5 \\1F600 \\\uFFFD\\65E5 \\\\\\65E5 \" }")]
    public async Task InlineResources_StyleSheet_Escaped(string css, string expected)
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("site.css", css, XunitCancellationToken);
        var result = await UpdateResources(temp, "index.html", "<meta charset=\"windows-1252\"><link href=\"site.css\">");

        // The page is in windows-1252, not in UTF-8
        Assert.Equal($"<meta charset=\"windows-1252\"><style>{expected}</style>", result.InlineResources);
    }

    [Fact]
    public async Task InlineResources_Encoding()
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("utf8.js", "日", XunitCancellationToken);
        await File.WriteAllBytesAsync(temp.GetFullPath("latin1.js"), [0xE9], XunitCancellationToken);
        await File.WriteAllBytesAsync(temp.GetFullPath("latin1-defer.js"), [0xE9], XunitCancellationToken);
        await File.WriteAllBytesAsync(temp.GetFullPath("bom.js"), [0xEF, 0xBB, 0xBF, (byte)'a'], XunitCancellationToken);
        var htmlPath = await temp.CreateTextFileAsync("index.html", "<meta charset=\"windows-1252\"><script src=\"utf8.js\"></script><script src=\"latin1.js\"></script><script src=\"latin1-defer.js\" defer></script><script src=\"bom.js\"></script>", XunitCancellationToken);
        Assert.Equal(0, (await Run("inline-resources", "--single-file", htmlPath, "--resource-patterns", "*")).ExitCode);
        Assert.Equal(
            $"<meta charset=\"windows-1252\"><script src=\"{DataUrl("text/javascript;charset=utf-8", "日")}\"></script><script>é</script><script src=\"data:text/javascript;base64,6Q==\" defer=\"\"></script><script>a</script>",
            await File.ReadAllTextAsync(htmlPath, Encoding.Latin1, XunitCancellationToken));
    }
}
