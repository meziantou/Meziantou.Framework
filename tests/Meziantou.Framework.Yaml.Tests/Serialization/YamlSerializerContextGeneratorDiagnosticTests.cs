using System.Collections.Immutable;
using Meziantou.Framework.Yaml.Serialization;
using Meziantou.Framework.Yaml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Meziantou.Framework.Yaml.Tests.Serialization;

public class YamlSerializerContextGeneratorDiagnosticTests
{
    private static readonly string[] NullableWarningIds = ["CS8600", "CS8601", "CS8602", "CS8603", "CS8604", "CS8618"];

    private static readonly ImmutableDictionary<string, ReportDiagnostic> NullableWarningsAsErrors =
        NullableWarningIds.ToImmutableDictionary(id => id, static _ => ReportDiagnostic.Error, StringComparer.Ordinal);

    [Fact]
    public void GeneratorDoesNotReportNullableWarningsForMissingNullableInitOnlyProperties()
    {
        const string Source = """
            #nullable enable

            using Meziantou.Framework.Yaml.Serialization;

            public sealed class AppOptions
            {
                public string? NullableMock { get; init; }

                public string NonNullableMock { get; init; } = string.Empty;
            }

            [YamlSerializable(typeof(AppOptions))]
            internal partial class AppOptionsYamlContext : YamlSerializerContext
            {
            }
            """;

        var result = RunGenerator(Source);

        var nullableDiagnostics = result.Diagnostics
            .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)
            .Where(diagnostic => NullableWarningIds.Contains(diagnostic.Id, StringComparer.Ordinal))
            .ToArray();

