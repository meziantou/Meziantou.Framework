using System.Collections.Immutable;
using System.Text.Json;
using Meziantou.Framework.IconifySourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.IconifyTests;

public sealed class IconifySourceGeneratorTests
{
    [Fact]
    public void Generate_CompilesAndUsesTheIcons()
    {
        var result = Generate(
            [("mdi.json", """{ "prefix": "mdi", "info": { "name": "Material Design Icons" }, "width": 24, "height": 24, "icons": { "home": { "body": "<path d=\"M1 2\"/>" } } }""", null)],
            """
            using Meziantou.Framework;
            public static class Usage
            {
                public static string Svg => Iconify.Mdi.Icons.Home.Svg;
                public static string Prefix => Iconify.Mdi.Prefix;
            }
            """);

        Assert.Empty(result.Diagnostics);
        var source = Assert.Single(result.Sources);
        Assert.Equal("Iconify.Mdi.g.cs", source.HintName);
        Assert.Contains("""public global::Meziantou.Framework.IconifyIcon Home => new("mdi", "home", global::System.Text.Encoding.UTF8.GetString("<path d=\"M1 2\"/>"u8), 0, 0, 24, 24);""", source.Text);
        Assert.Contains("internal static class IconifyMdiExtensions", source.Text);
        Assert.Contains("Material Design Icons", source.Text);
    }

    [Fact]
    public void Generate_IconNames()
    {
        var result = Generate(
            [("a.json", """
                {
                  "prefix": "material-symbols",
                  "icons": {
                    "account-circle-outline": { "body": "" },
                    "123": { "body": "" },
                    "1-2-3": { "body": "" },
                    "_1232": { "body": "" },
                    "to-string": { "body": "" },
                    "get-hash-code": { "body": "" },
                    "iconify-material-symbols-icons": { "body": "" },
                    "a.b_c": { "body": "" },
                    "---": { "body": "" },
                    "old": { "body": "", "hidden": true }
                  }
                }
                """, null)],
            """
            using Meziantou.Framework;
            public static class Usage
            {
                public static object[] Icons =>
                [
                    Iconify.MaterialSymbols.Icons.AccountCircleOutline,
                    Iconify.MaterialSymbols.Icons._123,
                    Iconify.MaterialSymbols.Icons._1233,
                    Iconify.MaterialSymbols.Icons._1232,
                    Iconify.MaterialSymbols.Icons.ToString2,
                    Iconify.MaterialSymbols.Icons.GetHashCode2,
                    Iconify.MaterialSymbols.Icons.IconifyMaterialSymbolsIcons2,
                    Iconify.MaterialSymbols.Icons.AB_c,
                    Iconify.MaterialSymbols.Icons._,
                    Iconify.MaterialSymbols.Icons.Old,
                ];
            }
            """);

        Assert.Empty(result.Diagnostics);
        var source = Assert.Single(result.Sources);
        Assert.Contains("""public global::Meziantou.Framework.IconifyIcon _123 => new("material-symbols", "123", """, source.Text);
        Assert.Contains("""public global::Meziantou.Framework.IconifyIcon _1233 => new("material-symbols", "1-2-3", """, source.Text);
        Assert.Contains("[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]\n        public global::Meziantou.Framework.IconifyIcon Old => new(\"material-symbols\", \"old\", global::System.Text.Encoding.UTF8.GetString(\"\"u8), 0, 0, 16, 16, isHidden: true);", source.Text);
    }

