using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using TestUtilities;

namespace Meziantou.Framework.ResxSourceGenerator.Tests;

public sealed class ResxGeneratorTest
{
    private sealed record GenerationResult(GeneratorDriverRunResult Result, byte[] Assembly)
    {
        public IEnumerable<SyntaxTree> GeneratedTrees => Result.GeneratedTrees;
        public SyntaxTree SyntaxTree => Result.GeneratedTrees.Single();
        public string GeneratedFilePath => SyntaxTree.FilePath;
        public string GeneratedFileName => Path.GetFileName(SyntaxTree.FilePath);
        public SyntaxNode GeneratedFileRoot => SyntaxTree.GetRoot();
    }

    private static async Task<Compilation> CreateCompilation(string source = "", bool useNetStandard = false, CSharpParseOptions? parseOptions = null, bool useNetFramework = false)
    {
        if (useNetFramework)
        {
            return CreateCompilation(await NuGetHelpers.GetNuGetMetadataReferences("Microsoft.NETFramework.ReferenceAssemblies.net472", "1.0.3", ""));
        }

        if (useNetStandard)
        {
            return CreateCompilation(await NuGetHelpers.GetNuGetMetadataReferences("NETStandard.Library", "2.0.3", "build/netstandard2.0/ref/"));
        }

        var netcoreRef = await NuGetHelpers.GetNuGetMetadataReferences("Microsoft.NETCore.App.Ref", "10.0.0", "ref/net10.0/");
        var desktopRef = await NuGetHelpers.GetNuGetMetadataReferences("Microsoft.WindowsDesktop.App.Ref", "10.0.0", "ref/net10.0/");
        return CreateCompilation([.. netcoreRef, .. desktopRef]);

        Compilation CreateCompilation(MetadataReference[] references)
            => CSharpCompilation.Create("compilation",
                [CSharpSyntaxTree.ParseText(source, parseOptions)],
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static async Task<GenerationResult> GenerateFiles((string ResxPath, string ResxContent)[] files, OptionProvider optionProvider, bool mustCompile = true, string source = "", bool useNetStandard = false, CSharpParseOptions? parseOptions = null, bool useNetFramework = false)
    {
        var compilation = await CreateCompilation(source, useNetStandard, parseOptions, useNetFramework);
        var additionalTexts = files.Select(file => (AdditionalText)new TestAdditionalText(file.ResxPath, file.ResxContent)).ToArray();

        var generator = new ResxGenerator().AsSourceGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator],
            additionalTexts: additionalTexts,
            parseOptions: parseOptions,
            optionsProvider: optionProvider);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics);
        var runResult = driver.GetRunResult();

        using var ms = new MemoryStream();
        var result = outputCompilation.Emit(ms);
        if (mustCompile)
        {
            Assert.Empty(result.Diagnostics);
            Assert.True(result.Success);
            Assert.NotEmpty(runResult.GeneratedTrees);
        }

