namespace Meziantou.Framework.HtmlToMarkdownTool.Tests;

public sealed class HtmlToMarkdownToolTests(ITestOutputHelper testOutputHelper)
{
    // The example of the documentation: converting Examples/page.html must produce Examples/page.md
    [Fact]
    public async Task DocumentationExample()
    {
        var examplesPath = FullPath.FromPath(AppContext.BaseDirectory) / "Examples";
        await using var temp = TemporaryDirectory.Create();
        var outputPath = temp.GetFullPath("page.md");

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--input", (examplesPath / "page.html").ToString(), "--output", outputPath.ToString()], console.ConfigureConsole);

        Assert.Equal(0, result);
        Assert.Equal(string.Empty, console.Error);
        Assert.Equal(await File.ReadAllTextAsync(examplesPath / "page.md", XunitCancellationToken), await File.ReadAllTextAsync(outputPath, XunitCancellationToken));
    }

    [Fact]
    public async Task ConvertStdinToStdout()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl([], console.ConfigureConsole, new StringReader("<h1>Title</h1><p>Hello <strong>world</strong></p>"));

        Assert.Equal(0, result);
        Assert.Equal("# Title\n\nHello **world**\n", console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task ConvertInputFileToStdout()
    {
        await using var temp = TemporaryDirectory.Create();
        var inputPath = await temp.CreateTextFileAsync("page.html", "<h1>Title</h1>", XunitCancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--input", inputPath.ToString()], console.ConfigureConsole);

        Assert.Equal(0, result);
        Assert.Equal("# Title\n", console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task ConvertInputFileToOutputFile()
    {
        await using var temp = TemporaryDirectory.Create();
        var inputPath = await temp.CreateTextFileAsync("page.html", "<h1>Title</h1>", XunitCancellationToken);
        var outputPath = temp.GetFullPath("out/page.md");

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--input", inputPath.ToString(), "--output", outputPath.ToString()], console.ConfigureConsole);

        Assert.Equal(0, result);
        Assert.Equal("# Title\n", await File.ReadAllTextAsync(outputPath, XunitCancellationToken));
        Assert.Equal(string.Empty, console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task ConvertStdinToOutputFile()
    {
        await using var temp = TemporaryDirectory.Create();
        var outputPath = temp.GetFullPath("page.md");

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--output", outputPath.ToString()], console.ConfigureConsole, new StringReader("<h1>Title</h1>"));

        Assert.Equal(0, result);
        Assert.Equal("# Title\n", await File.ReadAllTextAsync(outputPath, XunitCancellationToken));
        Assert.Equal(string.Empty, console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task StandardInputIsIgnoredWhenInputFileIsSet()
    {
        await using var temp = TemporaryDirectory.Create();
        var inputPath = await temp.CreateTextFileAsync("page.html", "<p>from file</p>", XunitCancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--input", inputPath.ToString()], console.ConfigureConsole, new StringReader("<p>from stdin</p>"));

        Assert.Equal(0, result);
        Assert.Equal("from file\n", console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task ConvertCompleteDocumentIgnoresHead()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(
            [],
            console.ConfigureConsole,
            new StringReader("<!DOCTYPE html><html><head><title>Page title</title></head><body><h1>Title</h1></body></html>"));

        Assert.Equal(0, result);
        Assert.Equal("# Title\n", console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task ElementAndTableOptions()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(
            [
                "--subscript-style", "Tilde",
                "--superscript-style", "Caret",
                "--underline-style", "PlusSigns",
                "--keyboard-style", "CodeSpan",
                "--embedded-content-style", "Remove",
                "--ignore-css-white-space",
                "--table-span-handling", "Duplicate",
                "--complex-table-handling", "Html",
            ],
            console.ConfigureConsole,
            new StringReader("<p style=\"white-space: pre\">H<sub>2</sub>O  x<sup>2</sup> <u>u</u> <kbd>K</kbd><video src=\"v.mp4\"></video></p><table><tr><th colspan=\"2\">A</th></tr></table>"));

        Assert.Equal(0, result);
        Assert.Equal("H~2~O x^2^ ++u++ `K`\n\n| A | A |\n| --- | --- |\n", console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task EmptyInputProducesEmptyOutput()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl([], console.ConfigureConsole, new StringReader(""));

        Assert.Equal(0, result);
        Assert.Equal(string.Empty, console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task ConversionOptionsAreApplied()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(
            [
                "--heading-style", "Setext",
                "--emphasis-marker", "Underscore",
                "--unordered-list-marker", "*",
                "--thematic-break", "***",
                "--emoji-shortcode-mode", "GitHub",
            ],
            console.ConfigureConsole,
            new StringReader("<h1>Title</h1><p>Hello <em>world</em> ❤️</p><ul><li>item</li></ul><hr>"));

        Assert.Equal(0, result);
        Assert.Equal("Title\n=====\n\nHello _world_ :heart:\n\n* item\n\n***\n", console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task UnknownElementHandlingIsApplied()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(
            ["--unknown-element-handling", "StripKeepContent"],
            console.ConfigureConsole,
            new StringReader("<p>Hello <span>world</span></p>"));

        Assert.Equal(0, result);
        Assert.Equal("Hello world\n", console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task MissingInputFileReportsAnError()
    {
        await using var temp = TemporaryDirectory.Create();
        var inputPath = temp.GetFullPath("missing.html");

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--input", inputPath.ToString()], console.ConfigureConsole);

        Assert.Equal(1, result);
        Assert.Equal(string.Empty, console.Output);
        Assert.Contains("does not exist", console.Error);
    }

    [Theory]
    [InlineData("--unordered-list-marker", "ab", "'-', '*', '+'")]
    [InlineData("--unordered-list-marker", "x", "'-', '*', '+'")]
    [InlineData("--code-block-fence-character", "x", "'`', '~'")]
    [InlineData("--code-block-fence-character", "", "'`', '~'")]
    [InlineData("--heading-style", "7", "Atx, Setext")]
    [InlineData("--heading-style", "Unknown", "Atx, Setext")]
    [InlineData("--heading-style", "Atx,Setext", "Atx, Setext")]
    [InlineData("--table-span-handling", "-1", "Ignore")]
    public async Task InvalidOptionValueReportsAnError(string option, string value, string expectedValues)
    {
        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl([option, value], console.ConfigureConsole, new StringReader("<p>Hello</p>"));

        Assert.NotEqual(0, result);
        var error = Assert.Single(console.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        Assert.Contains(option, error);
        Assert.Contains(expectedValues, error);
    }

    [Theory]
    [InlineData("--heading-style", "setext", "Title\n=====\n")]
    [InlineData("--heading-style", "Atx", "# Title\n")]
    [InlineData("--unordered-list-marker", "*", "# Title\n")]
    public async Task ValidOptionValue(string option, string value, string expected)
    {
        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl([option, value], console.ConfigureConsole, new StringReader("<h1>Title</h1>"));

        Assert.Equal(0, result);
        Assert.Equal(expected, console.Output);
    }

    [Fact]
    public async Task OutputThatCannotBeWrittenReportsAnError()
    {
        await using var temp = TemporaryDirectory.Create();

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--output", temp.FullPath.ToString()], console.ConfigureConsole, new StringReader("<p>Hello</p>"));

        Assert.Equal(1, result);
        var error = Assert.Single(console.Error.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        Assert.Contains("cannot be written", error);
    }

    [Theory]
    [InlineData("windows-1252", "<!DOCTYPE html><html><head><meta charset=\"windows-1252\"></head><body><p>café</p></body></html>", "café\n")]
    [InlineData("shift_jis", "<!DOCTYPE html><html><head><meta charset=\"shift_jis\"></head><body><p>日本</p></body></html>", "日本\n")]
    [InlineData("utf-16", "<p>café</p>", "café\n")]
    [InlineData("utf-8", "<p>é</p>", "é\n")]
    [InlineData("utf-8", "<!DOCTYPE html><html><body><p>日本 café</p></body></html>", "日本 café\n")]
    public async Task InputEncoding(string encodingName, string html, string expected)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(encodingName);
        byte[] preamble = encodingName is "utf-16" ? encoding.GetPreamble() : [];

        await using var temp = TemporaryDirectory.Create();
        var inputPath = temp.GetFullPath("page.html");
        await File.WriteAllBytesAsync(inputPath, [.. preamble, .. encoding.GetBytes(html)], XunitCancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--input", inputPath.ToString()], console.ConfigureConsole);

        Assert.Equal(0, result);
        Assert.Equal(expected, console.Output);
        Assert.Equal(string.Empty, console.Error);

        // The standard input
        console = new ConsoleHelper(testOutputHelper);
        using var stream = new MemoryStream([.. preamble, .. encoding.GetBytes(html)]);
        result = await Program.MainImpl([], console.ConfigureConsole, input: null, stream);

        Assert.Equal(0, result);
        Assert.Equal(expected, console.Output);
        Assert.Equal(string.Empty, console.Error);
    }
}
