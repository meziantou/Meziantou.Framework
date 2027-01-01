#pragma warning disable CA1819 // Properties should not return arrays
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.Loader;
using Meziantou.Framework.Annotations;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using TestUtilities;

namespace Meziantou.Framework.StronglyTypedId.Tests;

public sealed class StronglyTypedIdSourceGeneratorTests
{
    private static readonly string NetCoreVersion = TargetFrameworkHelper.GetMicrosoftNetCoreAppRefVersion();

    public sealed record NuGetReference(string Name, string Version, string ReferencePath);

    // Roslyn reuses the metadata and the assembly symbols only when the compilations share the same reference instances
    private static readonly MetadataReference AnnotationsReference = MetadataReference.CreateFromFile(typeof(StronglyTypedIdAttribute).Assembly.Location);

    private static async Task<Compilation> CreateCompilation(string sourceText, NuGetReference[] nuGetReferences, bool referenceAnnotations = true, LanguageVersion languageVersion = LanguageVersion.Default)
    {
        var references = new List<MetadataReference>();
        if (referenceAnnotations)
        {
            references.Add(AnnotationsReference);
        }

        foreach (var nuGetReference in nuGetReferences)
        {
            references.AddRange(await NuGetHelpers.GetNuGetMetadataReferences(nuGetReference.Name, nuGetReference.Version, nuGetReference.ReferencePath));
        }

        return CSharpCompilation.Create("compilation",
            [CSharpSyntaxTree.ParseText(sourceText, new CSharpParseOptions(languageVersion))],
            references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                warningLevel: 9999,
                generalDiagnosticOption: ReportDiagnostic.Error,
                nullableContextOptions: languageVersion.MapSpecifiedToEffectiveVersion() >= LanguageVersion.CSharp8 ? NullableContextOptions.Enable : NullableContextOptions.Disable));
    }

    private static ISourceGenerator InstantiateGenerator() => new StronglyTypedIdSourceGenerator().AsSourceGenerator();

    private static async Task<(GeneratorDriverRunResult GeneratorResult, Compilation OutputCompilation, byte[]? Assembly, byte[] Symbols)> GenerateFiles(string sourceText, bool mustCompile = true, string? netCoreVersion = null, bool referenceAnnotations = true, LanguageVersion languageVersion = LanguageVersion.Default)
    {
        var compilation = await CreateCompilation(sourceText,
        [
            new NuGetReference("Microsoft.NETCore.App.Ref", netCoreVersion ?? NetCoreVersion, "ref/"),
            new NuGetReference("Newtonsoft.Json", "13.0.4", "lib/netstandard2.0/"),
        ], referenceAnnotations, languageVersion);
        var generator = InstantiateGenerator();

        GeneratorDriver driver = CSharpGeneratorDriver.Create(generators: [generator], parseOptions: new CSharpParseOptions(languageVersion));

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics);
        Assert.Empty(diagnostics);

        var runResult = driver.GetRunResult();

        var sources = outputCompilation.SyntaxTrees.Where(tree => !string.IsNullOrEmpty(tree.FilePath)).Select(tree => EmbeddedText.FromSource(tree.FilePath, tree.GetText())).ToArray();

        // Validate the output project compiles
        using var outputStream = new MemoryStream();
        using var pdbStream = new MemoryStream();
        var result = outputCompilation.Emit(outputStream, pdbStream, embeddedTexts: sources);
        if (mustCompile)
        {
            var diags = string.Join('\n', result.Diagnostics);
            var generated = runResult.GeneratedTrees.Length > 0 ? (await runResult.GeneratedTrees[0].GetRootAsync()).ToFullString() : "<no file generated>";

            Assert.Empty(result.Diagnostics);
            Assert.True(result.Success);
        }

        return (runResult, outputCompilation, result.Success ? outputStream.ToArray() : null, pdbStream.ToArray());
    }

    private static async Task<ImmutableArray<Diagnostic>> Analyze(string sourceText, string? netCoreVersion = null, bool referenceAnnotations = true, LanguageVersion languageVersion = LanguageVersion.Default)
    {
        var compilation = await CreateCompilation(sourceText,
        [
            new NuGetReference("Microsoft.NETCore.App.Ref", netCoreVersion ?? NetCoreVersion, "ref/"),
            new NuGetReference("Newtonsoft.Json", "12.0.3", "lib/netstandard2.0/"),
        ], referenceAnnotations, languageVersion);

        var analyzerOptions = new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty);
        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new StronglyTypedIdAnalyzer());
        var compilationWithAnalyzers = compilation.WithAnalyzers(analyzers, new CompilationWithAnalyzersOptions(analyzerOptions, onAnalyzerException: null, concurrentAnalysis: true, logAnalyzerExecutionTime: false, reportSuppressedDiagnostics: false));
        return await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    [Fact]
    public async Task GenerateStructInNamespaceAndClass()
    {
        var sourceCode = """
            namespace A
            {
                namespace B
                {
                    partial class C
                    {
                        [Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))]
                        public partial struct Test {}
                    }
                }
            }
            """;

        await TestGeneratedAssembly(sourceCode, typeName: "A.B.C+Test", type =>
        {
            var from = (MethodInfo)type.GetMember("FromInt32").Single();
            var instance = from.Invoke(null, [10]);
            var json = System.Text.Json.JsonSerializer.Serialize(instance);
            var deserialized = System.Text.Json.JsonSerializer.Deserialize(json, type);
            var deserialized2 = System.Text.Json.JsonSerializer.Deserialize(@"{ ""a"": {}, ""b"": false, ""Value"": 10 }", type);
            Assert.Equal("10", json);
            Assert.Equal(instance, deserialized);
            Assert.Equal(instance, deserialized2);
        });
    }

    [Fact]
    public async Task GenerateStructInNamespace()
    {
        var sourceCode = """
            namespace A
            {
                namespace B
                {
                    [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
                    public partial struct Test {}
                }
            }
            """;

        await TestGeneratedAssembly(sourceCode, typeName: "A.B.Test", type =>
        {
            var from = (MethodInfo)type.GetMember("FromInt32").Single();
            var instance = from.Invoke(null, [10]);
            var json = System.Text.Json.JsonSerializer.Serialize(instance);
            var deserialized = System.Text.Json.JsonSerializer.Deserialize(json, type);
            var deserialized2 = System.Text.Json.JsonSerializer.Deserialize(@"{ ""a"": {}, ""b"": false, ""Value"": 10 }", type);
            Assert.Equal("10", json);
            Assert.Equal(instance, deserialized);
            Assert.Equal(instance, deserialized2);
        });
    }

    [Fact]
    public async Task GenerateTypesWithSameNameInDifferentNamespaces()
    {
        var sourceCode = """
            namespace A
            {
                [Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))]
                public partial struct Test {}
            }

            namespace B
            {
                [Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))]
                public partial struct Test {}
            }
            """;

        var result = await GenerateFiles(sourceCode);
        Assert.Empty(result.GeneratorResult.Diagnostics);
        Assert.HasCount(2, result.GeneratorResult.GeneratedTrees);

        AssertGeneratedTypes(result, ["A.Test", "B.Test"]);
    }

    [Fact]
    public async Task GenerateNestedTypesWithSameNameInDifferentContainingTypes()
    {
        var sourceCode = """
            public partial class A
            {
                [Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))]
                public partial struct Test {}
            }

            public partial class B
            {
                [Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))]
                public partial struct Test {}
            }
            """;

        var result = await GenerateFiles(sourceCode);
        Assert.Empty(result.GeneratorResult.Diagnostics);
        Assert.HasCount(2, result.GeneratorResult.GeneratedTrees);

        AssertGeneratedTypes(result, ["A+Test", "B+Test"]);
    }

    [Fact]
    public async Task GenerateTypeInKeywordNamespace()
    {
        var sourceCode = """
            namespace @class.@int
            {
                [Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))]
                public partial struct KwId {}
            }

            namespace Other
            {
                [Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))]
                public partial struct Test {}
            }
            """;

        var result = await GenerateFiles(sourceCode);
        Assert.Empty(result.GeneratorResult.Diagnostics);
        Assert.HasCount(2, result.GeneratorResult.GeneratedTrees);
        Assert.Contains(result.GeneratorResult.GeneratedTrees, tree => tree.FilePath.EndsWith("class.int.KwId.g.cs", StringComparison.Ordinal));

        AssertGeneratedTypes(result, ["class.int.KwId", "Other.Test"]);
    }

    [Theory]
    [InlineData("struct")]
    [InlineData("record struct")]
    [InlineData("class")]
    [InlineData("record")]
    public async Task GenerateKeywordNamedTypes(string keyword)
    {
        var sourceCode = $$"""
            namespace @class.@int
            {
                public partial class @static
                {
                    [Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))]
                    public partial {{keyword}} @event {}
                }
            }
            """;

        var result = await GenerateFiles(sourceCode);
        Assert.Empty(result.GeneratorResult.Diagnostics);
        Assert.Single(result.GeneratorResult.GeneratedTrees);

        AssertGeneratedTypes(result, ["class.int.static+event"]);
        var symbol = result.OutputCompilation.GetTypeByMetadataName("class.int.static+event");
        Assert.NotNull(symbol);
        Assert.Contains(symbol.GetTypeMembers(), member => member.Name == "eventJsonConverter");
        Assert.Contains(symbol.GetTypeMembers(), member => member.Name == "eventNewtonsoftJsonConverter");
    }

    [Fact]
    public async Task GenerateKeywordNamedTypeToString()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))]
            public partial struct @event {}
            """;

        await TestGeneratedAssembly(sourceCode, typeName: "event", type =>
        {
            var from = (MethodInfo)type.GetMember("FromInt32").Single();
            var instance = from.Invoke(null, [10]);
            Assert.Equal("event { Value = 10 }", instance!.ToString());
            Assert.Equal("event { Value = 10 }", $"{instance}");
            Assert.Equal("event { Value = 10 }", ((IFormattable)instance).ToString(format: null, CultureInfo.InvariantCulture));

            var utf8Destination = new byte[100];
            Assert.True(((IUtf8SpanFormattable)instance).TryFormat(utf8Destination, out var bytesWritten, format: default, provider: null));
            Assert.Equal("event { Value = 10 }", Encoding.UTF8.GetString(utf8Destination.AsSpan(0, bytesWritten)));
            Assert.Equal("10", System.Text.Json.JsonSerializer.Serialize(instance));
            var converterType = type.GetNestedType("eventTypeConverter");
            Assert.NotNull(converterType);
            var converter = (System.ComponentModel.TypeConverter)Activator.CreateInstance(converterType)!;
            Assert.Equal(instance, converter.ConvertFromInvariantString("10"));
        });
    }

    [Theory]
    [InlineData("[StronglyTypedId(typeof(int))] [StronglyTypedId<int>] public partial struct Test { }", "StronglyTypedId<int>", "FromInt32")]
    [InlineData("[StronglyTypedId<int>] [StronglyTypedId(typeof(long))] public partial struct Test { }", "StronglyTypedId(typeof(long))", "FromInt32")]
    [InlineData("[StronglyTypedId<int>] public partial struct Test { } [StronglyTypedId(typeof(long))] public partial struct Test { }", "StronglyTypedId(typeof(long))", "FromInt32")]
    [InlineData("[StronglyTypedId<int>] public partial struct Test { } [StronglyTypedId<long>] public partial struct Test { }", "StronglyTypedId<long>", "FromInt32")]
    public async Task SeveralAttributes_GeneratesTheTypeOnceAndReportsTheOtherAttributes(string declaration, string expectedLocation, string expectedMember)
    {
        var sourceCode = $$"""
            using Meziantou.Framework.Annotations;

            {{declaration}}

            [StronglyTypedId<int>]
            public partial struct Other { }
            """;

        // C# reports the attributes that are repeated on several declarations (CS0579)
        var result = await GenerateFiles(sourceCode, mustCompile: false);
        Assert.Empty(result.GeneratorResult.Diagnostics);
        Assert.HasCount(2, result.GeneratorResult.GeneratedTrees);
        Assert.NotEmpty(result.OutputCompilation.GetTypeByMetadataName("Test")!.GetMembers(expectedMember));
        Assert.NotEmpty(result.OutputCompilation.GetTypeByMetadataName("Other")!.GetMembers("FromInt32"));

        var diagnostic = Assert.Single(await Analyze(sourceCode));
        Assert.Equal("MFSTID0005", diagnostic.Id);
        Assert.Equal(expectedLocation, sourceCode.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length));
    }

    [Theory]
    [InlineData("[StronglyTypedId(typeof(int))] public abstract partial class Test { }")]
    [InlineData("[StronglyTypedId(typeof(int))] public abstract partial record Test { }")]
    [InlineData("[StronglyTypedId(typeof(int))] public static partial class Test { }")]
    [InlineData("[StronglyTypedId(typeof(int))] public ref partial struct Test { }")]
    [InlineData("[StronglyTypedId(typeof(int))] file partial struct Test { }")]
    [InlineData("file partial class Container { [StronglyTypedId(typeof(int))] public partial struct Test { } }")]
    [InlineData("[StronglyTypedId(typeof(int))] public partial struct Value { }")]
    [InlineData("[StronglyTypedId(typeof(int))] public partial struct ValueAsString { }")]
    [InlineData("[StronglyTypedId(typeof(int))] public partial struct Parse { }")]
    [InlineData("[StronglyTypedId(typeof(int))] public partial struct TryParse { }")]
    [InlineData("[StronglyTypedId(typeof(int))] public partial struct TryParseUtf8 { }")]
    [InlineData("[StronglyTypedId(typeof(int))] public partial struct ToString { }")]
    [InlineData("[StronglyTypedId(typeof(int))] public partial struct FromInt32 { }")]
    [InlineData("[StronglyTypedId(typeof(System.Guid))] public partial struct New { }")]
    [InlineData("[StronglyTypedId(typeof(int))] public partial struct CompareTo : System.IComparable { }")]
    [InlineData("[StronglyTypedId(typeof(int))] public partial struct CompareTo : System.IComparable<CompareTo> { }")]
    public async Task UnsupportedDeclaration_ReportedByAnalyzer(string declaration)
    {
        var sourceCode = "using Meziantou.Framework.Annotations;\n" + declaration;
        var result = await GenerateFiles(sourceCode, mustCompile: false);
        Assert.Empty(result.GeneratorResult.Diagnostics);
        Assert.Empty(result.GeneratorResult.GeneratedTrees);

        Assert.Equal("MFSTID0006", Assert.Single(await Analyze(sourceCode)).Id);
    }

    [Theory]
    [InlineData("[StronglyTypedId(typeof(int))] public partial struct New { }")]
    [InlineData("[StronglyTypedId(typeof(int))] public partial struct CompareTo { }")]
    [InlineData("[StronglyTypedId(typeof(int))] public partial struct FromInt64 { }")]
    [InlineData("[StronglyTypedId(typeof(int))] public partial struct TryFormat { }")]
    [InlineData("[StronglyTypedId(typeof(System.Guid), GuidGenerationStrategy = GuidGenerationStrategy.None)] public partial struct New { }")]
    [InlineData("[assembly: StronglyTypedIdDefaults(GuidGenerationStrategy = GuidGenerationStrategy.None)] [StronglyTypedId(typeof(System.Guid))] public partial struct New { }")]
    [InlineData("public static partial class Container { [StronglyTypedId(typeof(int))] public partial struct Test { } }")]
    [InlineData("public abstract partial class Container { [StronglyTypedId(typeof(int))] public partial struct Test { } }")]
    public async Task SupportedDeclaration_NotReportedByAnalyzer(string declaration)
    {
        var sourceCode = "using Meziantou.Framework.Annotations;\n" + declaration;
        var result = await GenerateFiles(sourceCode);
        Assert.Single(result.GeneratorResult.GeneratedTrees);
        Assert.Empty(await Analyze(sourceCode));
    }

    [Fact]
    public async Task CSharp7_3_ReportedByAnalyzer()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))]
            public partial struct Test { }
            """;

        var result = await GenerateFiles(sourceCode, languageVersion: LanguageVersion.CSharp7_3);
        Assert.Empty(result.GeneratorResult.GeneratedTrees);
        Assert.Equal("MFSTID0007", Assert.Single(await Analyze(sourceCode, languageVersion: LanguageVersion.CSharp7_3)).Id);
    }

    [Theory]
    [InlineData("int")]
    [InlineData("string")]
    [InlineData("decimal")]
    [InlineData("System.Guid")]
    [InlineData("System.Half")]
    [InlineData("System.Int128")]
    [InlineData("System.Numerics.BigInteger")]
    [InlineData("System.DateTime")]
    [InlineData("System.DateTimeOffset")]
    public async Task CSharp8_IsSupported(string idType)
    {
        foreach (var kind in new[] { "struct", "class" })
        {
            var sourceCode = $$"""
                [Meziantou.Framework.Annotations.StronglyTypedId(typeof({{idType}}))]
                public partial {{kind}} Test { }
                """;

            var result = await GenerateFiles(sourceCode, languageVersion: LanguageVersion.CSharp8);
            Assert.Single(result.GeneratorResult.GeneratedTrees);
            Assert.Empty(await Analyze(sourceCode, languageVersion: LanguageVersion.CSharp8));

            // The YAML and TOML converters do not compile against the stubs, but they must not use the features of a later version (CS8400)
            var resultWithStubs = await GenerateFiles(sourceCode + YamlAndTomlStubsSourceCode, mustCompile: false, languageVersion: LanguageVersion.CSharp8);
            Assert.Contains("TestTomlConverter", Assert.Single(resultWithStubs.GeneratorResult.GeneratedTrees).ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("CS8400", resultWithStubs.OutputCompilation.GetDiagnostics(XunitCancellationToken).Select(diagnostic => diagnostic.Id));
        }
    }

    [Fact]
    public async Task DummyAttribute()
    {
        var sourceCode = """
            [System.Obsolete]
            public partial struct Test { }
            """;

        await TestGeneratedAssembly(sourceCode, typeName: null, type => { }, mustGenerateTrees: false);
    }

    [Fact]
    public async Task UnsupportedType_ReportedByAnalyzer()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(System.TimeSpan))]
            public partial struct Test { }
            """;

        var result = await GenerateFiles(sourceCode, mustCompile: false);
        Assert.Empty(result.GeneratorResult.Diagnostics);
        Assert.Empty(result.GeneratorResult.GeneratedTrees);

        var diagnostics = await Analyze(sourceCode);
        Assert.Collection(diagnostics, diag => Assert.Equal("MFSTID0001", diag.Id));
    }

    [Fact]
    public async Task GenericType_ReportedByAnalyzer()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test<T> { }
            """;

        var result = await GenerateFiles(sourceCode, mustCompile: false);
        Assert.Empty(result.GeneratorResult.Diagnostics);
        Assert.Empty(result.GeneratorResult.GeneratedTrees);

        var diagnostics = await Analyze(sourceCode);
        Assert.Collection(diagnostics, diag => Assert.Equal("MFSTID0004", diag.Id));
    }

    [Fact]
    public async Task GenericContainingType_ReportedByAnalyzer()
    {
        var sourceCode = """
            public partial class Outer<T>
            {
                [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
                public partial struct Test { }
            }
            """;

        var result = await GenerateFiles(sourceCode, mustCompile: false);
        Assert.Empty(result.GeneratorResult.Diagnostics);
        Assert.Empty(result.GeneratorResult.GeneratedTrees);

        var diagnostics = await Analyze(sourceCode);
        Assert.Collection(diagnostics, diag => Assert.Equal("MFSTID0004", diag.Id));
    }

    [Fact]
    public async Task NonGenericTypeNestedInNonGenericType_NotReported()
    {
        var sourceCode = """
            public partial class Outer
            {
                [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
                public partial struct Test { }
            }
            """;

        var diagnostics = await Analyze(sourceCode);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task MultipleAttribute()
    {
        var sourceCode = """
        [System.Obsolete]
        [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(System.Guid))]
        public partial struct Test { }
        """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            Assert.NotEmpty(type.GetMember("Parse"));
        });
    }

    [Fact]
    public async Task AttributeAlias()
    {
        var sourceCode = """
            using Dummy = Meziantou.Framework.Annotations.StronglyTypedIdAttribute;

            [Dummy(typeof(System.Guid))]
            public partial struct Test { }
            """;

        await TestGeneratedAssembly(sourceCode, type => { });
    }

    [Fact]
    public async Task GenericAttribute()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute<System.Guid>]
            public partial struct Test { }
            """;
        await TestGeneratedAssembly(sourceCode, type => { });
    }

    [Fact]
    public async Task GenericAttribute_Using_Namespace()
    {
        var sourceCode = """
            using Meziantou.Framework.Annotations;
            [StronglyTypedIdAttribute<System.Guid>]
            public partial struct Test { }
            """;

        await TestGeneratedAssembly(sourceCode, type => { });
    }

    [Fact]
    public async Task GenerateStruct_Guid_New()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(System.Guid))]
            public partial struct Test {}
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            var guid = Guid.NewGuid();
            var from = (MethodInfo)type.GetMember("FromGuid").Single();
            var newMethod = (MethodInfo)type.GetMember("New").Single();
            var emptyInstance = from.Invoke(null, [Guid.Empty]);
            var instance = from.Invoke(null, [guid]);
            var newInstance = newMethod.Invoke(null, null);
            Assert.NotEqual(instance, newInstance);
            Assert.NotEqual(emptyInstance, newInstance);
        });
    }

    [Fact]
    public async Task GenerateStruct_Guid_UserDefinedNew()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(System.Guid))]
            public partial struct Test
            {
                public static Test New() => FromGuid(System.Guid.CreateVersion7());
            }
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            var newMethod = (MethodInfo)type.GetMember("New").Single();
            var newInstance = newMethod.Invoke(null, null);
            var value = (Guid)type.GetProperty("Value")!.GetValue(newInstance)!;
            Assert.Equal(7, value.Version);
        });
    }

    [Fact]
    public async Task GenerateStruct_UserDefinedParse()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test
            {
                public static Test Parse(string value) => FromInt32(int.Parse(value, global::System.Globalization.CultureInfo.InvariantCulture) * 2);
            }
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            var parseMethod = type.GetMethod("Parse", [typeof(string)])!;
            var instance = parseMethod.Invoke(null, ["21"]);
            Assert.Equal(42, type.GetProperty("Value")!.GetValue(instance));
        });
    }

    [Theory]
    [InlineData("public static Test Parse(string value, System.IFormatProvider? provider) => throw new System.NotSupportedException();")]
    [InlineData("public static Test Parse(string value, bool trim) => throw new System.NotSupportedException();")]
    [InlineData("public static Test Parse(string value, bool trim, int radix = 10) => throw new System.NotSupportedException();")]
    [InlineData("public static Test Parse(System.ReadOnlySpan<char> value, System.IFormatProvider? provider) => throw new System.NotSupportedException();")]
    [InlineData("public static Test Parse(string value, int radix) => throw new System.NotSupportedException(); public static Test Parse(System.ReadOnlySpan<char> value, int radix) => throw new System.NotSupportedException();")]
    [InlineData("public static T Parse<T>(string value) => throw new System.NotSupportedException();")]
    [InlineData("public static T Parse<T>(System.ReadOnlySpan<char> value) => throw new System.NotSupportedException();")]
    [InlineData("public static Test Parse(ref string value) => throw new System.NotSupportedException();")]
    [InlineData("public static bool TryParse(string? value, System.IFormatProvider? provider, out Test result) => throw new System.NotSupportedException();")]
    [InlineData("public static bool TryParse(string? value, out Test result, int radix) => throw new System.NotSupportedException();")]
    [InlineData("public static bool TryParse(string? value, out int result) => throw new System.NotSupportedException();")]
    [InlineData("public static bool TryParse(string? value) => throw new System.NotSupportedException();")]
    [InlineData("public static bool TryParse<T>(string? value, out T result) => throw new System.NotSupportedException();")]
    [InlineData("public static bool TryParse(System.ReadOnlySpan<char> value, System.IFormatProvider? provider, out Test result) => throw new System.NotSupportedException();")]
    [InlineData("public static bool TryParse(System.ReadOnlySpan<char> value, out int result) => throw new System.NotSupportedException();")]
    [InlineData("public static bool TryParse<T>(System.ReadOnlySpan<char> value, out T result) => throw new System.NotSupportedException();")]
    public async Task Generate_UserDefinedParsingOverload_DoesNotReplaceGeneratedMember(string members)
    {
        foreach (var typeKind in new[] { "struct", "class" })
        {
            var sourceCode = $$"""
                [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
                public partial {{typeKind}} Test
                {
                    {{(typeKind is "class" ? members.Replace("out Test ", "out Test? ", StringComparison.Ordinal) : members)}}
                }
                """;

            await TestGeneratedAssembly(sourceCode, type =>
            {
                Assert.NotNull(type.GetMethod("Parse", genericParameterCount: 0, [typeof(string)]));
                Assert.NotNull(type.GetMethod("Parse", genericParameterCount: 0, [typeof(ReadOnlySpan<char>)]));
                Assert.NotNull(type.GetMethod("TryParse", genericParameterCount: 0, [typeof(string), type.MakeByRefType()]));
                Assert.NotNull(type.GetMethod("TryParse", genericParameterCount: 0, [typeof(ReadOnlySpan<char>), type.MakeByRefType()]));
                Assert.Equal([21, 21, 21, 21], ParseUsingInterfaces(type));
            });
        }
    }

    // The values are the results of IParsable.Parse, IParsable.TryParse, ISpanParsable.Parse and ISpanParsable.TryParse
    [Theory]
    [InlineData("public static Test Parse(string value, System.IFormatProvider? provider = null) => FromInt32(1);", new[] { 1, 21, 21, 21 })]
    [InlineData("public static Test Parse(string value, bool trim = false, int radix = 10) => FromInt32(1);", new[] { 1, 21, 21, 21 })]
    [InlineData("public static Test Parse(string value, params int[] values) => FromInt32(1);", new[] { 1, 21, 21, 21 })]
    [InlineData("public static Test Parse(string value) => FromInt32(1); public static Test Parse(string value, int radix) => FromInt32(2);", new[] { 1, 21, 21, 21 })]
    [InlineData("public static Test Parse(System.ReadOnlySpan<char> value, int radix = 10) => FromInt32(1);", new[] { 21, 21, 1, 21 })]
    [InlineData("public static Test Parse(in System.ReadOnlySpan<char> value) => FromInt32(1);", new[] { 21, 21, 1, 21 })]
    [InlineData("public static bool TryParse(string? value, out Test result, int radix = 10) { result = FromInt32(1); return true; }", new[] { 1, 1, 21, 21 })]
    [InlineData("public static bool TryParse(string? value, out Test result, params int[] values) { result = FromInt32(1); return true; }", new[] { 1, 1, 21, 21 })]
    [InlineData("public static bool TryParse(System.ReadOnlySpan<char> value, out Test result, int radix = 10) { result = FromInt32(1); return true; }", new[] { 1, 1, 1, 1 })]
    public async Task Generate_UserDefinedParsingMemberWithOptionalParameters_ReplacesGeneratedMember(string members, int[] expectedValues)
    {
        var sourceCode = $$"""
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test
            {
                {{members}}
            }
            """;

        await TestGeneratedAssembly(sourceCode, type => Assert.Equal(expectedValues, ParseUsingInterfaces(type)));
    }

    private static int[] ParseUsingInterfaces(Type type)
    {
        return [.. Invoke(nameof(ParseString)), .. Invoke(nameof(ParseSpan))];

        IEnumerable<int> Invoke(string methodName)
        {
            var method = typeof(StronglyTypedIdSourceGeneratorTests).GetMethod(methodName, BindingFlags.NonPublic | BindingFlags.Static)!;
            var values = (Array)method.MakeGenericMethod(type).Invoke(null, ["21"])!;
            return values.Cast<object>().Select(value => (int)type.GetProperty("Value")!.GetValue(value)!);
        }
    }

    // The constraint must be IParsable: with ISpanParsable, the compiler converts the string and calls the overloads that take a span
    private static T[] ParseString<T>(string value) where T : IParsable<T>
    {
        Assert.True(T.TryParse(value, provider: null, out var result));
        return [T.Parse(value, provider: null), result];
    }

    private static T[] ParseSpan<T>(string value) where T : ISpanParsable<T>
    {
        Assert.True(T.TryParse(value.AsSpan(), provider: null, out var result));
        return [T.Parse(value.AsSpan(), provider: null), result];
    }

    [Fact]
    public async Task GenerateStruct_Guid_New_DefaultStrategy()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(System.Guid))]
            public partial struct Test {}
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            Assert.Equal(4, GetNewValue(type).Version);
        });
    }

    [Fact]
    public async Task GenerateStruct_Guid_New_Version4()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(System.Guid), GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.Version4)]
            public partial struct Test {}
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            Assert.Equal(4, GetNewValue(type).Version);
        });
    }

    [Fact]
    public async Task GenerateStruct_Guid_New_Version7()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(System.Guid), GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.Version7)]
            public partial struct Test {}
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            Assert.Equal(7, GetNewValue(type).Version);
        });
    }

    [Fact]
    public async Task GenerateStruct_Guid_New_Version7_GenericAttribute()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute<System.Guid>(GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.Version7)]
            public partial struct Test {}
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            Assert.Equal(7, GetNewValue(type).Version);
        });
    }

    [Fact]
    public async Task GenerateStruct_Guid_New_None()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(System.Guid), GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.None)]
            public partial struct Test {}
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            Assert.Empty(type.GetMember("New"));
            Assert.NotEmpty(type.GetMember("FromGuid"));
        });
    }

    [Fact]
    public async Task GenerateStruct_Guid_New_None_NotSupportedByTargetFramework()
    {
        // GuidGenerationStrategy.None does not use Guid.CreateVersion7(), so no diagnostic must be reported
        var sourceCode = AttributeSourceCode + """

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(System.Guid), GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.None)]
            public partial struct Test {}
            """;

        var diagnostics = await Analyze(sourceCode, netCoreVersion: "8.0.0", referenceAnnotations: false);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task GenerateStruct_Guid_New_Version7_NotSupportedByTargetFramework()
    {
        // Guid.CreateVersion7() was introduced in .NET 9
        var sourceCode = AttributeSourceCode + """

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(System.Guid), GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.Version7)]
            public partial struct Test {}
            """;

        var result = await GenerateFiles(sourceCode, netCoreVersion: "8.0.0", referenceAnnotations: false);
        var generatedCode = (await Assert.Single(result.GeneratorResult.GeneratedTrees).GetRootAsync(XunitCancellationToken)).ToFullString();
        Assert.Contains("global::System.Guid.NewGuid()", generatedCode);

        var diagnostics = await Analyze(sourceCode, netCoreVersion: "8.0.0", referenceAnnotations: false);
        Assert.Collection(diagnostics, diag => Assert.Equal("MFSTID0002", diag.Id));
    }

    [Fact]
    public async Task GenerateStruct_Guid_New_Version4_NotReportedOnOldTargetFramework()
    {
        var sourceCode = AttributeSourceCode + """

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(System.Guid))]
            public partial struct Test {}
            """;

        var diagnostics = await Analyze(sourceCode, netCoreVersion: "8.0.0", referenceAnnotations: false);
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("typeof(int)")]
    [InlineData("typeof(string)")]
    public async Task GuidGenerationStrategy_OnNonGuidType_ReportedByAnalyzer(string idType)
    {
        var sourceCode = $$"""
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute({{idType}}, GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.Version7)]
            public partial struct Test {}
            """;

        var diagnostics = await Analyze(sourceCode);
        Assert.Collection(diagnostics, diag => Assert.Equal("MFSTID0003", diag.Id));
    }

    [Fact]
    public async Task GuidGenerationStrategy_OnNonGuidGenericType_ReportedByAnalyzer()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute<int>(GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.Version4)]
            public partial struct Test {}
            """;

        var diagnostics = await Analyze(sourceCode);
        Assert.Collection(diagnostics, diag => Assert.Equal("MFSTID0003", diag.Id));
    }

    [Fact]
    public async Task GuidGenerationStrategy_OnGuidType_NotReported()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(System.Guid), GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.Version7)]
            public partial struct Test {}
            """;

        var diagnostics = await Analyze(sourceCode);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task GuidGenerationStrategy_NotSet_NotReported()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test {}
            """;

        var diagnostics = await Analyze(sourceCode);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task AssemblyDefaults_GuidGenerationStrategy()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.StronglyTypedIdDefaults(GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.Version7)]

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(System.Guid))]
            public partial struct Test {}
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            Assert.Equal(7, GetNewValue(type).Version);
        });
    }

    [Fact]
    public async Task AssemblyDefaults_GuidGenerationStrategy_GenericAttribute()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.StronglyTypedIdDefaults(GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.Version7)]

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute<System.Guid>]
            public partial struct Test {}
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            Assert.Equal(7, GetNewValue(type).Version);
        });
    }

    [Fact]
    public async Task AssemblyDefaults_GuidGenerationStrategy_OverriddenByType()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.StronglyTypedIdDefaults(GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.Version7)]

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(System.Guid), GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.Version4)]
            public partial struct Test {}
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            Assert.Equal(4, GetNewValue(type).Version);
        });
    }

    [Fact]
    public async Task AssemblyDefaults_StringComparison()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.StronglyTypedIdDefaults(StringComparison = System.StringComparison.OrdinalIgnoreCase)]

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(string))]
            public partial struct Test {}
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            var from = (MethodInfo)type.GetMember("FromString").Single();
            Assert.Equal(from.Invoke(null, ["TEST"]), from.Invoke(null, ["test"]));
        });
    }

    [Fact]
    public async Task AssemblyDefaults_GenerateToStringAsRecord()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.StronglyTypedIdDefaults(GenerateToStringAsRecord = false)]

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test {}
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            var from = (MethodInfo)type.GetMember("FromInt32").Single();
            Assert.Equal("42", from.Invoke(null, [42])!.ToString());
        });
    }

    [Fact]
    public async Task AssemblyDefaults_AddCodeGeneratedAttribute()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.StronglyTypedIdDefaults(AddCodeGeneratedAttribute = false)]

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test {}
            """;

        var generatedCode = await GenerateSingleFile(sourceCode);
        Assert.DoesNotContain("GeneratedCodeAttribute", generatedCode);
    }

    [Fact]
    public async Task AssemblyDefaults_AddCodeGeneratedAttribute_OverriddenByType()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.StronglyTypedIdDefaults(AddCodeGeneratedAttribute = false)]

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int), addCodeGeneratedAttribute: true)]
            public partial struct Test {}
            """;

        var generatedCode = await GenerateSingleFile(sourceCode);
        Assert.Contains("GeneratedCodeAttribute", generatedCode);
    }

    [Fact]
    public async Task AssemblyDefaults_Converters()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.StronglyTypedIdDefaults(GenerateSystemTextJsonConverter = false, GenerateNewtonsoftJsonConverter = false, GenerateSystemComponentModelTypeConverter = false, GenerateMongoDBBsonSerialization = false)]

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test {}
            """;

        var generatedCode = await GenerateSingleFile(sourceCode);
        Assert.DoesNotContain("JsonConverterAttribute", generatedCode);
        Assert.DoesNotContain("TypeConverterAttribute", generatedCode);
    }

    [Fact]
    public async Task AssemblyDefaults_Converters_OverriddenByType()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.StronglyTypedIdDefaults(GenerateSystemTextJsonConverter = false, GenerateSystemComponentModelTypeConverter = false)]

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int), generateSystemTextJsonConverter: true)]
            public partial struct Test {}
            """;

        var generatedCode = await GenerateSingleFile(sourceCode);
        Assert.Contains("System.Text.Json.Serialization.JsonConverterAttribute", generatedCode);
        Assert.DoesNotContain("TypeConverterAttribute", generatedCode);
    }

    [Fact]
    public async Task AssemblyDefaults_Converters_OverriddenByTypeUsingPositionalArgument()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.StronglyTypedIdDefaults(GenerateSystemTextJsonConverter = false, GenerateNewtonsoftJsonConverter = false)]

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int), true)]
            public partial struct Test {}
            """;

        var generatedCode = await GenerateSingleFile(sourceCode);
        Assert.Contains("System.Text.Json.Serialization.JsonConverterAttribute", generatedCode);
        Assert.DoesNotContain("Newtonsoft.Json.JsonConverterAttribute", generatedCode);
    }

    [Fact]
    public async Task Converters_ArePublic()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test {}
            """;

        var generatedCode = await GenerateSingleFile(sourceCode);
        Assert.Contains("public partial class TestJsonConverter :", generatedCode);
        Assert.Contains("public partial class TestNewtonsoftJsonConverter :", generatedCode);
        Assert.Contains("public partial class TestTypeConverter :", generatedCode);
    }

    [Fact]
    public async Task Converters_UserDeclaredConverterKeepsItsAccessibility()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test
            {
                internal partial class TestJsonConverter { }
                private partial class TestTypeConverter { }
            }
            """;

        var generatedCode = await GenerateSingleFile(sourceCode);
        Assert.Contains("\tpartial class TestJsonConverter :", generatedCode);
        Assert.DoesNotContain("public partial class TestJsonConverter", generatedCode);
        Assert.Contains("\tpartial class TestTypeConverter :", generatedCode);
        Assert.DoesNotContain("public partial class TestTypeConverter", generatedCode);
        Assert.Contains("public partial class TestNewtonsoftJsonConverter :", generatedCode);
    }

    [Fact]
    public async Task Converters_GenericTypeWithSameNameDoesNotChangeAccessibility()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test
            {
                private sealed class TestJsonConverter<T> { }
            }
            """;

        var generatedCode = await GenerateSingleFile(sourceCode);
        Assert.Contains("public partial class TestJsonConverter :", generatedCode);
    }

    [Fact]
    public async Task Converters_YamlAndToml_NotGeneratedWithoutReference()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test {}
            """;

        var generatedCode = await GenerateSingleFile(sourceCode);
        Assert.DoesNotContain("YamlConverter", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain("TomlConverter", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Converters_YamlAndToml_GeneratedWhenReferenced()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test {}
            """ + YamlAndTomlStubsSourceCode;

        var generatedCode = await GenerateSingleFileWithoutCompiling(sourceCode);
        Assert.Contains("[global::Meziantou.Framework.Yaml.Serialization.YamlConverterAttribute(typeof(TestYamlConverter))]", generatedCode, StringComparison.Ordinal);
        Assert.Contains("[global::Meziantou.Framework.Toml.Serialization.TomlConverterAttribute(typeof(TestTomlConverter))]", generatedCode, StringComparison.Ordinal);
        Assert.Contains("public partial class TestYamlConverter :", generatedCode, StringComparison.Ordinal);
        Assert.Contains("public partial class TestTomlConverter :", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Converters_YamlAndToml_Disabled()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int), GenerateYamlConverter = false, GenerateTomlConverter = false)]
            public partial struct Test {}
            """ + YamlAndTomlStubsSourceCode;

        var generatedCode = await GenerateSingleFileWithoutCompiling(sourceCode);
        Assert.DoesNotContain("TestYamlConverter", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain("TestTomlConverter", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Converters_YamlAndToml_GenericAttribute_Disabled()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute<int>(GenerateTomlConverter = false)]
            public partial struct Test {}
            """ + YamlAndTomlStubsSourceCode;

        var generatedCode = await GenerateSingleFileWithoutCompiling(sourceCode);
        Assert.Contains("TestYamlConverter", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain("TestTomlConverter", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AssemblyDefaults_YamlAndToml_OverriddenByType()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.StronglyTypedIdDefaults(GenerateYamlConverter = false, GenerateTomlConverter = false)]

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int), GenerateTomlConverter = true)]
            public partial struct Test {}
            """ + YamlAndTomlStubsSourceCode;

        var generatedCode = await GenerateSingleFileWithoutCompiling(sourceCode);
        Assert.DoesNotContain("TestYamlConverter", generatedCode, StringComparison.Ordinal);
        Assert.Contains("TestTomlConverter", generatedCode, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Converters_YamlAndToml_UserDeclaredConverterKeepsItsAccessibility()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test
            {
                internal partial class TestYamlConverter { }
                internal partial class TestTomlConverter { }
            }
            """ + YamlAndTomlStubsSourceCode;

        var generatedCode = await GenerateSingleFileWithoutCompiling(sourceCode);
        Assert.Contains("\tpartial class TestYamlConverter :", generatedCode, StringComparison.Ordinal);
        Assert.Contains("\tpartial class TestTomlConverter :", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain("public partial class TestYamlConverter", generatedCode, StringComparison.Ordinal);
        Assert.DoesNotContain("public partial class TestTomlConverter", generatedCode, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "writer.WriteDecimalValue(value.Value);")]
    [InlineData(false, "writer.WriteFloatValue((double)value.Value);")]
    public async Task Converters_Toml_Decimal_DependsOnWriteDecimalValue(bool hasWriteDecimalValue, string expectedCode)
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(decimal))]
            public partial struct Test {}

            namespace Meziantou.Framework.Toml.Serialization
            {
                public abstract class TomlConverter<T> { }
                public sealed class TomlWriter
                {
            """ + (hasWriteDecimalValue ? "public void WriteDecimalValue(decimal value) { }" : "internal void WriteDecimalValue(decimal value) { }") + """
                }
            }
            """;

        var generatedCode = await GenerateSingleFileWithoutCompiling(sourceCode);
        Assert.Contains(expectedCode, generatedCode, StringComparison.Ordinal);
    }

    private static async Task<string> GenerateSingleFileWithoutCompiling([StringSyntax("c#-test")] string sourceCode)
    {
        var result = await GenerateFiles(sourceCode, mustCompile: false);
        Assert.Empty(result.GeneratorResult.Diagnostics);
        return (await Assert.Single(result.GeneratorResult.GeneratedTrees).GetRootAsync(XunitCancellationToken)).ToFullString();
    }

    /// <summary>
    /// Minimal declarations of the Meziantou.Framework.Yaml and Meziantou.Framework.Toml types the generator looks for.
    /// The generated converters do not compile against them.
    /// </summary>
    private const string YamlAndTomlStubsSourceCode = """

        namespace Meziantou.Framework.Yaml.Serialization
        {
            public abstract class YamlConverter<T> { }
        }

        namespace Meziantou.Framework.Toml.Serialization
        {
            public abstract class TomlConverter<T> { }
            public sealed class TomlWriter { }
        }
        """;

    [Fact]
    public async Task AssemblyDefaults_GuidGenerationStrategy_NotSupportedByTargetFramework()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.StronglyTypedIdDefaults(GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.Version7)]

            """ + AttributeSourceCode + """

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(System.Guid))]
            public partial struct Test {}
            """;

        var result = await GenerateFiles(sourceCode, netCoreVersion: "8.0.0", referenceAnnotations: false);
        var generatedCode = (await Assert.Single(result.GeneratorResult.GeneratedTrees).GetRootAsync(XunitCancellationToken)).ToFullString();
        Assert.Contains("global::System.Guid.NewGuid()", generatedCode);

        var diagnostics = await Analyze(sourceCode, netCoreVersion: "8.0.0", referenceAnnotations: false);
        Assert.Collection(diagnostics, diag => Assert.Equal("MFSTID0002", diag.Id));
    }

    [Fact]
    public async Task AssemblyDefaults_GuidGenerationStrategy_OnNonGuidType_NotReported()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.StronglyTypedIdDefaults(GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.Version7)]

            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test {}
            """;

        var diagnostics = await Analyze(sourceCode);
        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task AssemblyDefaults_UpdatingTheAttributeRegeneratesTheCode()
    {
        var generator = InstantiateGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator],
            driverOptions: new GeneratorDriverOptions(default, trackIncrementalGeneratorSteps: true));

        var compilation = await CreateCompilation("[Meziantou.Framework.Annotations.StronglyTypedId(typeof(System.Guid))] public partial struct Test { }",
        [
            new NuGetReference("Microsoft.NETCore.App.Ref", NetCoreVersion, "ref/"),
        ]);

        driver = driver.RunGenerators(compilation, XunitCancellationToken);
        Assert.Contains("global::System.Guid.NewGuid()", await GetGeneratedCode());

        // Add the assembly-level attribute in another syntax tree
        var attributeTree = CSharpSyntaxTree.ParseText("[assembly: Meziantou.Framework.Annotations.StronglyTypedIdDefaults(GuidGenerationStrategy = Meziantou.Framework.Annotations.GuidGenerationStrategy.Version7)]");
        compilation = compilation.AddSyntaxTrees(attributeTree);
        driver = driver.RunGenerators(compilation, XunitCancellationToken);
        Assert.Contains("global::System.Guid.CreateVersion7()", await GetGeneratedCode());

        // Remove the assembly-level attribute
        compilation = compilation.RemoveSyntaxTrees(attributeTree);
        driver = driver.RunGenerators(compilation, XunitCancellationToken);
        Assert.Contains("global::System.Guid.NewGuid()", await GetGeneratedCode());

        async Task<string> GetGeneratedCode()
        {
            var result = driver.GetRunResult().Results.Single();
            return (await Assert.Single(result.GeneratedSources).SyntaxTree.GetRootAsync(XunitCancellationToken)).ToFullString();
        }
    }

    private static async Task<string> GenerateSingleFile([StringSyntax("c#-test")] string sourceCode)
    {
        var result = await GenerateFiles(sourceCode);
        Assert.Empty(result.GeneratorResult.Diagnostics);
        return (await Assert.Single(result.GeneratorResult.GeneratedTrees).GetRootAsync(XunitCancellationToken)).ToFullString();
    }

    /// <summary>
    /// Declaration of the attribute, so the generator can run against reference assemblies that are older than the ones targeted by the annotations assembly.
    /// </summary>
    private const string AttributeSourceCode = """
        namespace Meziantou.Framework.Annotations
        {
            [System.AttributeUsage(System.AttributeTargets.Struct | System.AttributeTargets.Class)]
            public sealed class StronglyTypedIdAttribute : System.Attribute
            {
                public StronglyTypedIdAttribute(System.Type idType,
                                                bool generateSystemTextJsonConverter = true,
                                                bool generateNewtonsoftJsonConverter = true,
                                                bool generateSystemComponentModelTypeConverter = true,
                                                bool generateMongoDBBsonSerialization = true,
                                                bool addCodeGeneratedAttribute = true)
                {
                    IdType = idType;
                }

                public System.Type IdType { get; }
                public System.StringComparison StringComparison { get; set; }
                public bool GenerateToStringAsRecord { get; set; }
                public GuidGenerationStrategy GuidGenerationStrategy { get; set; }
            }

            [System.AttributeUsage(System.AttributeTargets.Assembly)]
            public sealed class StronglyTypedIdDefaultsAttribute : System.Attribute
            {
                public bool GenerateSystemTextJsonConverter { get; set; }
                public bool GenerateNewtonsoftJsonConverter { get; set; }
                public bool GenerateSystemComponentModelTypeConverter { get; set; }
                public bool GenerateMongoDBBsonSerialization { get; set; }
                public bool AddCodeGeneratedAttribute { get; set; }
                public System.StringComparison StringComparison { get; set; }
                public bool GenerateToStringAsRecord { get; set; }
                public GuidGenerationStrategy GuidGenerationStrategy { get; set; }
            }

            public enum GuidGenerationStrategy
            {
                None = 0,
                Version4 = 1,
                Version7 = 2,
            }
        }
        """;

    private static Guid GetNewValue(Type type)
    {
        var newMethod = (MethodInfo)type.GetMember("New").Single();
        var newInstance = newMethod.Invoke(null, null);
        return (Guid)type.GetProperty("Value")!.GetValue(newInstance)!;
    }

    [Fact]
    public async Task Generate_ExistingOperators()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test : System.IEquatable<Test>
            {
                public override string? ToString() => null;
                public override bool Equals(object? a) => true;
                public override int GetHashCode() => 0;
                public bool Equals(Test? a) => true;
                public static bool operator ==(Test a, Test b) => true;
                public static bool operator !=(Test a, Test b) => true;
            }
            """;

        await TestGeneratedAssembly(sourceCode, type => { });
    }

    [Fact]
    public async Task Generate_StringComparison()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(string), StringComparison = System.StringComparison.OrdinalIgnoreCase)]
            public partial struct Test {}
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            var from = (MethodInfo)type.GetMember("FromString").Single();
            var instance1 = from.Invoke(null, ["test"]);
            var instance2 = from.Invoke(null, ["TEST"]);
            Assert.Equal(instance2, instance1);
        });
    }

    [Fact]
    public async Task GenerateStruct_ToString()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test {}
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            CultureInfoUtilities.UseCulture("sv-SE", () =>
            {
                var from = (MethodInfo)type.GetMember("FromInt32").Single();
                var instance = from.Invoke(null, [-42]);
                Assert.NotNull(instance);
                var str = instance.ToString();
                Assert.Equal("Test { Value = -42 }", str);
            });
        });
    }

    [Fact]
    public async Task GenerateStruct_TryParseDoesNotThrow()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test
            {
                public Test(int value)
                {
                    if (value == 0)
                        throw new System.Exception();

                    _value = value;
                }
            }
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            var from = type.GetMember("TryParse").OfType<MethodInfo>().Single(m => m.GetParameters()[0].ParameterType == typeof(string));
            var parsed = from.Invoke(null, ["0", null]);
            Assert.NotNull(parsed);
            Assert.False((bool)parsed);
        });
    }

    [Fact]
    public async Task GenerateStruct_Parse_ReadOnlySpan()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test {}
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            var parse = type.GetMember("Parse").Length;
            Assert.Equal(2, parse);
        });
    }

    [Fact]
    public async Task GenerateStruct_Parse_ReadOnlySpan_String()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(string))]
            public partial struct Test {}
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            var parse = type.GetMember("Parse").Length;
            Assert.Equal(2, parse);
        });
    }

    [Fact]
    public async Task Generate_IStronglyTypedId()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(string))]
            public partial struct Test {}

            namespace Meziantou.Framework
            {
                interface IStronglyTypedId {}
                interface IStronglyTypedId<T> {}
            }
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            var interfaces = type.GetInterfaces();
            Assert.Contains(interfaces, x => x.FullName == "Meziantou.Framework.IStronglyTypedId");
            Assert.Contains(interfaces, x => x.FullName is not null && x.FullName.StartsWith("Meziantou.Framework.IStronglyTypedId`1", StringComparison.Ordinal));
        });
    }

    [Theory]
    [InlineData("Microsoft.NETFramework.ReferenceAssemblies.net472", "1.0.3", "", "IFormattable")]
    [InlineData("Microsoft.NETCore.App.Ref", "6.0.0", "ref/", "IFormattable, ISpanFormattable")]
    [InlineData("Microsoft.NETCore.App.Ref", "7.0.0", "ref/", "IFormattable, IParsable`1, ISpanFormattable, ISpanParsable`1")]
    [InlineData("Microsoft.NETCore.App.Ref", "8.0.0", "ref/", "IFormattable, IParsable`1, ISpanFormattable, ISpanParsable`1, IUtf8SpanFormattable, IUtf8SpanParsable`1")]
    public async Task Generate_ParsableAndFormattableInterfaces_DependOnTargetFramework(string packageName, string packageVersion, string referencePath, string expectedInterfaces)
    {
        string[] interfaceNames = ["IFormattable", "ISpanFormattable", "IUtf8SpanFormattable", "IParsable`1", "ISpanParsable`1", "IUtf8SpanParsable`1"];

        foreach (var idType in new[] { "int", "string", "System.Guid", "bool" })
        {
            var sourceCode = AttributeSourceCode + $$"""

                [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof({{idType}}))]
                public partial struct Test {}
                """;

            var compilation = await CreateCompilation(sourceCode, [new NuGetReference(packageName, packageVersion, referencePath)], referenceAnnotations: false);
            GeneratorDriver driver = CSharpGeneratorDriver.Create(generators: [InstantiateGenerator()]);
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics, XunitCancellationToken);
            Assert.Empty(diagnostics);

            using var stream = new MemoryStream();
            var emitResult = outputCompilation.Emit(stream, cancellationToken: XunitCancellationToken);
            Assert.Empty(emitResult.Diagnostics);
            Assert.True(emitResult.Success);

            var type = outputCompilation.GetTypeByMetadataName("Test");
            Assert.NotNull(type);
            var interfaces = type.AllInterfaces.Where(i => i.ContainingNamespace.Name == "System" && interfaceNames.Contains(i.MetadataName)).Select(i => i.MetadataName).Order(StringComparer.Ordinal);
            Assert.Equal(expectedInterfaces, string.Join(", ", interfaces));
        }
    }

    [Fact]
    public async Task Generate_UserDefinedFormattingAndParsingMembers()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test
            {
                public string ToString(string? format, System.IFormatProvider? provider) => "custom";
                public bool TryFormat(System.Span<char> destination, out int charsWritten, System.ReadOnlySpan<char> format, System.IFormatProvider? provider) { charsWritten = 0; return false; }
                public bool TryFormat(System.Span<byte> utf8Destination, out int bytesWritten, System.ReadOnlySpan<char> format, System.IFormatProvider? provider) { bytesWritten = 0; return false; }
                public static bool TryParse(System.ReadOnlySpan<byte> utf8Text, out Test result) { result = FromInt32(utf8Text.Length); return true; }
                public static Test Parse(System.ReadOnlySpan<byte> utf8Text) => FromInt32(-utf8Text.Length);
            }
            """;

        await TestGeneratedAssembly(sourceCode, type =>
        {
            var instance = type.GetMethod("FromInt32")!.Invoke(null, [42])!;
            Assert.Equal("custom", ((IFormattable)instance).ToString("D", formatProvider: null));
            Assert.False(((ISpanFormattable)instance).TryFormat(new char[100], out _, format: default, provider: null));
            Assert.False(((IUtf8SpanFormattable)instance).TryFormat(new byte[100], out _, format: default, provider: null));

            var tryParseResult = typeof(StronglyTypedIdSourceGeneratorTests).GetMethod(nameof(TryParseUtf8), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type).Invoke(null, ["abc"u8.ToArray()]);
            Assert.Equal(3, type.GetProperty("Value")!.GetValue(tryParseResult));

            var parseResult = typeof(StronglyTypedIdSourceGeneratorTests).GetMethod(nameof(ParseUtf8), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type).Invoke(null, ["abc"u8.ToArray()]);
            Assert.Equal(-3, type.GetProperty("Value")!.GetValue(parseResult));
        });
    }

    private static T TryParseUtf8<T>(byte[] utf8Text) where T : IUtf8SpanParsable<T>
    {
        Assert.True(T.TryParse(utf8Text, provider: null, out var result));
        return result;
    }

    private static T ParseUtf8<T>(byte[] utf8Text) where T : IUtf8SpanParsable<T> => T.Parse(utf8Text, provider: null);

    [Fact]
    public async Task Generate_IComparable_Struct_ReferenceType()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(string))]
            public partial struct Test : System.IComparable<Test> {}
            """;

        await TestGeneratedAssembly(sourceCode, type => { });
    }

    [Fact]
    public async Task Generate_IComparable_Struct_ValueType()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial struct Test : System.IComparable<Test> {}
            """;

        await TestGeneratedAssembly(sourceCode, type => { });
    }

    [Fact]
    public async Task Generate_IComparable_Class_ReferenceType()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(string))]
            public partial class Test : System.IComparable<Test> {}
            """;

        await TestGeneratedAssembly(sourceCode, type => { });
    }

    [Fact]
    public async Task Generate_IComparable_Class_ValueType()
    {
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedIdAttribute(typeof(int))]
            public partial class Test : System.IComparable<Test> {}
            """;

        await TestGeneratedAssembly(sourceCode, type => { });
    }

    [Fact]
    public async Task GeneratedXmlDocumentationUsesValidTags()
    {
        var sourceCode = "[Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))] public partial struct Test { }";
        var result = await GenerateFiles(sourceCode);
        var generated = result.GeneratorResult.GeneratedTrees.Single().ToString();

        // '<return>' is not a valid documentation tag, the correct one is '<returns>'
        Assert.DoesNotContain("<return>", generated);
        Assert.Contains("<returns>", generated);

        // '<see>' must always carry a 'cref' or a 'langword' attribute
        Assert.DoesNotContain("<see>", generated);
    }

    [Fact]
    public async Task GeneratedXmlDocumentation_ComparisonOperators()
    {
        var sourceCode = "[Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))] public partial struct Test : System.IComparable { }";
        var result = await GenerateFiles(sourceCode);
        var type = result.OutputCompilation.GetTypeByMetadataName("Test")!;
        AssertReturns("op_LessThan", " is less than <");
        AssertReturns("op_LessThanOrEqual", " is less than or equal to <");
        AssertReturns("op_GreaterThan", " is greater than <");
        AssertReturns("op_GreaterThanOrEqual", " is greater than or equal to <");

        void AssertReturns(string methodName, string expected)
        {
            var syntax = Assert.Single(type.GetMembers(methodName)).DeclaringSyntaxReferences.Single().GetSyntax(XunitCancellationToken);
            Assert.Contains(expected, syntax.GetLeadingTrivia().ToFullString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TestIncrementalSupport_IStronglyTypedIdUnderlyingType()
    {
        const string IdSourceCode = "[Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))] public partial struct Test { }";
        const string InterfaceWithoutUnderlyingType = "namespace Meziantou.Framework { public interface IStronglyTypedId { string ValueAsString { get; } } }";
        const string InterfaceWithUnderlyingType = "namespace Meziantou.Framework { public interface IStronglyTypedId { string ValueAsString { get; } System.Type UnderlyingType { get; } } }";

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [InstantiateGenerator()],
            driverOptions: new GeneratorDriverOptions(default, trackIncrementalGeneratorSteps: true));

        var compilation = await CreateCompilation(IdSourceCode, [new NuGetReference("Microsoft.NETCore.App.Ref", NetCoreVersion, "ref/")]);
        compilation = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(InterfaceWithoutUnderlyingType));
        driver = driver.RunGenerators(compilation, XunitCancellationToken);
        Assert.DoesNotContain("UnderlyingType", GetGeneratedSource(driver));

        // Only the definition of IStronglyTypedId changes, so the generated code must not be reused
        compilation = compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.Last(), CSharpSyntaxTree.ParseText(InterfaceWithUnderlyingType));
        driver = driver.RunGenerators(compilation, XunitCancellationToken);
        Assert.Contains("UnderlyingType", GetGeneratedSource(driver));

        static string GetGeneratedSource(GeneratorDriver driver)
        {
            return driver.GetRunResult().Results.Single().GeneratedSources.Single().SourceText.ToString();
        }
    }

    [Fact]
    public void AttributeInfoDoesNotKeepReferenceToCompilationData()
    {
        // AttributeInfo is the value cached by the incremental pipeline. Keeping a syntax node, a symbol or a compilation
        // would root the whole compilation for the lifetime of the IDE session.
        var type = typeof(StronglyTypedIdSourceGenerator).GetNestedType("AttributeInfo", BindingFlags.NonPublic);
        Assert.NotNull(type);

        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            var keepsCompilationData = typeof(SyntaxNode).IsAssignableFrom(field.FieldType)
                || typeof(ISymbol).IsAssignableFrom(field.FieldType)
                || typeof(Compilation).IsAssignableFrom(field.FieldType)
                || typeof(SyntaxTree).IsAssignableFrom(field.FieldType);

            Assert.False(keepsCompilationData, $"'{field.Name}' keeps a reference to the compilation");
        }
    }

    [Fact]
    public async Task GeneratedConverterTypeNames()
    {
        // These names are part of the public surface of the generated types and are documented in the readme
        var sourceCode = """
            [Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))]
            public partial struct ProjectId { }

            namespace Meziantou.Framework
            {
                public interface IStronglyTypedId { string ValueAsString { get; } System.Type UnderlyingType { get; } }
                public interface IStronglyTypedId<T> : IStronglyTypedId { T Value { get; } }
            }
            """;
        var compilation = await CreateCompilation(sourceCode,
        [
            new NuGetReference("Microsoft.NETCore.App.Ref", NetCoreVersion, "ref/"),
            new NuGetReference("Newtonsoft.Json", "13.0.4", "lib/netstandard2.0/"),
            new NuGetReference("MongoDB.Bson", "2.18.0", "lib/netstandard2.1/"),
        ]);

        GeneratorDriver driver = CSharpGeneratorDriver.Create(generators: [InstantiateGenerator()]);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics, XunitCancellationToken);
        Assert.Empty(diagnostics);

        var type = outputCompilation.GetTypeByMetadataName("ProjectId");
        Assert.NotNull(type);
        Assert.NotEmpty(type.GetTypeMembers("ProjectIdTypeConverter"));
        Assert.NotEmpty(type.GetTypeMembers("ProjectIdJsonConverter"));
        Assert.NotEmpty(type.GetTypeMembers("ProjectIdNewtonsoftJsonConverter"));
        Assert.NotEmpty(type.GetTypeMembers("ProjectIdBsonConverter"));

        // IStronglyTypedId<T> is parameterized with the underlying type, not with the id type
        Assert.Contains(type.AllInterfaces, i => i.Name == "IStronglyTypedId" && i.TypeArguments is [{ SpecialType: SpecialType.System_Int32 }]);
    }

    [Fact]
    public async Task TestIncrementalSupport()
    {
        var generator = InstantiateGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: new ISourceGenerator[] { generator },
            driverOptions: new GeneratorDriverOptions(default, trackIncrementalGeneratorSteps: true));

        // Run the generator once
        var sourceCode = "[Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))] public partial struct Test { }";
        var compilation = await CreateCompilation(sourceCode,
        [
            new NuGetReference("Microsoft.NETCore.App.Ref", NetCoreVersion, "ref/"),
        ]);
        var result = RunGenerator();

        // Add dummy syntax tree
        compilation = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(""));
        result = RunGenerator();
        AssertSyntaxStepIsCached(result);
        AssertOutputIsCached(result);

        // Replace struct with record struct
        compilation = compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.First(), CSharpSyntaxTree.ParseText("[Meziantou.Framework.Annotations.StronglyTypedId(typeof(int))] public partial record struct Test { }"));
        result = RunGenerator(validate: (_, symbol) => Assert.Equal((true, true), (symbol!.IsRecord, symbol.IsValueType)));
        AssertSyntaxStepIsNotCached(result);
        AssertOutputIsNotCached(result);

        // Update references
        var newReferences = await NuGetHelpers.GetNuGetReferences("Newtonsoft.Json", "12.0.3", "lib/netstandard2.0/");
        compilation = compilation.AddReferences(newReferences.Select(path => MetadataReference.CreateFromFile(path)));
        result = RunGenerator(validate: (_, symbol) => Assert.NotEmpty(symbol!.GetTypeMembers("TestNewtonsoftJsonConverter")));
        AssertOutputIsNotCached(result);

        // Update syntax
        compilation = compilation.ReplaceSyntaxTree(compilation.SyntaxTrees.First(), CSharpSyntaxTree.ParseText("public partial struct Test { }"));
        result = RunGenerator(shouldGenerateFiles: false);

        // Add dummy syntax tree
        compilation = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public partial record struct Test2 { }"));
        result = RunGenerator(shouldGenerateFiles: false);
        Assert.Empty(result.TrackedSteps);

        static void AssertOutputIsCached(GeneratorRunResult result)
        {
            Assert.All(result.TrackedOutputSteps.SelectMany(step => step.Value).SelectMany(value => value.Outputs), output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
        }

        static void AssertOutputIsNotCached(GeneratorRunResult result)
        {
            Assert.All(result.TrackedOutputSteps.SelectMany(step => step.Value).SelectMany(value => value.Outputs), output => Assert.NotEqual(IncrementalStepRunReason.Cached, output.Reason));
        }

        static void AssertSyntaxStepIsCached(GeneratorRunResult result)
        {
            Assert.All(result.TrackedSteps["Syntax"].SelectMany(step => step.Outputs), output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
        }

        static void AssertSyntaxStepIsNotCached(GeneratorRunResult result)
        {
            Assert.DoesNotContain(IncrementalStepRunReason.Cached, result.TrackedSteps["Syntax"].SelectMany(step => step.Outputs).Select(output => output.Reason));
        }

        GeneratorRunResult RunGenerator(bool shouldGenerateFiles = true, Action<Compilation, INamedTypeSymbol?>? validate = null)
        {
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics, XunitCancellationToken);
            Assert.Empty(diagnostics);

            var type = outputCompilation.GetTypeByMetadataName("Test");
            validate?.Invoke(outputCompilation, type);
            if (shouldGenerateFiles)
            {
                Assert.NotNull(type);
                Assert.NotEmpty(type.GetMembers("FromInt32"));

                // Run the driver twice to ensure the second invocation is cached
                var driver2 = driver.RunGenerators(compilation, XunitCancellationToken);
                AssertSyntaxStepIsCached(driver2.GetRunResult().Results.Single());
                AssertOutputIsCached(driver2.GetRunResult().Results.Single());
            }

            return driver.GetRunResult().Results.Single();
        }
    }

    public sealed record BuildMatrixArguments(string IdType, string TypeDeclaration, NuGetReference[] NuGetReferences);

    public static TheoryData<BuildMatrixArguments> BuildMatrixTestCases()
    {
        return [.. BuildMatrixTestCases()];

        static IEnumerable<BuildMatrixArguments> BuildMatrixTestCases()
        {
            var types = new[]
            {
                "global::System.Boolean",
                "global::System.Byte",
                "global::System.DateTime",
                "global::System.DateTimeOffset",
                "global::System.Decimal",
                "global::System.Double",
                "global::System.Guid",
                "global::System.Int16",
                "global::System.Int32",
                "global::System.Int64",
                "global::System.SByte",
                "global::System.Single",
                "global::System.String",
                "global::System.UInt16",
                "global::System.UInt32",
                "global::System.UInt64",
            };

            var declarations = new[]
            {
                "partial struct Test { }",
                "readonly partial struct Test { }",
                "partial class Test { }",
                "sealed partial class Test { }",
                "partial record Test { }",
                "sealed partial record Test { }",
                "partial record struct Test { }",
                "readonly partial record struct Test { }",
            };

            foreach (var type in types)
            {
                foreach (var declaration in declarations)
                {
                    foreach (var netFrameworkVersion in new[] { "472", "481" })
                    {
                        yield return new BuildMatrixArguments(type, declaration,
                        [
                            new NuGetReference("Microsoft.NETFramework.ReferenceAssemblies.net" + netFrameworkVersion, "1.0.3", ""),
                        ]);
                    }

                    yield return new BuildMatrixArguments(type, declaration, [new NuGetReference("Microsoft.NETCore.App.Ref", NetCoreVersion, "ref/")]);

                    foreach (var newtonsoftJson in new[] { "12.0.3" })
                    {
                        yield return new BuildMatrixArguments(type, declaration,
                        [
                            new NuGetReference("Microsoft.NETCore.App.Ref", NetCoreVersion, "ref/"),
                            new NuGetReference("Newtonsoft.Json", newtonsoftJson, "lib/netstandard2.0/"),
                        ]);
                    }

                    foreach (var mongodb in new[] { "2.18.0" })
                    {
                        yield return new BuildMatrixArguments(type, declaration,
                        [
                            new NuGetReference("Microsoft.NETCore.App.Ref", NetCoreVersion, "ref/"),
                            new NuGetReference("MongoDB.Bson", mongodb, "lib/netstandard2.1/"),
                        ]);
                    }
                }
            }

            // Add specific test cases
            foreach (var declaration in declarations)
            {
                yield return new BuildMatrixArguments("global::System.Half", declaration, [new NuGetReference("Microsoft.NETCore.App.Ref", NetCoreVersion, "ref/")]);
                yield return new BuildMatrixArguments("global::System.Int128", declaration, [new NuGetReference("Microsoft.NETCore.App.Ref", NetCoreVersion, "ref/")]);
                yield return new BuildMatrixArguments("global::System.UInt128", declaration, [new NuGetReference("Microsoft.NETCore.App.Ref", NetCoreVersion, "ref/")]);
                yield return new BuildMatrixArguments("global::System.Numerics.BigInteger", declaration, [new NuGetReference("Microsoft.NETCore.App.Ref", NetCoreVersion, "ref/")]);

                foreach (var mongodb in new[] { "2.29.0" })
                {
                    yield return new BuildMatrixArguments("global::MongoDB.Bson.ObjectId", declaration,
                    [
                        new NuGetReference("Microsoft.NETCore.App.Ref", NetCoreVersion, "ref/"),
                        new NuGetReference("MongoDB.Bson", mongodb, "lib/netstandard2.1/"),
                    ]);
                }
            }
        }
    }

    [Theory]
    [MemberData(nameof(BuildMatrixTestCases))]
    public async Task BuildMatrix(BuildMatrixArguments arg)
    {
        var generator = InstantiateGenerator();
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: [generator],
            driverOptions: new GeneratorDriverOptions(default, trackIncrementalGeneratorSteps: true));

        // Run the generator once
        var sourceCode = $$"""
            namespace Dummy.System { }
            namespace Dummy.Newtonsoft { }
            namespace Dummy.MongoDB { }
            namespace Dummy
            {
                [Meziantou.Framework.Annotations.StronglyTypedId(typeof({{arg.IdType}}))] {{arg.TypeDeclaration}}
            }
            """;
        var compilation = await CreateCompilation(sourceCode, arg.NuGetReferences);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics, XunitCancellationToken);
        Assert.Empty(diagnostics);

        var runResult = driver.GetRunResult();

        // Validate the output project compiles
        using var ms = new MemoryStream();
        var compilationOutput = outputCompilation.Emit(ms, cancellationToken: XunitCancellationToken);

        var diags = string.Join('\n', compilationOutput.Diagnostics);
        var generated = runResult.GeneratedTrees.Length > 0 ? (await runResult.GeneratedTrees[0].GetRootAsync(XunitCancellationToken)).ToFullString() : "<no file generated>";
        Assert.True(compilationOutput.Success);
        Assert.Empty(compilationOutput.Diagnostics);
    }

    /// <summary>Loads the generated assembly and ensures the members are generated for every expected type.</summary>
    private static void AssertGeneratedTypes((GeneratorDriverRunResult GeneratorResult, Compilation OutputCompilation, byte[]? Assembly, byte[] Symbols) result, string[] typeNames)
    {
        Assert.NotNull(result.Assembly);

        var alc = new AssemblyLoadContext("test", isCollectible: true);
        try
        {
            var assembly = alc.LoadFromStream(new MemoryStream(result.Assembly), new MemoryStream(result.Symbols));
            foreach (var typeName in typeNames)
            {
                var type = assembly.GetType(typeName);
                Assert.NotNull(type);

                var from = (MethodInfo)type.GetMember("FromInt32").Single();
                var instance = from.Invoke(null, [10]);
                Assert.Equal("10", System.Text.Json.JsonSerializer.Serialize(instance));
            }
        }
        finally
        {
            alc.Unload();
        }
    }

    private static Task TestGeneratedAssembly([StringSyntax("c#-test")] string sourceCode, Action<Type> assert)
    {
        return TestGeneratedAssembly(sourceCode, typeName: null, assert);
    }

    private static async Task TestGeneratedAssembly([StringSyntax("c#-test")] string sourceCode, string? typeName, Action<Type> assert, bool mustGenerateTrees = true)
    {
        var result = await GenerateFiles(sourceCode);
        Assert.Empty(result.GeneratorResult.Diagnostics);

        if (mustGenerateTrees)
        {
            Assert.Single(result.GeneratorResult.GeneratedTrees);
        }
        else
        {
            Assert.Empty(result.GeneratorResult.GeneratedTrees);
            return;
        }

        var alc = new AssemblyLoadContext("test", isCollectible: true);
        try
        {
            Assert.NotNull(result.Assembly);
            var assembly = alc.LoadFromStream(new MemoryStream(result.Assembly), new MemoryStream(result.Symbols));
            var type = assembly.GetType(typeName ?? "Test");
            Assert.NotNull(type);

            assert(type);
        }
        finally
        {
            alc.Unload();
        }
    }
}