        return new(runResult, ms.ToArray());
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeFiles((string ResxPath, string ResxContent)[] files, OptionProvider optionProvider, bool useNetFramework = false)
    {
        var compilation = await CreateCompilation(useNetFramework: useNetFramework);
        var additionalTexts = files.Select(file => (AdditionalText)new TestAdditionalText(file.ResxPath, file.ResxContent)).ToImmutableArray();
        var analyzerOptions = new AnalyzerOptions(additionalTexts, optionProvider);
        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new ResxGeneratorAnalyzer());
        var compilationWithAnalyzers = compilation.WithAnalyzers(analyzers, new CompilationWithAnalyzersOptions(analyzerOptions, onAnalyzerException: null, concurrentAnalysis: true, logAnalyzerExecutionTime: false, reportSuppressedDiagnostics: false));
        return await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("internal")]
    [InlineData("dummy")]
    public async Task GenerateInternalClasses(string? visibility)
    {
        var element = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value")));
        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Visibility = visibility,
        });
        Assert.True(result.GeneratedFileRoot.AreTypesInternal());
    }

    [Theory]
    [InlineData("public")]
    [InlineData("Public")]
    public async Task GeneratePublicClasses(string visibility)
    {
        var element = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value")));
        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Visibility = visibility,
        });
        Assert.True(result.GeneratedFileRoot.AreTypesPublic());
    }

    [Fact]
    public async Task GenerateProperties()
    {
        var element = new XElement("root",
            new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value")),
            new XElement("data", new XAttribute("name", "HelloWorld"), new XElement("value", "Hello {0}!")),
            new XElement("data", new XAttribute("name", "Image1"), new XAttribute("type", "System.Resources.ResXFileRef, System.Windows.Forms"), new XElement("value", @"Resources\Image1.png;System.Drawing.Bitmap, System.Drawing, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a"))
            );

        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
            ResourceName = "test",
        });
        Assert.Equal("test.resx.g.cs", Path.GetFileName(result.GeneratedFilePath));
        var fileContent = result.GeneratedFileRoot.ToFullString();
        Assert.Contains("Sample", fileContent);
        Assert.DoesNotContain("FormatSample", fileContent, ignoreCase: true);
        Assert.Contains("HelloWorld", fileContent);
        Assert.Contains("FormatHelloWorld(object? arg0)", fileContent);
        Assert.Contains("public static global::System.Drawing.Bitmap? @Image1", fileContent);
    }

    [Theory]
    [InlineData("He\"llo")]
    [InlineData(@"a\tb")]
    [InlineData(@"Path\To")]
    [InlineData("Line1\nLine2")]
    public async Task ResourceNamesWithSpecialCharactersAreEscaped(string name)
    {
        var element = new XElement("root",
            new XElement("data", new XAttribute("name", name), new XElement("value", "Value {0}")));

        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
            ResourceName = "test",
        });

        // The literal must round-trip to the exact key of the resx entry, otherwise the lookup silently returns null
        var fileContent = result.GeneratedFileRoot.ToFullString();
        var literal = SymbolDisplay.FormatLiteral(name, quote: true);
        Assert.Contains("GetString(" + literal + ")", fileContent);
        Assert.Contains(" = " + literal + ";", fileContent);
    }

    [Fact]
    public async Task ResourceFileNameWithSpecialCharactersIsEscaped()
    {
        var element = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value")));
        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
            ResourceName = @"My\Resource""Name",
        });

        var fileContent = result.GeneratedFileRoot.ToFullString();
        Assert.Contains("new global::System.Resources.ResourceManager(" + SymbolDisplay.FormatLiteral(@"My\Resource""Name", quote: true), fileContent);
    }

    [Fact]
    public async Task InlineTypedValueUsesTheTypeAttribute()
    {
        // A typed value that is not a file reference carries its type in the type attribute, not in the value
        var element = new XElement("root",
            new XElement("data",
                new XAttribute("name", "MyColor"),
                new XAttribute("type", "System.Drawing.Color, System.Drawing"),
                new XElement("value", "Red")));

        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
            ResourceName = "test",
        });

        var fileContent = result.GeneratedFileRoot.ToFullString();
        Assert.Contains("public static global::System.Drawing.Color? @MyColor", fileContent);
        Assert.DoesNotContain("global::?", fileContent);
    }

    [Fact]
    public async Task ResourceWithUnknownTypeIsSkippedInsteadOfBreakingTheCompilation()
    {
        var element = new XElement("root",
            new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value")),
            new XElement("data", new XAttribute("name", "Mystery"), new XAttribute("type", ""), new XElement("value", "?")));

        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
            ResourceName = "test",
        });

        var fileContent = result.GeneratedFileRoot.ToFullString();
        Assert.DoesNotContain("global::?", fileContent);
        Assert.Contains("@Sample", fileContent);
    }

    [Fact]
    public async Task ResourceNamesMappingToTheSameIdentifierDoNotCollide()
    {
        var element = new XElement("root",
            new XElement("data", new XAttribute("name", "Hello World"), new XElement("value", "a")),
            new XElement("data", new XAttribute("name", "Hello-World"), new XElement("value", "b")));

        // GenerateFiles asserts the generated code compiles, which is the point of the test
        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
            ResourceName = "test",
        });

        // Both entries must be reachable: "Hello World" sorts first and keeps the name, "Hello-World" is suffixed
        Assert.Contains("Hello_World", result.GeneratedFileRoot.GetMemberNames());
        Assert.Contains("Hello_World1", result.GeneratedFileRoot.GetMemberNames());

        // ...and the key type must agree with the resource type on which entry got which name
        var fileContent = result.GeneratedFileRoot.ToFullString();
        Assert.Contains("public const string @Hello_World = \"Hello World\";", fileContent);
        Assert.Contains("public const string @Hello_World1 = \"Hello-World\";", fileContent);
    }

    [Theory]
    [InlineData("ResourceManager")]
    [InlineData("Culture")]
    [InlineData("GetString")]
    [InlineData("GetObject")]
    [InlineData("GetStream")]
    public async Task ResourceNamesCannotShadowTheGeneratedMembers(string name)
    {
        var element = new XElement("root",
            new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "a")),
            new XElement("data", new XAttribute("name", name), new XElement("value", "b")));

        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
            ResourceName = "test",
        });

        // The resource keeps a usable member, and the member the class always declares is untouched
        var memberNames = result.GeneratedFileRoot.GetMemberNames();
        Assert.Contains(name, memberNames);
        Assert.Contains(name + "1", memberNames);
        Assert.Contains("Sample", memberNames);
        Assert.Contains("public const string @" + name + " = \"" + name + "\";", result.GeneratedFileRoot.ToFullString());
    }

    [Fact]
    public async Task AFormatMethodDoesNotCollideWithAResourceOfTheSameName()
    {
        var element = new XElement("root",
            new XElement("data", new XAttribute("name", "Hello"), new XElement("value", "Hello {0}!")),
            new XElement("data", new XAttribute("name", "FormatHello"), new XElement("value", "b")));

        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
            ResourceName = "test",
        });

        // "FormatHello" sorts first and takes the plain name, so Hello's format method is suffixed
        var memberNames = result.GeneratedFileRoot.GetMemberNames();
        Assert.Contains("FormatHello", memberNames);
        Assert.Contains("FormatHello1", memberNames);
        Assert.Contains("Hello", memberNames);
    }

    [Theory]
    [InlineData("")]
    [InlineData("namespace System.Text { internal sealed class CompositeFormat { } }")] // Polyfill
    public async Task FormatMethodsDoNotUseCompositeFormatWhenTheFrameworkDoesNotSupportIt(string source)
    {
        var element = new XElement("root", new XElement("data", new XAttribute("name", "Hello"), new XElement("value", "Hello {0}!")));
        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
            ResourceName = "test",
        }, source: source, useNetStandard: true);

        var fileContent = result.GeneratedFileRoot.ToFullString();
        Assert.Contains("FormatHello(object? arg0)", fileContent);
        Assert.DoesNotContain("CompositeFormat", fileContent);
    }

    [Fact]
    public async Task CompositeFormatHelpersAreOnlyGeneratedWhenUsed()
    {
        var withoutFormat = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value")));
        var withFormat = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value {0}")));
        var options = new OptionProvider { Namespace = "test", ResourceName = "test" };

        var result = await GenerateFiles([("test.resx", withoutFormat.ToString())], options);
        Assert.DoesNotContain("CompositeFormat", result.GeneratedFileRoot.ToFullString());

        result = await GenerateFiles([("test.resx", withFormat.ToString())], options);
        Assert.Contains("CompositeFormat", result.GeneratedFileRoot.ToFullString());
    }

    [Theory]
    [InlineData("_Format")]
    [InlineData("_FormatArray")]
    [InlineData("_GetCompositeFormat")]
    [InlineData("_compositeFormats")]
    public async Task ResourceNamesCannotShadowTheCompositeFormatHelpers(string name)
    {
        var element = new XElement("root", new XElement("data", new XAttribute("name", name), new XElement("value", "Value {0}")));
        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
            ResourceName = "test",
        });

        // A leading "_" is prefixed with another one, which gives the name of a helper
        Assert.Contains("_" + name + "1", result.GeneratedFileRoot.GetMemberNames());
    }

    [Theory]
    [InlineData("Value {0}", "_Format", "test")]
    [InlineData("Value {0}", "_Format", null)]
    [InlineData("Value {0}", "Resources", "test")]
    [InlineData("Value {0} {1} {2} {3}", "_FormatArray", "test")]
    public async Task FormatParameterNamesCannotHideTheCompositeFormatHelpers(string value, string parameterName, string? ns)
    {
        XNamespace generatorNamespace = "https://meziantou.net/meziantou.framework/resxgenerator";
        var element = new XElement("root",
            new XElement("data",
                new XAttribute("name", "Sample"),
                new XElement("value", value),
                new XElement(generatorNamespace + "parameter", new XAttribute("name", parameterName), new XAttribute("typename", "string"))));

        // GenerateFiles asserts the generated code compiles
        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = ns,
            ResourceName = "test",
            ClassName = "Resources",
        });

        var expectedName = parameterName[0] is '_' ? "_" + parameterName : parameterName;
        Assert.Contains("FormatSample(string " + expectedName, result.GeneratedFileRoot.ToFullString());
    }

    [Theory]
    [InlineData("__Format")]
    [InlineData("__FormatArray")]
    [InlineData("__GetCompositeFormat")]
    [InlineData("__compositeFormats")]
    public async Task ClassNameCanBeTheNameOfACompositeFormatHelper(string className)
    {
        var element = new XElement("root",
            new XElement("data", new XAttribute("name", "One"), new XElement("value", "{0}")),
            new XElement("data", new XAttribute("name", "Four"), new XElement("value", "{0} {1} {2} {3}")));

        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
            ResourceName = "test",
            ClassName = className,
        });

        Assert.Contains(className + "1", result.GeneratedFileRoot.GetMemberNames());
    }

    [Fact]
    public async Task GeneratedCodeQualifiesEveryFrameworkTypeReference()
    {
        // A consumer can declare a type or namespace named System, so nothing in the generated code may rely on it
        var element = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value {0}")));
        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
            ResourceName = "test",
        });

        var fileContent = result.GeneratedFileRoot.ToFullString();
        for (var index = fileContent.IndexOf("System.", StringComparison.Ordinal); index >= 0; index = fileContent.IndexOf("System.", index + 1, StringComparison.Ordinal))
        {
            var qualified = index >= 8 && fileContent.AsSpan(index - 8, 8).SequenceEqual("global::".AsSpan());
            Assert.True(qualified, "Unqualified reference: " + fileContent[Math.Max(0, index - 40)..Math.Min(fileContent.Length, index + 40)]);
        }
    }

    [Fact]
    public async Task GenerateProperties_WithFormatParameterMetadata()
    {
        XNamespace generatorNamespace = "https://meziantou.net/meziantou.framework/resxgenerator";
        var element = new XElement("root",
            new XAttribute(XNamespace.Xmlns + "mfrg", generatorNamespace),
            new XElement("data",
                new XAttribute("name", "HelloWorld"),
                new XElement("value", "Hello {0} from {1}!"),
                new XElement(generatorNamespace + "parameter", new XAttribute("name", "name"), new XAttribute("comment", "Name to greet.")),
                new XElement(generatorNamespace + "parameter", new XAttribute("name", "country"), new XAttribute("typename", "global::System.String"), new XAttribute("comment", "Country name."))));

        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
            ResourceName = "test",
        });

        var fileContent = result.GeneratedFileRoot.ToFullString();
        Assert.Contains("FormatHelloWorld(global::System.Globalization.CultureInfo? provider, object? name, global::System.String country)", fileContent);
        Assert.Contains("FormatHelloWorld(object? name, global::System.String country)", fileContent);
        Assert.Contains("<param name=\"name\">Name to greet.</param>", fileContent);
        Assert.Contains("<param name=\"country\">Country name.</param>", fileContent);
        Assert.DoesNotContain("object? arg0", fileContent);
    }

    [Fact]
    public async Task GenerateProperties_WithMissingAndExtraFormatParameterMetadata()
    {
        XNamespace generatorNamespace = "https://meziantou.net/meziantou.framework/resxgenerator";
        var element = new XElement("root",
            new XAttribute(XNamespace.Xmlns + "mfrg", generatorNamespace),
            new XElement("data",
                new XAttribute("name", "HelloWorld"),
                new XElement("value", "Hello {0} from {1}!"),
                new XElement(generatorNamespace + "parameter", new XAttribute("name", "name"), new XAttribute("comment", "Name to greet.")),
                new XElement(generatorNamespace + "parameter", new XAttribute("name", ""), new XAttribute("comment", "Fallback parameter.")),
                new XElement(generatorNamespace + "parameter", new XAttribute("name", "unused"), new XAttribute("comment", "Ignored parameter."))));

        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
            ResourceName = "test",
        });

        var fileContent = result.GeneratedFileRoot.ToFullString();
        Assert.Contains("FormatHelloWorld(object? name, object? arg1)", fileContent);
        Assert.Contains("<param name=\"name\">Name to greet.</param>", fileContent);
        Assert.Contains("<param name=\"arg1\">Fallback parameter.</param>", fileContent);
        Assert.DoesNotContain("unused", fileContent);
        Assert.DoesNotContain("Ignored parameter.", fileContent);
    }

    [Fact]
    public async Task GenerateProperties_WithFallbackFormatParameterNameCollision()
    {
        XNamespace generatorNamespace = "https://meziantou.net/meziantou.framework/resxgenerator";
        var element = new XElement("root",
            new XAttribute(XNamespace.Xmlns + "mfrg", generatorNamespace),
            new XElement("data",
                new XAttribute("name", "HelloWorld"),
                new XElement("value", "Hello {0} from {1}!"),
                new XElement(generatorNamespace + "parameter", new XAttribute("name", "arg1")),
                new XElement(generatorNamespace + "parameter", new XAttribute("name", ""))));

        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
            ResourceName = "test",
        });

        var fileContent = result.GeneratedFileRoot.ToFullString();
        Assert.Contains("FormatHelloWorld(object? arg1, object? arg1_)", fileContent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GenerateProperties_UsesFormatParameterMetadataFromAnyDuplicateEntry(bool parameterMetadataInFirstFile)
    {
        XNamespace generatorNamespace = "https://meziantou.net/meziantou.framework/resxgenerator";
        var elementWithoutParameterMetadata = new XElement("root",
            new XElement("data", new XAttribute("name", "HelloWorld"), new XElement("value", "Hello {0}!")));
        var elementWithParameterMetadata = new XElement("root",
            new XAttribute(XNamespace.Xmlns + "mfrg", generatorNamespace),
            new XElement("data",
                new XAttribute("name", "HelloWorld"),
                new XElement("value", "Hello {0}!"),
                new XElement(generatorNamespace + "parameter", new XAttribute("name", "name"), new XAttribute("typename", "global::System.String"), new XAttribute("comment", "Name to greet."))));

        var firstElement = parameterMetadataInFirstFile ? elementWithParameterMetadata : elementWithoutParameterMetadata;
        var secondElement = parameterMetadataInFirstFile ? elementWithoutParameterMetadata : elementWithParameterMetadata;

        var result = await GenerateFiles(
            [
                ("test.en.resx", firstElement.ToString()),
                ("test.resx", secondElement.ToString()),
            ], new OptionProvider
            {
                Namespace = "test",
                ResourceName = "test",
            });

        var fileContent = result.GeneratedFileRoot.ToFullString();
        Assert.Contains("FormatHelloWorld(global::System.String name)", fileContent);
        Assert.Contains("<param name=\"name\">Name to greet.</param>", fileContent);
    }

    [Fact]
    public async Task GeneratePropertiesFromMultipleResx()
    {
        var element1 = new XElement("root",
            new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value")),
            new XElement("data", new XAttribute("name", "HelloWorld"), new XElement("value", "Hello {0}!"))
            );

        var element2 = new XElement("root",
            new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value")),
            new XElement("data", new XAttribute("name", "HelloWorld2"), new XElement("value", "Hello {0}!"))
            );

        var element3 = new XElement("root",
            new XElement("data", new XAttribute("name", "AAA"), new XElement("value", "Value"))
            );

        var element4 = new XElement("root",
            new XElement("data", new XAttribute("name", "BBB"), new XElement("value", "Value"))
            );

        var result = await GenerateFiles(
            [
                (FullPath.GetTempPath() / "test.resx", element1.ToString()),
                (FullPath.GetTempPath() / "test.en.resx", element2.ToString()),
                (FullPath.GetTempPath() / "test.fr-FR.resx", element3.ToString()),
                (FullPath.GetTempPath() / "test.NewResource.fr.resx", element4.ToString()),
            ], new OptionProvider
            {
                ProjectDir = FullPath.GetTempPath(),
                RootNamespace = "Test",
            });

        Assert.Collection(result.GeneratedTrees.OrderBy(t => t.FilePath, StringComparer.Ordinal),
            tree =>
            {
                var fileContent = tree.GetRoot(XunitCancellationToken).ToFullString();
                Assert.Equal("test.NewResource.resx.g.cs", Path.GetFileName(tree.FilePath));
                Assert.Contains("BBB", fileContent);
            },
            tree =>
            {
                var fileContent = tree.GetRoot(XunitCancellationToken).ToFullString();
                Assert.Equal("test.resx.g.cs", Path.GetFileName(tree.FilePath));
                Assert.Contains("Sample", fileContent);
                Assert.Contains("HelloWorld", fileContent);
                Assert.Contains("AAA", fileContent);
            });
    }

    [Fact]
    public async Task ResxFilesWithSameFileName()
    {
        var element1 = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "from Folder1")));
        var element2 = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "from Folder2")));

        var result = await GenerateFiles(
            [
                (FullPath.GetTempPath() / "proj" / "Folder1" / "Messages.resx", element1.ToString()),
                (FullPath.GetTempPath() / "proj" / "Folder2" / "Messages.resx", element2.ToString()),
            ], new OptionProvider
            {
                ProjectDir = FullPath.GetTempPath() / "proj",
                RootNamespace = "Test",
            });

        Assert.Collection(result.GeneratedTrees.OrderBy(t => t.FilePath, StringComparer.Ordinal),
            tree =>
            {
                Assert.Equal("Folder1.Messages.resx.g.cs", Path.GetFileName(tree.FilePath));
                Assert.Equal("Test.Folder1", tree.GetRoot(XunitCancellationToken).GetNamespace());
            },
            tree =>
            {
                Assert.Equal("Folder2.Messages.resx.g.cs", Path.GetFileName(tree.FilePath));
                Assert.Equal("Test.Folder2", tree.GetRoot(XunitCancellationToken).GetNamespace());
            });
    }

    [Theory]
    [InlineData("fr")]
    [InlineData("fil")]
    [InlineData("fr-FR")]
    [InlineData("zh-Hans")]
    [InlineData("sr-Latn-RS")]
    [InlineData("es-419")]
    public async Task SatelliteResxFilesAreGroupedWithTheNeutralFile(string culture)
    {
        var element = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value")));

        var result = await GenerateFiles(
            [
                (FullPath.GetTempPath() / "proj" / "Messages.resx", element.ToString()),
                (FullPath.GetTempPath() / "proj" / $"Messages.{culture}.resx", element.ToString()),
            ], new OptionProvider
            {
                ProjectDir = FullPath.GetTempPath() / "proj",
                RootNamespace = "Test",
            });

        Assert.Equal("Messages.resx.g.cs", result.GeneratedFileName);
    }

    [Theory]
    [InlineData("Backup")]
    [InlineData("v2")]
    [InlineData("Design")]
    public async Task NonCultureSuffixesAreTheirOwnResource(string suffix)
    {
        var element = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value")));

        var result = await GenerateFiles(
            [
                (FullPath.GetTempPath() / "proj" / "Messages.resx", element.ToString()),
                (FullPath.GetTempPath() / "proj" / $"Messages.{suffix}.resx", element.ToString()),
            ], new OptionProvider
            {
                ProjectDir = FullPath.GetTempPath() / "proj",
                RootNamespace = "Test",
            });

        var fileNames = result.GeneratedTrees.Select(tree => Path.GetFileName(tree.FilePath)).Order(StringComparer.Ordinal);
        Assert.Equal(new[] { $"Messages.{suffix}.resx.g.cs", "Messages.resx.g.cs" }.Order(StringComparer.Ordinal), fileNames);
    }

    [Fact]
    public async Task GenerationSucceedsWhenProjectDirIsNotProvided()
    {
        // The project directory is only set by the props shipped in the package, so a project referencing the
        // analyzer directly leaves it unset. The assembly name must not be used as a directory in that case.
        var element = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value")));
        var result = await GenerateFiles([(FullPath.GetTempPath() / "elsewhere" / "test.resx", element.ToString())], new OptionProvider
        {
            Namespace = "test",
        });

        var fileContent = result.GeneratedFileRoot.ToFullString();
        Assert.Contains("// ResourceName: test", fileContent);
        Assert.Equal("test.resx.g.cs", result.GeneratedFileName);
    }

    [Fact]
    public async Task ComputeNamespace_RootDir()
    {
        var result = await GenerateFiles([(FullPath.GetTempPath() / "dir" / "proj" / "test.resx", new XElement("root").ToString())], new OptionProvider
        {
            ProjectDir = FullPath.GetTempPath() / "dir" / "proj",
            RootNamespace = "proj",
        });
        Assert.Equal("proj", result.GeneratedFileRoot.GetNamespace());
    }

    [Fact]
    public async Task ComputeNamespace_SubFolder()
    {
        var result = await GenerateFiles([(FullPath.GetTempPath() / "dir" / "proj" / "A" / "test.resx", new XElement("root").ToString())], new OptionProvider
        {
            ProjectDir = FullPath.GetTempPath() / "dir" / "proj",
            RootNamespace = "proj",
        });
        Assert.Equal("proj.A", result.GeneratedFileRoot.GetNamespace());
    }

    [Fact]
    public async Task WrongResx_Warning()
    {
        var files = new[] { ("test.resx", "invalid xml") };
        var options = new OptionProvider
        {
            ResourceName = "resource",
            Namespace = "test",
        };

        var (result, _) = await GenerateFiles(files, options, mustCompile: false);
        Assert.Empty(result.Diagnostics);
        Assert.Empty(result.GeneratedTrees);

        var diagnostic = Assert.Single(await AnalyzeFiles(files, options));
        Assert.Equal("MFRG0001", diagnostic.Id);
        Assert.StartsWith("Couldn't parse Resx file 'test.resx': ", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal("test.resx", diagnostic.Location.GetLineSpan().Path);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\r\n")]
    public async Task WrongResx_WarningHasThePositionOfTheError(string newLine)
    {
        // C# ends a line at U+2028, but XML does not
        var content = "<root>" + newLine + "\u2028<data>" + newLine + "  </error>";
        var diagnostic = Assert.Single(await AnalyzeFiles([("test.resx", content)], new OptionProvider { ResourceName = "resource", Namespace = "test" }));
        Assert.Equal("MFRG0001", diagnostic.Id);
        Assert.Equal(new LinePosition(2, 4), diagnostic.Location.GetLineSpan().StartLinePosition);
        Assert.Equal(content.IndexOf("error", StringComparison.Ordinal), diagnostic.Location.SourceSpan.Start);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\n\n")]
    public async Task EmptyResx_WarningIsAboutTheFile(string content)
    {
        var diagnostic = Assert.Single(await AnalyzeFiles([("test.resx", content)], new OptionProvider { ResourceName = "resource", Namespace = "test" }));
        Assert.Equal("MFRG0001", diagnostic.Id);
        Assert.Equal("test.resx", diagnostic.Location.GetLineSpan().Path);
    }

    [Fact]
    public async Task InconsistentMetadata_Warning()
    {
        var element = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value")));
        var files = new[]
        {
            (ResxPath: "test.resx", ResxContent: element.ToString()),
            (ResxPath: "test.fr.resx", ResxContent: element.ToString()),
        };
        var options = new OptionProvider
        {
            PerFileMetadata = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal)
            {
                ["test.resx"] = new(StringComparer.Ordinal) { ["Namespace"] = "A" },
                ["test.fr.resx"] = new(StringComparer.Ordinal) { ["Namespace"] = "B" },
            },
        };

        var (result, _) = await GenerateFiles(files, options, mustCompile: false);
        Assert.Empty(result.Diagnostics);
        Assert.Empty(result.GeneratedTrees);

        var diagnostics = await AnalyzeFiles(files, options);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("MFRG0004", diagnostic.Id);
        Assert.Equal("test.fr.resx", diagnostic.Location.GetLineSpan().Path);
    }

    [Fact]
    public async Task EmptyMetadataIsNotInconsistent()
    {
        // MSBuild reports an unset metadata as an empty value, so only the neutral resx file carries the resource name
        var element = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value")));
        var files = new[]
        {
            (ResxPath: "test.fr.resx", ResxContent: element.ToString()),
            (ResxPath: "test.resx", ResxContent: element.ToString()),
        };
        var options = new OptionProvider
        {
            Namespace = "test",
            PerFileMetadata = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal)
            {
                ["test.resx"] = new(StringComparer.Ordinal) { ["DefaultResourceName"] = "Sample.Test" },
                ["test.fr.resx"] = new(StringComparer.Ordinal) { ["DefaultResourceName"] = "" },
            },
        };

        var result = await GenerateFiles(files, options);
        Assert.Contains("Sample.Test", result.GeneratedFileRoot.ToFullString());

        var diagnostics = await AnalyzeFiles(files, options);
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("\r")]
    [InlineData("\n")]
    [InlineData("\u0085")]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    public async Task TextsCannotAddCodeAfterTheDocumentationComments(string lineTerminator)
    {
        var text = "{0}" + lineTerminator + "public static string Injected() => \"\"; //";
        XNamespace generatorNamespace = "https://meziantou.net/meziantou.framework/resxgenerator";
        XElement CreateFile(string name) => new("root",
            new XElement("data",
                new XAttribute("name", name),
                new XElement("value", text),
                new XElement("comment", text),
                new XElement(generatorNamespace + "parameter", new XAttribute("name", "value"), new XAttribute("comment", text))));

        var result = await GenerateFiles(
            [
                ("test.resx", ToXml(CreateFile("Neutral" + text))),
                ("test.fr.resx", ToXml(CreateFile("Localized" + text))),
            ], new OptionProvider { Namespace = "test", ResourceName = "test" });

        Assert.Contains(result.GeneratedFileRoot.GetMemberNames(), name => name.StartsWith("Neutral", StringComparison.Ordinal));
        Assert.Contains(result.GeneratedFileRoot.GetMemberNames(), name => name.StartsWith("Localized", StringComparison.Ordinal));
        Assert.DoesNotContain("Injected", result.GeneratedFileRoot.GetMemberNames());

        // An XML writer that keeps the line terminators, which XElement.ToString normalizes
        static string ToXml(XElement element)
        {
            using var writer = new StringWriter();
            using (var xmlWriter = System.Xml.XmlWriter.Create(writer, new System.Xml.XmlWriterSettings { NewLineHandling = System.Xml.NewLineHandling.Entitize, OmitXmlDeclaration = true }))
            {
                element.WriteTo(xmlWriter);
            }

            return writer.ToString();
        }
    }

    [Theory]
    [InlineData("System.Environment+SpecialFolder, mscorlib", "global::System.Environment.SpecialFolder?")]
    [InlineData("System.Byte[], mscorlib", "global::System.Byte[]?")]
    [InlineData("System.Int32[,], mscorlib", "global::System.Int32[,]?")]
    [InlineData("System.Resources.ResXNullRef, System.Windows.Forms", "global::System.Object?")]
    public async Task ResourceTypes(string type, string expectedType)
    {
        var element = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XAttribute("type", type), new XElement("value", "")));
        var files = new[] { ("test.resx", element.ToString()) };
        var options = new OptionProvider { Namespace = "test", ResourceName = "test" };

        var result = await GenerateFiles(files, options);
        Assert.Contains("public static " + expectedType + " @Sample", result.GeneratedFileRoot.ToFullString());
        Assert.Empty(await AnalyzeFiles(files, options));
    }

    [Theory]
    [InlineData("int Injected; public static global::System.String", null)]
    [InlineData("System.Collections.Generic.List`1[[System.String, mscorlib]], mscorlib", null)]
    [InlineData("System..String", null)]
    [InlineData("", null)]
    [InlineData("System.Resources.ResXFileRef, System.Windows.Forms", "a.txt;Foo<Bar>, mscorlib")]
    [InlineData("System.Resources.ResXFileRef, System.Windows.Forms", "a.txt")]
    public async Task InvalidResourceTypesAreReported(string type, string? value)
    {
        var element = new XElement("root",
            new XElement("data", new XAttribute("name", "Invalid"), new XAttribute("type", type), new XElement("value", value)),
            new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value")));
        var files = new[] { ("test.resx", element.ToString()) };
        var options = new OptionProvider { Namespace = "test", ResourceName = "test", GenerateKeyNamesType = "false" };

        var result = await GenerateFiles(files, options);
        Assert.Contains("Sample", result.GeneratedFileRoot.GetMemberNames());
        Assert.DoesNotContain("Invalid", result.GeneratedFileRoot.GetMemberNames());
        Assert.DoesNotContain("Injected", result.GeneratedFileRoot.GetMemberNames());

        var diagnostic = Assert.Single(await AnalyzeFiles(files, options));
        Assert.Equal("MFRG0006", diagnostic.Id);
        Assert.Contains("'Invalid' of 'test.resx'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task SerializedObjectsAreNotText()
    {
        var element = new XElement("root",
            new XElement("data", new XAttribute("name", "Blob"), new XAttribute("mimetype", "application/x-microsoft.net.object.binary.base64"), new XElement("value", "AAEC")),
            new XElement("data", new XAttribute("name", "Image"), new XAttribute("type", "System.Drawing.Bitmap, System.Drawing"), new XAttribute("mimetype", "application/x-microsoft.net.object.bytearray.base64"), new XElement("value", "AAEC")));

        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider { Namespace = "test", ResourceName = "test" });
        var fileContent = result.GeneratedFileRoot.ToFullString();
        Assert.Contains("public static global::System.Object? @Blob", fileContent);
        Assert.Contains("public static global::System.Drawing.Bitmap? @Image", fileContent);
    }

    [Theory]
    [InlineData("Value", 0)]
    [InlineData("{0,10}", 1)]
    [InlineData("{0,-10:N2}", 1)]
    [InlineData("{0} {1,-5:N2}", 2)]
    [InlineData("{0 , -5 :N2}", 1)]
    [InlineData("{{0}}", 0)]
    [InlineData("{{{0}}}", 1)]
    [InlineData("{{{{{2}", 3)]
    [InlineData("{0:yyyy-MM-dd, HH:mm}", 1)]
    [InlineData("{0:}", 1)]
    [InlineData("{007}", 8)]
    [InlineData("{99}", 100)]
    public void FormatStringParser_NumberOfArguments(string text, int expected)
    {
        Assert.Equal(expected, CompositeFormat.Parse(text).MinimumArgumentCount);
        Assert.Equal(new FormatStringInfo(FormatStringKind.Valid, expected), FormatStringParser.Parse(text, isNetFramework: false));
    }

    [Theory]
    [InlineData("{0,1000000}", true)]
    [InlineData("{0,-9999999}", true)]
    [InlineData("{0,10000000}", false)]
    [InlineData("{0,-99999999}", false)]
    public void FormatStringParser_AlignmentHasTheLimitOfStringFormat(string text, bool isValid)
    {
        var exception = Record.Exception(() => string.Format(CultureInfo.InvariantCulture, text, "value"));
        Assert.Equal(isValid, exception is null);
        Assert.Equal(isValid, FormatStringParser.Parse(text, isNetFramework: false).Kind is FormatStringKind.Valid);
    }

    [Theory]
    [InlineData("{0} {", nameof(FormatStringKind.InvalidFormat))]
    [InlineData("{0} }", nameof(FormatStringKind.InvalidFormat))]
    [InlineData("{ {0}", nameof(FormatStringKind.InvalidFormat))]
    [InlineData("{0} { 1}", nameof(FormatStringKind.InvalidFormat))]
    [InlineData("{0} {1,}", nameof(FormatStringKind.InvalidFormat))]
    [InlineData("{0} {1:a{b}", nameof(FormatStringKind.InvalidFormat))]
    [InlineData("a { color: red }", nameof(FormatStringKind.NotAFormat))]
    [InlineData("[a-z]{2,}", nameof(FormatStringKind.NotAFormat))]
    [InlineData("{", nameof(FormatStringKind.NotAFormat))]
    [InlineData("{100}", nameof(FormatStringKind.TooManyArguments))]
    [InlineData("{0} {3000000}", nameof(FormatStringKind.TooManyArguments))]
    [InlineData("{99999999999}", nameof(FormatStringKind.TooManyArguments))]
    [InlineData("{1}{977690299811}", nameof(FormatStringKind.TooManyArguments))]
    public void FormatStringParser_InvalidFormat(string text, string expectedKind)
    {
        Assert.Equal(new FormatStringInfo(Enum.Parse<FormatStringKind>(expectedKind), ArgumentCount: 0), FormatStringParser.Parse(text, isNetFramework: false));
    }

    [Theory]
    [InlineData("{0:{{N}}}", nameof(FormatStringKind.Valid), 1)] // [string]::Format('{0:{{N}}}', 5) is "{N}" in Windows PowerShell
    [InlineData("{0:a}}b}", nameof(FormatStringKind.Valid), 1)]
    [InlineData("{0:{{} {1:}}}", nameof(FormatStringKind.Valid), 2)]
    [InlineData("{0:N2}}} {1}", nameof(FormatStringKind.Valid), 2)]
    [InlineData("{0}}} {1}", nameof(FormatStringKind.Valid), 2)]
    [InlineData("{0:N2}} {1}", nameof(FormatStringKind.InvalidFormat), 0)]
    [InlineData("{0:{N}}", nameof(FormatStringKind.NotAFormat), 0)]
    [InlineData("{0{{}", nameof(FormatStringKind.NotAFormat), 0)]
    public void FormatStringParser_NetFrameworkSupportsEscapedBracesInTheFormatOfAPlaceholder(string text, string expectedKind, int expectedArgumentCount)
    {
        Assert.Equal(new FormatStringInfo(Enum.Parse<FormatStringKind>(expectedKind), expectedArgumentCount), FormatStringParser.Parse(text, isNetFramework: true));
    }

    [Fact]
    public async Task EscapedBracesInTheFormatOfAPlaceholderDependOnTheFramework()
    {
        var files = new[] { ("test.resx", "<root><data name='A'><value>{0:{{N}}}</value></data></root>") };
        var options = new OptionProvider { Namespace = "test", ResourceName = "test" };

        var result = await GenerateFiles(files, options, useNetFramework: true);
        Assert.Contains("FormatA", result.GeneratedFileRoot.GetMemberNames());
        Assert.Empty(await AnalyzeFiles(files, options, useNetFramework: true));

        result = await GenerateFiles(files, options);
        Assert.DoesNotContain("FormatA", result.GeneratedFileRoot.GetMemberNames());
        Assert.Equal("MFRG0005", Assert.Single(await AnalyzeFiles(files, options)).Id);
    }

    [Theory]
    [InlineData("{0} {")]
    [InlineData("{100}")]
    [InlineData("{99999999999}")]
    public async Task InvalidFormatsAreReportedAndDoNotStopTheGeneration(string value)
    {
        var files = new[]
        {
            ("test.resx", $"""
            <root>
              <data name="Css"><value>a {"{"} color: red {"}"}</value></data>
              <data name="Invalid"><value>{value}</value></data>
              <data name="Sample"><value>{"{0}"}</value></data>
            </root>
            """),
        };
        var options = new OptionProvider { Namespace = "test", ResourceName = "test" };

        var result = await GenerateFiles(files, options);
        var memberNames = result.GeneratedFileRoot.GetMemberNames();
        Assert.Contains("Css", memberNames);
        Assert.Contains("Invalid", memberNames);
        Assert.DoesNotContain("FormatInvalid", memberNames);
        Assert.Contains("FormatSample", memberNames);

        var diagnostic = Assert.Single(await AnalyzeFiles(files, options));
        Assert.Equal("MFRG0005", diagnostic.Id);
        Assert.Contains("'Invalid' of 'test.resx'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.Equal("test.resx", diagnostic.Location.GetLineSpan().Path);
        Assert.Equal(new LinePosition(2, 3), diagnostic.Location.GetLineSpan().StartLinePosition);
    }

    [Theory]
    [InlineData("fr")] // Before "resx"
    [InlineData("zh")] // After "resx"
    public async Task TheNeutralFileIsReadFirst(string culture)
    {
        var neutral = """
            <root>
              <data name="Hello"><value>Hello {0}, you are {1}</value><comment>Neutral comment</comment></data>
              <data name="NoComment"><value>Value</value></data>
              <data name="LocalizedNeedsMore"><value>Hello {0}</value></data>
              <data name="Typed" type="System.Int32, mscorlib"><value>1</value></data>
              <data name="Invalid"><value>{0} {</value></data>
            </root>
            """;
        var localized = """
            <root>
              <data name="Hello"><value>Localized {0}</value><comment>Localized comment</comment></data>
              <data name="NoComment"><value>Value</value><comment>Localized comment</comment></data>
              <data name="LocalizedNeedsMore"><value>Localized {2}</value></data>
              <data name="Typed"><value>Localized {0}</value></data>
              <data name="Invalid"><value>Localized {0}</value></data>
              <data name="OnlyLocalized"><value>Only localized</value></data>
            </root>
            """;

        var result = await GenerateFiles([($"test.{culture}.resx", localized), ("test.resx", neutral)], new OptionProvider { Namespace = "test", ResourceName = "test" });
        var fileContent = result.GeneratedFileRoot.ToFullString();
        Assert.Contains("FormatHello(object? arg0, object? arg1)", fileContent);
        Assert.Contains("FormatLocalizedNeedsMore(object? arg0, object? arg1, object? arg2)", fileContent);
        Assert.Contains("global::System.Int32? @Typed", fileContent);
        Assert.Contains("Neutral comment", fileContent);
        Assert.Contains("Only localized", fileContent);
        Assert.DoesNotContain("Localized {", fileContent);
        Assert.DoesNotContain("Localized comment", fileContent);
        Assert.DoesNotContain("FormatTyped", fileContent);
        Assert.DoesNotContain("FormatInvalid", fileContent);
    }

    [Fact]
    public async Task LocalizedTextsThatCannotBeFormattedAreReported()
    {
        var files = new[]
        {
            ("test.resx", "<root><data name='A'><value>{0}</value></data><data name='B'><value>text</value></data></root>"),
            ("test.fr.resx", "<root><data name='A'><value>{ 0 }</value></data><data name='B'><value>{ 0 }</value></data></root>"),
        };
        var options = new OptionProvider { Namespace = "test", ResourceName = "test" };

        Assert.Contains("FormatA", (await GenerateFiles(files, options)).GeneratedFileRoot.GetMemberNames());
        var diagnostic = Assert.Single(await AnalyzeFiles(files, options));
        Assert.Equal("MFRG0005", diagnostic.Id);
        Assert.Contains("'A' of 'test.fr.resx'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("text", true)]
    [InlineData("a { color: red }", false)] // There is no Format method, so the localized texts cannot throw
    [InlineData("{0} {", false)]
    public async Task LocalizedTextsThatCannotBeFormattedAreReportedWhateverTheOrderOfTheFiles(string neutralText, bool hasFormatMethod)
    {
        static string Content(string text) => new XElement("root", new XElement("data", new XAttribute("name", "A"), new XElement("value", text))).ToString();
        var files = new[]
        {
            ("test.resx", Content(neutralText)),
            ("test.de.resx", Content("{ x")), // Before the text that has a placeholder
            ("test.fr.resx", Content("{0}")),
            ("test.zh.resx", Content("{ x")), // After it
        };
        var options = new OptionProvider { Namespace = "test", ResourceName = "test" };

        Assert.Equal(hasFormatMethod, (await GenerateFiles(files, options)).GeneratedFileRoot.GetMemberNames().Contains("FormatA"));
        var diagnostics = await AnalyzeFiles(files, options);
        Assert.All(diagnostics, diagnostic => Assert.Equal("MFRG0005", diagnostic.Id));
        Assert.Equal(
            hasFormatMethod ? ["test.de.resx", "test.zh.resx"] : [],
            diagnostics.Select(diagnostic => diagnostic.Location.GetLineSpan().Path).Where(path => path != "test.resx").Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("My-Folder", "proj.My_Folder")]
    [InlineData("My Folder", "proj.My_Folder")]
    [InlineData("2024", "proj._2024")]
    [InlineData("class", "proj.@class")]
    [InlineData("A.B-C", "proj.A.B_C")]
    [InlineData(".config", "proj.config")]
    [InlineData("caf\u0065\u0301", "proj.caf\u0065\u0301")]
    public async Task FolderNamesAreConvertedToNamespaces(string folder, string expectedNamespace)
    {
        var project = FullPath.GetTempPath() / "dir" / "proj";
        var element = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value {0}")));
        var result = await GenerateFiles([(project / folder / "Messages.resx", element.ToString())], new OptionProvider { ProjectDir = project, RootNamespace = "proj" });
        Assert.Equal(expectedNamespace, result.GeneratedFileRoot.GetNamespace());

        // The names of the embedded resources are not the ones of the namespaces
        Assert.Contains("ResourceManager(\"proj." + folder + ".Messages\"", result.GeneratedFileRoot.ToFullString());
    }

    [Fact]
    public async Task AFileWithoutNameInTheRootFolder()
    {
        // The path of the resource is the root folder, which has no parent
        var root = FullPath.FromPath(Path.GetPathRoot(FullPath.GetTempPath())!);
        var result = await GenerateFiles([(root / ".resx", "<root />")], new OptionProvider { ProjectDir = root / "proj", RootNamespace = "Test", ClassName = "Messages" });
        Assert.Equal("Test", result.GeneratedFileRoot.GetNamespace());
    }

    [Fact]
    public async Task RootNamespaceIsConvertedToANamespace()
    {
        // The root namespace is the name of the project by default
        var project = FullPath.GetTempPath() / "My-App";
        var result = await GenerateFiles([(project / "Messages.resx", "<root />")], new OptionProvider { ProjectDir = project, RootNamespace = "My-App" });
        Assert.Equal("My_App", result.GeneratedFileRoot.GetNamespace());
    }

    [Theory]
    [InlineData("class")]
    [InlineData("record")]
    [InlineData("file")]
    [InlineData("messages")]
    [InlineData("resourceMan")]
    [InlineData("ResourceManager")]
    [InlineData("Culture")]
    [InlineData("GetObject")]
    [InlineData("GetStream")]
    [InlineData("GetString")]
    [InlineData("GetStringWithDefault")]
    [InlineData("Sample")]
    [InlineData("FormatSample")]
    [InlineData("ToString")]
    [InlineData("@class")]
    public async Task ClassNameCanBeAKeywordOrTheNameOfAMember(string name)
    {
        var className = name.TrimStart('@');
        var element = new XElement("root",
            new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value {0}")),
            new XElement("data", new XAttribute("name", "Image"), new XAttribute("type", "System.Drawing.Bitmap, System.Drawing"), new XElement("value", "")));

        foreach (var useNetStandard in new[] { false, true })
        {
            var fromFileName = await GenerateFiles([(className + ".resx", element.ToString())], new OptionProvider { Namespace = "test" }, useNetStandard: useNetStandard, mustCompile: !useNetStandard);
            var fromMetadata = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider { Namespace = "test", ClassName = name }, useNetStandard: useNetStandard, mustCompile: !useNetStandard);
            foreach (var result in new[] { fromFileName, fromMetadata })
            {
                Assert.Equal([className, className + "Names"], result.GeneratedFileRoot.DescendantNodes().OfType<ClassDeclarationSyntax>().Select(type => type.Identifier.ValueText));
            }
        }
    }

    [Theory]
    [InlineData("ClassName", "My Class")]
    [InlineData("ClassName", "A.B")]
    [InlineData("ClassName", "A { } class B")]
    [InlineData("Namespace", "My-Namespace")]
    [InlineData("Namespace", "A..B")]
    [InlineData("Namespace", "global::A")]
    [InlineData("DefaultResourcesNamespace", "2024")]
    public async Task InvalidClassNameAndNamespaceAreReported(string propertyName, string value)
    {
        var files = new[] { ("test.resx", "<root />") };
        var options = new OptionProvider { ResourceName = "test" };
        typeof(OptionProvider).GetProperty(propertyName)!.SetValue(options, value);

        var (result, _) = await GenerateFiles(files, options, mustCompile: false);
        Assert.Empty(result.Diagnostics);
        Assert.Empty(result.GeneratedTrees);

        var diagnostic = Assert.Single(await AnalyzeFiles(files, options));
        Assert.Equal("MFRG0007", diagnostic.Id);
        Assert.Equal($"The value '{value}' of the property '{propertyName}' for 'test.resx' is not a valid C# name", diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("My.class.Namespace", "My.@class.Namespace")]
    [InlineData("My.@class", "My.@class")]
    public async Task NamespaceKeywordsAreEscaped(string ns, string expected)
    {
        var result = await GenerateFiles([("test.resx", "<root><data name='A'><value>{0}</value></data></root>")], new OptionProvider { Namespace = ns, ResourceName = "test" });
        Assert.Equal(expected, result.GeneratedFileRoot.GetNamespace());
    }

    [Fact]
    public async Task FormatCharactersDoNotMakeAnIdentifierUnique()
    {
        // C# ignores the format characters when it compares two identifiers
        var element = new XElement("root",
            new XElement("data", new XAttribute("name", "AB"), new XElement("value", "a")),
            new XElement("data", new XAttribute("name", "A\u200DB"), new XElement("value", "b")),
            new XElement("data", new XAttribute("name", "\u200D"), new XElement("value", "c")));

        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider { Namespace = "test", ResourceName = "test" });
        Assert.Contains("AB", result.GeneratedFileRoot.GetMemberNames());
        Assert.Contains("AB1", result.GeneratedFileRoot.GetMemberNames());
        Assert.Contains("GetString(\"A\u200DB\")", result.GeneratedFileRoot.ToFullString());
    }

    [Theory]
    [InlineData(LanguageVersion.CSharp8)]
    [InlineData(LanguageVersion.Latest)]
    public async Task PublicClassesDoNotGiveWarnings(LanguageVersion languageVersion)
    {
        var parseOptions = new CSharpParseOptions(languageVersion, DocumentationMode.Diagnose);
        var element = new XElement("root", new[] { "Sample", "ToString", "Equals", "GetType", "GetHashCode" }
            .Select(name => new XElement("data", new XAttribute("name", name), new XElement("value", "Value {0} {1}"))));

        // GenerateFiles asserts that the compilation has no warnings
        var result = await GenerateFiles([("test.resx", element.ToString())], new OptionProvider { Namespace = "test", ResourceName = "test", Visibility = "public" }, parseOptions: parseOptions, useNetStandard: languageVersion is LanguageVersion.CSharp8);
        Assert.StartsWith("// <auto-generated/>", result.GeneratedFileRoot.ToFullString());
        Assert.True(result.GeneratedFileRoot.AreTypesPublic());
    }

    [Fact]
    public async Task CommentElementIsInTheDocumentation()
    {
        // The format that Visual Studio writes
        var content = """
            <?xml version="1.0" encoding="utf-8"?>
            <root>
              <xsd:schema id="root" xmlns="" xmlns:xsd="http://www.w3.org/2001/XMLSchema" xmlns:msdata="urn:schemas-microsoft-com:xml-msdata">
                <xsd:element name="root" msdata:IsDataSet="true" />
              </xsd:schema>
              <resheader name="resmimetype">
                <value>text/microsoft-resx</value>
              </resheader>
              <resheader name="version">
                <value>2.0</value>
              </resheader>
              <data name="Title" xml:space="preserve">
                <value>Home {0}</value>
                <comment>Shown on the
            home page</comment>
              </data>
              <data name="Attribute" comment="From the attribute" xml:space="preserve">
                <value>Value</value>
              </data>
              <data name="Image" type="System.Resources.ResXFileRef, System.Windows.Forms">
                <value>Image.png;System.Byte[], mscorlib</value>
                <comment>Logo of the company</comment>
              </data>
            </root>
            """;

        var result = await GenerateFiles([("test.resx", content)], new OptionProvider { Namespace = "test", ResourceName = "test" });
        var documentation = result.GeneratedFileRoot.DescendantNodes().OfType<MemberDeclarationSyntax>()
            .Where(member => member is PropertyDeclarationSyntax or MethodDeclarationSyntax)
            .Select(member => (Name: member is PropertyDeclarationSyntax property ? property.Identifier.ValueText : ((MethodDeclarationSyntax)member).Identifier.ValueText, Text: member.GetLeadingTrivia().ToFullString()))
            .ToLookup(member => member.Name, member => member.Text, StringComparer.Ordinal);

        Assert.Contains("<para>Shown on the", Assert.Single(documentation["Title"]));
        Assert.Contains("/// home page</para>", Assert.Single(documentation["Title"]));
        Assert.HasCount(2, documentation["FormatTitle"]);
        Assert.All(documentation["FormatTitle"], text => Assert.Contains("/// home page</para>", text));
        Assert.Contains("From the attribute", Assert.Single(documentation["Attribute"]));
        Assert.Contains("Logo of the company", Assert.Single(documentation["Image"]));
    }

    [Fact]
    public async Task GeneratedCodeDoesNotDependOnTheFolderOfTheProject()
    {
        var element = new XElement("root", new XElement("data", new XAttribute("name", "Sample"), new XElement("value", "Value")));
        var results = new List<(string FileName, string Content)[]>();
        foreach (var root in new[] { FullPath.GetTempPath() / "clone1", FullPath.GetTempPath() / "other" / "clone2" })
        {
            var result = await GenerateFiles(
                [
                    (root / "proj" / "Folder" / "Messages.resx", element.ToString()),
                    (root / "proj" / "Folder" / "Messages.fr.resx", element.ToString()),
                    (root / "shared" / "Shared.resx", element.ToString()),
                ], new OptionProvider { ProjectDir = root / "proj", RootNamespace = "Test" });

            results.Add([.. result.GeneratedTrees.Select(tree => (tree.FilePath, tree.ToString()))]);
            Assert.All(results[^1], file => Assert.DoesNotContain("clone", file.Content));
        }

        Assert.HasCount(2, results[0]);
        Assert.Equal(results[0], results[1]);
        Assert.Contains("// Files: Folder/Messages.resx, Folder/Messages.fr.resx", results[0][0].Content);
    }

    [Theory]
    [InlineData("false", null, new[] { "Messages_Api", "Messages_Web" })]
    [InlineData(null, null, new[] { "Messages" })] // The metadata is missing: the shape of the name is used
    [InlineData("true", "WEB", new[] { "Messages", "Messages_Api" })]
    [InlineData("true", "fr", new[] { "Messages_Api", "Messages_Web" })] // The culture is not in the name of the file
    public async Task TheCultureComputedByMSBuildGroupsTheFiles(string? withCulture, string? culture, string[] expectedClasses)
    {
        var content = "<root><data name='Sample'><value>Value</value></data></root>";
        var options = new OptionProvider { Namespace = "test", ResourceName = "test", GenerateKeyNamesType = "false" };
        if (withCulture is not null)
        {
            options.PerFileMetadata["Messages.Api.resx"] = new(StringComparer.Ordinal) { ["WithCulture"] = "false" };
            options.PerFileMetadata["Messages.Web.resx"] = new(StringComparer.Ordinal) { ["WithCulture"] = withCulture, ["Culture"] = culture ?? "" };
        }

        var result = await GenerateFiles([("Messages.Web.resx", content), ("Messages.Api.resx", content)], options);
        Assert.Equal(expectedClasses, result.GeneratedTrees
            .SelectMany(tree => tree.GetRoot(XunitCancellationToken).DescendantNodes().OfType<ClassDeclarationSyntax>())
            .Select(type => type.Identifier.ValueText)
            .Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task PropsFile_TheCultureOfAnEmbeddedResourceIsOnlyUsedWhenItIsKnown()
    {
        await using var directory = TemporaryDirectory.Create();
        foreach (var name in new[] { "Unassigned.resx", "Unassigned.fr.resx", "Assigned.resx", "Assigned.fr.resx", "Neutral.fr.resx", "Other.Web.resx" })
        {
            directory.CreateEmptyFile(name);
        }

        // The project that compiles the WPF markup compiles the code before MSBuild assigns the cultures
        var project = directory.CreateTextFile("test.proj", $"""
            <Project>
              <ItemGroup>
                <AdditionalFiles Include="*.resx" />
                <EmbeddedResource Include="Unassigned.resx;Unassigned.fr.resx;Other.Web.resx" />
                <EmbeddedResource Include="Assigned.resx" ManifestResourceName="test.Assigned" WithCulture="false" />
                <EmbeddedResource Include="Assigned.fr.resx" ManifestResourceName="test.Assigned.fr" WithCulture="true" Culture="fr" />
                <EmbeddedResource Include="Neutral.fr.resx" WithCulture="false" />
              </ItemGroup>
              <Import Project="{Path.Combine(AppContext.BaseDirectory, "Meziantou.Framework.ResxSourceGenerator.props")}" />
            </Project>
            """);

        var startInfo = new ProcessStartInfo("dotnet", ["msbuild", project, "-nologo", "-target:AddManifestResourceNameToAdditionalFiles", "-getItem:AdditionalFiles"])
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            WorkingDirectory = directory.FullPath,
        };
        using var process = Process.Start(startInfo)!;
        var output = await process.StandardOutput.ReadToEndAsync(XunitCancellationToken);
        await process.WaitForExitAsync(XunitCancellationToken);
        Assert.True(process.ExitCode is 0, output);

        using var document = JsonDocument.Parse(output);
        var items = document.RootElement.GetProperty("Items").GetProperty("AdditionalFiles").EnumerateArray()
            .Select(item => string.Join(' ', new[] { "Identity", "WithCulture", "Culture", "DefaultResourceName" }.Select(name => item.TryGetProperty(name, out var value) ? value.GetString() : "").Where(value => value is not "")))
            .Order(StringComparer.Ordinal);
        Assert.Equal(
            [
                "Assigned.fr.resx true fr",
                "Assigned.resx false test.Assigned",
                "Neutral.fr.resx false fr",
                "Other.Web.resx false",
                "Unassigned.fr.resx true fr",
                "Unassigned.resx false",
            ], items);
    }

    [Fact]
    public async Task EditingAFileOnlyGeneratesItsGroup()
    {
        static string Content(string value) => $"<root><data name='Sample'><value>{value}</value></data></root>";
        var texts = new[] { "A.resx", "A.fr.resx", "B.resx", "C.resx" }.Select(path => (AdditionalText)new TestAdditionalText(path, Content(path))).ToArray();
        var options = new OptionProvider { Namespace = "test" };
        var compilation = await CreateCompilation();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [new ResxGenerator().AsSourceGenerator()],
            additionalTexts: texts,
            optionsProvider: options,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation, XunitCancellationToken);

        // Another value: only the file and its group change
        driver = driver.ReplaceAdditionalText(texts[1], new TestAdditionalText("A.fr.resx", Content("edited")));
        AssertReasons(IncrementalStepRunReason.Modified, modifiedOutputs: 1);

        // The same resources, at other positions
        driver = driver.ReplaceAdditionalText(texts[2], new TestAdditionalText("B.resx", "\n<!-- Comment -->\n" + Content("B.resx")));
        AssertReasons(IncrementalStepRunReason.Unchanged, modifiedOutputs: 0);

        // The options are read again, but have the same values
        driver = driver.WithUpdatedAnalyzerConfigOptions(new OptionProvider { Namespace = "test" });
        AssertReasons(changedGroupReason: null, modifiedOutputs: 0);

        // A new compilation, as after an edit of a C# file
        compilation = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("class NewClass { }", cancellationToken: XunitCancellationToken));
        AssertReasons(changedGroupReason: null, modifiedOutputs: 0);

        void AssertReasons(IncrementalStepRunReason? changedGroupReason, int modifiedOutputs)
        {
            driver = driver.RunGenerators(compilation, XunitCancellationToken);
            var result = Assert.Single(driver.GetRunResult().Results);
            Assert.HasCount(3, result.GeneratedSources);

            var fileReasons = GetReasons(result.TrackedSteps[ResxGenerator.FilesTrackingName]);
            Assert.HasCount(changedGroupReason is null ? 0 : 1, fileReasons);

            var groupReasons = GetReasons(result.TrackedSteps[ResxGenerator.GroupsTrackingName]);
            Assert.HasCount(modifiedOutputs, groupReasons.Where(reason => reason is IncrementalStepRunReason.Modified));

            var outputReasons = GetReasons(result.TrackedOutputSteps.SelectMany(step => step.Value));
            Assert.HasCount(modifiedOutputs, outputReasons);
        }

        // The steps that did not produce the previous value again
        static IncrementalStepRunReason[] GetReasons(IEnumerable<IncrementalGeneratorRunStep> steps)
            => [.. steps.SelectMany(step => step.Outputs).Select(output => output.Reason).Where(reason => reason is not (IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged))];
    }

    private sealed class OptionProvider : AnalyzerConfigOptionsProvider
    {
        public string? ProjectDir { get; set; }
        public string? RootNamespace { get; set; }
        public string? Namespace { get; set; }
        public string? ClassName { get; set; }
        public string? DefaultResourcesNamespace { get; set; }
        public string? ResourceName { get; set; }
        public string? DefaultResourcesVisibility { get; set; }
        public string? Visibility { get; set; }
        public string? GenerateResourcesType { get; set; }
        public string? GenerateKeyNamesType { get; set; }
        public Dictionary<string, Dictionary<string, string>> PerFileMetadata { get; set; } = new(StringComparer.Ordinal);

        public override AnalyzerConfigOptions GlobalOptions => new Options(this);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Options(this);

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new Options(this, textFile.Path);

        private sealed class Options : AnalyzerConfigOptions
        {
            private readonly OptionProvider _optionProvider;
            private readonly string? _path;

            public Options(OptionProvider optionProvider, string? path = null)
            {
                _optionProvider = optionProvider;
                _path = path;
            }

            public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
            {
                const string BuildMetadata = "build_metadata.AdditionalFiles.";
                const string BuildProperties = "build_property.";
                if (key.StartsWith(BuildMetadata, StringComparison.Ordinal))
                {
                    key = key[BuildMetadata.Length..];
                }
                else if (key.StartsWith(BuildProperties, StringComparison.Ordinal))
                {
                    key = key[BuildProperties.Length..];
                }
                else
                {
                    value = null;
                    return false;
                }

                if (_path is not null && _optionProvider.PerFileMetadata.TryGetValue(_path, out var metadata) && metadata.TryGetValue(key, out value))
                {
                    return true;
                }

                var prop = typeof(OptionProvider).GetProperty(key);
                if (prop != null)
                {
                    var propValue = prop.GetValue(_optionProvider, null) as string;
                    if (propValue is not null)
                    {
                        value = propValue;
                        return true;
                    }
                }

                value = null;
                return false;
            }
        }
    }

    private sealed class TestAdditionalText : AdditionalText
    {
        private readonly SourceText _text;

        public TestAdditionalText(string path, SourceText text)
        {
            Path = path;
            _text = text;
        }
        public TestAdditionalText(string path, string text, Encoding? encoding = null)
            : this(path, SourceText.From(text, encoding))
        {
        }

        public override string Path { get; }

        public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }
}

file static class Extensions
{
    public static string GetNamespace(this SyntaxNode node)
    {
        return node.DescendantNodesAndSelf()
            .OfType<NamespaceDeclarationSyntax>()
            .Single()
            .Name.WithoutTrivia().ToFullString();
    }

    public static List<string> GetMemberNames(this SyntaxNode node)
    {
        var result = new List<string>();
        foreach (var member in node.DescendantNodesAndSelf())
        {
            switch (member)
            {
                case PropertyDeclarationSyntax property:
                    result.Add(property.Identifier.ValueText);
                    break;

                case MethodDeclarationSyntax method:
                    result.Add(method.Identifier.ValueText);
                    break;

                case FieldDeclarationSyntax field:
                    foreach (var variable in field.Declaration.Variables)
                    {
                        result.Add(variable.Identifier.ValueText);
                    }

                    break;
            }
        }

        return result;
    }

    public static bool AreTypesPublic(this SyntaxNode node)
    {
        return node.DescendantNodesAndSelf()
            .OfType<TypeDeclarationSyntax>()
            .All(type => type.Modifiers.Any(modifier => modifier.IsKind(SyntaxKind.PublicKeyword)));
    }

    public static bool AreTypesInternal(this SyntaxNode node)
    {
        return node.DescendantNodesAndSelf()
            .OfType<TypeDeclarationSyntax>()
            .All(type => type.Modifiers.Any(modifier => modifier.IsKind(SyntaxKind.InternalKeyword)));
    }
}
