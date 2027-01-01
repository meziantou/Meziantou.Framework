using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Meziantou.Framework.Toml.Serialization;
using Meziantou.Framework.Toml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.Toml.Tests;

public sealed class SourceGenerationDiagnosticsTests
{
    [Fact]
    public void Generator_ResolvesKnownOptionBranchesAtBuildTime()
    {
        var source = """
            #nullable enable
            using System.Collections.Generic;
            using Meziantou.Framework.Toml;
            using Meziantou.Framework.Toml.Serialization;

            [TomlSourceGenerationOptions(
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = TomlIgnoreCondition.Never,
                DuplicateKeyHandling = TomlDuplicateKeyHandling.LastWins,
                MappingOrder = TomlMappingOrderPolicy.Alphabetical,
                DictionaryKeyPolicy = TomlKnownNamingPolicy.CamelCase,
                PreferredObjectCreationHandling = TomlObjectCreationHandling.Populate)]
            [TomlSerializable(typeof(Person))]
            [TomlSerializable(typeof(CtorPerson))]
            internal partial class Ctx : TomlSerializerContext { }

            public sealed class Person
            {
                public string? Name { get; set; }
                public int Age { get; set; }
                public Child Child { get; } = new();
                [TomlExtensionData]
                public Dictionary<string, string>? Extra { get; set; }
            }

            public sealed class CtorPerson
            {
                [TomlConstructor]
                public CtorPerson(string? name, int age)
                {
                    Name = name;
                    Age = age;
                }

                public string? Name { get; }
                public int Age { get; }
            }

            public sealed class Child
            {
                public string? Value { get; set; }
            }
            """;

        var generatedSource = RunGeneratorTest(source).GeneratedSources.Single();

        AssertNoDynamicKnownOptionBranches(generatedSource);
    }

    [Fact]
    public void Generator_ResolvesDefaultOptionBranchesAtBuildTime()
    {
        var source = """
            #nullable enable
            using System.Collections.Generic;
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(Person))]
            [TomlSerializable(typeof(CtorPerson))]
            internal partial class Ctx : TomlSerializerContext { }

            public sealed class Person
            {
                public string? Name { get; set; }
                public int Age { get; set; }
                public Child Child { get; } = new();
                [TomlExtensionData]
                public Dictionary<string, string>? Extra { get; set; }
            }

            public sealed class CtorPerson
            {
                [TomlConstructor]
                public CtorPerson(string? name, int age)
                {
                    Name = name;
                    Age = age;
                }

                public string? Name { get; }
                public int Age { get; }
            }

            public sealed class Child
            {
                public string? Value { get; set; }
            }
            """;

        var generatedSource = RunGeneratorTest(source).GeneratedSources.Single();

        AssertNoDynamicKnownOptionBranches(generatedSource);
    }

    private static void AssertNoDynamicKnownOptionBranches(string generatedSource)
    {
        Assert.DoesNotContain("Options.PropertyNameCaseInsensitive", generatedSource);
        Assert.DoesNotContain("Options.DefaultIgnoreCondition", generatedSource);
        Assert.DoesNotContain("Options.DuplicateKeyHandling", generatedSource);
        Assert.DoesNotContain("Options.MappingOrder", generatedSource);
        Assert.DoesNotContain("Options.DictionaryKeyPolicy", generatedSource);
        Assert.DoesNotContain("Options.PreferredObjectCreationHandling", generatedSource);
        Assert.DoesNotContain("if (Options.", generatedSource);
        Assert.DoesNotContain("switch (Options.", generatedSource);
    }

    [Theory]
    [InlineData("PropertyNamingPolicy = (TomlKnownNamingPolicy)99", true)]
    [InlineData("DictionaryKeyPolicy = (TomlKnownNamingPolicy)99", true)]
    [InlineData("PropertyNamingPolicy = TomlKnownNamingPolicy.Unspecified", false)]
    [InlineData("RootValueKeyName = \"\\uD800\"", true)]
    [InlineData("RootValueKeyName = \"\"", true)]
    [InlineData("RootValueKeyName = \" \"", false)]
    public void Generator_ValidatesOptionsLikeTheRuntime(string option, bool isError)
    {
        var diagnostics = RunGenerator($$"""
            #nullable enable
            using Meziantou.Framework.Toml;
            using Meziantou.Framework.Toml.Serialization;

            [TomlSourceGenerationOptions({{option}})]
            [TomlSerializable(typeof(Person))]
            internal partial class Ctx : TomlSerializerContext { }

            public sealed class Person { public string Name { get; set; } = ""; }
            """);

        Assert.Equal(isError, diagnostics.Any(d => d.Id == "MFTOML005"));
    }

    [Fact]
    public void Generator_ReportsInvalidIndentSize()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            [TomlSourceGenerationOptions(IndentSize = 0)]
            [TomlSerializable(typeof(Person))]
            internal partial class Ctx : TomlSerializerContext { }

            public sealed class Person { public string Name { get; set; } = ""; }
            """;

        var diagnostics = RunGenerator(source);
        Assert.True(diagnostics.Any(d => d.Id == "MFTOML005"));
    }

    [Theory]
    [InlineData("Always")]
    [InlineData("WhenWriting")]
    [InlineData("WhenReading")]
    public void Generator_ReportsUnsupportedDefaultIgnoreCondition(string condition)
    {
        var source = """
            using Meziantou.Framework.Toml;
            using Meziantou.Framework.Toml.Serialization;

            [TomlSourceGenerationOptions(DefaultIgnoreCondition = TomlIgnoreCondition.CONDITION)]
            [TomlSerializable(typeof(Person))]
            internal partial class Ctx : TomlSerializerContext { }

