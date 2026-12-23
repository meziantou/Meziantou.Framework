using System.Collections.Immutable;
using Meziantou.Framework.Roslyn;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Meziantou.Framework.StronglyTypedId;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StronglyTypedIdAnalyzer : DiagnosticAnalyzer
{
    private static readonly DiagnosticDescriptor UnsupportedType = new(
        id: "MFSTID0001",
        title: "Not supported type",
        messageFormat: "The type '{0}' is not supported",
        category: "StronglyTypedId",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnsupportedGuidGenerationStrategy = new(
        id: "MFSTID0002",
        title: "Guid generation strategy is not supported by the target framework",
        messageFormat: "'Guid.CreateVersion7()' is not available in the target framework, so 'GuidGenerationStrategy.Version7' cannot be used",
        category: "StronglyTypedId",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: [WellKnownDiagnosticTags.CompilationEnd]);

    private static readonly DiagnosticDescriptor UnusedGuidGenerationStrategy = new(
        id: "MFSTID0003",
        title: "Guid generation strategy is only applicable to Guid",
        messageFormat: "'GuidGenerationStrategy' has no effect as the underlying type is '{0}' instead of 'System.Guid'",
        category: "StronglyTypedId",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnsupportedGenericType = new(
        id: "MFSTID0004",
        title: "Generic types are not supported",
        messageFormat: "The type '{0}' cannot be a strongly-typed id because it is generic or nested in a generic type",
        category: "StronglyTypedId",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "An attribute argument cannot use a type parameter (CS0416), so the generated converters could not be associated with the type.");

    private static readonly DiagnosticDescriptor DuplicateAttribute = new(
        id: "MFSTID0005",
        title: "The type has several StronglyTypedId attributes",
        messageFormat: "The type '{0}' already has a StronglyTypedId attribute, so this one is ignored",
        category: "StronglyTypedId",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnsupportedDeclaration = new(
        id: "MFSTID0006",
        title: "Not supported type declaration",
        messageFormat: "The type '{0}' cannot be a strongly-typed id because {1}",
        category: "StronglyTypedId",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnsupportedLanguageVersion = new(
        id: "MFSTID0007",
        title: "C# 8 or later is required",
        messageFormat: "The generated code of the type '{0}' needs C# 8 or later: set 'LangVersion' in the project",
        category: "StronglyTypedId",
        DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(UnsupportedType, UnsupportedGuidGenerationStrategy, UnusedGuidGenerationStrategy, UnsupportedGenericType, DuplicateAttribute, UnsupportedDeclaration, UnsupportedLanguageVersion);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(InitializeCore);
    }

    private static void InitializeCore(CompilationStartAnalysisContext context)
    {
        var nonGenericAttribute = context.Compilation.GetTypeByMetadataName(StronglyTypedIdSourceGenerator.StronglyTypedIdAttributeName);
        var genericAttribute = context.Compilation.GetTypeByMetadataName(StronglyTypedIdSourceGenerator.StronglyTypedIdGenericAttributeName);
        if (nonGenericAttribute is null && genericAttribute is null)
            return;

        var supportNullableReferenceTypes = CompilationFeatures.SupportsNullableReferenceTypes(context.Compilation);
        var supportGuidCreateVersion7 = context.Compilation.SupportGuidCreateVersion7();
        var defaultsAttribute = context.Compilation.GetTypeByMetadataName(StronglyTypedIdSourceGenerator.StronglyTypedIdDefaultsAttributeName);
        if (!supportGuidCreateVersion7 && defaultsAttribute is not null)
        {
            context.RegisterCompilationEndAction(context => AnalyzeAssemblyDefaults(context, defaultsAttribute));
        }

        context.RegisterSymbolAction(context => AnalyzeSymbol(context, defaultsAttribute, supportGuidCreateVersion7, supportNullableReferenceTypes), SymbolKind.NamedType);
    }

    private static void AnalyzeAssemblyDefaults(CompilationAnalysisContext context, INamedTypeSymbol defaultsAttribute)
    {
        foreach (var attribute in context.Compilation.Assembly.GetAttributes())
        {
            if (!SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, defaultsAttribute))
                continue;

            if (GetGuidGenerationStrategy(attribute) is not StronglyTypedIdSourceGenerator.GuidGenerationStrategy.Version7)
                continue;

            var location = GetNamedArgumentLocation(attribute, StronglyTypedIdSourceGenerator.GuidGenerationStrategyPropertyName, context.CancellationToken)
                ?? attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation();
            if (location is not null)
            {
                context.ReportDiagnostic(Diagnostic.Create(UnsupportedGuidGenerationStrategy, location));
            }
        }
    }

    private static void AnalyzeSymbol(SymbolAnalysisContext context, INamedTypeSymbol? defaultsAttribute, bool supportGuidCreateVersion7, bool supportNullableReferenceTypes)
    {
        var symbol = (INamedTypeSymbol)context.Symbol;
        var hasAttribute = false;
        foreach (var attribute in symbol.GetAttributes())
        {
            var typeSymbol = StronglyTypedIdSourceGenerator.GetIdTypeSymbol(attribute);
            if (typeSymbol is null)
                continue;

            // The generator only uses the first attribute
            if (hasAttribute)
            {
                ReportDiagnostic(DuplicateAttribute, symbol.ToDisplayString());
                continue;
            }

            hasAttribute = true;
            if (!supportNullableReferenceTypes)
            {
                ReportDiagnostic(UnsupportedLanguageVersion, symbol.ToDisplayString());
                continue;
            }

            if (StronglyTypedIdSourceGenerator.IsGenericTypeOrNestedInGenericType(symbol))
            {
                ReportDiagnostic(UnsupportedGenericType, symbol.ToDisplayString());
                continue;
            }

            if (StronglyTypedIdSourceGenerator.GetUnsupportedDeclarationReason(symbol) is { } reason)
            {
                ReportDiagnostic(UnsupportedDeclaration, symbol.ToDisplayString(), reason);
                continue;
            }

            var idType = StronglyTypedIdSourceGenerator.GetIdType(typeSymbol);
            if (idType is StronglyTypedIdSourceGenerator.IdType.Unknown)
            {
                ReportDiagnostic(UnsupportedType, typeSymbol.ToDisplayString());
                continue;
            }

            if (StronglyTypedIdSourceGenerator.IsNamedAfterGeneratedMember(symbol.Name, idType, GetEffectiveGuidGenerationStrategy(attribute), StronglyTypedIdSourceGenerator.IsComparable(symbol)))
            {
                ReportDiagnostic(UnsupportedDeclaration, symbol.ToDisplayString(), "it has the name of a member that is generated in the type");
                continue;
            }

            var guidGenerationStrategy = GetGuidGenerationStrategy(attribute);
            if (guidGenerationStrategy is null)
                continue;

            if (idType is not StronglyTypedIdSourceGenerator.IdType.System_Guid)
            {
                ReportGuidGenerationStrategyDiagnostic(UnusedGuidGenerationStrategy, typeSymbol.ToDisplayString());
            }
            else if (!supportGuidCreateVersion7 && guidGenerationStrategy is StronglyTypedIdSourceGenerator.GuidGenerationStrategy.Version7)
            {
                ReportGuidGenerationStrategyDiagnostic(UnsupportedGuidGenerationStrategy);
            }

            void ReportDiagnostic(DiagnosticDescriptor descriptor, params object?[] messageArgs)
            {
                var location = attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation() ?? symbol.Locations.FirstOrDefault();
                if (location is not null)
                {
                    context.ReportDiagnostic(descriptor, location, messageArgs);
                }
            }

            void ReportGuidGenerationStrategyDiagnostic(DiagnosticDescriptor descriptor, params object?[] messageArgs)
            {
                var location = GetNamedArgumentLocation(attribute, StronglyTypedIdSourceGenerator.GuidGenerationStrategyPropertyName, context.CancellationToken)
                    ?? attribute.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation()
                    ?? symbol.Locations.FirstOrDefault();
                if (location is not null)
                {
                    context.ReportDiagnostic(descriptor, location, messageArgs);
                }
            }
        }

        // Same rules as the generator: the option of the attribute, then the one of the assembly, then the default value
        StronglyTypedIdSourceGenerator.GuidGenerationStrategy GetEffectiveGuidGenerationStrategy(AttributeData attribute)
        {
            var strategy = GetGuidGenerationStrategy(attribute);
            if (strategy is null && defaultsAttribute is not null)
            {
                strategy = context.Compilation.Assembly.GetAttributes()
                    .Where(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, defaultsAttribute))
                    .Select(GetGuidGenerationStrategy)
                    .FirstOrDefault(strategy => strategy is not null);
            }

            return strategy ?? StronglyTypedIdSourceGenerator.GuidGenerationStrategy.Version4;
        }
    }

    private static StronglyTypedIdSourceGenerator.GuidGenerationStrategy? GetGuidGenerationStrategy(AttributeData attribute)
    {
        foreach (var namedArgument in attribute.NamedArguments)
        {
            if (namedArgument.Key == StronglyTypedIdSourceGenerator.GuidGenerationStrategyPropertyName && namedArgument.Value.Value is int value)
                return (StronglyTypedIdSourceGenerator.GuidGenerationStrategy)value;
        }

        return null;
    }

    private static Location? GetNamedArgumentLocation(AttributeData attribute, string name, CancellationToken cancellationToken)
    {
        if (attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) is not AttributeSyntax { ArgumentList: not null } attributeSyntax)
            return null;

        foreach (var argument in attributeSyntax.ArgumentList.Arguments)
        {
            if (argument.NameEquals?.Name.Identifier.ValueText == name)
                return argument.GetLocation();
        }

        return null;
    }
}
