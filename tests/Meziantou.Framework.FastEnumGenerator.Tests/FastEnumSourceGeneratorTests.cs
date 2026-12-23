#pragma warning disable MA0101 // String contains an implicit end of line character
#pragma warning disable CA5394 // Do not use insecure randomness
using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using TestUtilities;

namespace Meziantou.Framework.FastEnumGenerator.Tests;

public sealed class FastEnumSourceGeneratorTests
{
    [Fact]
    public async Task GenerateCoreFiles()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
            namespace Sample
            {
                public enum Color
                {
                    Blue,
                    Red,
                }
            }
            """;

        var (runResult, _) = await GenerateFiles(sourceCode);
        Assert.Empty(runResult.Diagnostics);
        Assert.HasCount(3, runResult.GeneratedTrees);
        var generatedTree = Assert.Single(runResult.GeneratedTrees, static tree => tree.FilePath.Contains("FastEnumExtensions.", StringComparison.Ordinal));
        Assert.Contains(runResult.GeneratedTrees, static tree => tree.FilePath.EndsWith("Microsoft.CodeAnalysis.EmbeddedAttribute.g.cs", StringComparison.Ordinal));
        Assert.Contains(runResult.GeneratedTrees, static tree => tree.FilePath.EndsWith("Meziantou.Framework.Annotations.FastEnumAttribute.g.cs", StringComparison.Ordinal));

        var generatedCode = (await generatedTree.GetRootAsync()).ToFullString();
        Assert.DoesNotContain("return useMetadata ? s_definedMetadataNames_", generatedCode);
        Assert.Contains("return s_names_", generatedCode);

        // Enum.Parse combines comma-separated names even when the enum has no [Flags] attribute.
        Assert.Contains("private static bool TryParseList_", generatedCode);
        Assert.DoesNotContain("s_parseTokenIsMetadata_", generatedCode);
        Assert.DoesNotContain("s_definedNames_", generatedCode);
    }

    [Fact]
    public async Task GenerateMetadataAwareMethods()
    {
        var sourceCode = """
            using System.ComponentModel.DataAnnotations;
            using System.ComponentModel;
            using System.Runtime.Serialization;

            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color), ExtensionMethodNamespace = "Sample.Generated")]

            namespace System.ComponentModel
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Field)]
                public sealed class DisplayNameAttribute : global::System.Attribute
                {
                    public DisplayNameAttribute(string displayName) { DisplayName = displayName; }
                    public string DisplayName { get; }
                }
            }

            namespace Sample
            {
                [System.Flags]
                public enum Color
                {
                    [Display(Name = "Blue metadata")]
                    Blue = 1,
                    [EnumMember(Value = "Red metadata")]
                    Red = 2,
                    [DisplayName("Green metadata")]
                    Green = 4,
                }
            }
            """;

        var generatedCode = await GenerateCode(sourceCode);
        Assert.Contains("namespace Sample.Generated", generatedCode);
        Assert.Contains("ToStringFast(this global::Sample.Color value, bool useMetadata)", generatedCode);
        Assert.Contains("HasFlagFast(this global::Sample.Color instance, global::Sample.Color flag)", generatedCode);
        Assert.Contains("static string? GetName(this global::Sample.Color instance)", generatedCode);
        Assert.Contains("\"Blue metadata\"", generatedCode);
        Assert.Contains("\"Red metadata\"", generatedCode);
        Assert.Contains("\"Green metadata\"", generatedCode);
        Assert.Contains("return (instance & flag) == flag;", generatedCode);
        Assert.Contains("var separatorIndex = global::System.MemoryExtensions.IndexOf(remaining, ',');", generatedCode);
        Assert.Contains("TryParseSingleMetadata_", generatedCode);
        Assert.Contains("IsNumericToken_", generatedCode);
        Assert.Contains("FormatFlagsName_", generatedCode);
    }

    [Fact]
    public async Task GenerateMetadataAwareMethods_ForEnumOfReferencedAssemblyWithInternalAttribute()
    {
        // DisplayNameAttribute cannot be applied to fields, so the library declares its own internal copy,
        // which the consuming compilation cannot resolve by name
        var librarySourceCode = """
            using System.ComponentModel.DataAnnotations;
            using System.Runtime.Serialization;

            namespace System.ComponentModel
            {
                [global::System.AttributeUsage(global::System.AttributeTargets.Field)]
                internal sealed class DisplayNameAttribute : global::System.Attribute
                {
                    public DisplayNameAttribute(string displayName) { DisplayName = displayName; }
                    public string DisplayName { get; }
                }
            }

            namespace Library
            {
                public enum Color
                {
                    [Display(Name = "Blue metadata")]
                    Blue = 1,
                    [EnumMember(Value = "Red metadata")]
                    Red = 2,
                    [System.ComponentModel.DisplayName("Green metadata")]
                    Green = 4,
                }
            }
            """;

        var parseOptions = CreateParseOptions(LanguageVersion.Preview, interceptorsEnabled: false);
        var libraryCompilation = (await CreateCompilation([CSharpSyntaxTree.ParseText(librarySourceCode, parseOptions)])).WithAssemblyName("Library");
        using var libraryStream = new MemoryStream();
        var libraryEmitResult = libraryCompilation.Emit(libraryStream);
        Assert.True(libraryEmitResult.Success, string.Join('\n', libraryEmitResult.Diagnostics));

        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Library.Color))]
            """;
        var compilation = (await CreateCompilation([CSharpSyntaxTree.ParseText(sourceCode, parseOptions)])).AddReferences(MetadataReference.CreateFromImage(libraryStream.ToArray()));

        GeneratorDriver driver = CreateDriver(parseOptions, interceptorsEnabled: false);
        var (runResult, _) = RunGenerator(ref driver, compilation);
        var generatedTree = Assert.Single(runResult.GeneratedTrees, static tree => tree.FilePath.Contains("FastEnumExtensions.", StringComparison.Ordinal));
        var generatedCode = (await generatedTree.GetRootAsync(XunitCancellationToken)).ToFullString();
        Assert.Contains("\"Blue metadata\"", generatedCode);
        Assert.Contains("\"Red metadata\"", generatedCode);
        Assert.Contains("\"Green metadata\"", generatedCode);
    }

    [Fact]
    public async Task GenerateCSharp14ExtensionMembers()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
            namespace Sample
            {
                public enum Color
                {
                    Blue,
                    Red,
                }
            }
            """;

        var generatedCode = await GenerateCode(sourceCode, LanguageVersion.Preview);
        Assert.Contains("extension(global::Sample.Color)", generatedCode);
        Assert.Contains("static global::Sample.Color Parse(string value, bool ignoreCase)", generatedCode);
        Assert.Contains("static global::System.ReadOnlySpan<string> GetNames(bool useMetadata)", generatedCode);
        Assert.Contains("static global::System.ReadOnlySpan<global::Sample.Color> GetValues()", generatedCode);
    }

    [Fact]
    public async Task DoNotGenerateCSharp14ExtensionMembersWhenDisabled()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
            namespace Sample
            {
                public enum Color
                {
                    Blue,
                    Red,
                }
            }
            """;

        var generatedCode = await GenerateCode(sourceCode, LanguageVersion.CSharp12);
        Assert.DoesNotContain("extension(global::Sample.Color)", generatedCode);
        Assert.DoesNotContain("GetNames(bool useMetadata)", generatedCode);
        Assert.DoesNotContain("GetValues()", generatedCode);
    }

    [Fact]
    public async Task AnalyzerReportsNonEnumType()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(string))]
            """;

        var diagnostics = await AnalyzeFiles(sourceCode);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("MFEG0001", diagnostic.Id);
        Assert.Contains("string", diagnostic.GetMessage());
    }

    [Fact]
    public async Task AnalyzerReportsNullType()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(null)]
            """;

        var diagnostics = await AnalyzeFiles(sourceCode);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("MFEG0001", diagnostic.Id);
        Assert.Contains("(null)", diagnostic.GetMessage());
    }

    [Fact]
    public async Task AnalyzerDoesNotReportForEnumType()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
            namespace Sample
            {
                public enum Color
                {
                    Blue,
                    Red,
                }
            }
            """;

        var diagnostics = await AnalyzeFiles(sourceCode);
        Assert.Empty(diagnostics);
    }

    public static TheoryData<string, string> AnalyzerRuleCases { get; } = new()
    {
        { "_ = Enum.Parse<Sample.Color>(\"Blue\", false);", "MFEG0002" },
        { "_ = Enum.TryParse<Sample.Color>(\"Blue\", out var parsed);", "MFEG0003" },
        { "_ = Enum.GetNames<Sample.Color>();", "MFEG0004" },
        { "_ = Enum.GetValues<Sample.Color>();", "MFEG0005" },
        { "_ = Enum.GetName(Sample.Color.Blue);", "MFEG0006" },
        { "_ = Enum.IsDefined(Sample.Color.Blue);", "MFEG0007" },
        { "_ = Sample.Color.Blue.ToString();", "MFEG0008" },
    };

    [Theory]
    [MemberData(nameof(AnalyzerRuleCases))]
    public async Task AnalyzerReportsFastEnumApis(string invocation, string expectedDiagnosticId)
    {
        var sourceCode = CreateAnalyzerSource(invocation, useFastEnumAttribute: true);
        var diagnostics = await AnalyzeFiles(sourceCode);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(expectedDiagnosticId, diagnostic.Id);
    }

    [Fact]
    public async Task AnalyzerDoesNotReportEnumApisForNonFastEnum()
    {
        var sourceCode = CreateAnalyzerSource("_ = Enum.Parse<Sample.Color>(\"Blue\", false);", useFastEnumAttribute: false);
        var diagnostics = await AnalyzeFiles(sourceCode);
        Assert.Empty(diagnostics);
    }

    public static TheoryData<string, string, string> CodeFixCases { get; } = new()
    {
        { "_ = Enum.Parse<Sample.Color>(\"Blue\", false);", "MFEG0002", "global::Sample.Color.Parse(\"Blue\", false)" },
        { "_ = Enum.TryParse<Sample.Color>(\"Blue\", out var parsed);", "MFEG0003", "global::Sample.Color.TryParse(\"Blue\", ignoreCase: false, out var parsed)" },
        { "_ = Enum.GetNames<Sample.Color>();", "MFEG0004", "global::Sample.Color.GetNames(useMetadata: false)" },
        { "_ = Enum.GetValues<Sample.Color>();", "MFEG0005", "global::Sample.Color.GetValues()" },
        { "_ = Enum.GetName(Sample.Color.Blue);", "MFEG0006", "Sample.Color.Blue.GetName()" },
        { "_ = Enum.IsDefined(Sample.Color.Blue);", "MFEG0007", "global::Sample.Color.IsDefinedFast(Sample.Color.Blue)" },
        { "_ = Sample.Color.Blue.ToString();", "MFEG0008", "Sample.Color.Blue.ToStringFast()" },
    };

    [Theory]
    [MemberData(nameof(CodeFixCases))]
    public async Task CodeFixRewritesFastEnumApis(string invocation, string expectedDiagnosticId, string expectedInvocation)
    {
        var sourceCode = CreateCodeFixSource(invocation);
        var result = await ApplyCodeFixAsync(sourceCode, expectedDiagnosticId);
        Assert.Contains(expectedInvocation, result.FixedSource);
        Assert.Empty(result.CompilationErrors);
    }

    [Fact]
    public async Task AnalyzerDoesNotReportUnrelatedSystemEnumApis()
    {
        // FastEnumMethodKind.Parse used to be the enum's default value, so every unrecognized
        // System.Enum method was classified as Enum.Parse.
        var sourceCode = CreateAnalyzerSource("""
                        _ = Enum.GetUnderlyingType(typeof(Sample.Color));
                        _ = Enum.Format(typeof(Sample.Color), Sample.Color.Blue, "G");
                        _ = Enum.ToObject(typeof(Sample.Color), 1);
                        _ = Enum.GetValuesAsUnderlyingType(typeof(Sample.Color));
            """, useFastEnumAttribute: true);

        var diagnostics = await AnalyzeFiles(sourceCode);
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("_ = Enum.Parse<Sample.Color>(\"Blue\", false);")]
    [InlineData("_ = Enum.TryParse<Sample.Color>(\"Blue\", out var parsed);")]
    [InlineData("_ = Enum.GetNames<Sample.Color>();")]
    [InlineData("_ = Enum.GetValues<Sample.Color>();")]
    [InlineData("_ = Enum.IsDefined(Sample.Color.Blue);")]
    public async Task AnalyzerDoesNotReportExtensionMemberRulesBelowCSharp14(string invocation)
    {
        // Those members are only generated when the compilation supports extension members.
        var sourceCode = CreateAnalyzerSource(invocation, useFastEnumAttribute: true);
        var diagnostics = await AnalyzeFiles(sourceCode, LanguageVersion.CSharp12);
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("_ = Enum.GetName(Sample.Color.Blue);", "MFEG0006")]
    [InlineData("_ = Sample.Color.Blue.ToString();", "MFEG0008")]
    public async Task AnalyzerStillReportsInstanceExtensionRulesBelowCSharp14(string invocation, string expectedDiagnosticId)
    {
        var sourceCode = CreateAnalyzerSource(invocation, useFastEnumAttribute: true);
        var diagnostics = await AnalyzeFiles(sourceCode, LanguageVersion.CSharp12);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(expectedDiagnosticId, diagnostic.Id);
    }

    [Fact]
    public async Task AnalyzerReportsEnumWithoutMembers()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Empty))]
            namespace Sample
            {
                public enum Empty
                {
                }
            }
            """;

        var diagnostics = await AnalyzeFiles(sourceCode);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("MFEG0009", diagnostic.Id);
    }

    [Fact]
    public async Task AnalyzerDoesNotSuggestMembersForEnumWithoutMembers()
    {
        // Nothing is generated for an empty enum, so the invocation rules must stay quiet.
        var sourceCode = """
            using System;
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Empty))]
            namespace Sample
            {
                public enum Empty
                {
                }

                public static class TestClass
                {
                    public static void M()
                    {
                        _ = default(Empty).ToString();
                    }
                }
            }
            """;

        var diagnostics = await AnalyzeFiles(sourceCode);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("MFEG0009", diagnostic.Id);
    }

    [Fact]
    public async Task DuplicateFastEnumAttributeGeneratesASingleClass()
    {
        // Emitting the enum twice makes every call site ambiguous (CS0121).
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
            namespace Sample
            {
                public enum Color
                {
                    Blue,
                    Red,
                }

                public static class TestClass
                {
                    public static string M() => Color.Blue.ToStringFast();
                }
            }
            """;

        var (runResult, _) = await GenerateFiles(sourceCode);
        var generatedTrees = runResult.GeneratedTrees.Where(static tree => tree.FilePath.Contains("FastEnumExtensions.", StringComparison.Ordinal)).ToArray();
        _ = Assert.Single(generatedTrees);
    }

    [Fact]
    public async Task KeywordNamedMembersGenerateCompilableCode()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Keywords))]
            namespace Sample
            {
                public enum Keywords
                {
                    @class,
                    @new,
                    @event,
                }
            }
            """;

        // GenerateFiles asserts the resulting compilation emits successfully.
        var generatedCode = await GenerateCode(sourceCode);
        Assert.Contains("global::Sample.Keywords.@class", generatedCode);
    }

    [Fact]
    public async Task KeywordNamedNamespaceGeneratesCompilableCode()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(@class.@int.@event))]
            namespace @class.@int
            {
                public enum @event
                {
                    @class,
                    B,
                }
            }

            namespace Usage
            {
                using @class.@int;

                public static class Consumer
                {
                    public static string Get() => @event.@class.ToStringFast();
                }
            }
            """;

        // GenerateFiles asserts the resulting compilation emits successfully.
        var generatedCode = await GenerateCode(sourceCode);
        Assert.Contains("namespace @class.@int", generatedCode);
    }

    [Fact]
    public async Task KeywordNamedExtensionMethodNamespaceGeneratesCompilableCode()
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color), ExtensionMethodNamespace = "Sample.@class.int")]
            namespace Sample
            {
                public enum Color
                {
                    Blue,
                    Red,
                }
            }
            """;

        // GenerateFiles asserts the resulting compilation emits successfully.
        var generatedCode = await GenerateCode(sourceCode);
        Assert.Contains("namespace Sample.@class.@int", generatedCode);
    }

    [Fact]
    public async Task DoesNotEmitSpanApisOrUnusedArraysBelowCSharp14()
    {
        // A netstandard2.0 consumer has no ReadOnlySpan<char>, and the parse tables are unused there.
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
            namespace Sample
            {
                public enum Color
                {
                    Blue,
                    Red,
                }
            }
            """;

        var generatedCode = await GenerateCode(sourceCode, LanguageVersion.CSharp12);
        Assert.DoesNotContain("ReadOnlySpan", generatedCode);
        Assert.DoesNotContain("s_parseTokens_", generatedCode);
        Assert.DoesNotContain("s_values_", generatedCode);
    }

    [Fact]
    public async Task GeneratedClassNameIsStableWhenAnotherEnumIsAdded()
    {
        // A positional suffix would rename the class and break assemblies already compiled against it.
        var singleEnum = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
            namespace Sample
            {
                public enum Color { Blue, Red }
            }
            """;
        var twoEnums = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Alpha))]
            namespace Sample
            {
                public enum Color { Blue, Red }
                public enum Alpha { X, Y }
            }
            """;

        var before = GetGeneratedClassName(await GenerateCodeForEnum(singleEnum, "Color"));
        var after = GetGeneratedClassName(await GenerateCodeForEnum(twoEnums, "Color"));
        Assert.Equal(before, after);

        static string GetGeneratedClassName(string generatedCode)
        {
            const string Marker = "static class ";
            var start = generatedCode.IndexOf(Marker, StringComparison.Ordinal);
            Assert.True(start >= 0, "The generated class name should be present.");
            start += Marker.Length;
            var end = generatedCode.IndexOfAny(['\r', '\n', ' '], start);
            return end < 0 ? generatedCode[start..] : generatedCode[start..end];
        }
    }

    [Theory]
    [InlineData("public", null, "public static class")]
    [InlineData("public", "IsPublic = false", "internal static class")]
    [InlineData("internal", null, "internal static class")]
    [InlineData("internal", "IsPublic = true", "internal static class")]
    public async Task IsPublicControlsGeneratedVisibility(string enumVisibility, string? attributeArgument, string expectedDeclaration)
    {
        var arguments = attributeArgument is null ? "" : ", " + attributeArgument;
        var sourceCode = $$"""
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color){{arguments}})]
            namespace Sample
            {
                {{enumVisibility}} enum Color { Blue, Red }
            }
            """;

        var generatedCode = await GenerateCode(sourceCode);
        Assert.Contains(expectedDeclaration, generatedCode);
    }

    [Fact]
    public async Task VisibilityIsComputedPerEnumNotPerNamespace()
    {
        // A public enum in the namespace must not make the internal enum's class public.
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.PublicColor))]
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.InternalColor))]
            namespace Sample
            {
                public enum PublicColor { Blue, Red }
                internal enum InternalColor { Cyan, Magenta }
            }
            """;

        var internalCode = await GenerateCodeForEnum(sourceCode, "InternalColor");
        Assert.Contains("internal static class", internalCode);
        Assert.DoesNotContain("public static class", internalCode);
    }

    [Theory]
    [InlineData("string[] names = Enum.GetNames<Sample.Color>();", "MFEG0004")]
    [InlineData("Sample.Color[] values = Enum.GetValues<Sample.Color>();", "MFEG0005")]
    [InlineData("System.Collections.Generic.IEnumerable<string> names = Enum.GetNames<Sample.Color>();", "MFEG0004")]
    public async Task CodeFixIsNotOfferedWhenSpanResultIsNotAssignable(string invocation, string diagnosticId)
    {
        // The generated members return ReadOnlySpan<T>, which does not convert to an array or IEnumerable.
        var sourceCode = CreateCodeFixSource(invocation);
        Assert.False(await IsCodeFixOfferedAsync(sourceCode, diagnosticId));
    }

    [Theory]
    [InlineData("foreach (var name in Enum.GetNames<Sample.Color>()) { _ = name; }", "MFEG0004")]
    [InlineData("_ = Enum.GetNames<Sample.Color>().Length;", "MFEG0004")]
    public async Task CodeFixIsOfferedWhenSpanResultIsUsable(string invocation, string diagnosticId)
    {
        var sourceCode = CreateCodeFixSource(invocation);
        var result = await ApplyCodeFixAsync(sourceCode, diagnosticId);
        Assert.Empty(result.CompilationErrors);
    }

    [Fact]
    public async Task CodeFixAddsUsingForExtensionMethodNamespace()
    {
        var sourceCode = CreateCodeFixSource("_ = Sample.Color.Blue.ToString();", extensionMethodNamespace: "Sample.Extensions");
        var result = await ApplyCodeFixAsync(sourceCode, "MFEG0008");
        Assert.Contains("using Sample.Extensions;", result.FixedSource);
        Assert.Empty(result.CompilationErrors);
    }

    [Theory]
    [InlineData("_ = Enum.IsDefined(typeof(Sample.Color), \"Blue\");")]
    [InlineData("object boxed = 1; _ = Enum.IsDefined(typeof(Sample.Color), boxed);")]
    public async Task CodeFixIsNotOfferedForIsDefinedWithNonEnumArgument(string invocation)
    {
        // Enum.IsDefined(Type, object) also accepts a member name or a boxed underlying value.
        var sourceCode = CreateCodeFixSource(invocation);
        Assert.False(await IsCodeFixOfferedAsync(sourceCode, "MFEG0007"));
    }

    [Fact]
    public async Task CodeFixParenthesizesTheReceiverForGetName()
    {
        var sourceCode = CreateCodeFixSource("_ = Enum.GetName(Sample.Color.Blue | Sample.Color.Red);");
        var result = await ApplyCodeFixAsync(sourceCode, "MFEG0006");
        Assert.Contains("(Sample.Color.Blue | Sample.Color.Red).GetName()", result.FixedSource);
        Assert.Empty(result.CompilationErrors);
    }

    [Theory]
    [InlineData("netstandard2.0", false, false)]
    [InlineData("netstandard2.0+System.Memory", true, false)]
    [InlineData("net472", false, false)]
    [InlineData("netstandard2.1", true, false)]
    [InlineData("net5.0", true, false)]
    [InlineData("net6.0", true, true)]
    public async Task GeneratesTheStaticMembersSupportedByTheFramework(string framework, bool expectedSpanResults, bool expectedParse)
    {
        var sourceCode = """
            using System;
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Access))]
            namespace Sample
            {
                public enum Color { Blue, Red }

                [Flags]
                public enum Access { None = 0, Read = 1, Write = 2 }

                public static class TestClass
                {
                    public static void M()
                    {
                        _ = Color.IsDefinedFast(Color.Blue);
                        _ = Color.Blue.ToString();
                        _ = Enum.Parse(typeof(Color), "Blue");
                        _ = Enum.TryParse<Color>("Blue", out var _);
                        _ = Enum.GetNames(typeof(Color));
                        _ = Enum.GetValues(typeof(Color));
                        _ = Enum.IsDefined(typeof(Color), Color.Blue);
                    }
                }
            }
            """;

        // GenerateFiles asserts the resulting compilation emits successfully.
        foreach (var interceptorsEnabled in (bool[])[false, true])
        {
            var (runResult, _) = await GenerateFiles(sourceCode, LanguageVersion.CSharp14, interceptorsEnabled, framework);
            foreach (var tree in runResult.GeneratedTrees.Where(static tree => tree.FilePath.Contains("FastEnumExtensions.", StringComparison.Ordinal)))
            {
                var generatedCode = (await tree.GetRootAsync(XunitCancellationToken)).ToFullString();
                Assert.Contains("static bool IsDefinedFast(", generatedCode);
                Assert.Equal(expectedSpanResults, generatedCode.Contains("GetNames(bool useMetadata)", StringComparison.Ordinal));
                Assert.Equal(expectedSpanResults, generatedCode.Contains("GetValues()", StringComparison.Ordinal));
                Assert.Equal(expectedParse, generatedCode.Contains(" Parse(string value, bool ignoreCase)", StringComparison.Ordinal));
                Assert.Equal(expectedParse, generatedCode.Contains(" TryParse(string? value, bool ignoreCase, ", StringComparison.Ordinal));
            }
        }

        // The analyzer only suggests the members that exist.
        List<string> expectedDiagnosticIds = ["MFEG0007", "MFEG0008"];
        if (expectedSpanResults)
        {
            expectedDiagnosticIds.InsertRange(0, ["MFEG0004", "MFEG0005"]);
        }

        if (expectedParse)
        {
            expectedDiagnosticIds.InsertRange(0, ["MFEG0002", "MFEG0003"]);
        }

        var diagnostics = await AnalyzeFiles(sourceCode, LanguageVersion.CSharp14, framework);
        Assert.Equal(expectedDiagnosticIds, diagnostics.Select(static diagnostic => diagnostic.Id));
    }

    [Theory]
    [InlineData(LanguageVersion.CSharp7_3, "netstandard2.0")]
    [InlineData(LanguageVersion.CSharp7_3, "net472")]
    [InlineData(LanguageVersion.CSharp7_3, "netstandard2.1")]
    [InlineData(LanguageVersion.CSharp7_3, "net10.0")]
    [InlineData(LanguageVersion.CSharp8, "netstandard2.1")]
    [InlineData(LanguageVersion.CSharp9, "net5.0")]
    [InlineData(LanguageVersion.CSharp13, "net10.0")]
    [InlineData(LanguageVersion.CSharp14, "net472")]
    public async Task GeneratedCodeCompilesWithOldLanguageVersions(LanguageVersion languageVersion, string framework)
    {
        // GenerateFiles asserts the resulting compilation emits successfully.
        _ = await GenerateFiles("public class Sample { }", languageVersion, framework: framework);

        var generatedCode = await GenerateCodeForEnum("""
            using System;
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Access), IsPublic = false, ExtensionMethodNamespace = "Sample.Extensions")]
            namespace Sample
            {
                public enum Color { [System.Runtime.Serialization.EnumMember(Value = "blue")] Blue, Red }

                [Flags]
                public enum Access { None = 0, Read = 1, View = 1, [System.Runtime.Serialization.EnumMember(Value = "write")] Write = 2 }
            }
            """, "Access", languageVersion, framework);
        Assert.Equal(languageVersion >= LanguageVersion.CSharp8, generatedCode.Contains("#nullable enable", StringComparison.Ordinal));
        Assert.Equal(framework is not ("netstandard2.0" or "net472"), generatedCode.Contains("string.Create(", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EnumRegisteredInTwoNamespacesGeneratesAClassInEach()
    {
        var sourceCode = """
            using System;
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color), ExtensionMethodNamespace = "First")]
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color), ExtensionMethodNamespace = "Second")]
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Other))]
            namespace Sample
            {
                public enum Color { Red }
                public enum Other { A }
            }

            namespace UsageFirst
            {
                using First;
                public static class C { public static string M() => Sample.Color.Red.ToStringFast(); }
            }

            namespace UsageSecond
            {
                using Second;
                public static class C { public static string M() => Sample.Color.Red.ToStringFast() + Sample.Color.Red.ToString(); }
            }
            """;

        // GenerateFiles asserts there is no diagnostic, and that the resulting compilation emits successfully.
        var (runResult, _) = await GenerateFiles(sourceCode, interceptorsEnabled: true);
        Assert.HasCount(4, runResult.GeneratedTrees.Where(static tree => tree.FilePath.Contains("FastEnumExtensions.", StringComparison.Ordinal)));
        _ = Assert.Single(runResult.GeneratedTrees, static tree => tree.FilePath.Contains("FastEnumInterceptors", StringComparison.Ordinal));

        // One of the namespaces is in scope, so the code fix does not import another one
        var result = await ApplyCodeFixAsync(sourceCode, "MFEG0008");
        Assert.DoesNotContain("using First;\nusing", result.FixedSource.ReplaceLineEndings("\n"));
        Assert.Empty(result.CompilationErrors);
    }

    [Theory]
    [InlineData("global using Second;", null)]
    [InlineData("global using global::Second;", null)]
    [InlineData("global using S = Second;", "First")]
    [InlineData("global using static Second.Helper;", "First")]
    [InlineData("using Second;", "First")]
    [InlineData("", "First")]
    public async Task CodeFixUsesTheGlobalUsingsOfTheOtherFiles(string otherFile, string? expectedNamespace)
    {
        var sourceCode = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color), ExtensionMethodNamespace = "First")]
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color), ExtensionMethodNamespace = "Second")]
            namespace Sample
            {
                public enum Color { Red }
            }

            namespace Second
            {
                public static class Helper { }
            }

            namespace Usage
            {
                public static class C { public static string M() => Sample.Color.Red.ToString(); }
            }
            """;

        var result = await ApplyCodeFixAsync(sourceCode, "MFEG0008", otherFile: otherFile);
        Assert.Empty(result.CompilationErrors);
        Assert.Contains("Sample.Color.Red.ToStringFast()", result.FixedSource);
        Assert.Equal(expectedNamespace is not null, result.FixedSource.Contains("using ", StringComparison.Ordinal));
        if (expectedNamespace is not null)
        {
            Assert.StartsWith("using " + expectedNamespace + ";", result.FixedSource);
        }
    }

    [Theory]
    [InlineData("using Extensions;")]
    [InlineData("using global::Sample.Extensions;")]
    [InlineData("using Sample . Extensions;")]
    public async Task CodeFixRecognizesTheImportsThatAreNotWrittenLikeTheNamespace(string usingDirective)
    {
        var sourceCode = $$"""
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color), ExtensionMethodNamespace = "Sample.Extensions")]
            namespace Sample
            {
                {{usingDirective}}

                public enum Color { Red }
                public static class C { public static string M() => Color.Red.ToString(); }
            }
            """;

        var result = await ApplyCodeFixAsync(sourceCode, "MFEG0008");
        Assert.Empty(result.CompilationErrors);
        Assert.StartsWith("[assembly:", result.FixedSource);
    }

    [Theory]
    [InlineData("protected internal enum Color { Blue, Red }")]
    [InlineData("internal enum Color { Blue, Red }")]
    public async Task EnumThatIsNotPublicGeneratesAnInternalClass(string declaration)
    {
        // The signatures of a public class cannot use the enum (CS0050, CS0051).
        var generatedCode = await GenerateCode($$"""
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Container.Color), IsPublic = true)]
            namespace Sample
            {
                public class Container
                {
                    {{declaration}}
                }
            }
            """);
        Assert.Contains("internal static class", generatedCode);
        Assert.DoesNotContain("public static", generatedCode);
    }

    [Theory]
    [InlineData("file enum Invalid { A }", "Invalid")]
    [InlineData("file class Container { public enum Invalid { A } }", "Container.Invalid")]
    [InlineData("public class Container<T> { public enum Invalid { A } }", "Container<>.Invalid")]
    public async Task EnumThatTheGeneratedCodeCannotReferenceIsReported(string declaration, string typeName)
    {
        var sourceCode = $$"""
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof({{typeName}}))]
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Color))]
            {{declaration}}
            public enum Color { Blue }
            """;

        // GenerateCode asserts the other enum is generated, and that the resulting compilation emits successfully.
        Assert.Contains("global::Color", await GenerateCode(sourceCode));
        var diagnostic = Assert.Single(await AnalyzeFiles(sourceCode));
        Assert.Equal("MFEG0001", diagnostic.Id);
        Assert.Equal(0, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Fact]
    public async Task FileLocalEnumIsNotInterceptedAsTheRegisteredEnumWithTheSameName()
    {
        var parseOptions = CreateParseOptions(LanguageVersion.Preview, interceptorsEnabled: true);
        var compilation = await CreateCompilation(
        [
            CSharpSyntaxTree.ParseText("""
                [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Color))]
                public enum Color { Blue }
                """, parseOptions, path: "Public.cs"),
            CSharpSyntaxTree.ParseText("""
                file enum Color { Red }
                public static class C { public static string M() => Color.Red.ToString() + System.Enum.GetName(Color.Red); }
                """, parseOptions, path: "File.cs"),
        ]);
        GeneratorDriver driver = CreateDriver(parseOptions, interceptorsEnabled: true);
        var (runResult, _) = RunGenerator(ref driver, compilation);
        Assert.DoesNotContain(runResult.GeneratedTrees, static tree => tree.FilePath.Contains("FastEnumInterceptors", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("my ns")]
    [InlineData("Foo-Bar")]
    [InlineData("Foo..Bar")]
    [InlineData("Foo.")]
    [InlineData("1Foo")]
    [InlineData("@")]
    [InlineData(" ")]
    [InlineData("A; class B { }")]
    public async Task InvalidExtensionMethodNamespaceIsReported(string extensionMethodNamespace)
    {
        var sourceCode = $$"""
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color), ExtensionMethodNamespace = "{{extensionMethodNamespace}}")]
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Other))]
            namespace Sample
            {
                public enum Color { Blue }
                public enum Other { A }
                public static class C { public static string M() => Color.Blue.ToString(); }
            }
            """;

        // GenerateCode asserts the other enum is generated, and that the resulting compilation emits successfully.
        Assert.Contains("global::Sample.Other", await GenerateCode(sourceCode));

        // The analyzer does not suggest the members that do not exist.
        var diagnostic = Assert.Single(await AnalyzeFiles(sourceCode));
        Assert.Equal("MFEG0010", diagnostic.Id);
        Assert.Contains("'" + extensionMethodNamespace + "'", diagnostic.GetMessage());
        Assert.Equal(0, diagnostic.Location.GetLineSpan().StartLinePosition.Line);
    }

    [Theory]
    [InlineData("int", "-2147483648", "5")]
    [InlineData("long", "-9223372036854775808", "9223372036854775807")]
    [InlineData("ulong", "0", "18446744073709551615")]
    [InlineData("sbyte", "-128", "127")]
    public async Task ObsoleteMembersWithErrorAreFormattedAndParsed(string underlyingType, string first, string second)
    {
        // The generated code cannot name these members (CS0619).
        foreach (var flags in (string[])["", "[Flags]"])
        {
            var type = await CompileAndLoadEnum($$"""
                using System;
                [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
                namespace Sample
                {
                    {{flags}}
                    public enum Color : {{underlyingType}}
                    {
                        [Obsolete("message", error: true)] First = {{first}},
                        [Obsolete("message", true)] Second = {{second}},
                        [Obsolete("message")] Third = 1,
                        Fourth = 2,
                    }
                }
                """);
            AssertSameAsSystemEnum(type, Enum.GetValues(type).Cast<object>());
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task RandomEnumsHaveTheResultsOfSystemEnum(int seed)
    {
        // The name of a value that has several names depends on implementation details of the runtime: the algorithm that
        // sorts the members, which is not stable, and the one that finds a value, which depends on the number of members.
        const int EnumCount = 40;
        string[] underlyingTypes = ["byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong"];
        var random = new Random(seed);
        var sourceCode = new StringBuilder();
        for (var i = 0; i < EnumCount; i++)
        {
            sourceCode.AppendLine(CultureInfo.InvariantCulture, $"[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.E{i}))]");
        }

        sourceCode.AppendLine("namespace Sample {");
        for (var i = 0; i < EnumCount; i++)
        {
            var underlyingType = underlyingTypes[random.Next(underlyingTypes.Length)];
            var isSigned = underlyingType is "sbyte" or "short" or "int" or "long";
            var isFlags = random.Next(3) != 0;
            var memberCount = random.Next(3) switch
            {
                0 => random.Next(1, 5),
                1 => random.Next(5, 20),
                _ => random.Next(20, 80),
            };

            sourceCode.AppendLine(isFlags ? "[System.Flags]" : "");
            sourceCode.AppendLine(CultureInfo.InvariantCulture, $"public enum E{i} : {underlyingType} {{");
            for (var j = 0; j < memberCount; j++)
            {
                var value = isFlags && random.Next(4) != 0 ? 1 << random.Next(7) : random.Next(isSigned ? -20 : 0, 120);
                sourceCode.AppendLine(CultureInfo.InvariantCulture, $"M{j} = {value},");
            }

            sourceCode.AppendLine("}");
        }

        sourceCode.AppendLine("}");

        var assembly = await CompileAndLoad(sourceCode.ToString());
        for (var i = 0; i < EnumCount; i++)
        {
            var type = assembly.GetType(string.Create(CultureInfo.InvariantCulture, $"Sample.E{i}"), throwOnError: true)!;
            AssertSameAsSystemEnum(type, Enumerable.Range(0, 128).Select(value => Enum.ToObject(type, value)).Concat(Enumerable.Range(-20, 20).Select(value => Enum.ToObject(type, value))));
        }
    }

    [Theory]
    [InlineData("netstandard2.0")]
    [InlineData("netstandard2.1")]
    public async Task FlagsAreFormattedLikeSystemEnumOnOldFrameworks(string framework)
    {
        // string.Create does not exist in .NET Standard 2.0
        var assembly = await CompileAndLoad("""
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Access))]
            namespace Sample
            {
                [System.Flags]
                public enum Access { None = 0, Read = 1, View = 1, Write = 2, Execute = 4, All = 15 }
            }
            """, LanguageVersion.CSharp7_3, framework);
        var type = assembly.GetType("Sample.Access", throwOnError: true)!;
        var generatedType = Assert.Single(assembly.GetTypes(), static type => type.Name.StartsWith("FastEnumExtensions_", StringComparison.Ordinal));
        var toStringFast = generatedType.GetMethod("ToStringFast", [type])!;
        for (var i = 0; i < 20; i++)
        {
            var value = Enum.ToObject(type, i);
            Assert.Equal(value.ToString(), toStringFast.Invoke(obj: null, [value]));
        }
    }

    private static async Task<Assembly> CompileAndLoad(string sourceCode, LanguageVersion languageVersion = LanguageVersion.Preview, string framework = "net10.0")
    {
        var (_, compilation) = await GenerateFiles(sourceCode, languageVersion, framework: framework);
        using var stream = new MemoryStream();
        var emitResult = compilation.Emit(stream);
        Assert.True(emitResult.Success, string.Join('\n', emitResult.Diagnostics));

        stream.Position = 0;
        return new AssemblyLoadContext(name: null, isCollectible: true).LoadFromStream(stream);
    }

    private static async Task<Type> CompileAndLoadEnum(string sourceCode)
    {
        return (await CompileAndLoad(sourceCode)).GetType("Sample.Color", throwOnError: true)!;
    }

    private static void AssertSameAsSystemEnum(Type enumType, IEnumerable<object> values)
    {
        var generatedType = Assert.Single(enumType.Assembly.GetTypes(), type => type.Name.StartsWith("FastEnumExtensions_Sample_" + enumType.Name + "_", StringComparison.Ordinal));
        object? Invoke(string name, params object?[] arguments)
        {
            var method = Assert.Single(generatedType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static), method => method.Name == name && method.GetParameters().Length == arguments.Length);
            return method.Invoke(obj: null, arguments);
        }

        var nameSuffix = generatedType.Name["FastEnumExtensions".Length..];
        object? GetField(string name) => generatedType.GetField(name + nameSuffix, BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(obj: null);

        var names = Enum.GetNames(enumType);
        Assert.Equal(names, (string[])GetField("s_names")!);
        Assert.Equal(Enum.GetValues(enumType).Cast<object>(), ((Array)GetField("s_values")!).Cast<object>());

        foreach (var value in values)
        {
            Assert.Equal(value.ToString(), Invoke("ToStringFast", value));
            Assert.Equal(value.ToString(), Invoke("ToStringFast", value, true));
            Assert.Equal(Enum.GetName(enumType, value), Invoke("GetName", value));
            Assert.Equal(Enum.IsDefined(enumType, value), Invoke("IsDefinedCore" + nameSuffix, value));
        }

        var tryParse = enumType.Assembly.GetType(generatedType.FullName!)!.GetMethods(BindingFlags.Public | BindingFlags.Static).Single(static method => method.Name == "TryParse" && method.GetParameters() is [{ ParameterType: var type }, _, _] && type == typeof(string));
        foreach (var name in names)
        {
            object?[] arguments = [name, false, null];
            Assert.Equal(true, tryParse.Invoke(obj: null, arguments));
            Assert.Equal(Enum.Parse(enumType, name), arguments[2]);
        }
    }

    [Theory]
    [InlineData("System.Linq.Expressions.Expression<Func<Sample.Color, string>> e = x => x.ToString();")]
    [InlineData("System.Linq.Expressions.Expression<Func<Sample.Color, string>> e = x => Enum.GetName(x);")]
    [InlineData("System.Linq.Expressions.Expression<Func<string, Sample.Color>> e = x => Enum.Parse<Sample.Color>(x, true);")]
    [InlineData("System.Linq.Expressions.Expression<Func<int>> e = () => Enum.GetNames<Sample.Color>().Length;")]
    [InlineData("System.Linq.Expressions.Expression<Func<int>> e = () => Enum.GetValues<Sample.Color>().Length;")]
    [InlineData("System.Linq.Expressions.Expression<Func<Sample.Color, bool>> e = x => Enum.IsDefined(x);")]
    [InlineData("System.Linq.Expressions.Expression<Func<Sample.Color, Func<string>>> e = x => () => x.ToString();")]
    [InlineData("System.Linq.Expressions.LambdaExpression e = (Sample.Color x) => x.ToString();")]
    [InlineData("System.Linq.Expressions.Expression e = (Sample.Color x) => x.ToString();")]
    [InlineData("_ = System.Linq.Queryable.Where(System.Linq.Queryable.AsQueryable(new Sample.Color[0]), x => x.ToString() == \"Blue\");")]
    public async Task CallsInExpressionTreesAreNotReportedNorIntercepted(string statement)
    {
        var sourceCode = CreateAnalyzerSource(statement, useFastEnumAttribute: true);
        Assert.Empty(await AnalyzeFiles(sourceCode));
        Assert.Empty(await GetInterceptors(sourceCode));
    }

    [Theory]
    [InlineData("IQueryable", false)]
    [InlineData("IEnumerable", true)]
    public async Task CallsInQueryExpressionsAreInterceptedOnlyWhenTheyAreNotExpressionTrees(string collectionType, bool expected)
    {
        var sourceCode = $$"""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
            namespace Sample
            {
                public enum Color { Blue, Red }
                public static class TestClass
                {
                    public static object M({{collectionType}}<Color> items) =>
                        from item in items
                        where item.ToString() == "Blue"
                        orderby Enum.GetName(item)
                        select item.ToString();
                }
            }
            """;

        Assert.Equal(expected ? ["MFEG0006", "MFEG0008", "MFEG0008"] : [], (await AnalyzeFiles(sourceCode)).Select(static diagnostic => diagnostic.Id));
        Assert.Equal(expected, (await GetInterceptors(sourceCode)).Length > 0);
    }

    [Fact]
    public async Task CallsInDelegatesAreReportedAndIntercepted()
    {
        var sourceCode = CreateAnalyzerSource("Func<Sample.Color, string> f = x => x.ToString();", useFastEnumAttribute: true);
        Assert.Equal("MFEG0008", Assert.Single(await AnalyzeFiles(sourceCode)).Id);
        Assert.NotEmpty(await GetInterceptors(sourceCode));
    }

    private static async Task<string> GetInterceptors(string sourceCode)
    {
        var (runResult, _) = await GenerateFiles(sourceCode, interceptorsEnabled: true);
        var tree = runResult.GeneratedTrees.SingleOrDefault(static tree => tree.FilePath.Contains("FastEnumInterceptors", StringComparison.Ordinal));
        return tree is null ? "" : (await tree.GetRootAsync()).ToFullString();
    }

    [Theory]
    [InlineData("public static bool M(string text) => Enum.TryParse(text, true, out Color color);", "TryParse(text, true, out var color)")]
    [InlineData("public static bool M(string text) => Enum.TryParse(text, out Color color);", "TryParse(text, ignoreCase: false, out var color)")]
    [InlineData("public static bool M(string text) => Enum.TryParse(text, out Color _);", "TryParse(text, ignoreCase: false, out var _)")]
    [InlineData("public static bool M(string text) => Enum.TryParse<Color>(text, out _);", "TryParse(text, ignoreCase: false, out _)")]
    [InlineData("public static bool M(string text) { Color color; return Enum.TryParse(text, out color); }", "TryParse(text, ignoreCase: false, useMetadata: false, out color)")]
    [InlineData("static Color s_field; public static bool M(string text) => Enum.TryParse(text, true, out s_field);", "TryParse(text, true, useMetadata: false, out s_field)")]
    [InlineData("public static bool M(string text, Color[] items) => Enum.TryParse(text, ignoreCase: true, out items[0]);", "TryParse(text, ignoreCase: true, useMetadata: false, out items[0])")]
    [InlineData("public static bool M(ReadOnlySpan<char> text) => Enum.TryParse(text, true, out Color color);", "TryParse(text, true, out var color)")]
    [InlineData("public static bool M(string text) => Color.TryParse(text, true, out Color color);", "TryParse(text, true, out var color)")]
    [InlineData("public static bool M(string text, out Color color) => Color.TryParse(text, out color);", "TryParse(text, ignoreCase: false, useMetadata: false, out color)")]
    public async Task CodeFixOfTryParseCallsTheGeneratedMethod(string member, string expectedInvocation)
    {
        // Enum.TryParse<TEnum> is an inherited member of the enum, so it wins when the type of the out argument is known.
        var result = await ApplyCodeFixAsync(CreateCodeFixMemberSource(member), "MFEG0003");
        Assert.Contains("global::Sample.Color." + expectedInvocation, result.FixedSource);
        Assert.Empty(result.CompilationErrors);
        Assert.Empty(result.AnalyzerDiagnosticIds);
    }

    [Theory]
    [InlineData("string[] M() { var names = Enum.GetNames<Color>(); return names; }", "MFEG0004")]
    [InlineData("void M() { var names = Enum.GetNames<Color>(); object o = names; }", "MFEG0004")]
    [InlineData("void M() { object o = Enum.GetNames<Color>(); }", "MFEG0004")]
    [InlineData("int M() { var values = Enum.GetValues<Color>(); return values.Count(v => v == Color.Red); }", "MFEG0005")]
    [InlineData("void M() { var values = Enum.GetValues<Color>(); values[0] = Color.Red; }", "MFEG0005")]
    [InlineData("void M() { var values = Enum.GetValues<Color>(); (values[0], _) = (Color.Red, 0); }", "MFEG0005")]
    [InlineData("void M() { var values = Enum.GetValues<Color>(); values[0]++; }", "MFEG0005")]
    [InlineData("void M() { var values = Enum.GetValues<Color>(); values[0] |= Color.Red; }", "MFEG0005")]
    [InlineData("void M() { var values = Enum.GetValues<Color>(); ref var value = ref values[0]; }", "MFEG0005")]
    [InlineData("void M() { var values = Enum.GetValues<Color>(); System.Threading.Volatile.Write(ref System.Runtime.CompilerServices.Unsafe.As<Color, int>(ref values[0]), 1); }", "MFEG0005")]
    [InlineData("void M() { Enum.GetValues<Color>()[0] = Color.Red; }", "MFEG0005")]
    [InlineData("void M() { var names = Enum.GetNames<Color>(); names = null; }", "MFEG0004")]
    [InlineData("Color[] M() => Enum.GetValues<Color>()[1..];", "MFEG0005")]
    [InlineData("Color M(long index) => Enum.GetValues<Color>()[index];", "MFEG0005")]
    [InlineData("Func<int> M() { var names = Enum.GetNames<Color>(); return () => names.Length; }", "MFEG0004")]
    [InlineData("int M() { var names = Enum.GetNames<Color>(); return Local(); int Local() => names.Length; }", "MFEG0004")]
    [InlineData("object M(int[] items) { var names = Enum.GetNames<Color>(); return from item in items where item < names.Length select item; }", "MFEG0004")]
    [InlineData("async Task M() { var values = Enum.GetValues<Color>(); await Task.Yield(); Use(values.Length); }", "MFEG0005")]
    [InlineData("async Task M() { foreach (var value in Enum.GetValues<Color>()) { await Task.Yield(); } }", "MFEG0005")]
    [InlineData("async Task<Color> M(Task<int> index) => Enum.GetValues<Color>()[await index];", "MFEG0005")]
    [InlineData("async Task M(IAsyncEnumerable<int> items) { var values = Enum.GetValues<Color>(); await foreach (var item in items) { Use(values.Length); } }", "MFEG0005")]
    [InlineData("IEnumerable<string> M() { foreach (var name in Enum.GetNames<Color>()) { yield return name; } }", "MFEG0004")]
    [InlineData("void M() { var values = Enum.GetValues<Color>(); values[0].Clear(); }", "MFEG0005")]
    [InlineData("void M() { var values = Enum.GetValues<Color>(); (values[0]).Clear(); }", "MFEG0005")]
    [InlineData("void M() { Enum.GetValues<Color>()[0].Clear(); }", "MFEG0005")]
    [InlineData("void M() { var values = Enum.GetValues<Color>(); values[0].GenericClear(); }", "MFEG0005")]
    [InlineData("void M() { var values = Enum.GetValues<Color>(); values[0].BlockClear(); }", "MFEG0005")]
    [InlineData("int M() { var values = Enum.GetValues<Color>(); return values[0].WritableNumber; }", "MFEG0005")]
    public async Task CodeFixIsNotOfferedWhenASpanCannotReplaceTheArray(string member, string diagnosticId)
    {
        Assert.False(await IsCodeFixOfferedAsync(CreateCodeFixMemberSource("static void Use(int value) { } static " + member), diagnosticId));
    }

    [Theory]
    [InlineData("void M() { var names = Enum.GetNames<Color>(); for (var i = 0; i < names.Length; i++) { Use(names[i].Length); } }", "MFEG0004")]
    [InlineData("void M() { var names = Enum.GetNames<Color>(); foreach (var name in names) { Func<int> f = () => name.Length; } }", "MFEG0004")]
    [InlineData("Color M() { var values = Enum.GetValues<Color>(); return values[^1]; }", "MFEG0005")]
    [InlineData("(Color, Color) M() { var values = Enum.GetValues<Color>(); return (values[0], values[1]); }", "MFEG0005")]
    [InlineData("Func<int> M() => () => { var names = Enum.GetNames<Color>(); return names.Length; };", "MFEG0004")]
    [InlineData("async Task M() { Use(Enum.GetNames<Color>().Length); await Task.Yield(); }", "MFEG0004")]
    [InlineData("async Task M() { await Task.Yield(); Local(); static void Local() { foreach (var name in Enum.GetNames<Color>()) { } } }", "MFEG0004")]
    [InlineData("void M() { ReadOnlySpan<string> names = Enum.GetNames<Color>(); }", "MFEG0004")]
    [InlineData("readonly int s_length = Enum.GetNames<Color>()[0].Length;", "MFEG0004")]
    [InlineData("int M() { var values = Enum.GetValues<Color>(); return values[0].ByValue() + values[0].ByIn() + values[0].ByRefReadOnly() + values[0].Number + values[0].CompareTo(Color.Red); }", "MFEG0005")]
    public async Task CodeFixOfSpanResultsCompiles(string member, string diagnosticId)
    {
        var result = await ApplyCodeFixAsync(CreateCodeFixMemberSource("static void Use(int value) { } static " + member), diagnosticId);
        Assert.Empty(result.CompilationErrors);
        Assert.Empty(result.AnalyzerDiagnosticIds);
    }

    [Theory]
    [InlineData("Enum.GetName(/* why */ Color.Blue)", "MFEG0006", "/* why */ Color.Blue.GetName()")]
    [InlineData("Enum.GetName(Color.Blue /* why */)", "MFEG0006", "Color.Blue /* why */.GetName()")]
    [InlineData("Enum.GetName(Color.Blue // why\n)", "MFEG0006", "Color.Blue // why\n.GetName()")]
    [InlineData("Enum.GetName(\n// why\nColor.Blue)", "MFEG0006", "// why\nColor.Blue.GetName()")]
    [InlineData("/* before */ Enum /* a */ . /* b */ GetName(Color.Blue) /* after */", "MFEG0006", "/* before */ /* a */ /* b */ Color.Blue.GetName() /* after */")]
    [InlineData("Color.Blue.ToString /* a */ ( /* b */ )", "MFEG0008", "Color.Blue.ToStringFast /* a */ ( /* b */ )")]
    [InlineData("Enum.IsDefined(/* a */ typeof(Color), /* b */ Color.Blue)", "MFEG0007", "/* a */ /* b */ global::Sample.Color.IsDefinedFast(Color.Blue)")]
    [InlineData("Enum.Parse<Color>(/* a */ \"Blue\", /* b */ true)", "MFEG0002", "/* a */ global::Sample.Color.Parse(\"Blue\", /* b */ true)")]
    public async Task CodeFixKeepsTheComments(string expression, string diagnosticId, string expected)
    {
        var result = await ApplyCodeFixAsync(CreateCodeFixMemberSource("static object M() => " + expression + ";"), diagnosticId);
        Assert.Empty(result.CompilationErrors);
        Assert.Contains(RemoveWhitespace(expected), RemoveWhitespace(result.FixedSource));
        Assert.Equal(CountComments(expression), CountComments(result.FixedSource));

        static string RemoveWhitespace(string value) => string.Concat(value.Where(static c => !char.IsWhiteSpace(c)));
        static int CountComments(string value) => value.Split("/*").Length + value.Split("//").Length;
    }

    [Fact]
    public async Task CodeFixIsNotOfferedWhenTheCallContainsADirective()
    {
        Assert.False(await IsCodeFixOfferedAsync(CreateCodeFixMemberSource("static object M() => Enum.GetName(\n#pragma warning disable CS0618\nColor.Blue);"), "MFEG0006"));
    }

    [Theory]
    [InlineData("// Copyright header\n// License\n\n", "// Copyright header\n// License\n\nusing Sample.Extensions;\n\n")]
    [InlineData("// Copyright header\n", "// Copyright header\n\nusing Sample.Extensions;\n\n")]
    [InlineData("/* Copyright\n   header */\n\n", "/* Copyright\n   header */\n\nusing Sample.Extensions;\n\n")]
    [InlineData("// Header\n\n// About the attribute\n", "// Header\n\nusing Sample.Extensions;\n\n// About the attribute\n")]
    [InlineData("// Header\n\n#nullable enable\n", "// Header\n\nusing Sample.Extensions;\n\n#nullable enable\n")]
    [InlineData("#define A\n", "#define A\n\nusing Sample.Extensions;\n\n")]
    [InlineData("// Header\n\n#if !A\n#define B\n#endif\n", "// Header\n\n#if !A\n#define B\n#endif\n\nusing Sample.Extensions;\n\n")]
    [InlineData("", "using Sample.Extensions;\n\n")]
    public async Task CodeFixKeepsTheFileHeaderAtTheTop(string header, string expectedStart)
    {
        const string Code = """
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color), ExtensionMethodNamespace = "Sample.Extensions")]

            namespace Sample;

            public enum Color { Blue }

            public static class TestClass
            {
                public static string M() => Color.Blue.ToString();
            }
            """;
        var code = Code.ReplaceLineEndings("\n");
        var result = await ApplyCodeFixAsync(header + code, "MFEG0008");
        Assert.Empty(result.CompilationErrors);
        Assert.Equal(expectedStart + code.Replace("ToString()", "ToStringFast()", StringComparison.Ordinal), result.FixedSource);
    }

    private static string CreateCodeFixMemberSource(string member)
    {
        return $$"""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;

            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]

            namespace Sample
            {
                public enum Color
                {
                    Blue,
                    Red,
                }

                public static class ColorExtensions
                {
                    public static void Clear(this ref Color value) => value = default;
                    public static void GenericClear<T>(this ref T value) where T : struct => value = default;
                    public static int ByValue(this Color value) => (int)value;
                    public static int ByIn(this in Color value) => (int)value;
                    public static int ByRefReadOnly(this ref readonly Color value) => (int)value;

                    extension(ref Color value)
                    {
                        public void BlockClear() => value = default;
                        public int WritableNumber => (int)value;
                    }

                    extension(in Color value)
                    {
                        public int Number => (int)value;
                    }
                }

                public static class TestClass
                {
                    {{member}}
                }
            }
            """;
    }

    private static async Task<string> GenerateCodeForEnum(string sourceCode, string enumName, LanguageVersion languageVersion = LanguageVersion.Preview, string framework = "net10.0")
    {
        var (runResult, _) = await GenerateFiles(sourceCode, languageVersion, framework: framework);
        var generatedTree = Assert.Single(runResult.GeneratedTrees, tree => tree.FilePath.Contains("FastEnumExtensions.Sample_" + enumName + "_", StringComparison.Ordinal));
        return (await generatedTree.GetRootAsync()).ToFullString();
    }

    private const string InterceptorsNamespace = "Meziantou.Framework.Annotations.FastEnumInterceptors";

    private const string InterceptorSource = """
        using System;
        [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
        namespace Sample
        {
            [Flags]
            public enum Color { None = 0, Blue = 1, Red = 2 }

            public static class TestClass
            {
                public static void M()
                {
                    _ = Color.Blue.ToString();
                    _ = Color.Blue.HasFlag(Color.Red);
                    _ = Enum.IsDefined(Color.Blue);
                    _ = Enum.GetName(Color.Blue);
                    _ = Enum.GetNames<Color>();
                    _ = Enum.GetValues<Color>();
                    _ = Enum.Parse<Color>("Blue");
                    _ = Enum.Parse<Color>("Blue", true);
                    _ = Enum.Parse<Color>("Blue".AsSpan());
                    _ = Enum.Parse<Color>("Blue".AsSpan(), true);
                    _ = Enum.TryParse<Color>("Blue", out _);
                    _ = Enum.TryParse<Color>("Blue", true, out _);
                    _ = Enum.TryParse<Color>("Blue".AsSpan(), out _);
                    _ = Enum.TryParse<Color>("Blue".AsSpan(), true, out _);
                }
            }
        }
        """;

    [Fact]
    public async Task DoesNotGenerateInterceptorsByDefault()
    {
        // Interceptors rewrite call sites silently, so they must stay opt-in.
        var (runResult, _) = await GenerateFiles(InterceptorSource);
        Assert.DoesNotContain(runResult.GeneratedTrees, static tree => tree.FilePath.Contains("FastEnumInterceptors", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GeneratesInterceptorsForEverySupportedCallWhenEnabled()
    {
        var (runResult, _) = await GenerateFiles(InterceptorSource, interceptorsEnabled: true);
        var tree = Assert.Single(runResult.GeneratedTrees, static tree => tree.FilePath.Contains("FastEnumInterceptors", StringComparison.Ordinal));
        var generatedCode = (await tree.GetRootAsync()).ToFullString();

        Assert.Contains("namespace " + InterceptorsNamespace, generatedCode);
        Assert.Contains("InterceptsLocationAttribute(1,", generatedCode);

        // ToString is declared on System.Enum, so its interceptor must take that receiver.
        Assert.Contains("public static string ToStringFast(this global::System.Enum value)", generatedCode);

        // The JIT replaces Enum.HasFlag by a bit test: an interceptor would be slower and box the operands.
        Assert.DoesNotContain("HasFlag", generatedCode);

        // The static Enum members are intercepted by enum-specialized, non-generic methods.
        Assert.Contains("public static bool IsDefinedFast(global::Sample.Color value)", generatedCode);
        Assert.Contains("public static string? GetNameFast(global::Sample.Color value)", generatedCode);
        Assert.Contains("public static string[] GetNamesFast()", generatedCode);
        Assert.Contains("public static global::Sample.Color[] GetValuesFast()", generatedCode);

        // Each Parse and TryParse overload gets an interceptor with the same parameters.
        Assert.Contains("public static global::Sample.Color ParseFast(string value)", generatedCode);
        Assert.Contains("public static global::Sample.Color ParseFast(string value, bool ignoreCase)", generatedCode);
        Assert.Contains("public static global::Sample.Color ParseFast(global::System.ReadOnlySpan<char> value)", generatedCode);
        Assert.Contains("public static global::Sample.Color ParseFast(global::System.ReadOnlySpan<char> value, bool ignoreCase)", generatedCode);
        Assert.Contains("public static bool TryParseFast(string? value, out global::Sample.Color result)", generatedCode);
        Assert.Contains("public static bool TryParseFast(string? value, bool ignoreCase, out global::Sample.Color result)", generatedCode);
        Assert.Contains("public static bool TryParseFast(global::System.ReadOnlySpan<char> value, out global::Sample.Color result)", generatedCode);
        Assert.Contains("public static bool TryParseFast(global::System.ReadOnlySpan<char> value, bool ignoreCase, out global::Sample.Color result)", generatedCode);

        // Enum.GetNames/GetValues return a caller-owned array.
        Assert.Contains(".Clone()", (await Assert.Single(runResult.GeneratedTrees, static tree => tree.FilePath.Contains("FastEnumExtensions.", StringComparison.Ordinal)).GetRootAsync()).ToFullString());
    }

    [Fact]
    public async Task DoesNotGenerateInterceptorsBelowCSharp12()
    {
        // InterceptsLocationAttribute requires C# 12.
        var (runResult, _) = await GenerateFiles(InterceptorSource, LanguageVersion.CSharp11, interceptorsEnabled: true);
        Assert.DoesNotContain(runResult.GeneratedTrees, static tree => tree.FilePath.Contains("FastEnumInterceptors", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(LanguageVersion.CSharp12)]
    [InlineData(LanguageVersion.CSharp13)]
    public async Task InterceptsParseBeforeCSharp14(LanguageVersion languageVersion)
    {
        // The extension members need C# 14, but the parse code is still generated for the interceptors.
        var (runResult, _) = await GenerateFiles(InterceptorSource, languageVersion, interceptorsEnabled: true);
        var tree = Assert.Single(runResult.GeneratedTrees, static tree => tree.FilePath.Contains("FastEnumInterceptors", StringComparison.Ordinal));
        var generatedCode = (await tree.GetRootAsync()).ToFullString();
        Assert.Contains("TryParseFast(", generatedCode);
        Assert.Contains("ParseFast(", generatedCode);
    }

    [Fact]
    public async Task DoesNotInterceptParseWithoutSpanBasedTryParse()
    {
        // .NET Framework has Enum.TryParse<TEnum>(string, out TEnum), but not the span-based overloads
        // the generated parse code calls.
        var sourceCode = """
            using System;
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
            namespace Sample
            {
                public enum Color { Blue, Red }

                public static class TestClass
                {
                    public static void M()
                    {
                        _ = Color.Blue.ToString();
                        _ = Enum.TryParse<Color>("Blue", true, out _);
                    }
                }
            }
            """;

        var (runResult, _) = await GenerateFiles(sourceCode, LanguageVersion.CSharp12, interceptorsEnabled: true, framework: "net472");
        var tree = Assert.Single(runResult.GeneratedTrees, static tree => tree.FilePath.Contains("FastEnumInterceptors", StringComparison.Ordinal));
        var generatedCode = (await tree.GetRootAsync()).ToFullString();
        Assert.Contains("ToStringFast(", generatedCode);
        Assert.DoesNotContain("TryParseFast(", generatedCode);
    }

    [Fact]
    public async Task DoesNotGenerateInterceptorsForEnumsWithoutTheAttribute()
    {
        var sourceCode = """
            using System;
            namespace Sample
            {
                public enum Color { Blue, Red }

                public static class TestClass
                {
                    public static void M() => Console.WriteLine(Color.Blue.ToString());
                }
            }
            """;

        var (runResult, _) = await GenerateFiles(sourceCode, interceptorsEnabled: true);
        Assert.DoesNotContain(runResult.GeneratedTrees, static tree => tree.FilePath.Contains("FastEnumInterceptors", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DoesNotQueryTheSemanticModelForCallSitesWhenInterceptorsAreDisabled()
    {
        // Only the interceptors, which are opt-in, need the semantic work on the call sites.
        var (runResult, _) = await GenerateFiles(InterceptorSource);
        Assert.Empty(GetTrackedItems(runResult, "InterceptionCandidates"));

        (runResult, _) = await GenerateFiles(InterceptorSource, interceptorsEnabled: true);
        Assert.HasCount(13, GetTrackedItems(runResult, "InterceptionCandidates"));
    }

    [Fact]
    public async Task UpdatesInterceptorsWhenAnotherFileChangesTheTypeOfACallSite()
    {
        // The file of the call site does not change, but the other file turns it into an enum call.
        var parseOptions = CreateParseOptions(LanguageVersion.Preview, interceptorsEnabled: true);
        var callSiteTree = CSharpSyntaxTree.ParseText("""
            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]
            namespace Sample
            {
                public enum Color { Blue, Red }

                public static class TestClass
                {
                    public static string M() => Holder.Value.ToString();
                }
            }
            """, parseOptions, path: "CallSite.cs");
        var holderTree = CSharpSyntaxTree.ParseText("namespace Sample { public static class Holder { public static int Value; } }", parseOptions, path: "Holder.cs");
        Compilation compilation = await CreateCompilation([callSiteTree, holderTree]);
        GeneratorDriver driver = CreateDriver(parseOptions, interceptorsEnabled: true);

        var (runResult, _) = RunGenerator(ref driver, compilation);
        Assert.DoesNotContain(runResult.GeneratedTrees, static tree => tree.FilePath.Contains("FastEnumInterceptors", StringComparison.Ordinal));

        compilation = compilation.ReplaceSyntaxTree(holderTree, CSharpSyntaxTree.ParseText("namespace Sample { public static class Holder { public static Color Value; } }", parseOptions, path: "Holder.cs"));
        (runResult, _) = RunGenerator(ref driver, compilation);
        var tree = Assert.Single(runResult.GeneratedTrees, static tree => tree.FilePath.Contains("FastEnumInterceptors", StringComparison.Ordinal));
        Assert.Contains("ToStringFast(", (await tree.GetRootAsync()).ToFullString());
    }

    private sealed class TestAnalyzerConfigOptionsProvider(Dictionary<string, string> globalOptions) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new TestAnalyzerConfigOptions(globalOptions);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => TestAnalyzerConfigOptions.Empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => TestAnalyzerConfigOptions.Empty;
    }

    private sealed class TestAnalyzerConfigOptions(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public static readonly TestAnalyzerConfigOptions Empty = new(new Dictionary<string, string>(StringComparer.Ordinal));

        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }

    private static async Task<string> GenerateCode(string sourceCode, LanguageVersion languageVersion = LanguageVersion.Preview)
    {
        var (runResult, _) = await GenerateFiles(sourceCode, languageVersion);
        var generatedTree = Assert.Single(runResult.GeneratedTrees, static tree => tree.FilePath.Contains("FastEnumExtensions.", StringComparison.Ordinal));
        return (await generatedTree.GetRootAsync()).ToFullString();
    }

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeFiles(string sourceCode, LanguageVersion languageVersion = LanguageVersion.Preview, string framework = "net10.0")
    {
        var (_, compilation) = await GenerateFiles(sourceCode, languageVersion, framework: framework);
        var analyzer = new FastEnumAnalyzer();
        var diagnostics = await compilation
            .WithAnalyzers([analyzer])
            .GetAnalyzerDiagnosticsAsync();

        return [.. diagnostics
            .Where(static diagnostic => diagnostic.Id.StartsWith("MFEG", StringComparison.Ordinal))
            .OrderBy(static diagnostic => diagnostic.Id, StringComparer.Ordinal)];
    }

    private static async Task<(GeneratorDriverRunResult RunResult, Compilation Compilation)> GenerateFiles(string sourceCode, LanguageVersion languageVersion = LanguageVersion.Preview, bool interceptorsEnabled = false, string framework = "net10.0")
    {
        var parseOptions = CreateParseOptions(languageVersion, interceptorsEnabled);
        var compilation = await CreateCompilation([CSharpSyntaxTree.ParseText(sourceCode, parseOptions)], framework);
        GeneratorDriver driver = CreateDriver(parseOptions, interceptorsEnabled);
        return RunGenerator(ref driver, compilation);
    }

    private static CSharpParseOptions CreateParseOptions(LanguageVersion languageVersion, bool interceptorsEnabled)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(languageVersion);
        if (interceptorsEnabled)
        {
            // Mirrors what the package's .targets sets through InterceptorsNamespaces.
            parseOptions = parseOptions.WithFeatures([new KeyValuePair<string, string>("InterceptorsNamespaces", InterceptorsNamespace)]);
        }

        return parseOptions;
    }

    private static async Task<CSharpCompilation> CreateCompilation(SyntaxTree[] syntaxTrees, string framework = "net10.0")
    {
        var references = await (framework switch
        {
            "net10.0" => NuGetHelpers.GetNuGetMetadataReferences("Microsoft.NETCore.App.Ref", "10.0.0", "ref/net10.0/"),
            "net6.0" => NuGetHelpers.GetNuGetMetadataReferences("Microsoft.NETCore.App.Ref", "6.0.0", "ref/net6.0/"),
            "net5.0" => NuGetHelpers.GetNuGetMetadataReferences("Microsoft.NETCore.App.Ref", "5.0.0", "ref/net5.0/"),
            "netstandard2.1" => NuGetHelpers.GetNuGetMetadataReferences("NETStandard.Library.Ref", "2.1.0", "ref/netstandard2.1/"),
            "netstandard2.0" => NuGetHelpers.GetNuGetMetadataReferences("NETStandard.Library", "2.0.3", "build/netstandard2.0/ref/"),
            "netstandard2.0+System.Memory" => GetReferencesWithSystemMemory(),
            "net472" => NuGetHelpers.GetNuGetMetadataReferences("Microsoft.NETFramework.ReferenceAssemblies.net472", "1.0.3", ""),
            _ => throw new ArgumentOutOfRangeException(nameof(framework), framework, message: null),
        });
        return CSharpCompilation.Create(
            "compilation",
            syntaxTrees,
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static async Task<MetadataReference[]> GetReferencesWithSystemMemory()
    {
        return
        [
            .. await NuGetHelpers.GetNuGetMetadataReferences("NETStandard.Library", "2.0.3", "build/netstandard2.0/ref/"),
            .. await NuGetHelpers.GetNuGetMetadataReferences("System.Memory", "4.5.5", "lib/netstandard2.0/"),
        ];
    }

    private static CSharpGeneratorDriver CreateDriver(CSharpParseOptions parseOptions, bool interceptorsEnabled)
    {
        var generator = new FastEnumSourceGenerator().AsSourceGenerator();
        var optionsProvider = new TestAnalyzerConfigOptionsProvider(interceptorsEnabled
            ? new Dictionary<string, string>(StringComparer.Ordinal) { ["build_property.MeziantouFastEnumInterceptors"] = "true" }
            : new Dictionary<string, string>(StringComparer.Ordinal));
        return CSharpGeneratorDriver.Create([generator], parseOptions: parseOptions, optionsProvider: optionsProvider, driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
    }

    private static (GeneratorDriverRunResult RunResult, Compilation Compilation) RunGenerator(ref GeneratorDriver driver, Compilation compilation)
    {
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var outputCompilation, out var diagnostics);

        Assert.Empty(diagnostics);
        using var stream = new MemoryStream();
        var emitResult = outputCompilation.Emit(stream);
        Assert.True(emitResult.Success, string.Join('\n', emitResult.Diagnostics));
        return (driver.GetRunResult(), outputCompilation);
    }

    private static object?[] GetTrackedItems(GeneratorDriverRunResult runResult, string stepName)
    {
        var steps = Assert.Single(runResult.Results).TrackedSteps[stepName];
        return [.. steps.SelectMany(static step => step.Outputs).SelectMany(static output => ((IEnumerable)output.Value).Cast<object?>())];
    }

    private static string CreateAnalyzerSource(string invocation, bool useFastEnumAttribute)
    {
        return $$"""
            using System;

            {{(useFastEnumAttribute ? "[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color))]" : "")}}

            namespace Sample
            {
                public enum Color
                {
                    Blue,
                    Red,
                }

                public static class TestClass
                {
                    public static void M()
                    {
                        {{invocation}}
                    }
                }
            }
            """;
    }

    private static string CreateCodeFixSource(string invocation, string? extensionMethodNamespace = null)
    {
        var attributeArguments = extensionMethodNamespace is null ? "" : $", ExtensionMethodNamespace = \"{extensionMethodNamespace}\"";
        return $$"""
            using System;

            [assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color){{attributeArguments}})]

            namespace Sample
            {
                public enum Color
                {
                    Blue,
                    Red,
                }

                public static class TestClass
                {
                    public static void M()
                    {
                        {{invocation}}
                    }
                }
            }
            """;
    }

    private sealed record CodeFixResult(string FixedSource, ImmutableArray<Diagnostic> CompilationErrors, ImmutableArray<string> AnalyzerDiagnosticIds);

    /// <summary>
    /// Builds a workspace containing the source plus the generator's output, so a fix is verified against
    /// the members that actually exist and the result can be compiled.
    /// </summary>
    private static async Task<(Solution Solution, ProjectId ProjectId, DocumentId DocumentId, AdhocWorkspace Workspace)> CreateWorkspaceWithGeneratedCodeAsync(string sourceCode, LanguageVersion languageVersion)
    {
        var (runResult, _) = await GenerateFiles(sourceCode, languageVersion);

        var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var documentId = DocumentId.CreateNewId(projectId);
        var netcoreReferences = await NuGetHelpers.GetNuGetMetadataReferences("Microsoft.NETCore.App.Ref", "10.0.0", "ref/net10.0/");

        var solution = workspace.CurrentSolution
            .AddProject(projectId, "Project", "Project", LanguageNames.CSharp)
            .WithProjectParseOptions(projectId, CSharpParseOptions.Default.WithLanguageVersion(languageVersion))
            .WithProjectCompilationOptions(projectId, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable))
            .AddDocument(documentId, "Test.cs", SourceText.From(sourceCode, Encoding.UTF8))
            .AddMetadataReferences(projectId, netcoreReferences);

        var index = 0;
        foreach (var generatedTree in runResult.GeneratedTrees)
        {
            solution = solution.AddDocument(DocumentId.CreateNewId(projectId), $"Generated{index++}.cs", SourceText.From((await generatedTree.GetRootAsync()).ToFullString(), Encoding.UTF8));
        }

        return (solution, projectId, documentId, workspace);
    }

    private static async Task<List<CodeAction>> GetCodeActionsAsync(Solution solution, ProjectId projectId, DocumentId documentId, string diagnosticId)
    {
        var project = solution.GetProject(projectId) ?? throw new InvalidOperationException("Project should be available.");
        var document = project.GetDocument(documentId) ?? throw new InvalidOperationException("Document should be available.");
        var compilation = await project.GetCompilationAsync() ?? throw new InvalidOperationException("Compilation should be available.");

        var diagnostics = await compilation
            .WithAnalyzers([new FastEnumAnalyzer()])
            .GetAnalyzerDiagnosticsAsync();

        var syntaxTree = await document.GetSyntaxTreeAsync();
        var diagnostic = Assert.Single(diagnostics, diag => diag.Id == diagnosticId && diag.Location.SourceTree == syntaxTree);
        var codeActions = new List<CodeAction>();
        var codeFixContext = new CodeFixContext(document, diagnostic, (action, _) => codeActions.Add(action), CancellationToken.None);
        await new FastEnumCodeFixProvider().RegisterCodeFixesAsync(codeFixContext);
        return codeActions;
    }

    private static async Task<CodeFixResult> ApplyCodeFixAsync(string sourceCode, string diagnosticId, LanguageVersion languageVersion = LanguageVersion.Preview, string? otherFile = null)
    {
        var (solution, projectId, documentId, workspace) = await CreateWorkspaceWithGeneratedCodeAsync(sourceCode, languageVersion);
        using (workspace)
        {
            if (otherFile is not null)
            {
                solution = solution.AddDocument(DocumentId.CreateNewId(projectId), "Other.cs", SourceText.From(otherFile, Encoding.UTF8));
            }

            var codeActions = await GetCodeActionsAsync(solution, projectId, documentId, diagnosticId);
            var codeAction = Assert.Single(codeActions);
            var operation = Assert.Single((await codeAction.GetOperationsAsync(CancellationToken.None)).OfType<ApplyChangesOperation>());
            var changedDocument = operation.ChangedSolution.GetDocument(documentId) ?? throw new InvalidOperationException("Changed document should be available.");
            var changedProject = changedDocument.Project;
            var changedCompilation = await changedProject.GetCompilationAsync() ?? throw new InvalidOperationException("Compilation should be available.");

            // Some errors, such as a span preserved across an await, are only reported when the assembly is emitted
            using var stream = new MemoryStream();
            var errors = changedCompilation.Emit(stream).Diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToImmutableArray();

            var remainingDiagnostics = await changedCompilation.WithAnalyzers([new FastEnumAnalyzer()]).GetAnalyzerDiagnosticsAsync();
            return new CodeFixResult((await changedDocument.GetTextAsync()).ToString(), errors, [.. remainingDiagnostics.Select(static diagnostic => diagnostic.Id)]);
        }
    }

    private static async Task<bool> IsCodeFixOfferedAsync(string sourceCode, string diagnosticId, LanguageVersion languageVersion = LanguageVersion.Preview)
    {
        var (solution, projectId, documentId, workspace) = await CreateWorkspaceWithGeneratedCodeAsync(sourceCode, languageVersion);
        using (workspace)
        {
            return (await GetCodeActionsAsync(solution, projectId, documentId, diagnosticId)).Count > 0;
        }
    }
}
