#nullable enable
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;
#region Roslyn_Using
using Meziantou.Framework.Roslyn;
#endregion

namespace Meziantou.Framework.Roslyn.Tests;

public sealed class RoslynHelperTests
{
    private static readonly CSharpParseOptions DefaultParseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp12);
    private static readonly CSharpCompilationOptions DefaultCompilationOptions = new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);

    [Fact]
    public void ReadmeExample_IsOrInheritsFrom()
    {
        #region Roslyn_IsOrInheritsFrom
        var compilation = CSharpCompilation.Create(
            "Sample",
            [CSharpSyntaxTree.ParseText("public class Base { } public class Derived : Base { }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        var baseType = compilation.GetTypeByMetadataName("Base")!;
        var type = compilation.GetTypeByMetadataName("Derived")!;

        // true when the type is Base or derives from it
        Assert.True(type.IsOrInheritsFrom(baseType));
        Assert.True(baseType.IsOrInheritsFrom(baseType));
        Assert.False(baseType.IsOrInheritsFrom(type));
        #endregion
    }

    [Fact]
    public void ReadmeExample_IsAssignableTo()
    {
        #region Roslyn_IsAssignableTo
        var compilation = CSharpCompilation.Create(
            "Sample",
            [CSharpSyntaxTree.ParseText("""
                using System.Collections.Generic;

                public class Base { }
                public class Derived : Base { }
                public class Sample
                {
                    public void M<T>(string[] a, List<string> b, IEnumerable<Derived> c, T d, IEnumerable<int> e, int f)
                        where T : IEnumerable<string>
                    {
                    }
                }
                """)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        var objectType = compilation.GetSpecialType(SpecialType.System_Object);
        var enumerableOfObjectType = compilation.GetTypeByMetadataName("System.Collections.Generic.IEnumerable`1")!.Construct(objectType);
        var method = (IMethodSymbol)compilation.GetTypeByMetadataName("Sample")!.GetMembers("M").Single();
        var parameterTypes = method.Parameters.Select(parameter => parameter.Type).ToArray();

        // true for string[], List<string>, IEnumerable<Derived>, or T where T : IEnumerable<string>
        Assert.True(parameterTypes[0].IsAssignableTo(enumerableOfObjectType));
        Assert.True(parameterTypes[1].IsAssignableTo(enumerableOfObjectType));
        Assert.True(parameterTypes[2].IsAssignableTo(enumerableOfObjectType));
        Assert.True(parameterTypes[3].IsAssignableTo(enumerableOfObjectType));

        // false for IEnumerable<int>, as boxing the elements creates new values
        Assert.False(parameterTypes[4].IsAssignableTo(enumerableOfObjectType));

        // false for int to long, as the conversion creates a new value
        Assert.False(parameterTypes[5].IsAssignableTo(compilation.GetSpecialType(SpecialType.System_Int64)));
        #endregion
    }

    [Fact]
    public void ReadmeExample_IsGeneratedCodeSymbol()
    {
        #region Roslyn_IsGeneratedCodeSymbol
        var compilation = CSharpCompilation.Create(
            "Sample",
            [CSharpSyntaxTree.ParseText("""
                [System.CodeDom.Compiler.GeneratedCode("Tool", "1.0")]
                public class Generated
                {
                    public void Method() { }
                }

                public class Handwritten { }
                """)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);

        // Resolve the attribute once, then test the symbols
        var generatedCodeAttribute = compilation.GetTypeByMetadataName("System.CodeDom.Compiler.GeneratedCodeAttribute");
        var symbol = compilation.GetTypeByMetadataName("Generated")!.GetMembers("Method").Single();
        Assert.True(symbol.IsGeneratedCodeSymbol(generatedCodeAttribute));
        Assert.False(compilation.GetTypeByMetadataName("Handwritten")!.IsGeneratedCodeSymbol(generatedCodeAttribute));
        #endregion
    }

    [Fact]
    public void Documentation_HasAttribute()
    {
        #region Roslyn_HasAttribute
        var compilation = CSharpCompilation.Create(
            "Sample",
            [CSharpSyntaxTree.ParseText("""
                public class TagAttribute : System.Attribute { }
                public sealed class ImportantTagAttribute : TagAttribute { }

                [ImportantTag]
                public class Sample { }
                """)],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        var tagAttribute = compilation.GetTypeByMetadataName("TagAttribute");
        var type = compilation.GetTypeByMetadataName("Sample")!;

        // By default, an attribute that derives from TagAttribute matches too
        Assert.True(type.HasAttribute(tagAttribute));
        Assert.False(type.HasAttribute(tagAttribute, inherits: false));
        Assert.Equal("ImportantTagAttribute", type.GetFirstAttribute(tagAttribute)?.AttributeClass?.Name);
        #endregion
    }

    [Fact]
    public void Documentation_TryGetConstantValue()
    {
        #region Roslyn_TryGetConstantValue
        var syntaxTree = CSharpSyntaxTree.ParseText("""
            public class Sample
            {
                private readonly object _field = 3;

                public void M()
                {
                    var value = 41;
                    value = 42;
                    object fromLocal = value;
                    object fromField = _field;
                    double converted = value;
                }
            }
            """);
        var compilation = CSharpCompilation.Create("Sample", [syntaxTree], [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
        var semanticModel = compilation.GetSemanticModel(syntaxTree);
        var initializers = syntaxTree.GetRoot().DescendantNodes().OfType<VariableDeclaratorSyntax>()
            .ToDictionary(declarator => declarator.Identifier.ValueText, declarator => semanticModel.GetOperation(declarator.Initializer!.Value)!, StringComparer.Ordinal);

        // "value" is a local whose last assignment before the read is 42
        Assert.True(initializers["fromLocal"].TryGetConstantValue(out var localValue, CancellationToken.None));
        Assert.Equal(42, localValue);
        Assert.Equal(SpecialType.System_Int32, initializers["fromLocal"].GetActualType(CancellationToken.None)?.SpecialType);

        // "_field" is a readonly field initialized to 3
        Assert.True(initializers["fromField"].TryGetConstantValue(out var fieldValue, CancellationToken.None));
        Assert.Equal(3, fieldValue);

        // The conversion from int to double is applied to the value of the local
        Assert.True(initializers["converted"].TryGetConstantValue(out var convertedValue, CancellationToken.None));
        Assert.Equal(42d, convertedValue);
        #endregion
    }

    [Fact]
    public async Task ReadmeExample_CanReportDiagnostic()
    {
        var compilation = CreateCompilation("public class Sample;").AddSyntaxTrees(CSharpSyntaxTree.ParseText("public class GeneratedSample;", DefaultParseOptions, path: "GeneratedSample.g.cs"));
        var descriptor = CreateDescriptor("MFTEST102");
        var reported = new List<Diagnostic>();

        using (var scope = await DiagnosticFilterScope.EnterAsync(TestContext.Current.CancellationToken))
        {
            #region Roslyn_CanReportDiagnostic
            DiagnosticReporter.CanReportDiagnostic = (diagnostic, options, cancellationToken)
                => diagnostic.Location.SourceTree?.IsGeneratedCode(options, cancellationToken) is not true;
            #endregion

            foreach (var symbol in new[] { GetRequiredType(compilation, "Sample"), GetRequiredType(compilation, "GeneratedSample") })
            {
                // A DiagnosticAnalyzer cannot be defined in this assembly (RS1041), so the context is created directly
#pragma warning disable CS0618
                var context = new SymbolAnalysisContext(symbol, compilation, new AnalyzerOptions([]), reported.Add, _ => true, cancellationToken: default);
#pragma warning restore CS0618
                context.ReportDiagnostic(descriptor, symbol);
            }
        }

        var diagnostic = Assert.Single(reported);
        Assert.Equal("Tests.cs", diagnostic.Location.SourceTree?.FilePath);
    }

    [Fact]
    public void IsNet9OrGreater_ReturnsResultFromCoreAssemblyVersion()
    {
        var compilation = CreateCompilation("""
            public class Sample;
            """);

        Assert.Equal(typeof(object).Assembly.GetName().Version!.Major >= 9, compilation.IsNet9OrGreater());
    }

    [Fact]
    public void GetBestTypeByMetadataName_ReturnsSourceTypeBeforeReferencedType()
    {
        var referenceCompilation = CreateCompilation("""
            public class Sample;
            """, assemblyName: "Reference");
        var compilation = CreateCompilation("""
            public class Sample;
            """, additionalReferences: [referenceCompilation.ToMetadataReference()]);

        var type = compilation.GetBestTypeByMetadataName("Sample");

        Assert.True(SymbolEqualityComparer.Default.Equals(compilation.GetTypeByMetadataName("Sample"), type));
    }

    [Fact]
    public void GetBestTypeByMetadataName_ReturnsNullForAmbiguousReferencedTypes()
    {
        var referenceCompilation1 = CreateCompilation("""
            public class Sample;
            """, assemblyName: "Reference1");
        var referenceCompilation2 = CreateCompilation("""
            public class Sample;
            """, assemblyName: "Reference2");
        var compilation = CreateCompilation("""
            public class Consumer;
            """, additionalReferences: [referenceCompilation1.ToMetadataReference(), referenceCompilation2.ToMetadataReference()]);

        var type = compilation.GetBestTypeByMetadataName("Sample");

        Assert.Null(type);
    }

    [Fact]
    public void GetCSharpLanguageVersion_FromOperation_ReturnsParseOptionsLanguageVersion()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M()
                {
                    var value = 1;
                }
            }
            """, parseOptions: CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp11));
        var semanticModel = GetSemanticModel(compilation);
        var operation = GetInitializerOperation(semanticModel, "value");

        Assert.Equal(LanguageVersion.CSharp11, operation.GetCSharpLanguageVersion());
    }

    [Fact]
    public void GetCSharpLanguageVersion_FromSyntaxNode_ReturnsParseOptionsLanguageVersion()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
            }
            """, parseOptions: CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp10));
        var typeDeclaration = compilation.SyntaxTrees.Single().GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().Single();

        Assert.Equal(LanguageVersion.CSharp10, typeDeclaration.GetCSharpLanguageVersion());
    }

    [Fact]
    public void GetCSharpLanguageVersion_FromSyntaxTree_ReturnsParseOptionsLanguageVersion()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
            }
            """, parseOptions: CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp9));
        var syntaxTree = compilation.SyntaxTrees.Single();

        Assert.Equal(LanguageVersion.CSharp9, syntaxTree.GetCSharpLanguageVersion());
    }

    [Fact]
    public void GetCSharpLanguageVersion_FromCompilation_ReturnsFirstSyntaxTreeLanguageVersion()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
            }
            """, parseOptions: CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp8));

        Assert.Equal(LanguageVersion.CSharp8, compilation.GetCSharpLanguageVersion());
    }

    [Fact]
    public void IsCSharp8OrGreater_ReturnsTrueOnlyForCSharp8AndLater()
    {
        Assert.False(LanguageVersion.CSharp7_3.IsCSharp8OrGreater());
        Assert.True(LanguageVersion.CSharp8.IsCSharp8OrGreater());
    }

    [Fact]
    public void IsCSharp9OrGreater_ReturnsTrueOnlyForCSharp9AndLater()
    {
        Assert.False(LanguageVersion.CSharp8.IsCSharp9OrGreater());
        Assert.True(LanguageVersion.CSharp9.IsCSharp9OrGreater());
    }

    [Fact]
    public void IsCSharp10OrGreater_ReturnsTrueOnlyForCSharp10AndLater()
    {
        Assert.False(LanguageVersion.CSharp9.IsCSharp10OrGreater());
        Assert.True(LanguageVersion.CSharp10.IsCSharp10OrGreater());
    }

    [Fact]
    public void IsCSharp11OrGreater_ReturnsTrueOnlyForCSharp11AndLater()
    {
        Assert.False(LanguageVersion.CSharp10.IsCSharp11OrGreater());
        Assert.True(LanguageVersion.CSharp11.IsCSharp11OrGreater());
    }

    [Fact]
    public void IsCSharp12OrGreater_ReturnsTrueOnlyForCSharp12AndLater()
    {
        Assert.False(LanguageVersion.CSharp11.IsCSharp12OrGreater());
        Assert.True(LanguageVersion.CSharp12.IsCSharp12OrGreater());
    }

    [Fact]
    public void IsCSharp13OrGreater_ReturnsTrueOnlyForCSharp13AndLater()
    {
        Assert.False(LanguageVersion.CSharp12.IsCSharp13OrGreater());
        Assert.True(((LanguageVersion)1300).IsCSharp13OrGreater());
    }

    [Fact]
    public void IsCSharp14OrGreater_ReturnsTrueOnlyForCSharp14AndLater()
    {
        Assert.False(((LanguageVersion)1300).IsCSharp14OrGreater());
        Assert.True(((LanguageVersion)1400).IsCSharp14OrGreater());
    }

    [Fact]
    public void IsCSharp15OrGreater_ReturnsTrueOnlyForCSharp15AndLater()
    {
        Assert.False(((LanguageVersion)1400).IsCSharp15OrGreater());
        Assert.True(((LanguageVersion)1500).IsCSharp15OrGreater());
        Assert.True(((LanguageVersion)1600).IsCSharp15OrGreater());
    }

    [Fact]
    public void IsCSharpOrGreater_ReturnsTrueForPreview()
    {
        var methods = typeof(LanguageVersionExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name.StartsWith("IsCSharp", StringComparison.Ordinal) && method.Name.EndsWith("OrGreater", StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(methods);
        Assert.All(methods, method => Assert.Equal(true, method.Invoke(obj: null, [LanguageVersion.Preview])));
    }

    [Fact]
    public void IsNamespace_MatchesTheFullNamespaceChain()
    {
        var compilation = CreateCompilation("""
            namespace Demo.Inner;

            public class Sample;
            """);
        var type = GetRequiredType(compilation, "Demo.Inner.Sample");

        Assert.True(type.ContainingNamespace.MatchesNamespace(["Demo", "Inner"]));
        Assert.False(type.ContainingNamespace.MatchesNamespace(["Inner"]));
    }

    [Fact]
    public void TryFindNode_ReturnsTheNodeAtTheDiagnosticLocation()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M(int value)
                {
                }
            }
            """);
        var root = compilation.SyntaxTrees.Single().GetRoot();
        var parameter = root.DescendantNodes().OfType<ParameterSyntax>().Single();
        var descriptor = CreateDescriptor();
        var diagnostic = Diagnostic.Create(descriptor, parameter.GetLocation());

        Assert.Same(parameter, diagnostic.FindNode(default));
    }

    [Fact]
    public void ReportDiagnostic_IsAvailableAsDiagnosticReporterExtensionMethod()
    {
        var reportDiagnosticMethods = typeof(ContextExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static);

        Assert.Contains(reportDiagnosticMethods, method => method.Name == "ReportDiagnostic");
    }

    [Fact]
    public async Task DiagnosticReporter_ExposesTheAnalyzerOptionsOfTheContext()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M() => System.Console.WriteLine();
            }
            """);

        var diagnostics = await compilation
            .WithAnalyzers([new AnalyzerOptionsAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                "Message CodeBlockAnalysisContext",
                "Message CompilationAnalysisContext",
                "Message OperationAnalysisContext",
                "Message OperationBlockAnalysisContext",
                "Message SemanticModelAnalysisContext",
                "Message SymbolAnalysisContext",
                "Message SyntaxNodeAnalysisContext",
                "Message SyntaxTreeAnalysisContext",
            ],
            diagnostics.Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture)).Distinct(StringComparer.Ordinal).OrderBy(message => message, StringComparer.Ordinal));
    }

    [Fact]
    public async Task DiagnosticReporter_DoesNotFilterDiagnosticsByDefault()
    {
        using var scope = await DiagnosticFilterScope.EnterAsync(TestContext.Current.CancellationToken);

        Assert.Null(DiagnosticReporter.CanReportDiagnostic);
    }

    [Fact]
    public async Task DiagnosticReporter_CanReportDiagnosticReceivesTheDiagnosticAndTheContextData()
    {
        var compilation = CreateCompilation("""
            public class Sample;
            """);
        var symbol = GetRequiredType(compilation, "Sample");
        var descriptor = CreateDescriptor("MFTEST100");
        var options = new AnalyzerOptions([]);
        using var cancellationTokenSource = new CancellationTokenSource();
        Diagnostic? reported = null;

        // A DiagnosticAnalyzer cannot be defined in this assembly (RS1041), so the context is created directly
#pragma warning disable CS0618
        var context = new SymbolAnalysisContext(symbol, compilation, options, diagnostic => reported = diagnostic, _ => true, cancellationTokenSource.Token);
#pragma warning restore CS0618

        Diagnostic? filteredDiagnostic = null;
        AnalyzerOptions? filteredOptions = null;
        CancellationToken filteredCancellationToken = default;

        using (var scope = await DiagnosticFilterScope.EnterAsync(TestContext.Current.CancellationToken))
        {
            // The filter is global, so the diagnostics of the tests running concurrently must not be filtered
            DiagnosticReporter.CanReportDiagnostic = (diagnostic, analyzerOptions, cancellationToken) =>
            {
                if (!ReferenceEquals(diagnostic.Descriptor, descriptor))
                    return true;

                filteredDiagnostic = diagnostic;
                filteredOptions = analyzerOptions;
                filteredCancellationToken = cancellationToken;
                return false;
            };

            context.ReportDiagnostic(descriptor, symbol);
        }

        Assert.Null(reported);
        Assert.NotNull(filteredDiagnostic);
        Assert.Same(descriptor, filteredDiagnostic.Descriptor);
        Assert.Same(compilation.SyntaxTrees.Single(), filteredDiagnostic.Location.SourceTree);
        Assert.Same(options, filteredOptions);
        Assert.Equal(cancellationTokenSource.Token, filteredCancellationToken);
    }

    [Fact]
    public async Task DiagnosticReporter_CanReportDiagnosticReportsTheDiagnosticWhenItReturnsTrue()
    {
        var compilation = CreateCompilation("""
            public class Sample;
            """);
        var symbol = GetRequiredType(compilation, "Sample");
        var descriptor = CreateDescriptor("MFTEST101");
        Diagnostic? reported = null;

        // A DiagnosticAnalyzer cannot be defined in this assembly (RS1041), so the context is created directly
#pragma warning disable CS0618
        var context = new SymbolAnalysisContext(symbol, compilation, new AnalyzerOptions([]), diagnostic => reported = diagnostic, _ => true, cancellationToken: default);
#pragma warning restore CS0618

        using (var scope = await DiagnosticFilterScope.EnterAsync(TestContext.Current.CancellationToken))
        {
            DiagnosticReporter.CanReportDiagnostic = (diagnostic, analyzerOptions, cancellationToken) => true;

            context.ReportDiagnostic(descriptor, symbol);
        }

        Assert.NotNull(reported);
        Assert.Same(descriptor, reported.Descriptor);
    }

    [Fact]
    public async Task DiagnosticReporter_CanReportDiagnosticFiltersTheDiagnosticsOfAnAnalyzer()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
            }
            """);

        ImmutableArray<Diagnostic> diagnostics;
        using (var scope = await DiagnosticFilterScope.EnterAsync(TestContext.Current.CancellationToken))
        {
            // The filter is global, so the diagnostics of the tests running concurrently must not be filtered
            DiagnosticReporter.CanReportDiagnostic = (diagnostic, analyzerOptions, cancellationToken)
                => diagnostic.Id is not DiagnosticFilterAnalyzer.DiagnosticId || !diagnostic.GetMessage(CultureInfo.InvariantCulture).Contains("dropped", StringComparison.Ordinal);

            diagnostics = await compilation
                .WithAnalyzers([new DiagnosticFilterAnalyzer()])
                .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal(
            [
                "Message context-kept",
                "Message reporter-kept",
                "Message tree-kept",
            ],
            diagnostics.Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture)).OrderBy(message => message, StringComparer.Ordinal));
    }

    [Fact]
    public async Task DiagnosticReporter_ReportsTheDiagnosticsOfAnAdditionalFileAnalysisContext()
    {
        var compilation = CreateCompilation("""
            public class Sample;
            """);

        var diagnostics = await compilation
            .WithAnalyzers([new AdditionalFileAnalyzer()], new AnalyzerOptions([new TestAdditionalText("sample.txt", "content")]))
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            ["Message sample.txt"],
            diagnostics.Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture)));
    }

    [Fact]
    public void ReportDiagnostic_DeclaresMessageArgsAsParams()
    {
        var messageArgsParameters = typeof(ContextExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name == "ReportDiagnostic")
            .Select(method => method.GetParameters()[^1])
            .ToArray();

        Assert.NotEmpty(messageArgsParameters);
        Assert.All(messageArgsParameters, parameter =>
        {
            Assert.Equal("messageArgs", parameter.Name);
            Assert.True(parameter.IsDefined(typeof(ParamArrayAttribute), inherit: false), $"messageArgs is not a params parameter on {parameter.Member}");
        });
    }

    [Fact]
    public async Task ReportDiagnostic_AcceptsMessageArgsWithoutAnExplicitArray()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
            }
            """);

        var diagnostics = await compilation
            .WithAnalyzers([new MessageArgsAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                "Message context-locations",
                "Message context-node",
                "Message reporter-location",
                "Message reporter-locations",
                "Message reporter-node",
                "Message reporter-properties",
                "Message reporter-token",
                "Message {0}",
            ],
            diagnostics.Select(diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture)).OrderBy(message => message, StringComparer.Ordinal));
    }

    [Fact]
    public void GetActualType_FollowsLocalAssignments()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M()
                {
                    var value = 41;
                    value = 42;
                    object boxed = value;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.Equal(SpecialType.System_Int32, boxed.GetActualType(default)?.SpecialType);
    }

    [Fact]
    public void TryGetConstantValue_FollowsLocalAssignmentsAndMemberInitializers()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                private readonly object _field = 3;
                private object Property { get; } = "text";

                public void M()
                {
                    var value = 41;
                    value = 42;
                    object boxedLocal = value;
                    object boxedField = _field;
                    object boxedProperty = Property;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxedLocal = GetInitializerOperation(semanticModel, "boxedLocal");
        var boxedField = GetInitializerOperation(semanticModel, "boxedField");
        var boxedProperty = GetInitializerOperation(semanticModel, "boxedProperty");

        Assert.True(boxedLocal.TryGetConstantValue(out var localValue, default));
        Assert.Equal(42, localValue);
        Assert.True(boxedField.TryGetConstantValue(out var fieldValue, default));
        Assert.Equal(3, fieldValue);
        Assert.True(boxedProperty.TryGetConstantValue(out var propertyValue, default));
        Assert.Equal("text", propertyValue);
    }

    [Fact]
    public void GetActualType_IgnoresAssignmentsFromOtherMembers()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void Other()
                {
                    object value = "text";
                    value = 41;
                }

                public void M()
                {
                    object value = 42;
                    object boxed = value;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.Equal(SpecialType.System_Int32, boxed.GetActualType(default)?.SpecialType);
    }

    [Fact]
    public void TryGetConstantValue_FollowsAssignmentsInTopLevelStatements()
    {
        var compilation = CreateCompilation("""
            var value = 41;
            value = 42;
            object boxed = value;
            """, compilationOptions: DefaultCompilationOptions.WithOutputKind(OutputKind.ConsoleApplication));
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.True(boxed.TryGetConstantValue(out var value, default));
        Assert.Equal(42, value);
    }

    [Fact]
    public void TryGetConstantValue_ReturnsFalseWhenATopLevelStatementWritesTheLocal()
    {
        var compilation = CreateCompilation("""
            var value = 41;
            value = 42;
            value++;
            object boxed = value;
            """, compilationOptions: DefaultCompilationOptions.WithOutputKind(OutputKind.ConsoleApplication));
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.False(boxed.TryGetConstantValue(out var value, default));
        Assert.Null(value);
    }

    [Fact]
    public void TryGetConstantValue_DoesNotUseDataFlowAnalysisWhenRoslynThrows()
    {
        // Roslyn throws when getting the operation of the assignment in the attribute
        var compilation = CreateCompilation("""
            object value = 41;
            [A($$ = (value = 42))] object other;
            object boxed = value;
            """, compilationOptions: DefaultCompilationOptions.WithOutputKind(OutputKind.ConsoleApplication), allowInvalidCode: true);
        var semanticModel = GetSemanticModel(compilation);
        var assignment = semanticModel.SyntaxTree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>().Last();
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.Throws<InvalidOperationException>(() => semanticModel.GetOperation(assignment));
        Assert.False(boxed.TryGetConstantValue(out var value, default));
        Assert.Null(value);
        Assert.Equal(SpecialType.System_Object, boxed.GetActualType(default)?.SpecialType);
    }

    [Fact]
    public void TryGetConstantValue_IgnoresTheUnrelatedCodeForWhichRoslynThrows()
    {
        var compilation = CreateCompilation("""
            object value = 41;
            value = 42;
            [A($$ = 0)] object other;
            using (value) { }
            object boxed = value;
            """, compilationOptions: DefaultCompilationOptions.WithOutputKind(OutputKind.ConsoleApplication), allowInvalidCode: true);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.True(boxed.TryGetConstantValue(out var value, default));
        Assert.Equal(42, value);
        Assert.Equal(SpecialType.System_Int32, boxed.GetActualType(default)?.SpecialType);
    }

    [Fact]
    public void TryGetConstantValue_FollowsChainedMemberInitializers()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                private static readonly int a = 42;
                private static readonly int b = a;
                private static readonly int c = b;

                public void M()
                {
                    object boxed = c;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.True(boxed.TryGetConstantValue(out var value, default));
        Assert.Equal(42, value);
    }

    [Fact]
    public void TryGetConstantValue_StopsOnMutuallyReferencingFields()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                private static readonly int a = b;
                private static readonly int b = a;

                public void M()
                {
                    object boxed = a;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.False(boxed.TryGetConstantValue(out var value, default));
        Assert.Null(value);
    }

    [Fact]
    public void TryGetConstantValue_StopsOnMutuallyReferencingProperties()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                private static int P { get; } = Q;
                private static int Q { get; } = P;

                public void M()
                {
                    object boxed = P;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.False(boxed.TryGetConstantValue(out var value, default));
        Assert.Null(value);
    }

    [Fact]
    public void GetActualType_StopsOnMutuallyReferencingFields()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                private static readonly int a = b;
                private static readonly int b = a;

                public void M()
                {
                    object boxed = a;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.Equal(SpecialType.System_Int32, boxed.GetActualType(default)?.SpecialType);
    }

    [Fact]
    public void TryGetConstantValue_ReturnsFalseWhenReadOnlyFieldIsWrittenThroughAnOutArgument()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                private readonly int _x = 5;

                public Sample()
                {
                    Init(out _x);
                }

                private static void Init(out int value) => value = 10;

                public void M()
                {
                    object boxed = _x;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.False(boxed.TryGetConstantValue(out var value, default));
        Assert.Null(value);
    }

    [Fact]
    public void TryGetConstantValue_ReturnsFalseWhenReadOnlyFieldIsIncrementedInConstructor()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                private readonly int _x = 5;

                public Sample()
                {
                    _x++;
                }

                public void M()
                {
                    object boxed = _x;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.False(boxed.TryGetConstantValue(out var value, default));
        Assert.Null(value);
    }

    [Fact]
    public void TryGetConstantValue_ReturnsFalseWhenReadOnlyFieldIsAliasedByARefLocal()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                private readonly int _x = 5;

                public Sample()
                {
                    ref var alias = ref _x;
                    alias = 10;
                }

                public void M()
                {
                    object boxed = _x;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.False(boxed.TryGetConstantValue(out var value, default));
        Assert.Null(value);
    }

    [Fact]
    public void TryGetConstantValue_ReturnsFalseWhenLocalIsWrittenThroughARefArgumentInTopLevelStatements()
    {
        var compilation = CreateCompilation("""
            var text = "a";
            Modify(ref text);
            object boxed = text;

            static void Modify(ref string value) => value = "b";
            """, compilationOptions: DefaultCompilationOptions.WithOutputKind(OutputKind.ConsoleApplication));
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.False(boxed.TryGetConstantValue(out var value, default));
        Assert.Null(value);
    }

    [Fact]
    public void TryGetConstantValue_FollowsLocalInitializersInTopLevelStatements()
    {
        var compilation = CreateCompilation("""
            var text = "a";
            System.Console.WriteLine("unrelated");
            object boxed = text;
            """, compilationOptions: DefaultCompilationOptions.WithOutputKind(OutputKind.ConsoleApplication));
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.True(boxed.TryGetConstantValue(out var value, default));
        Assert.Equal("a", value);
    }

    [Fact]
    public void TryGetConstantValue_ReturnsFalseWhenABackwardGotoCanReachTheReadAfterAWrite()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M(bool condition)
                {
                    var value = "a";
                Loop:
                    if (condition) { }
                    object boxed = value;
                    value = "b";
                    if (condition) goto Loop;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.False(boxed.TryGetConstantValue(out var value, default));
        Assert.Null(value);
    }

    [Fact]
    public void TryGetConstantValue_ReturnsFalseWhenAGotoCanSkipAnAssignment()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M(bool condition)
                {
                    var value = "a";
                    if (condition) goto Skip;
                    value = "b";
                Skip:
                    object boxed = value;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.False(boxed.TryGetConstantValue(out var value, default));
        Assert.Null(value);
    }

    [Fact]
    public void TryGetConstantValue_IsNotAffectedByAJumpInAnotherMethod()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M()
                {
                    var value = 42;
                    object boxed = value;
                }

                public void Other(bool condition)
                {
                Loop:
                    if (condition) goto Loop;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.True(boxed.TryGetConstantValue(out var value, default));
        Assert.Equal(42, value);
    }

    [Fact]
    public void GetActualType_ReturnsTheDeclaredTypeWhenABackwardGotoCanReachTheReadAfterAWrite()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M(bool condition)
                {
                    object value = 42;
                Loop:
                    if (condition) { }
                    object boxed = value;
                    value = "b";
                    if (condition) goto Loop;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.Equal(SpecialType.System_Object, boxed.GetActualType(default)?.SpecialType);
    }

    [Fact]
    public void GetActualType_ReturnsTheDeclaredTypeWhenTheValueHasNoType()
    {
        var compilation = CreateCompilation("""
            using System;
            public class Sample
            {
                public void M()
                {
                    Type type = null;
                    object boxed = type;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.Equal("System.Type", boxed.GetActualType(default)?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted)));
    }

    [Fact]
    public void GetActualType_ReturnsTheAssignedTypeWhenTheValueHasNoType()
    {
        var compilation = CreateCompilation("""
            using System;
            public class Sample
            {
                public void M()
                {
                    object value = default(int);
                    value = null;
                    object boxed = value;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.Equal(SpecialType.System_Object, boxed.GetActualType(default)?.SpecialType);
    }

    [Fact]
    public void GetActualType_WithoutDataFlowAnalysis_OnlyUnwrapsConversions()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M()
                {
                    object value = 42;
                    object boxed = value;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.Equal(SpecialType.System_Int32, boxed.GetActualType(useDataFlowAnalysis: true, default)?.SpecialType);
        Assert.Equal(SpecialType.System_Object, boxed.GetActualType(useDataFlowAnalysis: false, default)?.SpecialType);
    }

    [Fact]
    public void TryGetConstantValue_WithoutDataFlowAnalysis_OnlyUsesTheUnwrappedOperationValue()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M()
                {
                    var value = 42;
                    object boxed = value;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.True(boxed.TryGetConstantValue(useDataFlowAnalysis: true, out var flowValue, default));
        Assert.Equal(42, flowValue);
        Assert.False(boxed.TryGetConstantValue(useDataFlowAnalysis: false, out var unwrappedValue, default));
        Assert.Null(unwrappedValue);
    }

    // The writes in loops
    [Theory]
    [InlineData("int i = 0; while (P(i) < 3) { i++; }", null)]
    [InlineData("int i = 0; do { i++; } while (P(i) < 3);", null)]
    [InlineData("for (int i = 0; P(i) < 3; i++) { }", null)]
    [InlineData("for (int i = 0; i + P(i) < 3; i++) { }", null)]
    [InlineData("int i; for (i = 0; i < 3; i++) { } P(i);", null)]
    [InlineData("int x = 1; foreach (var a in new[] { x = 2 }) { x++; } P(x);", null)]
    [InlineData("int x = 1; foreach (var a in new[] { 1, 2 }) { P(x); x = 2; }", null)]
    [InlineData("int x = 0; while (x < 9) { x = 5; P(x); x = 9; }", 5)]
    [InlineData("int i = 0; while (P(i) > 0) { }", 0)]
    [InlineData("for (int i = 0; P(i) > 0; ) { }", 0)]
    [InlineData("int x = 1; for (int j = P(x); j < 3; j++) { x++; }", 1)]
    [InlineData("int x = 1; foreach (var a in new int[P(x)]) { x++; }", 1)]
    // The writes that do not always run
    [InlineData("int x; if ((x = 2) > 0) x++; P(x);", null)]
    [InlineData("int x = 1; bool b = Bool(false) && (x = 2) > 0; P(x);", null)]
    [InlineData("int x = 1; bool b = Bool(true) || (x = 2) > 0; P(x);", null)]
    [InlineData("int x = 1; int b = Bool(false) ? (x = 2) : 0; P(x);", null)]
    [InlineData("int x = 1; int b = Bool(false) switch { true => x = 2, _ => 0 }; P(x);", null)]
    [InlineData("int x = 1; string s = \"a\"; s ??= (x = 2).ToString(); P(x);", null)]
    [InlineData("int x = 1; string s = \"a\"; s = s ?? (x = 2).ToString(); P(x);", null)]
    [InlineData("int x = 1; string s = null; s?.Substring(x = 2); P(x);", null)]
    [InlineData("int x = 1; System.Diagnostics.Debug.Assert((x = 2) > 0); P(x);", null)]
    [InlineData("int x = 1; Partial(x = 2); P(x);", null)]
    [InlineData("int x = 1; if (Bool(false)) { x = 2; } P(x);", null)]
    [InlineData("int x = 1; int y = Int(x = 2); P(x);", 2)]
    [InlineData("int x, y; y = x = 2; P(x);", 2)]
    [InlineData("int x = 1; bool b = (x = 2) > 0 && Bool(true); P(x);", 2)]
    // The writes in the statement of the read
    [InlineData("int x = 1; Ints(x++, P(x));", null)]
    [InlineData("int x = 1; Ints(Out(out x), P(x));", null)]
    [InlineData("int x = 0; x = (x = 2) + 1; P(x);", null)]
    [InlineData("int x = 0; x = (x = 2) + P(x);", null)]
    [InlineData("int x = 1, y = x++, z = P(x);", null)]
    [InlineData("int x = 1, y = x++; P(x);", null)]
    [InlineData("int x = 1, y = P(x);", 1)]
    [InlineData("int x = 1; x = P(x) + 1;", 1)]
    [InlineData("int x = 1; x += P(x);", 1)]
    [InlineData("int x = 1; if (P(x) > 0) { x = 2; }", 1)]
    [InlineData("int x = 0; x = (x = 2) + 1; x = 4; P(x);", 4)]
    // The tuples
    [InlineData("int x = 1, y = 0; (x, y) = (2, 3); P(x);", null)]
    [InlineData("int x = 1, y = 0, z = 0; ((x, y), z) = ((2, 3), 4); P(x);", null)]
    [InlineData("int x = 1, y = 0; (x, y) = (P(x) + 1, 3);", 1)]
    // The references
    [InlineData("int x = 0; ref int r = ref x; x = 1; r = 5; P(x);", null)]
    [InlineData("int x = 0; ref int r = ref x; r = 1; x = 5; P(r);", null)]
    [InlineData("int x = 0; var s = System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref x, 1); x = 1; s[0] = 5; P(x);", null)]
    [InlineData("int x = 0; unsafe { int* p = &x; x = 1; *p = 5; P(x); }", null)]
    [InlineData("int x = 1; x.Increment(); P(x);", null)]
    [InlineData("int x = 1; System.Threading.Interlocked.Increment(ref x); P(x);", null)]
    [InlineData("int x = 1; System.Threading.Interlocked.Increment(ref x); x = 3; P(x);", 3)]
    [InlineData("int x = 1; x.ToString(); P(x);", 1)]
    // The other functions
    [InlineData("int x = 1; System.Action a = () => x = 2; a(); P(x);", null)]
    [InlineData("int x = 1; Local(); P(x); void Local() => x = 2;", null)]
    [InlineData("int x = 1; System.Action a = () => { int y = 1; y = 2; P(y); }; a();", 2)]
    [InlineData("int x = 1; var q = from a in new[] { x } select a; P(x);", 1)]
    // The conversions
    [InlineData("long x = 3; P(x);", 3L)]
    [InlineData("float x = 16777217; P(x);", 16777216f)]
    [InlineData("double x = 0; x = 3; P(x);", 3d)]
    [InlineData("object x = 42; P(x);", 42)]
    [InlineData("long x = 3; object y = x; P(y);", 3L)]
    [InlineData("int? x = 3; P(x);", 3)]
    [InlineData("long? x = 3; P(x);", null)]
    [InlineData("Wrapper x = 3; P(x);", null)]
    [InlineData("System.FormattableString x = $\"a\"; P(x);", null)]
    [InlineData("object o = \"a\"; while (P(o) is string) { o = 3; }", null)]
    [InlineData("object x = \"a\"; x = 1; P(x);", 1)]
    [InlineData("string x = (\"a\"); P(x);", "a")]
    // The implicit numeric conversions of a value that is not a constant expression
    [InlineData("int x = 3; P<long>(x);", 3L)]
    [InlineData("int x = 3; P<double>(x);", 3d)]
    [InlineData("int x = 16777217; P<float>(x);", 16777216f)]
    [InlineData("int x = 3; long y = x; P(y);", 3L)]
    [InlineData("int x = 3; long y = x; object z = y; P(z);", 3L)]
    [InlineData("int x = 3; long y = x; long? z = y; P(z);", 3L)]
    [InlineData("int x = 16777217; float y = x; double z = y; P(z);", 16777216d)]
    [InlineData("int x = 16777217; double y = x; P(y);", 16777217d)]
    [InlineData("long x = 9007199254740993; P<double>(x);", 9007199254740992d)]
    [InlineData("long x = long.MinValue; P<float>(x);", -9223372036854775808f)]
    [InlineData("ulong x = ulong.MaxValue; P<double>(x);", 18446744073709551616d)]
    [InlineData("float x = 0.1f; P<double>(x);", (double)0.1f)]
    [InlineData("float x = float.NaN; P<double>(x);", double.NaN)]
    [InlineData("sbyte x = -1; P<short>(x);", (short)-1)]
    [InlineData("sbyte x = -1; short y = x; int z = y; P<long>(z);", -1L)]
    [InlineData("byte x = 255; P<short>(x);", (short)255)]
    [InlineData("byte x = 255; P<ushort>(x);", (ushort)255)]
    [InlineData("char x = 'a'; P<ushort>(x);", (ushort)97)]
    [InlineData("char x = 'a'; P<int>(x);", 97)]
    [InlineData("ushort x = 65535; P<uint>(x);", 65535u)]
    [InlineData("uint x = uint.MaxValue; P<long>(x);", 4294967295L)]
    [InlineData("uint x = uint.MaxValue; P<ulong>(x);", 4294967295ul)]
    [InlineData("checked { int x = 3; P<long>(x); }", 3L)]
    [InlineData("int x = 3; x++; P<long>(x);", null)]
    // The other conversions of a value that is not a constant expression
    [InlineData("int x = 3; P((long)x);", null)]
    [InlineData("long x = 3; P((int)x);", null)]
    [InlineData("int x = 3; P<long>((short)x);", null)]
    [InlineData("int x = 3; P<long?>(x);", null)]
    [InlineData("int? x = 3; P<long?>(x);", null)]
    [InlineData("int x = 3; P<nint>(x);", null)]
    [InlineData("nint x = 3; P<long>(x);", null)]
    [InlineData("nuint x = 3; P<double>(x);", null)]
    [InlineData("int x = 3; P((System.DayOfWeek)x);", null)]
    [InlineData("System.DayOfWeek x = System.DayOfWeek.Monday; P((int)x);", null)]
    [InlineData("int x = 3; P<Wrapper>(x);", null)]
    [InlineData("short x = 3; P<Wrapper>(x);", null)]
    public void TryGetConstantValue_ReturnsTheValuesOfTheExecution(string body, object? expectedValue)
    {
        var compilation = CreateCompilation($$"""
            #nullable disable
            using System.Collections.Generic;
            using System.Linq;

            public class Wrapper
            {
                public static implicit operator Wrapper(int value) => new Wrapper();
            }

            public static class Extensions
            {
                public static void Increment(ref this int value) => value++;
            }

            public static partial class Sample
            {
                public static readonly List<object> Values = new List<object>();

                private static T P<T>(T value)
                {
                    Values.Add(value);
                    if (Values.Count > 100)
                        throw new System.InvalidOperationException("The loop does not end");

                    return value;
                }

                private static bool Bool(bool value) => value;
                private static int Int(int value) => value;
                private static void Ints(int a, int b) { }
                private static int Out(out int value) => value = 7;
                static partial void Partial(int value);

                public static void M()
                {
                    {{body}}
                }
            }
            """, compilationOptions: DefaultCompilationOptions.WithAllowUnsafe(enabled: true));
        var values = Execute(compilation, "Sample", "M", "Values");
        var operation = GetArgumentOperation(GetSemanticModel(compilation), "P");

        Assert.NotEmpty(values);
        Assert.Equal(expectedValue is not null, operation.TryGetConstantValue(out var constantValue, default));
        Assert.Equal(expectedValue, constantValue);
        if (expectedValue is not null)
        {
            Assert.All(values, value => Assert.Equal(expectedValue, value));
        }

        var actualType = operation.GetActualType(default).GetUnderlyingNullableTypeOrSelf();
        Assert.All(values, value =>
        {
            var valueType = compilation.GetTypeByMetadataName(value!.GetType().FullName!);

            // The type of the FormattableString is internal
            Assert.True(valueType is null || valueType.IsAssignableTo(actualType), $"{valueType} is not assignable to {actualType}");
        });
    }

    [Theory]
    [InlineData("long x = 3;", "long", 3L)]
    [InlineData("float x = 16777217;", "float", 16777216f)]
    [InlineData("E x = 0;", "E", 0)]
    [InlineData("System.Xml.Linq.XName x = \"a\";", "System.Xml.Linq.XName", null)]
    [InlineData("Wrapper x = 3;", "Wrapper", null)]
    [InlineData("System.FormattableString x = $\"a\";", "System.FormattableString", null)]
    [InlineData("object x = 42;", "int", 42)]
    [InlineData("object x = (long)42;", "long", 42L)]
    [InlineData("int? x = 42;", "int", 42)]
    [InlineData("long? x = 42;", "long?", null)]
    [InlineData("IEnumerable<int> x = new List<int>();", "System.Collections.Generic.List<int>", null)]
    [InlineData("IEnumerable<int> x = (new List<int>());", "System.Collections.Generic.List<int>", null)]
    [InlineData("List<int> x = new();", "System.Collections.Generic.List<int>", null)]
    [InlineData("List<int> x = [1];", "System.Collections.Generic.List<int>", null)]
    [InlineData("object x = new List<int>();", "System.Collections.Generic.List<int>", null)]
    [InlineData("dynamic x = 42;", "int", 42)]
    public void GetActualType_StopsAtTheConversionsThatChangeTheValue(string declaration, string expectedType, object? expectedConstant)
    {
        var compilation = CreateCompilation($$"""
            using System.Collections.Generic;

            public enum E { A }

            public class Wrapper
            {
                public static implicit operator Wrapper(int value) => new Wrapper();
            }

            public class Sample
            {
                private static void P(object value) { }

                public void M()
                {
                    {{declaration}}
                    P(x);
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var read = GetArgumentOperation(semanticModel, "P");
        var value = semanticModel.GetOperation(semanticModel.SyntaxTree.GetRoot().DescendantNodes().OfType<LocalDeclarationStatementSyntax>().Single())!
            .Descendants().OfType<IVariableInitializerOperation>().Single().Value;

        Assert.Equal(expectedType, read.GetActualType(default)?.ToDisplayString());
        Assert.Equal(expectedType, value.GetActualType(useDataFlowAnalysis: false, default)?.ToDisplayString());
        Assert.Equal(expectedConstant is not null, read.TryGetConstantValue(out var readConstant, default));
        Assert.Equal(expectedConstant, readConstant);
        Assert.Equal(expectedConstant is not null, value.TryGetConstantValue(useDataFlowAnalysis: false, out var valueConstant, default));
        Assert.Equal(expectedConstant, valueConstant);
    }

    [Fact]
    public void TryGetConstantValue_ReturnsTheConvertedValueForDecimal()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                private static void P(decimal value) { }

                public void M()
                {
                    decimal x = 3;
                    P(x);
                }
            }
            """);
        var read = GetArgumentOperation(GetSemanticModel(compilation), "P");

        Assert.Equal(SpecialType.System_Decimal, read.GetActualType(default)?.SpecialType);
        Assert.True(read.TryGetConstantValue(out var value, default));
        Assert.Equal(3m, value);
    }

    [Theory]
    [InlineData("int x = 3;", "3")]
    [InlineData("ulong x = ulong.MaxValue;", "18446744073709551615")]
    [InlineData("int y = -3; long x = y;", "-3")]
    public void TryGetConstantValue_AppliesTheImplicitNumericConversionsToDecimal(string body, string expectedValue)
    {
        var compilation = CreateCompilation($$"""
            public class Sample
            {
                private static void P(decimal value) { }

                public void M()
                {
                    {{body}}
                    P(x);
                }
            }
            """);
        var read = GetArgumentOperation(GetSemanticModel(compilation), "P");

        Assert.Equal(SpecialType.System_Decimal, read.GetActualType(default)?.SpecialType);
        Assert.True(read.TryGetConstantValue(out var value, default));
        Assert.Equal(decimal.Parse(expectedValue, CultureInfo.InvariantCulture), value);
    }

    [Fact]
    public void TryGetConstantValue_WithoutDataFlowAnalysis_DoesNotApplyTheNumericConversionsToTheValueOfALocal()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                private static void P(long value) { }

                public void M()
                {
                    int x = 3;
                    P(x);
                }
            }
            """);
        var read = GetArgumentOperation(GetSemanticModel(compilation), "P");

        Assert.False(read.TryGetConstantValue(useDataFlowAnalysis: false, out var value, default));
        Assert.Null(value);
    }

    [Theory]
    // The tuple assignments
    [InlineData("class C { private readonly int _f = 1; private readonly int _g; public C() { (_f, _g) = (2, 3); } void M() => P(_f); static void P(int x) { } }", null)]
    [InlineData("class C { private readonly int _f = 1; private readonly int _g; public C() { ((_g, this._f), _) = ((2, 3), 4); } void M() => P(_f); static void P(int x) { } }", null)]
    [InlineData("class C { private int F { get; } = 1; private int G { get; } public C() { (F, G) = (2, 3); } void M() => P(F); static void P(int x) { } }", null)]
    [InlineData("class C { private readonly int _f = 1; private readonly int _g; public C() { (_g, _) = (2, 3); } void M() => P(_f); static void P(int x) { } }", 1)]
    // The other writes
    [InlineData("static class E { public static void Increment(ref this int x) => x++; } class C { private readonly int _f = 1; public C() { _f.Increment(); } void M() => P(_f); static void P(int x) { } }", null)]
    [InlineData("class C { private readonly int _f = 1; public unsafe C() { fixed (int* p = &_f) { *p = 2; } } void M() => P(_f); static void P(int x) { } }", null)]
    [InlineData("class C<T> { private readonly int _f = 1; public C() { _f = 2; } static void M() => P(new C<int>()._f); static void P(int x) { } }", null)]
    [InlineData("partial class C { private readonly int _f = 1; void M() => P(_f); static void P(int x) { } } partial class C { public C() { _f = 2; } }", null)]
    // The default value of a struct
    [InlineData("struct C { private readonly int _f = 5; public C() { } void M() => P(_f); static void P(int x) { } }", null)]
    [InlineData("struct C { private int F { get; } = 5; public C() { } void M() => P(F); static void P(int x) { } }", null)]
    [InlineData("struct C { private static readonly int F = 5; void M() => P(F); static void P(int x) { } }", 5)]
    // The conversion of the initializer
    [InlineData("class C { private readonly long _f = 1; void M() => P(_f); static void P(long x) { } }", 1L)]
    [InlineData("class C { private long F { get; } = 1; void M() => P(F); static void P(long x) { } }", 1L)]
    public void TryGetConstantValue_FollowsTheInitializerOfAMemberOnlyWhenNothingElseWritesIt(string source, object? expectedValue)
    {
        var compilation = CreateCompilation(source, compilationOptions: DefaultCompilationOptions.WithAllowUnsafe(enabled: true));
        var read = GetArgumentOperation(GetSemanticModel(compilation), "P");

        Assert.Equal(expectedValue is not null, read.TryGetConstantValue(out var value, default));
        Assert.Equal(expectedValue, value);
    }

#if CSHARP14_OR_GREATER
    [Theory]
    [InlineData("class C { private int F { get => field + 1; } = 5; void M() => P(F); static void P(int x) { } }", null)]
    [InlineData("class C { private int F { get { return field + 1; } } = 5; void M() => P(F); static void P(int x) { } }", null)]
    [InlineData("partial class C { private partial int F { get; } = 5; private partial int F { get => field + 1; } void M() => P(F); static void P(int x) { } }", null)]
    public void TryGetConstantValue_DoesNotFollowTheInitializerOfAPropertyWithAGetter(string source, object? expectedValue)
    {
        var compilation = CreateCompilation(source, parseOptions: CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp14));
        var read = GetArgumentOperation(GetSemanticModel(compilation), "P");

        Assert.Equal(expectedValue is not null, read.TryGetConstantValue(out var value, default));
        Assert.Equal(expectedValue, value);
    }

    [Theory]
    [InlineData("ref int", null)]
    [InlineData("int", 1)]
    public void TryGetConstantValue_UsesTheReceiverOfTheExtensionBlocks(string receiver, object? expectedValue)
    {
        var compilation = CreateCompilation($$"""
            static class E
            {
                extension({{receiver}} x)
                {
                    public void Increment() => x++;
                }
            }

            class C
            {
                static void P(int x) { }

                void M()
                {
                    int x = 1;
                    x.Increment();
                    P(x);
                }
            }
            """, parseOptions: CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp14));
        var read = GetArgumentOperation(GetSemanticModel(compilation), "P");

        Assert.Equal(expectedValue is not null, read.TryGetConstantValue(out var value, default));
        Assert.Equal(expectedValue, value);
    }
#endif

    [Fact]
    public void TryGetConstantValue_ReadsAllTheLocalsAndMembersOfAType()
    {
        // The writes are searched once for all the reads of the type
        const int Count = 200;
        var source = new StringBuilder();
        source.AppendLine("class C { static void P(object x) { } int g;");
        for (var i = 0; i < Count; i++)
        {
            source.AppendLine(CultureInfo.InvariantCulture, $"private readonly string f{i} = \"f{i}\"; void M{i}() {{ g = 1; P(f{i}); }}");
        }

        source.AppendLine("void M() { int shared;");
        for (var i = 0; i < Count; i++)
        {
            source.AppendLine(CultureInfo.InvariantCulture, $"var v{i} = \"a\"; v{i} = \"v{i}\"; P(v{i}); shared = {i}; P(shared);");
        }

        source.AppendLine("} }");
        var semanticModel = GetSemanticModel(CreateCompilation(source.ToString()));
        var values = new List<object?>();
        foreach (var argument in GetArguments(semanticModel, "P"))
        {
            Assert.True(semanticModel.GetOperation(argument)!.TryGetConstantValue(out var value, default), argument.ToString());
            values.Add(value);
        }

        var expectedValues = Enumerable.Range(0, Count).Select(i => (object?)$"f{i}")
            .Concat(Enumerable.Range(0, Count).SelectMany(i => new object?[] { $"v{i}", i }));
        Assert.Equal(expectedValues, values);
    }

    [Fact]
    public void IsPrimaryConstructor_ReturnsTrueForPrimaryClassConstructor()
    {
        var compilation = CreateCompilation("""
            public class Customer(string name);
            """);
        var type = GetRequiredType(compilation, "Customer");
        var constructor = type.InstanceConstructors.Single(method => method.Parameters.Length == 1);

        Assert.True(constructor.IsPrimaryConstructor(default));
    }

    [Fact]
    public void IsInterfaceImplementation_ReturnsTrueForMethodsPropertiesAndEvents()
    {
        var compilation = CreateCompilation("""
            using System;

            public interface ISample
            {
                void M();
                string Property { get; }
                event EventHandler? Changed;
            }

            public class Sample : ISample
            {
                public void M() { }
                string ISample.Property => "";
                event EventHandler? ISample.Changed { add { } remove { } }
                public void Other() { }
            }
            """);
        var type = GetRequiredType(compilation, "Sample");
        var method = GetRequiredMethod(type, "M");
        var property = type.GetMembers().OfType<IPropertySymbol>().Single(symbol => symbol.ExplicitInterfaceImplementations.Length == 1);
        var @event = type.GetMembers().OfType<IEventSymbol>().Single(symbol => symbol.ExplicitInterfaceImplementations.Length == 1);
        var other = GetRequiredMethod(type, "Other");

        Assert.True(method.IsInterfaceImplementation());
        Assert.True(property.IsInterfaceImplementation());
        Assert.True(@event.IsInterfaceImplementation());
        Assert.False(other.IsInterfaceImplementation());
    }

    [Fact]
    public void GetImplementingInterfaceSymbol_ReturnsImplementedMethodPropertyAndEvent()
    {
        var compilation = CreateCompilation("""
            using System;

            public interface ISample
            {
                void M();
                string Property { get; }
                event EventHandler? Changed;
            }

            public class Sample : ISample
            {
                public void M() { }
                string ISample.Property => "";
                event EventHandler? ISample.Changed { add { } remove { } }
            }
            """);
        var type = GetRequiredType(compilation, "Sample");
        var method = GetRequiredMethod(type, "M");
        var property = type.GetMembers().OfType<IPropertySymbol>().Single(symbol => symbol.ExplicitInterfaceImplementations.Length == 1);
        var @event = type.GetMembers().OfType<IEventSymbol>().Single(symbol => symbol.ExplicitInterfaceImplementations.Length == 1);

        Assert.Equal("M", method.GetImplementedInterfaceMember()?.Name);
        Assert.Equal("Property", property.GetImplementedInterfaceMember()?.Name);
        Assert.Equal("Changed", @event.GetImplementedInterfaceMember()?.Name);
    }

    [Fact]
    public void IsOrOverrideMethod_ReturnsTrueForTheMethodAndItsOverrides()
    {
        var compilation = CreateCompilation("""
            public class Base
            {
                public virtual string M() => "";
                public void Other() { }
            }

            public class Derived : Base
            {
                public override string M() => "";
            }
            """);
        var baseType = GetRequiredType(compilation, "Base");
        var derivedType = GetRequiredType(compilation, "Derived");
        var baseMethod = GetRequiredMethod(baseType, "M");
        var derivedMethod = GetRequiredMethod(derivedType, "M");
        var other = GetRequiredMethod(baseType, "Other");

        Assert.True(derivedMethod.IsOrOverrides(baseMethod));
        Assert.True(baseMethod.IsOrOverrides(baseMethod));
        Assert.False(other.IsOrOverrides(baseMethod));
    }

    [Fact]
    public void Override_ReturnsTrueWhenMethodOverridesBaseSymbol()
    {
        var compilation = CreateCompilation("""
            public class Base
            {
                public virtual string M() => "";
                public void Other() { }
            }

            public class Derived : Base
            {
                public override string M() => "";
            }
            """);
        var baseType = GetRequiredType(compilation, "Base");
        var derivedType = GetRequiredType(compilation, "Derived");
        var baseMethod = GetRequiredMethod(baseType, "M");
        var derivedMethod = GetRequiredMethod(derivedType, "M");
        var other = GetRequiredMethod(baseType, "Other");

        Assert.True(derivedMethod.Overrides(baseMethod));
        Assert.False(other.Overrides(baseMethod));
    }

    [Fact]
    public void IsOrOverrides_MatchesTheDefinitionOfAGenericType()
    {
        var compilation = CreateCompilation("""
            public class Base<T>
            {
                public virtual void N() { }
                public virtual void Other() { }
            }

            public class Derived : Base<int>
            {
                public override void N() { }
            }

            public class MoreDerived : Derived
            {
                public override void N() { }
            }
            """);
        var baseType = GetRequiredType(compilation, "Base`1");
        var definition = GetRequiredMethod(baseType, "N");
        var derivedType = GetRequiredType(compilation, "Derived");
        var constructed = GetRequiredMethod(derivedType.BaseType!, "N");
        var otherConstructed = GetRequiredMethod(baseType.Construct(compilation.GetSpecialType(SpecialType.System_String)), "N");
        foreach (var method in new[] { GetRequiredMethod(derivedType, "N"), GetRequiredMethod(GetRequiredType(compilation, "MoreDerived"), "N") })
        {
            Assert.True(method.IsOrOverrides(definition));
            Assert.True(method.IsOrOverrides(constructed));
            Assert.False(method.IsOrOverrides(otherConstructed));
            Assert.False(method.IsOrOverrides(GetRequiredMethod(baseType, "Other")));
            Assert.True(method.Overrides(definition));
            Assert.True(method.Overrides(constructed));
            Assert.False(method.Overrides(otherConstructed));
        }

        Assert.True(constructed.IsOrOverrides(definition));
        Assert.False(constructed.Overrides(definition));
        Assert.False(definition.IsOrOverrides(constructed));
    }

    [Fact]
    public void IsInterfaceImplementation_ReturnsTheInterfaceMemberOfEachKindOfMember()
    {
        var compilation = CreateCompilation("""
            using System;
            using System.Runtime.CompilerServices;

            public interface IRead { int P { get; } }
            public interface IWrite { int P { set; } }
            public interface ISample<T> : IRead, IWrite
            {
                void M();
                void M(int value);
                void G<U>(U value);
                int this[int index] { get; }
                event EventHandler E;
                static abstract ISample<T> operator +(ISample<T> left, T right);
            }

            public class Sample : ISample<string>
            {
                public Sample() { }
                public void M() { }
                public void M(int value) { }
                public void M(string value) { }
                public void G<U>(U value) { }
                public int P { get; set; }
                [IndexerName("Custom")]
                public int this[int index] { get => 0; set { } }
                public event EventHandler E;
                static ISample<string> ISample<string>.operator +(ISample<string> left, string right) => left;
                public int Other { get; set; }
            }
            """);
        var type = GetRequiredType(compilation, "Sample");
        var actual = type.GetMembers()
            .Where(member => member is IMethodSymbol or IPropertySymbol or IEventSymbol)
            .Select(member => (Member: member, Implemented: member switch
            {
                IMethodSymbol method => method.GetImplementedInterfaceMember(),
                IPropertySymbol property => property.GetImplementedInterfaceMember(),
                _ => (ISymbol?)((IEventSymbol)member).GetImplementedInterfaceMember(),
            }))
            .ToArray();

        Assert.All(actual, item =>
        {
            Assert.Equal(item.Implemented is not null, item.Member.IsOverrideOrInterfaceImplementation());

            // The result is the one of the search among all the members of the interfaces
            var expected = item.Member is IMethodSymbol { ExplicitInterfaceImplementations: [var explicitMember] }
                ? explicitMember
                : type.AllInterfaces.SelectMany(i => i.GetMembers()).FirstOrDefault(member => SymbolEqualityComparer.Default.Equals(type.FindImplementationForInterfaceMember(member), item.Member));
            Assert.True(SymbolEqualityComparer.Default.Equals(expected, item.Implemented), $"{item.Member}: expected {expected}, actual {item.Implemented}");
        });
        Assert.Equal(12, actual.Count(item => item.Implemented is not null));
    }

#if CSHARP13_OR_GREATER
    [Fact]
    public void IsInterfaceImplementation_ReturnsTrueForBothPartsOfAPartialMember()
    {
        var compilation = CreateCompilation("""
            public interface I { void M(); int P { get; } }
            public partial class Impl : I { public partial void M(); public partial int P { get; } public partial void Other(); }
            public partial class Impl { public partial void M() { } public partial int P { get => 1; } public partial void Other() { } }
            """, parseOptions: CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp13));
        var semanticModel = GetSemanticModel(compilation);
        var interfaceType = GetRequiredType(compilation, "I");
        var members = semanticModel.SyntaxTree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>()
            .SelectMany(declaration => declaration.Members)
            .Select(member => semanticModel.GetDeclaredSymbol(member)!)
            .ToArray();

        Assert.Equal(["M", "P", "Other", "M", "P", "Other"], members.Select(member => member.Name));
        foreach (var member in members)
        {
            Assert.Equal(member.Name is not "Other", member.IsOverrideOrInterfaceImplementation());
            if (member is IPropertySymbol property)
            {
                Assert.Equal<ISymbol?>(GetRequiredProperty(interfaceType, "P"), property.GetImplementedInterfaceMember(), SymbolEqualityComparer.Default);
                Assert.Equal<ISymbol?>(GetRequiredProperty(interfaceType, "P").GetMethod, property.GetMethod!.GetImplementedInterfaceMember(), SymbolEqualityComparer.Default);
            }
            else if (member.Name is "M")
            {
                Assert.Equal<ISymbol?>(GetRequiredMethod(interfaceType, "M"), ((IMethodSymbol)member).GetImplementedInterfaceMember(), SymbolEqualityComparer.Default);
            }
        }
    }
#endif

// Roslyn 5.0 overflows the stack when it compiles a partial event that implements an interface
#if ROSLYN_5_3_OR_GREATER
    [Fact]
    public void IsInterfaceImplementation_ReturnsTrueForBothPartsOfAPartialEvent()
    {
        var compilation = CreateCompilation("""
            public interface I { event System.Action E; }
            public partial class Impl : I { public partial event System.Action E; }
            public partial class Impl { public partial event System.Action E { add { } remove { } } }
            """, parseOptions: CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp14));
        var definition = Assert.Single(GetRequiredType(compilation, "Impl").GetMembers("E").OfType<IEventSymbol>());

        Assert.True(definition.IsInterfaceImplementation());
        Assert.True(definition.PartialImplementationPart!.IsInterfaceImplementation());
        Assert.True(definition.PartialImplementationPart!.AddMethod!.IsInterfaceImplementation());
        Assert.True(definition.PartialImplementationPart!.RemoveMethod!.IsInterfaceImplementation());
    }
#endif

    [Fact]
    public void GetReturnTypeAttribute_ReturnsMatchingReturnAttribute()
    {
        var compilation = CreateCompilation("""
            using System;

            public class BaseAttribute : Attribute;
            public sealed class SpecialAttribute : BaseAttribute;

            public class Sample
            {
                [return: Special]
                public string M() => "";
            }
            """);
        var type = GetRequiredType(compilation, "Sample");
        var baseAttribute = GetRequiredType(compilation, "BaseAttribute");
        var method = GetRequiredMethod(type, "M");

        Assert.NotNull(method.GetReturnTypeAttribute(baseAttribute));
        Assert.Null(method.GetReturnTypeAttribute(baseAttribute, inherits: false));
    }

    [Fact]
    public void HasReturnTypeAttribute_ReturnsTrueWhenReturnAttributeMatches()
    {
        var compilation = CreateCompilation("""
            using System;

            public class BaseAttribute : Attribute;
            public sealed class SpecialAttribute : BaseAttribute;

            public class Sample
            {
                [return: Special]
                public string M() => "";
            }
            """);
        var type = GetRequiredType(compilation, "Sample");
        var baseAttribute = GetRequiredType(compilation, "BaseAttribute");
        var method = GetRequiredMethod(type, "M");

        Assert.True(method.HasReturnTypeAttribute(baseAttribute));
        Assert.False(method.HasReturnTypeAttribute(baseAttribute, inherits: false));
    }

    [Fact]
    public void HasReturnTypeAttribute_DoesNotConsiderAttributesAppliedToOverriddenMethods()
    {
        var compilation = CreateCompilation("""
            using System;

            public class BaseAttribute : Attribute;

            public class Parent
            {
                [return: Base]
                public virtual string M() => "";
            }

            public class Child : Parent
            {
                public override string M() => "";
            }
            """);
        var child = GetRequiredType(compilation, "Child");
        var baseAttribute = GetRequiredType(compilation, "BaseAttribute");
        var method = GetRequiredMethod(child, "M");

        Assert.False(method.HasReturnTypeAttribute(baseAttribute));
        Assert.Null(method.GetReturnTypeAttribute(baseAttribute));
    }

    [Fact]
    public void Ancestors_ReturnsOperationParents()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M()
                {
                    var value = 1;
                    _ = nameof(value);
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var argument = GetNameofArgumentOperation(semanticModel);

        Assert.Contains(argument.Ancestors(), operation => operation.Kind == OperationKind.NameOf);
    }

    [Fact]
    public void IsInNameofOperation_ReturnsTrueForNameofArgument()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M()
                {
                    var value = 1;
                    var other = value;
                    _ = nameof(value);
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var argument = GetNameofArgumentOperation(semanticModel);
        var other = GetInitializerOperation(semanticModel, "other");

        Assert.True(argument.IsInNameofOperation());
        Assert.False(other.IsInNameofOperation());
    }

    [Fact]
    public void UnwrapImplicitConversions_RemovesImplicitConversionsOnly()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M()
                {
                    int value = 42;
                    object boxed = value;
                    object explicitBoxed = (object)42;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");
        var explicitCast = GetInitializerOperation(semanticModel, "explicitBoxed");

        Assert.IsAssignableTo<ILocalReferenceOperation>(boxed.UnwrapImplicitConversions());
        Assert.Same(explicitCast, explicitCast.UnwrapImplicitConversions());
    }

    [Fact]
    public void InParameterOrder_SortsNamedArgumentsByParameterOrdinal()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M(string a, string b)
                {
                    object reordered = string.Equals(comparisonType: System.StringComparison.Ordinal, b: b, a: a);
                    object ordered = string.Equals(a, b, System.StringComparison.Ordinal);
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var reordered = (IInvocationOperation)GetInitializerOperation(semanticModel, "reordered").UnwrapImplicitConversions();
        var ordered = (IInvocationOperation)GetInitializerOperation(semanticModel, "ordered").UnwrapImplicitConversions();

        Assert.Equal(["comparisonType", "b", "a"], reordered.Arguments.Select(argument => argument.Parameter!.Name));
        Assert.Equal(["a", "b", "comparisonType"], reordered.Arguments.InParameterOrder().Select(argument => argument.Parameter!.Name));
        Assert.Equal(ordered.Arguments, ordered.Arguments.InParameterOrder());
    }

    [Fact]
    public void UnwrapConversions_RemovesImplicitAndExplicitConversions()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M()
                {
                    object boxed = (object)42;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var boxed = GetInitializerOperation(semanticModel, "boxed");

        Assert.IsAssignableTo<ILiteralOperation>(boxed.UnwrapConversions());
    }

    [Fact]
    public void UnwrapLabels_ReturnsTheLabeledOperationBody()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public object M()
                {
                label:
                    return (object)42;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var label = GetRequiredOperation<ILabeledOperation>(semanticModel);

        Assert.IsAssignableTo<IReturnOperation>(label.UnwrapLabels());
    }

    [Theory]
    [InlineData("class C { void M() { P(); } static int P() => 1; }", "C.M()")]
    [InlineData("class C { int M() => P(); static int P() => 1; }", "C.M()")]
    [InlineData("class C { C() { P(); } static int P() => 1; }", "C.C()")]
    [InlineData("class C { static C() { P(); } static int P() => 1; }", "C.C()")]
    [InlineData("class C { C(int x) { } C() : this(P()) { } static int P() => 1; }", "C.C()")]
    [InlineData("class C { ~C() { P(); } static int P() => 1; }", "C.~C()")]
    [InlineData("class C { int X { get { return P(); } } static int P() => 1; }", "C.X.get")]
    [InlineData("class C { int X { get => 1; set => P(); } static int P() => 1; }", "C.X.set")]
    [InlineData("class C { int X => P(); static int P() => 1; }", "C.X.get")]
    [InlineData("class C { int this[int i] => P(); static int P() => 1; }", "C.this[int].get")]
    [InlineData("class C { event System.Action E { add { P(); } remove { } } static int P() => 1; }", "C.E.add")]
    [InlineData("class C { public static C operator +(C a, C b) { P(); return a; } static int P() => 1; }", "C.operator +(C, C)")]
    [InlineData("class C { public static implicit operator int(C a) => P(); static int P() => 1; }", "C.implicit operator int(C)")]
    [InlineData("class C { void M() { void L() { P(); } L(); } static int P() => 1; }", "L()")]
    [InlineData("class C { void M() { System.Action a = () => { P(); }; } static int P() => 1; }", "lambda expression")]
    [InlineData("class C { void M() { System.Func<int> a = () => P(); } static int P() => 1; }", "lambda expression")]
    [InlineData("class C { System.Func<int> a = () => P(); static int P() => 1; }", "lambda expression")]
    [InlineData("class B(int x) { } class C(int y) : B(P()) { static int P() => 1; }", "C.C(int)")]
    [InlineData("class C { int a = P(); static int P() => 1; }", null)]
    [InlineData("class C { int X { get; } = P(); static int P() => 1; }", null)]
    public void GetContainingMethod_ReturnsTheClosestMethod(string source, string? expectedMethod)
    {
        var compilation = CreateCompilation(source);
        var operation = GetSemanticModel(compilation).GetOperation(GetSemanticModel(compilation).SyntaxTree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().First(node => node.ToString() is "P()"));

        Assert.NotNull(operation);
        Assert.Equal(expectedMethod, operation.GetContainingMethod(default)?.ToDisplayString());
    }

    [Fact]
    public void GetContainingMethod_ReturnsTheMethodThatContainsAFunction()
    {
        var compilation = CreateCompilation("""
            class C
            {
                void M()
                {
                    void L() { }
                    System.Action a = () => { };
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);

        Assert.Equal("C.M()", GetRequiredOperation<ILocalFunctionOperation>(semanticModel).GetContainingMethod(default)?.ToDisplayString());
        Assert.Equal("C.M()", semanticModel.GetOperation(semanticModel.SyntaxTree.GetRoot().DescendantNodes().OfType<LambdaExpressionSyntax>().Single())!.GetContainingMethod(default)?.ToDisplayString());
        Assert.Equal("C.M()", GetRequiredOperation<IMethodBodyOperation>(semanticModel).GetContainingMethod(default)?.ToDisplayString());
    }

    [Fact]
    public void GetContainingMethod_ReturnsTheEntryPointForTopLevelStatements()
    {
        var compilation = CreateCompilation("System.Console.WriteLine();", compilationOptions: DefaultCompilationOptions.WithOutputKind(OutputKind.ConsoleApplication));
        var operation = GetRequiredOperation<IInvocationOperation>(GetSemanticModel(compilation));

        Assert.Equal<ISymbol?>(compilation.GetEntryPoint(TestContext.Current.CancellationToken), operation.GetContainingMethod(default), SymbolEqualityComparer.Default);
    }

    [Fact]
    public void GetContainingMethod_ReturnsNearestMethodDeclarationSymbol()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M()
                {
                    var value = 1;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var value = GetInitializerOperation(semanticModel, "value");

        Assert.Equal("M", value.GetContainingMethod(default)?.Name);
    }

    [Fact]
    public void GetAttributes_ReturnsAttributesMatchingBaseTypeWhenInheritanceIsEnabled()
    {
        var compilation = CreateCompilation("""
            using System;

            public class BaseAttribute : Attribute;
            public sealed class SpecialAttribute : BaseAttribute;

            [Special]
            public class Sample;
            """);
        var type = GetRequiredType(compilation, "Sample");
        var baseAttribute = GetRequiredType(compilation, "BaseAttribute");

        var attribute = Assert.Single(type.GetAttributes(baseAttribute));
        Assert.Equal("SpecialAttribute", attribute.AttributeClass?.Name);
    }

    [Fact]
    public void GetFirstAttribute_ReturnsFirstMatchingAttribute()
    {
        var compilation = CreateCompilation("""
            using System;

            public class BaseAttribute : Attribute;
            public sealed class SpecialAttribute : BaseAttribute;

            [Special]
            public class Sample;
            """);
        var type = GetRequiredType(compilation, "Sample");
        var baseAttribute = GetRequiredType(compilation, "BaseAttribute");

        Assert.Equal("SpecialAttribute", type.GetFirstAttribute(baseAttribute)?.AttributeClass?.Name);
        Assert.Null(type.GetFirstAttribute(baseAttribute, inherits: false));
    }

    [Fact]
    public void HasAttribute_ReturnsTrueWhenSymbolHasMatchingAttribute()
    {
        var compilation = CreateCompilation("""
            using System;

            public class BaseAttribute : Attribute;
            public sealed class SpecialAttribute : BaseAttribute;

            [Special]
            public class Sample;
            """);
        var type = GetRequiredType(compilation, "Sample");
        var baseAttribute = GetRequiredType(compilation, "BaseAttribute");
        var specialAttribute = GetRequiredType(compilation, "SpecialAttribute");

        Assert.True(type.HasAttribute(baseAttribute));
        Assert.False(type.HasAttribute(baseAttribute, inherits: false));
        Assert.True(type.HasAttribute(specialAttribute, inherits: false));
    }

    [Fact]
    public void HasAttribute_DoesNotConsiderAttributesAppliedToBaseTypes()
    {
        var compilation = CreateCompilation("""
            using System;

            public class BaseAttribute : Attribute;

            [Base]
            public class Parent;
            public class Child : Parent;
            """);
        var child = GetRequiredType(compilation, "Child");
        var baseAttribute = GetRequiredType(compilation, "BaseAttribute");

        Assert.False(child.HasAttribute(baseAttribute));
        Assert.Empty(child.GetAttributes(baseAttribute));
        Assert.Null(child.GetFirstAttribute(baseAttribute));
    }

    [Fact]
    public void IsVisibleOutsideOfAssembly_ReturnsTrueForPublicAndProtectedSymbolChains()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public class PublicNested;
                protected class ProtectedNested;
                internal class InternalNested;
                private class PrivateNested;
            }
            """);
        var type = GetRequiredType(compilation, "Sample");

        Assert.True(type.GetTypeMembers("PublicNested").Single().IsVisibleOutsideOfAssembly());
        Assert.True(type.GetTypeMembers("ProtectedNested").Single().IsVisibleOutsideOfAssembly());
        Assert.False(type.GetTypeMembers("InternalNested").Single().IsVisibleOutsideOfAssembly());
        Assert.False(type.GetTypeMembers("PrivateNested").Single().IsVisibleOutsideOfAssembly());
    }

    [Fact]
    public void IsOverrideOrInterfaceImplementation_ReturnsTrueForOverridesAndInterfaceMembers()
    {
        var compilation = CreateCompilation("""
            public interface ISample
            {
                void InterfaceMethod();
            }

            public class Base
            {
                public virtual string Property => "";
            }

            public class Sample : Base, ISample
            {
                public override string Property => "";
                public void InterfaceMethod() { }
                public void Other() { }
            }
            """);
        var type = GetRequiredType(compilation, "Sample");
        var property = GetRequiredProperty(type, "Property");
        var interfaceMethod = GetRequiredMethod(type, "InterfaceMethod");
        var other = GetRequiredMethod(type, "Other");

        Assert.True(property.IsOverrideOrInterfaceImplementation());
        Assert.True(interfaceMethod.IsOverrideOrInterfaceImplementation());
        Assert.False(other.IsOverrideOrInterfaceImplementation());
    }

    [Fact]
    public void GetSymbolType_ReturnsTheDeclaredTypeForSupportedSymbolKinds()
    {
        var compilation = CreateCompilation("""
            public class Sample<T>
            {
                public string Field = "";
                public string Property { get; } = "";
                public int M(string parameter)
                {
                    string local = parameter;
                    return local.Length;
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var type = GetRequiredType(compilation, "Sample`1");
        var field = GetRequiredField(type, "Field");
        var property = GetRequiredProperty(type, "Property");
        var method = GetRequiredMethod(type, "M");
        var parameter = method.Parameters.Single();
        var local = GetRequiredLocal(semanticModel, "local");
        var typeParameter = type.TypeParameters.Single();

        Assert.Same(field.Type, field.GetSymbolType());
        Assert.Same(property.Type, property.GetSymbolType());
        Assert.Same(method.ReturnType, method.GetSymbolType());
        Assert.Same(parameter.Type, parameter.GetSymbolType());
        Assert.Same(local.Type, local.GetSymbolType());
        Assert.Same(type, type.GetSymbolType());
        Assert.Same(typeParameter, typeParameter.GetSymbolType());
    }

    [Fact]
    public void GetSymbolType_ReturnsTheTypeOfASetOnlyProperty()
    {
        var compilation = CreateCompilation("public class SetOnly { public int X { set { } } }");

        Assert.Equal(SpecialType.System_Int32, GetRequiredProperty(GetRequiredType(compilation, "SetOnly"), "X").GetSymbolType()?.SpecialType);
    }

    [Fact]
    public void GetFirstSourceLocation_ReturnsFirstLocationDeclaredInSource()
    {
        var compilation = CreateCompilation("""
            public class Sample;
            """);
        var type = GetRequiredType(compilation, "Sample");

        var location = type.GetFirstSourceLocation();

        Assert.NotNull(location);
        Assert.True(location!.IsInSource);
        Assert.EndsWith("Tests.cs", location.SourceTree?.FilePath);
    }

    [Fact]
    public void GetAllInterfacesIncludingThis_IncludesTheInterfaceWhenSymbolIsAnInterface()
    {
        var compilation = CreateCompilation("""
            public interface ISample;
            """);
        var type = GetRequiredType(compilation, "ISample");

        Assert.Contains(type, type.GetAllInterfacesIncludingSelf(), SymbolEqualityComparer.Default);
    }

    [Fact]
    public void GetAllInterfacesIncludingThis_DoesNotIncludeTheTypeWhenSymbolIsNotAnInterface()
    {
        var compilation = CreateCompilation("""
            public interface ISample;
            public class Sample : ISample;
            """);
        var type = GetRequiredType(compilation, "Sample");
        var interfaceType = GetRequiredType(compilation, "ISample");

        var interfaces = type.GetAllInterfacesIncludingSelf();

        Assert.Contains(interfaceType, interfaces, SymbolEqualityComparer.Default);
        Assert.DoesNotContain(type, interfaces, SymbolEqualityComparer.Default);
    }

    [Fact]
    public void GetAllInterfacesIncludingThis_DoesNotDuplicateSelfWhenAlreadyPresent()
    {
        var compilation = CreateCompilation("""
            public interface IBase;
            public interface ISample : IBase;
            """);
        var type = GetRequiredType(compilation, "ISample");

        var interfaces = type.GetAllInterfacesIncludingSelf();

        Assert.Equal(1, interfaces.Count(i => SymbolEqualityComparer.Default.Equals(i, type)));
    }

    [Fact]
    public void GetAllMembers_ReturnsMembersFromBaseTypes()
    {
        var compilation = CreateCompilation("""
            public class Base
            {
                public void BaseOnly() { }
            }

            public class Sample : Base
            {
                public void DerivedOnly() { }
            }
            """);
        var type = GetRequiredType(compilation, "Sample");
        var baseType = GetRequiredType(compilation, "Base");
        var baseOnly = GetRequiredMethod(baseType, "BaseOnly");

        Assert.Contains(baseOnly, type.GetAllMembers());
    }

    [Fact]
    public void GetAllMembers_WithName_ReturnsMatchingMembersFromBaseTypes()
    {
        var compilation = CreateCompilation("""
            public class Base
            {
                public void BaseOnly() { }
            }

            public class Sample : Base;
            """);
        var type = GetRequiredType(compilation, "Sample");
        var baseType = GetRequiredType(compilation, "Base");
        var baseOnly = GetRequiredMethod(baseType, "BaseOnly");

        Assert.Contains(baseOnly, type.GetAllMembers("BaseOnly"));
    }

    [Fact]
    public void GetAllMembers_ReturnsMembersFromImplementedInterfaces()
    {
        var compilation = CreateCompilation("""
            public interface IBase
            {
                void BaseInterfaceOnly();
            }

            public interface ISample : IBase
            {
                void SampleInterfaceOnly();
            }

            public class Sample : ISample
            {
                public void BaseInterfaceOnly() { }
                public void SampleInterfaceOnly() { }
            }
            """);
        var type = GetRequiredType(compilation, "Sample");
        var baseInterface = GetRequiredType(compilation, "IBase");
        var sampleInterface = GetRequiredType(compilation, "ISample");

        var members = type.GetAllMembers(includeInterfaceMembers: true).ToArray();

        Assert.Contains(GetRequiredMethod(baseInterface, "BaseInterfaceOnly"), members);
        Assert.Contains(GetRequiredMethod(sampleInterface, "SampleInterfaceOnly"), members);
        Assert.DoesNotContain(GetRequiredMethod(baseInterface, "BaseInterfaceOnly"), type.GetAllMembers());
    }

    [Fact]
    public void GetAllMembers_ReturnsMembersFromBaseInterfaces()
    {
        var compilation = CreateCompilation("""
            public interface IBase
            {
                void BaseInterfaceOnly();
            }

            public interface ISample : IBase;
            """);
        var type = GetRequiredType(compilation, "ISample");
        var baseInterface = GetRequiredType(compilation, "IBase");
        var baseInterfaceOnly = GetRequiredMethod(baseInterface, "BaseInterfaceOnly");

        Assert.Contains(baseInterfaceOnly, type.GetAllMembers());
        Assert.Contains(baseInterfaceOnly, type.GetAllMembers(includeInterfaceMembers: false));
        Assert.Contains(baseInterfaceOnly, type.GetAllMembers("BaseInterfaceOnly"));
        Assert.Contains(baseInterfaceOnly, type.GetAllMembers("BaseInterfaceOnly", includeInterfaceMembers: false));
    }

    [Fact]
    public void GetAllMembers_OnInterface_DoesNotReturnDuplicatedMembers()
    {
        var compilation = CreateCompilation("""
            public interface IRoot
            {
                void RootOnly();
            }

            public interface ILeft : IRoot;

            public interface IRight : IRoot;

            public interface ISample : ILeft, IRight
            {
                void SampleOnly();
            }
            """);
        var type = GetRequiredType(compilation, "ISample");
        var rootInterface = GetRequiredType(compilation, "IRoot");
        var rootOnly = GetRequiredMethod(rootInterface, "RootOnly");
        var sampleOnly = GetRequiredMethod(type, "SampleOnly");

        foreach (var includeInterfaceMembers in new[] { false, true })
        {
            var members = type.GetAllMembers(includeInterfaceMembers).ToArray();

            Assert.Equal(1, members.Count(member => SymbolEqualityComparer.Default.Equals(member, rootOnly)));
            Assert.Equal(1, members.Count(member => SymbolEqualityComparer.Default.Equals(member, sampleOnly)));
            Assert.Equal(1, type.GetAllMembers("RootOnly", includeInterfaceMembers).Count(member => SymbolEqualityComparer.Default.Equals(member, rootOnly)));
            Assert.Equal(1, type.GetAllMembers("SampleOnly", includeInterfaceMembers).Count(member => SymbolEqualityComparer.Default.Equals(member, sampleOnly)));
        }
    }

    [Fact]
    public void GetAllMembers_WithName_ReturnsMatchingMembersFromInterfaces()
    {
        var compilation = CreateCompilation("""
            public interface IBase
            {
                void BaseInterfaceOnly();
            }

            public interface ISample : IBase;

            public class Sample : ISample
            {
                public void BaseInterfaceOnly() { }
            }
            """);
        var type = GetRequiredType(compilation, "Sample");
        var baseInterface = GetRequiredType(compilation, "IBase");
        var baseInterfaceOnly = GetRequiredMethod(baseInterface, "BaseInterfaceOnly");

        Assert.Contains(baseInterfaceOnly, type.GetAllMembers("BaseInterfaceOnly", includeInterfaceMembers: true));
        Assert.DoesNotContain(baseInterfaceOnly, type.GetAllMembers("Unknown", includeInterfaceMembers: true));
        Assert.DoesNotContain(baseInterfaceOnly, type.GetAllMembers("BaseInterfaceOnly"));
    }

    [Fact]
    public void GetAllMembers_WithoutInterfaceMembers_OnlyReturnsMembersFromBaseTypes()
    {
        var compilation = CreateCompilation("""
            public interface ISample
            {
                void InterfaceOnly();
            }

            public class Base
            {
                public void BaseOnly() { }
            }

            public class Sample : Base, ISample
            {
                public void InterfaceOnly() { }
            }
            """);
        var type = GetRequiredType(compilation, "Sample");
        var baseType = GetRequiredType(compilation, "Base");
        var sampleInterface = GetRequiredType(compilation, "ISample");
        var baseOnly = GetRequiredMethod(baseType, "BaseOnly");
        var interfaceOnly = GetRequiredMethod(sampleInterface, "InterfaceOnly");

        var members = type.GetAllMembers(includeInterfaceMembers: false).ToArray();

        Assert.Contains(baseOnly, members);
        Assert.DoesNotContain(interfaceOnly, members);
        Assert.DoesNotContain(interfaceOnly, type.GetAllMembers("InterfaceOnly", includeInterfaceMembers: false));
    }

    [Fact]
    public void InheritsFrom_ReturnsTrueForBaseTypesAndConstrainedTypeParameters()
    {
        var compilation = CreateCompilation("""
            public class Base;
            public class Sample : Base
            {
                public T M<T>(T value) where T : Sample => value;
                public T MConstrainedToBase<T>(T value) where T : Base => value;
            }
            """);
        var baseType = GetRequiredType(compilation, "Base");
        var sampleType = GetRequiredType(compilation, "Sample");
        var typeParameter = GetRequiredMethod(sampleType, "M").TypeParameters.Single();
        var typeParameterConstrainedToBase = GetRequiredMethod(sampleType, "MConstrainedToBase").TypeParameters.Single();

        Assert.True(sampleType.InheritsFrom(baseType));
        Assert.True(typeParameter.InheritsFrom(baseType));
        Assert.True(typeParameterConstrainedToBase.InheritsFrom(baseType));
        Assert.False(baseType.InheritsFrom(baseType));
        Assert.False(baseType.InheritsFrom(sampleType));
        Assert.False(typeParameterConstrainedToBase.InheritsFrom(sampleType));
    }

    [Fact]
    public void Implements_ReturnsTrueForImplementedInterfacesAndConstrainedTypeParameters()
    {
        var compilation = CreateCompilation("""
            public interface ISample;
            public interface IDerived : ISample;
            public class Sample : ISample
            {
                public T M<T>(T value) where T : ISample => value;
                public T MConstrainedToDerived<T>(T value) where T : IDerived => value;
            }
            """);
        var interfaceType = GetRequiredType(compilation, "ISample");
        var derivedInterfaceType = GetRequiredType(compilation, "IDerived");
        var sampleType = GetRequiredType(compilation, "Sample");
        var typeParameter = GetRequiredMethod(sampleType, "M").TypeParameters.Single();
        var typeParameterConstrainedToDerived = GetRequiredMethod(sampleType, "MConstrainedToDerived").TypeParameters.Single();

        Assert.True(sampleType.Implements(interfaceType));
        Assert.True(typeParameter.Implements(interfaceType));
        Assert.True(typeParameterConstrainedToDerived.Implements(interfaceType));
        Assert.True(typeParameterConstrainedToDerived.Implements(derivedInterfaceType));
        Assert.False(interfaceType.Implements(interfaceType));
        Assert.False(typeParameter.Implements(derivedInterfaceType));
    }

    [Fact]
    public void ImplementsGenericInterface_ReturnsTrueForConstructedGenericInterfaces()
    {
        var compilation = CreateCompilation("""
            public interface ISample<T>;
            public class Sample : ISample<string>
            {
                public T M<T>(T value) where T : ISample<int> => value;
            }
            """);
        var interfaceType = GetRequiredType(compilation, "ISample`1");
        var sampleType = GetRequiredType(compilation, "Sample");
        var typeParameter = GetRequiredMethod(sampleType, "M").TypeParameters.Single();

        Assert.True(sampleType.ImplementsGenericInterface(interfaceType));
        Assert.True(typeParameter.ImplementsGenericInterface(interfaceType));
        Assert.False(interfaceType.ImplementsGenericInterface(interfaceType));
    }

    [Fact]
    public void IsOrImplements_ReturnsTrueForMatchingInterfaceOrImplementation()
    {
        var compilation = CreateCompilation("""
            public interface ISample;
            public class Sample : ISample
            {
                public T M<T>(T value) where T : ISample => value;
            }

            public class Other;
            """);
        var interfaceType = GetRequiredType(compilation, "ISample");
        var sampleType = GetRequiredType(compilation, "Sample");
        var otherType = GetRequiredType(compilation, "Other");
        var typeParameter = GetRequiredMethod(sampleType, "M").TypeParameters.Single();

        Assert.True(interfaceType.IsOrImplements(interfaceType));
        Assert.True(sampleType.IsOrImplements(interfaceType));
        Assert.True(typeParameter.IsOrImplements(interfaceType));
        Assert.False(otherType.IsOrImplements(interfaceType));
    }

    [Fact]
    public void IsOrInheritFrom_ReturnsTrueForMatchingTypeOrBaseType()
    {
        var compilation = CreateCompilation("""
            public class Base;
            public class Sample : Base
            {
                public T M<T>(T value) where T : Base => value;
            }
            """);
        var baseType = GetRequiredType(compilation, "Base");
        var sampleType = GetRequiredType(compilation, "Sample");
        var typeParameter = GetRequiredMethod(sampleType, "M").TypeParameters.Single();

        Assert.True(baseType.IsOrInheritsFrom(baseType));
        Assert.True(sampleType.IsOrInheritsFrom(baseType));
        Assert.True(typeParameter.IsOrInheritsFrom(baseType));
        Assert.False(baseType.IsOrInheritsFrom(sampleType));
        Assert.False(typeParameter.IsOrInheritsFrom(sampleType));
    }

    [Fact]
    public void IsAssignableTo_ReturnsTrueForConversionsKeepingIdentity()
    {
        var compilation = CreateCompilation("""
            using System;
            using System.Collections.Generic;

            public class Base;
            public class Sample : Base, IDisposable
            {
                public void Dispose() { }
                public void M<T>(T value, int number, int? nullableNumber, string[] strings, IEnumerable<string> enumerable, IEnumerable<int> numbers, List<dynamic> list)
                    where T : IDisposable
                {
                }
            }
            """);
        var baseType = GetRequiredType(compilation, "Base");
        var sampleType = GetRequiredType(compilation, "Sample");
        var disposableType = GetRequiredType(compilation, "System.IDisposable");
        var method = GetRequiredMethod(sampleType, "M");
        var typeParameter = method.TypeParameters.Single();
        var parameters = method.Parameters;
        var intType = parameters[1].Type;
        var nullableIntType = parameters[2].Type;
        var stringArrayType = parameters[3].Type;
        var enumerableOfStringType = parameters[4].Type;
        var enumerableOfIntType = parameters[5].Type;
        var listOfDynamicType = parameters[6].Type;
        var objectType = compilation.GetSpecialType(SpecialType.System_Object);
        var longType = compilation.GetSpecialType(SpecialType.System_Int64);
        var valueType = compilation.GetSpecialType(SpecialType.System_ValueType);
        var enumerableOfObjectType = GetRequiredType(compilation, "System.Collections.Generic.IEnumerable`1").Construct(objectType);
        var listOfObjectType = GetRequiredType(compilation, "System.Collections.Generic.List`1").Construct(objectType);
        var listOfObjectInterfaceType = GetRequiredType(compilation, "System.Collections.Generic.IList`1").Construct(objectType);

        Assert.True(sampleType.IsAssignableTo(sampleType));
        Assert.True(sampleType.IsAssignableTo(baseType));
        Assert.True(sampleType.IsAssignableTo(disposableType));
        Assert.True(sampleType.IsAssignableTo(objectType));
        Assert.True(typeParameter.IsAssignableTo(disposableType));
        Assert.True(typeParameter.IsAssignableTo(objectType));
        Assert.True(intType.IsAssignableTo(valueType));
        Assert.True(nullableIntType.IsAssignableTo(objectType));
        Assert.True(stringArrayType.IsAssignableTo(enumerableOfObjectType));
        Assert.True(stringArrayType.IsAssignableTo(listOfObjectInterfaceType));
        Assert.True(enumerableOfStringType.IsAssignableTo(enumerableOfObjectType));
        Assert.True(listOfDynamicType.IsAssignableTo(listOfObjectType));
        Assert.False(baseType.IsAssignableTo(sampleType));
        Assert.False(baseType.IsAssignableTo(disposableType));
        Assert.False(intType.IsAssignableTo(longType));
        Assert.False(intType.IsAssignableTo(nullableIntType));
        Assert.False(enumerableOfIntType.IsAssignableTo(enumerableOfObjectType));
        Assert.False(enumerableOfObjectType.IsAssignableTo(enumerableOfStringType));
        Assert.False(sampleType.IsAssignableTo(null));

        Assert.True(baseType.IsAssignableFrom(sampleType));
        Assert.True(enumerableOfObjectType.IsAssignableFrom(stringArrayType));
        Assert.False(sampleType.IsAssignableFrom(baseType));
        Assert.False(longType.IsAssignableFrom(intType));
        Assert.False(sampleType.IsAssignableFrom(null));
    }

    [Fact]
    public void IsAssignableTo_MatchesCompilerIdentityReferenceAndBoxingConversions()
    {
#if ROSLYN_4_12_OR_GREATER
        const string RefLikeDeclarations = """
            public ref struct RefStructWithInterface : IBase;
            public class RefLikeHolder<TRefLike, TRefLikeInterface, TDependsOnRefLike, TInterface, TRefLikeDependsOnInterface>
                where TRefLike : allows ref struct
                where TRefLikeInterface : IDerived, allows ref struct
                where TDependsOnRefLike : TRefLike, allows ref struct
                where TInterface : IDerived
                where TRefLikeDependsOnInterface : TInterface, allows ref struct
            {
                public void M(TRefLike p0, TRefLikeInterface p1, RefStructWithInterface p2, TDependsOnRefLike p3, TInterface p4, TRefLikeDependsOnInterface p5, IDerived p6, object p7) { }
            }
            """;
        var parseOptions = DefaultParseOptions.WithLanguageVersion(LanguageVersion.CSharp13);
#else
        const string RefLikeDeclarations = "";
        var parseOptions = DefaultParseOptions;
#endif
        var compilation = CreateCompilation($$"""
            using System;
            using System.Collections.Generic;

            public class Base;
            public class Derived : Base, IDerived;
            public sealed class SealedDerived : Derived;
            public interface IBase;
            public interface IDerived : IBase;
            public interface ICovariant<out T>;
            public interface IContravariant<in T>;
            public interface IInvariant<T>;
            public interface IDerivedCovariant<out T> : ICovariant<T>;
            public class CovariantImplementation : IDerivedCovariant<Derived>;
            public class ContravariantImplementation : IContravariant<Base>;
            public struct Struct : IDerived, ICovariant<Derived>;
            public ref struct RefStruct;
            public enum Enumeration { A }
            public delegate void Handler();
            public delegate T CovariantDelegate<out T>();
            public delegate void ContravariantDelegate<in T>(T value);
            public class Outer<T>
            {
                public interface IInner;
                public class Inner : IInner;
            }

            {{RefLikeDeclarations}}

            public unsafe class Holder<TUnconstrained, TClass, TStruct, TBase, TDependsOnBase, TInterface, TStructInterface, TUnmanaged, TNotNull, TEnum, TDependsOnUnconstrained, TDependsOnInterface>
                where TClass : class
                where TStruct : struct
                where TBase : Base
                where TDependsOnBase : TBase
                where TInterface : IDerived
                where TStructInterface : struct, IDerived
                where TUnmanaged : unmanaged
                where TNotNull : notnull
                where TEnum : struct, Enum
                where TDependsOnUnconstrained : TUnconstrained
                where TDependsOnInterface : TInterface
            {
                public void M(
                    object p0, dynamic p1, string p2, string? p3, int p4, int? p5, long p6, ValueType p7, Enum p8, Array p9,
                    Delegate p10, MulticastDelegate p11, Base p12, Derived p13, SealedDerived p14, IBase p15, IDerived p16, Struct p17, Struct? p18, RefStruct p19,
                    Enumeration p20, Enumeration? p21, Handler p22, Action p23, Func<string> p24, Func<object> p25, Action<string> p26, Action<object> p27, CovariantDelegate<Derived> p28, CovariantDelegate<Base> p29,
                    ContravariantDelegate<Derived> p30, ContravariantDelegate<Base> p31, ICovariant<Base> p32, ICovariant<Derived> p33, ICovariant<IBase> p34, ICovariant<object> p35, ICovariant<int> p36, ICovariant<dynamic> p37, IContravariant<Base> p38, IContravariant<Derived> p39,
                    IInvariant<Base> p40, IInvariant<Derived> p41, IInvariant<object> p42, IInvariant<dynamic> p43, CovariantImplementation p44, ContravariantImplementation p45, IDerivedCovariant<Base> p46, IEnumerable<string> p47, IEnumerable<object> p48, IEnumerable<int> p49,
                    IEnumerable<dynamic> p50, IList<object> p51, IList<string> p52, IReadOnlyList<object> p53, ICollection<IBase> p54, List<object> p55, List<dynamic> p56, string[] p57, object[] p58, dynamic[] p59,
                    Base[] p60, Derived[] p61, IBase[] p62, IDerived[] p63, int[] p64, long[] p65, Struct[] p66, object[,] p67, string[,] p68, int[][] p69,
                    object[][] p70, (int A, int B) p71, (int, int) p72, (int X, int Y)? p73, (object, string) p74, (object, object) p75, IEnumerable<(int A, int B)> p76, IEnumerable<(int, int)> p77, Outer<object>.Inner p78, Outer<dynamic>.Inner p79,
                    Outer<object>.IInner p80, Outer<string>.IInner p81, Span<int> p82, ReadOnlySpan<int> p83, IComparable p84, IComparable<int> p85, IComparable<string> p86, IFormattable p87, IEquatable<int> p88, ICloneable p89,
                    int* p90, void* p91, delegate*<void> p92, nint p93, IntPtr p94, IList<IBase> p95, IReadOnlyList<IBase> p96, (int, int, int, int, int, int, int, int A) p97, (int, int, int, int, int, int, int, int) p98, IEnumerable<IEnumerable<object>> p99,
                    TUnconstrained p100, TClass p101, TStruct p102, TBase p103, TDependsOnBase p104, TInterface p105, TStructInterface p106, TUnmanaged p107, TNotNull p108, TEnum p109,
                    TDependsOnUnconstrained p110, TDependsOnInterface p111, TClass[] p112, TBase[] p113, TInterface[] p114, TStruct? p115, ICovariant<TClass> p116, ICovariant<TBase> p117, IContravariant<TBase> p118, IEnumerable<TInterface> p119,
                    ICovariant<TInterface> p120, TStructInterface? p121, TEnum? p122, IEnumerable<IEnumerable<string>> p123)
                {
                }
            }
            """, parseOptions: parseOptions, compilationOptions: DefaultCompilationOptions.WithAllowUnsafe(true));

        var types = compilation.GetSymbolsWithName("M", SymbolFilter.Member, TestContext.Current.CancellationToken)
            .OfType<IMethodSymbol>()
            .SelectMany(method => method.Parameters)
            .Select(parameter => parameter.Type)
            .ToArray();

        var mismatches = new List<string>();
        foreach (var source in types)
        {
            foreach (var destination in types)
            {
                var conversion = compilation.ClassifyConversion(source, destination);
                var expected = conversion.IsIdentity || (conversion.IsImplicit && (conversion.IsReference || conversion.IsBoxing));
                if (source.IsAssignableTo(destination) != expected)
                {
                    mismatches.Add($"{source.ToDisplayString()} -> {destination.ToDisplayString()}: expected {expected} ({conversion})");
                }

                if (destination.IsAssignableFrom(source) != expected)
                {
                    mismatches.Add($"{destination.ToDisplayString()} <- {source.ToDisplayString()}: expected {expected} ({conversion})");
                }
            }
        }

        Assert.Empty(mismatches);
    }

    [Fact]
    public void IsAssignableTo_StopsOnInfinitelyExpandingContravariance()
    {
        var compilation = CreateCompilation("""
            public interface IContravariant<in T>;
            public class Sample<T> : IContravariant<IContravariant<Sample<Sample<T>>>>;
            """);
        var sampleType = GetRequiredType(compilation, "Sample`1").Construct(compilation.GetSpecialType(SpecialType.System_Int32));
        var targetType = GetRequiredType(compilation, "IContravariant`1").Construct(sampleType);

        Assert.False(sampleType.IsAssignableTo(targetType));
    }

    [Fact]
    public void IsEqualToAny_ReturnsTrueForAnyMatchingExpectedType()
    {
        var compilation = CreateCompilation("""
            public class Base;
            public class Sample;
            public interface ISample;
            """);
        var baseType = GetRequiredType(compilation, "Base");
        var sampleType = GetRequiredType(compilation, "Sample");
        var interfaceType = GetRequiredType(compilation, "ISample");
        ReadOnlySpan<ITypeSymbol?> expectedTypes = [baseType, sampleType];

        Assert.True(sampleType.IsEqualToAny(sampleType));
        Assert.True(sampleType.IsEqualToAny(baseType, sampleType));
        Assert.True(sampleType.IsEqualToAny(baseType, interfaceType, sampleType));
        Assert.True(sampleType.IsEqualToAny(expectedTypes));
        Assert.False(baseType.IsEqualToAny(interfaceType));
    }

    [Fact]
    public void IsObject_ReturnsTrueOnlyForSystemObject()
    {
        var compilation = CreateCompilation("""
            public class Sample;
            """);

        Assert.True(compilation.GetSpecialType(SpecialType.System_Object).IsObject());
        Assert.False(compilation.GetSpecialType(SpecialType.System_String).IsObject());
    }

    [Fact]
    public void IsString_ReturnsTrueOnlyForSystemString()
    {
        var compilation = CreateCompilation("""
            public class Sample;
            """);

        Assert.True(compilation.GetSpecialType(SpecialType.System_String).IsString());
        Assert.False(compilation.GetSpecialType(SpecialType.System_Object).IsString());
    }

    [Fact]
    public void IsChar_ReturnsTrueOnlyForSystemChar()
    {
        var compilation = CreateCompilation("""
            public class Sample;
            """);

        Assert.True(compilation.GetSpecialType(SpecialType.System_Char).IsChar());
        Assert.False(compilation.GetSpecialType(SpecialType.System_String).IsChar());
    }

    [Fact]
    public void IsInt32_ReturnsTrueOnlyForSystemInt32()
    {
        var compilation = CreateCompilation("""
            public class Sample;
            """);

        Assert.True(compilation.GetSpecialType(SpecialType.System_Int32).IsInt32());
        Assert.False(compilation.GetSpecialType(SpecialType.System_Int64).IsInt32());
    }

    [Fact]
    public void IsBoolean_ReturnsTrueOnlyForSystemBoolean()
    {
        var compilation = CreateCompilation("""
            public class Sample;
            """);

        Assert.True(compilation.GetSpecialType(SpecialType.System_Boolean).IsBoolean());
        Assert.False(compilation.GetSpecialType(SpecialType.System_Int32).IsBoolean());
    }

    [Fact]
    public void IsDateTime_ReturnsTrueOnlyForSystemDateTime()
    {
        var compilation = CreateCompilation("""
            public class Sample;
            """);
        var dateTime = GetRequiredType(compilation, "System.DateTime");

        Assert.True(dateTime.IsDateTime());
        Assert.False(compilation.GetSpecialType(SpecialType.System_String).IsDateTime());
    }

    [Fact]
    public void IsEnum_ReturnsTrueOnlyForEnums()
    {
        var compilation = CreateCompilation("""
            public enum Sample
            {
                Value,
            }

            public class Other;
            """);
        var enumType = GetRequiredType(compilation, "Sample");
        var otherType = GetRequiredType(compilation, "Other");

        Assert.True(enumType.IsEnum());
        Assert.False(otherType.IsEnum());
    }

    [Fact]
    public void GetEnumType_ReturnsEnumUnderlyingType()
    {
        var compilation = CreateCompilation("""
            public enum Sample
            {
                Value,
            }

            public class Other;
            """);
        var enumType = GetRequiredType(compilation, "Sample");
        var otherType = GetRequiredType(compilation, "Other");

        Assert.Equal(SpecialType.System_Int32, enumType.GetEnumUnderlyingType()?.SpecialType);
        Assert.Null(otherType.GetEnumUnderlyingType());
    }

    [Fact]
    public void IsNumberType_ReturnsTrueForNumericSpecialTypes()
    {
        var compilation = CreateCompilation("""
            public class Sample;
            """);

        Assert.True(compilation.GetSpecialType(SpecialType.System_Int32).IsNumberType());
        Assert.True(compilation.GetSpecialType(SpecialType.System_Decimal).IsNumberType());
        Assert.False(compilation.GetSpecialType(SpecialType.System_String).IsNumberType());
    }

    [Fact]
    public void IsBlittableType_ReturnsTrueForPrimitiveEnumsAndBlittableStructs()
    {
        var compilation = CreateCompilation("""
            public readonly struct Blittable
            {
                public readonly int X;
                public readonly long Y;
            }

            public struct NotBlittable
            {
                public string Text;
            }

            public enum SampleEnum
            {
                Value,
            }
            """);
        var blittable = GetRequiredType(compilation, "Blittable");
        var notBlittable = GetRequiredType(compilation, "NotBlittable");
        var sampleEnum = GetRequiredType(compilation, "SampleEnum");

        Assert.True(compilation.GetSpecialType(SpecialType.System_Int32).IsBlittableType());
        Assert.True(sampleEnum.IsBlittableType());
        Assert.True(blittable.IsBlittableType());
        Assert.False(notBlittable.IsBlittableType());
    }

    [Theory]
    [InlineData("public unsafe struct S { public fixed bool B[4]; }", false)]
    [InlineData("public unsafe struct S { public fixed char B[4]; }", false)]
    [InlineData("public unsafe struct S { public fixed int B[4]; }", true)]
    [InlineData("public unsafe struct S { public delegate* unmanaged<int> F; }", true)]
    [InlineData("public unsafe struct S { public bool* F; }", true)]
    [InlineData("public struct S { public event System.Action E; }", false)]
    [InlineData("public struct S { public static event System.Action E; public int F; }", true)]
    [InlineData("public struct S { public event System.Action E { add { } remove { } } }", true)]
    [InlineData("public struct T { public event System.Action E; } public struct S { public T F; }", false)]
    [InlineData("public ref struct S { public ref int F; }", false)]
    [InlineData("public ref struct S { public int F; }", true)]
    // The same struct several times
    [InlineData("public struct T { public int F; } public struct S { public T A; public T B; }", true)]
    [InlineData("public struct P<T> where T : unmanaged { public T F; } public struct S { public P<P<int>> F; }", true)]
    [InlineData("public struct P<T> where T : unmanaged { public T F; } public struct S { public P<P<bool>> F; }", false)]
    // The invalid structs
    [InlineData("public struct S { public int Value; public S Next; }", false)]
    [InlineData("public struct T { public S F; } public struct S { public T F; }", false)]
    [InlineData("public struct T<U> { public T<T<U>> F; } public struct S { public T<int> F; }", false)]
    [InlineData("public struct T<U> { public T<T<U>> F; public T<U[]> G; } public struct S { public T<int> F; }", false)]
    public void IsBlittableType_ReturnsTheExpectedValueForStructs(string source, bool expected)
    {
        var compilation = CreateCompilation(source, compilationOptions: DefaultCompilationOptions.WithAllowUnsafe(enabled: true), allowInvalidCode: true);

        Assert.Equal(expected, GetRequiredType(compilation, "S").IsBlittableType());
    }

    [Fact]
    public void IsBlittableType_TestsEachStructOnce()
    {
        // The last struct contains 2^40 fields
        var source = new StringBuilder("public struct S0 { public int F; }");
        for (var i = 1; i <= 40; i++)
        {
            source.Append(CultureInfo.InvariantCulture, $"public struct S{i} {{ public S{i - 1} A; public S{i - 1} B; }}");
        }

        Assert.True(GetRequiredType(CreateCompilation(source.ToString(), allowInvalidCode: true), "S40").IsBlittableType());
    }

    [Fact]
    public void GetUnderlyingNullableTypeOrSelf_ReturnsUnderlyingTypeForNullableValueTypes()
    {
        var compilation = CreateCompilation("""
            public class Sample;
            """);
        var nullableInt = compilation.GetSpecialType(SpecialType.System_Nullable_T).Construct(compilation.GetSpecialType(SpecialType.System_Int32));

        Assert.Equal(SpecialType.System_Int32, nullableInt.GetUnderlyingNullableTypeOrSelf().SpecialType);
        Assert.Equal(SpecialType.System_String, compilation.GetSpecialType(SpecialType.System_String).GetUnderlyingNullableTypeOrSelf().SpecialType);
    }

    [Fact]
    public void GetLineSpan_ReturnsLineSpanForNodesTokensTriviaAndNodeOrToken()
    {
        var compilation = CreateCompilation("""
            namespace Demo;
            public class Sample
            {
                // comment
                public void M(
                    int value)
                {
                }
            }
            """);
        var root = compilation.SyntaxTrees.Single().GetRoot();
        var method = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Single();
        var comment = root.DescendantTrivia().Single(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia));

        Assert.True(method.GetLineSpan(default)?.Path.EndsWith("Tests.cs", StringComparison.Ordinal));
        Assert.Equal(4, method.Identifier.GetLineSpan(default)?.StartLinePosition.Line);
        Assert.Equal(3, comment.GetLineSpan(default)?.StartLinePosition.Line);
        Assert.Equal(4, ((SyntaxNodeOrToken)method).GetLineSpan(default)?.StartLinePosition.Line);
    }

    [Fact]
    public void GetLine_ReturnsStartLineForNodesTokensAndTrivia()
    {
        var compilation = CreateCompilation("""
            namespace Demo;
            public class Sample
            {
                // comment
                public void M()
                {
                }
            }
            """);
        var root = compilation.SyntaxTrees.Single().GetRoot();
        var method = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Single();
        var comment = root.DescendantTrivia().Single(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia));

        Assert.Equal(4, method.GetLine(default));
        Assert.Equal(4, method.Identifier.GetLine(default));
        Assert.Equal(3, comment.GetLine(default));
    }

    [Fact]
    public void GetEndLine_ReturnsEndLineForNodesTokensAndTrivia()
    {
        var compilation = CreateCompilation("""
            namespace Demo;
            public class Sample
            {
                // comment
                public void M()
                {
                }
            }
            """);
        var root = compilation.SyntaxTrees.Single().GetRoot();
        var method = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Single();
        var comment = root.DescendantTrivia().Single(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia));

        Assert.Equal(6, method.GetEndLine(default));
        Assert.Equal(4, method.Identifier.GetEndLine(default));
        Assert.Equal(3, comment.GetEndLine(default));
    }

    [Fact]
    public void SpansMultipleLines_ReturnsTrueWhenNodeOrTriviaCoversMultipleLines()
    {
        var compilation = CreateCompilation("""
            namespace Demo;
            public class Sample
            {
                // comment
                public void M()
                {
                }

                /*
                 * multi-line
                 */
            }
            """);
        var root = compilation.SyntaxTrees.Single().GetRoot();
        var method = root.DescendantNodes().OfType<MethodDeclarationSyntax>().Single();
        var singleLineComment = root.DescendantTrivia().Single(trivia => trivia.IsKind(SyntaxKind.SingleLineCommentTrivia));
        var multiLineComment = root.DescendantTrivia().Single(trivia => trivia.IsKind(SyntaxKind.MultiLineCommentTrivia));

        Assert.True(method.SpansMultipleLines(default));
        Assert.True(multiLineComment.SpansMultipleLines(default));
        Assert.False(singleLineComment.SpansMultipleLines(default));
    }

    [Theory]
    [InlineData("Sample.g.cs")]
    [InlineData("Sample.G.CS")]
    [InlineData("Sample.designer.cs")]
    [InlineData("Sample.Designer.cs")]
    [InlineData("Sample.generated.cs")]
    [InlineData("Sample.g.i.cs")]
    [InlineData("TemporaryGeneratedFile_1234.cs")]
    [InlineData("temporarygeneratedfile_1234.vb")]
    [InlineData(".g.cs")]
    public void IsGeneratedCodeFile_ReturnsTrueForWellKnownGeneratedFileNames(string filePath)
    {
        Assert.True(GeneratedCodeExtensions.IsGeneratedCodeFile(filePath));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Sample.cs")]
    [InlineData("Generated.cs")]
    [InlineData("Designer.cs")]
    [InlineData("Sample.g")]
    [InlineData("Sample.generator.cs")]
    [InlineData("Sample.g.")]
    public void IsGeneratedCodeFile_ReturnsFalseForRegularFileNames(string? filePath)
    {
        Assert.False(GeneratedCodeExtensions.IsGeneratedCodeFile(filePath));
    }

    [Theory]
    [InlineData(@"C:\project\Sample.g.cs", true)]
    [InlineData("/project/Sample.g.cs", true)]
    [InlineData(@"Generator\Namespace.Generator\Hint.g.cs", true)]
    [InlineData(@"C:\project.g\Sample.cs", false)]
    [InlineData("/project.g/Sample.cs", false)]
    public void IsGeneratedCodeFile_UsesTheFileNameWhateverTheDirectorySeparator(string filePath, bool expected)
    {
        Assert.Equal(expected, GeneratedCodeExtensions.IsGeneratedCodeFile(filePath));
    }

    [Fact]
    public void IsGeneratedCode_ReturnsTrueWhenTheFileNameIndicatesGeneratedCode()
    {
        var syntaxTree = CSharpSyntaxTree.ParseText("public class Sample;", DefaultParseOptions, path: "Sample.g.cs");

        Assert.True(syntaxTree.IsGeneratedCode(default));
    }

    [Fact]
    public void IsGeneratedCode_ReturnsFalseForRegularFile()
    {
        var syntaxTree = CSharpSyntaxTree.ParseText("public class Sample;", DefaultParseOptions, path: "Sample.cs");

        Assert.False(syntaxTree.IsGeneratedCode(default));
    }

    [Theory]
    [InlineData("// <auto-generated/>")]
    [InlineData("// <auto-generated>")]
    [InlineData("//<autogenerated/>")]
    [InlineData("/* <auto-generated/> */")]
    public void IsGeneratedCode_ReturnsTrueWhenTheFileStartsWithAnAutoGeneratedComment(string comment)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText($$"""
            {{comment}}
            namespace Demo;

            public class Sample;
            """, DefaultParseOptions, path: "Sample.cs");

        Assert.True(syntaxTree.IsGeneratedCode(default));
    }

    [Fact]
    public void IsGeneratedCode_IgnoresDocumentationComments()
    {
        var syntaxTree = CSharpSyntaxTree.ParseText("""
            /// <auto-generated/>
            public class Sample;
            """, DefaultParseOptions, path: "Sample.cs");

        Assert.False(syntaxTree.IsGeneratedCode(default));
    }

    [Fact]
    public void IsGeneratedCode_IgnoresAutoGeneratedCommentsThatAreNotAtTheBeginningOfTheFile()
    {
        var syntaxTree = CSharpSyntaxTree.ParseText("""
            namespace Demo;

            // <auto-generated/>
            public class Sample;
            """, DefaultParseOptions, path: "Sample.cs");

        Assert.False(syntaxTree.IsGeneratedCode(default));
    }

    [Fact]
    public void HasAutoGeneratedComment_ReportsTheLeadingTriviaOfTheNode()
    {
        var syntaxTree = CSharpSyntaxTree.ParseText("""
            namespace Demo;

            // <auto-generated/>
            public class Sample;
            """, DefaultParseOptions, path: "Sample.cs");
        var root = syntaxTree.GetRoot();
        var type = root.DescendantNodes().OfType<ClassDeclarationSyntax>().Single();

        Assert.False(root.HasAutoGeneratedComment());
        Assert.True(type.HasAutoGeneratedComment());
    }

    [Theory]
    [InlineData("Sample.g.cs", "false", false)]
    [InlineData("Sample.cs", "true", true)]
    [InlineData("Sample.cs", "TRUE", true)]
    public void IsGeneratedCode_UsesTheGeneratedCodeOptionWhenConfigured(string filePath, string optionValue, bool expected)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText("public class Sample;", DefaultParseOptions, path: filePath);
        var optionsProvider = new GeneratedCodeOptionProvider(optionValue);

        Assert.Equal(expected, syntaxTree.IsGeneratedCode(optionsProvider, default));
    }

    [Theory]
    [InlineData("Sample.g.cs", null, true)]
    [InlineData("Sample.g.cs", "invalid", true)]
    [InlineData("Sample.cs", null, false)]
    [InlineData("Sample.cs", "invalid", false)]
    public void IsGeneratedCode_FallsBackToTheHeuristicsWhenTheGeneratedCodeOptionIsNotUsable(string filePath, string? optionValue, bool expected)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText("public class Sample;", DefaultParseOptions, path: filePath);
        var optionsProvider = new GeneratedCodeOptionProvider(optionValue);

        Assert.Equal(expected, syntaxTree.IsGeneratedCode(optionsProvider, default));
    }

    [Fact]
    public void IsGeneratedCode_UsesTheGeneratedCodeOptionFromAnalyzerOptions()
    {
        var syntaxTree = CSharpSyntaxTree.ParseText("public class Sample;", DefaultParseOptions, path: "Sample.cs");
        var analyzerOptions = new AnalyzerOptions([], new GeneratedCodeOptionProvider("true"));

        Assert.True(syntaxTree.IsGeneratedCode(analyzerOptions, default));
    }

    [Fact]
    public void IsGeneratedCodeSymbol_ReturnsTrueWhenTheSymbolHasTheAttribute()
    {
        var compilation = CreateCompilation("""
            [System.CodeDom.Compiler.GeneratedCode("Tool", "1.0")]
            public class Sample;
            """);

        Assert.True(GetRequiredType(compilation, "Sample").IsGeneratedCodeSymbol(compilation));
    }

    [Fact]
    public void IsGeneratedCodeSymbol_ReturnsTrueWhenAContainingSymbolHasTheAttribute()
    {
        var compilation = CreateCompilation("""
            [System.CodeDom.Compiler.GeneratedCode("Tool", "1.0")]
            public class Sample
            {
                public void Method() { }
            }
            """);

        Assert.True(GetRequiredMethod(GetRequiredType(compilation, "Sample"), "Method").IsGeneratedCodeSymbol(compilation));
    }

    [Fact]
    public void IsGeneratedCodeSymbol_ReturnsFalseWhenNoSymbolHasTheAttribute()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void Method() { }
            }
            """);

        Assert.False(GetRequiredMethod(GetRequiredType(compilation, "Sample"), "Method").IsGeneratedCodeSymbol(compilation));
    }

    [Fact]
    public void IsGeneratedCodeSymbol_ReturnsFalseForATypeDeclaredInSeveralFiles()
    {
        var compilation = CreateCompilation("""
            [System.CodeDom.Compiler.GeneratedCode("Tool", "1.0")]
            public partial class Sample;
            """).AddSyntaxTrees(CSharpSyntaxTree.ParseText("public partial class Sample;", DefaultParseOptions, path: "Other.cs"));

        Assert.False(GetRequiredType(compilation, "Sample").IsGeneratedCodeSymbol(compilation));
    }

    [Fact]
    public void IsGeneratedCodeSymbol_ReturnsFalseForTheMembersOfATypeDeclaredInSeveralFiles()
    {
        var compilation = CreateCompilation("""
            [System.CodeDom.Compiler.GeneratedCode("Tool", "1.0")]
            public partial class Sample
            {
                public void Method() { }
            }
            """).AddSyntaxTrees(CSharpSyntaxTree.ParseText("public partial class Sample;", DefaultParseOptions, path: "Other.cs"));

        Assert.False(GetRequiredMethod(GetRequiredType(compilation, "Sample"), "Method").IsGeneratedCodeSymbol(compilation));
    }

    [Fact]
    public void IsGeneratedCodeSymbol_ReturnsTrueWhenTheAssemblyHasTheAttribute()
    {
        var compilation = CreateCompilation("""
            [assembly: System.CodeDom.Compiler.GeneratedCode("Tool", "1.0")]

            public class Sample;
            """);

        Assert.True(GetRequiredType(compilation, "Sample").IsGeneratedCodeSymbol(compilation));
    }

    [Fact]
    public void IsGeneratedCodeSymbol_IgnoresNamespacesDeclaredInSeveralFiles()
    {
        // The walk only reaches the assembly when the namespace does not stop it because it is declared twice
        var compilation = CreateCompilation("""
            [assembly: System.CodeDom.Compiler.GeneratedCode("Tool", "1.0")]

            namespace Demo;

            public class Sample;
            """).AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            namespace Demo;

            public class Other;
            """, DefaultParseOptions, path: "Other.cs"));

        Assert.True(GetRequiredType(compilation, "Demo.Sample").IsGeneratedCodeSymbol(compilation));
    }

    [Fact]
    public void IsGeneratedCodeSymbol_ReturnsFalseWhenTheAttributeTypeIsNotResolved()
    {
        var compilation = CreateCompilation("""
            [System.CodeDom.Compiler.GeneratedCode("Tool", "1.0")]
            public class Sample;
            """);

        Assert.False(GetRequiredType(compilation, "Sample").IsGeneratedCodeSymbol(generatedCodeAttribute: null));
    }

    [Fact]
    public void IsGeneratedCode_ReturnsTrueForTheTreeOfASourceGeneratorWhenTheHintNameIndicatesGeneratedCode()
    {
        var compilation = CreateCompilation("public class Sample;");

        var (_, generatedTree) = RunGenerator(compilation, "Generated.g.cs", "public class Generated;");

        Assert.True(generatedTree.IsGeneratedCode(default));
    }

    [Fact]
    public void IsGeneratedCode_ReturnsTrueForTheTreeOfASourceGeneratorThatEmitsAnAutoGeneratedComment()
    {
        var compilation = CreateCompilation("public class Sample;");

        var (_, generatedTree) = RunGenerator(compilation, "Generated.cs", """
            // <auto-generated/>
            public class Generated;
            """);

        Assert.True(generatedTree.IsGeneratedCode(default));
    }

    [Fact]
    public void IsGeneratedCode_ReturnsFalseForTheTreeOfASourceGeneratorThatFollowsNeitherConvention()
    {
        // Roslyn does not flag the trees it gets from a source generator, so a generator whose hint name has no
        // well-known suffix and whose output has no <auto-generated> comment is not detected by the heuristics
        var compilation = CreateCompilation("public class Sample;");

        var (_, generatedTree) = RunGenerator(compilation, "Generated.cs", "public class Generated;");

        Assert.False(generatedTree.IsGeneratedCode(default));
    }

    [Fact]
    public void IsGeneratedCodeSymbol_ReturnsTrueForTheSymbolsOfASourceGeneratorThatEmitsTheAttribute()
    {
        // The symbol check catches what the file check above misses, which is why both are needed
        var compilation = CreateCompilation("public class Sample;");

        var (generatedCompilation, generatedTree) = RunGenerator(compilation, "Generated.cs", """
            [System.CodeDom.Compiler.GeneratedCode("Tool", "1.0")]
            public class Generated;
            """);

        Assert.False(generatedTree.IsGeneratedCode(default));
        Assert.True(GetRequiredType(generatedCompilation, "Generated").IsGeneratedCodeSymbol(generatedCompilation));
    }

    [Theory]
    [InlineData("a.Foo(1)", DiagnosticInvocationReportOptions.ReportOnMember, "Foo")]
    [InlineData("a?.Foo(1)", DiagnosticInvocationReportOptions.ReportOnMember, "Foo")]
    [InlineData("a?.b.Foo(1)", DiagnosticInvocationReportOptions.ReportOnMember, "Foo")]
    [InlineData("a.Foo<int>(1)", DiagnosticInvocationReportOptions.ReportOnMember, "Foo<int>")]
    [InlineData("Foo(1)", DiagnosticInvocationReportOptions.ReportOnMember, "Foo(1)")]
    [InlineData("a.Foo(1)", DiagnosticInvocationReportOptions.ReportOnMember | DiagnosticInvocationReportOptions.ReportOnArguments, "Foo(1)")]
    [InlineData("a?.Foo(1)", DiagnosticInvocationReportOptions.ReportOnMember | DiagnosticInvocationReportOptions.ReportOnArguments, "Foo(1)")]
    [InlineData("a?.b.Foo(1)", DiagnosticInvocationReportOptions.ReportOnMember | DiagnosticInvocationReportOptions.ReportOnArguments, "Foo(1)")]
    [InlineData("Foo(1)", DiagnosticInvocationReportOptions.ReportOnMember | DiagnosticInvocationReportOptions.ReportOnArguments, "Foo(1)")]
    [InlineData("Foo<int>(1)", DiagnosticInvocationReportOptions.ReportOnMember | DiagnosticInvocationReportOptions.ReportOnArguments, "Foo<int>(1)")]
    [InlineData("a?.Foo(1)", DiagnosticInvocationReportOptions.ReportOnArguments, "(1)")]
    [InlineData("Foo(1)", DiagnosticInvocationReportOptions.None, "Foo(1)")]
    public void ReportDiagnostic_InvocationOperation_ReportsTheLocationAndTheArguments(string code, object reportOptions, string expectedLocation)
    {
        var options = (DiagnosticInvocationReportOptions)reportOptions; // The type is internal
        var compilation = CreateCompilation($$"""
            public class Sample
            {
                public Sample b;
                public void Foo(int value) { }
                public void Foo<T>(int value) { }
                public void M(Sample a)
                {
                    {{code}};
                }
            }
            """, compilationOptions: DefaultCompilationOptions.WithNullableContextOptions(NullableContextOptions.Disable));
        var operation = GetRequiredOperation<IInvocationOperation>(GetSemanticModel(compilation));
        var diagnostics = ReportOperationDiagnostics(compilation, operation, context =>
        {
            DiagnosticReporter reporter = context;
            reporter.ReportDiagnostic(TwoArgumentsDescriptor, operation, options, "a", "b");
            reporter.ReportDiagnostic(TwoArgumentsDescriptor, ImmutableDictionary<string, string?>.Empty, operation, options, "a", "b");
            context.ReportDiagnostic(TwoArgumentsDescriptor, operation, options, "a", "b");
            context.ReportDiagnostic(TwoArgumentsDescriptor, ImmutableDictionary<string, string?>.Empty, operation, options, "a", "b");
        });

        Assert.HasCount(4, diagnostics);
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal("msg 'a' 'b'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal(expectedLocation, GetLocationText(diagnostic.Location));
        });
    }

    [Theory]
    [InlineData(DiagnosticMethodReportOptions.ReportOnMethodName, "Loc")]
    [InlineData(DiagnosticMethodReportOptions.ReportOnReturnType, "int")]
    [InlineData(DiagnosticMethodReportOptions.None, "int Loc(int z) => z;")]
    public void ReportDiagnostic_LocalFunctionOperation_ReportsTheLocationAndTheArguments(object reportOptions, string expectedLocation)
    {
        var options = (DiagnosticMethodReportOptions)reportOptions; // The type is internal
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M()
                {
                    int Loc(int z) => z;
                }
            }
            """);
        var operation = GetRequiredOperation<ILocalFunctionOperation>(GetSemanticModel(compilation));
        var diagnostics = ReportOperationDiagnostics(compilation, operation, context =>
        {
            DiagnosticReporter reporter = context;
            reporter.ReportDiagnostic(TwoArgumentsDescriptor, operation, options, "a", "b");
            reporter.ReportDiagnostic(TwoArgumentsDescriptor, ImmutableDictionary<string, string?>.Empty, operation, options, "a", "b");
            context.ReportDiagnostic(TwoArgumentsDescriptor, operation, options, "a", "b");
            context.ReportDiagnostic(TwoArgumentsDescriptor, ImmutableDictionary<string, string?>.Empty, operation, options, "a", "b");
        });

        Assert.HasCount(4, diagnostics);
        Assert.All(diagnostics, diagnostic =>
        {
            Assert.Equal("msg 'a' 'b'", diagnostic.GetMessage(CultureInfo.InvariantCulture));
            Assert.Equal(expectedLocation, GetLocationText(diagnostic.Location));
        });
    }

    [Fact]
    public void ReportDiagnostic_HasTheSameOverloadsForEveryContext()
    {
        // A missing overload is not a compilation error: the call binds to another one, with the report options as the first message argument
        var overloads = typeof(ContextExtensions).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name is "ReportDiagnostic")
            .Select(method => method.GetParameters().Select(parameter => parameter.ParameterType).ToArray())
            .GroupBy(types => types[0], types => types.Skip(1).ToArray())
            .ToDictionary(group => group.Key, group => group.ToArray());
        var propertiesType = typeof(ImmutableDictionary<string, string?>);

        var expectedContexts = typeof(DiagnosticReporter).GetConstructors().Select(constructor => constructor.GetParameters().Single().ParameterType).Append(typeof(DiagnosticReporter));
        Assert.Equal(expectedContexts.Select(type => type.Name).Order(StringComparer.Ordinal), overloads.Keys.Select(type => type.Name).Order(StringComparer.Ordinal));

        var expectedOverloads = GetNames(overloads[typeof(DiagnosticReporter)]);
        Assert.All(overloads.Values, contextOverloads =>
        {
            Assert.Equal(expectedOverloads, GetNames(contextOverloads));

            var withProperties = contextOverloads.Where(types => types.Contains(propertiesType)).Select(types => types.Where(type => type != propertiesType).ToArray());
            var withoutProperties = contextOverloads.Where(types => !types.Contains(propertiesType));
            Assert.Equal(GetNames(withoutProperties), GetNames(withProperties));
        });

        static string[] GetNames(IEnumerable<Type[]> overloads)
            => overloads.Select(types => string.Join(", ", types.Select(type => type.ToString()))).Order(StringComparer.Ordinal).ToArray();
    }

    [Fact]
    public void ReportDiagnostic_MethodSymbol_ReportOnMethodName_ReportsOnTheIdentifier()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public string Method() => "";
            }
            """);
        var method = GetRequiredMethod(GetRequiredType(compilation, "Sample"), "Method");

        var diagnostic = ReportMethodDiagnostic(compilation, method, DiagnosticMethodReportOptions.ReportOnMethodName);

        Assert.Equal("Method", GetLocationText(diagnostic.Location));
    }

    [Fact]
    public void ReportDiagnostic_MethodSymbol_ReportOnReturnType_ReportsOnTheReturnType()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public string Method() => "";
            }
            """);
        var method = GetRequiredMethod(GetRequiredType(compilation, "Sample"), "Method");

        var diagnostic = ReportMethodDiagnostic(compilation, method, DiagnosticMethodReportOptions.ReportOnReturnType);

        Assert.Equal("string", GetLocationText(diagnostic.Location));
    }

    [Fact]
    public void ReportDiagnostic_MethodSymbol_ReportOnMethodName_TakesPrecedenceOverReportOnReturnType()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public string Method() => "";
            }
            """);
        var method = GetRequiredMethod(GetRequiredType(compilation, "Sample"), "Method");

        var diagnostic = ReportMethodDiagnostic(compilation, method, DiagnosticMethodReportOptions.ReportOnMethodName | DiagnosticMethodReportOptions.ReportOnReturnType);

        Assert.Equal("Method", GetLocationText(diagnostic.Location));
    }

    [Fact]
    public void ReportDiagnostic_MethodSymbol_ReportOnMethodName_ReportsOnTheDelegateIdentifier()
    {
        var compilation = CreateCompilation("""
            public delegate string Sample(int value);
            """);
        var invokeMethod = GetRequiredType(compilation, "Sample").DelegateInvokeMethod;
        Assert.NotNull(invokeMethod);

        var diagnostic = ReportMethodDiagnostic(compilation, invokeMethod, DiagnosticMethodReportOptions.ReportOnMethodName);

        Assert.Equal("Sample", GetLocationText(diagnostic.Location));
    }

    [Fact]
    public void ReportDiagnostic_MethodSymbol_ReportOnMethodName_ReportsOnTheLocalFunctionIdentifier()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public void M()
                {
                    string Local() => "";
                    Local();
                }
            }
            """);
        var semanticModel = GetSemanticModel(compilation);
        var localFunction = semanticModel.SyntaxTree.GetRoot().DescendantNodes().OfType<LocalFunctionStatementSyntax>().Single();
        var symbol = (IMethodSymbol?)semanticModel.GetDeclaredSymbol(localFunction);
        Assert.NotNull(symbol);

        var diagnostic = ReportMethodDiagnostic(compilation, symbol, DiagnosticMethodReportOptions.ReportOnMethodName);

        Assert.Equal("Local", GetLocationText(diagnostic.Location));
    }

    [Fact]
    public void ReportDiagnostic_MethodSymbol_None_ReportsOnTheSymbolLocations()
    {
        var compilation = CreateCompilation("""
            public class Sample
            {
                public string Method() => "";
            }
            """);
        var method = GetRequiredMethod(GetRequiredType(compilation, "Sample"), "Method");

        var diagnostic = ReportMethodDiagnostic(compilation, method, DiagnosticMethodReportOptions.None);

        Assert.Equal(method.Locations, [diagnostic.Location]);
    }

    [Fact]
    public void ReportDiagnostic_MethodSymbol_ReportOnMethodName_ReportsWithoutLocationForMetadataMethods()
    {
        var compilation = CreateCompilation("""
            public class Sample;
            """);
        var method = GetRequiredMethod(GetRequiredType(compilation, "System.Object"), "ToString");

        var diagnostic = ReportMethodDiagnostic(compilation, method, DiagnosticMethodReportOptions.ReportOnMethodName);

        Assert.False(diagnostic.Location.IsInSource);
    }

    private static CSharpCompilation CreateCompilation(
        string source,
        string assemblyName = "Tests",
        IReadOnlyCollection<MetadataReference>? additionalReferences = null,
        CSharpParseOptions? parseOptions = null,
        CSharpCompilationOptions? compilationOptions = null,
        int? dotnetMajorVersion = null,
        bool allowInvalidCode = false)
    {
        var references = CreateMetadataReferences(dotnetMajorVersion);
        if (additionalReferences is not null)
        {
            references.AddRange(additionalReferences);
        }

        var compilation = CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source, parseOptions ?? DefaultParseOptions, path: assemblyName + ".cs")],
            references,
            compilationOptions ?? DefaultCompilationOptions);

        if (!allowInvalidCode)
        {
            var errors = compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            Assert.Empty(errors);
        }

        return compilation;
    }

    // Roslyn reuses the metadata and the assembly symbols only when the compilations share the same reference instances.
    // The key is the .NET major version, or 0 for the trusted platform assemblies.
    private static readonly ConcurrentDictionary<int, MetadataReference[]> MetadataReferencesCache = new();

    private static List<MetadataReference> CreateMetadataReferences(int? dotnetMajorVersion)
        => [.. MetadataReferencesCache.GetOrAdd(dotnetMajorVersion ?? 0, static version => CreateMetadataReferencesCore(version is 0 ? null : version))];

    private static MetadataReference[] CreateMetadataReferencesCore(int? dotnetMajorVersion)
    {
        if (dotnetMajorVersion is not null && TryGetReferenceAssemblyDirectory(dotnetMajorVersion.Value) is { } referenceAssemblyDirectory)
        {
            return Directory
                .EnumerateFiles(referenceAssemblyDirectory, "*.dll")
                .Select(path => MetadataReference.CreateFromFile(path))
                .ToArray<MetadataReference>();
        }

        var trustedPlatformAssemblies = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES");
        Assert.NotNull(trustedPlatformAssemblies);

        return trustedPlatformAssemblies
            .Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path))
            .ToArray<MetadataReference>();
    }

    private static string? TryGetReferenceAssemblyDirectory(int dotnetMajorVersion)
    {
        foreach (var dotnetRoot in GetDotNetRoots())
        {
            var packRoot = Path.Combine(dotnetRoot, "packs", "Microsoft.NETCore.App.Ref");
            if (!Directory.Exists(packRoot))
                continue;

            foreach (var versionDirectory in Directory.EnumerateDirectories(packRoot).OrderByDescending(path => path, StringComparer.Ordinal))
            {
                var version = Path.GetFileName(versionDirectory);
                if (!version.StartsWith(dotnetMajorVersion + ".", StringComparison.Ordinal))
                    continue;

                var referenceAssemblyDirectory = Path.Combine(versionDirectory, "ref", "net" + dotnetMajorVersion + ".0");
                if (Directory.Exists(referenceAssemblyDirectory))
                    return referenceAssemblyDirectory;
            }
        }

        return null;
    }

    private static IEnumerable<string> GetDotNetRoots()
    {
        var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(dotnetRoot))
            yield return dotnetRoot;

        var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
        if (runtimeDirectory is not null)
            yield return Path.GetFullPath(Path.Combine(runtimeDirectory, "..", "..", ".."));
    }

    private static SemanticModel GetSemanticModel(Compilation compilation)
    {
        return compilation.GetSemanticModel(compilation.SyntaxTrees.Single());
    }

    private static (Compilation Compilation, SyntaxTree GeneratedTree) RunGenerator(Compilation compilation, string hintName, string source)
    {
        var driver = CSharpGeneratorDriver.Create([new SampleGenerator(hintName, source).AsSourceGenerator()], parseOptions: DefaultParseOptions);

        driver.RunGeneratorsAndUpdateCompilation(compilation, out var generatedCompilation, out var diagnostics, TestContext.Current.CancellationToken);
        Assert.Empty(diagnostics);

        var generatedTree = Assert.Single(generatedCompilation.SyntaxTrees.Except(compilation.SyntaxTrees));

        return (generatedCompilation, generatedTree);
    }

    private static INamedTypeSymbol GetRequiredType(Compilation compilation, string metadataName)
    {
        var type = compilation.GetTypeByMetadataName(metadataName);
        Assert.NotNull(type);

        return type;
    }

    private static IMethodSymbol GetRequiredMethod(INamedTypeSymbol type, string name)
    {
        return type.GetMembers(name).OfType<IMethodSymbol>().Single(method => method.MethodKind is MethodKind.Ordinary);
    }

    private static IPropertySymbol GetRequiredProperty(INamedTypeSymbol type, string name)
    {
        return type.GetMembers(name).OfType<IPropertySymbol>().Single();
    }

    private static IFieldSymbol GetRequiredField(INamedTypeSymbol type, string name)
    {
        return type.GetMembers(name).OfType<IFieldSymbol>().Single();
    }

    private static ILocalSymbol GetRequiredLocal(SemanticModel semanticModel, string name)
    {
        var variable = semanticModel.SyntaxTree.GetRoot().DescendantNodes().OfType<VariableDeclaratorSyntax>().Single(node => node.Identifier.ValueText == name);
        var symbol = semanticModel.GetDeclaredSymbol(variable);
        Assert.NotNull(symbol);

        return (ILocalSymbol)symbol;
    }

    private static IOperation GetInitializerOperation(SemanticModel semanticModel, string variableName)
    {
        var variable = semanticModel.SyntaxTree.GetRoot().DescendantNodes().OfType<VariableDeclaratorSyntax>().Single(node => node.Identifier.ValueText == variableName);
        var value = variable.Initializer?.Value;
        Assert.NotNull(value);
        var operation = semanticModel.GetOperation(value);
        Assert.NotNull(operation);

        return operation;
    }

    private static IEnumerable<ExpressionSyntax> GetArguments(SemanticModel semanticModel, string methodName)
    {
        return semanticModel.SyntaxTree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(invocation => invocation.Expression is SimpleNameSyntax name && name.Identifier.ValueText == methodName)
            .Select(invocation => invocation.ArgumentList.Arguments.Single().Expression);
    }

    /// <summary>Gets the operation of the argument of the only call of a method, with its conversion to the type of the parameter.</summary>
    private static IOperation GetArgumentOperation(SemanticModel semanticModel, string methodName)
    {
        var operation = semanticModel.GetOperation(GetArguments(semanticModel, methodName).Single());
        Assert.NotNull(operation);

        // GetOperation never returns an implicit operation
        while (operation.Parent is IConversionOperation { IsImplicit: true } conversion)
        {
            operation = conversion;
        }

        return operation;
    }

    /// <summary>Runs a static method, and returns the content of the list that it fills.</summary>
    private static List<object?> Execute(Compilation compilation, string typeName, string methodName, string valuesFieldName)
    {
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success);

        var type = Assembly.Load(stream.ToArray()).GetType(typeName);
        Assert.NotNull(type);

        type.GetMethod(methodName)!.Invoke(obj: null, parameters: null);
        return (List<object?>)type.GetField(valuesFieldName)!.GetValue(obj: null)!;
    }

    private static IOperation GetNameofArgumentOperation(SemanticModel semanticModel)
    {
        var argument = semanticModel.SyntaxTree.GetRoot()
            .DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Single(invocation => invocation.Expression.ToString() == "nameof")
            .ArgumentList
            .Arguments
            .Single()
            .Expression;
        var operation = semanticModel.GetOperation(argument);
        Assert.NotNull(operation);

        return operation;
    }

    private static TOperation GetRequiredOperation<TOperation>(SemanticModel semanticModel)
        where TOperation : class, IOperation
    {
        var operation = semanticModel.SyntaxTree.GetRoot()
            .DescendantNodes()
            .Select(node => semanticModel.GetOperation(node))
            .OfType<TOperation>()
            .FirstOrDefault();
        Assert.NotNull(operation);

        return operation;
    }

    private static Diagnostic ReportMethodDiagnostic(Compilation compilation, IMethodSymbol symbol, DiagnosticMethodReportOptions reportOptions)
    {
        Diagnostic? reported = null;

        // A DiagnosticAnalyzer cannot be defined in this assembly (RS1041), so the context is created directly
#pragma warning disable CS0618
        var context = new SymbolAnalysisContext(symbol, compilation, new AnalyzerOptions([]), diagnostic => reported = diagnostic, _ => true, cancellationToken: default);
#pragma warning restore CS0618

        context.ReportDiagnostic(CreateDescriptor(), symbol, reportOptions);

        Assert.NotNull(reported);

        return reported;
    }

    private static readonly DiagnosticDescriptor TwoArgumentsDescriptor = new("MFTEST006", "Title", "msg '{0}' '{1}'", "Category", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    private static List<Diagnostic> ReportOperationDiagnostics(Compilation compilation, IOperation operation, Action<OperationAnalysisContext> report)
    {
        var diagnostics = new List<Diagnostic>();
        var containingSymbol = GetRequiredMethod(GetRequiredType(compilation, "Sample"), "M");
#pragma warning disable CS0618
        report(new OperationAnalysisContext(operation, containingSymbol, compilation, new AnalyzerOptions([]), diagnostics.Add, _ => true, cancellationToken: default));
#pragma warning restore CS0618

        return diagnostics;
    }

    private static string GetLocationText(Location location)
    {
        Assert.NotNull(location.SourceTree);

        return location.SourceTree.GetText().ToString(location.SourceSpan);
    }

    private static DiagnosticDescriptor CreateDescriptor()
    {
        return CreateDescriptor("MFTEST001");
    }

    private static DiagnosticDescriptor CreateDescriptor(string id)
    {
        return new DiagnosticDescriptor(id, "Title", "Message", "Category", DiagnosticSeverity.Warning, isEnabledByDefault: true);
    }

    /// <summary>
    /// <see cref="DiagnosticReporter.CanReportDiagnostic"/> is global, so the tests that set it must not run concurrently.
    /// </summary>
    private sealed class DiagnosticFilterScope : IDisposable
    {
        private static readonly SemaphoreSlim Semaphore = new(initialCount: 1, maxCount: 1);

        private DiagnosticFilterScope()
        {
        }

        public static async Task<DiagnosticFilterScope> EnterAsync(CancellationToken cancellationToken)
        {
            await Semaphore.WaitAsync(cancellationToken);

            return new DiagnosticFilterScope();
        }

        public void Dispose()
        {
            DiagnosticReporter.CanReportDiagnostic = null;
            Semaphore.Release();
        }
    }

    // RS1036/RS1038/RS1041 only apply to analyzers shipped in an analyzer package. This one only exists to exercise the extension methods.
#pragma warning disable RS1036 // A project containing analyzers or source generators should specify the property '<EnforceExtendedAnalyzerRules>true</EnforceExtendedAnalyzerRules>'
#pragma warning disable RS1038 // This compiler extension should not be implemented in an assembly containing a reference to Microsoft.CodeAnalysis.Workspaces
#pragma warning disable RS1041 // This compiler extension should not be implemented in an assembly with target framework
    // The [Generator] attribute is not needed, and would report RS1041 in this assembly: the driver takes the instance
    private sealed class SampleGenerator(string hintName, string source) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            context.RegisterPostInitializationOutput(ctx => ctx.AddSource(hintName, source));
        }
    }

    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class DiagnosticFilterAnalyzer : DiagnosticAnalyzer
    {
        public const string DiagnosticId = "MFTEST004";

        private static readonly DiagnosticDescriptor Descriptor = new(DiagnosticId, "Title", "Message {0}", "Category", DiagnosticSeverity.Warning, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Descriptor];

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterSyntaxNodeAction(AnalyzeClassDeclaration, SyntaxKind.ClassDeclaration);
            context.RegisterSyntaxTreeAction(AnalyzeSyntaxTree);
        }

        private static void AnalyzeClassDeclaration(SyntaxNodeAnalysisContext context)
        {
            var declaration = (ClassDeclarationSyntax)context.Node;
            DiagnosticReporter reporter = context;

            reporter.ReportDiagnostic(Descriptor, declaration, "reporter-kept");
            reporter.ReportDiagnostic(Descriptor, declaration, "reporter-dropped");
            context.ReportDiagnostic(Descriptor, declaration, "context-kept");
            context.ReportDiagnostic(Descriptor, declaration, "context-dropped");
        }

        private static void AnalyzeSyntaxTree(SyntaxTreeAnalysisContext context)
        {
            var location = context.Tree.GetRoot(context.CancellationToken).GetLocation();

            context.ReportDiagnostic(Descriptor, location, "tree-kept");
            context.ReportDiagnostic(Descriptor, location, "tree-dropped");
        }
    }
#pragma warning restore RS1041
#pragma warning restore RS1038
#pragma warning restore RS1036

    // RS1036/RS1038/RS1041 only apply to analyzers shipped in an analyzer package. This one only exists to exercise the extension methods.
#pragma warning disable RS1036 // A project containing analyzers or source generators should specify the property '<EnforceExtendedAnalyzerRules>true</EnforceExtendedAnalyzerRules>'
#pragma warning disable RS1038 // This compiler extension should not be implemented in an assembly containing a reference to Microsoft.CodeAnalysis.Workspaces
#pragma warning disable RS1041 // This compiler extension should not be implemented in an assembly with target framework
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class AdditionalFileAnalyzer : DiagnosticAnalyzer
    {
        private static readonly DiagnosticDescriptor Descriptor = new("MFTEST005", "Title", "Message {0}", "Category", DiagnosticSeverity.Warning, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Descriptor];

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterAdditionalFileAction(AnalyzeAdditionalFile);
        }

        private static void AnalyzeAdditionalFile(AdditionalFileAnalysisContext context)
        {
            var location = Location.Create(context.AdditionalFile.Path, new TextSpan(0, 0), new LinePositionSpan(new LinePosition(0, 0), new LinePosition(0, 0)));

            context.ReportDiagnostic(Descriptor, location, Path.GetFileName(context.AdditionalFile.Path));
        }
    }
#pragma warning restore RS1041
#pragma warning restore RS1038
#pragma warning restore RS1036

    private sealed class TestAdditionalText(string path, string text) : AdditionalText
    {
        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(text);
    }

    // RS1036/RS1038/RS1041 only apply to analyzers shipped in an analyzer package. This one only exists to exercise the extension methods.
#pragma warning disable RS1036 // A project containing analyzers or source generators should specify the property '<EnforceExtendedAnalyzerRules>true</EnforceExtendedAnalyzerRules>'
#pragma warning disable RS1038 // This compiler extension should not be implemented in an assembly containing a reference to Microsoft.CodeAnalysis.Workspaces
#pragma warning disable RS1041 // This compiler extension should not be implemented in an assembly with target framework
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class MessageArgsAnalyzer : DiagnosticAnalyzer
    {
        private static readonly DiagnosticDescriptor Descriptor = new("MFTEST002", "Title", "Message {0}", "Category", DiagnosticSeverity.Warning, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Descriptor];

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterSyntaxNodeAction(AnalyzeClassDeclaration, SyntaxKind.ClassDeclaration);
        }

        private static void AnalyzeClassDeclaration(SyntaxNodeAnalysisContext context)
        {
            var declaration = (ClassDeclarationSyntax)context.Node;
            var location = declaration.GetLocation();
            DiagnosticReporter reporter = context;

            reporter.ReportDiagnostic(Descriptor, declaration, "reporter-node");
            reporter.ReportDiagnostic(Descriptor, declaration.Identifier, "reporter-token");
            reporter.ReportDiagnostic(Descriptor, location, "reporter-location");
            reporter.ReportDiagnostic(Descriptor, (IEnumerable<Location>)[location], "reporter-locations");
            reporter.ReportDiagnostic(Descriptor, ImmutableDictionary<string, string?>.Empty, declaration, "reporter-properties");
            reporter.ReportDiagnostic(Descriptor, location);
            context.ReportDiagnostic(Descriptor, declaration, "context-node");
            context.ReportDiagnostic(Descriptor, (IEnumerable<Location>)[location], "context-locations");
        }
    }
#pragma warning restore RS1041
#pragma warning restore RS1038
#pragma warning restore RS1036

    // RS1036/RS1038/RS1041 only apply to analyzers shipped in an analyzer package. This one only exists to exercise the extension methods.
#pragma warning disable RS1036 // A project containing analyzers or source generators should specify the property '<EnforceExtendedAnalyzerRules>true</EnforceExtendedAnalyzerRules>'
#pragma warning disable RS1038 // This compiler extension should not be implemented in an assembly containing a reference to Microsoft.CodeAnalysis.Workspaces
#pragma warning disable RS1041 // This compiler extension should not be implemented in an assembly with target framework
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class AnalyzerOptionsAnalyzer : DiagnosticAnalyzer
    {
        private static readonly DiagnosticDescriptor Descriptor = new("MFTEST003", "Title", "Message {0}", "Category", DiagnosticSeverity.Warning, isEnabledByDefault: true);

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Descriptor];

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterSyntaxNodeAction(syntaxNodeContext => ReportWhenOptionsMatch(syntaxNodeContext, syntaxNodeContext.Options, syntaxNodeContext.Node.GetLocation(), nameof(SyntaxNodeAnalysisContext)), SyntaxKind.ClassDeclaration);
            context.RegisterSymbolAction(symbolContext => ReportWhenOptionsMatch(symbolContext, symbolContext.Options, symbolContext.Symbol.Locations[0], nameof(SymbolAnalysisContext)), SymbolKind.NamedType);
            context.RegisterOperationAction(operationContext => ReportWhenOptionsMatch(operationContext, operationContext.Options, operationContext.Operation.Syntax.GetLocation(), nameof(OperationAnalysisContext)), OperationKind.Invocation);
            context.RegisterOperationBlockAction(operationBlockContext => ReportWhenOptionsMatch(operationBlockContext, operationBlockContext.Options, operationBlockContext.OperationBlocks[0].Syntax.GetLocation(), nameof(OperationBlockAnalysisContext)));
            context.RegisterCompilationAction(compilationContext => ReportWhenOptionsMatch(compilationContext, compilationContext.Options, location: null, nameof(CompilationAnalysisContext)));
            context.RegisterSemanticModelAction(semanticModelContext => ReportWhenOptionsMatch(semanticModelContext, semanticModelContext.Options, semanticModelContext.SemanticModel.SyntaxTree.GetRoot(semanticModelContext.CancellationToken).GetLocation(), nameof(SemanticModelAnalysisContext)));
            context.RegisterSyntaxTreeAction(syntaxTreeContext => ReportWhenOptionsMatch(syntaxTreeContext, syntaxTreeContext.Options, syntaxTreeContext.Tree.GetRoot(syntaxTreeContext.CancellationToken).GetLocation(), nameof(SyntaxTreeAnalysisContext)));
            context.RegisterCodeBlockAction(codeBlockContext => ReportWhenOptionsMatch(codeBlockContext, codeBlockContext.Options, codeBlockContext.CodeBlock.GetLocation(), nameof(CodeBlockAnalysisContext)));
        }

        private static void ReportWhenOptionsMatch(DiagnosticReporter reporter, AnalyzerOptions options, Location? location, string contextName)
        {
            if (ReferenceEquals(reporter.Options, options))
            {
                reporter.ReportDiagnostic(Diagnostic.Create(Descriptor, location, contextName));
            }
        }
    }
#pragma warning restore RS1041
#pragma warning restore RS1038
#pragma warning restore RS1036

    private sealed class GeneratedCodeOptionProvider(string? generatedCode) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(generatedCode: null);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => new Options(generatedCode);

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => new Options(generatedCode: null);

        private sealed class Options(string? generatedCode) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value)
            {
                if (generatedCode is not null && key is "generated_code")
                {
                    value = generatedCode;
                    return true;
                }

                value = null;
                return false;
            }
        }
    }

    [Theory]
    [InlineData("value", "(value)")]
    [InlineData("a.b", "(a.b)")]
    [InlineData("M()", "(M())")]
    [InlineData("a[0]", "(a[0])")]
    [InlineData("(a)", "((a))")]
    [InlineData("this", "(this)")]
    [InlineData("\"literal\"", "(\"literal\")")]
    [InlineData("int", "(int)")]
    [InlineData("a ? b : c", "(a ? b : c)")]
    [InlineData("a ?? b", "(a ?? b)")]
    [InlineData("(string)a", "((string)a)")]
    [InlineData("a + b", "(a + b)")]
    [InlineData("a as string", "(a as string)")]
    [InlineData("await a", "(await a)")]
    [InlineData("-a", "(-a)")]
    public void Parenthesize_WrapsTheExpression(string expression, string expected)
    {
        var actual = SyntaxFactory.ParseExpression(expression).Parenthesize();

        Assert.Equal(expected, actual.ToFullString());
    }

    [Fact]
    public void Parenthesize_KeepsTriviaInsideOfTheParentheses()
    {
        var expression = SyntaxFactory.ParseExpression("  a  +  b // comment\n");

        Assert.Equal("(  a  +  b // comment\n)", expression.Parenthesize().ToFullString());
    }

    [Fact]
    public void Parenthesize_SyntaxNode_WrapsAnExpression()
    {
        SyntaxNode node = SyntaxFactory.ParseExpression("a + b");

        var actual = node.Parenthesize();

        Assert.IsType<ParenthesizedExpressionSyntax>(actual);
        Assert.Equal("(a + b)", actual.ToFullString());
    }

    [Fact]
    public void Parenthesize_SyntaxNode_ReturnsANonExpressionNodeAsIs()
    {
        SyntaxNode node = SyntaxFactory.ParseStatement("a + b;");

        Assert.Same(node, node.Parenthesize());
    }

#if ROSLYN_WORKSPACES
    [Fact]
    public void Parenthesize_AnnotatesTheParenthesesForTheSimplifier()
    {
        var parenthesized = SyntaxFactory.ParseExpression("a + b").Parenthesize();

        Assert.True(parenthesized.HasAnnotation(Microsoft.CodeAnalysis.Simplification.Simplifier.Annotation));
    }
#endif

    [Fact]
    public void ReadmeExample_CSharpVirtualCharService()
    {
        #region Roslyn_CSharpVirtualCharService
        var syntaxTree = CSharpSyntaxTree.ParseText("""var text = "G\u006fo";""");
        var token = syntaxTree.GetRoot().DescendantTokens().First(token => token.IsKind(SyntaxKind.StringLiteralToken));

        var chars = CSharpVirtualCharService.Instance.TryConvertToVirtualChars(token);
        Assert.False(chars.IsDefault); // default when the literal has errors
        Assert.Equal("Goo", chars.CreateString());

        // The second character of the value is written "\u006f" in the source
        Assert.Equal('o', chars[1].Value);
        Assert.Equal(@"\u006f", syntaxTree.GetText().ToString(chars[1].Span));

        // The location of the character, to report a diagnostic on it
        var location = Location.Create(syntaxTree, chars[1].Span);
        Assert.Equal(13, location.GetLineSpan().StartLinePosition.Character);
        #endregion
    }

    // The literals are separated by lines of "====". Meziantou.Framework.Roslyn.Fuzz uses them as seeds.
    private const string VirtualCharLiterals = """""
        "abc"
        ====
        ""
        ====
        "G\u006fo"
        ====
        "a\tb\\c\"d\'e\0\a\b\f\n\r\v"
        ====
        "\x41\x041\x0041\x41g\x4"
        ====
        "\U0001F600 \U00000041 \U0010FFFF"
        ====
        "\uD83D\uDE00 \uD83D \uDE00"
        ====
        "😀 é"
        ====
        'a'
        ====
        '\''
        ====
        '\u0041'
        ====
        '\x4'
        ====
        '"'
        ====
        @"a""b\c"
        ====
        @""
        ====
        @"line 1
        line 2"
        ====
        "abc"u8
        ====
        "a\nb"U8
        ====
        @"a""b"u8
        ====
        """a "b" c"""
        ====
        """"a """ b""""
        ====
        """x"""u8
        ====
        """
            line 1
              line 2
            """
        ====
        """

            after an empty line
            """
        ====
        """
            a
            """u8
        ====
        $"a{x}b{{c}}d\n"
        ====
        $"{x,5:X2}"
        ====
        $"\u0041{x}\t"
        ====
        $@"a""{x}""{{}}"
        ====
        @$"a{x}"
        ====
        $"""a{x}b"""
        ====
        $$"""{{{x}}} {a} "b" """
        ====
        $"""
            a {x}
              b {x:X2}
            c
            """
        ====
        $"""
            {x} after
            """
        ====
        $$"""
            {a}
                {{x}} b
            """
        """"";

    public static TheoryData<string> GetVirtualCharLiterals()
    {
        var data = new TheoryData<string>();
        foreach (var literal in VirtualCharLiterals.ReplaceLineEndings("\n").Split("\n====\n"))
        {
            data.Add(literal);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(GetVirtualCharLiterals))]
    public void CSharpVirtualCharService_ConvertsLiterals(string literal)
    {
        var syntaxTree = ParseVirtualCharLiteral(literal);
        var tokens = GetVirtualCharTokens(syntaxTree);
        Assert.NotEmpty(tokens);
        foreach (var token in tokens)
        {
            AssertVirtualChars(token, CSharpVirtualCharService.Instance.TryConvertToVirtualChars(token));
        }
    }

    [Theory]
    [InlineData(""" "G\u006fo" """, "G:1:1,o:2:6,o:8:1")]
    [InlineData(""" "a\tb" """, "a:1:1,U+0009:2:2,b:4:1")]
    [InlineData(""" "\x41g" """, "A:1:4,g:5:1")]
    [InlineData(""" "\x0041\x41" """, "A:1:6,A:7:4")]
    [InlineData(""" "\U0001F600" """, "U+D83D:1:6,U+DE00:7:4")]
    [InlineData(""" @"a""b" """, "a:2:1,\":3:2,b:5:1")]
    [InlineData(""" '\'' """, "':1:2")]
    [InlineData(""" "ab"u8 """, "a:1:1,b:2:1")]
    [InlineData(""""
        """a"b"""
        """", "a:3:1,\":4:1,b:5:1")]
    public void CSharpVirtualCharService_Spans(string literal, string expected)
    {
        var token = SyntaxFactory.ParseExpression(literal.Trim()).GetFirstToken();

        var chars = CSharpVirtualCharService.Instance.TryConvertToVirtualChars(token);

        Assert.Equal(expected, string.Join(",", EnumerateVirtualChars(chars).Select(ch => FormatVirtualChar(ch))));
    }

    [Fact]
    public void CSharpVirtualCharService_InterpolatedString()
    {
        var syntaxTree = ParseVirtualCharLiteral("""$"a{x}b{{\t{x:X2}" """);
        var tokens = GetVirtualCharTokens(syntaxTree);

        Assert.Equal(["a", "b{\t", "X2"], tokens.Select(token => CSharpVirtualCharService.Instance.TryConvertToVirtualChars(token).CreateString()));
    }

    [Fact]
    public void CSharpVirtualCharService_MultiLineRawString_RemovesIndentation()
    {
        var syntaxTree = ParseVirtualCharLiteral(""""
            """
                a
                  b
                """
            """");
        var token = GetVirtualCharTokens(syntaxTree).Single();

        var chars = CSharpVirtualCharService.Instance.TryConvertToVirtualChars(token);

        Assert.Equal("a\n  b", chars.CreateString().ReplaceLineEndings("\n"));
        var text = syntaxTree.GetText();
        Assert.Equal("a", text.ToString(chars[0].Span));
        Assert.Null(chars.Find(chars[0].Span.Start - 1)); // the indentation is not part of the value
    }

    [Fact]
    public void CSharpVirtualCharService_MultiLineRawString_IndentationWithControlZ()
    {
        // The C# lexer considers U+001A as whitespace
        var syntaxTree = ParseVirtualCharLiteral("\"\"\"\n\u001Aa\n\u001A\"\"\"");
        var token = GetVirtualCharTokens(syntaxTree).Single();

        var chars = CSharpVirtualCharService.Instance.TryConvertToVirtualChars(token);

        Assert.Equal("a", token.ValueText);
        Assert.Equal("a", chars.CreateString());
    }

#if ROSLYN_4_12_OR_GREATER
    [Fact]
    public void CSharpVirtualCharService_EscapeCharacter()
    {
        var token = SyntaxFactory.ParseExpression("""
            "a\eb"
            """, options: CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview)).GetFirstToken();

        var chars = CSharpVirtualCharService.Instance.TryConvertToVirtualChars(token);

        Assert.Equal("a\u001bb", chars.CreateString());
        Assert.Equal(new TextSpan(2, 2), chars[1].Span);
    }
#endif

    [Theory]
    [InlineData(""" "\q" """)]
    [InlineData(""" "abc """)]
    [InlineData(""" "\U00110000" """)]
    [InlineData(""" 'ab' """)]
    [InlineData(""" abc """)]
    [InlineData(""" 42 """)]
    public void CSharpVirtualCharService_ReturnsDefaultForInvalidOrNonLiteralTokens(string expression)
    {
        var token = SyntaxFactory.ParseExpression(expression.Trim()).GetFirstToken();

        Assert.True(CSharpVirtualCharService.Instance.TryConvertToVirtualChars(token).IsDefault);
    }

    [Fact]
    public void CSharpVirtualCharService_ReturnsDefaultInDirectives()
    {
        var syntaxTree = CSharpSyntaxTree.ParseText("""
            #line 1 "a\b.cs"
            #pragma checksum "file.cs" "{ff1816ec-aa5e-4d10-87f7-6f4963833460}" "ab007f1d23d9"
            class C { }
            """);
        var tokens = syntaxTree.GetRoot().DescendantTokens(descendIntoTrivia: true).Where(token => token.IsKind(SyntaxKind.StringLiteralToken)).ToArray();

        Assert.HasCount(4, tokens);
        Assert.All(tokens, token => Assert.True(CSharpVirtualCharService.Instance.TryConvertToVirtualChars(token).IsDefault));
    }

    [Fact]
    public void CSharpVirtualCharService_ReturnsDefaultForSkippedTokens()
    {
        // The parser skips the literal. Since Roslyn 5.3, it is a malformed raw string literal whose diagnostics are on the trivia instead of the token.
        var syntaxTree = CSharpSyntaxTree.ParseText("a@\0\"\"\"\"b\\c\"", CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview));
        var tokens = syntaxTree.GetRoot().DescendantTokens(descendIntoTrivia: true)
            .Where(token => token.Parent is SkippedTokensTriviaSyntax && token.Kind() is SyntaxKind.StringLiteralToken or SyntaxKind.SingleLineRawStringLiteralToken)
            .ToArray();

        Assert.NotEmpty(tokens);
        Assert.All(tokens, token => Assert.True(CSharpVirtualCharService.Instance.TryConvertToVirtualChars(token).IsDefault));
    }

    [Fact]
    public void CSharpVirtualCharService_TokenWithoutSyntaxTree()
    {
        var token = SyntaxFactory.Literal("a\tb");

        var chars = CSharpVirtualCharService.Instance.TryConvertToVirtualChars(token);

        Assert.Equal("a\tb", chars.CreateString());
        Assert.Equal(new TextSpan(2, 2), chars[1].Span);
    }

    [Fact]
    public void CSharpVirtualCharService_TryGetEscapeCharacter()
    {
        Assert.True(CSharpVirtualCharService.Instance.TryGetEscapeCharacter(new VirtualChar('\t', new TextSpan(0, 1)), out var escapedChar));
        Assert.Equal('t', escapedChar);
        Assert.True(CSharpVirtualCharService.Instance.TryGetEscapeCharacter(new VirtualChar('\0', new TextSpan(0, 1)), out escapedChar));
        Assert.Equal('0', escapedChar);
        Assert.False(CSharpVirtualCharService.Instance.TryGetEscapeCharacter(new VirtualChar('a', new TextSpan(0, 1)), out _));
        Assert.False(CSharpVirtualCharService.Instance.TryGetEscapeCharacter(new VirtualChar('\'', new TextSpan(0, 1)), out _));
    }

    [Fact]
    public void VirtualCharSequence_GetSubSequenceAndFind()
    {
        var token = SyntaxFactory.ParseExpression(""" "ab\tcd" """.Trim()).GetFirstToken();
        var chars = CSharpVirtualCharService.Instance.TryConvertToVirtualChars(token);

        var subSequence = chars.GetSubSequence(new TextSpan(1, 3));

        Assert.Equal("b\tc", subSequence.CreateString());
        Assert.Equal('\t', subSequence.Find(4)?.Value);
        Assert.Null(subSequence.Find(1));
        Assert.Null(subSequence.Find(7));
        Assert.True(subSequence.GetSubSequence(new TextSpan(3, 0)).IsEmpty);
        Assert.Throws<ArgumentOutOfRangeException>(() => subSequence[3]);
        Assert.True(default(VirtualCharSequence).IsDefault);
        Assert.True(VirtualCharSequence.Empty.IsEmpty);
        Assert.False(VirtualCharSequence.Empty.IsDefault);
    }

    [Fact]
    public void VirtualChar_EmptySpan_Throws()
    {
        Assert.Throws<ArgumentException>("span", () => new VirtualChar('a', default));
    }

    private static SyntaxTree ParseVirtualCharLiteral(string literal)
    {
        var syntaxTree = CSharpSyntaxTree.ParseText(
            "class C { void M(int x, int a) { _ = " + literal + "; } }",
            CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview));
        Assert.DoesNotContain(syntaxTree.GetDiagnostics(), diagnostic => diagnostic.Severity is DiagnosticSeverity.Error);
        return syntaxTree;
    }

    private static SyntaxToken[] GetVirtualCharTokens(SyntaxTree syntaxTree)
    {
        return syntaxTree.GetRoot().DescendantTokens()
            .Where(token => token.Kind() is SyntaxKind.StringLiteralToken or SyntaxKind.CharacterLiteralToken or SyntaxKind.Utf8StringLiteralToken
                or SyntaxKind.SingleLineRawStringLiteralToken or SyntaxKind.MultiLineRawStringLiteralToken
                or SyntaxKind.Utf8SingleLineRawStringLiteralToken or SyntaxKind.Utf8MultiLineRawStringLiteralToken
                or SyntaxKind.InterpolatedStringTextToken)
            .ToArray();
    }

    private static string FormatVirtualChar(VirtualChar ch)
    {
        var value = char.IsSurrogate(ch.Value) || char.IsControl(ch.Value) ? string.Create(CultureInfo.InvariantCulture, $"U+{(int)ch.Value:X4}") : ch.ToString();
        return string.Create(CultureInfo.InvariantCulture, $"{value}:{ch.Span.Start}:{ch.Span.Length}");
    }

    private static List<VirtualChar> EnumerateVirtualChars(VirtualCharSequence chars)
    {
        var result = new List<VirtualChar>();
        foreach (var ch in chars)
        {
            result.Add(ch);
        }

        return result;
    }

    private static void AssertVirtualChars(SyntaxToken token, VirtualCharSequence chars)
    {
        Assert.False(chars.IsDefault, token.ToString());

        // The value text of the interpolated strings that are not raw strings keeps the braces escaped
        var expectedValue = token.ValueText;
        if (token.IsKind(SyntaxKind.InterpolatedStringTextToken) && token.Parent?.Parent is InterpolatedStringExpressionSyntax interpolatedString
            && interpolatedString.StringStartToken.Kind() is SyntaxKind.InterpolatedStringStartToken or SyntaxKind.InterpolatedVerbatimStringStartToken)
        {
            expectedValue = expectedValue.Replace("{{", "{", StringComparison.Ordinal).Replace("}}", "}", StringComparison.Ordinal);
        }

        Assert.Equal(expectedValue, chars.CreateString());

        var text = token.SyntaxTree!.GetText();
        var isMultiLineRawString = token.Kind() is SyntaxKind.MultiLineRawStringLiteralToken or SyntaxKind.Utf8MultiLineRawStringLiteralToken
            || token.Parent?.Parent is InterpolatedStringExpressionSyntax { StringStartToken.RawKind: (int)SyntaxKind.InterpolatedMultiLineRawStringStartToken };
        VirtualChar? previous = null;
        foreach (var ch in EnumerateVirtualChars(chars))
        {
            Assert.True(token.Span.Contains(ch.Span));
            if (previous is { } previousChar)
            {
                if (isMultiLineRawString)
                {
                    Assert.True(previousChar.Span.End <= ch.Span.Start);
                }
                else
                {
                    Assert.Equal(previousChar.Span.End, ch.Span.Start);
                }
            }

            if (ch.Span.Length is 1)
            {
                Assert.Equal(text[ch.Span.Start], ch.Value);
            }

            Assert.Equal(ch, chars.Find(ch.Span.Start));
            previous = ch;
        }
    }
}