    [Fact]
    public void Generate_ClassNameAndFilter()
    {
        var result = Generate(
            [("a.json", """{ "prefix": "mdi", "icons": { "home": { "body": "" }, "home-outline": { "body": "" }, "account": { "body": "" } }, "aliases": { "house": { "parent": "home" } } }""", new() { ["IconifyClassName"] = "MyIcons", ["IconifyIcons"] = "home*; house ;unknown-*" })],
            """
            using Meziantou.Framework;
            public static class Usage
            {
                public static object[] Icons => [Iconify.MyIcons.Icons.Home, Iconify.MyIcons.Icons.HomeOutline, Iconify.MyIcons.Icons.House];
            }
            """);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("MFICONIFY004", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("'unknown-*'", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        var source = Assert.Single(result.Sources);
        Assert.DoesNotContain("Account", source.Text);
    }

    [Fact]
    public void Generate_ReservedClassName()
    {
        var result = Generate(
            [("a.json", """{ "prefix": "load", "icons": { "a": { "body": "" } } }""", null)],
            """
            using Meziantou.Framework;
            public static class Usage
            {
                public static object Icon => Iconify.LoadIconSet.Icons.A;
            }
            """);

        Assert.Empty(result.Diagnostics);
    }

    [Theory]
    [InlineData(null, "internal")]
    [InlineData("internal", "internal")]
    [InlineData("Public", "public")]
    public void Generate_Visibility(string? visibility, string expected)
    {
        var result = Generate([("a.json", """{ "prefix": "a", "icons": {} }""", null)], "", visibility);
        Assert.Empty(result.Diagnostics);
        var source = Assert.Single(result.Sources);
        Assert.Contains(expected + " static class IconifyAExtensions", source.Text);
        Assert.Contains(expected + " readonly struct IconifyAIconSet", source.Text);
        Assert.Contains(expected + " readonly struct IconifyAIcons", source.Text);
    }

    [Fact]
    public void Generate_EscapesStrings()
    {
        var result = Generate(
            [("a.json", """{ "prefix": "a", "info": { "name": "A & <B>" }, "icons": { "b": { "body": "<text>\"\\\n\u2028\ud83d\ude00</text>" } } }""", null)],
            """
            using Meziantou.Framework;
            public static class Usage
            {
                public static string Body => Iconify.A.Icons.B.Body;
            }
            """);

        Assert.Empty(result.Diagnostics);
        var source = Assert.Single(result.Sources);
        Assert.Contains("""
            "<text>\"\\\n\u2028\uD83D\uDE00</text>"u8
            """, source.Text);
        Assert.Contains("A &amp; &lt;B&gt;", source.Text);
    }

    [Fact]
    public void Generate_LoneSurrogateBodyIsAStringLiteral()
    {
        var result = Generate(
            [("a.json", """{ "prefix": "a", "icons": { "b": { "body": "<text>\ud83d</text>" } } }""", null)],
            """
            using Meziantou.Framework;
            public static class Usage
            {
                public static string Body => Iconify.A.Icons.B.Body;
            }
            """);

        Assert.Empty(result.Diagnostics);
        var source = Assert.Single(result.Sources);
        Assert.Contains("""new("a", "b", "<text>\uD83D</text>", 0, 0, 16, 16);""", source.Text);
    }

    [Fact]
    public void Generate_InvalidJson()
    {
        var result = Generate([("invalid.json", """{ "prefix": "a" """, null)], "");
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("MFICONIFY001", diagnostic.Id);
        Assert.Equal("invalid.json", diagnostic.Location.GetLineSpan().Path);
        Assert.Empty(result.Sources);
    }

    [Fact]
    public void Generate_DuplicateClassName()
    {
        var result = Generate(
            [
                ("a.json", """{ "prefix": "a", "icons": {} }""", null),
                ("b.json", """{ "prefix": "b", "icons": {} }""", new() { ["IconifyClassName"] = "A" }),
            ],
            "");

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("MFICONIFY003", diagnostic.Id);
        Assert.Equal("b.json", diagnostic.Location.GetLineSpan().Path);
        Assert.Single(result.Sources);
    }

    [Fact]
    public void Generate_ClassNamesThatOnlyDifferByTheirCase()
    {
        var result = Generate(
            [
                ("a.json", """{ "prefix": "foo-bar", "icons": {} }""", null),
                ("b.json", """{ "prefix": "foobar", "icons": {} }""", null),
                ("c.json", """{ "prefix": "other", "icons": {} }""", null),
            ],
            "");

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("MFICONIFY003", diagnostic.Id);
        Assert.Equal("b.json", diagnostic.Location.GetLineSpan().Path);
        Assert.Equal(["Iconify.FooBar.g.cs", "Iconify.Other.g.cs"], result.Sources.Select(source => source.HintName));
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\r\n")]
    [InlineData("\u0085")]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    public void Generate_LineTerminatorsDoNotEndTheComments(string lineTerminator)
    {
        var value = "a" + lineTerminator + "#error INJECTED" + lineTerminator + "//";
        var json = JsonSerializer.Serialize(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["prefix"] = "prefix" + value,
            ["info"] = new { name = "name" + value },
            ["icons"] = new Dictionary<string, object>(StringComparer.Ordinal) { ["icon" + value] = new { body = "" } },
            ["aliases"] = new Dictionary<string, object>(StringComparer.Ordinal) { ["alias" + value] = new { parent = "icon" + value } },
        });

        // The generated code must compile without errors
        var result = Generate([("a.json", json, null)], "");
        Assert.Empty(result.Diagnostics);
        var source = Assert.Single(result.Sources);
        var comment = "a" + new string(' ', lineTerminator.Length) + "#error INJECTED" + new string(' ', lineTerminator.Length) + "//";
        Assert.Contains($"/// <summary>Provides the name{comment} icon set (<c>prefix{comment}</c>).</summary>\n", source.Text);
        Assert.Contains($"/// <summary>Gets the icon <c>prefix{comment}:icon{comment}</c>.</summary>\n", source.Text);
        Assert.Contains($"/// <summary>Gets the icon <c>prefix{comment}:alias{comment}</c>.</summary>\n", source.Text);
    }

    [Fact]
    public void Generate_CommentsAreValidXml()
    {
        var result = Generate([("a.json", """{ "prefix": "a", "info": { "name": "\u0000\u001b\uffff\ud800|\ud83d\ude00" }, "icons": {} }""", null)], "");
        Assert.Empty(result.Diagnostics);
        var source = Assert.Single(result.Sources);
        Assert.Contains("/// <summary>Provides the     |\ud83d\ude00 icon set (<c>a</c>).</summary>\n", source.Text);
    }

    [Theory]
    [InlineData(";")]
    [InlineData(",")]
    [InlineData(" , ; ,")]
    public void Generate_IconsWithoutNamesGeneratesEveryIcon(string icons)
    {
        var result = Generate(
            [("a.json", """{ "prefix": "a", "icons": { "home": { "body": "" }, "other": { "body": "" } } }""", new() { ["IconifyIcons"] = icons })],
            """
            using Meziantou.Framework;
            public static class Usage
            {
                public static object[] Icons => [Iconify.A.Icons.Home, Iconify.A.Icons.Other];
            }
            """);
        Assert.Empty(result.Diagnostics);
        Assert.Single(result.Sources);
    }

    [Theory]
    [InlineData("iconify", "")]
    [InlineData("a", "Iconify")]
    public void Generate_ClassNameOfTheExtendedType(string prefix, string className)
    {
        var result = Generate(
            [("a.json", $$$"""{ "prefix": "{{{prefix}}}", "icons": { "home": { "body": "" } } }""", new() { ["IconifyClassName"] = className })],
            """
            using Meziantou.Framework;
            public static class Usage
            {
                public static object Icon => Iconify.IconifyIconSet.Icons.Home;
            }
            """);
        Assert.Empty(result.Diagnostics);
        Assert.Equal("Iconify.IconifyIconSet.g.cs", Assert.Single(result.Sources).HintName);
    }

    [Fact]
    public async Task Build_IconsMetadata()
    {
        // The metadata go through the generated .editorconfig file, which the tests that run the generator do not use
        var output = await RunDotNet(
            """
            <IconifyIconSet Include="demo.json" ClassName="One" Icons="home;settings*;missing-1*" />
            <IconifyIconSet Include="./demo.json" ClassName="One" Icons="home;settings*;missing-1*" />
            <IconifyIconSet Include="lines.json" Icons="
              home;
              settings*;
              missing-2
            " />
            <IconifyIconSet Include="quote.json" Icons="it's;home;missing-'3'" />
            <IconifyIconSet Include="empty.json" Icons="$(UndefinedIcons);$(UndefinedIcons)" />
            """,
            ["build", "-nologo", "--disable-build-servers"],
            expectedExitCode: 0);

        Assert.Contains("MFICONIFY004: The pattern 'missing-1*' of the Icons metadata matches no icon", output);
        Assert.Contains("MFICONIFY004: The pattern 'missing-2' of the Icons metadata matches no icon", output);
        Assert.Contains("MFICONIFY004: The pattern 'missing-'3'' of the Icons metadata matches no icon", output);
        Assert.DoesNotContain("The pattern 'it's'", output);
        Assert.DoesNotContain("The pattern 'home'", output);
        Assert.DoesNotContain("The pattern 'settings*'", output);
    }

    [Theory]
    [InlineData("""<IconifyIconSet Include="demo.json" ClassName="A" Icons="home" /><IconifyIconSet Include="./demo.json" ClassName="B" Icons="other" />""", "demo.json")]
    [InlineData("""<IconifyIconSet Include="mdi" Version="1.0.0" ClassName="A" /><IconifyIconSet Include="mdi" Version="1.0.0" ClassName="B" />""", "mdi.json")]
    [InlineData("""<IconifyIconSet Include="demo.json" ClassName="fooBar" /><IconifyIconSet Include="demo.json" ClassName="foobar" />""", "demo.json")]
    [InlineData("""<IconifyIconSet Include="demo.json" Icons="it's" /><IconifyIconSet Include="demo.json" Icons="It's" />""", "demo.json")]
    public async Task Build_SameFileWithDifferentMetadata(string items, string fileName)
    {
        // The error is reported before the download of the files
        var output = await RunDotNet(items, ["msbuild", "-nologo", "-nodeReuse:false", "-target:IconifyResolveIconSets", "-property:IconifyIconSetsBaseUrl=http://localhost:1"], expectedExitCode: 1);
        Assert.Contains("error MFICONIFY005: Several IconifyIconSet items with different ClassName or Icons metadata use the icon set '", output);
        Assert.Contains(fileName, output);
        Assert.DoesNotContain("localhost", output);
    }

    private static async Task<string> RunDotNet(string items, string[] arguments, int expectedExitCode)
    {
        await using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("demo.json", """{ "prefix": "demo", "icons": { "home": { "body": "" }, "settings-a": { "body": "" }, "other": { "body": "" } } }""");
        directory.CreateTextFile("lines.json", """{ "prefix": "lines", "icons": { "home": { "body": "" }, "settings-a": { "body": "" }, "other": { "body": "" } } }""");
        directory.CreateTextFile("quote.json", """{ "prefix": "quote", "icons": { "home": { "body": "" }, "it's": { "body": "" } } }""");
        directory.CreateTextFile("empty.json", """{ "prefix": "empty", "icons": { "home": { "body": "" }, "other": { "body": "" } } }""");
        directory.CreateTextFile("Usage.cs", """
            using Meziantou.Framework;
            public static class Usage
            {
                public static object[] Icons => [Iconify.One.Icons.Home, Iconify.One.Icons.SettingsA, Iconify.Lines.Icons.Home, Iconify.Lines.Icons.SettingsA, Iconify.Quote.Icons.Home, Iconify.Quote.Icons.ItS, Iconify.Empty.Icons.Home, Iconify.Empty.Icons.Other];
            }
            """);
        directory.CreateTextFile("Sample.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net{Environment.Version.Major}.0</TargetFramework>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="{typeof(Iconify).Assembly.Location}" />
                <Analyzer Include="{typeof(IconifySourceGenerator).Assembly.Location}" />
                {items}
              </ItemGroup>
              <Import Project="{Path.Combine(AppContext.BaseDirectory, "Meziantou.Framework.Iconify.targets")}" />
            </Project>
            """);

        var result = await ProcessWrapper.Create("dotnet")
            .WithArguments(arguments)
            .WithWorkingDirectory(directory.FullPath)
            .WithValidation(ProcessValidationMode.None)
            .ExecuteBufferedAsync(XunitCancellationToken);
        var output = string.Join('\n', result.Output);
        Assert.True(result.ExitCode == expectedExitCode, output);
        return output;
    }

    [Fact]
    public void Generate_IgnoresOtherAdditionalFiles()
    {
        var result = Generate([("a.json", """{ "prefix": "a", "icons": {} }""", new() { ["IconifyIconSet"] = "false" })], "");
        Assert.Empty(result.Diagnostics);
        Assert.Empty(result.Sources);
    }

    // Roslyn reuses the metadata and the assembly symbols only when the compilations share the same reference instances
    private static readonly Lazy<MetadataReference[]> References = new(() => ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(Path.PathSeparator)
        .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(path) is "netstandard.dll" or "mscorlib.dll")
        .Select(path => MetadataReference.CreateFromFile(path))
        .Append(MetadataReference.CreateFromFile(typeof(Iconify).Assembly.Location))
        .ToArray());

    private static GenerationResult Generate((string Path, string Content, Dictionary<string, string>? Metadata)[] files, string source, string? visibility = null)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var compilation = CSharpCompilation.Create(
            "compilation",
            [CSharpSyntaxTree.ParseText(source, parseOptions)],
            References.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        var additionalTexts = files.Select(file => (AdditionalText)new TestAdditionalText(file.Path, file.Content)).ToImmutableArray();
        var globalOptions = new Dictionary<string, string>(StringComparer.Ordinal);
        if (visibility is not null)
        {
            globalOptions["build_property.IconifyVisibility"] = visibility;
        }

        var fileOptions = files.ToDictionary(
            file => file.Path,
            file =>
            {
                var options = new Dictionary<string, string>(StringComparer.Ordinal) { ["build_metadata.AdditionalFiles.IconifyIconSet"] = "true" };
                foreach (var (key, value) in file.Metadata ?? [])
                {
                    options["build_metadata.AdditionalFiles." + key] = value;
                }

                return options;
            },
            StringComparer.Ordinal);

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new IconifySourceGenerator().AsSourceGenerator()],
            additionalTexts: additionalTexts,
            parseOptions: parseOptions,
            optionsProvider: new TestOptionsProvider(globalOptions, fileOptions));

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);
        var runResult = driver.GetRunResult();

        // The generated code must compile without warnings
        var compilationDiagnostics = outputCompilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning).ToList();
        Assert.Empty(compilationDiagnostics);

        var sources = runResult.Results.SelectMany(result => result.GeneratedSources).Select(generated => (generated.HintName, Text: generated.SourceText.ToString())).ToList();
        return new GenerationResult(generatorDiagnostics, sources);
    }

    private sealed record GenerationResult(ImmutableArray<Diagnostic> Diagnostics, List<(string HintName, string Text)> Sources);

    private sealed class TestAdditionalText(string path, string content) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
    }

    private sealed class TestOptionsProvider(Dictionary<string, string> globalOptions, Dictionary<string, Dictionary<string, string>> fileOptions) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions => new TestOptions(globalOptions);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new TestOptions([]);

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new TestOptions(fileOptions.TryGetValue(textFile.Path, out var options) ? options : []);
    }

    private sealed class TestOptions(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }
}
