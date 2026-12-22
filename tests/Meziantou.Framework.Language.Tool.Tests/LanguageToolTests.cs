using System.Text.Json;
using System.Text.Json.Nodes;

namespace Meziantou.Framework.Language.Tool.Tests;

public sealed class LanguageToolTests(ITestOutputHelper testOutputHelper)
{
    private const string CssSample = ".card { color: red; &:hover { color: blue } }\n@media (width >= 600px) { a { b: c } }\n";
    private const string IniSample = "[section]\nname=value\n";
    private const string JsonSample = "{\"a\":[1,/*c*/2]}";
    private const string TomlSample = "title = \"TOML\"\n[owner]\nname = \"Tom\"\n";
    private const string XmlSample = "<?xml version=\"1.0\"?><root attr=\"value\"><child>sample</child><!--c--></root>";
    private const string ShellSample = "FOO=1 echo hi >out\n";
    private const string RegexSample = @"(?<year>\d{4})-\d\d";

    public static TheoryData<string, string, string> DetectedSamples => new()
    {
        { "sample.css", CssSample, "css" },
        { "sample.ini", IniSample, "ini" },
        { ".editorconfig", "root=true\n", "ini" },
        { ".gitconfig", "[user]\nname=Tester\n", "ini" },
        { ".npmrc", "registry=https://registry.npmjs.org/\n", "ini" },
        { "sample.json", JsonSample, "json" },
        { "sample.toml", TomlSample, "toml" },
        { "sample.xml", XmlSample, "xml" },
        { "sample.csproj", XmlSample, "xml" },
        { "sample.props", XmlSample, "xml" },
        { "sample.svg", XmlSample, "xml" },
        { "sample.sh", ShellSample, "shell" },
        { "sample.bash", ShellSample, "shell" },
        { "sample.zsh", ShellSample, "shell" },
        { "sample.ps1", "Write-Output 'hi'\n", "shell" },
        { "sample.psm1", "Write-Output 'hi'\n", "shell" },
        { "sample.cmd", "echo hi\r\n", "shell" },
        { "sample.bat", "echo hi\r\n", "shell" },
        { "SAMPLE.JSON", JsonSample, "json" },
    };

    public static TheoryData<string, string> RegexDialects => new()
    {
        { "regex", "net" },
        { "regex-dotnet", "net" },
        { "regex-net", "net" },
        { "regex-javascript", "javascript" },
        { "regex-js", "javascript" },
        { "regex-pcre", "pcre" },
        { "regex-ere", "ere" },
        { "regex-bre", "bre" },
    };

    public static TheoryData<string, string> ShellDialects => new()
    {
        { "sh", "sh" },
        { "bash", "bash" },
        { "zsh", "zsh" },
        { "powershell", "powershell" },
        { "pwsh", "pwsh" },
        { "powershell-core", "pwsh" },
        { "cmd", "cmd" },
    };

    [Theory]
    [MemberData(nameof(DetectedSamples))]
    public async Task Dump_DetectsTheLanguageFromTheFileExtension(string fileName, string content, string expectedLanguage)
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var path = await temporaryDirectory.CreateTextFileAsync(fileName, content, TestContext.Current.CancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--input", path], console.ConfigureConsole);

        Assert.Equal(0, exitCode);
        using var document = JsonDocument.Parse(console.Output);
        Assert.Equal(expectedLanguage, document.RootElement.GetProperty("language").GetString());
    }

    [Theory]
    [MemberData(nameof(RegexDialects))]
    public async Task Dump_ParsesEveryRegexDialect(string language, string expectedDialect)
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--language", language], console.ConfigureConsole, new StringReader(RegexSample));