        Assert.Empty(nullableDiagnostics);
        Assert.Contains("NullableMock", result.GeneratedSource);
        Assert.Contains("NonNullableMock", result.GeneratedSource);
    }

    [Fact]
    public void AnalyzerReportsErrorForNonAssignableDerivedTypeMapping()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public abstract class Animal
            {
            }

            public sealed class Rock
            {
            }

            [YamlSerializable(typeof(Animal))]
            [YamlDerivedTypeMapping(typeof(Animal), typeof(Rock), "rock")]
            internal partial class InvalidMappingContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY020")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("Rock", diagnostic.GetMessage());
        Assert.Contains("Animal", diagnostic.GetMessage());

        var result = RunGenerator(Source);
        Assert.Empty(result.GeneratorDiagnostics);
        AssertInvalidContext(result.GeneratedSource, "MFY020");
    }

    [Fact]
    public void AnalyzerWarnsWhenDerivedTypeMappingBaseUsesSerializerDefaults()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public abstract class Animal
            {
                public string Name { get; set; } = string.Empty;
            }

            public sealed class Dog : Animal
            {
                public int BarkVolume { get; set; }
            }

            [YamlSerializable(typeof(Animal))]
            [YamlDerivedTypeMapping(typeof(Animal), typeof(Dog), "dog")]
            internal partial class MappingContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY021")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("Animal", diagnostic.GetMessage());

        var result = RunGenerator(Source);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Contains("runtimeType == typeof(global::Dog)", result.GeneratedSource);
    }

    [Fact]
    public void MFY002_IsSuppressed_WhenContextLevelConverterHandlesMemberType()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class CustomType
            {
                public string Value { get; set; } = string.Empty;
            }

            public sealed class CustomTypeConverter : YamlConverter<CustomType>
            {
                public override CustomType Read(YamlReader reader)
                {
                    var value = reader.GetScalarValue();
                    reader.Read();
                    return new CustomType { Value = value };
                }

                public override void Write(YamlWriter writer, CustomType value)
                {
                    writer.WriteScalar(value.Value);
                }
            }

            public sealed class ModelWithCustomType
            {
                public CustomType? Item { get; set; }
            }

            [YamlSerializable(typeof(ModelWithCustomType))]
            [YamlSourceGenerationOptions(Converters = [typeof(CustomTypeConverter)])]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static d => d.Id == "MFY002")
            .ToArray();

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void MFY002_IsSuppressed_WhenMemberHasYamlConverterAttribute()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class CustomType
            {
                public string Value { get; set; } = string.Empty;
            }

            public sealed class CustomTypeConverter : YamlConverter<CustomType>
            {
                public override CustomType Read(YamlReader reader)
                {
                    var value = reader.GetScalarValue();
                    reader.Read();
                    return new CustomType { Value = value };
                }

                public override void Write(YamlWriter writer, CustomType value)
                {
                    writer.WriteScalar(value.Value);
                }
            }

            public sealed class ModelWithConverterOnMember
            {
                [YamlConverter(typeof(CustomTypeConverter))]
                public CustomType? Item { get; set; }
            }

            [YamlSerializable(typeof(ModelWithConverterOnMember))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(d => d.Id == "MFY002")
            .ToArray();

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void MFY002_IsSuppressed_WhenTypeHasYamlConverterAttribute()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class TypeLevelConverter : YamlConverter<ConverterDecoratedType>
            {
                public override ConverterDecoratedType Read(YamlReader reader)
                {
                    var value = reader.GetScalarValue();
                    reader.Read();
                    return new ConverterDecoratedType { Value = value };
                }

                public override void Write(YamlWriter writer, ConverterDecoratedType value)
                {
                    writer.WriteScalar(value.Value);
                }
            }

            [YamlConverter(typeof(TypeLevelConverter))]
            public sealed class ConverterDecoratedType
            {
                public string Value { get; set; } = string.Empty;
            }

            public sealed class ModelWithTypeLevelConverter
            {
                public ConverterDecoratedType? Item { get; set; }
            }

            [YamlSerializable(typeof(ModelWithTypeLevelConverter))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static d => d.Id == "MFY002")
            .ToArray();

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void MFY002_IsSuppressed_WhenContextConverterHandlesArrayElementType()
    {
        const string Source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class CustomType
            {
                public string Value { get; set; } = string.Empty;
            }

            public sealed class CustomTypeConverter : YamlConverter<CustomType>
            {
                public override CustomType Read(YamlReader reader)
                {
                    var value = reader.GetScalarValue();
                    reader.Read();
                    return new CustomType { Value = value };
                }

                public override void Write(YamlWriter writer, CustomType value)
                {
                    writer.WriteScalar(value.Value);
                }
            }

            public sealed class ModelWithList
            {
                public List<CustomType>? Items { get; set; }
            }

            [YamlSerializable(typeof(ModelWithList))]
            [YamlSourceGenerationOptions(Converters = [typeof(CustomTypeConverter)])]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static d => d.Id == "MFY002")
            .ToArray();

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void MFY002_IsSuppressed_WhenContextConverterHandlesDictionaryValueType()
    {
        const string Source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class CustomType
            {
                public string Value { get; set; } = string.Empty;
            }

            public sealed class CustomTypeConverter : YamlConverter<CustomType>
            {
                public override CustomType Read(YamlReader reader)
                {
                    var value = reader.GetScalarValue();
                    reader.Read();
                    return new CustomType { Value = value };
                }

                public override void Write(YamlWriter writer, CustomType value)
                {
                    writer.WriteScalar(value.Value);
                }
            }

            public sealed class ModelWithDictionary
            {
                public Dictionary<string, CustomType>? Items { get; set; }
            }

            [YamlSerializable(typeof(ModelWithDictionary))]
            [YamlSourceGenerationOptions(Converters = [typeof(CustomTypeConverter)])]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static d => d.Id == "MFY002")
            .ToArray();

        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MFY002_IsSuppressed_ForMembersOfTypeWithYamlConverterAttribute(bool listTypeWithConverter)
    {
        var source = $$"""
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class TypeLevelConverter : YamlConverter<ConverterDecoratedType>
            {
                public override ConverterDecoratedType Read(YamlReader reader)
                {
                    reader.Skip();
                    return new ConverterDecoratedType();
                }

                public override void Write(YamlWriter writer, ConverterDecoratedType value)
                {
                    writer.WriteScalar("value");
                }
            }

            [YamlConverter(typeof(TypeLevelConverter))]
            public sealed class ConverterDecoratedType
            {
                public System.Action? Callback { get; set; }
            }

            public sealed class ModelWithTypeLevelConverter
            {
                public ConverterDecoratedType? Item { get; set; }

                public System.Collections.Generic.List<ConverterDecoratedType>? Items { get; set; }
            }

            [YamlSerializable(typeof(ModelWithTypeLevelConverter))]
            {{(listTypeWithConverter ? "[YamlSerializable(typeof(ConverterDecoratedType))]" : "")}}
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var result = RunGenerator(source);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Contains("TypeLevelConverter", result.GeneratedSource);
    }

    [Fact]
    public void MFY002_IsSuppressed_WhenMemberTypeIsTransitivelyGenerated()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class UnhandledType
            {
                public string Value { get; set; } = string.Empty;
            }

            public sealed class ModelWithUnhandledType
            {
                public UnhandledType? Item { get; set; }
            }

            [YamlSerializable(typeof(ModelWithUnhandledType))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static d => d.Id == "MFY002")
            .ToArray();

        Assert.Empty(diagnostics);

        var result = RunGenerator(Source);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Contains("UnhandledType", result.GeneratedSource);
    }

    [Fact]
    public void MFY002_StillFires_WhenConverterDoesNotHandleUnsupportedMemberType()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class TypeA
            {
                public string Value { get; set; } = string.Empty;
            }

            public sealed class TypeAConverter : YamlConverter<TypeA>
            {
                public override TypeA Read(YamlReader reader)
                {
                    var value = reader.GetScalarValue();
                    reader.Read();
                    return new TypeA { Value = value };
                }

                public override void Write(YamlWriter writer, TypeA value)
                {
                    writer.WriteScalar(value.Value);
                }
            }

            public sealed class ModelWithUnsupportedInterface
            {
                public System.IDisposable? Item { get; set; }
            }

            [YamlSerializable(typeof(ModelWithUnsupportedInterface))]
            [YamlSourceGenerationOptions(Converters = [typeof(TypeAConverter)])]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(d => d.Id == "MFY002")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Contains("IDisposable", diagnostic.GetMessage());
    }

    [Fact]
    public void GeneratorTransitivelyGeneratesExternalMemberTypes()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;
            using Meziantou.Framework.Yaml.Tests.Serialization;

            [YamlSerializable(typeof(ExternalTransitiveRoot))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var result = RunGenerator(
            Source,
            MetadataReference.CreateFromFile(typeof(ExternalTransitiveRoot).Assembly.Location));

        var diagnostics = result.Diagnostics
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Where(static diagnostic => diagnostic.Location.SourceTree?.FilePath.EndsWith(".g.cs", StringComparison.Ordinal) != true)
            .ToArray();

        Assert.Empty(diagnostics);
        Assert.Contains("ExternalTransitiveChild", result.GeneratedSource);
    }

    // On older frameworks, an assembly declares its own copy of the types the compiler recognizes by name. The generator
    // matches them by name too, rather than with the type the compilation resolves.
    [Fact]
    public void Generator_SetsRequiredMembersAttributeDeclaredByAnotherAssembly_IsRecognized()
    {
        const string LibrarySource = """
            namespace System.Diagnostics.CodeAnalysis
            {
                [AttributeUsage(AttributeTargets.Constructor, AllowMultiple = false, Inherited = false)]
                internal sealed class SetsRequiredMembersAttribute : Attribute
                {
                }
            }

            namespace Library
            {
                public sealed class Model
                {
                    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
                    public Model()
                    {
                        Name = "default";
                    }

                    public required string Name { get; set; }
                }
            }
            """;
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            [YamlSerializable(typeof(Library.Model))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var result = RunGenerator(Source, CreateLibraryReference("SetsRequiredMembersPolyfillLibrary", LibrarySource));

        Assert.Contains("var instance = hasExistingInstance ? existingInstance! : new global::Library.Model();", result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("instance.Name = ", result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Generator_IsExternalInitDeclaredByAnotherAssembly_IsRecognized()
    {
        const string LibrarySource = """
            namespace System.Runtime.CompilerServices
            {
                internal static class IsExternalInit
                {
                }
            }

            namespace Library
            {
                public sealed class Model
                {
                    public string Name { get; init; } = "";
                }
            }
            """;
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            [YamlSerializable(typeof(Library.Model))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var result = RunGenerator(Source, CreateLibraryReference("IsExternalInitPolyfillLibrary", LibrarySource));

        Assert.Contains("__unsafeAccessor0_set_Name(instance, ", result.GeneratedSource, StringComparison.Ordinal);
        Assert.DoesNotContain("instance.Name = ", result.GeneratedSource, StringComparison.Ordinal);
    }

    private static PortableExecutableReference CreateLibraryReference(string name, [StringSyntax("c#-test")] string source)
    {
        var library = CSharpCompilation.Create(
            assemblyName: "Meziantou.Framework.Yaml.Tests." + name,
            syntaxTrees: [CSharpSyntaxTree.ParseText(source, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview))],
            references: GetMetadataReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        var emitResult = library.Emit(image);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));
        return MetadataReference.CreateFromImage(image.ToArray());
    }

    [Fact]
    public void MFY002_IsSuppressed_WhenMemberTypeIsUntypedObject()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class ModelWithObject
            {
                public object? Item { get; set; }
            }

            [YamlSerializable(typeof(ModelWithObject))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var result = RunGenerator(Source);

        var diagnostics = result.Diagnostics
            .Where(static d => d.Id == "MFY002")
            .ToArray();

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void MFY002_IsSuppressed_WhenConverterInheritsFromAnotherConverter()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class CustomType
            {
                public string Value { get; set; } = string.Empty;
            }

            public class BaseCustomTypeConverter : YamlConverter<CustomType>
            {
                public override CustomType Read(YamlReader reader)
                {
                    var value = reader.GetScalarValue();
                    reader.Read();
                    return new CustomType { Value = value };
                }

                public override void Write(YamlWriter writer, CustomType value)
                {
                    writer.WriteScalar(value.Value);
                }
            }

            public sealed class DerivedCustomTypeConverter : BaseCustomTypeConverter
            {
            }

            public sealed class ModelWithCustomType
            {
                public CustomType? Item { get; set; }
            }

            [YamlSerializable(typeof(ModelWithCustomType))]
            [YamlSourceGenerationOptions(Converters = [typeof(DerivedCustomTypeConverter)])]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(d => d.Id == "MFY002")
            .ToArray();

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void MFY002_IsSuppressed_WhenContextConverterHandlesNullableValueType()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public struct CustomStruct
            {
                public int Value { get; set; }
            }

            public sealed class CustomStructConverter : YamlConverter<CustomStruct>
            {
                public override CustomStruct Read(YamlReader reader)
                {
                    var value = reader.GetScalarValue();
                    reader.Read();
                    return new CustomStruct { Value = int.Parse(value) };
                }

                public override void Write(YamlWriter writer, CustomStruct value)
                {
                    writer.WriteScalar(value.Value.ToString());
                }
            }

            public sealed class ModelWithNullableStruct
            {
                public CustomStruct? Item { get; set; }
            }

            [YamlSerializable(typeof(ModelWithNullableStruct))]
            [YamlSourceGenerationOptions(Converters = [typeof(CustomStructConverter)])]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(d => d.Id == "MFY002")
            .ToArray();

        Assert.Empty(diagnostics);
    }

    // The converter reads the whole value: the constructor and the members of the type are not used
    [Theory]
    [InlineData("public Item(ReadOnlySpan<int> x) => X = x.Length; public int X { get; set; }")]
    [InlineData("public Item(ref int x) => X = x; public int X { get; set; }")]
    [InlineData("public Action? Callback { get; set; }")]
    public void TypeWithAContextConverter_IsNotValidatedAsAnObject(string members)
    {
        var source = $$"""
            #nullable enable
            global using System;
            global using System.Collections.Generic;
            using Meziantou.Framework.Yaml;
            using Meziantou.Framework.Yaml.Serialization;

            public class Item { {{members}} }

            public sealed class ItemConverter : YamlConverter<Item>
            {
                public override Item? Read(YamlReader reader) { reader.Skip(); return null; }

                public override void Write(YamlWriter writer, Item? value) => writer.WriteNullValue();
            }

            public class Holder { public Item? Value { get; set; } }

            [YamlSourceGenerationOptions(Converters = [typeof(ItemConverter)])]
            [YamlSerializable(typeof(Item))]
            [YamlSerializable(typeof(Holder))]
            public partial class SampleContext : YamlSerializerContext;
            """;

        Assert.Empty(RunAnalyzer(source));
        var result = RunGenerator(source);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain("MFY0", result.GeneratedSource);
    }

    // The generated code and the library files added to the compilation cannot rely on ImplicitUsings
    [Fact]
    public void ProjectWithoutGlobalUsings_GeneratedCodeCompiles()
    {
        const string Source = """
            #nullable enable
            using Meziantou.Framework.Yaml;
            using Meziantou.Framework.Yaml.Serialization;

            namespace Sample;

            public enum Kind { None, First }

            [YamlPolymorphic]
            [YamlDerivedType(typeof(Dog), "dog", Tag = "!dog")]
            public abstract class Animal { public string? Name { get; set; } }

            public sealed class Dog : Animal { public int Age { get; set; } }

            public record Person(string Name, int? Age, System.Collections.Generic.IReadOnlyList<string>? Tags = null);

            public struct Point { public int X { get; set; } public double Y { get; set; } }

            public class Item : IYamlOnDeserialized, IYamlOnSerializing
            {
                public required string Id { get; init; }
                public Kind Kind { get; set; }
                public System.Guid Guid { get; set; }
                public System.DateTimeOffset Date { get; set; }
                public System.TimeSpan? Duration { get; set; }
                public System.Uri? Link { get; set; }
                public byte[]? Data { get; set; }
                public Animal? Animal { get; set; }
                public Person? Person { get; set; }
                public Point? Point { get; set; }
                public object? Untyped { get; set; }
                public int[]? Array { get; set; }
                public System.Collections.Generic.HashSet<string>? Set { get; set; }
                public System.Collections.Immutable.ImmutableArray<int> Immutable { get; set; }
                public System.Collections.Generic.Dictionary<int, Point>? Points { get; set; }
                public System.Collections.Generic.KeyValuePair<string, int> Pair { get; set; }

                [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
                public System.Collections.Generic.List<Person> People { get; } = [];

                [YamlInclude]
                private int Hidden { get; set; }

                [YamlExtensionData]
                public System.Collections.Generic.Dictionary<string, object?>? Extra { get; set; }

                public void OnDeserialized() { }

                public void OnSerializing() { }
            }

            [YamlSerializable(typeof(Item))]
            [YamlSerializable(typeof(System.Collections.Generic.List<Item>))]
            public partial class SampleContext : YamlSerializerContext;
            """;

        var result = RunGenerator(Source);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.DoesNotContain(result.OutputCompilation.GetDiagnostics(), static diagnostic => diagnostic.Severity is DiagnosticSeverity.Error);
        Assert.Contains("partial class SampleContext", result.GeneratedSource);
    }

    [Fact]
    public void FileLocalContext_IsReportedAndTheOtherContextsAreGenerated()
    {
        const string Source = """
            global using System;
            global using System.Collections.Generic;
            using Meziantou.Framework.Yaml.Serialization;

            public class Item { public int X { get; set; } }

            [YamlSerializable(typeof(Item))]
            file partial class LocalContext : YamlSerializerContext;

            [YamlSerializable(typeof(Item))]
            public partial class SampleContext : YamlSerializerContext;
            """;

        var result = RunGenerator(Source);

        var diagnostic = Assert.Single(result.GeneratorDiagnostics);
        Assert.Equal("MFY008", diagnostic.Id);
        Assert.Contains("LocalContext", diagnostic.GetMessage());
        var compilerError = Assert.Single(result.OutputCompilation.GetDiagnostics(), static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains("LocalContext", compilerError.GetMessage());
        Assert.Contains("partial class SampleContext", result.GeneratedSource);
    }

    [Theory]
    [InlineData("public class Item { public Action? Callback { get; set; } }", "MFY002", "'Callback'")]
    [InlineData("public class Item { public Span<int> Value { get => default; set { } } }", "MFY002", "'Value'")]
    [InlineData("public class Item { [YamlInclude] private Nested? Value { get; set; } private class Nested { public int X { get; set; } } }", "MFY010", "Nested' is not accessible")]
    [InlineData("public class Item { [YamlInclude] private List<Nested>? Value { get; set; } private class Nested { public int X { get; set; } } }", "MFY010", "Nested' is not accessible")]
    [InlineData("public class Item { public Item(ref int x) => X = x; public int X { get; set; } }", "MFY009", "'x'")]
    [InlineData("public class Item { public Item(ReadOnlySpan<int> x) => X = x.Length; public int X { get; set; } }", "MFY009", "'x'")]
    [InlineData("file class Item { public int X { get; set; } }", "MFY007", "is file-local")]
    [InlineData("public class Item { [Obsolete] public Old? Value { get; set; } } [Obsolete(\"Do not use\", error: true)] public class Old { public int X { get; set; } }", "MFY010", "is obsolete")]
    public void InvalidContext_OnlyTheDiagnosticOfTheAnalyzerIsReported(string type, string expectedId, string expectedMessage)
    {
        var source = $$"""
            #nullable enable
            global using System;
            global using System.Collections.Generic;
            using Meziantou.Framework.Yaml;
            using Meziantou.Framework.Yaml.Serialization;

            {{type}}

            [YamlSerializable(typeof(Item))]
            [YamlSerializable(typeof(int))]
            public partial class SampleContext : YamlSerializerContext;

            public static class Usage
            {
                public static object Value => SampleContext.Default.Int32;
                public static object Context => new SampleContext();
            }
            """;

        var diagnostic = Assert.Single(RunAnalyzer(source));
        Assert.Equal(expectedId, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains(expectedMessage, diagnostic.GetMessage());

        var result = RunGenerator(source);
        Assert.Empty(result.GeneratorDiagnostics);
        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains(expectedId, result.GeneratedSource);
    }

    [Fact]
    public void TypeNamesDoNotConflictWithTheMembersOfTheContext()
    {
        const string Source = """
            global using System;
            global using System.Collections.Generic;
            using Meziantou.Framework.Yaml.Serialization;

            public class RuntimeConverters { public int X { get; set; } }
            public class RuntimeCustomConverterCache { public int X { get; set; } }
            public class FormatYamlEnumName { public int X { get; set; } }
            public class CreateDefaultOptions { public int X { get; set; } }
            public class WriteValue0 { public int X { get; set; } }
            public class ReadValue1 { public int X { get; set; } }
            public class WriteMembers0 { public int X { get; set; } }
            public class ReadObjectCore0 { public int X { get; set; } }
            public class PopulateValue0 { public int X { get; set; } }
            public class GeneratedTypeInfo0 { public int X { get; set; } }

            [YamlSerializable(typeof(RuntimeConverters))]
            [YamlSerializable(typeof(RuntimeCustomConverterCache))]
            [YamlSerializable(typeof(FormatYamlEnumName))]
            [YamlSerializable(typeof(CreateDefaultOptions))]
            [YamlSerializable(typeof(WriteValue0))]
            [YamlSerializable(typeof(ReadValue1))]
            [YamlSerializable(typeof(WriteMembers0))]
            [YamlSerializable(typeof(ReadObjectCore0))]
            [YamlSerializable(typeof(PopulateValue0))]
            [YamlSerializable(typeof(GeneratedTypeInfo0))]
            [YamlSerializable(typeof(Models.Settings))]
            public partial class Settings : YamlSerializerContext;

            namespace Models
            {
                public class Settings { public int X { get; set; } }
            }
            """;

        var result = RunGenerator(Source);

        Assert.Empty(RunAnalyzer(Source));
        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains(" Settings1", result.GeneratedSource);
        Assert.Contains(" RuntimeConverters1", result.GeneratedSource);
    }

    [Fact]
    public void GeneratorReportsErrorForNonPartialContext()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            [YamlSerializable(typeof(string))]
            internal class TestContext : YamlSerializerContext
            {
            }
            """;

        // The analyzer does not report it, as the compiler hides its diagnostics when the context does not implement its base type
        Assert.Empty(RunAnalyzer(Source));

        var result = RunGenerator(Source);
        var diagnostic = Assert.Single(result.GeneratorDiagnostics);
        Assert.Equal("MFY001", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("TestContext", diagnostic.GetMessage());
        Assert.Empty(result.GeneratedSource);
    }

    [Fact]
    public void GeneratorReportsErrorForContextNestedInNonPartialType()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public class Outer
            {
                [YamlSerializable(typeof(string))]
                internal partial class TestContext : YamlSerializerContext
                {
                }
            }
            """;

        Assert.Empty(RunAnalyzer(Source));

        var result = RunGenerator(Source);
        var diagnostic = Assert.Single(result.GeneratorDiagnostics);
        Assert.Equal("MFY001", diagnostic.Id);
        Assert.Contains("Outer.TestContext", diagnostic.GetMessage());
        Assert.Empty(result.GeneratedSource);
    }

    [Fact]
    public void GeneratorSupportsNestedContexts()
    {
        // The helpers shared by the contexts use the implicit usings of the project
        const string Source = """
            global using System;
            global using System.Collections.Generic;
            using Meziantou.Framework.Yaml.Serialization;

            namespace Sample;

            public sealed class Item
            {
                public int Value { get; set; }
            }

            public static partial class Outer
            {
                // Same name as the context below: the generated files must not collide
                [YamlSerializable(typeof(Item))]
                internal sealed partial class AppContext : YamlSerializerContext;

                internal partial struct Inner
                {
                    [YamlSerializable(typeof(Item))]
                    internal sealed partial class AppContext : YamlSerializerContext;
                }
            }

            public partial class GenericOuter<T>
            {
                [YamlSerializable(typeof(Item))]
                internal sealed partial class @class : YamlSerializerContext;

                [YamlSerializable(typeof(Item))]
                internal sealed partial class AppContext : YamlSerializerContext;
            }

            // Names that would collide with the contexts above if the punctuation of the type names were replaced
            public partial class GenericOuter_T_
            {
                [YamlSerializable(typeof(Item))]
                internal sealed partial class AppContext : YamlSerializerContext;
            }
            """;

        var result = RunGenerator(Source);

        // Two contexts with the same hint name would be reported as a generator warning
        Assert.DoesNotContain(result.Diagnostics, diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
        Assert.Contains("partial class Outer", result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("partial struct Inner", result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("partial class GenericOuter<T>", result.GeneratedSource, StringComparison.Ordinal);
        Assert.Contains("partial class GenericOuter_T_", result.GeneratedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Generator_ContextDeclaredInSeveralPartialDeclarations_IsGeneratedOnce()
    {
        // The helpers shared by the contexts use the implicit usings of the project
        const string Source = """
            global using System;
            global using System.Collections.Generic;
            using Meziantou.Framework.Yaml.Serialization;

            namespace Sample;

            public sealed class First { public int Value { get; set; } }
            public sealed class Second { public int Value { get; set; } }

            [YamlSerializable(typeof(First))]
            internal partial class AppContext : YamlSerializerContext { }

            [YamlSerializable(typeof(Second))]
            internal partial class AppContext { }
            """;

        var compilation = CreateCompilation(Source);
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new YamlSerializerContextGenerator().AsSourceGenerator()], parseOptions: (CSharpParseOptions)compilation.SyntaxTrees[0].Options);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);

        Assert.Empty(generatorDiagnostics);
        Assert.DoesNotContain(outputCompilation.GetDiagnostics(), static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        var result = Assert.Single(driver.GetRunResult().Results);
        var context = Assert.Single(result.GeneratedSources, static source => source.HintName.Contains("AppContext", StringComparison.Ordinal));
        Assert.Contains("global::Sample.First", context.SourceText.ToString(), StringComparison.Ordinal);
        Assert.Contains("global::Sample.Second", context.SourceText.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Generator_UnrelatedEdit_KeepsTheGeneratedOutput()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            namespace Sample;

            public sealed class Item { public int Value { get; set; } }

            [YamlSerializable(typeof(Item))]
            internal partial class FirstContext : YamlSerializerContext { }

            public static partial class Outer
            {
                [YamlSerializable(typeof(Item))]
                internal partial class NestedContext : YamlSerializerContext { }
            }

            // Not partial: reported by the analyzer, and not generated
            [YamlSerializable(typeof(Item))]
            internal class InvalidContext : YamlSerializerContext { }

            [YamlSerializable(typeof(Item))]
            internal partial class LastContext : YamlSerializerContext { }
            """;

        var compilation = CreateCompilation(Source);
        var parseOptions = (CSharpParseOptions)compilation.SyntaxTrees[0].Options;
        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            [new YamlSerializerContextGenerator().AsSourceGenerator()],
            parseOptions: parseOptions,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);
        var firstResult = Assert.Single(driver.GetRunResult().Results);
        Assert.Equal(
            ["Sample.FirstContext.g.cs", "Sample.Outer+NestedContext.g.cs", "Sample.LastContext.g.cs", "YamlThrowHelper.g.cs", "YamlMergeKey.g.cs", "YamlMergedMappingKeys.g.cs", "Microsoft.CodeAnalysis.EmbeddedAttribute.cs"],
            firstResult.GeneratedSources.Select(static source => source.HintName));

        driver = driver.RunGenerators(compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public sealed class Other { }", parseOptions)));

        var result = Assert.Single(driver.GetRunResult().Results);
        var outputs = result.TrackedSteps["YamlContextOutputs"].SelectMany(static step => step.Outputs);
        Assert.All(outputs, output => Assert.True(output.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, output.Reason.ToString()));
        var sourceOutputs = result.TrackedOutputSteps.SelectMany(static step => step.Value).SelectMany(static step => step.Outputs);
        Assert.All(sourceOutputs, output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));

        // The driver parses the generated sources again on every run, but the source output step is not run again, so the texts are the same instances
        Assert.HasCount(firstResult.GeneratedSources.Length, result.GeneratedSources);
        for (var i = 0; i < result.GeneratedSources.Length; i++)
        {
            Assert.Same(firstResult.GeneratedSources[i].SourceText, result.GeneratedSources[i].SourceText);
        }
    }

    [Fact]
    public void AnalyzerReportsErrorForUnsupportedExtensionDataMember()
    {
        const string Source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class Model
            {
                [YamlExtensionData]
                public Dictionary<string, int>? Extra { get; set; }
            }

            [YamlSerializable(typeof(Model))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY003")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("Extra", diagnostic.GetMessage());
        Assert.Contains("Dictionary", diagnostic.GetMessage());
    }

    [Fact]
    public void AnalyzerReportsErrorForUnsupportedReadOnlyDictionaryExtensionDataMember()
    {
        const string Source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class Model
            {
                [YamlExtensionData]
                public IReadOnlyDictionary<string, int>? Extra { get; set; }
            }

            [YamlSerializable(typeof(Model))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY003")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("Extra", diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("IDictionary<string, object?>")]
    [InlineData("IReadOnlyDictionary<string, object?>")]
    [InlineData("IReadOnlyDictionary<string, Meziantou.Framework.Yaml.Nodes.YamlNode>")]
    public void AnalyzerAcceptsDictionaryInterfaceExtensionDataMember(string memberType)
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class Model
            {
                [YamlExtensionData]
                public MEMBER_TYPE? Extra { get; set; }
            }

            [YamlSerializable(typeof(Model))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """.Replace("MEMBER_TYPE", memberType, StringComparison.Ordinal);

        var diagnostics = RunAnalyzer(source)
            .Where(static diagnostic => diagnostic.Id == "MFY003")
            .ToArray();

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void AnalyzerReportsErrorForMultipleExtensionDataMembers()
    {
        const string Source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Yaml.Nodes;
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class Model
            {
                [YamlExtensionData]
                public Dictionary<string, object?>? Extra { get; set; }

                [YamlExtensionData]
                public YamlMapping? Nodes { get; set; }
            }

            [YamlSerializable(typeof(Model))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY004")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("Model", diagnostic.GetMessage());
    }

    [Fact]
    public void AnalyzerReportsErrorForInvalidSourceGenerationOption()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            [YamlSerializable(typeof(string))]
            [YamlSourceGenerationOptions(IndentSize = 0)]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY005")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("IndentSize", diagnostic.GetMessage());
    }

    [Fact]
    public void AnalyzerReportsErrorForInvalidConverterType()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class NotAConverter
            {
            }

            [YamlSerializable(typeof(string))]
            [YamlSourceGenerationOptions(Converters = [typeof(NotAConverter)])]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY006")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("NotAConverter", diagnostic.GetMessage());
        Assert.Contains("derive", diagnostic.GetMessage());
    }

    [Fact]
    public void MFY006_IsNotReported_WhenConverterIsPrivateNestedInsideContext()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            [YamlSerializable(typeof(int))]
            [YamlSourceGenerationOptions(Converters = [typeof(TestContext.NestedConverter)])]
            internal partial class TestContext : YamlSerializerContext
            {
                private sealed class NestedConverter : YamlConverter<int>
                {
                    public override int Read(YamlReader reader)
                    {
                        reader.Skip();
                        return 123;
                    }

                    public override void Write(YamlWriter writer, int value)
                        => writer.WriteScalar("123");
                }
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY006")
            .ToArray();

        Assert.Empty(diagnostics);

        var result = RunGenerator(Source);
        Assert.Contains("NestedConverter", result.GeneratedSource);
    }

    [Fact]
    public void MFY006_IsNotReported_WhenConverterConstructorIsProtectedInternal()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public class ProtectedInternalCtorConverter : YamlConverter<int>
            {
                protected internal ProtectedInternalCtorConverter()
                {
                }

                public override int Read(YamlReader reader)
                {
                    reader.Skip();
                    return 123;
                }

                public override void Write(YamlWriter writer, int value)
                    => writer.WriteScalar("123");
            }

            [YamlSerializable(typeof(int))]
            [YamlSourceGenerationOptions(Converters = [typeof(ProtectedInternalCtorConverter)])]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY006")
            .ToArray();

        Assert.Empty(diagnostics);
    }

    [Fact]
    public void MFY006_StillFires_WhenNestedConverterConstructorIsPrivate()
    {
        // A private constructor of a nested type is not reachable from the enclosing type.
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            [YamlSerializable(typeof(int))]
            [YamlSourceGenerationOptions(Converters = [typeof(TestContext.NestedConverter)])]
            internal partial class TestContext : YamlSerializerContext
            {
                private sealed class NestedConverter : YamlConverter<int>
                {
                    private NestedConverter()
                    {
                    }

                    public override int Read(YamlReader reader)
                    {
                        reader.Skip();
                        return 123;
                    }

                    public override void Write(YamlWriter writer, int value)
                        => writer.WriteScalar("123");
                }
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY006")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("parameterless constructor", diagnostic.GetMessage());
    }

    [Fact]
    public void MFY006_StillFires_WhenConverterConstructorIsNotAccessibleFromContext()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class PrivateCtorConverter : YamlConverter<int>
            {
                private PrivateCtorConverter()
                {
                }

                public override int Read(YamlReader reader)
                {
                    reader.Skip();
                    return 123;
                }

                public override void Write(YamlWriter writer, int value)
                    => writer.WriteScalar("123");
            }

            [YamlSerializable(typeof(int))]
            [YamlSourceGenerationOptions(Converters = [typeof(PrivateCtorConverter)])]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY006")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("PrivateCtorConverter", diagnostic.GetMessage());
        Assert.Contains("parameterless constructor", diagnostic.GetMessage());
    }

    [Fact]
    public void MFY006_IsReported_WhenOpenGenericConverterArityDoesNotMatch()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            [YamlConverter(typeof(BoxConverter<,>))]
            public sealed class Box<T>
            {
                public T? Value { get; set; }
            }

            public sealed class BoxConverter<TFirst, TSecond> : YamlConverter<Box<TFirst>>
            {
                public override Box<TFirst>? Read(YamlReader reader) => null;

                public override void Write(YamlWriter writer, Box<TFirst> value) => writer.WriteNullValue();
            }

            [YamlSerializable(typeof(Box<int>))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY006")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("open generic converter type", diagnostic.GetMessage());
    }

    [Fact]
    public void MFY006_IsReported_WhenOpenGenericConverterIsUsedOnNonGenericType()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class Box<T>
            {
                public T? Value { get; set; }
            }

            public sealed class BoxConverter<T> : YamlConverter<Box<T>>
            {
                public override Box<T>? Read(YamlReader reader) => null;

                public override void Write(YamlWriter writer, Box<T> value) => writer.WriteNullValue();
            }

            public sealed class Model
            {
                [YamlConverter(typeof(BoxConverter<>))]
                public string? Value { get; set; }
            }

            [YamlSerializable(typeof(Model))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY006")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("open generic converter type", diagnostic.GetMessage());
    }

    [Fact]
    public void OpenGenericConverterIsClosedOverTheTargetTypeArguments()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            [YamlConverter(typeof(BoxConverter<>))]
            public sealed class Box<T>
            {
                public T? Value { get; set; }
            }

            public sealed class BoxConverter<T> : YamlConverter<Box<T>>
            {
                public override Box<T>? Read(YamlReader reader) => null;

                public override void Write(YamlWriter writer, Box<T> value) => writer.WriteNullValue();
            }

            [YamlSerializable(typeof(Box<int>))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var result = RunGenerator(Source);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Contains("new global::BoxConverter<int>()", result.GeneratedSource);
    }

    [Fact]
    public void MFY022_IsReported_WhenOpenGenericDerivedTypeCannotBeResolved()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            [YamlPolymorphic]
            [YamlDerivedType(typeof(Derived<,>), "derived")]
            public abstract class Base<T>
            {
                public T? Value { get; set; }
            }

            public sealed class Derived<TFirst, TSecond> : Base<TFirst>
            {
            }

            [YamlSerializable(typeof(Base<int>))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY022")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("cannot be resolved", diagnostic.GetMessage());
    }

    [Fact]
    public void MFY022_IsNotReported_WhenOpenGenericDerivedTypeIsResolved()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            [YamlPolymorphic]
            [YamlDerivedType(typeof(Derived<>), "derived")]
            public abstract class Base<T>
            {
                public T? Value { get; set; }
            }

            public sealed class Derived<T> : Base<T>
            {
            }

            [YamlSerializable(typeof(Base<int>))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY022")
            .ToArray();

        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("Choice")]
    [InlineData("Choice?")]
    [InlineData("Choice[]")]
    [InlineData("System.Collections.Generic.List<Choice>")]
    [InlineData("System.Collections.Generic.Dictionary<Choice, int>")]
    [InlineData("System.Collections.Generic.Dictionary<string, Choice>")]
    [InlineData("Model<Choice>")]
    [InlineData("Model<System.Collections.Generic.Queue<Choice?>>")]
    public void MFY027_IsReported_WhenEnumNamesConflict(string type)
    {
        foreach (var members in new[] { "[YamlEnumMemberName(\"foo\")] First, [YamlEnumMemberName(\"FOO\")] Second", "[YamlEnumMemberName(\"second\")] First, Second" })
        {
            var diagnostic = Assert.Single(RunAnalyzer(CreateSource(members)), static diagnostic => diagnostic.Id == "MFY027");
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Contains("Choice", diagnostic.GetMessage());
        }

        Assert.DoesNotContain(RunAnalyzer(CreateSource("[YamlEnumMemberName(\"Second\")] First, [YamlEnumMemberName(\"First\")] Second, [YamlEnumMemberName(\"first\")] Alias = Second")), static diagnostic => diagnostic.Id == "MFY027");

        string CreateSource(string members) => $$"""
            using Meziantou.Framework.Yaml.Serialization;

            public enum Choice
            {
                {{members}}
            }

            public sealed class Model<T>
            {
                public T? Value { get; set; }
            }

            [YamlSerializable(typeof({{type}}))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;
    }

    [Theory]
    [InlineData("[YamlDerivedType(typeof(Dog), \"one\")] [YamlDerivedType(typeof(Dog), \"two\")]", "the derived type 'Dog' is registered more than once")]
    [InlineData("[YamlDerivedType(typeof(Dog), \"pet\")] [YamlDerivedType(typeof(Cat), \"pet\")]", "the discriminator 'pet' is registered for both 'Dog' and 'Cat'")]
    [InlineData("[YamlDerivedType(typeof(Dog), Tag = \"!pet\")] [YamlDerivedType(typeof(Cat), Tag = \"!pet\")]", "the tag '!pet' is registered for both 'Dog' and 'Cat'")]
    [InlineData("[YamlDerivedType(typeof(Dog))] [YamlDerivedType(typeof(Cat))]", "both 'Dog' and 'Cat' are registered as the default derived type")]
    public void MFY026_IsReported_WhenDerivedTypeRegistrationsConflict(string attributes, string expectedMessage)
    {
        var source = $$"""
            using Meziantou.Framework.Yaml.Serialization;

            [YamlPolymorphic]
            {{attributes}}
            public abstract class Animal
            {
            }

            public sealed class Dog : Animal
            {
            }

            public sealed class Cat : Animal
            {
            }

            [YamlSerializable(typeof(Animal))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostic = Assert.Single(RunAnalyzer(source), static diagnostic => diagnostic.Id == "MFY026");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains(expectedMessage, diagnostic.GetMessage());

        var result = RunGenerator(source);
        AssertInvalidContext(result.GeneratedSource, "MFY026");
    }

    [Fact]
    public void MFY026_IsReported_WhenAPolymorphicInterfaceRegistersADiscriminatorTwice()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            [YamlPolymorphic]
            [YamlDerivedType(typeof(Dog), "pet")]
            [YamlDerivedType(typeof(Cat), "pet")]
            public interface IAnimal
            {
            }

            public sealed class Dog : IAnimal
            {
            }

            public sealed class Cat : IAnimal
            {
            }

            [YamlSerializable(typeof(IAnimal))]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostic = Assert.Single(RunAnalyzer(Source), static diagnostic => diagnostic.Id == "MFY026");
        Assert.Contains("the discriminator 'pet'", diagnostic.GetMessage());
    }

    [Fact]
    public void MFY026_IsReported_WhenDerivedTypeMappingsConflict()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            [YamlPolymorphic]
            public abstract class Animal
            {
            }

            public sealed class Dog : Animal
            {
            }

            public sealed class Cat : Animal
            {
            }

            [YamlSerializable(typeof(Animal))]
            [YamlDerivedTypeMapping(typeof(Animal), typeof(Dog), "pet")]
            [YamlDerivedTypeMapping(typeof(Animal), typeof(Cat), "pet")]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        var diagnostic = Assert.Single(RunAnalyzer(Source), static diagnostic => diagnostic.Id == "MFY026");
        Assert.Contains("the discriminator 'pet' is registered for both 'Dog' and 'Cat'", diagnostic.GetMessage());
    }

    [Fact]
    public void MFY026_IsNotReported_WhenADerivedTypeMappingOverlapsAnAttributeRegistration()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            [YamlPolymorphic]
            [YamlDerivedType(typeof(Dog), "pet")]
            public abstract class Animal
            {
            }

            public sealed class Dog : Animal
            {
            }

            public sealed class Cat : Animal
            {
            }

            [YamlSerializable(typeof(Animal))]
            [YamlDerivedTypeMapping(typeof(Animal), typeof(Cat), "pet")]
            [YamlDerivedTypeMapping(typeof(Animal), typeof(Dog), "dog")]
            internal partial class TestContext : YamlSerializerContext
            {
            }
            """;

        Assert.DoesNotContain(RunAnalyzer(Source), static diagnostic => diagnostic.Id == "MFY026");
        Assert.NotEmpty(RunGenerator(Source).GeneratedSource);
    }

    [Fact]
    public void AnalyzerReportsErrorForClosedTypePolymorphismInferenceOnNonClosedType()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            [YamlPolymorphic(InferClosedTypePolymorphism = true)]
            public abstract class Animal
            {
            }

            public sealed class Dog : Animal
            {
            }

            [YamlSerializable(typeof(Animal))]
            internal partial class NonClosedContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY023")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("Animal", diagnostic.GetMessage());
    }

    [Fact]
    public void AnalyzerReportsWarningWhenClosedTypePolymorphismInferenceIsReplacedByExplicitDerivedTypes()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            [YamlPolymorphic(InferClosedTypePolymorphism = true)]
            [YamlDerivedType(typeof(Dog), "dog")]
            public closed class Animal
            {
            }

            public sealed class Dog : Animal
            {
            }

            public sealed class Cat : Animal
            {
            }

            [YamlSerializable(typeof(Animal))]
            internal partial class ExplicitDerivedTypesContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY024")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("Animal", diagnostic.GetMessage());

        var result = RunGenerator(Source);
        Assert.Contains("\"dog\"", result.GeneratedSource);
        AssertGeneratedSourceDoesNotContain(result.GeneratedSource, "\"Cat\"");
    }

    [Fact]
    public void AnalyzerReportsWarningForInferredDerivedTypeLessVisibleThanBaseType()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public closed class Animal
            {
            }

            public sealed class Dog : Animal
            {
            }

            internal sealed class Cat : Animal
            {
            }

            [YamlSourceGenerationOptions(InferClosedTypePolymorphism = true)]
            [YamlSerializable(typeof(Animal))]
            internal partial class LessVisibleDerivedTypeContext : YamlSerializerContext
            {
            }
            """;

        var diagnostics = RunAnalyzer(Source)
            .Where(static diagnostic => diagnostic.Id == "MFY025")
            .ToArray();

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains("Cat", diagnostic.GetMessage());
        Assert.Contains("less visible", diagnostic.GetMessage());

        var result = RunGenerator(Source);
        Assert.Contains("\"Dog\"", result.GeneratedSource);
        AssertGeneratedSourceDoesNotContain(result.GeneratedSource, "\"Cat\"");
    }

    [Fact]
    public void GeneratorInfersDerivedTypesOfClosedHierarchy()
    {
        const string Source = """
            using Meziantou.Framework.Yaml.Serialization;

            public closed class Animal
            {
                public string Name { get; set; } = "";
            }

            public sealed class Dog : Animal
            {
            }

            public sealed class Cat : Animal
            {
            }

            [YamlSourceGenerationOptions(InferClosedTypePolymorphism = true)]
            [YamlSerializable(typeof(Animal))]
            internal partial class InferredClosedContext : YamlSerializerContext
            {
            }
            """;

        var result = RunGenerator(Source);

        Assert.Empty(result.GeneratorDiagnostics);
        Assert.Contains("\"Dog\"", result.GeneratedSource);
        Assert.Contains("\"Cat\"", result.GeneratedSource);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GeneratedUnsafeAccessorsCompileWithAndWithoutUpdatedMemorySafetyRules(bool updatedMemorySafetyRules)
    {
        // The generated code relies on the implicit usings of the SDK
        const string Source = """
            global using System;
            global using System.Collections.Generic;
            global using System.IO;
            global using System.Linq;
            global using System.Threading;
            global using System.Threading.Tasks;
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class RestrictedConfig
            {
                [YamlConstructor]
                private RestrictedConfig(int retries) => Retries = retries;

                [YamlInclude]
                private string _name = string.Empty;

                public int Retries { get; }

                public string GetName() => _name;
            }

            public sealed class GenericConfig<T>
                where T : notnull
            {
                [YamlInclude]
                private string _name = string.Empty;

                public string GetName() => _name;
            }

            [YamlSerializable(typeof(RestrictedConfig))]
            [YamlSerializable(typeof(GenericConfig<int>))]
            internal partial class RestrictedContext : YamlSerializerContext
            {
            }
            """;

        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        if (updatedMemorySafetyRules)
        {
            parseOptions = parseOptions.WithFeatures([new("updated-memory-safety-rules", "true")]);
        }

        var result = RunGenerator(Source, parseOptions);

        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains("private static" + (updatedMemorySafetyRules ? " safe" : "") + " extern ", result.GeneratedSource);
        Assert.Contains("public static" + (updatedMemorySafetyRules ? " safe" : "") + " extern ", result.GeneratedSource);
    }

    [Fact]
    public void UnsupportedTypes_AreReportedInsteadOfGeneratingCode()
    {
        const string Source = """
            #nullable enable

            using System;
            using System.Collections;
            using System.Collections.Generic;
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class Item
            {
                public int Value { get; set; }
            }

            public readonly struct Numbers : IEnumerable
            {
                public int Count => 0;

                public IEnumerator GetEnumerator() => throw null!;
            }

            [Microsoft.FSharp.Core.CompilationMapping(Microsoft.FSharp.Core.SourceConstructFlags.SumType)]
            public sealed class Union
            {
                public int Tag => 0;
            }

            public sealed class Model
            {
                public ArrayList? List { get; set; }

                public Type? Type { get; set; }

                public Func<int>? Callback { get; set; }

                public Dictionary<Item, int>? ItemKeys { get; set; }

                public List<BitArray>? Tables { get; set; }

                public Range Range { get; set; }

                public Index? Index { get; set; }
            }

            [YamlSerializable(typeof(Model))]
            [YamlSerializable(typeof(Hashtable))]
            [YamlSerializable(typeof(IAsyncEnumerable<int>))]
            [YamlSerializable(typeof(Dictionary<Item, int>))]
            [YamlSerializable(typeof(List<List<ArrayList>>))]
            [YamlSerializable(typeof(Numbers))]
            [YamlSerializable(typeof(Union))]
            internal partial class UnsupportedTypesContext : YamlSerializerContext
            {
            }

            namespace Microsoft.FSharp.Core
            {
                public enum SourceConstructFlags
                {
                    SumType = 1,
                }

                public sealed class CompilationMappingAttribute(SourceConstructFlags flags) : Attribute
                {
                    public SourceConstructFlags Flags => flags;
                }
            }
            """;

        var diagnostics = RunAnalyzer(Source);
        var members = diagnostics.Where(static diagnostic => diagnostic.Id == "MFY002").Select(static diagnostic => diagnostic.GetMessage()).ToArray();
        var types = diagnostics.Where(static diagnostic => diagnostic.Id == "MFY007").Select(static diagnostic => diagnostic.GetMessage()).ToArray();

        Assert.HasCount(7, members);
        Assert.Contains(members, static message => message.Contains("'Range'", StringComparison.Ordinal));
        Assert.Contains(members, static message => message.Contains("'Index'", StringComparison.Ordinal));
        Assert.Contains(members, static message => message.Contains("'List'", StringComparison.Ordinal));
        Assert.Contains(members, static message => message.Contains("'Type'", StringComparison.Ordinal));
        Assert.Contains(members, static message => message.Contains("'Callback'", StringComparison.Ordinal));
        Assert.Contains(members, static message => message.Contains("'ItemKeys'", StringComparison.Ordinal));
        Assert.Contains(members, static message => message.Contains("'Tables'", StringComparison.Ordinal));
        Assert.HasCount(6, types);
        Assert.Contains(types, static message => message.Contains("Union' is not supported: a discriminated union of F#", StringComparison.Ordinal));
        Assert.Contains(types, static message => message.Contains("Numbers' is not supported: it is enumerable", StringComparison.Ordinal));
        Assert.Contains(types, static message => message.Contains("Hashtable' is not supported", StringComparison.Ordinal));
        Assert.Contains(types, static message => message.Contains("asynchronous sequences", StringComparison.Ordinal));
        Assert.Contains(types, static message => message.Contains("dictionary key type 'global::Item'", StringComparison.Ordinal));
        Assert.Contains(types, static message => message.Contains("element type 'global::System.Collections.ArrayList'", StringComparison.Ordinal));
        Assert.All(diagnostics.Where(static diagnostic => diagnostic.Id is "MFY002" or "MFY007"), static diagnostic => Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));

        var result = RunGenerator(Source);
        AssertInvalidContext(result.GeneratedSource, "MFY007");
    }

    [Fact]
    public void ObjectRootAndObjectKeys_GenerateCompilingCode()
    {
        // The generated code relies on the implicit usings of the SDK
        const string Source = """
            #nullable enable

            global using System;
            global using System.Collections.Generic;
            global using System.IO;
            global using System.Linq;
            global using System.Threading;
            global using System.Threading.Tasks;
            using Meziantou.Framework.Yaml;
            using Meziantou.Framework.Yaml.Serialization;

            public sealed class Model
            {
                public Dictionary<object, object?>? Values { get; set; }
            }

            [YamlSerializable(typeof(object))]
            [YamlSerializable(typeof(Model))]
            [YamlSerializable(typeof(Dictionary<object, object>))]
            internal partial class ObjectContext : YamlSerializerContext
            {
                public static YamlTypeInfo UntypedTypeInfo => Default.Object;
            }
            """;

        var result = RunGenerator(Source);

        Assert.Empty(RunAnalyzer(Source));
        Assert.DoesNotContain(result.Diagnostics, static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.Contains("writer.WriteDictionaryKey(pair.Key);", result.GeneratedSource);
    }

    private static void AssertInvalidContext(string generatedSource, string diagnosticId)
    {
        Assert.Contains("throw new global::System.InvalidOperationException", generatedSource);
        Assert.Contains(diagnosticId, generatedSource);
        Assert.DoesNotContain("WriteValue0", generatedSource);
    }

    private static Diagnostic[] RunAnalyzer([StringSyntax("c#-test")] string source)
    {
        var compilation = CreateCompilation(source);
        var analyzers = ImmutableArray.Create<DiagnosticAnalyzer>(new YamlSerializerContextAnalyzer());
        var analyzerOptions = new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty);
        var compilationWithAnalyzers = compilation.WithAnalyzers(
            analyzers,
            new CompilationWithAnalyzersOptions(
                analyzerOptions,
                onAnalyzerException: null,
                concurrentAnalysis: true,
                logAnalyzerExecutionTime: false,
                reportSuppressedDiagnostics: false));

        return compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult().ToArray();
    }

    private static (Compilation OutputCompilation, Diagnostic[] GeneratorDiagnostics, Diagnostic[] Diagnostics, string GeneratedSource) RunGenerator([StringSyntax("c#-test")]string source, params MetadataReference[] additionalReferences)
        => RunGenerator(source, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview), additionalReferences);

    private static (Compilation OutputCompilation, Diagnostic[] GeneratorDiagnostics, Diagnostic[] Diagnostics, string GeneratedSource) RunGenerator([StringSyntax("c#-test")] string source, CSharpParseOptions parseOptions, params MetadataReference[] additionalReferences)
    {
        var compilation = CreateCompilation(source, additionalReferences, parseOptions);

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: new[] { new YamlSerializerContextGenerator().AsSourceGenerator() },
            parseOptions: parseOptions);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);

        var generatedSource = string.Join(
            Environment.NewLine,
            driver.GetRunResult().Results
                .SelectMany(result => result.GeneratedSources)
                .Select(generatedSourceResult => generatedSourceResult.SourceText.ToString()));

        return (outputCompilation, generatorDiagnostics.ToArray(), generatorDiagnostics.Concat(outputCompilation.GetDiagnostics()).ToArray(), generatedSource);
    }

    private static CSharpCompilation CreateCompilation([StringSyntax("c#-test")] string source, MetadataReference[]? additionalReferences = null, CSharpParseOptions? parseOptions = null)
    {
        parseOptions ??= CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions);

        return CSharpCompilation.Create(
            assemblyName: "GeneratorWarningTests",
            syntaxTrees: new[] { syntaxTree },
            references: GetMetadataReferences(additionalReferences ?? []),
            options: new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable)
                .WithSpecificDiagnosticOptions(NullableWarningsAsErrors));
    }

    // Roslyn reuses the metadata and the assembly symbols only when the compilations share the same reference instances
    private static readonly Lazy<MetadataReference[]> DefaultMetadataReferences = new(() =>
    {
        var platformAssemblies = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

        return platformAssemblies
            .Concat(
            [
                typeof(object).Assembly.Location,
                typeof(YamlSerializerContext).Assembly.Location,
                typeof(YamlSerializerContextGenerator).Assembly.Location,
            ])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToArray();
    });

    private static MetadataReference[] GetMetadataReferences(params MetadataReference[] additionalReferences)
        => [.. DefaultMetadataReferences.Value, .. additionalReferences];

    private static string GenerateSourceFor([StringSyntax("c#-test")] string source, string hintName)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions);

        var compilation = CSharpCompilation.Create(
            assemblyName: "YamlGeneratedSourceProbe",
            syntaxTrees: [syntaxTree],
            references: GetMetadataReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        GeneratorDriver driver = CSharpGeneratorDriver.Create(
            generators: new[] { new YamlSerializerContextGenerator().AsSourceGenerator() },
            parseOptions: parseOptions);

        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);

        var errors = generatorDiagnostics
            .Concat(outputCompilation.GetDiagnostics())
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error && !diagnostic.Location.SourceTree?.FilePath.EndsWith(".g.cs", StringComparison.Ordinal) == true)
            .ToArray();
        if (errors.Length != 0)
        {
            Assert.Fail(string.Join(Environment.NewLine, errors.Select(static diagnostic => diagnostic.ToString())));
        }

        var generatedSourceResult = driver.GetRunResult()
            .Results
            .SelectMany(static result => result.GeneratedSources)
            .SingleOrDefault(s => string.Equals(s.HintName, hintName, StringComparison.Ordinal));

        Assert.NotNull(generatedSourceResult.SourceText);
        return generatedSourceResult.SourceText.ToString();
    }

    private static void AssertGeneratedSourceDoesNotContain(string generatedSource, string text)
        => Assert.DoesNotContain(text, generatedSource);

    [Fact]
    public void GeneratedSource_ResolvesAttributeDrivenBranchesAtBuildTime()
    {
        const string Source = """
            #nullable enable

            using System.Collections.Generic;
            using Meziantou.Framework.Yaml;
            using Meziantou.Framework.Yaml.Nodes;
            using Meziantou.Framework.Yaml.Serialization;

            namespace Meziantou.Framework.Yaml.GeneratedSourceProbe;

            [YamlPolymorphic]
            [YamlDerivedType(typeof(StaticAttributeDerived), "derived", Tag = "!derived")]
            internal class StaticAttributeBase
            {
                [YamlIgnore(Condition = YamlIgnoreCondition.Never)]
                public StaticAttributeChild? Child { get; } = new();

                [YamlIgnore(Condition = YamlIgnoreCondition.WhenWritingDefault)]
                public int DefaultValue { get; set; }

                public string? Optional { get; set; }

                public Dictionary<string, int>? Map { get; set; }

                [YamlIgnore(Condition = YamlIgnoreCondition.WhenWriting)]
                public int WriteOnly { get; set; }
            }

            internal sealed class StaticAttributeDerived : StaticAttributeBase
            {
                [YamlIgnore(Condition = YamlIgnoreCondition.Never)]
                public int Extra { get; set; }
            }

            internal sealed class StaticAttributeChild
            {
                [YamlIgnore(Condition = YamlIgnoreCondition.Never)]
                public int Value { get; set; }

                public int Field;

                public readonly int ReadOnlyField;
            }

            internal sealed class StaticDictionaryMember
            {
                public Dictionary<string, int>? Values { get; set; }
            }

            internal sealed class StaticExtensionDictionary
            {
                [YamlExtensionData]
                public Dictionary<string, object>? Extra { get; set; }
            }

            internal sealed class StaticExtensionMapping
            {
                [YamlExtensionData]
                public YamlMapping? Extra { get; set; }
            }

            [YamlSourceGenerationOptions(
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = YamlIgnoreCondition.WhenWritingNull,
                IncludeFields = true,
                IgnoreReadOnlyFields = false,
                IgnoreReadOnlyProperties = false,
                MappingOrder = YamlMappingOrderPolicy.Sorted,
                Schema = YamlSchemaKind.Core,
                UnmappedMemberHandling = YamlUnmappedMemberHandling.Disallow,
                PreferredObjectCreationHandling = YamlObjectCreationHandling.Populate,
                DuplicateKeyHandling = YamlDuplicateKeyHandling.LastWins,
                ReferenceHandling = YamlReferenceHandling.None,
                DiscriminatorStyle = YamlTypeDiscriminatorStyle.Tag,
                TypeDiscriminatorPropertyName = "$kind",
                UnknownDerivedTypeHandling = YamlUnknownDerivedTypeHandling.FallBackToBase)]
            [YamlSerializable(typeof(StaticAttributeBase))]
            [YamlSerializable(typeof(StaticAttributeChild))]
            [YamlSerializable(typeof(StaticDictionaryMember))]
            [YamlSerializable(typeof(StaticExtensionDictionary))]
            [YamlSerializable(typeof(StaticExtensionMapping))]
            [YamlSerializable(typeof(Dictionary<string, int>))]
            internal partial class StaticAttributeContext : YamlSerializerContext
            {
            }
            """;

        var generatedSource = GenerateSourceFor(Source, "Meziantou.Framework.Yaml.GeneratedSourceProbe.StaticAttributeContext.g.cs");

        AssertGeneratedSourceDoesNotContain(generatedSource, "__ignoreCondition");
        AssertGeneratedSourceDoesNotContain(generatedSource, "options.DefaultIgnoreCondition");
        AssertGeneratedSourceDoesNotContain(generatedSource, "var discriminatorStyle =");
        AssertGeneratedSourceDoesNotContain(generatedSource, "if (discriminatorStyle");
        AssertGeneratedSourceDoesNotContain(generatedSource, "unknownDerivedTypeHandling");
        AssertGeneratedSourceDoesNotContain(generatedSource, "options.PolymorphismOptions");
        AssertGeneratedSourceDoesNotContain(generatedSource, "options.PropertyNameCaseInsensitive");
        AssertGeneratedSourceDoesNotContain(generatedSource, "options.Schema is");
        AssertGeneratedSourceDoesNotContain(generatedSource, "options.MappingOrder");
        AssertGeneratedSourceDoesNotContain(generatedSource, "options.UnmappedMemberHandling");
        AssertGeneratedSourceDoesNotContain(generatedSource, "options.PreferredObjectCreationHandling");
        AssertGeneratedSourceDoesNotContain(generatedSource, "options.DuplicateKeyHandling");
        AssertGeneratedSourceDoesNotContain(generatedSource, "if (options.");
        AssertGeneratedSourceDoesNotContain(generatedSource, "switch (options.");
        AssertGeneratedSourceDoesNotContain(generatedSource, "extensionData is not global::Meziantou.Framework.Yaml.Nodes.YamlMapping");
        AssertGeneratedSourceDoesNotContain(generatedSource, "writer.Options");
        AssertGeneratedSourceDoesNotContain(generatedSource, "options.IncludeFields");
        AssertGeneratedSourceDoesNotContain(generatedSource, "options.IgnoreReadOnlyFields");
        AssertGeneratedSourceDoesNotContain(generatedSource, "options.IgnoreReadOnlyProperties");
        AssertGeneratedSourceDoesNotContain(generatedSource, "reader.Options");
        AssertGeneratedSourceDoesNotContain(generatedSource, "hasCustomConverters");
        AssertGeneratedSourceDoesNotContain(generatedSource, "TryGetCustomConverter");
    }
}
