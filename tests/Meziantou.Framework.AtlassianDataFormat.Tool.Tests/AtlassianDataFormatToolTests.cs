using System.Diagnostics;

namespace Meziantou.Framework.AtlassianDataFormatTool.Tests;

public sealed class AtlassianDataFormatToolTests(ITestOutputHelper testOutputHelper)
{
    private const string SampleDocument = """
        {"version":1,"type":"doc","content":[{"type":"heading","attrs":{"level":1},"content":[{"type":"text","text":"Title"}]},{"type":"paragraph","content":[{"type":"text","text":"Hello","marks":[{"type":"strong"}]}]}]}
        """;

    [Theory]
    [InlineData("issue.md", "")]
    [InlineData("issue.github.md", "--panel-style GitHubAlert --expand-style HtmlDetails")]
    public async Task DocumentationExample_WritesTheExpectedFile(string expectedFileName, string options)
    {
        var examplesPath = FullPath.FromPath(AppContext.BaseDirectory) / "Examples";
        await using var temp = TemporaryDirectory.Create();
        var outputPath = temp.GetFullPath(expectedFileName);

        var console = new ConsoleHelper(testOutputHelper);
        string[] args = ["--input", (examplesPath / "issue.json").ToString(), "--output", outputPath.ToString(), .. options.Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        var result = await Program.MainImpl(args, console.ConfigureConsole);

        Assert.Equal(0, result);
        Assert.Equal(string.Empty, console.Output);
        Assert.Equal(string.Empty, console.Error);
        var expected = await File.ReadAllTextAsync(examplesPath / expectedFileName, XunitCancellationToken);
        var actual = await File.ReadAllTextAsync(outputPath, XunitCancellationToken);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task ConvertStdinToStdout()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl([], console.ConfigureConsole, new StringReader(SampleDocument));

        Assert.Equal(0, result);
        Assert.Equal("# Title\n\n**Hello**\n", console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task ConvertInputFileToStdout()
    {
        await using var temp = TemporaryDirectory.Create();
        var inputPath = await temp.CreateTextFileAsync("issue.json", SampleDocument, XunitCancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--input", inputPath.ToString()], console.ConfigureConsole);

        Assert.Equal(0, result);
        Assert.Equal("# Title\n\n**Hello**\n", console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task ConvertInputFileToOutputFile()
    {
        await using var temp = TemporaryDirectory.Create();
        var inputPath = await temp.CreateTextFileAsync("issue.json", SampleDocument, XunitCancellationToken);
        var outputPath = temp.GetFullPath("out/issue.md");

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--input", inputPath.ToString(), "--output", outputPath.ToString()], console.ConfigureConsole);

        Assert.Equal(0, result);
        Assert.Equal("# Title\n\n**Hello**\n", await File.ReadAllTextAsync(outputPath, XunitCancellationToken));
        Assert.Equal(string.Empty, console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task ConvertStdinToOutputFile()
    {
        await using var temp = TemporaryDirectory.Create();
        var outputPath = temp.GetFullPath("issue.md");

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--output", outputPath.ToString()], console.ConfigureConsole, new StringReader(SampleDocument));

        Assert.Equal(0, result);
        Assert.Equal("# Title\n\n**Hello**\n", await File.ReadAllTextAsync(outputPath, XunitCancellationToken));
        Assert.Equal(string.Empty, console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task StandardInputIsIgnoredWhenInputFileIsSet()
    {
        await using var temp = TemporaryDirectory.Create();
        var inputPath = await temp.CreateTextFileAsync("issue.json", SampleDocument, XunitCancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(
            ["--input", inputPath.ToString()],
            console.ConfigureConsole,
            new StringReader("""{"version":1,"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"from stdin"}]}]}"""));

        Assert.Equal(0, result);
        Assert.Equal("# Title\n\n**Hello**\n", console.Output);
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
    public async Task EmptyDocumentProducesEmptyOutput()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl([], console.ConfigureConsole, new StringReader("""{"version":1,"type":"doc","content":[]}"""));

        Assert.Equal(0, result);
        Assert.Equal(string.Empty, console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task ConversionOptionsAreApplied()
    {
        const string Document = """
            {"version":1,"type":"doc","content":[{"type":"heading","attrs":{"level":1},"content":[{"type":"text","text":"Title"}]},{"type":"paragraph","content":[{"type":"text","text":"world","marks":[{"type":"em"}]}]},{"type":"bulletList","content":[{"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"item"}]}]}]},{"type":"rule"}]}
            """;

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(
            [
                "--heading-style", "Setext",
                "--emphasis-marker", "Underscore",
                "--unordered-list-marker", "*",
                "--thematic-break", "***",
            ],
            console.ConfigureConsole,
            new StringReader(Document));

        Assert.Equal(0, result);
        Assert.Equal("Title\n=====\n\n_world_\n\n* item\n\n***\n", console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task PanelStyleIsApplied()
    {
        const string Document = """
            {"version":1,"type":"doc","content":[{"type":"panel","attrs":{"panelType":"warning"},"content":[{"type":"paragraph","content":[{"type":"text","text":"Careful"}]}]}]}
            """;

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--panel-style", "GitHubAlert"], console.ConfigureConsole, new StringReader(Document));

        Assert.Equal(0, result);
        Assert.Equal("> [!WARNING]\n> Careful\n", console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task UnknownNodeHandlingIsApplied()
    {
        const string Document = """
            {"version":1,"type":"doc","content":[{"type":"somethingNew","content":[{"type":"paragraph","content":[{"type":"text","text":"inner"}]}]}]}
            """;

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--unknown-node-handling", "KeepContent"], console.ConfigureConsole, new StringReader(Document));

        Assert.Equal(0, result);
        Assert.Equal("inner\n", console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task MentionAndDateFormatsAreApplied()
    {
        const string Document = """
            {"version":1,"type":"doc","content":[{"type":"paragraph","content":[{"type":"mention","attrs":{"id":"123","text":"@Alex"}},{"type":"text","text":" on "},{"type":"date","attrs":{"timestamp":"1704067200000"}}]}]}
            """;

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(
            ["--mention-format", "{text} ({id})", "--date-format", "dd/MM/yyyy"],
            console.ConfigureConsole,
            new StringReader(Document));

        Assert.Equal(0, result);
        Assert.Equal("Alex (123) on 01/01/2024\n", console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task MissingInputFileReportsAnError()
    {
        await using var temp = TemporaryDirectory.Create();
        var inputPath = temp.GetFullPath("missing.json");

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--input", inputPath.ToString()], console.ConfigureConsole);

        Assert.Equal(1, result);
        Assert.Equal(string.Empty, console.Output);
        Assert.Contains("does not exist", console.Error);
    }

    [Fact]
    public async Task InvalidJsonReportsAnError()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl([], console.ConfigureConsole, new StringReader("not json"));

        Assert.Equal(1, result);
        Assert.Equal(string.Empty, console.Output);
        Assert.Contains("not a valid ADF document", console.Error);
    }

    [Fact]
    public async Task DocumentWithAnotherRootTypeReportsAnError()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl([], console.ConfigureConsole, new StringReader("""{"type":"paragraph"}"""));

        Assert.Equal(1, result);
        Assert.Equal(string.Empty, console.Output);
        Assert.Contains("not a valid ADF document", console.Error);
    }

    [Fact]
    public async Task InvalidCharacterOptionReportsAnError()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--unordered-list-marker", "ab"], console.ConfigureConsole, new StringReader(SampleDocument));

        Assert.NotEqual(0, result);
        Assert.Contains("single character", console.Error);
    }

    [Theory]
    [InlineData("", "[a](https://example.com/) [b](javascript:alert(1)) [c](mailto:a@example.com)")]
    [InlineData("--allowed-url-schemes https", "[a](https://example.com/) b c")]
    [InlineData("--allowed-url-schemes https mailto", "[a](https://example.com/) b [c](mailto:a@example.com)")]
    [InlineData("--allowed-url-schemes https --allowed-url-schemes mailto", "[a](https://example.com/) b [c](mailto:a@example.com)")]
    public async Task AllowedUrlSchemesAreApplied(string options, string expected)
    {
        const string Document = """
            {"version":1,"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"a","marks":[{"type":"link","attrs":{"href":"https://example.com/"}}]},{"type":"text","text":" "},{"type":"text","text":"b","marks":[{"type":"link","attrs":{"href":"javascript:alert(1)"}}]},{"type":"text","text":" "},{"type":"text","text":"c","marks":[{"type":"link","attrs":{"href":"mailto:a@example.com"}}]}]}]}
            """;

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(options.Split(' ', StringSplitOptions.RemoveEmptyEntries), console.ConfigureConsole, new StringReader(Document));

        Assert.Equal(0, result);
        Assert.Equal(expected + "\n", console.Output);
        Assert.Equal(string.Empty, console.Error);
    }

    [Fact]
    public async Task OutputFileThatIsADirectoryReportsAnError()
    {
        await using var temp = TemporaryDirectory.Create();

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--output", temp.FullPath.ToString()], console.ConfigureConsole, new StringReader(SampleDocument));

        Assert.Equal(1, result);
        Assert.Equal(string.Empty, console.Output);
        AssertSingleLineError(console.Error, "Cannot write the output file '" + temp.FullPath + "'");
    }

    [Fact]
    public async Task OutputFileInAFileReportsAnError()
    {
        await using var temp = TemporaryDirectory.Create();
        var filePath = await temp.CreateTextFileAsync("file", "", XunitCancellationToken);
        var outputPath = filePath / "issue.md";

        var console = new ConsoleHelper(testOutputHelper);
        var result = await Program.MainImpl(["--output", outputPath.ToString()], console.ConfigureConsole, new StringReader(SampleDocument));

        Assert.Equal(1, result);
        Assert.Equal(string.Empty, console.Output);
        AssertSingleLineError(console.Error, "Cannot write the output file '" + outputPath + "'");
    }

    private static void AssertSingleLineError(string error, string expectedStart)
    {
        Assert.StartsWith(expectedStart, error);
        Assert.DoesNotContain('\n', error.TrimEnd('\r', '\n'));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RedirectedStandardInputIsReadAsUtf8(bool hasByteOrderMark)
    {
        const string Document = """
            {"version":1,"type":"doc","content":[{"type":"paragraph","content":[{"type":"text","text":"é 😀"}]}]}
            """;

        // The encoding of the standard input is the one of the process: the tool runs in its own
        var startInfo = new ProcessStartInfo("dotnet", [typeof(Program).Assembly.Location])
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEndAsync(XunitCancellationToken);
        var error = process.StandardError.ReadToEndAsync(XunitCancellationToken);
        await using (var input = process.StandardInput.BaseStream)
        {
            if (hasByteOrderMark)
            {
                await input.WriteAsync(Encoding.UTF8.Preamble.ToArray(), XunitCancellationToken);
            }

            await input.WriteAsync(Encoding.UTF8.GetBytes(Document), XunitCancellationToken);
        }

        await process.WaitForExitAsync(XunitCancellationToken);
        Assert.Equal(string.Empty, await error);
        Assert.Equal(0, process.ExitCode);

        // The console writes the byte order mark of its encoding on some platforms
        Assert.Equal("é 😀\n", (await output).TrimStart('\uFEFF'));
    }
}