        Assert.Equal(0, exitCode);
        using var document = JsonDocument.Parse(console.Output);
        Assert.Equal("regex", document.RootElement.GetProperty("language").GetString());
        Assert.Equal(expectedDialect, document.RootElement.GetProperty("dialect").GetString());
    }

    [Theory]
    [MemberData(nameof(ShellDialects))]
    public async Task Dump_ParsesEveryShellDialect(string language, string expectedDialect)
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--language", language], console.ConfigureConsole, new StringReader(ShellSample));

        Assert.Equal(0, exitCode);
        using var document = JsonDocument.Parse(console.Output);
        Assert.Equal("shell", document.RootElement.GetProperty("language").GetString());
        Assert.Equal(expectedDialect, document.RootElement.GetProperty("dialect").GetString());
    }

    [Fact]
    public async Task Dump_ExplicitLanguageOverridesTheExtension()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var path = await temporaryDirectory.CreateTextFileAsync("sample.json", ShellSample, TestContext.Current.CancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--input", path, "--language", "bash"], console.ConfigureConsole);

        Assert.Equal(0, exitCode);
        using var document = JsonDocument.Parse(console.Output);
        Assert.Equal("shell", document.RootElement.GetProperty("language").GetString());
    }

    [Fact]
    public async Task Dump_ReadsTheStandardInput()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--language", "json", "--node-text"], console.ConfigureConsole, new StringReader(JsonSample));

        Assert.Equal(0, exitCode);
        using var document = JsonDocument.Parse(console.Output);
        Assert.Equal("json", document.RootElement.GetProperty("language").GetString());
        Assert.Equal(JsonSample, document.RootElement.GetProperty("root").GetProperty("text").GetString());
    }

    [Fact]
    public async Task Dump_StandardInputWithoutLanguage_Fails()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax"], console.ConfigureConsole, new StringReader(JsonSample));

        Assert.Equal(1, exitCode);
        Assert.Contains("--language is required", console.Error);
        Assert.Empty(console.Output);
    }

    [Fact]
    public async Task Dump_UnknownExtensionWithoutLanguage_Fails()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var path = await temporaryDirectory.CreateTextFileAsync("sample.unknown", JsonSample, TestContext.Current.CancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--input", path], console.ConfigureConsole);

        Assert.Equal(1, exitCode);
        Assert.Contains("Cannot detect the language", console.Error);
    }

    [Fact]
    public async Task Dump_MissingInputFile_Fails()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var path = temporaryDirectory.FullPath / "missing.json";

        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--input", path], console.ConfigureConsole);

        Assert.Equal(1, exitCode);
        Assert.Contains("does not exist", console.Error);
    }

    [Fact]
    public async Task Dump_UnknownLanguage_Fails()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--language", "cobol"], console.ConfigureConsole, new StringReader(JsonSample));

        Assert.NotEqual(0, exitCode);
        Assert.Contains("The language must be one of", console.Error);
    }

    [Fact]
    public async Task Dump_WritesTheOutputFileWithoutBom()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var inputPath = await temporaryDirectory.CreateTextFileAsync("sample.json", JsonSample, TestContext.Current.CancellationToken);
        var outputPath = temporaryDirectory.FullPath / "nested" / "tree.json";

        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--input", inputPath, "--output", outputPath], console.ConfigureConsole);

        Assert.Equal(0, exitCode);
        Assert.Empty(console.Output);

        var bytes = await File.ReadAllBytesAsync(outputPath, TestContext.Current.CancellationToken);
        Assert.NotEqual<byte>(0xEF, bytes[0]);
        Assert.Equal((byte)'\n', bytes[^1]);

        using var document = JsonDocument.Parse(bytes);
        Assert.Equal("json", document.RootElement.GetProperty("language").GetString());
    }

    [Theory]
    [InlineData("Comment.json", new string[0])]
    [InlineData("MissingValue.json", new[] { "--no-tokens", "--no-spans" })]
    public async Task Dump_DocumentationExamples(string fileName, string[] options)
    {
        // The documentation shows these files: the output is the formatted JSON the tool writes for the input
        var directory = Path.Combine(AppContext.BaseDirectory, "Examples");
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--input", Path.Combine(directory, fileName), .. options], console.ConfigureConsole);

        Assert.Equal(0, exitCode);
        var expected = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(directory, Path.ChangeExtension(fileName, ".output.json")), TestContext.Current.CancellationToken));
        var actual = JsonNode.Parse(console.Output);
        Assert.True(JsonNode.DeepEquals(expected, actual), console.Output);
    }

    [Fact]
    public async Task Dump_WritesASingleLine()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--language", "json"], console.ConfigureConsole, new StringReader("{\n  \"a\": 1\n}"));

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("\n", console.Output.TrimEnd('\r', '\n'));
    }

    [Fact]
    public async Task Dump_InvalidInput_ReportsDiagnosticsAndSucceeds()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--language", "json"], console.ConfigureConsole, new StringReader("{\"a\":}"));

        Assert.Equal(0, exitCode);
        using var document = JsonDocument.Parse(console.Output);
        var diagnostics = document.RootElement.GetProperty("diagnostics");
        Assert.NotEmpty(diagnostics.EnumerateArray());
        foreach (var diagnostic in diagnostics.EnumerateArray())
        {
            Assert.NotEmpty(diagnostic.GetProperty("id").GetString()!);
            Assert.NotEmpty(diagnostic.GetProperty("severity").GetString()!);
            Assert.NotEmpty(diagnostic.GetProperty("message").GetString()!);
        }
    }

    [Theory]
    [InlineData("css", CssSample)]
    [InlineData("ini", IniSample)]
    [InlineData("json", JsonSample)]
    [InlineData("toml", TomlSample)]
    [InlineData("xml", XmlSample)]
    [InlineData("bash", ShellSample)]
    [InlineData("regex-pcre", RegexSample)]
    public async Task Dump_EverySpanSlicesBackToItsOwnText(string language, string text)
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--language", language, "--node-text"], console.ConfigureConsole, new StringReader(text));

        Assert.Equal(0, exitCode);
        using var document = JsonDocument.Parse(console.Output);
        AssertSpansMatchText(document.RootElement.GetProperty("root"), text);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF })]
    public async Task StandardInput_IsDecodedAsUtf8(byte[] byteOrderMark)
    {
        using var stream = new MemoryStream([.. byteOrderMark, .. "\"h\u00E9llo \U0001F600\""u8]);
        using var reader = Program.CreateInputReader(stream);

        Assert.Equal("\"h\u00E9llo \U0001F600\"", await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task StandardInput_WithAUtf16ByteOrderMark()
    {
        using var stream = new MemoryStream([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("\"h\u00E9llo\"")]);
        using var reader = Program.CreateInputReader(stream);

        Assert.Equal("\"h\u00E9llo\"", await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Dump_SizeIsLinearInTheDepth()
    {
        var small = await GetOutputLength(depth: 200);
        var large = await GetOutputLength(depth: 800);

        Assert.True(large < small * 5, string.Create(CultureInfo.InvariantCulture, $"{small} characters for 200 levels, {large} for 800"));

        async Task<int> GetOutputLength(int depth)
        {
            var console = new ConsoleHelper(testOutputHelper);
            var text = new string('[', depth) + new string(']', depth);
            Assert.Equal(0, await Program.MainImpl(["syntax", "--language", "json"], console.ConfigureConsole, new StringReader(text)));

            return console.Output.Length;
        }
    }

    [Fact]
    public async Task Dump_NoTextWinsOverNodeText()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--language", "json", "--no-text", "--node-text"], console.ConfigureConsole, new StringReader(JsonSample));

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("\"text\"", console.Output);
    }

    [Fact]
    public async Task Dump_OutputFileCanBeTheInputFile()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var path = await temporaryDirectory.CreateTextFileAsync("sample.json", JsonSample + new string(' ', 10_000), TestContext.Current.CancellationToken);

        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--input", path, "--output", path, "--no-trivia", "--no-spans"], console.ConfigureConsole);

        Assert.Equal(0, exitCode);
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.Equal("json", document.RootElement.GetProperty("language").GetString());
    }

    [Theory]
    [InlineData("--no-tokens", "SyntaxToken")]
    [InlineData("--no-tokens", "trailingTrivia")]
    [InlineData("--no-trivia", "trailingTrivia")]
    [InlineData("--no-text", "text")]
    [InlineData("--no-spans", "span")]
    [InlineData("--no-spans", "fullSpan")]
    public async Task Dump_OptionRemovesItsFields(string option, string removedProperty)
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--language", "json", option], console.ConfigureConsole, new StringReader(JsonSample));

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain(removedProperty, console.Output);

        var withoutOption = new ConsoleHelper(testOutputHelper);
        Assert.Equal(0, await Program.MainImpl(["syntax", "--language", "json"], withoutOption.ConfigureConsole, new StringReader(JsonSample)));
        Assert.Contains(removedProperty, withoutOption.Output);
    }

    [Fact]
    public async Task Dump_RegexReportsCaptures()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(["syntax", "--language", "regex-dotnet"], console.ConfigureConsole, new StringReader(RegexSample));

        Assert.Equal(0, exitCode);
        using var document = JsonDocument.Parse(console.Output);
        var capture = Assert.Single(document.RootElement.GetProperty("captures").EnumerateArray());
        Assert.Equal(1, capture.GetProperty("number").GetInt32());
        Assert.Equal("year", capture.GetProperty("name").GetString());
    }

    [Fact]
    public async Task NoCommand_PrintsTheHelpAndFails()
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl([], console.ConfigureConsole);

        Assert.NotEqual(0, exitCode);
        Assert.Contains("syntax", console.Output + console.Error);
    }

    [Fact]
    public async Task Dump_JsonAndXmlHaveNoDialect()
    {
        foreach (var (language, text) in new[] { ("css", CssSample), ("ini", IniSample), ("json", JsonSample), ("toml", TomlSample), ("xml", XmlSample) })
        {
            var console = new ConsoleHelper(testOutputHelper);
            Assert.Equal(0, await Program.MainImpl(["syntax", "--language", language], console.ConfigureConsole, new StringReader(text)));

            using var document = JsonDocument.Parse(console.Output);
            Assert.False(document.RootElement.TryGetProperty("dialect", out _));
        }
    }

    /// <summary>
    /// <c>text</c> is a node's full text, so it is <c>fullSpan</c> that slices back to it: <c>span</c> leaves out the
    /// leading and trailing trivia and sits inside <c>fullSpan</c>. A token's <c>text</c> excludes its trivia, so it is
    /// <c>span</c> that slices back to that one.
    /// </summary>
    private static void AssertSpansMatchText(JsonElement nodeOrToken, string text)
    {
        var isToken = nodeOrToken.GetProperty("type").GetString() == "SyntaxToken";

        var fullSpan = nodeOrToken.GetProperty("fullSpan");
        var fullStart = fullSpan.GetProperty("start").GetInt32();
        var fullLength = fullSpan.GetProperty("length").GetInt32();

        var span = nodeOrToken.GetProperty("span");
        var start = span.GetProperty("start").GetInt32();
        var length = span.GetProperty("length").GetInt32();
        Assert.True(start >= fullStart && start + length <= fullStart + fullLength, "span is not contained in fullSpan");

        var own = nodeOrToken.GetProperty("text").GetString();
        Assert.Equal(own, isToken ? text.Substring(start, length) : text.Substring(fullStart, fullLength));

        if (nodeOrToken.TryGetProperty("children", out var children))
        {
            foreach (var child in children.EnumerateArray())
            {
                AssertSpansMatchText(child, text);
            }
        }
    }
}