            public sealed class Person { public string Name { get; set; } = ""; }
            """.Replace("CONDITION", condition, StringComparison.Ordinal);

        var diagnostics = RunGenerator(source);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "MFTOML005");
        Assert.Contains("DefaultIgnoreCondition", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("items", true)]
    [InlineData("Items", false)]
    [InlineData("ITEMS", false)]
    public void Generator_ReportsPopulateOnGetOnlyMemberThatIsNotBoundToTheConstructor(string parameterName, bool isReported)
    {
        var source = """
            #nullable enable
            using System.Collections.Generic;
            using Meziantou.Framework.Toml;
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(Model))]
            internal partial class Ctx : TomlSerializerContext { }

            public sealed class Model
            {
                public Model(List<int> PARAMETER) { }

                [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
                public List<int> Items { get; } = [];

                public List<int> items { get; } = [];
            }
            """.Replace("PARAMETER", parameterName, StringComparison.Ordinal);

        var diagnostics = RunGenerator(source);
        Assert.Equal(isReported, diagnostics.Any(d => d.GetMessage(CultureInfo.InvariantCulture).Contains("cannot be used on a get-only member", StringComparison.Ordinal)));
    }

    [Fact]
    public void Generator_ReportsInvalidEnumOption()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml;
            using Meziantou.Framework.Toml.Serialization;

            [TomlSourceGenerationOptions(NewLine = (TomlNewLineKind)42)]
            [TomlSerializable(typeof(Person))]
            internal partial class Ctx : TomlSerializerContext { }

            public sealed class Person { public string Name { get; set; } = ""; }
            """;

        var diagnostics = RunGenerator(source);
        Assert.True(diagnostics.Any(d => d.Id == "MFTOML005"));
    }

    [Fact]
    public void Generator_ReportsInvalidMaxDepth()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            [TomlSourceGenerationOptions(MaxDepth = -1)]
            [TomlSerializable(typeof(Person))]
            internal partial class Ctx : TomlSerializerContext { }

            public sealed class Person { public string Name { get; set; } = ""; }
            """;

        var diagnostics = RunGenerator(source);
        Assert.True(diagnostics.Any(d => d.Id == "MFTOML005"));
    }

    // Like the reflection resolver, which rejects the whole type, a TomlConverter<T> must convert the type of its member
    [Fact]
    public void Generator_ReportsAConverterOfAnotherType()
    {
        var source = """
            #nullable enable
            using System.Collections.Generic;
            using Meziantou.Framework.Toml.Serialization;

            public sealed class Int32Converter : TomlConverter<int>
            {
                public override int Read(TomlReader reader) => 0;
                public override void Write(TomlWriter writer, int value) { }
            }

            public sealed class Model
            {
                [TomlConverter(typeof(Int32Converter))]
                public List<int>? Values { get; set; }

                [TomlConverter(typeof(Int32Converter))]
                public int? Nullable { get; set; }

                [TomlConverter(typeof(Int32Converter))]
                public int Value { get; set; }
            }

            [TomlSerializable(typeof(Model))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var diagnostics = RunGenerator(source);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "MFTOML002");
        Assert.Contains("not 'System.Collections.Generic.List<int>?'", diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public void Generator_ReportsInvalidConverterType()
    {
        var source = """
            #nullable enable
            using System;
            using Meziantou.Framework.Toml.Serialization;

            public sealed class NotAConverter { public NotAConverter() { } }

            [TomlSourceGenerationOptions(Converters = new [] { typeof(NotAConverter) })]
            [TomlSerializable(typeof(Person))]
            internal partial class Ctx : TomlSerializerContext { }

            public sealed class Person { public string Name { get; set; } = ""; }
            """;

        var diagnostics = RunGenerator(source);
        Assert.True(diagnostics.Any(d => d.Id == "MFTOML002"));
    }

    [Fact]
    public void Generator_WarnsForOptionsConverterFactory()
    {
        var source = """
            #nullable enable
            using System;
            using Meziantou.Framework.Toml;
            using Meziantou.Framework.Toml.Serialization;

            public sealed class Factory : TomlConverterFactory
            {
                public override bool CanConvert(Type typeToConvert) => false;
                public override TomlConverter CreateConverter(Type typeToConvert, TomlSerializerOptions options) => throw new NotSupportedException();
            }

            [TomlSourceGenerationOptions(Converters = new [] { typeof(Factory) })]
            [TomlSerializable(typeof(Person))]
            internal partial class Ctx : TomlSerializerContext { }

            public sealed class Person { public string Name { get; set; } = ""; }
            """;

        var diagnostics = RunGenerator(source);
        Assert.Single(diagnostics, d => d.Id == "MFTOML012" && d.Severity == DiagnosticSeverity.Warning);
    }

    [Theory]
    [InlineData("[TomlConverter(typeof(NotAConverter))]")]
    [InlineData("[TomlConverter(typeof(Holder.PrivateConverter))]")]
    public void Generator_ReportsInvalidMemberConverter(string attribute)
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            public sealed class NotAConverter { }

            public sealed class Holder
            {
                private sealed class PrivateConverter : TomlConverter<string>
                {
                    public override string? Read(TomlReader reader) => reader.GetString();
                    public override void Write(TomlWriter writer, string value) => writer.WriteStringValue(value);
                }

                public static string Name => nameof(PrivateConverter);
            }

            [TomlSerializable(typeof(Person))]
            internal partial class Ctx : TomlSerializerContext { }

            public sealed class Person
            {
                ATTRIBUTE
                public string Name { get; set; } = "";

                public int Age { get; set; }
            }
            """.Replace("ATTRIBUTE", attribute, StringComparison.Ordinal);

        var diagnostics = RunGenerator(source);
        Assert.Contains(diagnostics, d => d.Id == "MFTOML002" && d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Generator_TypesWithTheSameName_Compile()
    {
        var source = """
            #nullable enable
            using System.Collections.Generic;
            using Meziantou.Framework.Toml.Serialization;

            namespace A
            {
                public sealed class Item { public int X { get; set; } }
            }

            namespace B
            {
                public sealed class Item { public string? Y { get; set; } }
            }

            namespace C
            {
                public sealed class Item { public int Z { get; set; } }
                public sealed class Holder { public Item? Value { get; set; } }
            }

            namespace D
            {
                public sealed class Item { public int W { get; set; } }
                public sealed class Holder2 { public Item? Value { get; set; } }
            }

            public sealed class Options { public int Value { get; set; } }
            public sealed class Default { public int Value { get; set; } }
            public sealed class Ctx { public int Value { get; set; } }

            [TomlSerializable(typeof(A.Item))]
            [TomlSerializable(typeof(B.Item))]
            [TomlSerializable(typeof(C.Holder))]
            [TomlSerializable(typeof(D.Holder2))]
            [TomlSerializable(typeof(List<int>[]))]
            [TomlSerializable(typeof(List<int[]>))]
            [TomlSerializable(typeof(Options))]
            [TomlSerializable(typeof(Default))]
            internal partial class Ctx { }

            [TomlSerializable(typeof(A.Item), TypeInfoPropertyName = "FirstItem")]
            [TomlSerializable(typeof(B.Item))]
            internal partial class RenamedCtx : TomlSerializerContext { }

            internal partial class Ctx : TomlSerializerContext { }
            """;

        var result = RunGeneratorTest(source.Replace("public sealed class Ctx { public int Value { get; set; } }", "", StringComparison.Ordinal));

        Assert.Empty(result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
        var generated = string.Join("\n", result.GeneratedSources);
        Assert.Contains("public global::Meziantou.Framework.Toml.TomlTypeInfo<global::A.Item> Item", generated, StringComparison.Ordinal);
        Assert.Contains("public global::Meziantou.Framework.Toml.TomlTypeInfo<global::B.Item> B_Item", generated, StringComparison.Ordinal);
        Assert.Contains("public global::Meziantou.Framework.Toml.TomlTypeInfo<global::A.Item> FirstItem", generated, StringComparison.Ordinal);
        Assert.Contains("public global::Meziantou.Framework.Toml.TomlTypeInfo<global::B.Item> Item", generated, StringComparison.Ordinal);
        Assert.Contains("public global::Meziantou.Framework.Toml.TomlTypeInfo<global::Options> Options2", generated, StringComparison.Ordinal);
        Assert.Contains("public global::Meziantou.Framework.Toml.TomlTypeInfo<global::Default> Default2", generated, StringComparison.Ordinal);
    }

    [Fact]
    public void Generator_ContextsWithTheSameNameInDifferentNamespaces_Compile()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            public sealed class Person { public string? Name { get; set; } }

            namespace A
            {
                [TomlSerializable(typeof(Person))]
                internal partial class Ctx : TomlSerializerContext { }
            }

            namespace B
            {
                [TomlSerializable(typeof(Person))]
                internal partial class Ctx : TomlSerializerContext { }
            }
            """;

        var result = RunGeneratorTest(source);

        Assert.Empty(result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
        Assert.HasCount(2, result.GeneratedSources);
    }

    [Fact]
    public void Generator_NestedContext_Compiles()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            public sealed class Person { public string? Name { get; set; } }

            public static partial class Outer<T>
            {
                internal partial record struct Middle
                {
                    [TomlSerializable(typeof(Person))]
                    internal partial class Ctx : TomlSerializerContext { }
                }
            }
            """;

        var result = RunGeneratorTest(source);

        Assert.Empty(result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    [Fact]
    public void Generator_ContextInNonPartialType_ReportsDiagnostic()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            public sealed class Person { public string? Name { get; set; } }

            public static class Outer
            {
                [TomlSerializable(typeof(Person))]
                internal partial class Ctx : TomlSerializerContext { }
            }
            """;

        var diagnostics = RunGenerator(source);

        Assert.Contains(diagnostics, d => d.Id == "MFTOML001");
    }

    [Fact]
    public void Generator_KeywordNames_Compile()
    {
        var source = """
            #nullable enable
            using System.Collections.Generic;
            using Meziantou.Framework.Toml.Serialization;

            public sealed class @event
            {
                public string? @class { get; set; }

                public int @int { get; set; }

                [TomlInclude]
                public int @namespace;

                [TomlExtensionData]
                public Dictionary<string, object>? @object { get; set; }
            }

            public sealed record @record(string @class, int @base);

            [TomlSerializable(typeof(@event))]
            [TomlSerializable(typeof(@record))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var result = RunGeneratorTest(source);

        Assert.Empty(result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    [Theory]
    [InlineData("public required int Count { get; set; }")]
    [InlineData("public int Count { get; init; }")]
    [InlineData("public int Count { get; set; }")]
    [InlineData("")]
    public void Generator_ExtensionDataWithConstructorOrInitializer_CompilesWithoutWarnings(string member)
    {
        var source = """
            #nullable enable
            using System.Collections.Generic;
            using Meziantou.Framework.Toml.Serialization;

            public sealed class WithInitializer
            {
                MEMBER

                [TomlExtensionData]
                public Dictionary<string, object>? Extra { get; set; }
            }

            public sealed class WithConstructor
            {
                public WithConstructor(string name) => Name = name;

                public string Name { get; }

                [TomlExtensionData]
                public Dictionary<string, object>? Extra { get; set; }
            }

            [TomlSerializable(typeof(WithInitializer))]
            [TomlSerializable(typeof(WithConstructor))]
            internal partial class Ctx : TomlSerializerContext { }
            """.Replace("MEMBER", member, StringComparison.Ordinal);

        var result = RunGeneratorTest(source);

        Assert.Empty(result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    [Fact]
    public void Generator_PropertyNamesWithSpecialCharacters_Compile()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            public sealed class Person
            {
                [TomlRequired, TomlPropertyName("{name}")]
                public string? A { get; set; }

                [TomlRequired, TomlPropertyName("line\nbreak")]
                public string? B { get; set; }

                [TomlRequired, TomlPropertyName("line\u2028separator")]
                public string? C { get; set; }

                [TomlRequired, TomlPropertyName("quote\"back\\slash")]
                public string? D { get; set; }
            }

            public sealed record Ctor([property: TomlPropertyName("{key}")] string Value);

            [TomlSerializable(typeof(Person))]
            [TomlSerializable(typeof(Ctor))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var result = RunGeneratorTest(source);

        Assert.Empty(result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    [Fact]
    public void Generator_TypeWithoutMembers_CompilesWithoutWarnings()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            public sealed class Empty { }

            public sealed class EmptyWithConstructor
            {
                public EmptyWithConstructor(int value) { }
            }

            [TomlSerializable(typeof(Empty))]
            [TomlSerializable(typeof(EmptyWithConstructor))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var result = RunGeneratorTest(source);

        Assert.Empty(result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    [Fact]
    public void Generator_UserTypesNamedLikeFrameworkTypes_Compile()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            namespace App
            {
                public sealed class Type { }
                public sealed class Exception { }
                public sealed class StringComparison { }
                public sealed class TomlException { }
                public sealed class TomlTypeInfo { }
                public sealed class TomlReader { }
                public sealed class TomlWriter { }
                public sealed class TomlSerializerOptions { }
                public sealed class TomlTokenType { }
                public sealed class List<T> { }

                public sealed class Person
                {
                    [TomlRequired]
                    public string? Name { get; set; }

                    public System.Collections.Generic.List<int>? Values { get; set; }

                    [TomlExtensionData]
                    public System.Collections.Generic.Dictionary<string, object>? Extra { get; set; }
                }

                public sealed record Ctor(string Name, int Age);

                [TomlSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
                [TomlSerializable(typeof(Person))]
                [TomlSerializable(typeof(Ctor))]
                internal partial class Ctx : TomlSerializerContext { }
            }
            """;

        var result = RunGeneratorTest(source);

        Assert.Empty(result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    [Fact]
    public void Generator_PrivateAnnotatedConstructor_ReportsDiagnostic()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            public sealed class Person
            {
                [TomlConstructor]
                private Person(string name) => Name = name;

                public Person() { }

                public string? Name { get; set; }
            }

            [TomlSerializable(typeof(Person))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var diagnostics = RunGenerator(source);

        Assert.Contains(diagnostics, d => d.Id == "MFTOML013" && d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("[TomlSerializable(typeof(Person), TypeInfoPropertyName = \"not-valid\")]", "must be a valid C# identifier")]
    [InlineData("[TomlSerializable(typeof(Person), TypeInfoPropertyName = \"class\")]", "must be a valid C# identifier")]
    [InlineData("[TomlSerializable(typeof(Person), TypeInfoPropertyName = \"X1\")][TomlSerializable(typeof(Person), TypeInfoPropertyName = \"Y1\")]", "are both used for 'Person'")]
    [InlineData("[TomlSerializable(typeof(Person), TypeInfoPropertyName = \"Options\")]", "conflicts with a member of the context")]
    [InlineData("[TomlSerializable(typeof(Person), TypeInfoPropertyName = \"Default\")]", "conflicts with a member of the context")]
    [InlineData("[TomlSerializable(typeof(Person), TypeInfoPropertyName = \"Helper\")]", "conflicts with a member of the context")]
    [InlineData("[TomlSerializable(typeof(Person), TypeInfoPropertyName = \"Item\")][TomlSerializable(typeof(Address), TypeInfoPropertyName = \"Item\")]", "is used for both 'Person' and 'Address'")]
    [InlineData("[TomlSerializable(typeof(Person), TypeInfoPropertyName = \"Foo\")][TomlSerializable(typeof(Address), TypeInfoPropertyName = \"_Foo\")]", "generated for another TypeInfoPropertyName")]
    [InlineData("[TomlSerializable(typeof(Person), TypeInfoPropertyName = \"CreateFoo\")][TomlSerializable(typeof(Address), TypeInfoPropertyName = \"Foo\")]", "generated for another TypeInfoPropertyName")]
    public void Generator_ReportsInvalidTypeInfoPropertyName(string attributes, string message)
    {
        var source = $$"""
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            {{attributes}}
            internal partial class Ctx : TomlSerializerContext
            {
                public static void Helper() { }
            }

            public sealed class Person { public string Name { get; set; } = ""; }
            public sealed class Address { public string City { get; set; } = ""; }
            """;

        var diagnostics = RunGenerator(source);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == "MFTOML005");
        Assert.Contains(message, diagnostic.GetMessage(CultureInfo.InvariantCulture));
        Assert.All(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && d.Id != "MFTOML005"), d => Assert.Equal("CS0534", d.Id));
    }

    // A base member accessed through a cast, because a derived member has its name, keeps the nullable type arguments of the
    // base type
    [Fact]
    public void Generator_CastToABaseTypeWithANullableTypeArgument_CompilesWithoutWarnings()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            public class GenBase<T>
            {
                public T? X { get; set; }
            }

            public sealed class GenDerived : GenBase<string?>
            {
                public static new int X { get; set; }
            }

            [TomlSerializable(typeof(GenDerived))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var result = RunGeneratorTest(source);

        Assert.Empty(result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    [Fact]
    public void Generator_ContextAndContainingTypesNamedWithKeywords_Compile()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            namespace Ns.@namespace
            {
                public sealed class Model
                {
                    public int A { get; set; }
                }

                public partial class @event<@int>
                {
                    [TomlSerializable(typeof(Model))]
                    internal sealed partial class @class : TomlSerializerContext { }
                }
            }
            """;

        var result = RunGeneratorTest(source);

        Assert.Empty(result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    [Fact]
    public void Generator_NullableSingleOrArrayCollections_CompileWithoutWarnings()
    {
        var source = """
            #nullable enable
            using System.Collections.Generic;
            using System.Collections.ObjectModel;
            using Meziantou.Framework.Toml.Serialization;

            public sealed class Model
            {
                [TomlSingleOrArray]
                public Collection<int>? Collection { get; set; }

                [TomlSingleOrArray]
                public SortedSet<int>? Set { get; set; }

                [TomlSingleOrArray]
                public List<string?>? List { get; set; }
            }

            [TomlSerializable(typeof(Model))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var result = RunGeneratorTest(source);

        Assert.Empty(result.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
    }

    [Fact]
    public void Generator_PreservesNullableReferenceLocals()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            // The members are read into locals, as the constructor has parameters
            public sealed class InitOptions<T>(T id)
            {
                public T Id { get; } = id;
                public string? NullableMock { get; init; }
                public string NonNullableMock { get; init; } = string.Empty;
            }

            public sealed class CtorOptions
            {
                [TomlConstructor]
                public CtorOptions(string? nullableMock, string nonNullableMock)
                {
                    NullableMock = nullableMock;
                    NonNullableMock = nonNullableMock;
                }

                public string? NullableMock { get; }
                public string NonNullableMock { get; }
            }

            [TomlSerializable(typeof(InitOptions<int>))]
            [TomlSerializable(typeof(CtorOptions))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var result = RunGeneratorTest(source);
        var generatedSource = string.Join(Environment.NewLine, result.GeneratedSources);

        Assert.False(result.Diagnostics.Any(d => d.Id is "CS8600" or "CS8601"));
        Assert.Contains("string? __memberValue1 = default;", generatedSource);
        Assert.Contains("string __memberValue2 = default!;", generatedSource);
        Assert.Contains("string? __arg0 = default;", generatedSource);
        Assert.Contains("string __arg1 = default!;", generatedSource);
    }

    [Fact]
    public void Generator_EmitsGeneratedCodeCoverageExclusionAttributes()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            public sealed class MetadataPayload
            {
                public string Value { get; set; } = string.Empty;
            }

            [TomlSerializable(typeof(MetadataPayload))]
            internal partial class MetadataTomlContext : TomlSerializerContext { }
            """;

        var generatedSource = RunGeneratorTest(source).GeneratedSources.Single();
        var generatedCodeAttribute = "[global::System.CodeDom.Compiler.GeneratedCode(\"Meziantou.Framework.Toml.SourceGenerator\", \"" +
            (typeof(TomlSerializerContextGenerator).Assembly.GetName().Version?.ToString() ?? "0.0.0.0") +
            "\")]";
        const string ExcludeFromCoverageAttribute = "[global::System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]";

        Assert.StartsWith("// <auto-generated/>", generatedSource);
        Assert.Contains(generatedCodeAttribute + Environment.NewLine +
            ExcludeFromCoverageAttribute + Environment.NewLine +
            "partial class MetadataTomlContext", generatedSource);
        Assert.Contains("    " + generatedCodeAttribute + Environment.NewLine +
            "    " + ExcludeFromCoverageAttribute + Environment.NewLine +
            "    private sealed class __TomlTypeInfo_MetadataPayload", generatedSource);
    }

    [Fact]
    public void Generator_DoesNotReferenceInternalRuntimeHelpers_FromConsumerAssembly()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            public sealed class Root
            {
                [TomlPropertyName("child")]
                public Child Child { get; } = new();
            }

            public sealed class Child
            {
                public string Name { get; set; } = "";
            }

            [TomlSourceGenerationOptions(PreferredObjectCreationHandling = TomlObjectCreationHandling.Populate)]
            [TomlSerializable(typeof(Root))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var result = RunGeneratorTest(source);
        var generatedSource = string.Join(Environment.NewLine, result.GeneratedSources);

        Assert.False(result.Diagnostics.Any(d => d.Id == "CS0122"));
        Assert.DoesNotContain("TomlTableHeaderExtensionHelper", generatedSource);
    }

    [Fact]
    public void Generator_DoesNotReferenceInternalSingleOrArrayHelper_FromConsumerAssembly()
    {
        var source = """
            #nullable enable
            using System.Collections.Generic;
            using Meziantou.Framework.Toml.Serialization;

            public sealed class ProviderConfig
            {
                [TomlSingleOrArray]
                public required IReadOnlyList<string> ApiKey { get; init; }
            }

            [TomlSerializable(typeof(ProviderConfig))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var result = RunGeneratorTest(source);
        var generatedSource = string.Join(Environment.NewLine, result.GeneratedSources);

        Assert.False(result.Diagnostics.Any(d => d.Id == "CS0122"));
        Assert.DoesNotContain("TomlSingleOrArrayCollectionHelper", generatedSource);
    }

    [Fact]
    public void Generator_ReportsInvalidDerivedTypeMapping_WhenDerivedTypeIsNotAssignable()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(Animal))]
            [TomlDerivedTypeMapping(typeof(Animal), typeof(NotAnimal), "cat")]
            internal partial class Ctx : TomlSerializerContext { }

            [TomlPolymorphic(TypeDiscriminatorPropertyName = "kind")]
            public abstract class Animal { }
            public sealed class NotAnimal { }
            """;

        var diagnostics = RunGenerator(source);

        Assert.True(diagnostics.Any(d => d.Id == "MFTOML009"));
    }

    [Fact]
    public void Generator_ReportsInvalidDerivedTypeMapping_WhenDiscriminatorIsEmpty()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(Animal))]
            [TomlDerivedTypeMapping(typeof(Animal), typeof(Cat), "")]
            internal partial class Ctx : TomlSerializerContext { }

            [TomlPolymorphic(TypeDiscriminatorPropertyName = "kind")]
            public abstract class Animal { }
            public sealed class Cat : Animal { }
            """;

        var diagnostics = RunGenerator(source);

        Assert.True(diagnostics.Any(d => d.Id == "MFTOML009"));
    }

    [Fact]
    public void Generator_WarnsWhenDerivedTypeMappingBaseHasNoPolymorphicConfiguration()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(Animal))]
            [TomlDerivedTypeMapping(typeof(Animal), typeof(Cat), "cat")]
            internal partial class Ctx : TomlSerializerContext { }

            public abstract class Animal { public string Name { get; set; } = ""; }
            public sealed class Cat : Animal { public int Lives { get; set; } }
            """;

        var diagnostics = RunGenerator(source);

        Assert.True(diagnostics.Any(d => d.Id == "MFTOML010"));
    }

    [Fact]
    public void Generator_UnrelatedEdit_KeepsTheGeneratedOutput()
    {
        var source = """
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(Person))]
            internal partial class Ctx : TomlSerializerContext { }

            public sealed class Person { public string Name { get; set; } = ""; }
            """;
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var compilation = CSharpCompilation.Create(
            assemblyName: "Meziantou.Framework.Toml.SourceGeneration.Tests.Input",
            syntaxTrees: [CSharpSyntaxTree.ParseText(source, parseOptions)],
            references: CreateReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new TomlSerializerContextGenerator().AsSourceGenerator()], parseOptions: parseOptions, driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation);

        driver = driver.RunGenerators(compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public sealed class Other { }", parseOptions)));

        var result = Assert.Single(driver.GetRunResult().Results);
        Assert.Single(result.GeneratedSources);
        var outputs = result.TrackedSteps["TomlContextOutputs"].SelectMany(static step => step.Outputs);
        Assert.All(outputs, output => Assert.True(output.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged, output.Reason.ToString()));
    }

    [Theory]
    [InlineData("MFTOML014", "[TomlSerializable(typeof(Person))] internal partial class Ctx<T> : TomlSerializerContext { } public sealed class Person { public string Name { get; set; } = \"\"; }")]
    [InlineData("MFTOML015", "[TomlSerializable(typeof(Person))] internal partial class Ctx : TomlSerializerContext { } file sealed class Person { public string Name { get; set; } = \"\"; }")]
    [InlineData("MFTOML015", "[TomlSerializable(typeof(Outer))] internal partial class Ctx : TomlSerializerContext { } public class Outer { private sealed class Inner { public int X { get; set; } } [TomlInclude] private Inner? Value { get; set; } }")]
    [InlineData("MFTOML015", "[TomlSerializable(typeof(Outer))] internal partial class Ctx : TomlSerializerContext { } public class Outer { private sealed class Inner { public int X { get; set; } } [TomlInclude] private System.Collections.Generic.List<Inner>? Values { get; set; } }")]
    [InlineData("MFTOML015", "public partial class Outer { private sealed class Person { public string Name { get; set; } = \"\"; } [TomlSerializable(typeof(Person))] internal partial class Ctx : TomlSerializerContext { } }")]
    [InlineData("MFTOML015", "public partial class Outer { private sealed class Person { public string Name { get; set; } = \"\"; } [TomlSerializable(typeof(Person[]))] internal partial class Ctx : TomlSerializerContext { } }")]
    [InlineData("MFTOML015", "internal sealed class Person { public string Name { get; set; } = \"\"; } public partial class Outer { [TomlSerializable(typeof(Person))] protected partial class Ctx : TomlSerializerContext { } }")]
    [InlineData("MFTOML016", "[TomlSerializable(typeof(Person))] internal partial class Ctx : TomlSerializerContext { } public sealed class Person { public System.Action? Callback { get; set; } }")]
    [InlineData("MFTOML016", "[TomlSerializable(typeof(Person))] internal partial class Ctx : TomlSerializerContext { } public sealed class Person { public string Name { get; set; } = \"\"; public System.ReadOnlySpan<char> Span => System.MemoryExtensions.AsSpan(Name); }")]
    [InlineData("MFTOML017", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { } public abstract class Root { public int X { get; set; } }")]
    [InlineData("MFTOML017", "[TomlSerializable(typeof(IRoot))] internal partial class Ctx : TomlSerializerContext { } public interface IRoot { int X { get; set; } }")]
    [InlineData("MFTOML017", "[TomlSerializable(typeof(D))] internal partial class Ctx : TomlSerializerContext { } public delegate void D();")]
    [InlineData("MFTOML017", "[TomlSerializable(typeof(int[,]))] internal partial class Ctx : TomlSerializerContext { }")]
    [InlineData("MFTOML017", "[TomlSerializable(typeof(System.Span<int>))] internal partial class Ctx : TomlSerializerContext { }")]
    [InlineData("MFTOML017", "[TomlSerializable(typeof(System.Collections.Generic.List<>))] internal partial class Ctx : TomlSerializerContext { }")]
    [InlineData("MFTOML003", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { } public sealed class Root { public object[,] X { get; set; } = new object[0, 0]; }")]
    [InlineData("MFTOML003", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { } public sealed class Root { public System.Collections.Generic.Queue<int> X { get; set; } = new(); }")]
    [InlineData("MFTOML003", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { } public sealed class Root { public System.Collections.Concurrent.ConcurrentQueue<int> X { get; set; } = new(); }")]
    [InlineData("MFTOML017", "[TomlSerializable(typeof(System.Collections.Generic.Stack<int>))] internal partial class Ctx : TomlSerializerContext { }")]
    [InlineData("MFTOML003", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { } public sealed class Root { public (int A, string B) Pair { get; set; } }")]
    [InlineData("MFTOML017", "[TomlSerializable(typeof((int, string)))] internal partial class Ctx : TomlSerializerContext { }")]
    [InlineData("MFTOML004", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { } public sealed class Root { public System.Collections.Generic.Dictionary<int, string> X { get; set; } = new(); }")]
    [InlineData("MFTOML007", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { } [TomlPolymorphic(TypeDiscriminatorPropertyName = \"\")] [TomlDerivedType(typeof(Derived), \"d\")] public class Root { public int X { get; set; } } public sealed class Derived : Root { }")]
    [InlineData("MFTOML011", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { } public sealed class Root { [TomlPropertyName(\"a\")] public int A { get; set; } [TomlPropertyName(\"a\")] public int B { get; set; } }")]
    [InlineData("MFTOML011", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { } public sealed class Root { public Root(int x) { X = x; } public int X { get; } [TomlObjectCreationHandling(Meziantou.Framework.Toml.TomlObjectCreationHandling.Populate)] public System.Collections.Generic.List<int> Items { get; } = []; }")]
    [InlineData("MFTOML018", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { } public sealed class Root { [TomlIgnore(Condition = (Meziantou.Framework.Toml.TomlIgnoreCondition)42)] public int X { get; set; } }")]
    [InlineData("MFTOML018", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { } public sealed class Root { [TomlStringStyle(Meziantou.Framework.Toml.TomlStringStyle.Basic, AllowHexEscapes = (TomlBooleanPreference)3)] public string X { get; set; } = \"\"; }")]
    [InlineData("MFTOML018", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { } [TomlUnmappedMemberHandling((Meziantou.Framework.Toml.TomlUnmappedMemberHandling)2)] public sealed class Root { public int X { get; set; } }")]
    [InlineData("MFTOML018", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { } [TomlPolymorphic(UnknownDerivedTypeHandling = (Meziantou.Framework.Toml.TomlUnknownDerivedTypeHandling)(-2))] [TomlDerivedType(typeof(Derived), \"d\")] public class Root { public int X { get; set; } } public sealed class Derived : Root { }")]
    [InlineData("MFTOML019", "[TomlSerializable(typeof(Root))] internal partial class Ctx(int x) : TomlSerializerContext { public int X => x; } public sealed class Root { public int X { get; set; } }")]
    [InlineData("MFTOML019", "[TomlSerializable(typeof(Root))] internal partial class Ctx() : TomlSerializerContext { } public sealed class Root { public int X { get; set; } }")]
    [InlineData("MFTOML019", "[TomlSerializable(typeof(Root))] internal abstract partial class Ctx : TomlSerializerContext { } public sealed class Root { public int X { get; set; } }")]
    [InlineData("MFTOML019", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { public static int Default => 1; } public sealed class Root { public int X { get; set; } }")]
    [InlineData("MFTOML019", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { public static void Default() { } } public sealed class Root { public int X { get; set; } }")]
    [InlineData("MFTOML019", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { private sealed class Default { } } public sealed class Root { public int X { get; set; } }")]
    [InlineData("MFTOML019", "[TomlSerializable(typeof(Root))] internal partial class Default : TomlSerializerContext { } public sealed class Root { public int X { get; set; } }")]
    [InlineData("MFTOML019", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { private static void CreateDefaultOptions() { } } public sealed class Root { public int X { get; set; } }")]
    [InlineData("MFTOML019", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { public override Meziantou.Framework.Toml.TomlTypeInfo? GetTypeInfo(System.Type type, Meziantou.Framework.Toml.TomlSerializerOptions options) => null; } public sealed class Root { public int X { get; set; } }")]
    [InlineData("MFTOML019", "[TomlSerializable(typeof(Root))] [TomlSourceGenerationOptions(Converters = [typeof(RootConverter)])] internal partial class Ctx : TomlSerializerContext { private static readonly int s_sourceGenerationConverterTypes = 1; } public sealed class Root { public int X { get; set; } } public sealed class RootConverter : TomlConverter<Root> { public override Root? Read(TomlReader reader) => null; public override void Write(TomlWriter writer, Root value) { } }")]
    [InlineData("MFTOML020", "[TomlSerializable(typeof(Node<int>))] internal partial class Ctx : TomlSerializerContext { } public class Node<T> { public T? Value { get; set; } public Node<System.Collections.Generic.List<T>>? Next { get; set; } }")]
    [InlineData("MFTOML020", "[TomlSerializable(typeof(Node<int>))] internal partial class Ctx : TomlSerializerContext { } public class Node<T> { public Node<T[]>? Next { get; set; } }")]
    [InlineData("MFTOML020", "[TomlSerializable(typeof(Node<int>))] internal partial class Ctx : TomlSerializerContext { } public class Node<T> { public Node<T[]>? A { get; set; } public Node<System.Collections.Generic.List<T>>? B { get; set; } public Node<T?[]>? C { get; set; } public Node<System.Collections.Generic.HashSet<T>>? D { get; set; } }")]
    [InlineData("MFTOML020", "[TomlSerializable(typeof(Node<int>))] internal partial class Ctx : TomlSerializerContext { } public class Pair<T1, T2> { public int X { get; set; } } public class Node<T> { public Node<Pair<T, T>>? Next { get; set; } }")]
    [InlineData("MFTOML020", "[TomlSerializable(typeof(A<int>))] internal partial class Ctx : TomlSerializerContext { } public class A<T> { public B<T[]>? Value { get; set; } } public class B<T> { public A<T>? Value { get; set; } }")]
    [InlineData("MFTOML020", "[TomlSerializable(typeof(Outer<int>.Node))] internal partial class Ctx : TomlSerializerContext { } public class Outer<T> { public class Node { public Outer<T[]>.Node? Next { get; set; } } }")]
    [InlineData("MFTOML020", "[TomlSerializable(typeof(Node<int>))] internal partial class Ctx : TomlSerializerContext { } public class Node<T>(Node<T[]>? next) { [TomlIgnore] public int X => next is null ? 0 : 1; }")]
    [InlineData("MFTOML020", "[TomlSerializable(typeof(Tree<int>))] internal partial class Ctx : TomlSerializerContext { } public class Tree<T> : System.Collections.Generic.List<Tree<T[]>> { }")]
    [InlineData("MFTOML020", "[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { } public class Root { public Tree<int>? Tree { get; set; } } public class Tree<T> : System.Collections.Generic.Dictionary<string, Tree<T[]>> { }")]
    public void Generator_UnsupportedContextOrType_ReportsOnlyADiagnostic(string id, string declarations)
    {
        var source = "#nullable enable\nusing Meziantou.Framework.Toml.Serialization;\n" + declarations;

        var diagnostics = RunGenerator(source);

        // The context is not generated, so the compiler also reports its missing members (CS0534), like for MFTOML001
        Assert.Single(diagnostics, d => d.Id == id);
        Assert.All(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error && d.Id != id), d => Assert.Equal("CS0534", d.Id));
    }

    [Theory]
    [InlineData("public static int Default => 1;", "Default")]
    [InlineData("", "Ctx")]
    public void Generator_UnsupportedContextDeclaration_IsReportedOnTheDeclaration(string member, string expected)
    {
        var modifier = member.Length == 0 ? "abstract " : "";
        var source = "using Meziantou.Framework.Toml.Serialization;\n[TomlSerializable(typeof(int))] internal " + modifier + "partial class Ctx : TomlSerializerContext { " + member + " }";

        var diagnostic = Assert.Single(RunGenerator(source), d => d.Id == "MFTOML019");

        Assert.Equal(expected, source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length));
    }

    // A method can overload a generated method
    [Fact]
    public void Generator_ContextWithOverloadsOfTheGeneratedMethods_Compiles()
    {
        var source = """
            using Meziantou.Framework.Toml;
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(int))]
            internal partial class Ctx : TomlSerializerContext
            {
                public Ctx() { }
                private static void CreateDefaultOptions(int value) { }
                public TomlTypeInfo<T> GetTypeInfo<T>() => (TomlTypeInfo<T>)GetTypeInfo(typeof(T), Options);
            }
            """;

        Assert.DoesNotContain(RunGenerator(source), d => d.Severity == DiagnosticSeverity.Error);
    }

    // A base class can declare another virtual method named GetTypeInfo, and the field for the converters is only generated when
    // the options have converters
    [Fact]
    public void Generator_ContextWithNamesThatAreNotGenerated_Compiles()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml;
            using Meziantou.Framework.Toml.Serialization;

            public abstract class ContextBase : TomlSerializerContext
            {
                protected ContextBase() { }
                protected ContextBase(TomlSerializerOptions options) : base(options) { }
                public virtual string? GetTypeInfo(string name) => null;
            }

            [TomlSerializable(typeof(int))]
            internal partial class Ctx : ContextBase
            {
                public static readonly System.Type[] s_sourceGenerationConverterTypes = [];
                public override string? GetTypeInfo(string name) => name;
            }
            """;

        Assert.DoesNotContain(RunGenerator(source), d => d.Severity == DiagnosticSeverity.Error);
    }

    // The accessor of a member of a generic type repeats the constraints, and 'allows ref struct' requires C# 13
    [Theory]
    [InlineData(LanguageVersion.CSharp12)]
    [InlineData(LanguageVersion.Latest)]
    public void Generator_RefStructConstraintOfAnotherAssembly_Compiles(LanguageVersion languageVersion)
    {
        var library = CreateCompilation("public class Model<T> where T : allows ref struct { public int X { get; init; } public required int Y { get; init; } }");
        using var image = new MemoryStream();
        var emitResult = library.WithAssemblyName("Meziantou.Framework.Toml.SourceGeneration.Tests.Library").Emit(image);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));

        var source = "using Meziantou.Framework.Toml.Serialization; [TomlSerializable(typeof(Model<int>))] internal partial class Ctx : TomlSerializerContext { }";

        var diagnostics = RunGeneratorTest(source, MetadataReference.CreateFromImage(image.ToArray()), languageVersion).Diagnostics;

        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("public class Node<T> { public int A { get; set; } public Node<System.Collections.Generic.List<T>>? Next { get; set; } }", "Next")]
    [InlineData("public class Node<T> : System.Collections.Generic.List<Node<T[]>> { }", "Node")]
    public void Generator_InfiniteTypeExpansion_IsReportedOnTheMember(string declaration, string expected)
    {
        var source = "#nullable enable\nusing Meziantou.Framework.Toml.Serialization;\n[TomlSerializable(typeof(Node<int>))] internal partial class Ctx : TomlSerializerContext { }\n" + declaration;

        var diagnostic = Assert.Single(RunGenerator(source), d => d.Id == "MFTOML020");

        Assert.Equal(expected, source.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length));
        Assert.Contains("'Node<T>'", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // [TomlSerializable] reports the same types as MFTOML017, so the message must not advise it
    [Theory]
    [InlineData("System.Collections.Generic.Queue<int>")]
    [InlineData("System.Collections.Frozen.FrozenDictionary<string, int>")]
    [InlineData("System.Collections.ObjectModel.ReadOnlyCollection<int>")]
    [InlineData("(int, int)")]
    public void Generator_UnsupportedMemberType_AdvisesAConverter(string type)
    {
        var source = "#nullable enable\nusing Meziantou.Framework.Toml.Serialization;\n[TomlSerializable(typeof(Root))] internal partial class Ctx : TomlSerializerContext { }\npublic class Root { public " + type + " Value { get; set; } = default!; }";

        var message = Assert.Single(RunGenerator(source), d => d.Id == "MFTOML003").GetMessage(CultureInfo.InvariantCulture);

        Assert.Contains("Write a converter", message, StringComparison.Ordinal);
        Assert.DoesNotContain("TomlSerializable", message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public partial class Ctx : TomlSerializerContext;", "public partial class ctx : TomlSerializerContext;")]
    [InlineData("public partial class @class : TomlSerializerContext;", "public partial class _class : TomlSerializerContext;")]
    [InlineData("public partial class Ctx : TomlSerializerContext;", "public partial class cTX : TomlSerializerContext;")]
    public void Generator_ContextsWithSimilarNames_Compile(string firstContext, string secondContext)
    {
        var source = $$"""
            #pragma warning disable CS8981 // The type name only contains lower-cased ascii characters
            using Meziantou.Framework.Toml.Serialization;

            namespace Sample
            {
                public class P { public int A { get; set; } }

                [TomlSerializable(typeof(P))]
                {{firstContext}}

                [TomlSerializable(typeof(P))]
                {{secondContext}}
            }

            namespace sample
            {
                [TomlSerializable(typeof(Sample.P))]
                {{firstContext}}
            }
            """;

        var result = RunGeneratorTest(source);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
        Assert.HasCount(3, result.GeneratedSources);
    }

    // The name of the file must not change between two builds
    [Fact]
    public void Generator_HintName_IsStable()
    {
        GeneratorDriver driver = CreateDriver();
        driver = driver.RunGenerators(CreateCompilation("using Meziantou.Framework.Toml.Serialization; namespace N { [TomlSerializable(typeof(int))] internal partial class Ctx : TomlSerializerContext; }"));

        var generatedSource = Assert.Single(Assert.Single(driver.GetRunResult().Results).GeneratedSources);
        Assert.Equal("N.Ctx.f9bb11f5b1503146.TomlSerializerContext.g.cs", generatedSource.HintName);
    }

    [Fact]
    public void Generator_ContextWithSeveralAttributedDeclarations_IsGeneratedOnce()
    {
        string[] sources =
        [
            "using Meziantou.Framework.Toml.Serialization; internal partial class Ctx : TomlSerializerContext;",
            "using Meziantou.Framework.Toml.Serialization; [TomlSerializable(typeof(A))] internal partial class Ctx; public class A { public int X { get; set; } }",
            "using Meziantou.Framework.Toml.Serialization; [TomlSerializable(typeof(B))] internal partial class Ctx; [TomlSerializable(typeof(C))] internal partial class Ctx; public class B { public int X { get; set; } }",
            "using Meziantou.Framework.Toml.Serialization; [TomlSourceGenerationOptions(WriteIndented = true)] [TomlSerializable(typeof(D))] internal partial class Ctx; public class C { public int X { get; set; } } public class D { public int X { get; set; } }",
        ];
        var compilation = CreateCompilation(sources);

        var driver = CreateDriver().RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out _);
        AssertGeneratedOnce(driver);
        Assert.DoesNotContain(outputCompilation.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);

        driver = driver.RunGenerators(compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public sealed class Other { }", new CSharpParseOptions(LanguageVersion.Latest))));
        AssertGeneratedOnce(driver);

        static void AssertGeneratedOnce(GeneratorDriver driver)
        {
            var result = Assert.Single(driver.GetRunResult().Results);
            var outputs = result.TrackedSteps["TomlContextTransform"].SelectMany(static step => step.Outputs).Where(static output => output.Reason is not IncrementalStepRunReason.Removed && output.Value is not null).ToArray();
            Assert.Single(outputs);

            var source = Assert.Single(result.GeneratedSources).SourceText.ToString();
            foreach (var name in new[] { "A", "B", "C", "D" })
            {
                Assert.Contains("TomlTypeInfo<global::" + name + "> " + name + "\r\n", source.ReplaceLineEndings("\r\n"), StringComparison.Ordinal);
            }
        }
    }

    // The swap and the rotation of ten type arguments give 10! types: without cancellation, the generator runs for minutes
    [Fact]
    public async Task Generator_LargeContext_CanBeCanceled()
    {
        var compilation = CreateCompilation("""
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(P<int, long, short, byte, uint, ulong, ushort, sbyte, string, bool>))]
            internal partial class Ctx : TomlSerializerContext;

            public class P<A, B, C, D, E, F, G, H, I, J>
            {
                public P<B, A, C, D, E, F, G, H, I, J>? Swap { get; set; }
                public P<B, C, D, E, F, G, H, I, J, A>? Rotate { get; set; }
            }
            """);
        using var cancellationTokenSource = new CancellationTokenSource();
        var generation = Task.Run(() => CreateDriver().RunGenerators(compilation, cancellationTokenSource.Token), CancellationToken.None);
        cancellationTokenSource.CancelAfter(TimeSpan.FromSeconds(1));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generation.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None));
    }

    private static CSharpCompilation CreateCompilation(params string[] sources)
        => CSharpCompilation.Create(
            assemblyName: "Meziantou.Framework.Toml.SourceGeneration.Tests.Input",
            syntaxTrees: sources.Select(static source => CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest))),
            references: CreateReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    private static CSharpGeneratorDriver CreateDriver()
        => CSharpGeneratorDriver.Create(
            [new TomlSerializerContextGenerator().AsSourceGenerator()],
            parseOptions: new CSharpParseOptions(LanguageVersion.Latest),
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

    // Options other than the context's own share the metadata between threads, and the metadata of some types is only
    // resolved when a value is read
    [Fact]
    public void Generator_TypeInfoCacheOfOtherOptions_IsThreadSafe()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(Holder))]
            internal partial class Ctx : TomlSerializerContext { }

            public class Holder
            {
                [TomlSingleOrArray]
                public System.Collections.Generic.List<string>? Tags { get; set; }
            }
            """;

        var generatedSource = RunGeneratorTest(source).GeneratedSources.Single();

        Assert.Contains("global::System.Collections.Concurrent.ConcurrentDictionary<global::System.Type, global::Meziantou.Framework.Toml.TomlTypeInfo>? _typeInfoCache", generatedSource);
        Assert.DoesNotContain("global::System.Collections.Generic.Dictionary<global::System.Type, global::Meziantou.Framework.Toml.TomlTypeInfo>", generatedSource);
    }

    [Theory]
    [InlineData("public class M { public int A { get; set; } [TomlExtensionData] public System.Collections.Generic.Dictionary<string, object?>? Ext { get; private set; } }")]
    [InlineData("public class M { public int A { get; set; } [TomlExtensionData, TomlInclude] public System.Collections.Generic.Dictionary<string, object?>? Ext { get; private set; } }")]
    [InlineData("public class M { public int A { get; set; } [TomlExtensionData, TomlInclude] public System.Collections.Generic.Dictionary<string, object?>? Ext { get; private init; } }")]
    [InlineData("public class M { [TomlIgnore] public required int F { get; set; } public int A { get; set; } }")]
    [InlineData("public class M { public required int F; public int A { get; set; } }")]
    [InlineData("public class M { public required int F { private get; set; } public int A { get; set; } }")]
    [InlineData("public class M { [TomlIgnore] public required int F { get; set; } public int A { get; init; } }")]
    [InlineData("public class M { public M(System.Collections.Generic.List<int> l, int n) { L = l; N = n; } [TomlSingleOrArray] public System.Collections.Generic.List<int> L { get; } public int N { get; } }")]
    [InlineData("public class M { public G<int> A { get; set; } = new() ; public G<string>? B { get; init; } public G<System.Collections.Generic.List<string?>>? C { get; init; } } public class P { public int X { get; set; } } public class G<T>() { public T? Id { get; init; } [TomlSingleOrArray] public System.Collections.Generic.List<string> V { get; } = []; }")]
    [InlineData("public class M { public G<int> A { get; set; } = new() ; public G<string>? B { get; init; } public G<System.Collections.Generic.List<string?>>? C { get; init; } } public class P { public int X { get; set; } } public struct G<T>() { public T? Id { get; init; } [TomlSingleOrArray] public System.Collections.Generic.List<string> V { get; } = []; }")]
    [InlineData("public class M : G<int> { public M() : base(1) { } } public class H { public G<string>? A { get; set; } public G<System.Collections.Generic.List<string?>>? B { get; init; } } public class P { public int X { get; set; } } public class G<T>(T? c) { public T? C { get; } = c; public T? Id { get; init; } [TomlSingleOrArray] public System.Collections.Generic.List<string> V { get; } = []; }")]
    [InlineData("public class M { public G<int> A { get; set; } = new() ; public G<string>? B { get; init; } public G<System.Collections.Generic.List<string?>>? C { get; init; } } public class P { public int X { get; set; } } public class G<T>() { public T? Id { get; init; } public System.Collections.Generic.List<T> V { get; } = []; }")]
    [InlineData("public class M { public G<int> A { get; set; } = new() ; public G<string>? B { get; init; } public G<System.Collections.Generic.List<string?>>? C { get; init; } } public class P { public int X { get; set; } } public struct G<T>() { public T? Id { get; init; } public System.Collections.Generic.List<T> V { get; } = []; }")]
    [InlineData("public class M : G<int> { public M() : base(1) { } } public class H { public G<string>? A { get; set; } public G<System.Collections.Generic.List<string?>>? B { get; init; } } public class P { public int X { get; set; } } public class G<T>(T? c) { public T? C { get; } = c; public T? Id { get; init; } public System.Collections.Generic.List<T> V { get; } = []; }")]
    [InlineData("public class M { public G<int> A { get; set; } = new() ; public G<string>? B { get; init; } public G<System.Collections.Generic.List<string?>>? C { get; init; } } public class P { public int X { get; set; } } public class G<T>() { public T? Id { get; init; } public P V { get; } = new(); }")]
    [InlineData("public class M { public G<int> A { get; set; } = new() ; public G<string>? B { get; init; } public G<System.Collections.Generic.List<string?>>? C { get; init; } } public class P { public int X { get; set; } } public struct G<T>() { public T? Id { get; init; } public P V { get; } = new(); }")]
    [InlineData("public class M : G<int> { public M() : base(1) { } } public class H { public G<string>? A { get; set; } public G<System.Collections.Generic.List<string?>>? B { get; init; } } public class P { public int X { get; set; } } public class G<T>(T? c) { public T? C { get; } = c; public T? Id { get; init; } public P V { get; } = new(); }")]
    [InlineData("public class M { public G<int> A { get; set; } = new() { R = 1 }; public G<string>? B { get; init; } public G<System.Collections.Generic.List<string?>>? C { get; init; } } public class P { public int X { get; set; } } public class G<T>() { public T? Id { get; init; } public P V { get; } = new(); public required T R { get; set; } }")]
    [InlineData("public class M { public G<int> A { get; set; } = new() { R = 1 }; public G<string>? B { get; init; } public G<System.Collections.Generic.List<string?>>? C { get; init; } } public class P { public int X { get; set; } } public struct G<T>() { public T? Id { get; init; } public P V { get; } = new(); public required T R { get; set; } }")]
    [InlineData("public class M : G<int> { public M() : base(1) { } } public class H { public G<string>? A { get; set; } public G<System.Collections.Generic.List<string?>>? B { get; init; } } public class P { public int X { get; set; } } public class G<T>(T? c) { public T? C { get; } = c; public T? Id { get; init; } public P V { get; } = new(); public T R { get; set; } }")]
    [InlineData("public class M { public G<int> A { get; set; } = new() ; public G<string>? B { get; init; } public G<System.Collections.Generic.List<string?>>? C { get; init; } } public class P { public int X { get; set; } } public class G<T>() { public T? Id { get; init; } [TomlExtensionData] public System.Collections.Generic.Dictionary<string, object?> V { get; } = []; }")]
    [InlineData("public class M { public G<int> A { get; set; } = new() ; public G<string>? B { get; init; } public G<System.Collections.Generic.List<string?>>? C { get; init; } } public class P { public int X { get; set; } } public struct G<T>() { public T? Id { get; init; } [TomlExtensionData] public System.Collections.Generic.Dictionary<string, object?> V { get; } = []; }")]
    [InlineData("public class M : G<int> { public M() : base(1) { } } public class H { public G<string>? A { get; set; } public G<System.Collections.Generic.List<string?>>? B { get; init; } } public class P { public int X { get; set; } } public class G<T>(T? c) { public T? C { get; } = c; public T? Id { get; init; } [TomlExtensionData] public System.Collections.Generic.Dictionary<string, object?> V { get; } = []; }")]
    [InlineData("public class M { public G<int> A { get; set; } = new() ; public G<string>? B { get; init; } public G<System.Collections.Generic.List<string?>>? C { get; init; } } public class P { public int X { get; set; } } public class G<T>() { public T? Id { get; init; } [TomlExtensionData] public System.Collections.Generic.Dictionary<string, object?>? V { get; init; } }")]
    [InlineData("public class M { public G<int> A { get; set; } = new() ; public G<string>? B { get; init; } public G<System.Collections.Generic.List<string?>>? C { get; init; } } public class P { public int X { get; set; } } public struct G<T>() { public T? Id { get; init; } [TomlExtensionData] public System.Collections.Generic.Dictionary<string, object?>? V { get; init; } }")]
    [InlineData("public class M : G<int> { public M() : base(1) { } } public class H { public G<string>? A { get; set; } public G<System.Collections.Generic.List<string?>>? B { get; init; } } public class P { public int X { get; set; } } public class G<T>(T? c) { public T? C { get; } = c; public T? Id { get; init; } [TomlExtensionData] public System.Collections.Generic.Dictionary<string, object?>? V { get; init; } }")]
    [InlineData("public class M { public G<System.Collections.Generic.List<string?>>? A { get; set; } public System.Collections.Generic.List<string?>? L { get; set; } } public class G<T> { public T? Id { get; set; } public System.Collections.Generic.List<T> V { get; set; } = []; }")]
    [InlineData("public class M { public Node<int>? A { get; set; } } public class Node<T> { public T? Value { get; set; } public Node<T>? Next { get; set; } }")]
    [InlineData("public class M { public A<int>? X { get; set; } } public class A<T> { public B<T>? Value { get; set; } } public class B<T> { public A<T>? Value { get; set; } }")]
    [InlineData("public class M { public System.Collections.Generic.List<System.Collections.Generic.List<System.Collections.Generic.List<System.Collections.Generic.List<System.Collections.Generic.List<System.Collections.Generic.List<int>>>>>>? X { get; set; } }")]
    [InlineData("public class M : System.Collections.Generic.List<M> { }")]
    [InlineData("public class M : System.Collections.Generic.Dictionary<string, M> { }")]
    [InlineData("public class M { public A? X { get; set; } } public class A : System.Collections.Generic.List<B> { } public class B : System.Collections.Generic.List<A> { }")]
    [InlineData("public class M { public Tree<int>? X { get; set; } public Node Y { get; set; } = new(); } public class Tree<T> : System.Collections.Generic.List<Tree<T>> { } public class Node : System.Collections.Generic.Dictionary<string, Node[]> { }")]
    [InlineData("public enum E { A } public class M { public G<string, int, E, M, P> X { get; init; } = new() { Id = 1 }; public int Z { get; set; } } public class P { } public class G<T1, T2, T3, T4, T5> where T1 : class?, System.IComparable<T1>, System.Collections.Generic.IEnumerable<char> where T2 : unmanaged where T3 : struct, System.Enum where T4 : notnull where T5 : class, new() { public required int Id { get; init; } public T1? A { get; init; } public T2? B { get; init; } public T3 C { get; init; } }")]
    [InlineData("public class M { public G<P, string> X { get; init; } = new() { Id = 1 }; } public class B { } public class P : B { } public class G<@class, T2> where @class : B, new() where T2 : allows ref struct { public required int Id { get; init; } public @class? A { get; init; } }")]
    [InlineData("public class M { public O<int>.I<string>.J? X { get; init; } } public class O<T> { public class I<U> { public class J { public required T R { get; init; } public U? A { get; init; } public System.Collections.Generic.Dictionary<string, T>? B { get; init; } } } }")]
    [InlineData("public class M { public G<int>? X { get; init; } } public class G<[System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods)] T> { public required T R { get; init; } public T? A { get; init; } }")]
    [InlineData("public class M { public G<int>? X { get; init; } } public class G<Invoke> { public required Invoke R { get; init; } public int A { get; init; } }")]
    [InlineData("#pragma warning disable EXP1\n[System.Obsolete] public class M { public G1<F>? A { get; set; } public G2<F>? B { get; set; } public G3<F>? C { get; set; } } [System.Obsolete(\"x\", true)] public class Ob { public class Nested { } } [System.Diagnostics.CodeAnalysis.Experimental(\"EXP1\")] public class Ex { } public interface I<T> { } [System.Obsolete] public class F : I<Ob[]>, I<Ob.Nested>, I<Ex> { } [System.Obsolete] public class G1<T> where T : I<Ob[]> { public int X { get; init; } } [System.Obsolete] public class G2<T> where T : I<Ob.Nested> { public int X { get; init; } } [System.Obsolete] public class G3<T> where T : I<Ex> { public int X { get; init; } }")]
    public void Generator_ValidModel_Compiles(string declarations)
    {
        var source = "#nullable enable\nusing Meziantou.Framework.Toml.Serialization;\n[TomlSerializable(typeof(M))] internal partial class Ctx : TomlSerializerContext { }\n" + declarations;

        var diagnostics = RunGenerator(source);

        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Generator_ObsoleteAndExperimentalModel_CompilesWithoutWarnings()
    {
        var source = """
            #nullable enable
            using System;
            using System.Diagnostics.CodeAnalysis;
            using Meziantou.Framework.Toml.Serialization;

            [Experimental("MYEXP001")]
            public sealed class ExperimentalType { public int A { get; set; } }

            public sealed class M
            {
                [Obsolete("gone")] public int Old { get; set; }
                [Obsolete("gone", error: true)] public int OldError { get; set; }
            #pragma warning disable MYEXP001
                public ExperimentalType? E { get; set; }
            #pragma warning restore MYEXP001
            }

            public sealed class ObsoleteConstructor
            {
                [Obsolete("x", error: true)] public ObsoleteConstructor() { }
                public int B { get; set; }
            }

            [TomlSerializable(typeof(M))]
            [TomlSerializable(typeof(ObsoleteConstructor))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var diagnostics = RunGenerator(source);

        Assert.DoesNotContain(diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    [Fact]
    public void Generator_ObsoleteAndExperimentalConverters_Compile()
    {
        var source = """
            #nullable enable
            using System;
            using System.Diagnostics.CodeAnalysis;
            using Meziantou.Framework.Toml;
            using Meziantou.Framework.Toml.Serialization;

            public sealed class ObsoleteConstructorConverter : TomlConverter<int>
            {
                [Obsolete("x", true)] public ObsoleteConstructorConverter() { }
                public override int Read(TomlReader reader) { var value = (int)reader.GetInt64(); reader.Read(); return value; }
                public override void Write(TomlWriter writer, int value) => writer.WriteIntegerValue(value);
            }

            [Experimental("EXPC1")]
            public sealed class ExperimentalConverter : TomlConverter<int>
            {
                public override int Read(TomlReader reader) { var value = (int)reader.GetInt64(); reader.Read(); return value; }
                public override void Write(TomlWriter writer, int value) => writer.WriteIntegerValue(value);
            }

            public sealed class ExperimentalConstructorConverter : TomlConverter<int>
            {
                [Experimental("EXPC2")] public ExperimentalConstructorConverter() { }
                public override int Read(TomlReader reader) { var value = (int)reader.GetInt64(); reader.Read(); return value; }
                public override void Write(TomlWriter writer, int value) => writer.WriteIntegerValue(value);
            }

            [Experimental("EXPC3")]
            public sealed class ExperimentalOptionsConverter : TomlConverter<long>
            {
                public override long Read(TomlReader reader) { var value = reader.GetInt64(); reader.Read(); return value; }
                public override void Write(TomlWriter writer, long value) => writer.WriteIntegerValue(value);
            }

            #pragma warning disable EXPC1, EXPC2, EXPC3
            public sealed class M
            {
                [TomlConverter(typeof(ObsoleteConstructorConverter))] public int A { get; set; }
                [TomlConverter(typeof(ExperimentalConverter))] public int B { get; set; }
                [TomlConverter(typeof(ExperimentalConstructorConverter))] public int C { get; set; }
                public long D { get; set; }
            }

            [TomlSourceGenerationOptions(Converters = [typeof(ExperimentalOptionsConverter)])]
            [TomlSerializable(typeof(M))]
            internal partial class Ctx : TomlSerializerContext { }
            #pragma warning restore EXPC1, EXPC2, EXPC3
            """;

        var diagnostics = RunGenerator(source);

        Assert.DoesNotContain(diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    [Fact]
    public void Generator_TypeWithOnlyMembersIgnoredOnRead_CompilesWithoutWarnings()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            public sealed class WriteOnly { [TomlIgnore(Condition = Meziantou.Framework.Toml.TomlIgnoreCondition.WhenReading)] public int X { get; set; } }

            public sealed record WriteOnlyRecord(int A) { [TomlIgnore(Condition = Meziantou.Framework.Toml.TomlIgnoreCondition.WhenReading)] public int X { get; set; } }

            [TomlSerializable(typeof(WriteOnly))]
            [TomlSerializable(typeof(WriteOnlyRecord))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var diagnostics = RunGenerator(source);

        Assert.DoesNotContain(diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    [Fact]
    public void Generator_ExperimentalTypeArgumentsConvertersAndMemberTypes_Compile()
    {
        var source = """
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using Meziantou.Framework.Toml;
            using Meziantou.Framework.Toml.Serialization;

            #pragma warning disable EXPA, EXPB, EXPC
            [Experimental("EXPA")]
            public sealed class Marker { }

            public sealed class Generic<T> { public int A { get; set; } }

            [Experimental("EXPB")]
            public static class Outer
            {
                public sealed class Converter : TomlConverter<int>
                {
                    public override int Read(TomlReader reader) { var value = (int)reader.GetInt64(); reader.Read(); return value; }
                    public override void Write(TomlWriter writer, int value) => writer.WriteIntegerValue(value);
                }
            }

            [Experimental("EXPC")]
            public struct ExperimentalValue { public int X { get; set; } }

            public sealed class ExperimentalValueConverter : TomlConverter<ExperimentalValue>
            {
                public override ExperimentalValue Read(TomlReader reader) { var value = (int)reader.GetInt64(); reader.Read(); return new ExperimentalValue { X = value }; }
                public override void Write(TomlWriter writer, ExperimentalValue value) => writer.WriteIntegerValue(value.X);
            }

            public sealed class Model
            {
                [TomlConverter(typeof(Outer.Converter))] public int X { get; set; }
                [TomlConverter(typeof(ExperimentalValueConverter))] public ExperimentalValue Y { get; set; }
            }

            [TomlSerializable(typeof(Generic<Marker>))]
            [TomlSerializable(typeof(Model))]
            internal partial class Ctx : TomlSerializerContext { }
            #pragma warning restore EXPA, EXPB, EXPC
            """;

        var diagnostics = RunGenerator(source);

        Assert.DoesNotContain(diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    [Fact]
    public void Generator_MembersWithAnInaccessibleGetter_Compile()
    {
        var source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using Meziantou.Framework.Toml.Serialization;

            public sealed class Child { public int X { get; set; } }

            public sealed class GetOnly
            {
                [TomlInclude] private Child C { get; } = new();
                [TomlInclude] private List<int> L { get; } = [1];
                [TomlInclude, TomlSingleOrArray] private List<int> S { get; } = [1];
                [Obsolete("x", true)] public Child O { get; } = new();
            }

            public sealed class PrivateGetter
            {
                [TomlInclude] public Child? C { private get; set; }
                [TomlInclude, TomlObjectCreationHandling(Meziantou.Framework.Toml.TomlObjectCreationHandling.Populate)] public List<int>? L { private get; set; } = [1];
            }

            public sealed class Generic<T>
            {
                public required T R { get; init; }
                [TomlInclude, TomlSingleOrArray] private List<int> S { get; } = [1];
            }

            public sealed class ObsoleteExtensionData
            {
                [Obsolete("x", true), TomlExtensionData] public Dictionary<string, object?>? Extra { get; set; }
            }

            public sealed class ObsoleteExtensionDataRecord(int A)
            {
                public int A { get; } = A;
                [Obsolete("x", true), TomlExtensionData] public Dictionary<string, object?>? Extra { get; set; }
            }

            [TomlSerializable(typeof(ObsoleteExtensionData))]
            [TomlSerializable(typeof(ObsoleteExtensionDataRecord))]
            [TomlSerializable(typeof(GetOnly))]
            [TomlSerializable(typeof(PrivateGetter))]
            [TomlSerializable(typeof(Generic<int>))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var diagnostics = RunGenerator(source);

        Assert.DoesNotContain(diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    [Fact]
    public void Generator_PrivateTypeNextToANestedContext_Compiles()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            public partial class Outer
            {
                private sealed class Person { public string Name { get; set; } = ""; }

                [TomlSerializable(typeof(Person))]
                private partial class Ctx : TomlSerializerContext { }
            }
            """;

        var diagnostics = RunGenerator(source);

        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("public", "protected")]
    [InlineData("internal", "private protected")]
    [InlineData("internal", "internal")]
    public void Generator_TypeAsAccessibleAsANestedContext_Compiles(string typeAccessibility, string contextAccessibility)
    {
        var source = $$"""
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            {{typeAccessibility}} sealed class Person { public string Name { get; set; } = ""; }

            public partial class Outer
            {
                [TomlSerializable(typeof(Person))]
                {{contextAccessibility}} partial class Ctx : TomlSerializerContext { }
            }
            """;

        var diagnostics = RunGenerator(source);

        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Generator_IgnoredDelegateMember_Compiles()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(Person))]
            internal partial class Ctx : TomlSerializerContext { }

            public sealed class Person
            {
                public string Name { get; set; } = "";

                [TomlIgnore]
                public System.Action? Callback { get; set; }
            }
            """;

        var diagnostics = RunGenerator(source);

        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Generator_InternalMembersOfAnotherAssembly_UseAccessors()
    {
        var librarySource = """
            using Meziantou.Framework.Toml.Serialization;

            public class Person
            {
                [TomlInclude]
                public int Age { get; protected internal set; }

                [TomlInclude]
                internal string Name { get; set; } = "";

                [TomlInclude]
                internal int Id;
            }
            """;
        var library = CSharpCompilation.Create(
            assemblyName: "Meziantou.Framework.Toml.SourceGeneration.Tests.Library",
            syntaxTrees: [CSharpSyntaxTree.ParseText(librarySource, new CSharpParseOptions(LanguageVersion.Latest))],
            references: CreateReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        var emitResult = library.Emit(image);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));

        var source = """
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(Person))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var diagnostics = RunGeneratorTest(source, MetadataReference.CreateFromImage(image.ToArray())).Diagnostics;

        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generator_MemberDiagnostic_IsReportedOnce(bool twoContexts)
    {
        var source = """
            using Meziantou.Framework.Toml;
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(Person))]
            internal partial class Ctx : TomlSerializerContext { }

            public sealed class Person
            {
                [TomlStringStyle(TomlStringStyle.Literal)]
                public int Value { get; set; }
            }
            """;

        if (twoContexts)
        {
            source += "\n[TomlSerializable(typeof(Person))] internal partial class OtherCtx : TomlSerializerContext { }\n";
        }

        var diagnostics = RunGenerator(source);

        Assert.Single(diagnostics, d => d.Id == "MFTOML011");
    }

    // The shared type is a root, the type of a member and the element of a collection
    [Theory]
    [InlineData("MFTOML011", "public sealed class Shared { [TomlStringStyle(TomlStringStyle.Literal)] public int Value { get; set; } }")]
    [InlineData("MFTOML013", "public sealed class Shared { [TomlConstructor] private Shared(int value) => Value = value; public int Value { get; } }")]
    public void Generator_DiagnosticOfATypeReachedSeveralTimes_IsReportedOnce(string id, string declaration)
    {
        var source = $$"""
            #nullable enable
            using System.Collections.Generic;
            using Meziantou.Framework.Toml;
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(Shared))]
            [TomlSerializable(typeof(Parent))]
            internal partial class Ctx : TomlSerializerContext { }

            public sealed class Parent
            {
                public Shared? Child { get; set; }
                public List<Shared> Children { get; set; } = [];
            }

            {{declaration}}
            """;

        var result = RunGeneratorTest(source);

        Assert.Single(result.Diagnostics, d => d.Id == id);
        Assert.DoesNotContain(result.Diagnostics, d => d.Id.StartsWith("CS", StringComparison.Ordinal) && d.Severity == DiagnosticSeverity.Error);

        // The types are emitted after the diagnostic is reported, so their shapes are used a second time
        var generatedSource = Assert.Single(result.GeneratedSources);
        Assert.Contains("class __TomlTypeInfo_Shared", generatedSource, StringComparison.Ordinal);
        Assert.Contains("class __TomlTypeInfo_Parent", generatedSource, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[TomlPropertyName(\"\")] public int Value { get; set; }")]
    [InlineData("[TomlPropertyName(\"\")] [TomlInclude] public int Value;")]
    public void Generator_EmptyPropertyName_ReportsDiagnostic(string member)
    {
        var source = "using Meziantou.Framework.Toml.Serialization;\n[TomlSerializable(typeof(Person))]\ninternal partial class Ctx : TomlSerializerContext { }\npublic sealed class Person { " + member + " }";

        var diagnostics = RunGenerator(source);

        var diagnostic = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("MFTOML011", diagnostic.Id);
        Assert.Contains("[TomlPropertyName] cannot be empty", diagnostic.GetMessage(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal(3, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
    }

    // The offending declaration is on the line marked with /*here*/
    [Theory]
    [InlineData("MFTOML003", "public sealed class Person {\n public int X { get; set; }\n /*here*/ public System.IDisposable? Handle { get; set; }\n}")]
    [InlineData("MFTOML004", "public sealed class Person {\n public int X { get; set; }\n /*here*/ public System.Collections.Generic.Dictionary<int, string> Values { get; set; } = new();\n}")]
    [InlineData("MFTOML006", "public sealed class Person {\n public int X { get; set; }\n /*here*/ [TomlExtensionData] public int Extra { get; set; }\n}")]
    [InlineData("MFTOML007", "[TomlPolymorphic]\n[TomlDerivedType(typeof(Derived), \"a\")]\n/*here*/ [TomlDerivedType(typeof(Other), \"a\")]\npublic class Person { } public sealed class Derived : Person { } public sealed class Other : Person { }")]
    public void Generator_MemberDiagnostic_IsReportedOnTheMember(string id, string declarations)
    {
        var source = "#nullable enable\nusing Meziantou.Framework.Toml.Serialization;\n[TomlSerializable(typeof(Person))]\ninternal partial class Ctx : TomlSerializerContext { }\n" + declarations;
        var expectedLine = Array.FindIndex(source.Split('\n'), line => line.Contains("/*here*/", StringComparison.Ordinal));

        var diagnostics = RunGenerator(source);

        var diagnostic = Assert.Single(diagnostics, d => d.Id == id);

        // A location in the syntax tree, so '#pragma warning disable' applies to it
        Assert.Equal(LocationKind.SourceFile, diagnostic.Location.Kind);
        Assert.Equal(expectedLine, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Fact]
    public void Generator_DisallowNullOnNullableMembers_Compiles()
    {
        var source = """
            #nullable enable
            using System.Diagnostics.CodeAnalysis;
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(M))]
            [TomlSerializable(typeof(C))]
            [TomlSerializable(typeof(G<string?>))]
            internal partial class Ctx : TomlSerializerContext { }

            public class M { [DisallowNull] public string? A { get; set; } [DisallowNull] public int? B { get; set; } }
            public class C { public C([DisallowNull] string? a) { A = a; } public string? A { get; } }
            public class G<T> where T : class { public T? A { get; set; } }
            """;

        var diagnostics = RunGenerator(source);

        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("[TomlInclude] protected int P { get; set; }")]
    [InlineData("[TomlInclude] public int P { get; protected set; }")]
    [InlineData("[TomlInclude] protected int F;")]
    [InlineData("[TomlInclude] protected internal int P { get; set; }")]
    public void Generator_ProtectedMembersWithAContextNestedInADerivedType_UseAccessors(string member)
    {
        var source = """
            using Meziantou.Framework.Toml.Serialization;

            public class Model { public int Q { get; set; } MEMBER }

            public partial class Holder : Model
            {
                [TomlSerializable(typeof(Model))]
                internal partial class Ctx : TomlSerializerContext { }
            }
            """.Replace("MEMBER", member, StringComparison.Ordinal);

        var diagnostics = RunGenerator(source);

        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Generator_ProtectedConstructorWithAContextNestedInADerivedType_ReportsDiagnostic()
    {
        var source = """
            using Meziantou.Framework.Toml.Serialization;

            public class Model { [TomlConstructor] protected Model(int q) { Q = q; } public int Q { get; } }

            public partial class Holder : Model
            {
                public Holder() : base(0) { }

                [TomlSerializable(typeof(Model))]
                internal partial class Ctx : TomlSerializerContext { }
            }
            """;

        var diagnostics = RunGenerator(source);

        Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error && d.Id == "MFTOML013");
        Assert.DoesNotContain(diagnostics, d => d.Id.StartsWith("CS", StringComparison.Ordinal));
    }

    [Fact]
    public void Generator_InternalConverterOfAnotherAssembly_ReportsDiagnostic()
    {
        var librarySource = """
            using System;
            using Meziantou.Framework.Toml;
            using Meziantou.Framework.Toml.Serialization;

            internal sealed class InternalConverter : TomlConverter<string>
            {
                public override string? Read(TomlReader reader) => reader.GetString();
                public override void Write(TomlWriter writer, string value) => writer.WriteStringValue(value);
            }

            public class Model
            {
                [TomlConverter(typeof(InternalConverter))]
                public string? S { get; set; }
            }
            """;
        var library = CSharpCompilation.Create(
            assemblyName: "Meziantou.Framework.Toml.SourceGeneration.Tests.ConverterLibrary",
            syntaxTrees: [CSharpSyntaxTree.ParseText(librarySource, new CSharpParseOptions(LanguageVersion.Latest))],
            references: CreateReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        var emitResult = library.Emit(image);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));

        var source = """
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(Model))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var diagnostics = RunGeneratorTest(source, MetadataReference.CreateFromImage(image.ToArray())).Diagnostics;

        var error = Assert.Single(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("MFTOML002", error.Id);
    }

    // On older frameworks, an assembly declares its own copy of the attributes the compiler recognizes by name. The
    // generator matches them by name too, rather than with the type the compilation resolves.
    [Fact]
    public void Generator_ExperimentalAttributeDeclaredByAnotherAssembly_IsRecognized()
    {
        var librarySource = """
            namespace System.Diagnostics.CodeAnalysis
            {
                [AttributeUsage(AttributeTargets.All, Inherited = false)]
                internal sealed class ExperimentalAttribute(string diagnosticId) : Attribute
                {
                    public string DiagnosticId { get; } = diagnosticId;
                }
            }

            namespace Library
            {
                [System.Diagnostics.CodeAnalysis.Experimental("LIBEXP001")]
                public sealed class ExperimentalType
                {
                    public int A { get; set; }
                }

                public sealed class Model
                {
            #pragma warning disable LIBEXP001
                    public ExperimentalType? E { get; set; }
            #pragma warning restore LIBEXP001
                }
            }
            """;
        var library = CSharpCompilation.Create(
            assemblyName: "Meziantou.Framework.Toml.SourceGeneration.Tests.ExperimentalPolyfillLibrary",
            syntaxTrees: [CSharpSyntaxTree.ParseText(librarySource, new CSharpParseOptions(LanguageVersion.Latest))],
            references: CreateReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        var emitResult = library.Emit(image);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));

        var source = """
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(Library.Model))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var diagnostics = RunGeneratorTest(source, MetadataReference.CreateFromImage(image.ToArray())).Diagnostics;

        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Generator_SetsRequiredMembersAttributeDeclaredByAnotherAssembly_IsRecognized()
    {
        var librarySource = """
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
        var library = CSharpCompilation.Create(
            assemblyName: "Meziantou.Framework.Toml.SourceGeneration.Tests.SetsRequiredMembersPolyfillLibrary",
            syntaxTrees: [CSharpSyntaxTree.ParseText(librarySource, new CSharpParseOptions(LanguageVersion.Latest))],
            references: CreateReferences(),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var image = new MemoryStream();
        var emitResult = library.Emit(image);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));

        var source = """
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(Library.Model))]
            internal partial class Ctx : TomlSerializerContext { }
            """;

        var result = RunGeneratorTest(source, MetadataReference.CreateFromImage(image.ToArray()));

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var generatedSource = Assert.Single(result.GeneratedSources);
        Assert.Contains("new global::Library.Model()", generatedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Generator_PrivateConverterNextToANestedContext_Compiles()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework.Toml;
            using Meziantou.Framework.Toml.Serialization;

            public partial class Outer
            {
                private sealed class UpperConverter : TomlConverter<string>
                {
                    public override string? Read(TomlReader reader) => reader.GetString();
                    public override void Write(TomlWriter writer, string value) => writer.WriteStringValue(value.ToUpperInvariant());
                }

                private sealed class Model
                {
                    [TomlConverter(typeof(UpperConverter))]
                    public string? S { get; set; }
                }

                [TomlSerializable(typeof(Model))]
                private partial class Ctx : TomlSerializerContext { }
            }
            """;

        var diagnostics = RunGenerator(source);

        Assert.DoesNotContain(diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Generator_GenericRootWithNullableTypeArgument_CompilesWithoutWarnings()
    {
        var source = """
            #nullable enable
            using System.Collections.Generic;
            using Meziantou.Framework.Toml.Serialization;

            [TomlSerializable(typeof(G<string?>))]
            [TomlSerializable(typeof(Dictionary<string, List<string?>>))]
            internal partial class Ctx : TomlSerializerContext { }

            public class G<T>
            {
                public T Value { get; set; } = default!;
                public List<T> Items { get; set; } = [];
                public T? Maybe { get; set; }
                public Dictionary<string, T> Map { get; set; } = [];
            }
            """;

        var diagnostics = RunGenerator(source);

        Assert.DoesNotContain(diagnostics, d => d.Severity >= DiagnosticSeverity.Warning);
    }

    private static ImmutableArray<Diagnostic> RunGenerator(string source)
        => RunGeneratorTest(source).Diagnostics;

    private static GeneratorTestResult RunGeneratorTest(string source, MetadataReference? additionalReference = null, LanguageVersion languageVersion = LanguageVersion.Latest)
    {
        var parseOptions = new CSharpParseOptions(languageVersion);
        var syntaxTree = CSharpSyntaxTree.ParseText(source, parseOptions);
        var references = CreateReferences();
        if (additionalReference is not null)
        {
            references.Add(additionalReference);
        }

        var compilation = CSharpCompilation.Create(
            assemblyName: "Meziantou.Framework.Toml.SourceGeneration.Tests.Input",
            syntaxTrees: new[] { syntaxTree },
            references: references,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        IIncrementalGenerator generator = new TomlSerializerContextGenerator();
        var driver = CSharpGeneratorDriver.Create(generator).WithUpdatedParseOptions(parseOptions);
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var generatorDiagnostics);

        var inputSyntaxTrees = compilation.SyntaxTrees.ToHashSet();
        var generatedSources = driver.GetRunResult()
            .Results
            .SelectMany(static result => result.GeneratedSources)
            .Select(static generated => generated.SourceText.ToString())
            .ToImmutableArray();
        var outputDiagnostics = outputCompilation.GetDiagnostics();
        var generatedCodeWarnings = outputDiagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Warning &&
                        d.Location.SourceTree is { } tree &&
                        !inputSyntaxTrees.Contains(tree))
            .ToImmutableArray();

        if (!generatedCodeWarnings.IsDefaultOrEmpty)
        {
            Assert.Fail(
                "Generated code produced compiler warnings:" + Environment.NewLine +
                string.Join(Environment.NewLine, generatedCodeWarnings.Select(static d => d.ToString())));
        }

        return new GeneratorTestResult(generatorDiagnostics.Concat(outputDiagnostics).ToImmutableArray(), generatedSources);
    }

    private readonly record struct GeneratorTestResult(ImmutableArray<Diagnostic> Diagnostics, ImmutableArray<string> GeneratedSources);

    // Roslyn reuses the metadata and the assembly symbols only when the compilations share the same reference instances
    private static readonly Lazy<MetadataReference[]> DefaultReferences = new(CreateDefaultReferences);

    private static List<MetadataReference> CreateReferences() => [.. DefaultReferences.Value];

    private static MetadataReference[] CreateDefaultReferences()
    {
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var references = new List<MetadataReference>();

        void Add(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                return;
            }

            if (unique.Add(path))
            {
                references.Add(MetadataReference.CreateFromFile(path));
            }
        }

        // Prefer the trusted platform assemblies list to get a coherent reference set.
        var tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        if (tpa is { Length: > 0 } tpaValue)
        {
            foreach (var path in tpaValue.Split(Path.PathSeparator))
            {
                Add(path);
            }
        }
        else
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic)
                {
                    continue;
                }

                Add(assembly.Location);
            }
        }

        Add(typeof(object).Assembly.Location);
        Add(typeof(Enumerable).Assembly.Location);
        Add(typeof(List<>).Assembly.Location);
        Add(typeof(TomlSerializerContext).Assembly.Location);

        return [.. references];
    }
}
