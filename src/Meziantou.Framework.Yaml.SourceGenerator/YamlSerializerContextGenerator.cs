using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Meziantou.Framework.Collections;
using Meziantou.Framework.Roslyn;

namespace Meziantou.Framework.Yaml.SourceGeneration;

/// <summary>
/// Generates YAML serialization metadata for types annotated with YAML source-generation attributes.
/// </summary>
[Generator]
public sealed partial class YamlSerializerContextGenerator : IIncrementalGenerator
{
    private const string GeneratedCodeTool = "Meziantou.Framework.Yaml.SourceGenerator";
    private const string YamlSerializableAttributeMetadataName = "Meziantou.Framework.Yaml.Serialization.YamlSerializableAttribute";
    private const string ContextOutputsTrackingName = "YamlContextOutputs";
    private static readonly string GeneratedCodeVersion = typeof(YamlSerializerContextGenerator).Assembly.GetName().Version?.ToString() ?? "0.0.0.0";

    private static readonly string ThrowHelperContent = GetEmbeddedSource("Meziantou.Framework.Yaml.Serialization.YamlThrowHelper.cs");
    private static readonly string MergeKeyContent = GetEmbeddedSource("Meziantou.Framework.Yaml.Serialization.Converters.YamlMergeKey.cs");
    private static readonly string MergedMappingKeysContent = GetEmbeddedSource("Meziantou.Framework.Yaml.Serialization.Converters.YamlMergedMappingKeys.cs");
    internal static readonly SymbolDisplayFormat FullyQualifiedNullableFormat = SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
        SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier | SymbolDisplayMiscellaneousOptions.ExpandValueTuple);

    // Tuple syntax cannot be used in every position a type name is emitted in (e.g. 'new (int A, string B)()' is invalid), so
    // tuple types are printed as their underlying System.ValueTuple type.
    internal static readonly SymbolDisplayFormat FullyQualifiedTypeFormat = SymbolDisplayFormat.FullyQualifiedFormat.WithMiscellaneousOptions(
        SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions | SymbolDisplayMiscellaneousOptions.ExpandValueTuple);

    private static readonly DiagnosticDescriptor ContextMustBePartial = new(
        id: "MFY001",
        title: "Yaml serializer context must be partial",
        messageFormat: "Type '{0}' derives from Meziantou.Framework.Yaml.Serialization.YamlSerializerContext and must be declared partial, as must its containing types, to support source generation",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnsupportedMemberType = new(
        id: "MFY002",
        title: "Unsupported member type",
        messageFormat: "Type '{0}' contains member '{1}' of unsupported type '{2}'. Use a supported scalar, collection, dictionary with a supported key, concrete generated type, or converter.",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnsupportedExtensionDataMember = new(
        id: "MFY003",
        title: "Unsupported extension data member",
        messageFormat: "Type '{0}' contains extension data member '{1}' of unsupported type '{2}'. Extension data members must be 'Dictionary<string, TValue>', 'IDictionary<string, TValue>', 'IReadOnlyDictionary<string, TValue>' where TValue is 'object' or 'Meziantou.Framework.Yaml.Nodes.YamlNode', or 'Meziantou.Framework.Yaml.Nodes.YamlMapping'.",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor MultipleExtensionDataMembers = new(
        id: "MFY004",
        title: "Multiple extension data members",
        messageFormat: "Type '{0}' contains multiple extension data members. Only one member can be annotated with [YamlExtensionData].",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidSourceGenerationOption = new(
        id: "MFY005",
        title: "Invalid source generation option",
        messageFormat: "Invalid source generation option on context '{0}': {1}",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidConverterType = new(
        id: "MFY006",
        title: "Invalid converter type",
        messageFormat: "Converter type '{0}' is invalid: {1}",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnsupportedSerializableType = new(
        id: "MFY007",
        title: "Unsupported serializable type",
        messageFormat: "Type '{0}' is not supported: {1}",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor FileLocalContext = new(
        id: "MFY008",
        title: "Yaml serializer context must not be file-local",
        messageFormat: "Type '{0}' derives from Meziantou.Framework.Yaml.Serialization.YamlSerializerContext and neither it nor its containing types can be file-local, as the source generator declares a part of the type in another file",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnsupportedConstructorParameter = new(
        id: "MFY009",
        title: "Unsupported constructor parameter",
        messageFormat: "The parameter '{1}' of the deserialization constructor of type '{0}' is not supported: {2}",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnusableMemberType = new(
        id: "MFY010",
        title: "Member type cannot be used by the generated code",
        messageFormat: "Type '{0}' contains member '{1}' whose type '{2}' cannot be used by the generated code: {3}",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InvalidDerivedTypeMapping = new(
        id: "MFY020",
        title: "Invalid derived type mapping",
        messageFormat: "Type '{0}' is not assignable to base type '{1}' in [YamlDerivedTypeMapping]",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor MissingYamlPolymorphicOnDerivedTypeMappingBase = new(
        id: "MFY021",
        title: "Derived type mapping base type has no polymorphic configuration",
        messageFormat: "Base type '{0}' in [YamlDerivedTypeMapping] has no [YamlPolymorphic] attribute; serializer-level defaults will be used",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor UnresolvedOpenGenericDerivedType = new(
        id: "MFY022",
        title: "Open generic derived type cannot be resolved",
        messageFormat: "Open generic derived type '{0}' cannot be resolved for base type '{1}' and is ignored. Ensure the type arguments of the derived type can be inferred from the base type.",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InferClosedTypePolymorphismOnNonClosedType = new(
        id: "MFY023",
        title: "Closed type polymorphism inference requires a closed type",
        messageFormat: "Type '{0}' enables [YamlPolymorphic(InferClosedTypePolymorphism = true)] but is not a closed type, so no derived type can be inferred. Declare the type 'closed' or register its derived types using [YamlDerivedType].",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor InferClosedTypePolymorphismWithExplicitDerivedTypes = new(
        id: "MFY024",
        title: "Closed type polymorphism inference is replaced by explicit derived types",
        messageFormat: "Type '{0}' enables [YamlPolymorphic(InferClosedTypePolymorphism = true)] but also declares [YamlDerivedType]. Explicit registrations replace inference, so only the derived types declared explicitly are serialized polymorphically.",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor IgnoredInferredDerivedType = new(
        id: "MFY025",
        title: "Inferred derived type is ignored",
        messageFormat: "Derived type '{0}' of the closed type '{1}' is ignored: {2}",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor DuplicateDerivedTypeRegistration = new(
        id: "MFY026",
        title: "Duplicate derived type registration",
        messageFormat: "Type '{0}' has conflicting derived type registrations: {1}",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor ConflictingEnumMemberNames = new(
        id: "MFY027",
        title: "Conflicting enum member names",
        messageFormat: "Several members of the enum '{0}' have the YAML name '{1}'. The names are matched ignoring the case. Change the names set by [YamlEnumMemberName].",
        category: "Meziantou.Framework.Yaml.SourceGeneration",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly ImmutableArray<DiagnosticDescriptor> SupportedDiagnosticDescriptors = ImmutableArray.Create(
        ContextMustBePartial,
        UnsupportedMemberType,
        UnsupportedExtensionDataMember,
        MultipleExtensionDataMembers,
        InvalidSourceGenerationOption,
        InvalidConverterType,
        UnsupportedSerializableType,
        FileLocalContext,
        UnsupportedConstructorParameter,
        UnusableMemberType,
        InvalidDerivedTypeMapping,
        MissingYamlPolymorphicOnDerivedTypeMappingBase,
        UnresolvedOpenGenericDerivedType,
        InferClosedTypePolymorphismOnNonClosedType,
        InferClosedTypePolymorphismWithExplicitDerivedTypes,
        IgnoredInferredDerivedType,
        DuplicateDerivedTypeRegistration,
        ConflictingEnumMemberNames);

    internal sealed class ContextValidationResult
    {
        public ContextValidationResult(
            ImmutableArray<Diagnostic> diagnostics,
            ImmutableArray<DerivedTypeMappingModel> derivedTypeMappings,
            ImmutableArray<ITypeSymbol> resolvedTypes,
            Dictionary<ITypeSymbol, int> indexByType)
        {
            Diagnostics = diagnostics;
            DerivedTypeMappings = derivedTypeMappings;
            ResolvedTypes = resolvedTypes;
            IndexByType = indexByType;
        }

        public ImmutableArray<Diagnostic> Diagnostics { get; }

        public ImmutableArray<DerivedTypeMappingModel> DerivedTypeMappings { get; }

        public ImmutableArray<ITypeSymbol> ResolvedTypes { get; }

        public Dictionary<ITypeSymbol, int> IndexByType { get; }

        public bool HasErrors => Diagnostics.Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    internal sealed class DerivedTypeMappingModel
    {
        public DerivedTypeMappingModel(
            ITypeSymbol baseType,
            ITypeSymbol derivedType,
            string? discriminator,
            string? tag,
            Location? location)
        {
            BaseType = baseType;
            DerivedType = derivedType;
            Discriminator = discriminator;
            Tag = tag;
            Location = location;
        }

        public ITypeSymbol BaseType { get; }

        public ITypeSymbol DerivedType { get; }

        public string? Discriminator { get; }

        public string? Tag { get; }

        public Location? Location { get; }
    }

    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // The diagnostics are reported by YamlSerializerContextAnalyzer, so the pipeline carries only the generated sources. They
        // are strings, so an edit that does not change them does not run the output step again, and no symbol is kept alive.
        // The exception is a context that cannot have a generated part: the compiler reports its abstract members, and then
        // does not show the diagnostics of the analyzers, so the generator reports the diagnostic itself.
        var contexts = context.SyntaxProvider.ForAttributeWithMetadataName(
            YamlSerializableAttributeMetadataName,
            static (node, _) => node is ClassDeclarationSyntax,
            static (syntaxContext, cancellationToken) => CreateContextOutput(syntaxContext, cancellationToken));

        var outputs = contexts.Collect()
            .Select(static (contexts, _) => DeduplicateContexts(contexts))
            .WithTrackingName(ContextOutputsTrackingName);

        context.RegisterSourceOutput(outputs, static (spc, outputs) =>
        {
            if (outputs.Length == 0)
                return;

            foreach (var output in outputs)
            {
                if (output.Error is not null)
                {
                    spc.ReportDiagnostic(output.Error.ToDiagnostic());
                }

                if (output.Source is not null)
                {
                    spc.AddSource(output.HintName, SourceText.From(output.Source, Encoding.UTF8));
                }
            }

            if (outputs.All(static output => output.Source is null))
                return;

            spc.AddSource($"YamlThrowHelper.g.cs", SourceText.From(ThrowHelperContent, Encoding.UTF8));
            spc.AddSource("YamlMergeKey.g.cs", SourceText.From(MergeKeyContent, Encoding.UTF8));
            spc.AddSource("YamlMergedMappingKeys.g.cs", SourceText.From(MergedMappingKeysContent, Encoding.UTF8));
            spc.AddSource("Microsoft.CodeAnalysis.EmbeddedAttribute", SourceText.From(""""
                // <auto-generated/>
                #pragma warning disable
                namespace Microsoft.CodeAnalysis
                {
                    internal sealed partial class EmbeddedAttribute : global::System.Attribute
                    {
                    }
                }
                """", encoding: Encoding.UTF8));
        });
    }

    private static ImmutableEquatableArray<ContextOutput> DeduplicateContexts(ImmutableArray<ContextOutput?> contexts)
    {
        // A context is found once per partial declaration that has [YamlSerializable]
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<ContextOutput>(contexts.Length);
        foreach (var output in contexts)
        {
            if (output is not null && emitted.Add(output.Key))
            {
                result.Add(output);
            }
        }

        return result.ToImmutableEquatableArray();
    }

    private static ContextOutput? CreateContextOutput(GeneratorAttributeSyntaxContext syntaxContext, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (syntaxContext.TargetNode is not ClassDeclarationSyntax classDeclaration || syntaxContext.TargetSymbol is not INamedTypeSymbol classSymbol)
        {
            return null;
        }

        var compilation = syntaxContext.SemanticModel.Compilation;
        var model = TryCreateContextModel(KnownTypes.Get(compilation), classSymbol, classDeclaration);
        if (model is null)
        {
            return null;
        }

        var validationResult = ValidateContext(compilation, model);
        if (!model.IsValid)
        {
            var error = ContextError.Create(validationResult.Diagnostics[0], model.ContextSymbol);
            return new ContextOutput(classSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ":" + error.FilePath, HintName: string.Empty, Source: null, error);
        }

        if (validationResult.HasErrors)
        {
            // Without the members of the context, the compiler reports that it does not implement its base type, and then does
            // not show the diagnostics of the analyzer
            var errors = validationResult.Diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(static diagnostic => diagnostic.Id + ": " + diagnostic.GetMessage(CultureInfo.InvariantCulture));
            var invalidContextSource = GenerateContextSource(compilation, model, validationResult.DerivedTypeMappings, validationResult.ResolvedTypes, validationResult.IndexByType, string.Join(" ", errors));
            return new ContextOutput(classSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), GetHintName(classSymbol), invalidContextSource, Error: null);
        }

        var source = GenerateContextSource(compilation, model, validationResult.DerivedTypeMappings, validationResult.ResolvedTypes, validationResult.IndexByType);
        return new ContextOutput(classSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), GetHintName(classSymbol), source, Error: null);
    }

    internal static object? TryCreateContextModel(SemanticModel semanticModel, ClassDeclarationSyntax classDeclaration)
    {
        if (semanticModel.GetDeclaredSymbol(classDeclaration) is not INamedTypeSymbol classSymbol)
        {
            return null;
        }

        return TryCreateContextModel(KnownTypes.Get(semanticModel.Compilation), classSymbol, classDeclaration);
    }

    private static ContextModel? TryCreateContextModel(KnownTypes knownTypes, INamedTypeSymbol classSymbol, ClassDeclarationSyntax classDeclaration)
    {
        if (!DerivesFromYamlSerializerContext(knownTypes, classSymbol))
        {
            return null;
        }

        var serializableTypes = ImmutableArray.CreateBuilder<SerializableTypeModel>();
        var derivedTypeMappings = ImmutableArray.CreateBuilder<DerivedTypeMappingModel>();
        var yamlSourceGenerationOptions = new SourceGenerationOptionsModel();
        foreach (var attribute in classSymbol.GetAttributes())
        {
            if (TryCreateSerializableTypeModel(knownTypes, attribute, out var serializableType))
            {
                serializableTypes.Add(serializableType);
                continue;
            }

            if (TryCreateDerivedTypeMappingModel(knownTypes, attribute, out var derivedTypeMapping))
            {
                derivedTypeMappings.Add(derivedTypeMapping);
                continue;
            }

            if (IsYamlSourceGenerationOptionsAttribute(knownTypes, attribute))
            {
                ApplyYamlSourceGenerationOptionsAttribute(attribute, yamlSourceGenerationOptions);
            }
        }

        if (serializableTypes.Count == 0)
        {
            return null;
        }

        var sourceGenerationOptions = new SourceGenerationOptionsModel();
        sourceGenerationOptions.ApplyFrom(yamlSourceGenerationOptions);

        var isPartial = IsPartialWithPartialContainingTypes(classDeclaration) && !IsFileLocal(classSymbol);
        var containingNamespace = classSymbol.ContainingNamespace;
        var namespaceName = containingNamespace is { IsGlobalNamespace: false } ? containingNamespace.ToDisplayString() : string.Empty;
        var typeName = classSymbol.Name;

        return new ContextModel(
            classSymbol,
            namespaceName,
            typeName,
            serializableTypes.ToImmutable(),
            derivedTypeMappings.ToImmutable(),
            sourceGenerationOptions,
            isValid: isPartial,
            knownTypes);
    }

    private sealed record ContextOutput(string Key, string HintName, string? Source, ContextError? Error);

    /// <summary>A diagnostic of the generator, which keeps no symbol or syntax tree alive in the pipeline.</summary>
    private sealed record ContextError(string DescriptorId, string ContextName, string FilePath, TextSpan Span, LinePositionSpan LineSpan)
    {
        public static ContextError Create(Diagnostic diagnostic, INamedTypeSymbol contextSymbol)
            => new(diagnostic.Id, contextSymbol.ToDisplayString(), diagnostic.Location.SourceTree?.FilePath ?? string.Empty, diagnostic.Location.SourceSpan, diagnostic.Location.GetLineSpan().Span);

        public Diagnostic ToDiagnostic()
            => Diagnostic.Create(SupportedDiagnosticDescriptors.First(descriptor => descriptor.Id == DescriptorId), Location.Create(FilePath, Span, LineSpan), ContextName);
    }

    /// <summary>Indicates the diagnostic is reported by the generator, so the analyzer must not report it too.</summary>
    internal static bool IsReportedByGenerator(Diagnostic diagnostic)
        => diagnostic.Id == ContextMustBePartial.Id || diagnostic.Id == FileLocalContext.Id;

    private static bool IsFileLocal(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsFileLocal)
            {
                return true;
            }
        }

        return false;
    }

    // The generated code repeats the declarations of the containing types, so they must be partial too
    private static bool IsPartialWithPartialContainingTypes(ClassDeclarationSyntax classDeclaration)
    {
        return classDeclaration.Modifiers.Any(modifier => modifier.IsKind(SyntaxKind.PartialKeyword)) &&
               classDeclaration.Ancestors().OfType<TypeDeclarationSyntax>().All(declaration => declaration.Modifiers.Any(modifier => modifier.IsKind(SyntaxKind.PartialKeyword)));
    }

    internal static ContextValidationResult ValidateContext(Compilation compilation, object? contextModel)
    {
        if (contextModel is not ContextModel model)
        {
            return new ContextValidationResult(
                ImmutableArray<Diagnostic>.Empty,
                ImmutableArray<DerivedTypeMappingModel>.Empty,
                ImmutableArray<ITypeSymbol>.Empty,
                new Dictionary<ITypeSymbol, int>(SymbolEqualityComparer.Default));
        }

        var knownTypes = model.KnownTypes;
        var diagnostics = ImmutableArray.CreateBuilder<Diagnostic>();
        if (!model.IsValid)
        {
            diagnostics.Add(Diagnostic.Create(IsFileLocal(model.ContextSymbol) ? FileLocalContext : ContextMustBePartial, model.ContextSymbol.Locations.FirstOrDefault(), model.ContextSymbol.ToDisplayString()));
            return new ContextValidationResult(
                diagnostics.ToImmutable(),
                ImmutableArray<DerivedTypeMappingModel>.Empty,
                ImmutableArray<ITypeSymbol>.Empty,
                new Dictionary<ITypeSymbol, int>(SymbolEqualityComparer.Default));
        }

        var derivedTypeMappings = ValidateDerivedTypeMappings(model, diagnostics);
        model.SourceGenerationOptions.DerivedTypeMappings = derivedTypeMappings;
        var resolvedTypes = ExpandSerializableTypes(
            knownTypes,
            model.SerializableTypes.Select(static item => item.TypeSymbol).ToImmutableArray(),
            derivedTypeMappings,
            model.SourceGenerationOptions,
            compilation);

        var indexByType = new Dictionary<ITypeSymbol, int>(resolvedTypes.Length, SymbolEqualityComparer.Default);
        for (var i = 0; i < resolvedTypes.Length; i++)
        {
            indexByType[resolvedTypes[i]] = i;
        }

        ValidateSourceGenerationOptions(diagnostics, compilation, model);
        ValidateResolvedTypes(diagnostics, model, resolvedTypes, indexByType, compilation);
        ValidateEnumMemberNames(diagnostics, model, resolvedTypes, compilation);

        // Validate that member types are generated as well (or are known scalars).
        var validatedPolymorphicTypes = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var reportedUnusableTypes = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        for (var i = 0; i < resolvedTypes.Length; i++)
        {
            if (resolvedTypes[i] is INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Interface } polymorphicCandidate && validatedPolymorphicTypes.Add(polymorphicCandidate.OriginalDefinition))
            {
                ValidateDerivedTypeRegistrations(knownTypes, diagnostics, polymorphicCandidate);
            }

            if (resolvedTypes[i] is not INamedTypeSymbol named || (named.TypeKind != TypeKind.Class && named.TypeKind != TypeKind.Struct))
            {
                continue;
            }

            ValidateYamlConverterAttribute(knownTypes, diagnostics, named, named);
            ValidateDerivedTypeAttributes(knownTypes, diagnostics, named);
            ValidateClosedTypePolymorphism(knownTypes, diagnostics, named, derivedTypeMappings, model.SourceGenerationOptions);

            // An unsupported type is reported as a whole, not through the members it would be written with, and a type
            // with a converter, of the type or of the context, is not written with its members.
            if (IsYamlNodeType(knownTypes, named) || IsKnownScalar(knownTypes, named) || GetUnsupportedTypeReason(knownTypes, named) is not null ||
                IsTypeHandledByConverter(knownTypes, named, model.SourceGenerationOptions.ConverterTypes, compilation))
            {
                continue;
            }

            if (TryGetCSharpUnionCases(knownTypes, named, out _) || TryGetFSharpOptionValueType(named, out _))
            {
                continue;
            }

            ValidateDeserializationConstructor(diagnostics, model, named, compilation, reportedUnusableTypes);

            var extensionDataMembers = GetExtensionDataMembers(knownTypes, named);
            if (extensionDataMembers.Length > 1)
            {
                diagnostics.Add(Diagnostic.Create(
                    MultipleExtensionDataMembers,
                    named.Locations.FirstOrDefault(),
                    named.ToDisplayString()));
            }

            ISymbol? extensionDataMember = extensionDataMembers.Length == 1 ? extensionDataMembers[0] : null;
            if (extensionDataMember is not null)
            {
                var extensionType = GetMemberType(extensionDataMember);
                if (extensionType is null || !IsSupportedExtensionDataMemberType(knownTypes, extensionType))
                {
                    diagnostics.Add(Diagnostic.Create(
                        UnsupportedExtensionDataMember,
                        extensionDataMember.Locations.FirstOrDefault(),
                        named.ToDisplayString(),
                        extensionDataMember.Name,
                        extensionType?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) ?? "<unknown>"));
                }
            }

            foreach (var member in GetSerializableMembers(knownTypes, named))
            {
                if (extensionDataMember is not null && SymbolEqualityComparer.Default.Equals(member, extensionDataMember))
                {
                    continue;
                }

                var memberType = GetMemberType(member);
                if (memberType is null)
                {
                    continue;
                }

                ValidateYamlConverterAttribute(knownTypes, diagnostics, member, memberType);

                // The generated code names the type of the member, even when a converter handles its value
                if (GetUnusableTypeReason(memberType, model.ContextSymbol, compilation, reportedUnusableTypes) is { } unusableTypeReason)
                {
                    diagnostics.Add(Diagnostic.Create(
                        UnusableMemberType,
                        member.Locations.FirstOrDefault(),
                        named.ToDisplayString(),
                        member.Name,
                        memberType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                        unusableTypeReason));
                    continue;
                }

                if (IsKnownScalar(knownTypes, memberType) || IsYamlNodeType(knownTypes, memberType) || IsUntypedObject(memberType))
                {
                    continue;
                }

                // Skip if the member itself has [YamlConverter(typeof(...))] — the converter handles serialization.
                if (HasYamlConverterAttribute(knownTypes, member))
                {
                    continue;
                }

                // Skip if the member type is handled by a converter (type-level attribute or context-level converter).
                if (IsTypeHandledByConverter(knownTypes, memberType, model.SourceGenerationOptions.ConverterTypes, compilation))
                {
                    continue;
                }

                if (TryGetArrayElementType(memberType, out var arrayElementType) ||
                    TryGetSequenceElementType(knownTypes, memberType, out arrayElementType, out _))
                {
                    if (IsKnownScalar(knownTypes, arrayElementType) || IsYamlNodeType(knownTypes, arrayElementType) || IsUntypedObject(arrayElementType) || indexByType.ContainsKey(GetNullableUnderlyingType(arrayElementType)) ||
                        IsTypeHandledByConverter(knownTypes, arrayElementType, model.SourceGenerationOptions.ConverterTypes, compilation))
                    {
                        continue;
                    }

                    diagnostics.Add(Diagnostic.Create(
                        UnsupportedMemberType,
                        member.Locations.FirstOrDefault(),
                        named.ToDisplayString(),
                        member.Name,
                        arrayElementType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
                    continue;
                }

                if (TryGetDictionaryTypes(knownTypes, memberType, out var dictionaryKeyType, out var dictionaryValueType, out _))
                {
                    if (!IsSupportedDictionaryKeyType(knownTypes, dictionaryKeyType))
                    {
                        diagnostics.Add(Diagnostic.Create(
                            UnsupportedMemberType,
                            member.Locations.FirstOrDefault(),
                            named.ToDisplayString(),
                            member.Name,
                            memberType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
                        continue;
                    }

                    if (IsKnownScalar(knownTypes, dictionaryValueType) || IsYamlNodeType(knownTypes, dictionaryValueType) || IsUntypedObject(dictionaryValueType) || indexByType.ContainsKey(GetNullableUnderlyingType(dictionaryValueType)) ||
                        IsTypeHandledByConverter(knownTypes, dictionaryValueType, model.SourceGenerationOptions.ConverterTypes, compilation))
                    {
                        continue;
                    }

                    diagnostics.Add(Diagnostic.Create(
                        UnsupportedMemberType,
                        member.Locations.FirstOrDefault(),
                        named.ToDisplayString(),
                        member.Name,
                        dictionaryValueType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
                    continue;
                }

                if (!indexByType.ContainsKey(GetNullableUnderlyingType(memberType)))
                {
                    diagnostics.Add(Diagnostic.Create(
                        UnsupportedMemberType,
                        member.Locations.FirstOrDefault(),
                        named.ToDisplayString(),
                        member.Name,
                        memberType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
                }
            }
        }

        // The other types, such as the types of the attributes of the context, that no member reports
        foreach (var type in resolvedTypes)
        {
            if (!reportedUnusableTypes.Contains(type) && GetUnusableTypeReason(type, model.ContextSymbol, compilation, reportedUnusableTypes) is { } reason)
            {
                var location = model.SerializableTypes.FirstOrDefault(serializableType => SymbolEqualityComparer.Default.Equals(serializableType.TypeSymbol, type))?.Location ?? model.ContextSymbol.Locations.FirstOrDefault();
                diagnostics.Add(Diagnostic.Create(UnsupportedSerializableType, location, type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), reason));
            }
        }

        return new ContextValidationResult(diagnostics.ToImmutable(), derivedTypeMappings, resolvedTypes, indexByType);
    }

    /// <summary>
    /// Reports the parameters of the deserialization constructor that the generated code cannot pass.
    /// </summary>
    private static void ValidateDeserializationConstructor(ImmutableArray<Diagnostic>.Builder diagnostics, ContextModel model, INamedTypeSymbol type, Compilation compilation, HashSet<ITypeSymbol> reportedUnusableTypes)
    {
        if (type.IsAbstract || GetSerializableTypeShapeIsNotObject(model.KnownTypes, type) || !TrySelectDeserializationConstructor(model.KnownTypes, type, out var constructor, out _) || constructor is null)
        {
            return;
        }

        foreach (var parameter in constructor.Parameters)
        {
            var reason = parameter switch
            {
                { RefKind: RefKind.Ref or RefKind.Out } => "it is passed by reference.",
                { Type: { IsRefLikeType: true } or IPointerTypeSymbol or IFunctionPointerTypeSymbol } => "its type cannot be stored in an object.",
                _ => GetUnusableTypeReason(parameter.Type, model.ContextSymbol, compilation, reportedUnusableTypes),
            };
            if (reason is not null)
            {
                diagnostics.Add(Diagnostic.Create(
                    UnsupportedConstructorParameter,
                    parameter.Locations.FirstOrDefault(),
                    type.ToDisplayString(),
                    parameter.Name,
                    reason + " Use '[YamlConstructor]' to select another constructor, or register a converter."));
            }
        }
    }

    /// <summary>Indicates the type is read by a dedicated reader, such as the one of a collection, rather than with its constructor and members.</summary>
    private static bool GetSerializableTypeShapeIsNotObject(KnownTypes knownTypes, INamedTypeSymbol type)
        => TryGetSequenceElementType(knownTypes, type, out _, out _) || TryGetDictionaryTypes(knownTypes, type, out _, out _, out _) || TryGetKeyValuePairTypes(knownTypes, type, out _, out _);

    /// <summary>
    /// Gets why the generated code cannot name <paramref name="type"/>, or <see langword="null"/> when it can. The types that
    /// cannot be named are added to <paramref name="unusableTypes"/>, including the ones that <paramref name="type"/> uses.
    /// </summary>
    private static string? GetUnusableTypeReason(ITypeSymbol type, INamedTypeSymbol contextSymbol, Compilation compilation, HashSet<ITypeSymbol> unusableTypes)
    {
        string? reason = null;
        if (type is IArrayTypeSymbol arrayType)
        {
            reason = GetUnusableTypeReason(arrayType.ElementType, contextSymbol, compilation, unusableTypes);
        }
        else if (type is INamedTypeSymbol { TypeKind: not TypeKind.Error } named)
        {
            foreach (var typeArgument in named.TypeArguments)
            {
                reason ??= GetUnusableTypeReason(typeArgument, contextSymbol, compilation, unusableTypes);
            }

            if (named.ContainingType is not null)
            {
                reason ??= GetUnusableTypeReason(named.ContainingType, contextSymbol, compilation, unusableTypes);
            }

            if (named.IsFileLocal)
            {
                reason ??= $"the type '{named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}' is file-local.";
            }
            else if (!compilation.IsSymbolAccessibleWithin(named, contextSymbol))
            {
                reason ??= $"the type '{named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}' is not accessible from the context '{contextSymbol.ToDisplayString()}'.";
            }
            else if (UnsafeAccessorRegistry.IsObsoleteError(named) && !UnsafeAccessorRegistry.IsInObsoleteContext(contextSymbol))
            {
                reason ??= $"the type '{named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}' is obsolete, and its use is an error.";
            }
        }

        if (reason is not null)
        {
            unusableTypes.Add(type);
        }

        return reason;
    }

    /// <summary>
    /// Reports the enums with a member whose YAML name is read as another member. The reflection-based serializer throws an
    /// <see cref="InvalidOperationException"/> for the same enums.
    /// </summary>
    private static void ValidateEnumMemberNames(ImmutableArray<Diagnostic>.Builder diagnostics, ContextModel model, ImmutableArray<ITypeSymbol> resolvedTypes, Compilation compilation)
    {
        var visited = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var type in resolvedTypes)
        {
            Visit(type, isKey: false);
            if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct or TypeKind.Interface } named || IsKnownScalar(model.KnownTypes, named) || IsYamlNodeType(model.KnownTypes, named) || HasYamlConverterAttribute(model.KnownTypes, named))
            {
                continue;
            }

            if (TryGetCSharpUnionCases(model.KnownTypes, named, out var unionCases))
            {
                foreach (var unionCase in unionCases)
                {
                    Visit(unionCase.Type, isKey: false);
                }

                continue;
            }

            foreach (var member in GetSerializableMembers(model.KnownTypes, named))
            {
                if (GetMemberType(member) is { } memberType && GetYamlConverterAttributeType(model.KnownTypes, member) is null)
                {
                    Visit(memberType, isKey: false);
                }
            }
        }

        // A key is written and read with the names of the enum, even when a converter handles its values
        void Visit(ITypeSymbol type, bool isKey)
        {
            type = GetNullableUnderlyingType(type);
            if (!isKey && (GetYamlConverterAttributeType(model.KnownTypes, type) is not null || IsTypeHandledByConverter(model.KnownTypes, type, model.SourceGenerationOptions.ConverterTypes, compilation)))
            {
                return;
            }

            if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum } enumType)
            {
                if (visited.Add(enumType) && GetConflictingEnumMember(model.KnownTypes, enumType) is { } conflict)
                {
                    var location = conflict.Field.Locations.FirstOrDefault(static location => location.IsInSource) ?? model.ContextSymbol.Locations.FirstOrDefault();
                    diagnostics.Add(Diagnostic.Create(ConflictingEnumMemberNames, location, enumType.ToDisplayString(), conflict.Name));
                }
            }
            else if (TryGetDictionaryTypes(model.KnownTypes, type, out var keyType, out var valueType, out _))
            {
                Visit(keyType, isKey: true);
                Visit(valueType, isKey: false);
            }
            else if (TryGetArrayElementType(type, out var elementType) || TryGetSequenceElementType(model.KnownTypes, type, out elementType, out _))
            {
                Visit(elementType, isKey: false);
            }
            else if (TryGetKeyValuePairTypes(model.KnownTypes, type, out keyType, out valueType))
            {
                Visit(keyType, isKey: false);
                Visit(valueType, isKey: false);
            }
        }
    }

    private static (IFieldSymbol Field, string Name)? GetConflictingEnumMember(KnownTypes knownTypes, INamedTypeSymbol enumType)
    {
        var customNames = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        var valuesWithCustomName = new HashSet<object?>();
        var fields = enumType.GetMembers().OfType<IFieldSymbol>().Where(static field => field is { IsStatic: true, HasConstantValue: true }).ToList();
        foreach (var field in fields)
        {
            if (GetEnumMemberCustomName(knownTypes, field) is not { } name)
                continue;

            if (customNames.TryGetValue(name, out var other) && !Equals(other, field.ConstantValue))
                return (field, name);

            customNames[name] = field.ConstantValue;
            valuesWithCustomName.Add(field.ConstantValue);
        }

        // A value without custom name is written with its default name, which must not be read as another value
        foreach (var field in fields)
        {
            if (!valuesWithCustomName.Contains(field.ConstantValue) && customNames.TryGetValue(field.Name, out var other) && !Equals(other, field.ConstantValue))
                return (field, field.Name);
        }

        return null;
    }

    /// <summary>
    /// Reports the types the generated serializer cannot read back: a collection of the base class library none of
    /// the collection shapes handles, a delegate or reflection type, an asynchronous sequence, a dictionary whose key
    /// type cannot be written as a scalar, and a collection of such an element. The reflection-based serializer throws
    /// a <see cref="NotSupportedException"/> for the same types.
    /// </summary>
    private static void ValidateResolvedTypes(
        ImmutableArray<Diagnostic>.Builder diagnostics,
        ContextModel model,
        ImmutableArray<ITypeSymbol> resolvedTypes,
        Dictionary<ITypeSymbol, int> indexByType,
        Compilation compilation)
    {
        var contextLocation = model.ContextSymbol.Locations.FirstOrDefault();
        foreach (var type in resolvedTypes)
        {
            Location? location = null;
            foreach (var serializableType in model.SerializableTypes)
            {
                if (SymbolEqualityComparer.Default.Equals(serializableType.TypeSymbol, type))
                {
                    location = serializableType.Location;
                    break;
                }
            }

            location ??= contextLocation;
            if (IsTypeHandledByConverter(model.KnownTypes, type, model.SourceGenerationOptions.ConverterTypes, compilation) || GetYamlConverterAttributeType(model.KnownTypes, type) is not null)
            {
                continue;
            }

            var reason = GetUnsupportedTypeReason(model.KnownTypes, type);
            if (reason is null && IsEnumerableWithoutMembers(model.KnownTypes, type))
            {
                reason = "it is enumerable, but it is not a supported collection and has no serializable member, so its elements would be lost. Implement ICollection<T> with a public parameterless constructor, use a supported collection, or register a converter.";
            }

            if (reason is null && TryGetDictionaryTypes(model.KnownTypes, type, out var keyType, out var valueType, out _))
            {
                if (!IsSupportedDictionaryKeyType(model.KnownTypes, keyType))
                {
                    reason = $"the dictionary key type '{keyType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}' cannot be written as a scalar. Use a string, an enum, a scalar type such as int or Guid, or object.";
                }
                else
                {
                    reason = GetUnsupportedElementTypeReason(valueType, indexByType, model, compilation);
                }
            }
            else if (reason is null && (TryGetArrayElementType(type, out var elementType) || TryGetSequenceElementType(model.KnownTypes, type, out elementType, out _)))
            {
                reason = GetUnsupportedElementTypeReason(elementType, indexByType, model, compilation);
            }
            else if (reason is null && TryGetFSharpOptionValueType(type, out var optionValueType))
            {
                reason = GetUnsupportedElementTypeReason(optionValueType, indexByType, model, compilation);
            }
            else if (reason is null && TryGetKeyValuePairTypes(model.KnownTypes, type, out keyType, out valueType))
            {
                reason = GetUnsupportedElementTypeReason(keyType, indexByType, model, compilation) ?? GetUnsupportedElementTypeReason(valueType, indexByType, model, compilation);
            }

            if (reason is not null)
            {
                diagnostics.Add(Diagnostic.Create(
                    UnsupportedSerializableType,
                    location,
                    type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    reason));
            }
        }
    }

    /// <summary>
    /// Gets a value indicating whether <paramref name="type"/> is an enumerable type serialized as an object that has no
    /// member, which would be written as an empty mapping. The reflection-based serializer rejects the same types.
    /// </summary>
    private static bool IsEnumerableWithoutMembers(KnownTypes knownTypes, ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct } named ||
            IsKnownScalar(knownTypes, named) ||
            IsYamlNodeType(knownTypes, named) ||
            TryGetSequenceElementType(knownTypes, named, out _, out _) ||
            TryGetDictionaryTypes(knownTypes, named, out _, out _, out _) ||
            TryGetKeyValuePairTypes(knownTypes, named, out _, out _) ||
            TryGetCSharpUnionCases(knownTypes, named, out _) ||
            !named.AllInterfaces.Any(static interfaceType => interfaceType.SpecialType == SpecialType.System_Collections_IEnumerable))
        {
            return false;
        }

        return GetSerializableMembers(knownTypes, named).Length == 0 && GetExtensionDataMembers(knownTypes, named).Length == 0;
    }

    private static string? GetUnsupportedElementTypeReason(ITypeSymbol elementType, Dictionary<ITypeSymbol, int> indexByType, ContextModel model, Compilation compilation)
    {
        if (IsKnownScalar(model.KnownTypes, elementType) || IsYamlNodeType(model.KnownTypes, elementType) || IsUntypedObject(elementType) ||
            indexByType.ContainsKey(GetNullableUnderlyingType(elementType)) ||
            IsTypeHandledByConverter(model.KnownTypes, elementType, model.SourceGenerationOptions.ConverterTypes, compilation))
        {
            return null;
        }

        var elementReason = GetUnsupportedTypeReason(model.KnownTypes, GetNullableUnderlyingType(elementType));
        return elementReason is null ? null : $"its element type '{elementType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}' is not supported: {elementReason}";
    }

    /// <summary>
    /// Gets why a type that none of the built-in shapes handles cannot be serialized as an object made of its members,
    /// or <see langword="null"/> when it can. This mirrors the reflection-based serializer.
    /// </summary>
    internal static string? GetUnsupportedTypeReason(KnownTypes knownTypes, ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named ||
            type.SpecialType == SpecialType.System_String ||
            IsKnownScalar(knownTypes, type) ||
            IsYamlNodeType(knownTypes, type) ||
            TryGetSequenceElementType(knownTypes, type, out _, out _) ||
            TryGetDictionaryTypes(knownTypes, type, out _, out _, out _) ||
            TryGetKeyValuePairTypes(knownTypes, type, out _, out _))
        {
            return null;
        }

        if (named.IsRefLikeType)
        {
            return "a ref struct cannot be stored in an object.";
        }

        if (named.TypeKind == TypeKind.Delegate || InheritsFrom(named, SpecialType.System_Delegate))
        {
            return "delegates cannot be serialized.";
        }

        if (InheritsFrom(named, knownTypes.MemberInfo))
        {
            return "reflection types cannot be serialized.";
        }

        var asyncEnumerableOfT = knownTypes.IAsyncEnumerableOfT;
        if (IsAsyncEnumerableInterface(named, asyncEnumerableOfT) || named.AllInterfaces.Any(symbol => IsAsyncEnumerableInterface(symbol, asyncEnumerableOfT)))
        {
            return "asynchronous sequences cannot be serialized synchronously. Materialize the sequence into a List<T> first.";
        }

        // Their properties have no setter, so their content would be lost
        if (KnownTypes.IsType(named, knownTypes.Range) || KnownTypes.IsType(named, knownTypes.Index))
        {
            return "its members are read-only, so it could not be read back. Use a custom converter.";
        }

        if ((IsNonGenericEnumerableInterface(named) || named.AllInterfaces.Any(IsNonGenericEnumerableInterface)) && IsDeclaredInSystemNamespace(named))
        {
            return "this collection type is not supported. Use a supported collection such as List<T>, Dictionary<TKey, TValue>, or an array.";
        }

        if (IsFSharpUnion(named))
        {
            return "a discriminated union of F# is only supported by the reflection-based serializer. Register a converter.";
        }

        if (TryGetFSharpOptionValueType(named, out var optionValueType) && CanOptionValueBeNull(optionValueType))
        {
            return "an option whose value can be null cannot be told apart from 'None'. Use a custom converter.";
        }

        if (IsEnumerableWithLostContent(knownTypes, named))
        {
            return "it is enumerable, but it is not a supported collection and none of its members can be read back, so its elements would be lost. Implement a single IEnumerable<T>, use a supported collection, or register a converter.";
        }

        return null;

        static bool IsAsyncEnumerableInterface(INamedTypeSymbol symbol, INamedTypeSymbol? asyncEnumerableOfT)
            => KnownTypes.IsConstructedFrom(symbol, asyncEnumerableOfT);

        static bool IsNonGenericEnumerableInterface(INamedTypeSymbol symbol)
            => symbol.SpecialType == SpecialType.System_Collections_IEnumerable;
    }

    private static bool InheritsFrom(INamedTypeSymbol type, INamedTypeSymbol? baseType)
    {
        if (baseType is null)
        {
            return false;
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool InheritsFrom(INamedTypeSymbol type, SpecialType baseType)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.SpecialType == baseType)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDeclaredInSystemNamespace(INamedTypeSymbol type)
    {
        // Every type derives from System.Object, so only the types a collection can derive from are considered.
        for (var current = type; current is not null && current.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); current = current.BaseType)
        {
            // The namespace is System or one of its descendants: its outermost namespace is System
            var outermostNamespace = current.ContainingNamespace;
            while (outermostNamespace is { ContainingNamespace.IsGlobalNamespace: false })
            {
                outermostNamespace = outermostNamespace.ContainingNamespace;
            }

            if (outermostNamespace is { IsGlobalNamespace: false, Name: "System" })
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reports a diagnostic when <c>[YamlConverter]</c> declares an open generic converter type that cannot be closed
    /// over the generic arguments of the annotated type or member type.
    /// </summary>
    private static void ValidateYamlConverterAttribute(KnownTypes knownTypes, ImmutableArray<Diagnostic>.Builder diagnostics, ISymbol symbol, ITypeSymbol typeToConvert)
    {
        var converterType = GetYamlConverterAttributeType(knownTypes, symbol);
        if (converterType is not INamedTypeSymbol namedConverterType || !IsOpenGenericConverterType(namedConverterType))
        {
            return;
        }

        if (!TryConstructOpenGenericConverterType(namedConverterType, typeToConvert, out _))
        {
            diagnostics.Add(Diagnostic.Create(
                InvalidConverterType,
                symbol.Locations.FirstOrDefault(),
                namedConverterType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                $"the open generic converter type is not compatible with type '{typeToConvert.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}'. Ensure that the total number of generic type parameters on the converter matches the number on the target type."));
        }
    }

    /// <summary>
    /// Reports the <c>[YamlDerivedType]</c> registrations of a type that conflict with an earlier one: the same derived
    /// type, discriminator, or tag registered twice, or two default derived types. The reflection-based serializer
    /// rejects them when the type is first used.
    /// </summary>
    private static void ValidateDerivedTypeRegistrations(KnownTypes knownTypes, ImmutableArray<Diagnostic>.Builder diagnostics, INamedTypeSymbol baseType)
    {
        var registrations = new DerivedTypeRegistrationSet();
        foreach (var attribute in baseType.GetAttributes())
        {
            if (!KnownTypes.IsAttribute(attribute, knownTypes.YamlDerivedTypeAttribute))
            {
                continue;
            }

            if (attribute.ConstructorArguments.Length < 1 ||
                attribute.ConstructorArguments[0].Kind != TypedConstantKind.Type ||
                attribute.ConstructorArguments[0].Value is not ITypeSymbol declaredDerivedType ||
                !TryResolveDerivedType(baseType, declaredDerivedType, out var derivedType))
            {
                continue;
            }

            string? discriminator = null;
            if (attribute.ConstructorArguments.Length >= 2)
            {
                discriminator = attribute.ConstructorArguments[1].Value switch
                {
                    string s => s,
                    int i => i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    _ => null,
                };
            }

            string? tag = null;
            foreach (var pair in attribute.NamedArguments)
            {
                if (string.Equals(pair.Key, "Tag", StringComparison.Ordinal) && pair.Value.Value is string tagValue)
                {
                    tag = tagValue;
                }
            }

            if (registrations.TryAdd(derivedType, discriminator, tag) is { } conflict)
            {
                diagnostics.Add(Diagnostic.Create(
                    DuplicateDerivedTypeRegistration,
                    attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? baseType.Locations.FirstOrDefault(),
                    baseType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    conflict));
            }
        }
    }

    /// <summary>Tracks the derived type registrations of a polymorphic type from a single source, to detect the conflicting ones.</summary>
    private sealed class DerivedTypeRegistrationSet
    {
        private readonly HashSet<ITypeSymbol> _derivedTypes = new(SymbolEqualityComparer.Default);
        private readonly Dictionary<string, ITypeSymbol> _discriminators = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ITypeSymbol> _tags = new(StringComparer.Ordinal);
        private ITypeSymbol? _defaultDerivedType;

        /// <summary>Registers a derived type, or describes why it conflicts with an earlier registration.</summary>
        /// <returns><see langword="null"/> when the registration is added; otherwise the description of the conflict.</returns>
        public string? TryAdd(ITypeSymbol derivedType, string? discriminator, string? tag)
        {
            var derivedTypeName = derivedType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            if (_derivedTypes.Contains(derivedType))
            {
                return $"the derived type '{derivedTypeName}' is registered more than once";
            }

            if (discriminator is not null && _discriminators.TryGetValue(discriminator, out var discriminatorType))
            {
                return $"the discriminator '{discriminator}' is registered for both '{discriminatorType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' and '{derivedTypeName}'";
            }

            if (tag is not null && _tags.TryGetValue(tag, out var tagType))
            {
                return $"the tag '{tag}' is registered for both '{tagType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' and '{derivedTypeName}'";
            }

            if (discriminator is null && tag is null && _defaultDerivedType is not null)
            {
                return $"both '{_defaultDerivedType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' and '{derivedTypeName}' are registered as the default derived type, without a discriminator or a tag";
            }

            _derivedTypes.Add(derivedType);
            if (discriminator is not null)
            {
                _discriminators.Add(discriminator, derivedType);
            }

            if (tag is not null)
            {
                _tags.Add(tag, derivedType);
            }

            if (discriminator is null && tag is null)
            {
                _defaultDerivedType = derivedType;
            }

            return null;
        }
    }

    /// <summary>
    /// Reports a diagnostic for each <c>[YamlDerivedType]</c> declaring an open generic derived type that cannot be
    /// closed over the type arguments of the base type.
    /// </summary>
    private static void ValidateDerivedTypeAttributes(KnownTypes knownTypes, ImmutableArray<Diagnostic>.Builder diagnostics, INamedTypeSymbol baseType)
    {
        foreach (var attribute in baseType.GetAttributes())
        {
            if (!KnownTypes.IsAttribute(attribute, knownTypes.YamlDerivedTypeAttribute))
            {
                continue;
            }

            if (attribute.ConstructorArguments.Length < 1)
            {
                continue;
            }

            var derivedArgument = attribute.ConstructorArguments[0];
            if (derivedArgument.Kind != TypedConstantKind.Type ||
                derivedArgument.Value is not INamedTypeSymbol derivedType ||
                GetAllTypeParameters(derivedType).Length == 0 ||
                !IsOpenGenericType(derivedType))
            {
                continue;
            }

            if (!TryResolveDerivedType(baseType, derivedType, out _))
            {
                diagnostics.Add(Diagnostic.Create(
                    UnresolvedOpenGenericDerivedType,
                    attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? baseType.Locations.FirstOrDefault(),
                    derivedType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    baseType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
            }
        }
    }

    /// <summary>
    /// Reports the misuses of <c>[YamlPolymorphic(InferClosedTypePolymorphism = true)]</c>: a type that is not
    /// declared <c>closed</c>, from which nothing can ever be inferred, and a type that also declares explicit
    /// registrations, which replace inference. When inference does apply, reports each derived type it has to ignore.
    /// </summary>
    private static void ValidateClosedTypePolymorphism(
        KnownTypes knownTypes,
        ImmutableArray<Diagnostic>.Builder diagnostics,
        INamedTypeSymbol baseType,
        ImmutableArray<DerivedTypeMappingModel> contextMappings,
        SourceGenerationOptionsModel sourceGenerationOptions)
    {
        AttributeData? polymorphicAttribute = null;
        var hasExplicitRegistrations = false;
        foreach (var attribute in baseType.GetAttributes())
        {
            if (KnownTypes.IsAttribute(attribute, knownTypes.YamlPolymorphicAttribute))
            {
                polymorphicAttribute = attribute;
            }
            else if (KnownTypes.IsAttribute(attribute, knownTypes.YamlDerivedTypeAttribute))
            {
                hasExplicitRegistrations = true;
            }
        }

        for (var i = 0; i < contextMappings.Length && !hasExplicitRegistrations; i++)
        {
            hasExplicitRegistrations = SymbolEqualityComparer.Default.Equals(contextMappings[i].BaseType, baseType);
        }

        bool? inferOverride = null;
        if (polymorphicAttribute is not null)
        {
            foreach (var pair in polymorphicAttribute.NamedArguments)
            {
                if (string.Equals(pair.Key, "InferClosedTypePolymorphism", StringComparison.Ordinal) && pair.Value.Value is bool inferValue)
                {
                    inferOverride = inferValue;
                }
            }
        }

        if (inferOverride is true)
        {
            var location = polymorphicAttribute!.ApplicationSyntaxReference?.GetSyntax().GetLocation() ?? baseType.Locations.FirstOrDefault();
            if (!ClosedTypeSymbolHelper.IsClosedType(baseType))
            {
                diagnostics.Add(Diagnostic.Create(
                    InferClosedTypePolymorphismOnNonClosedType,
                    location,
                    baseType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                return;
            }

            if (hasExplicitRegistrations)
            {
                diagnostics.Add(Diagnostic.Create(
                    InferClosedTypePolymorphismWithExplicitDerivedTypes,
                    location,
                    baseType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                return;
            }
        }

        if (!hasExplicitRegistrations && InfersClosedTypePolymorphism(baseType, inferOverride, sourceGenerationOptions))
        {
            InferClosedTypeDerivedTypes(baseType, diagnostics);
        }
    }

    /// <summary>
    /// Determines whether the derived types of <paramref name="baseType"/> are inferred from its closed hierarchy.
    /// </summary>
    private static bool InfersClosedTypePolymorphism(
        INamedTypeSymbol baseType,
        bool? declarationOverride,
        SourceGenerationOptionsModel sourceGenerationOptions)
        => (declarationOverride ?? sourceGenerationOptions.InferClosedTypePolymorphism ?? false) && ClosedTypeSymbolHelper.IsClosedType(baseType);

    /// <summary>
    /// Registers every descendant of a closed hierarchy, using its name, without the generic arity suffix, as its
    /// discriminator. A derived type that is itself closed brings its own hierarchy along, since it is known at
    /// compile time as well. Derived types are ordered by discriminator, base types first, so the generated metadata
    /// is deterministic.
    /// </summary>
    private static ImmutableArray<DerivedTypeInfoModel> InferClosedTypeDerivedTypes(
        INamedTypeSymbol baseType,
        ImmutableArray<Diagnostic>.Builder? diagnostics)
    {
        var derivedTypes = ImmutableArray.CreateBuilder<DerivedTypeInfoModel>();
        var seenDiscriminators = new HashSet<string>(StringComparer.Ordinal);
        var location = baseType.Locations.FirstOrDefault();

        // Each level is resolved against the type declaring it so an open generic derived type unifies with its own
        // base type. Only a newly registered type is expanded, and a type can only be registered once, so the
        // traversal always terminates.
        var pendingHierarchies = new Queue<INamedTypeSymbol>();
        pendingHierarchies.Enqueue(baseType);

        while (pendingHierarchies.Count > 0)
        {
            var declaringType = pendingHierarchies.Dequeue();
            foreach (var closedDerivedType in ClosedTypeSymbolHelper.GetClosedDerivedTypes(declaringType).OrderBy(static type => type.Name, StringComparer.Ordinal))
            {
                string? reason = null;
                if (!TryResolveDerivedType(declaringType, closedDerivedType, out var derivedType) || !IsAssignableTo(derivedType, baseType))
                {
                    reason = $"it cannot be resolved for the base type '{baseType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'";
                }
                else if (!ClosedTypeSymbolHelper.IsAtLeastAsVisibleAs(derivedType, baseType))
                {
                    reason = "it is less visible than the base type";
                }
                else if (!seenDiscriminators.Add(ClosedTypeSymbolHelper.GetInferredDiscriminator(derivedType)))
                {
                    reason = $"another derived type already uses the discriminator '{ClosedTypeSymbolHelper.GetInferredDiscriminator(derivedType)}'";
                }

                if (reason is not null)
                {
                    diagnostics?.Add(Diagnostic.Create(
                        IgnoredInferredDerivedType,
                        location,
                        closedDerivedType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                        baseType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                        reason));
                    continue;
                }

                derivedTypes.Add(new DerivedTypeInfoModel(derivedType!, ClosedTypeSymbolHelper.GetInferredDiscriminator(derivedType!), tag: null));

                if (derivedType is INamedTypeSymbol namedDerivedType && ClosedTypeSymbolHelper.IsClosedType(namedDerivedType))
                {
                    pendingHierarchies.Enqueue(namedDerivedType);
                }
            }
        }

        return derivedTypes.ToImmutable();
    }

    private static void ValidateSourceGenerationOptions(ImmutableArray<Diagnostic>.Builder diagnostics, Compilation compilation, ContextModel model)
    {
        var location = model.ContextSymbol.Locations.FirstOrDefault();
        var options = model.SourceGenerationOptions;

        if (options.IndentSize is < 1)
        {
            diagnostics.Add(Diagnostic.Create(
                InvalidSourceGenerationOption,
                location,
                model.ContextSymbol.ToDisplayString(),
                $"{nameof(options.IndentSize)} must be at least 1."));
        }

        if (string.Equals(options.DiscriminatorStyle, "Unspecified", StringComparison.Ordinal))
        {
            diagnostics.Add(Diagnostic.Create(
                InvalidSourceGenerationOption,
                location,
                model.ContextSymbol.ToDisplayString(),
                $"{nameof(options.DiscriminatorStyle)} cannot be Unspecified."));
        }

        if (options.ConverterTypes.IsDefaultOrEmpty)
        {
            return;
        }

        var yamlConverterSymbol = compilation.GetTypeByMetadataName("Meziantou.Framework.Yaml.Serialization.YamlConverter");
        if (yamlConverterSymbol is null)
        {
            return;
        }

        for (var i = 0; i < options.ConverterTypes.Length; i++)
        {
            var converterType = options.ConverterTypes[i];
            if (converterType is not INamedTypeSymbol named)
            {
                diagnostics.Add(Diagnostic.Create(
                    InvalidConverterType,
                    location,
                    converterType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    "Converter types must be named types."));
                continue;
            }

            if (named.TypeKind != TypeKind.Class && named.TypeKind != TypeKind.Struct)
            {
                diagnostics.Add(Diagnostic.Create(
                    InvalidConverterType,
                    location,
                    named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    "Converter types must be classes or structs."));
                continue;
            }

            if (named.IsAbstract)
            {
                diagnostics.Add(Diagnostic.Create(
                    InvalidConverterType,
                    location,
                    named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    "Converter types cannot be abstract."));
                continue;
            }

            if (named.IsUnboundGenericType || named.TypeArguments.Any(static arg => arg.TypeKind == TypeKind.TypeParameter))
            {
                diagnostics.Add(Diagnostic.Create(
                    InvalidConverterType,
                    location,
                    named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    "Converter types cannot be open generic types."));
                continue;
            }

            // The generated code lives in the context type, so a nested converter can be private and still usable.
            if (!compilation.IsSymbolAccessibleWithin(named, model.ContextSymbol))
            {
                diagnostics.Add(Diagnostic.Create(
                    InvalidConverterType,
                    location,
                    named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    "Converter types must be accessible from the generated context."));
                continue;
            }

            if (!named.IsOrInheritsFrom(yamlConverterSymbol))
            {
                diagnostics.Add(Diagnostic.Create(
                    InvalidConverterType,
                    location,
                    named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    $"Converter types must derive from '{yamlConverterSymbol.ToDisplayString()}'."));
                continue;
            }

            if (!named.InstanceConstructors.Any(ctor => ctor.Parameters.Length == 0 && compilation.IsSymbolAccessibleWithin(ctor, model.ContextSymbol)))
            {
                diagnostics.Add(Diagnostic.Create(
                    InvalidConverterType,
                    location,
                    named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                    "Converter types must provide a parameterless constructor accessible from the generated context."));
            }
        }
    }

    private static ImmutableArray<ITypeSymbol> ExpandSerializableTypes(
        KnownTypes knownTypes,
        ImmutableArray<ITypeSymbol> roots,
        ImmutableArray<DerivedTypeMappingModel> contextMappings,
        SourceGenerationOptionsModel sourceGenerationOptions,
        Compilation compilation)
    {
        // Always include explicitly declared root types. Additionally include polymorphic derived types and
        // statically discoverable member/element/value types so generated serializers can call into their
        // serializers without requiring explicit roots.
        var builder = ImmutableArray.CreateBuilder<ITypeSymbol>();
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var queue = new Queue<ITypeSymbol>();

        for (var i = 0; i < roots.Length; i++)
        {
            var root = roots[i];
            if (seen.Add(root))
            {
                builder.Add(root);
                queue.Enqueue(root);
            }
        }

        for (var i = 0; i < contextMappings.Length; i++)
        {
            var mapping = contextMappings[i];
            if (seen.Add(mapping.BaseType))
            {
                builder.Add(mapping.BaseType);
                queue.Enqueue(mapping.BaseType);
            }

            if (seen.Add(mapping.DerivedType))
            {
                builder.Add(mapping.DerivedType);
                queue.Enqueue(mapping.DerivedType);
            }
        }

        while (queue.Count != 0)
        {
            var type = queue.Dequeue();

            foreach (var dependency in GetTransitiveSerializableDependencies(knownTypes, type, contextMappings, sourceGenerationOptions, compilation))
            {
                if (seen.Add(dependency))
                {
                    builder.Add(dependency);
                    queue.Enqueue(dependency);
                }
            }

            if (type is not INamedTypeSymbol named)
            {
                continue;
            }

            foreach (var derived in GetPolymorphicDerivedTypes(knownTypes, named, contextMappings, sourceGenerationOptions))
            {
                if (seen.Add(derived))
                {
                    builder.Add(derived);
                    queue.Enqueue(derived);
                }
            }

            if (TryGetCSharpUnionCases(knownTypes, named, out var unionCases))
            {
                foreach (var unionCase in unionCases)
                {
                    // A 'T?' case is read and written through the metadata of 'T': the union already carries its own
                    // null state, so there is no separate contract to generate for the nullable wrapper.
                    if (IsKnownScalar(knownTypes, unionCase.RuntimeType) || IsYamlNodeType(knownTypes, unionCase.RuntimeType) || IsUntypedObject(unionCase.RuntimeType))
                    {
                        continue;
                    }

                    if (seen.Add(unionCase.RuntimeType))
                    {
                        builder.Add(unionCase.RuntimeType);
                        queue.Enqueue(unionCase.RuntimeType);
                    }
                }
            }
        }

        return builder.ToImmutable();
    }

    private static IEnumerable<ITypeSymbol> GetTransitiveSerializableDependencies(
        KnownTypes knownTypes,
        ITypeSymbol type,
        ImmutableArray<DerivedTypeMappingModel> contextMappings,
        SourceGenerationOptionsModel sourceGenerationOptions,
        Compilation compilation)
    {
        if (TryGetArrayElementType(type, out var arrayElementType))
        {
            if (ShouldGenerateTransitiveType(knownTypes, GetNullableUnderlyingType(arrayElementType), contextMappings, sourceGenerationOptions, compilation))
            {
                yield return GetNullableUnderlyingType(arrayElementType);
            }

            yield break;
        }

        if (TryGetSequenceElementType(knownTypes, type, out var sequenceElementType, out _))
        {
            if (ShouldGenerateTransitiveType(knownTypes, GetNullableUnderlyingType(sequenceElementType), contextMappings, sourceGenerationOptions, compilation))
            {
                yield return GetNullableUnderlyingType(sequenceElementType);
            }

            yield break;
        }

        if (TryGetDictionaryTypes(knownTypes, type, out var dictionaryKeyType, out var dictionaryValueType, out _))
        {
            if (IsSupportedDictionaryKeyType(knownTypes, dictionaryKeyType) &&
                ShouldGenerateTransitiveType(knownTypes, GetNullableUnderlyingType(dictionaryValueType), contextMappings, sourceGenerationOptions, compilation))
            {
                yield return GetNullableUnderlyingType(dictionaryValueType);
            }

            yield break;
        }

        if (TryGetFSharpOptionValueType(type, out var optionValueType))
        {
            if (ShouldGenerateTransitiveType(knownTypes, GetNullableUnderlyingType(optionValueType), contextMappings, sourceGenerationOptions, compilation))
            {
                yield return GetNullableUnderlyingType(optionValueType);
            }

            yield break;
        }

        if (TryGetKeyValuePairTypes(knownTypes, type, out var pairKeyType, out var pairValueType))
        {
            if (ShouldGenerateTransitiveType(knownTypes, GetNullableUnderlyingType(pairKeyType), contextMappings, sourceGenerationOptions, compilation))
            {
                yield return GetNullableUnderlyingType(pairKeyType);
            }

            if (ShouldGenerateTransitiveType(knownTypes, GetNullableUnderlyingType(pairValueType), contextMappings, sourceGenerationOptions, compilation))
            {
                yield return GetNullableUnderlyingType(pairValueType);
            }

            yield break;
        }

        // A type-level converter reads and writes the whole value, so the members of the type are never used.
        if (type is not INamedTypeSymbol named ||
            (named.TypeKind != TypeKind.Class && named.TypeKind != TypeKind.Struct) ||
            IsYamlNodeType(knownTypes, named) ||
            IsKnownScalar(knownTypes, named) ||
            HasYamlConverterAttribute(knownTypes, named))
        {
            yield break;
        }

        // A constructor parameter is read by the generated reader of its type, unlike a member, whose collection is read
        // inline, so a collection parameter needs its own reader.
        if (named.TypeKind is TypeKind.Class or TypeKind.Struct && !named.IsAbstract &&
            TrySelectDeserializationConstructor(knownTypes, named, out var constructor, out _) && constructor is not null)
        {
            foreach (var parameter in constructor.Parameters)
            {
                var parameterType = GetNullableUnderlyingType(parameter.Type);
                if ((parameterType is IArrayTypeSymbol || TryGetSequenceElementType(knownTypes, parameterType, out _, out _) || TryGetDictionaryTypes(knownTypes, parameterType, out _, out _, out _)) &&
                    ShouldGenerateTransitiveType(knownTypes, parameterType, contextMappings, sourceGenerationOptions, compilation))
                {
                    yield return parameterType;
                }
            }
        }

        var extensionDataMembers = GetExtensionDataMembers(knownTypes, named);
        foreach (var member in GetSerializableMembers(knownTypes, named))
        {
            if (extensionDataMembers.Any(extensionDataMember => SymbolEqualityComparer.Default.Equals(member, extensionDataMember)))
            {
                continue;
            }

            if (HasYamlConverterAttribute(knownTypes, member))
            {
                continue;
            }

            var memberType = GetMemberType(member);
            if (memberType is null)
            {
                continue;
            }

            foreach (var dependency in GetTransitiveSerializableMemberDependencies(knownTypes, memberType, contextMappings, sourceGenerationOptions, compilation))
            {
                yield return dependency;
            }
        }
    }

    private static IEnumerable<ITypeSymbol> GetTransitiveSerializableMemberDependencies(
        KnownTypes knownTypes,
        ITypeSymbol memberType,
        ImmutableArray<DerivedTypeMappingModel> contextMappings,
        SourceGenerationOptionsModel sourceGenerationOptions,
        Compilation compilation)
    {
        if (TryGetArrayElementType(memberType, out var arrayElementType))
        {
            if (ShouldGenerateTransitiveType(knownTypes, GetNullableUnderlyingType(arrayElementType), contextMappings, sourceGenerationOptions, compilation))
            {
                yield return GetNullableUnderlyingType(arrayElementType);
            }

            yield break;
        }

        if (TryGetSequenceElementType(knownTypes, memberType, out var sequenceElementType, out var sequenceKind) && sequenceKind is not SequenceKind.ReadOnlyCollection)
        {
            if (ShouldGenerateTransitiveType(knownTypes, GetNullableUnderlyingType(sequenceElementType), contextMappings, sourceGenerationOptions, compilation))
            {
                yield return GetNullableUnderlyingType(sequenceElementType);
            }

            yield break;
        }

        if (TryGetDictionaryTypes(knownTypes, memberType, out var dictionaryKeyType, out var dictionaryValueType, out var dictionaryKind) && dictionaryKind is not DictionaryKind.ReadOnlyDictionary)
        {
            if (IsSupportedDictionaryKeyType(knownTypes, dictionaryKeyType) &&
                ShouldGenerateTransitiveType(knownTypes, GetNullableUnderlyingType(dictionaryValueType), contextMappings, sourceGenerationOptions, compilation))
            {
                yield return GetNullableUnderlyingType(dictionaryValueType);
            }

            yield break;
        }

        // The underlying type of a nullable value type is generated so a nullable struct or union can be serialized.
        if (memberType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableMemberType)
        {
            memberType = nullableMemberType.TypeArguments[0];
        }

        if (ShouldGenerateTransitiveType(knownTypes, memberType, contextMappings, sourceGenerationOptions, compilation))
        {
            yield return memberType;
        }
    }

    private static ITypeSymbol GetNullableUnderlyingType(ITypeSymbol type)
        => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableType ? nullableType.TypeArguments[0] : type;

    private static bool ShouldGenerateTransitiveType(
        KnownTypes knownTypes,
        ITypeSymbol type,
        ImmutableArray<DerivedTypeMappingModel> contextMappings,
        SourceGenerationOptionsModel sourceGenerationOptions,
        Compilation compilation)
    {
        if (IsKnownScalar(knownTypes, type) ||
            IsYamlNodeType(knownTypes, type) ||
            IsUntypedObject(type))
        {
            return false;
        }

        // A type-level [YamlConverter] is honored by the generated reader and writer of the type, so the type is
        // generated even when it is not listed, like the reflection-based serializer resolves the converter from the type.
        if (type is INamedTypeSymbol attributedType &&
            HasYamlConverterAttribute(knownTypes, attributedType) &&
            attributedType.TypeArguments.All(static typeArgument => typeArgument.TypeKind != TypeKind.TypeParameter))
        {
            return true;
        }

        if (IsTypeHandledByConverter(knownTypes, type, sourceGenerationOptions.ConverterTypes, compilation))
        {
            return false;
        }

        if (type is IArrayTypeSymbol)
        {
            return true;
        }

        if (type is not INamedTypeSymbol named)
        {
            return false;
        }

        // A collection used as an element, a dictionary value, or a constructor parameter is read by its own generated
        // reader, including a collection interface such as IEnumerable<T>.
        if (named.TypeArguments.All(static typeArgument => typeArgument.TypeKind != TypeKind.TypeParameter) &&
            (TryGetSequenceElementType(knownTypes, named, out _, out _) || TryGetDictionaryTypes(knownTypes, named, out _, out _, out _)))
        {
            return true;
        }

        if (named.TypeKind == TypeKind.Interface)
        {
            return TryGetPolymorphismInfo(knownTypes, named, contextMappings, sourceGenerationOptions, out var polymorphism) &&
                polymorphism.DerivedTypes.Length != 0;
        }

        // An unsupported type is not generated, so the member using it is reported.
        if (GetUnsupportedTypeReason(knownTypes, named) is not null)
        {
            return false;
        }

        if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ||
            named.SpecialType == SpecialType.System_Object ||
            named.TypeKind is TypeKind.Delegate or TypeKind.TypeParameter ||
            named.IsUnboundGenericType ||
            named.TypeArguments.Any(static typeArgument => typeArgument.TypeKind == TypeKind.TypeParameter))
        {
            return false;
        }

        return named.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Enum;
    }

    private static bool TryGetArrayElementType(ITypeSymbol type, out ITypeSymbol elementType)
    {
        if (type is IArrayTypeSymbol arrayType && arrayType.Rank == 1)
        {
            elementType = arrayType.ElementType;
            return true;
        }

        elementType = null!;
        return false;
    }

    private static bool TryGetListElementType(KnownTypes knownTypes, ITypeSymbol type, out ITypeSymbol elementType)
    {
        if (type is INamedTypeSymbol named
            && KnownTypes.IsConstructedFrom(named, knownTypes.ListOfT)
            && named.TypeArguments.Length == 1)
        {
            elementType = named.TypeArguments[0];
            return true;
        }

        elementType = null!;
        return false;
    }

    private static bool TryGetSequenceElementType(KnownTypes knownTypes, ITypeSymbol type, out ITypeSymbol elementType, out SequenceKind kind)
    {
        if (TryGetListElementType(knownTypes, type, out elementType))
        {
            kind = SequenceKind.List;
            return true;
        }

        if (type is INamedTypeSymbol named
            && named.IsGenericType
            && named.TypeArguments.Length == 1)
        {
            var constructed = named.ConstructedFrom;
            if (constructed.SpecialType is SpecialType.System_Collections_Generic_IEnumerable_T
                or SpecialType.System_Collections_Generic_IReadOnlyList_T
                or SpecialType.System_Collections_Generic_IReadOnlyCollection_T
                or SpecialType.System_Collections_Generic_IList_T
                or SpecialType.System_Collections_Generic_ICollection_T)
            {
                elementType = named.TypeArguments[0];
                kind = SequenceKind.Enumerable;
                return true;
            }

            SequenceKind? constructedKind = null;
            if (KnownTypes.IsType(constructed, knownTypes.HashSetOfT) ||
                KnownTypes.IsType(constructed, knownTypes.ISetOfT) ||
                KnownTypes.IsType(constructed, knownTypes.IReadOnlySetOfT))
            {
                constructedKind = SequenceKind.Set;
            }
            else if (KnownTypes.IsType(constructed, knownTypes.ImmutableArrayOfT))
            {
                constructedKind = SequenceKind.ImmutableArray;
            }
            else if (KnownTypes.IsType(constructed, knownTypes.ImmutableListOfT))
            {
                constructedKind = SequenceKind.ImmutableList;
            }
            else if (KnownTypes.IsType(constructed, knownTypes.ImmutableHashSetOfT))
            {
                constructedKind = SequenceKind.ImmutableHashSet;
            }
            else if (KnownTypes.IsType(constructed, knownTypes.QueueOfT))
            {
                constructedKind = SequenceKind.Queue;
            }
            else if (KnownTypes.IsType(constructed, knownTypes.StackOfT))
            {
                constructedKind = SequenceKind.Stack;
            }
            else if (KnownTypes.IsType(constructed, knownTypes.ConcurrentQueueOfT))
            {
                constructedKind = SequenceKind.ConcurrentQueue;
            }
            else if (KnownTypes.IsType(constructed, knownTypes.ConcurrentStackOfT))
            {
                constructedKind = SequenceKind.ConcurrentStack;
            }
            else if (KnownTypes.IsType(constructed, knownTypes.ConcurrentBagOfT))
            {
                constructedKind = SequenceKind.ConcurrentBag;
            }
            else if (KnownTypes.IsType(constructed, knownTypes.FrozenSetOfT))
            {
                constructedKind = SequenceKind.FrozenSet;
            }
            else if (KnownTypes.IsType(constructed, knownTypes.ArraySegmentOfT))
            {
                constructedKind = SequenceKind.ArraySegment;
            }

            if (constructedKind is { } sequenceKind)
            {
                elementType = named.TypeArguments[0];
                kind = sequenceKind;
                return true;
            }
        }

        if (TryGetMutableCollectionElementType(knownTypes, type, out elementType))
        {
            kind = SequenceKind.MutableCollection;
            return true;
        }

        if (TryGetReadOnlyCollectionElementType(knownTypes, type, out elementType, out _))
        {
            kind = SequenceKind.ReadOnlyCollection;
            return true;
        }

        elementType = null!;
        kind = default;
        return false;
    }

    private static bool TryGetMutableCollectionElementType(KnownTypes knownTypes, ITypeSymbol type, out ITypeSymbol elementType)
    {
        elementType = null!;

        if (type is not INamedTypeSymbol named ||
            named.TypeKind != TypeKind.Class ||
            named.IsAbstract ||
            named.InstanceConstructors.All(static constructor => constructor.Parameters.Length != 0 || constructor.DeclaredAccessibility != Accessibility.Public))
        {
            return false;
        }

        ITypeSymbol? matchedElementType = null;
        foreach (var interfaceType in named.AllInterfaces)
        {
            var constructed = interfaceType.ConstructedFrom;
            if (KnownTypes.IsType(constructed, knownTypes.IDictionary) ||
                KnownTypes.IsType(constructed, knownTypes.IDictionaryOfTKeyTValue) ||
                KnownTypes.IsType(constructed, knownTypes.IReadOnlyDictionaryOfTKeyTValue))
            {
                return false;
            }

            if (constructed.SpecialType != SpecialType.System_Collections_Generic_ICollection_T ||
                interfaceType.TypeArguments.Length != 1)
            {
                continue;
            }

            var currentElementType = interfaceType.TypeArguments[0];
            if (matchedElementType is not null && !SymbolEqualityComparer.Default.Equals(matchedElementType, currentElementType))
            {
                return false;
            }

            matchedElementType = currentElementType;
        }

        if (matchedElementType is null)
        {
            return false;
        }

        elementType = matchedElementType;
        return true;
    }

    private static bool TryGetDictionaryValueType(KnownTypes knownTypes, ITypeSymbol type, out ITypeSymbol valueType, out bool isReadOnly)
    {
        if (type is INamedTypeSymbol named
            && named.IsGenericType
            && named.TypeArguments.Length == 2
            && named.TypeArguments[0].SpecialType == SpecialType.System_String)
        {
            var definition = named.ConstructedFrom;
            if (KnownTypes.IsType(definition, knownTypes.DictionaryOfTKeyTValue) || KnownTypes.IsType(definition, knownTypes.IDictionaryOfTKeyTValue))
            {
                valueType = named.TypeArguments[1];
                isReadOnly = false;
                return true;
            }

            if (KnownTypes.IsType(definition, knownTypes.IReadOnlyDictionaryOfTKeyTValue))
            {
                valueType = named.TypeArguments[1];
                isReadOnly = true;
                return true;
            }
        }

        valueType = null!;
        isReadOnly = false;
        return false;
    }

    private static bool TryGetDictionaryTypes(KnownTypes knownTypes, ITypeSymbol type, out ITypeSymbol keyType, out ITypeSymbol valueType, out DictionaryKind kind)
    {
        if (type is INamedTypeSymbol named
            && named.IsGenericType
            && named.TypeArguments.Length == 2)
        {
            var constructed = named.ConstructedFrom;
            DictionaryKind? constructedKind = null;
            if (KnownTypes.IsType(constructed, knownTypes.DictionaryOfTKeyTValue))
            {
                constructedKind = DictionaryKind.Dictionary;
            }
            else if (KnownTypes.IsType(constructed, knownTypes.IDictionaryOfTKeyTValue))
            {
                constructedKind = DictionaryKind.IDictionary;
            }
            else if (KnownTypes.IsType(constructed, knownTypes.IReadOnlyDictionaryOfTKeyTValue))
            {
                constructedKind = DictionaryKind.IReadOnlyDictionary;
            }
            else if (KnownTypes.IsType(constructed, knownTypes.OrderedDictionaryOfTKeyTValue))
            {
                constructedKind = DictionaryKind.OrderedDictionary;
            }
            else if (KnownTypes.IsType(constructed, knownTypes.FrozenDictionaryOfTKeyTValue))
            {
                constructedKind = DictionaryKind.FrozenDictionary;
            }

            if (constructedKind is { } dictionaryKind)
            {
                keyType = named.TypeArguments[0];
                valueType = named.TypeArguments[1];
                kind = dictionaryKind;
                return true;
            }
        }

        if (TryGetMutableDictionaryTypes(knownTypes, type, out keyType, out valueType))
        {
            kind = DictionaryKind.MutableDictionary;
            return true;
        }

        if (TryGetReadOnlyDictionaryTypes(knownTypes, type, out keyType, out valueType, out _))
        {
            kind = DictionaryKind.ReadOnlyDictionary;
            return true;
        }

        keyType = null!;
        valueType = null!;
        kind = default;
        return false;
    }

    /// <summary>
    /// Matches the dictionaries the reflection-based serializer creates with their parameterless constructor, such as
    /// <c>SortedDictionary&lt;TKey, TValue&gt;</c> or <c>ConcurrentDictionary&lt;TKey, TValue&gt;</c>.
    /// </summary>
    private static bool TryGetMutableDictionaryTypes(KnownTypes knownTypes, ITypeSymbol type, out ITypeSymbol keyType, out ITypeSymbol valueType)
    {
        keyType = null!;
        valueType = null!;

        if (type is not INamedTypeSymbol named ||
            named.TypeKind != TypeKind.Class ||
            named.IsAbstract ||
            IsYamlNodeType(knownTypes, named) ||
            !named.InstanceConstructors.Any(static constructor => constructor.Parameters.Length == 0 && constructor.DeclaredAccessibility == Accessibility.Public))
        {
            return false;
        }

        INamedTypeSymbol? dictionaryInterface = null;
        foreach (var interfaceType in named.AllInterfaces)
        {
            if (!KnownTypes.IsConstructedFrom(interfaceType, knownTypes.IDictionaryOfTKeyTValue))
            {
                continue;
            }

            if (dictionaryInterface is not null && !SymbolEqualityComparer.Default.Equals(dictionaryInterface, interfaceType))
            {
                return false;
            }

            dictionaryInterface = interfaceType;
        }

        if (dictionaryInterface is null)
        {
            return false;
        }

        keyType = dictionaryInterface.TypeArguments[0];
        valueType = dictionaryInterface.TypeArguments[1];
        return true;
    }

    /// <summary>Gets the statement declaring the <c>dictionary</c> local a generated reader fills.</summary>
    private static string GetDictionaryVariableDeclaration(KnownTypes knownTypes, ITypeSymbol dictionaryType, string keyTypeName, string valueTypeName, string comparerExpression)
    {
        _ = TryGetDictionaryTypes(knownTypes, dictionaryType, out _, out _, out var kind);
        dictionaryType = dictionaryType.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        return kind switch
        {
            // The indexer and ContainsKey may be implemented explicitly, so the dictionary is used through the interface.
            DictionaryKind.MutableDictionary => "global::System.Collections.Generic.IDictionary<" + keyTypeName + ", " + valueTypeName + "> dictionary = new " + dictionaryType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "()",
            DictionaryKind.OrderedDictionary => "var dictionary = new global::System.Collections.Generic.OrderedDictionary<" + keyTypeName + ", " + valueTypeName + ">(" + comparerExpression + ")",
            _ => "var dictionary = new global::System.Collections.Generic.Dictionary<" + keyTypeName + ", " + valueTypeName + ">(" + comparerExpression + ")",
        };
    }

    /// <summary>
    /// Gets whether the <c>dictionary</c> local of a dictionary with string keys finds its keys as the set of the keys
    /// of the mapping does: it is a dictionary of the BCL created empty with the comparer of the property names.
    /// </summary>
    private static bool HasKeysOfMapping(KnownTypes knownTypes, ITypeSymbol dictionaryType)
    {
        _ = TryGetDictionaryTypes(knownTypes, dictionaryType, out _, out _, out var kind);
        return kind is not DictionaryKind.MutableDictionary;
    }

    /// <summary>
    /// Gets whether a mapping that several merge keys refer to can be read once: the dictionary is one of the BCL, and its
    /// values can be immutable. The reader checks the untyped values and the custom converters.
    /// </summary>
    private static bool CanShareMergedMappings(KnownTypes knownTypes, ITypeSymbol dictionaryType, ITypeSymbol valueType)
    {
        _ = TryGetDictionaryTypes(knownTypes, dictionaryType, out _, out _, out var kind);
        return kind is not (DictionaryKind.MutableDictionary or DictionaryKind.ReadOnlyDictionary) && valueType.SpecialType is
            SpecialType.System_String or SpecialType.System_Object or SpecialType.System_Boolean or SpecialType.System_Char or
            SpecialType.System_SByte or SpecialType.System_Byte or SpecialType.System_Int16 or SpecialType.System_UInt16 or
            SpecialType.System_Int32 or SpecialType.System_UInt32 or SpecialType.System_Int64 or SpecialType.System_UInt64 or
            SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal;
    }

    /// <summary>Gets the expression converting the <c>dictionary</c> local to the dictionary type.</summary>
    private static string GetDictionaryResultExpression(KnownTypes knownTypes, ITypeSymbol dictionaryType)
    {
        _ = TryGetDictionaryTypes(knownTypes, dictionaryType, out _, out _, out var kind);
        return kind switch
        {
            DictionaryKind.MutableDictionary => "((" + dictionaryType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")dictionary)",
            DictionaryKind.FrozenDictionary => "global::System.Collections.Frozen.FrozenDictionary.ToFrozenDictionary(dictionary, dictionary.Comparer)",
            DictionaryKind.ReadOnlyDictionary => GetReadOnlyDictionaryCreationExpression(knownTypes, dictionaryType),
            _ => "dictionary",
        };
    }

    /// <summary>
    /// Matches the types serialized as a mapping with two entries, whose names follow the property naming policy, and
    /// created from their two values: <c>KeyValuePair&lt;TKey, TValue&gt;</c> (<c>Key</c> and <c>Value</c>), and
    /// <c>Complex</c> and <c>Complex&lt;T&gt;</c> (<c>Real</c> and <c>Imaginary</c>).
    /// </summary>
    private static bool TryGetKeyValuePairTypes(KnownTypes knownTypes, ITypeSymbol type, out ITypeSymbol keyType, out ITypeSymbol valueType)
        => TryGetPairShape(knownTypes, type, out keyType, out valueType, out _, out _);

    private static bool TryGetPairShape(KnownTypes knownTypes, ITypeSymbol type, out ITypeSymbol firstType, out ITypeSymbol secondType, out string firstName, out string secondName)
    {
        if (type is INamedTypeSymbol named)
        {
            if (named is { IsGenericType: true, TypeArguments.Length: 2 } &&
                KnownTypes.IsType(named.ConstructedFrom, knownTypes.KeyValuePairOfTKeyTValue))
            {
                firstType = named.TypeArguments[0];
                secondType = named.TypeArguments[1];
                firstName = "Key";
                secondName = "Value";
                return true;
            }

            ITypeSymbol? partType = null;
            if (KnownTypes.IsType(named, knownTypes.Complex))
            {
                partType = named.GetMembers("Real").OfType<IPropertySymbol>().FirstOrDefault()?.Type;
            }
            else if (named is { IsGenericType: true, TypeArguments.Length: 1 } &&
                KnownTypes.IsType(named.ConstructedFrom, knownTypes.ComplexOfT) &&
                IsComplexPartType(knownTypes, named.TypeArguments[0]))
            {
                partType = named.TypeArguments[0];
            }

            if (partType is not null)
            {
                firstType = partType;
                secondType = partType;
                firstName = "Real";
                secondName = "Imaginary";
                return true;
            }
        }

        firstType = null!;
        secondType = null!;
        firstName = null!;
        secondName = null!;
        return false;
    }

    // The parts of a Complex<T> that have a built-in converter, like the reflection-based serializer. Other parts, such as
    // NFloat, have no YAML representation, so the type is handled like any other struct.
    private static bool IsComplexPartType(KnownTypes knownTypes, ITypeSymbol type)
    {
        return type.SpecialType is SpecialType.System_Single or SpecialType.System_Double ||
            KnownTypes.IsType(type, knownTypes.Half) ||
            GetIeee754TypeName(knownTypes, type) is not null;
    }

    private static bool IsSupportedDictionaryKeyType(KnownTypes knownTypes, ITypeSymbol type)
    {
        // An object key is read by the untyped converter and written like the reflection-based serializer writes it.
        if (type.SpecialType is SpecialType.System_String or SpecialType.System_Object)
        {
            return true;
        }

        if (type is INamedTypeSymbol enumType && enumType.TypeKind == TypeKind.Enum)
        {
            return true;
        }

        return IsKnownScalar(knownTypes, type);
    }

    private static bool TryGetCSharpUnionCases(KnownTypes knownTypes, INamedTypeSymbol type, out ImmutableArray<CSharpUnionCaseModel> cases, SourceGenerationOptionsModel? sourceGenerationOptions = null)
    {
        cases = ImmutableArray<CSharpUnionCaseModel>.Empty;

        if (!TryGetCSharpUnionCaseParameters(type, out var parameters))
        {
            return false;
        }

        var numberHandling = GetCSharpUnionNumberHandling(knownTypes, type);
        var visitedUnions = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default) { type };
        var builder = ImmutableArray.CreateBuilder<CSharpUnionCaseModel>(parameters.Count);
        foreach (var parameter in parameters)
        {
            var caseType = parameter.Type;
            var runtimeType = GetCSharpUnionRuntimeType(caseType);
            var exactKinds = CSharpUnionCaseKind.None;
            var fallbackKinds = CSharpUnionCaseKind.None;
            var converterTypes = new List<ITypeSymbol>();

            // The number handling of this union is applied by the exact match of the case, so it is not passed here.
            AddCSharpUnionCaseKinds(knownTypes, runtimeType, numberHandling: null, visitedUnions, sourceGenerationOptions, ref exactKinds, ref fallbackKinds, converterTypes);
            builder.Add(new CSharpUnionCaseModel(
                caseType,
                runtimeType,
                exactKinds,
                fallbackKinds,
                converterTypes.ToImmutableArray(),
                IsCSharpUnionNullableCase(parameter),
                IsSupportedNumberHandlingType(knownTypes, caseType) ? numberHandling : null));
        }

        cases = builder.MoveToImmutable();
        return true;
    }

    private static bool TryGetCSharpUnionCaseParameters(INamedTypeSymbol type, out List<IParameterSymbol> parameters)
    {
        parameters = [];
        if (!IsCSharpUnionDeclaration(type))
        {
            return false;
        }

        var hasValueProperty = false;
        foreach (var property in type.GetMembers("Value").OfType<IPropertySymbol>())
        {
            if (!property.IsStatic &&
                property.Type.SpecialType == SpecialType.System_Object &&
                property.GetMethod is { DeclaredAccessibility: Accessibility.Public } &&
                property.SetMethod is null)
            {
                hasValueProperty = true;
                break;
            }
        }

        if (!hasValueProperty)
        {
            return false;
        }

        foreach (var constructor in type.InstanceConstructors)
        {
            // Only single-parameter constructors declare cases. Like the reflection-based converter, other constructors,
            // such as a user-declared 'U(int a, int b) : this(a + b)', are ignored rather than disqualifying the union.
            if (constructor.DeclaredAccessibility == Accessibility.Public && constructor.Parameters.Length == 1)
            {
                parameters.Add(constructor.Parameters[0]);
            }
        }

        return parameters.Count > 0;
    }

    private static int? GetCSharpUnionNumberHandling(KnownTypes knownTypes, INamedTypeSymbol type)
    {
        var numberHandling = TryGetNumberHandlingFromAttributes(knownTypes, type.GetAttributes());
        return numberHandling is 0 ? null : numberHandling;
    }

    // Mirrors YamlCSharpUnionConverter.AddCaseKinds: computes the YAML kinds a case reads. The exact kinds are the kinds
    // the case type is represented by. The fallback kinds are the other scalar kinds the case can still read, such as a
    // number for a string case; they are only considered when no case matches the kind exactly. A nested union matches
    // the kinds of its own cases. A case whose type is a union being computed, such as 'union U(bool, U?)', never
    // matches. The converter types are the types whose runtime custom converter lets the case read any kind.
    private static void AddCSharpUnionCaseKinds(
        KnownTypes knownTypes,
        ITypeSymbol runtimeType,
        int? numberHandling,
        HashSet<ITypeSymbol> visitedUnions,
        SourceGenerationOptionsModel? sourceGenerationOptions,
        ref CSharpUnionCaseKind exactKinds,
        ref CSharpUnionCaseKind fallbackKinds,
        List<ITypeSymbol> converterTypes)
    {
        if (visitedUnions.Contains(runtimeType))
        {
            return;
        }

        if (!converterTypes.Contains(runtimeType, SymbolEqualityComparer.Default))
        {
            converterTypes.Add(runtimeType);
        }

        // A type-level converter, or a converter declared on the generation options, can represent the type by any kind.
        if (HasYamlConverterAttribute(knownTypes, runtimeType) ||
            (sourceGenerationOptions is not null && TryGetStaticOptionsConverterType(knownTypes, sourceGenerationOptions, runtimeType, out _)))
        {
            fallbackKinds |= CSharpUnionCaseKind.All;
        }

        // The number handling declared on a nested union lets its numeric cases read some string scalars, such as "42".
        if (numberHandling is { } nestedNumberHandling && CanCSharpUnionNumberHandlingReadStringScalars(knownTypes, runtimeType, nestedNumberHandling))
        {
            fallbackKinds |= CSharpUnionCaseKind.String;
        }

        if (runtimeType is INamedTypeSymbol namedType && TryGetCSharpUnionCaseParameters(namedType, out var parameters))
        {
            var unionNumberHandling = GetCSharpUnionNumberHandling(knownTypes, namedType);
            visitedUnions.Add(runtimeType);
            foreach (var parameter in parameters)
            {
                var caseNumberHandling = IsSupportedNumberHandlingType(knownTypes, parameter.Type) ? unionNumberHandling : null;
                AddCSharpUnionCaseKinds(knownTypes, GetCSharpUnionRuntimeType(parameter.Type), caseNumberHandling, visitedUnions, sourceGenerationOptions, ref exactKinds, ref fallbackKinds, converterTypes);
            }

            visitedUnions.Remove(runtimeType);
            return;
        }

        exactKinds |= GetCSharpUnionCaseKind(knownTypes, runtimeType);
        fallbackKinds |= GetCSharpUnionCaseFallbackKinds(runtimeType);
    }

    // SyntaxKind.UnionDeclaration was introduced in Roslyn 5.6. The generator compiles against an older
    // Roslyn, so the value is used directly instead of naming the enum member. The generator still
    // detects unions when it runs inside a compiler that supports them.
    private const int UnionDeclarationRawKind = 9082;

    private static bool IsCSharpUnionDeclaration(INamedTypeSymbol type)
    {
        // Like the reflection-based converter, a type marked with [Union] is a union even when it is not a union
        // declaration: a hand-written union type, or a union declared in a referenced assembly, which has no syntax.
        // The attribute is matched by name, as the compiler does: an assembly can declare its own copy.
        foreach (var attribute in type.GetAttributes())
        {
            if (KnownTypes.HasFullName(attribute.AttributeClass, "System.Runtime.CompilerServices", "UnionAttribute"))
            {
                return true;
            }
        }

        foreach (var syntaxReference in type.DeclaringSyntaxReferences)
        {
            if (syntaxReference.GetSyntax().IsKind((SyntaxKind)UnionDeclarationRawKind))
            {
                return true;
            }
        }

        return false;
    }

    private static ITypeSymbol GetCSharpUnionRuntimeType(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol nullableType && nullableType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return nullableType.TypeArguments[0];
        }

        return type;
    }

    private static bool IsCSharpUnionNullableCase(IParameterSymbol parameter)
    {
        if (parameter.Type is INamedTypeSymbol nullableType && nullableType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return true;
        }

        if (parameter.Type.IsValueType)
        {
            return false;
        }

        return parameter.NullableAnnotation != NullableAnnotation.NotAnnotated;
    }

    private static CSharpUnionCaseKind GetCSharpUnionCaseKind(KnownTypes knownTypes, ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_Object)
        {
            return CSharpUnionCaseKind.All;
        }

        if (IsYamlNodeType(knownTypes, type))
        {
            return GetCSharpUnionYamlNodeKind(knownTypes, type);
        }

        if (type.SpecialType == SpecialType.System_Boolean)
        {
            return CSharpUnionCaseKind.Boolean;
        }

        if (IsCSharpUnionNumericCase(knownTypes, type))
        {
            return CSharpUnionCaseKind.Number;
        }

        if (type.SpecialType == SpecialType.System_String ||
            type.SpecialType == SpecialType.System_Char ||
            type is INamedTypeSymbol { TypeKind: TypeKind.Enum } ||
            IsCSharpUnionStringLikeSystemType(knownTypes, type))
        {
            return CSharpUnionCaseKind.String;
        }

        if (TryGetDictionaryTypes(knownTypes, type, out _, out _, out _))
        {
            return CSharpUnionCaseKind.Mapping;
        }

        if (TryGetArrayElementType(type, out _) ||
            TryGetSequenceElementType(knownTypes, type, out _, out _))
        {
            return CSharpUnionCaseKind.Sequence;
        }

        return CSharpUnionCaseKind.Mapping;
    }

    // Mirrors YamlCSharpUnionConverter.GetYamlNodeKind: a YAML model case reads the nodes of its own shape; the base node
    // types read any node.
    private static CSharpUnionCaseKind GetCSharpUnionYamlNodeKind(KnownTypes knownTypes, ITypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (KnownTypes.IsType(current, knownTypes.YamlSequence))
            {
                return CSharpUnionCaseKind.Sequence;
            }

            if (KnownTypes.IsType(current, knownTypes.YamlMapping))
            {
                return CSharpUnionCaseKind.Mapping;
            }

            if (KnownTypes.IsType(current, knownTypes.YamlValue))
            {
                return CSharpUnionCaseKind.Scalar;
            }

            if (KnownTypes.IsType(current, knownTypes.YamlContainer))
            {
                return CSharpUnionCaseKind.Sequence | CSharpUnionCaseKind.Mapping;
            }
        }

        return CSharpUnionCaseKind.All;
    }

    // Mirrors YamlCSharpUnionConverter.GetFallbackKinds: a string reads the text of any scalar, and a char or an enum reads
    // the text or the value of a number.
    private static CSharpUnionCaseKind GetCSharpUnionCaseFallbackKinds(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_String)
        {
            return CSharpUnionCaseKind.Boolean | CSharpUnionCaseKind.Number;
        }

        if (type.SpecialType == SpecialType.System_Char || type is INamedTypeSymbol { TypeKind: TypeKind.Enum })
        {
            return CSharpUnionCaseKind.Number;
        }

        return CSharpUnionCaseKind.None;
    }

    /// <summary>
    /// Gets the name of the IEEE 754 floating-point type introduced in .NET 11 (<c>System.Numerics.BFloat16</c>,
    /// <c>Decimal32</c>, <c>Decimal64</c>, or <c>Decimal128</c>), or <see langword="null"/> when the type is not one of them.
    /// </summary>
    private static string? GetIeee754TypeName(KnownTypes knownTypes, ITypeSymbol type)
        => KnownTypes.IsType(type, knownTypes.BFloat16) ||
           KnownTypes.IsType(type, knownTypes.Decimal32) ||
           KnownTypes.IsType(type, knownTypes.Decimal64) ||
           KnownTypes.IsType(type, knownTypes.Decimal128)
            ? type.Name
            : null;

    private static bool IsCSharpUnionNumericCase(KnownTypes knownTypes, ITypeSymbol type)
    {
        if (type.SpecialType is SpecialType.System_Byte
            or SpecialType.System_SByte
            or SpecialType.System_Int16
            or SpecialType.System_UInt16
            or SpecialType.System_Int32
            or SpecialType.System_UInt32
            or SpecialType.System_Int64
            or SpecialType.System_UInt64
            or SpecialType.System_IntPtr
            or SpecialType.System_UIntPtr
            or SpecialType.System_Single
            or SpecialType.System_Double
            or SpecialType.System_Decimal)
        {
            return true;
        }

        if (GetIeee754TypeName(knownTypes, type) is not null || IsBigIntegerType(knownTypes, type))
        {
            return true;
        }

        return KnownTypes.IsType(type, knownTypes.Half) ||
               KnownTypes.IsType(type, knownTypes.Int128) ||
               KnownTypes.IsType(type, knownTypes.UInt128);
    }

    private static bool IsCSharpUnionStringLikeSystemType(KnownTypes knownTypes, ITypeSymbol type)
        => IsUriType(knownTypes, type) ||
           IsCultureInfoType(knownTypes, type) ||
           IsVersionType(knownTypes, type) ||
           IsRuneType(knownTypes, type) ||
           type.SpecialType == SpecialType.System_DateTime ||
           KnownTypes.IsType(type, knownTypes.DateTimeOffset) ||
           KnownTypes.IsType(type, knownTypes.Guid) ||
           KnownTypes.IsType(type, knownTypes.TimeSpan) ||
           KnownTypes.IsType(type, knownTypes.DateOnly) ||
           KnownTypes.IsType(type, knownTypes.TimeOnly);

    private static ImmutableArray<CSharpUnionCaseModel> CollapseCSharpUnionNullableOverloads(ImmutableArray<CSharpUnionCaseModel> cases)
    {
        var builder = ImmutableArray.CreateBuilder<CSharpUnionCaseModel>(cases.Length);
        foreach (var unionCase in cases)
        {
            var replaced = false;
            for (var i = 0; i < builder.Count; i++)
            {
                if (!SymbolEqualityComparer.Default.Equals(builder[i].RuntimeType, unionCase.RuntimeType))
                {
                    continue;
                }

                // 'union Foo(int, int?)' declares two cases for the same underlying type. They are indistinguishable
                // when reading a non-null value, so keep the non-nullable overload as the canonical one. The nullable
                // overload is still used when reading a null scalar.
                if (builder[i].Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T })
                {
                    builder[i] = unionCase;
                }

                replaced = true;
                break;
            }

            if (!replaced)
            {
                builder.Add(unionCase);
            }
        }

        return builder.ToImmutable();
    }

    // Mirrors YamlCSharpUnionConverter.SortCasesForWriting: every case comes before the cases its type derives from, so
    // the first 'is' check matching a value selects the most specific case. A comparison sort cannot do this because
    // unrelated types compare as equal, which is not a consistent ordering. Unrelated cases keep their declaration order.
    private static ImmutableArray<CSharpUnionCaseModel> SortCSharpUnionCasesForWriting(ImmutableArray<CSharpUnionCaseModel> cases)
    {
        var remaining = new List<CSharpUnionCaseModel>(cases);
        var builder = ImmutableArray.CreateBuilder<CSharpUnionCaseModel>(cases.Length);
        while (remaining.Count > 0)
        {
            var index = 0;
            for (var i = 0; i < remaining.Count; i++)
            {
                if (!HasMoreSpecificCSharpUnionCase(remaining, remaining[i]))
                {
                    index = i;
                    break;
                }
            }

            builder.Add(remaining[index]);
            remaining.RemoveAt(index);
        }

        return builder.MoveToImmutable();

        static bool HasMoreSpecificCSharpUnionCase(List<CSharpUnionCaseModel> cases, CSharpUnionCaseModel unionCase)
        {
            foreach (var other in cases)
            {
                if (!SymbolEqualityComparer.Default.Equals(other.RuntimeType, unionCase.RuntimeType) &&
                    IsCSharpUnionCaseTypeAssignableTo(other.RuntimeType, unionCase.RuntimeType))
                {
                    return true;
                }
            }

            return false;
        }
    }

    // Mirrors Type.IsAssignableFrom for the runtime types of union cases, including the variance of generic interfaces and
    // array covariance, such as 'string[]' or 'IEnumerable<string>' converting to 'IEnumerable<object>'.
    private static bool IsCSharpUnionCaseTypeAssignableTo(ITypeSymbol type, ITypeSymbol baseType)
    {
        // Every type, including interfaces and arrays, converts to object.
        if (baseType.SpecialType == SpecialType.System_Object || SymbolEqualityComparer.Default.Equals(type, baseType))
        {
            return true;
        }

        if (type is IArrayTypeSymbol arrayType &&
            baseType is IArrayTypeSymbol baseArrayType &&
            arrayType.Rank == baseArrayType.Rank &&
            arrayType.ElementType.IsReferenceType &&
            baseArrayType.ElementType.IsReferenceType &&
            IsCSharpUnionCaseTypeAssignableTo(arrayType.ElementType, baseArrayType.ElementType))
        {
            return true;
        }

        if (IsCSharpUnionCaseVariantConvertible(type, baseType))
        {
            return true;
        }

        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }
        }

        foreach (var implementedInterface in type.AllInterfaces)
        {
            if (IsCSharpUnionCaseVariantConvertible(implementedInterface, baseType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsCSharpUnionCaseVariantConvertible(ITypeSymbol type, ITypeSymbol baseType)
    {
        if (SymbolEqualityComparer.Default.Equals(type, baseType))
        {
            return true;
        }

        if (type is not INamedTypeSymbol { IsGenericType: true, TypeKind: TypeKind.Interface or TypeKind.Delegate } namedType ||
            baseType is not INamedTypeSymbol { IsGenericType: true } namedBaseType ||
            !SymbolEqualityComparer.Default.Equals(namedType.OriginalDefinition, namedBaseType.OriginalDefinition))
        {
            return false;
        }

        var typeParameters = namedType.OriginalDefinition.TypeParameters;
        for (var i = 0; i < typeParameters.Length; i++)
        {
            var argument = namedType.TypeArguments[i];
            var baseArgument = namedBaseType.TypeArguments[i];
            if (SymbolEqualityComparer.Default.Equals(argument, baseArgument))
            {
                continue;
            }

            // Variance only applies to reference type arguments.
            var isConvertible = argument.IsReferenceType && baseArgument.IsReferenceType && typeParameters[i].Variance switch
            {
                VarianceKind.Out => IsCSharpUnionCaseTypeAssignableTo(argument, baseArgument),
                VarianceKind.In => IsCSharpUnionCaseTypeAssignableTo(baseArgument, argument),
                _ => false,
            };

            if (!isConvertible)
            {
                return false;
            }
        }

        return true;
    }

    private static CSharpUnionCaseModel? GetFirstNullableCSharpUnionCase(ImmutableArray<CSharpUnionCaseModel> cases)
    {
        for (var i = 0; i < cases.Length; i++)
        {
            var unionCase = cases[i];
            if (unionCase.AcceptsNull)
            {
                return unionCase;
            }
        }

        return null;
    }

    // Whether the number handling declared on the union lets a numeric case read some string scalars, such as "42".
    // Whether a given scalar is readable is only known at runtime.
    private static bool CanCSharpUnionNumberHandlingReadStringScalars(KnownTypes knownTypes, ITypeSymbol type, int numberHandling)
    {
        const int AllowReadingFromString = 1;
        const int AllowNamedFloatingPointLiterals = 4;

        return (numberHandling & AllowReadingFromString) != 0 ||
               ((numberHandling & AllowNamedFloatingPointLiterals) != 0 && IsNamedFloatType(knownTypes, type));
    }

    // Mirrors YamlNumberHandlingConverter.CanReadStringScalar, which is internal to the runtime library.
    private static string? GetCSharpUnionCaseStringScalarCondition(KnownTypes knownTypes, CSharpUnionCaseModel unionCase)
    {
        const int AllowReadingFromString = 1;
        const int AllowNamedFloatingPointLiterals = 4;

        if (unionCase.NumberHandling is not { } numberHandling)
        {
            return null;
        }

        string? condition = null;
        if ((numberHandling & AllowNamedFloatingPointLiterals) != 0 &&
            IsNamedFloatType(knownTypes, unionCase.RuntimeType))
        {
            condition = "reader.ScalarValue is \"NaN\" or \"Infinity\" or \"+Infinity\" or \"-Infinity\"";
        }

        if ((numberHandling & AllowReadingFromString) != 0)
        {
            const string ParseCondition = "global::Meziantou.Framework.Yaml.Serialization.YamlScalar.IsNumberOrNumberInString(reader)";
            condition = condition is null ? ParseCondition : condition + " || " + ParseCondition;
        }

        return condition;
    }

    private static string GetCSharpUnionKindDescription(CSharpUnionCaseKind kind)
        => kind switch
        {
            CSharpUnionCaseKind.Boolean => "boolean",
            CSharpUnionCaseKind.Number => "number",
            CSharpUnionCaseKind.String => "scalar string",
            CSharpUnionCaseKind.Sequence => "sequence",
            _ => "mapping",
        };

    private static bool IsUriType(KnownTypes knownTypes, ITypeSymbol type)
        => KnownTypes.IsType(type, knownTypes.Uri);

    private static bool IsCultureInfoType(KnownTypes knownTypes, ITypeSymbol type)
        => KnownTypes.IsType(type, knownTypes.CultureInfo);

    private static bool IsVersionType(KnownTypes knownTypes, ITypeSymbol type)
        => KnownTypes.IsType(type, knownTypes.Version);

    private static bool IsBigIntegerType(KnownTypes knownTypes, ITypeSymbol type)
        => KnownTypes.IsType(type, knownTypes.BigInteger);

    private static bool IsRuneType(KnownTypes knownTypes, ITypeSymbol type)
        => KnownTypes.IsType(type, knownTypes.Rune);

    private static bool IsKnownScalar(KnownTypes knownTypes, ITypeSymbol type)
    {
        if (type.SpecialType is SpecialType.System_String
            or SpecialType.System_Boolean
            or SpecialType.System_Byte
            or SpecialType.System_SByte
            or SpecialType.System_Int16
            or SpecialType.System_UInt16
            or SpecialType.System_Int32
            or SpecialType.System_UInt32
            or SpecialType.System_Int64
            or SpecialType.System_UInt64
            or SpecialType.System_IntPtr
            or SpecialType.System_UIntPtr
            or SpecialType.System_Single
            or SpecialType.System_Double
            or SpecialType.System_Decimal
            or SpecialType.System_Char
            or SpecialType.System_DateTime)
        {
            return true;
        }

        if (type is INamedTypeSymbol nullableType && nullableType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return IsKnownScalar(knownTypes, nullableType.TypeArguments[0]);
        }

        if (type is INamedTypeSymbol named && named.TypeKind == TypeKind.Enum)
        {
            return true;
        }

        // Common non-primitive scalars supported out of the box (mirrors STJ built-ins), and the System.Numerics scalars
        return knownTypes.IsKnownScalarType(type);
    }

    private static bool ImplementsAnyYamlLifecycleCallback(KnownTypes knownTypes, INamedTypeSymbol type)
    {
        foreach (var iface in type.AllInterfaces)
        {
            if (KnownTypes.IsType(iface, knownTypes.IYamlOnDeserializing) ||
                KnownTypes.IsType(iface, knownTypes.IYamlOnDeserialized) ||
                KnownTypes.IsType(iface, knownTypes.IYamlOnSerializing) ||
                KnownTypes.IsType(iface, knownTypes.IYamlOnSerialized))
            {
                return true;
            }
        }

        return false;
    }

    /// <param name="notSupportedMessageExpression">
    /// A C# expression of the message the reflection-based converter reports, formatting the types the same way.
    /// </param>
    private static bool TrySelectDeserializationConstructor(KnownTypes knownTypes, INamedTypeSymbol type, out IMethodSymbol? selectedConstructor, out string? notSupportedMessageExpression)
    {
        selectedConstructor = null;
        notSupportedMessageExpression = null;
        var typeExpression = "typeof(" + type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ")";
        const string ConstructorAttributeExpression = "typeof(global::Meziantou.Framework.Yaml.Serialization.YamlConstructorAttribute)";

        IMethodSymbol? attributed = null;
        foreach (var ctor in type.InstanceConstructors)
        {
            if (HasAttribute(knownTypes, ctor, knownTypes.YamlConstructorAttribute))
            {
                if (attributed is not null)
                {
                    notSupportedMessageExpression = "\"Type '\" + " + typeExpression + " + \"' defines multiple constructors annotated with '\" + " + ConstructorAttributeExpression + " + \"'.\"";
                    return false;
                }

                attributed = ctor;
            }
        }

        // A value type can always be created without calling a constructor, so it only uses the one it opts into.
        if (attributed is not null || type.IsValueType)
        {
            selectedConstructor = attributed;
            return true;
        }

        foreach (var ctor in type.InstanceConstructors)
        {
            if (ctor.DeclaredAccessibility == Accessibility.Public && ctor.Parameters.Length == 0)
            {
                selectedConstructor = ctor;
                return true;
            }
        }

        var publicCtors = type.InstanceConstructors.Where(static ctor => ctor.DeclaredAccessibility == Accessibility.Public).ToArray();
        if (publicCtors.Length == 1)
        {
            selectedConstructor = publicCtors[0];
            return true;
        }

        if (publicCtors.Length == 0)
        {
            notSupportedMessageExpression = "\"Type '\" + " + typeExpression + " + \"' does not have a public constructor. Use '\" + " + ConstructorAttributeExpression + " + \"' to opt into a non-public constructor.\"";
            return false;
        }

        notSupportedMessageExpression = "\"Type '\" + " + typeExpression + " + \"' defines multiple public constructors. Use '\" + " + ConstructorAttributeExpression + " + \"' to select the constructor to use for deserialization.\"";
        return false;
    }

    private static string GetOptionalParameterDefaultValueExpression(IParameterSymbol parameter)
    {
        if (!parameter.HasExplicitDefaultValue)
        {
            throw new InvalidOperationException("Parameter does not define an explicit default value.");
        }

        var value = parameter.ExplicitDefaultValue;
        if (value is null)
        {
            return "default";
        }

        if (value is string str)
        {
            return ToLiteral(str);
        }

        if (value is bool boolean)
        {
            return boolean ? "true" : "false";
        }

        if (value is char ch)
        {
            return SymbolDisplay.FormatLiteral(ch, quote: true);
        }

        if (value is DateTime dateTime)
        {
            return $"new global::System.DateTime({dateTime.Ticks.ToString(CultureInfo.InvariantCulture)}L)";
        }

        var enumType = parameter.Type switch
        {
            INamedTypeSymbol { TypeKind: TypeKind.Enum } type => type,
            INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [INamedTypeSymbol { TypeKind: TypeKind.Enum } underlyingType] } => underlyingType,
            _ => null,
        };
        if (enumType is not null)
        {
            // The value is parenthesized: a cast of a negative literal is otherwise parsed as a subtraction.
            var enumTypeName = enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            return $"({enumTypeName})({GetNumericLiteral(value)})";
        }

        return GetNumericLiteral(value);
    }

    private static string GetNumericLiteral(object value)
    {
        // A literal needs the suffix of its type: a decimal or a float default value written without one is a double
        // literal, which does not convert implicitly. A parameter of type 'object' keeps the type of the literal.
        return value switch
        {
            sbyte number => $"(sbyte)({number.ToString(CultureInfo.InvariantCulture)})",
            byte number => "(byte)" + number.ToString(CultureInfo.InvariantCulture),
            short number => $"(short)({number.ToString(CultureInfo.InvariantCulture)})",
            ushort number => "(ushort)" + number.ToString(CultureInfo.InvariantCulture),
            uint number => number.ToString(CultureInfo.InvariantCulture) + "U",
            long number => number.ToString(CultureInfo.InvariantCulture) + "L",
            ulong number => number.ToString(CultureInfo.InvariantCulture) + "UL",
            decimal number => number.ToString(CultureInfo.InvariantCulture) + "m",
            float number when float.IsNaN(number) => "float.NaN",
            float number when float.IsPositiveInfinity(number) => "float.PositiveInfinity",
            float number when float.IsNegativeInfinity(number) => "float.NegativeInfinity",
            float number => number.ToString("R", CultureInfo.InvariantCulture) + "f",
            double number when double.IsNaN(number) => "double.NaN",
            double number when double.IsPositiveInfinity(number) => "double.PositiveInfinity",
            double number when double.IsNegativeInfinity(number) => "double.NegativeInfinity",
            double number => number.ToString("R", CultureInfo.InvariantCulture) + "d",
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "default",
        };
    }

    private static bool IsValueTuple(INamedTypeSymbol? type)
        => type is { Name: "ValueTuple", IsGenericType: true, ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } };

    private static MemberModel CreateMemberModel(KnownTypes knownTypes, ISymbol member, INamedTypeSymbol declaringType, YamlNamingPolicy? propertyNamingPolicy, UnsafeAccessorRegistry accessors)
    {
        var serializedName = GetSerializedMemberName(knownTypes, member, declaringType, propertyNamingPolicy);
        var nameForRead = ToLiteral(serializedName);
        var nameForWrite = nameForRead;
        var type = GetMemberType(member) ?? throw new InvalidOperationException("Member type could not be determined.");
        var (accessExpression, assign) = CreateMemberAccessExpressions(member, accessors);
        var memberIgnoreCondition = TryGetIgnoreCondition(knownTypes, member, out var rawCondition) ? rawCondition : GetDeclaredIgnoreCondition(knownTypes, declaringType);
        var converterTypeName = GetYamlConverterAttributeTypeName(knownTypes, member, type);
        var objectCreationHandling = GetObjectCreationHandling(knownTypes, member);
        var (blockSequenceMappingStyle, blockSequenceSequenceStyle) = GetBlockSequenceItemStyles(knownTypes, member);
        var stringStyle = GetStringStyle(knownTypes, member);
        var isRequiredKeyword = member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true } && !DeserializationConstructorSetsRequiredMembers(knownTypes, declaringType);
        var isRequired = isRequiredKeyword || HasAttribute(knownTypes, member, knownTypes.YamlRequiredAttribute);
        var isIgnoredOnRead = memberIgnoreCondition == IgnoreWhenReading;
        var hasIncludeAttribute = HasAttribute(knownTypes, member, knownTypes.YamlIncludeAttribute);
        // The elements of a tuple are fields that are always serialized: without them, its content would be lost
        var requiresIncludeFields = member is IFieldSymbol { DeclaredAccessibility: Accessibility.Public } && !IsValueTuple(member.ContainingType) && !hasIncludeAttribute;
        var isReadOnlyProperty = member is IPropertySymbol && !IsWritableMember(knownTypes, member);
        var isReadOnlyField = member is IFieldSymbol { IsReadOnly: true };
        var (disallowNullOnSerialize, disallowNullOnDeserialize) = GetMemberNullability(member);
        var numberHandling = converterTypeName is null ? GetNumberHandlingValue(knownTypes, member, type, declaringType) : null;
        var enumCustomNames = converterTypeName is null ? GetEnumCustomNames(knownTypes, type) : null;
        return new MemberModel(member, type, nameForRead, nameForWrite, accessExpression, assign, memberIgnoreCondition, converterTypeName, objectCreationHandling, blockSequenceMappingStyle, blockSequenceSequenceStyle, stringStyle, isRequired, isIgnoredOnRead, requiresIncludeFields, disallowNullOnSerialize, disallowNullOnDeserialize, isReadOnlyProperty, isReadOnlyField, numberHandling, enumCustomNames)
        {
            SerializedName = serializedName,
            Order = GetMemberOrder(knownTypes, member),
        };
    }

    /// <summary>
    /// Builds the read and write expressions for a member, falling back to <c>[UnsafeAccessor]</c> stubs when the
    /// member cannot be referenced directly from the generated context.
    /// </summary>
    private static (Func<string, string> Access, Func<string, string> Assign) CreateMemberAccessExpressions(ISymbol member, UnsafeAccessorRegistry accessors)
    {
        if (member is IPropertySymbol property)
        {
            Func<string, string> access = property.GetMethod is { } getMethod && !accessors.IsAccessible(getMethod)
                ? receiver => accessors.GetPropertyReadExpression(property, getMethod, receiver)
                : receiver => receiver + "." + EscapeIdentifier(property.Name);

            // An init-only setter can only be called from an object initializer, which must set the member even when the
            // YAML does not contain it. The instance is created first and its members are assigned afterwards, like the
            // reflection-based contract does, so a member that is not read keeps the value the constructor gave it, and a
            // populated member, an anchor, and IYamlOnDeserializing all observe the instance being read.
            if (property.SetMethod is { } setMethod &&
                (!accessors.IsAccessible(setMethod) || IsInitOnlyProperty(property)))
            {
                return (access, rhs => accessors.GetPropertyWriteExpression(property, setMethod, "instance", rhs));
            }

            return (access, rhs => "instance." + EscapeIdentifier(property.Name) + " = " + rhs);
        }

        if (member is IFieldSymbol field && !accessors.IsAccessible(field))
        {
            return (receiver => accessors.GetFieldExpression(field, receiver), rhs => accessors.GetFieldExpression(field, "instance") + " = " + rhs);
        }

        return (receiver => receiver + "." + EscapeIdentifier(member.Name), rhs => "instance." + EscapeIdentifier(member.Name) + " = " + rhs);
    }

    /// <summary>
    /// Indicates <paramref name="type"/> declares or inherits a <c>required</c> member that an object creation expression
    /// using <paramref name="constructor"/> must set, because the constructor is not annotated with <c>SetsRequiredMembers</c>.
    /// </summary>
    internal static bool HasRequiredMembersNotSetByConstructor(INamedTypeSymbol type, IMethodSymbol constructor)
    {
        if (SetsRequiredMembers(constructor))
        {
            return false;
        }

        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.GetMembers().Any(static member => member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true }))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Indicates the deserialization constructor of <paramref name="type"/> declares that it sets the <c>required</c>
    /// members, which the YAML then does not have to provide.
    /// </summary>
    private static bool DeserializationConstructorSetsRequiredMembers(KnownTypes knownTypes, INamedTypeSymbol type)
    {
        if (type.IsAbstract || !TrySelectDeserializationConstructor(knownTypes, type, out var constructor, out _))
        {
            return false;
        }

        // A value type is created with its parameterless constructor when it declares one
        constructor ??= type.InstanceConstructors.FirstOrDefault(static candidate => candidate is { DeclaredAccessibility: Accessibility.Public, Parameters.Length: 0 });
        return constructor is not null && SetsRequiredMembers(constructor);
    }

    // The attribute is matched by name, as the compiler does: an assembly can declare its own copy
    private static bool SetsRequiredMembers(IMethodSymbol constructor)
        => constructor.GetAttributes().Any(static attribute => KnownTypes.HasFullName(attribute.AttributeClass, "System.Diagnostics.CodeAnalysis", "SetsRequiredMembersAttribute"));

    /// <summary>
    /// Gets the deserialization constructor of <paramref name="type"/> when the generated context cannot invoke it directly.
    /// </summary>
    private static IMethodSymbol? GetInaccessibleDeserializationConstructor(KnownTypes knownTypes, INamedTypeSymbol type, UnsafeAccessorRegistry accessors)
    {
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct) || type.IsAbstract)
        {
            return null;
        }

        if (!TrySelectDeserializationConstructor(knownTypes, type, out var constructor, out _) || constructor is null)
        {
            return null;
        }

        // An object creation expression must set all the required members, but the constructor can already set some of them, and
        // some may not be read. The accessor has no such restriction: the members that are read are assigned afterwards.
        if (constructor.Parameters.Length > 0 && HasRequiredMembersNotSetByConstructor(type, constructor))
        {
            return constructor;
        }

        return accessors.IsAccessible(constructor) ? null : constructor;
    }

    private static string GetSerializedMemberName(KnownTypes knownTypes, ISymbol member, INamedTypeSymbol declaringType, YamlNamingPolicy? propertyNamingPolicy)
    {
        foreach (var attribute in GetMemberAttributes(knownTypes, member))
        {
            if (attribute.AttributeClass is null)
            {
                continue;
            }

            if (KnownTypes.IsAttribute(attribute, knownTypes.YamlPropertyNameAttribute))
            {
                if (attribute.ConstructorArguments.Length == 1 && attribute.ConstructorArguments[0].Value is string yamlName)
                {
                    return yamlName;
                }
            }
        }

        var declaredPolicy = TryGetDeclaredNamingPolicy(knownTypes, GetMemberAttributes(knownTypes, member)) ?? GetDeclaredNamingPolicy(knownTypes, declaringType);
        var name = declaredPolicy is not null
            ? ApplyNamingPolicy(member.Name, YamlNamingPolicy.GetPolicy(declaredPolicy.Value))
            : ApplyNamingPolicy(member.Name, propertyNamingPolicy);
        return name;
    }

    private static int GetMemberOrder(KnownTypes knownTypes, ISymbol member)
    {
        foreach (var attribute in GetMemberAttributes(knownTypes, member))
        {
            if (KnownTypes.IsAttribute(attribute, knownTypes.YamlPropertyOrderAttribute) &&
                attribute.ConstructorArguments.Length == 1 &&
                attribute.ConstructorArguments[0].Value is int order)
            {
                return order;
            }
        }

        return 0;
    }

    private static string ApplyNamingPolicy(string name, YamlNamingPolicy? policy)
    {
        return policy?.ConvertName(name) ?? name;
    }

    private static YamlKnownNamingPolicy? GetDeclaredNamingPolicy(KnownTypes knownTypes, INamedTypeSymbol? type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            var policy = TryGetDeclaredNamingPolicy(knownTypes, current.GetAttributes());
            if (policy is not null)
            {
                return policy;
            }
        }

        return null;
    }

    private static YamlKnownNamingPolicy? TryGetDeclaredNamingPolicy(KnownTypes knownTypes, IEnumerable<AttributeData> attributes)
    {
        foreach (var attribute in attributes)
        {
            if (attribute.AttributeClass is null)
            {
                continue;
            }

            if (!KnownTypes.IsAttribute(attribute, knownTypes.YamlNamingPolicyAttribute))
            {
                continue;
            }

            if (attribute.ConstructorArguments.Length == 1 && attribute.ConstructorArguments[0].Value is int value)
            {
                return (YamlKnownNamingPolicy)value;
            }
        }

        return null;
    }

    private static YamlNamingPolicy? ResolveNamingPolicy(string? policyName)
    {
        if (string.IsNullOrEmpty(policyName) || string.Equals(policyName, "Unspecified", StringComparison.Ordinal))
        {
            return null;
        }

        return policyName switch
        {
            "CamelCase" => YamlNamingPolicy.CamelCase,
            "SnakeCaseLower" => YamlNamingPolicy.SnakeCaseLower,
            "SnakeCaseUpper" => YamlNamingPolicy.SnakeCaseUpper,
            "KebabCaseLower" => YamlNamingPolicy.KebabCaseLower,
            "KebabCaseUpper" => YamlNamingPolicy.KebabCaseUpper,
            "PascalCase" => YamlNamingPolicy.PascalCase,
            _ => null,
        };
    }

    private static int? GetNumberHandlingValue(KnownTypes knownTypes, ISymbol member, ITypeSymbol memberType, INamedTypeSymbol declaringType)
    {
        if (!IsSupportedNumberHandlingType(knownTypes, memberType))
        {
            return null;
        }

        // A type-level attribute applies to every member of the serialized type, including the inherited ones, and is
        // inherited from the base types of the serialized type.
        var value = TryGetNumberHandlingFromAttributes(knownTypes, GetMemberAttributes(knownTypes, member));
        for (var current = declaringType; value is null && current is not null; current = current.BaseType)
        {
            value = TryGetNumberHandlingFromAttributes(knownTypes, current.GetAttributes());
        }

        if (value is null || value.Value == 0)
        {
            return null;
        }

        return value;
    }

    private static int? TryGetNumberHandlingFromAttributes(KnownTypes knownTypes, IEnumerable<AttributeData> attributes)
    {
        foreach (var attribute in attributes)
        {
            if (KnownTypes.IsAttribute(attribute, knownTypes.YamlNumberHandlingAttribute))
            {
                return GetNumberHandlingArgument(attribute);
            }
        }

        return null;
    }

    private static int? GetNumberHandlingArgument(AttributeData attribute)
    {
        if (attribute.ConstructorArguments.Length >= 1 && attribute.ConstructorArguments[0].Value is int value)
        {
            return value;
        }

        foreach (var pair in attribute.NamedArguments)
        {
            if (string.Equals(pair.Key, "Handling", StringComparison.Ordinal) && pair.Value.Value is int namedValue)
            {
                return namedValue;
            }
        }

        return null;
    }

    private static bool IsSupportedNumberHandlingType(KnownTypes knownTypes, ITypeSymbol type)
    {
        var underlying = type;
        if (type is INamedTypeSymbol named &&
            named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T &&
            named.TypeArguments.Length == 1)
        {
            underlying = named.TypeArguments[0];
        }

        switch (underlying.SpecialType)
        {
            case SpecialType.System_Byte:
            case SpecialType.System_SByte:
            case SpecialType.System_Int16:
            case SpecialType.System_UInt16:
            case SpecialType.System_Int32:
            case SpecialType.System_UInt32:
            case SpecialType.System_Int64:
            case SpecialType.System_UInt64:
            case SpecialType.System_Single:
            case SpecialType.System_Double:
            case SpecialType.System_Decimal:
            case SpecialType.System_IntPtr:
            case SpecialType.System_UIntPtr:
                return true;
            default:
                return GetIeee754TypeName(knownTypes, underlying) is not null || IsBigIntegerType(knownTypes, underlying) || KnownTypes.IsType(underlying, knownTypes.Half) || KnownTypes.IsType(underlying, knownTypes.Int128) || KnownTypes.IsType(underlying, knownTypes.UInt128);
        }
    }

    private static bool IsNamedFloatType(KnownTypes knownTypes, ITypeSymbol type)
        => type.SpecialType is SpecialType.System_Single or SpecialType.System_Double || GetIeee754TypeName(knownTypes, type) is not null || KnownTypes.IsType(type, knownTypes.Half);


    private static List<(string Member, string Scalar)>? GetEnumCustomNames(KnownTypes knownTypes, ITypeSymbol enumType)
    {
        if (enumType is not INamedTypeSymbol named || named.TypeKind != TypeKind.Enum)
        {
            return null;
        }

        var enumTypeName = named.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        List<(string Member, string Scalar)>? result = null;
        var memberByValue = new Dictionary<object, string>();
        foreach (var member in named.GetMembers())
        {
            if (member is not IFieldSymbol { IsStatic: true, HasConstantValue: true } field)
            {
                continue;
            }

            var name = GetEnumMemberCustomName(knownTypes, field);
            if (name is null)
            {
                continue;
            }

            result ??= new List<(string, string)>();

            // The members that have the same value are named as the first one
            if (!memberByValue.TryGetValue(field.ConstantValue, out var memberExpression))
            {
                memberExpression = UnsafeAccessorRegistry.IsObsoleteError(field)
                    ? "((" + enumTypeName + ")(" + GetNumericLiteral(field.ConstantValue) + "))"
                    : enumTypeName + "." + EscapeIdentifier(field.Name);
                memberByValue.Add(field.ConstantValue, memberExpression);
            }

            result.Add((memberExpression, name));
        }

        return result;
    }

    private static string? GetEnumMemberCustomName(KnownTypes knownTypes, IFieldSymbol field)
    {
        foreach (var attribute in field.GetAttributes())
        {
            if (KnownTypes.IsAttribute(attribute, knownTypes.YamlEnumMemberNameAttribute) &&
                attribute.ConstructorArguments.Length == 1 &&
                attribute.ConstructorArguments[0].Value is string yamlName)
            {
                return yamlName;
            }
        }

        return null;
    }

    /// <summary>Gets the name to write for each value: the last one when several members have the same value, as the reflection-based converter.</summary>
    private static IEnumerable<(string Member, string Scalar)> GetWrittenEnumNames(List<(string Member, string Scalar)> names)
        => names.GroupBy(static name => name.Member, StringComparer.Ordinal).Select(static group => group.Last());

    private static void EmitEnumWriteSwitch(StringBuilder builder, ITypeSymbol enumType, List<(string Member, string Scalar)> names, string valueExpression, string indent)
    {
        builder.Append(indent).Append("switch (").Append(valueExpression).AppendLine(")");
        builder.Append(indent).AppendLine("{");
        foreach (var (member, scalar) in GetWrittenEnumNames(names))
        {
            builder.Append(indent).Append("    case ").Append(member).Append(": writer.WriteString(").Append(ToLiteral(scalar)).AppendLine("); break;");
        }

        builder.Append(indent).Append("    default: writer.WriteScalar(").Append(GetFormatEnumExpression(enumType, names, valueExpression)).AppendLine("); break;");
        builder.Append(indent).AppendLine("}");
    }

    /// <summary>Gets the expression formatting an enum value that has no custom name: the members of a combination of flags can have one.</summary>
    private static string GetFormatEnumExpression(ITypeSymbol enumType, List<(string Member, string Scalar)> names, string valueExpression)
        => IsFlagsEnum(enumType)
            ? "global::Meziantou.Framework.Yaml.Serialization.YamlScalar.FormatEnumFlags(" + valueExpression + ", " + GetEnumNamesExpression(enumType, names) + ")"
            : "FormatYamlEnumName(" + valueExpression + ")";

    /// <summary>Gets the call that parses an enum value, up to its <c>out</c> argument.</summary>
    private static string GetTryParseEnumExpression(KnownTypes knownTypes, ITypeSymbol enumType)
    {
        var enumTypeName = enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        return IsFlagsEnum(enumType) && GetEnumCustomNames(knownTypes, enumType) is { } names
            ? "global::Meziantou.Framework.Yaml.Serialization.YamlScalar.TryParseEnumFlags<" + enumTypeName + ">(reader, " + GetEnumNamesExpression(enumType, names) + ", "
            : "global::Meziantou.Framework.Yaml.Serialization.YamlScalar.TryParseEnum<" + enumTypeName + ">(reader, ";
    }

    private static string GetEnumNamesExpression(ITypeSymbol enumType, List<(string Member, string Scalar)> names)
    {
        var pairTypeName = "global::System.Collections.Generic.KeyValuePair<" + enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + ", string>";
        return "new " + pairTypeName + "[] { " + string.Join(", ", names.Select(name => "new " + pairTypeName + "(" + name.Member + ", " + ToLiteral(name.Scalar) + ")")) + " }";
    }

    private static bool IsFlagsEnum(ITypeSymbol enumType)
        => enumType.GetAttributes().Any(static attribute => attribute.AttributeClass is { Name: "FlagsAttribute", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } });

    private static void EmitEnumReadChain(
        StringBuilder builder,
        List<(string Member, string Scalar)> names,
        string textExpression,
        string indent,
        Func<string, string> emitAssign,
        Action emitOnMatched,
        Action emitFallback)
    {
        var first = true;
        foreach (var (member, scalar) in names)
        {
            builder.Append(indent).Append(first ? "if (" : "else if (")
                .Append("global::System.String.Equals(").Append(textExpression).Append(", ").Append(ToLiteral(scalar)).AppendLine(", global::System.StringComparison.OrdinalIgnoreCase))");
            builder.Append(indent).AppendLine("{");
            builder.Append(indent).Append("    ").Append(emitAssign(member)).AppendLine(";");
            emitOnMatched();
            builder.Append(indent).AppendLine("}");
            first = false;
        }

        builder.Append(indent).AppendLine("else");
        builder.Append(indent).AppendLine("{");
        emitFallback();
        builder.Append(indent).AppendLine("}");
    }

    private static ITypeSymbol? GetYamlConverterAttributeType(KnownTypes knownTypes, ISymbol member)
    {
        foreach (var attribute in GetMemberAttributes(knownTypes, member))
        {
            if (attribute.AttributeClass is null)
            {
                continue;
            }

            if (!KnownTypes.IsAttribute(attribute, knownTypes.YamlConverterAttribute))
            {
                continue;
            }

            if (attribute.ConstructorArguments.Length != 1)
            {
                continue;
            }

            var argument = attribute.ConstructorArguments[0];
            if (argument.Kind != TypedConstantKind.Type || argument.Value is not ITypeSymbol converterType)
            {
                continue;
            }

            return converterType;
        }

        return null;
    }

    private static bool HasYamlConverterAttribute(KnownTypes knownTypes, ISymbol member)
        => GetYamlConverterAttributeType(knownTypes, member) is not null;

    /// <summary>
    /// Gets the fully qualified name of the converter declared by <c>[YamlConverter]</c> on <paramref name="member"/>.
    /// An open generic converter type is closed over the generic arguments of <paramref name="typeToConvert"/>;
    /// <see langword="null"/> is returned when the converter cannot be constructed for that type.
    /// </summary>
    private static string? GetYamlConverterAttributeTypeName(KnownTypes knownTypes, ISymbol member, ITypeSymbol typeToConvert)
    {
        var converterType = GetYamlConverterAttributeType(knownTypes, member);
        if (converterType is null)
        {
            return null;
        }

        if (!IsOpenGenericConverterType(converterType))
        {
            return converterType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        }

        return TryConstructOpenGenericConverterType((INamedTypeSymbol)converterType, typeToConvert, out var constructed)
            ? constructed.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            : null;
    }

    private static bool IsOpenGenericConverterType(ITypeSymbol converterType)
        => converterType is INamedTypeSymbol named && GetAllTypeParameters(named).Length > 0 && IsOpenGenericType(named);

    /// <summary>
    /// Closes an open generic converter type over the generic arguments of <paramref name="typeToConvert"/>.
    /// Both arities count the type parameters of the containing types, so nested converters such as
    /// <c>Outer&lt;&gt;.Inner&lt;&gt;</c> are supported.
    /// </summary>
    private static bool TryConstructOpenGenericConverterType(INamedTypeSymbol converterType, ITypeSymbol typeToConvert, [NotNullWhen(true)] out INamedTypeSymbol? constructedConverterType)
    {
        constructedConverterType = null;
        if (typeToConvert is not INamedTypeSymbol namedTypeToConvert)
        {
            return false;
        }

        var typeArguments = GetAllTypeArguments(namedTypeToConvert);
        if (typeArguments.Length == 0 || typeArguments.Any(static argument => argument.TypeKind == TypeKind.TypeParameter))
        {
            return false;
        }

        if (GetAllTypeParameters(converterType).Length != typeArguments.Length)
        {
            return false;
        }

        return TryConstructGenericType(converterType, typeArguments, out constructedConverterType);
    }

    /// <summary>
    /// Constructs a closed generic type from its definition and the type arguments of the whole nesting hierarchy,
    /// outermost first.
    /// </summary>
    private static bool TryConstructGenericType(INamedTypeSymbol definition, IReadOnlyList<ITypeSymbol> typeArguments, [NotNullWhen(true)] out INamedTypeSymbol? constructedType)
    {
        constructedType = null;

        var definitions = new List<INamedTypeSymbol>();
        for (var current = definition.OriginalDefinition; current is not null; current = current.ContainingType)
        {
            definitions.Add(current);
        }

        definitions.Reverse();

        INamedTypeSymbol? constructed = null;
        var index = 0;
        foreach (var currentDefinition in definitions)
        {
            var arity = currentDefinition.TypeParameters.Length;
            var candidate = constructed is null
                ? currentDefinition
                : constructed.GetTypeMembers(currentDefinition.Name, arity).FirstOrDefault();
            if (candidate is null)
            {
                return false;
            }

            if (arity > 0)
            {
                if (index + arity > typeArguments.Count)
                {
                    return false;
                }

                candidate = candidate.Construct(typeArguments.Skip(index).Take(arity).ToArray());
                index += arity;
            }

            constructed = candidate;
        }

        if (constructed is null || index != typeArguments.Count)
        {
            return false;
        }

        constructedType = constructed;
        return true;
    }

    /// <summary>Gets the type parameters of a type definition, including the ones of its containing types, outermost first.</summary>
    private static ImmutableArray<ITypeParameterSymbol> GetAllTypeParameters(INamedTypeSymbol definition)
    {
        var builder = ImmutableArray.CreateBuilder<ITypeParameterSymbol>();
        AppendTypeParameters(definition.OriginalDefinition, builder);
        return builder.ToImmutable();

        static void AppendTypeParameters(INamedTypeSymbol definition, ImmutableArray<ITypeParameterSymbol>.Builder builder)
        {
            if (definition.ContainingType is not null)
            {
                AppendTypeParameters(definition.ContainingType, builder);
            }

            builder.AddRange(definition.TypeParameters);
        }
    }

    /// <summary>
    /// Closes an open generic derived type over the type arguments of <paramref name="baseType"/> by unifying the base
    /// type specification declared by the derived type with the closed base type. Types that are already closed are
    /// returned unchanged.
    /// </summary>
    private static bool TryResolveDerivedType(ITypeSymbol baseType, ITypeSymbol derivedType, [NotNullWhen(true)] out ITypeSymbol? resolvedDerivedType)
    {
        if (derivedType is not INamedTypeSymbol namedDerivedType || GetAllTypeParameters(namedDerivedType).Length == 0 || !IsOpenGenericType(namedDerivedType))
        {
            resolvedDerivedType = derivedType;
            return true;
        }

        var definition = namedDerivedType.OriginalDefinition;
        var parameters = GetAllTypeParameters(definition);

        INamedTypeSymbol? resolved = null;
        foreach (var candidate in EnumerateBaseTypes(definition))
        {
            var substitution = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
            if (!TryUnify(candidate, baseType, substitution))
            {
                continue;
            }

            var arguments = new ITypeSymbol[parameters.Length];
            var isComplete = true;
            for (var i = 0; i < parameters.Length; i++)
            {
                if (!substitution.TryGetValue(parameters[i], out var argument))
                {
                    isComplete = false;
                    break;
                }

                arguments[i] = argument;
            }

            if (!isComplete || !SatisfiesConstraints(parameters, arguments) || !TryConstructGenericType(definition, arguments, out var constructed))
            {
                continue;
            }

            if (!IsAssignableTo(constructed, baseType))
            {
                continue;
            }

            if (resolved is null)
            {
                resolved = constructed;
            }
            else if (!SymbolEqualityComparer.Default.Equals(resolved, constructed))
            {
                // The derived type can be constructed in more than one way for that base type.
                resolvedDerivedType = null;
                return false;
            }
        }

        resolvedDerivedType = resolved;
        return resolved is not null;
    }

    private static bool IsOpenGenericType(INamedTypeSymbol type)
        => type.IsUnboundGenericType || GetAllTypeArguments(type).Any(static argument => argument.TypeKind == TypeKind.TypeParameter);

    private static IEnumerable<ITypeSymbol> EnumerateBaseTypes(INamedTypeSymbol type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            yield return current;
        }

        foreach (var interfaceType in type.AllInterfaces)
        {
            yield return interfaceType;
        }
    }

    /// <summary>
    /// Matches a base type specification declared by an open generic derived type (such as <c>Base&lt;List&lt;T&gt;&gt;</c>)
    /// against the closed base type, recording the type arguments bound to each type parameter.
    /// </summary>
    private static bool TryUnify(ITypeSymbol specification, ITypeSymbol actual, Dictionary<ITypeParameterSymbol, ITypeSymbol> substitution)
    {
        if (specification is ITypeParameterSymbol parameter)
        {
            if (substitution.TryGetValue(parameter, out var existing))
            {
                return SymbolEqualityComparer.Default.Equals(existing, actual);
            }

            substitution[parameter] = actual;
            return true;
        }

        if (specification is IArrayTypeSymbol specificationArray)
        {
            return actual is IArrayTypeSymbol actualArray
                && specificationArray.Rank == actualArray.Rank
                && TryUnify(specificationArray.ElementType, actualArray.ElementType, substitution);
        }

        if (specification is INamedTypeSymbol { IsGenericType: true } specificationType)
        {
            if (actual is not INamedTypeSymbol { IsGenericType: true } actualType ||
                !SymbolEqualityComparer.Default.Equals(specificationType.OriginalDefinition, actualType.OriginalDefinition))
            {
                return false;
            }

            var specificationArguments = GetAllTypeArguments(specificationType);
            var actualArguments = GetAllTypeArguments(actualType);
            if (specificationArguments.Length != actualArguments.Length)
            {
                return false;
            }

            for (var i = 0; i < specificationArguments.Length; i++)
            {
                if (!TryUnify(specificationArguments[i], actualArguments[i], substitution))
                {
                    return false;
                }
            }

            return true;
        }

        return SymbolEqualityComparer.Default.Equals(specification, actual);
    }

    private static bool SatisfiesConstraints(ImmutableArray<ITypeParameterSymbol> parameters, ITypeSymbol[] arguments)
    {
        for (var i = 0; i < parameters.Length; i++)
        {
            var parameter = parameters[i];
            var argument = arguments[i];

            if (parameter.HasReferenceTypeConstraint && !argument.IsReferenceType)
            {
                return false;
            }

            if ((parameter.HasValueTypeConstraint || parameter.HasUnmanagedTypeConstraint) && !argument.IsValueType)
            {
                return false;
            }

            if (parameter.HasConstructorConstraint && argument is INamedTypeSymbol { TypeKind: TypeKind.Class } argumentClass &&
                !argumentClass.InstanceConstructors.Any(static constructor => constructor.Parameters.Length == 0 && constructor.DeclaredAccessibility == Accessibility.Public))
            {
                return false;
            }

            foreach (var constraintType in parameter.ConstraintTypes)
            {
                var substituted = SubstituteTypeParameters(constraintType, parameters, arguments);
                if (!IsAssignableTo(argument, substituted))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static ITypeSymbol SubstituteTypeParameters(ITypeSymbol type, ImmutableArray<ITypeParameterSymbol> parameters, ITypeSymbol[] arguments)
    {
        if (type is ITypeParameterSymbol parameter)
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                if (SymbolEqualityComparer.Default.Equals(parameters[i], parameter))
                {
                    return arguments[i];
                }
            }
        }

        return type;
    }

    /// <summary>Gets the type arguments of a type, including the ones of its containing types, outermost first.</summary>
    private static ImmutableArray<ITypeSymbol> GetAllTypeArguments(INamedTypeSymbol type)
    {
        if (type.ContainingType is null)
        {
            return type.TypeArguments;
        }

        var builder = ImmutableArray.CreateBuilder<ITypeSymbol>();
        AppendTypeArguments(type, builder);
        return builder.ToImmutable();

        static void AppendTypeArguments(INamedTypeSymbol type, ImmutableArray<ITypeSymbol>.Builder builder)
        {
            if (type.ContainingType is not null)
            {
                AppendTypeArguments(type.ContainingType, builder);
            }

            builder.AddRange(type.TypeArguments);
        }
    }

    /// <summary>
    /// Checks whether the given type is handled by a converter — either via a [YamlConverter] attribute
    /// on the type itself, or via a context-level YamlConverter&lt;T&gt; registration.
    /// Nullable&lt;T&gt; value types are unwrapped before checking.
    /// </summary>
    private static bool IsTypeHandledByConverter(
        KnownTypes knownTypes,
        ITypeSymbol typeToCheck,
        ImmutableArray<ITypeSymbol> converterTypes,
        Compilation compilation)
    {
        // Unwrap Nullable<T> for value types.
        var unwrappedType = typeToCheck;
        if (typeToCheck is INamedTypeSymbol nullable && nullable.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            unwrappedType = nullable.TypeArguments[0];
        }

        // Check if the type itself has [YamlConverter(typeof(...))].
        if (HasYamlConverterAttribute(knownTypes, unwrappedType))
        {
            return true;
        }

        // Check if a context-level converter handles this type.
        if (!converterTypes.IsDefaultOrEmpty)
        {
            var yamlConverterOfT = compilation.GetTypeByMetadataName("Meziantou.Framework.Yaml.Serialization.YamlConverter`1");
            if (yamlConverterOfT is not null)
            {
                foreach (var converterType in converterTypes)
                {
                    // Walk up the base type chain looking for YamlConverter<T>.
                    for (var current = converterType as INamedTypeSymbol; current is not null; current = current.BaseType)
                    {
                        if (current.IsGenericType &&
                            SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, yamlConverterOfT) &&
                            current.TypeArguments.Length == 1 &&
                            SymbolEqualityComparer.Default.Equals(current.TypeArguments[0], unwrappedType))
                        {
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    private static bool IsUntypedObject(ITypeSymbol type)
        => type.SpecialType == SpecialType.System_Object;

    private static ImmutableArray<ISymbol> GetSerializableMembers(KnownTypes knownTypes, INamedTypeSymbol type)
    {
        // Arrays/collections/dictionaries are handled by dedicated generated code paths, not as object graphs.
        if (TryGetArrayElementType(type, out _) ||
            TryGetSequenceElementType(knownTypes, type, out _, out _) ||
            TryGetDictionaryTypes(knownTypes, type, out _, out _, out _) ||
            TryGetFSharpOptionValueType(type, out _) ||
            TryGetKeyValuePairTypes(knownTypes, type, out _, out _))
        {
            return ImmutableArray<ISymbol>.Empty;
        }

        // Include base members for parity with reflection/STJ behavior, but prefer the most-derived
        // member when a derived type hides/overrides a base member with the same CLR name.
        // Members are listed from the base-most type down to the type itself and, within a type, properties come before
        // fields, each in declaration order. Reflection cannot observe how properties and fields are interleaved in the
        // source, so this is the order the reflection-based contract uses too.
        var declaredIgnoreCondition = GetDeclaredIgnoreCondition(knownTypes, type);
        var members = new List<ISymbol?>();
        var indexByClrName = new Dictionary<string, int>(StringComparer.Ordinal);

        var hierarchy = new Stack<INamedTypeSymbol>();
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (current.SpecialType == SpecialType.System_Object)
            {
                break;
            }

            hierarchy.Push(current);
        }

        while (hierarchy.Count != 0)
        {
            var current = hierarchy.Pop();
            var currentMembers = current.GetMembers();
            foreach (var member in currentMembers.Where(static member => member is IPropertySymbol).Concat(currentMembers.Where(static member => member is IFieldSymbol)))
            {
                // Only instance members are serialized; static properties, static fields and constants are not part of the contract.
                if (member.IsStatic)
                {
                    continue;
                }

                if (member is IPropertySymbol property)
                {
                    if (property.IsIndexer)
                    {
                        continue;
                    }

                    var hasIncludeAttr = HasAttribute(knownTypes, property, knownTypes.YamlIncludeAttribute);
                    var canRead = property.GetMethod is { DeclaredAccessibility: Accessibility.Public } || hasIncludeAttr;
                    if (!canRead)
                    {
                        continue;
                    }

                    // The value of a read-only span cannot be boxed, nor read back
                    if (property is { Type.IsRefLikeType: true, SetMethod: null })
                    {
                        continue;
                    }

                    AddSerializableMember(members, indexByClrName, property, IsIgnoredAlways(knownTypes, property, declaredIgnoreCondition));

                    continue;
                }

                if (member is IFieldSymbol field)
                {
                    // A named tuple element (e.g. 'A' in '(int A, string B)') only exists at compile time; reflection sees ItemN.
                    if (field.CorrespondingTupleField is { } tupleField && !SymbolEqualityComparer.Default.Equals(tupleField, field))
                    {
                        continue;
                    }

                    // The elements after the seventh one are in the tuple of the 'Rest' field.
                    if (IsValueTuple(current) && field.Name.StartsWith("Item", StringComparison.Ordinal) && field.Name is not ("Item1" or "Item2" or "Item3" or "Item4" or "Item5" or "Item6" or "Item7"))
                    {
                        continue;
                    }

                    var hasIncludeAttr = HasAttribute(knownTypes, field, knownTypes.YamlIncludeAttribute);
                    var canRead = field.DeclaredAccessibility == Accessibility.Public || hasIncludeAttr;
                    if (!canRead)
                    {
                        continue;
                    }

                    AddSerializableMember(members, indexByClrName, field, IsIgnoredAlways(knownTypes, field, declaredIgnoreCondition));
                }
            }
        }

        return members.Where(static member => member is not null).Select(static member => member!).ToImmutableArray();
    }

    /// <summary>
    /// Gets the names of the members that are never read, whose value must not be given to a constructor parameter either.
    /// </summary>
    private static HashSet<string> GetIgnoredMemberNames(KnownTypes knownTypes, INamedTypeSymbol type)
    {
        var declaredIgnoreCondition = GetDeclaredIgnoreCondition(knownTypes, type);
        var hierarchy = new Stack<INamedTypeSymbol>();
        for (INamedTypeSymbol? current = type; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            hierarchy.Push(current);
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var current in hierarchy)
        {
            foreach (var member in current.GetMembers())
            {
                if (member.IsStatic || member is not (IPropertySymbol { IsIndexer: false } or IFieldSymbol))
                {
                    continue;
                }

                var isPublic = member is IPropertySymbol property ? property.GetMethod is { DeclaredAccessibility: Accessibility.Public } : member.DeclaredAccessibility == Accessibility.Public;
                var canRead = isPublic || HasAttribute(knownTypes, member, knownTypes.YamlIncludeAttribute);
                if (IsIgnoredAlways(knownTypes, member, canRead ? declaredIgnoreCondition : null) ||
                    (!canRead && TryGetIgnoreCondition(knownTypes, member, out var condition) && condition == IgnoreWhenReading))
                {
                    // A member that can be read and that is only ignored when reading is a member of the contract
                    names.Add(member.Name);
                }
                else if (canRead)
                {
                    // A member replaces the one it overrides or hides
                    names.Remove(member.Name);
                }
            }
        }

        return names;
    }

    private static void AddSerializableMember(List<ISymbol?> members, Dictionary<string, int> indexByClrName, ISymbol member, bool isIgnored)
    {
        // An ignored member still hides the member it overrides or hides, so neither is part of the contract.
        var entry = isIgnored ? null : member;
        if (indexByClrName.TryGetValue(member.Name, out var existingIndex))
        {
            members[existingIndex] = entry;
        }
        else
        {
            indexByClrName.Add(member.Name, members.Count);
            members.Add(entry);
        }
    }

    private static ImmutableArray<ISymbol> GetExtensionDataMembers(KnownTypes knownTypes, INamedTypeSymbol type)
    {
        var matches = new List<ISymbol>();

        var hierarchy = new Stack<INamedTypeSymbol>();
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (current.SpecialType == SpecialType.System_Object)
            {
                break;
            }

            hierarchy.Push(current);
        }

        while (hierarchy.Count != 0)
        {
            var current = hierarchy.Pop();
            foreach (var member in current.GetMembers())
            {
                if (member is not IPropertySymbol and not IFieldSymbol || member.IsStatic)
                {
                    continue;
                }

                if (HasAttribute(knownTypes, member, knownTypes.YamlExtensionDataAttribute))
                {
                    // A member overriding or hiding the extension data member of a base type replaces it.
                    var existingIndex = matches.FindIndex(existing => string.Equals(existing.Name, member.Name, StringComparison.Ordinal));
                    if (existingIndex >= 0)
                    {
                        matches[existingIndex] = member;
                    }
                    else
                    {
                        matches.Add(member);
                    }
                }
            }
        }

        return matches.ToImmutableArray();
    }

    private static bool IsSupportedExtensionDataMemberType(KnownTypes knownTypes, ITypeSymbol type)
    {
        if (KnownTypes.IsType(type, knownTypes.YamlMapping))
        {
            return true;
        }

        if (TryGetDictionaryValueType(knownTypes, type, out var valueType, out _))
        {
            if (valueType.SpecialType == SpecialType.System_Object)
            {
                return true;
            }

            if (IsYamlNodeType(knownTypes, valueType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsYamlNodeType(KnownTypes knownTypes, ITypeSymbol type)
    {
        var yamlNode = knownTypes.YamlNode;
        if (yamlNode is null)
        {
            return false;
        }

        for (var current = type; current is not null; current = (current as INamedTypeSymbol)?.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, yamlNode))
            {
                return true;
            }
        }

        return false;
    }

    private static ExtensionDataMemberModel? TryCreateExtensionDataMemberModel(KnownTypes knownTypes, INamedTypeSymbol type, UnsafeAccessorRegistry accessors)
    {
        var extensionDataMembers = GetExtensionDataMembers(knownTypes, type);
        if (extensionDataMembers.Length != 1)
        {
            return null;
        }

        var symbol = extensionDataMembers[0];
        var memberType = GetMemberType(symbol);
        if (memberType is null || !IsSupportedExtensionDataMemberType(knownTypes, memberType))
        {
            return null;
        }

        ExtensionDataKind kind;
        ITypeSymbol? dictionaryValueType = null;
        if (KnownTypes.IsType(memberType, knownTypes.YamlMapping))
        {
            kind = ExtensionDataKind.Mapping;
        }
        else
        {
            _ = TryGetDictionaryValueType(knownTypes, memberType, out dictionaryValueType, out var isReadOnly);
            kind = isReadOnly ? ExtensionDataKind.ReadOnlyDictionary : ExtensionDataKind.Dictionary;
        }

        var (accessExpression, assign) = CreateMemberAccessExpressions(symbol, accessors);
        Func<string, string>? assignExpression = null;
        var canAssign = false;

        if (symbol is IPropertySymbol property)
        {
            canAssign = property.SetMethod is not null;
            if (canAssign)
            {
                assignExpression = assign;
            }
        }
        else if (symbol is IFieldSymbol field)
        {
            canAssign = !field.IsConst && !field.IsReadOnly;
            if (canAssign)
            {
                assignExpression = assign;
            }
        }

        return new ExtensionDataMemberModel(symbol, memberType, kind, dictionaryValueType, accessExpression, assignExpression, canAssign);
    }

    private static bool IsWritableMember(KnownTypes knownTypes, ISymbol member)
    {
        if (member is IPropertySymbol property)
        {
            if (property.SetMethod is null)
            {
                return false;
            }

            var hasIncludeAttr = HasAttribute(knownTypes, property, knownTypes.YamlIncludeAttribute);
            return property.SetMethod.DeclaredAccessibility == Accessibility.Public || hasIncludeAttr;
        }

        if (member is IFieldSymbol field)
        {
            if (field.IsConst || field.IsReadOnly)
            {
                return false;
            }

            return true;
        }

        return false;
    }

    private static bool IsInitOnlyProperty(IPropertySymbol property)
    {
        if (property.SetMethod is not { } setMethod)
        {
            return false;
        }

        // The type is matched by name, as the compiler does: an assembly can declare its own copy
        foreach (var modifier in setMethod.ReturnTypeCustomModifiers)
        {
            if (!modifier.IsOptional &&
                KnownTypes.HasFullName(modifier.Modifier, "System.Runtime.CompilerServices", "IsExternalInit"))
            {
                return true;
            }
        }

        return false;
    }

    private static ITypeSymbol? GetMemberType(ISymbol member)
        => member switch
        {
            IPropertySymbol p => p.Type,
            IFieldSymbol f => f.Type,
            _ => null,
        };

    private static bool IsNonNullableReferenceType(ITypeSymbol type)
        => type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.NotAnnotated;

    /// <summary>
    /// Indicates whether <paramref name="type"/>, declared as <paramref name="declaredType"/>, rejects null. This is the
    /// state that <c>NullabilityInfoContext</c> gives to the reflection-based serializer: the constructed type of a member
    /// declared as a type parameter is not known to it, only the constraints of the type parameter are.
    /// </summary>
    private static bool IsNonNullableDeclaration(ITypeSymbol type, ITypeSymbol declaredType)
    {
        if (!type.IsReferenceType || declaredType.NullableAnnotation != NullableAnnotation.NotAnnotated)
        {
            return false;
        }

        return declaredType is not ITypeParameterSymbol typeParameter ||
               typeParameter.HasNotNullConstraint ||
               (typeParameter.HasReferenceTypeConstraint && typeParameter.ReferenceTypeConstraintNullableAnnotation == NullableAnnotation.NotAnnotated);
    }

    private static bool DisallowsNull(IParameterSymbol parameter)
        => parameter.Type.IsReferenceType &&
           (HasCodeAnalysisAttribute(parameter.GetAttributes(), "DisallowNullAttribute") ||
            (IsNonNullableDeclaration(parameter.Type, parameter.OriginalDefinition.Type) && !HasCodeAnalysisAttribute(parameter.GetAttributes(), "AllowNullAttribute")));

    private static (bool DisallowNullOnSerialize, bool DisallowNullOnDeserialize) GetMemberNullability(ISymbol member)
    {
        // The attributes of a property are declared on the property in source, and on the return value of its getter and the
        // parameter of its setter in metadata
        ITypeSymbol type;
        ITypeSymbol declaredType;
        ImmutableArray<AttributeData> readAttributes;
        ImmutableArray<AttributeData> writeAttributes;
        var canRead = true;
        var canWrite = true;
        switch (member)
        {
            case IPropertySymbol property:
                type = property.Type;
                declaredType = property.OriginalDefinition.Type;
                canRead = property.GetMethod is not null;
                canWrite = property.SetMethod is not null;
                readAttributes = property.GetMethod is { } getMethod ? property.GetAttributes().AddRange(getMethod.GetReturnTypeAttributes()) : [];
                writeAttributes = property.SetMethod is { } setMethod ? property.GetAttributes().AddRange(setMethod.Parameters[setMethod.Parameters.Length - 1].GetAttributes()) : [];
                break;

            case IFieldSymbol field:
                type = field.Type;
                declaredType = field.OriginalDefinition.Type;
                readAttributes = writeAttributes = field.GetAttributes();
                break;

            default:
                return (false, false);
        }

        if (!type.IsReferenceType)
        {
            return (false, false);
        }

        var isNonNullable = IsNonNullableDeclaration(type, declaredType);
        return (
            canRead && (HasCodeAnalysisAttribute(readAttributes, "NotNullAttribute") || (isNonNullable && !HasCodeAnalysisAttribute(readAttributes, "MaybeNullAttribute"))),
            canWrite && (HasCodeAnalysisAttribute(writeAttributes, "DisallowNullAttribute") || (isNonNullable && !HasCodeAnalysisAttribute(writeAttributes, "AllowNullAttribute"))));
    }

    // The attributes are matched by name, as the compiler does: an assembly can declare its own copies
    private static bool HasCodeAnalysisAttribute(ImmutableArray<AttributeData> attributes, string name)
        => attributes.Any(attribute => KnownTypes.HasFullName(attribute.AttributeClass, "System.Diagnostics.CodeAnalysis", name));

    private static string GetDefaultMemberAssignmentExpression(MemberModel member)
        => member.Type.IsReferenceType ? "default!" : "default";

    private static string GetNonNullableValueExpression(ITypeSymbol type, string expression)
        => IsNonNullableReferenceType(type) ? expression + "!" : expression;

    private static string GetGeneratedTypeName(ITypeSymbol type)
        => type.ToDisplayString(FullyQualifiedNullableFormat);

    private const int IgnoreNever = 0;
    private const int IgnoreWhenWritingNull = 1;
    private const int IgnoreWhenWritingDefault = 2;
    private const int IgnoreAlways = 3;
    private const int IgnoreWhenWriting = 4;
    private const int IgnoreWhenReading = 5;

    private const int DiscriminatorStyleTag = 0;
    private const int DiscriminatorStyleProperty = 1;
    private const int DiscriminatorStyleBoth = 2;
    private const int UnknownDerivedTypeHandlingFail = 0;
    private const int UnknownDerivedTypeHandlingFallBackToBase = 1;

    private static bool IsIgnoredAlways(KnownTypes knownTypes, ISymbol symbol, int? declaringTypeCondition)
        => (TryGetIgnoreCondition(knownTypes, symbol, out var condition) ? condition : declaringTypeCondition) == IgnoreAlways;

    private static int? GetDeclaredIgnoreCondition(KnownTypes knownTypes, INamedTypeSymbol? type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (TryGetIgnoreCondition(knownTypes, current, out var condition))
            {
                return condition;
            }
        }

        return null;
    }

    private static bool TryGetIgnoreCondition(KnownTypes knownTypes, ISymbol symbol, out int condition)
    {
        condition = IgnoreNever;

        foreach (var attribute in GetMemberAttributes(knownTypes, symbol))
        {
            if (attribute.AttributeClass is null)
            {
                continue;
            }

            if (!KnownTypes.IsAttribute(attribute, knownTypes.YamlIgnoreAttribute))
            {
                continue;
            }

            condition = IgnoreAlways;

            foreach (var pair in attribute.NamedArguments)
            {
                if (!string.Equals(pair.Key, "Condition", StringComparison.Ordinal))
                {
                    continue;
                }

                if (pair.Value.Value is not null)
                {
                    condition = Convert.ToInt32(pair.Value.Value, System.Globalization.CultureInfo.InvariantCulture);
                    break;
                }
            }

            return true;
        }

        return false;
    }

    /// <summary>
    /// Gets the attributes of <paramref name="symbol"/>. An overriding property also exposes the inheritable attributes
    /// declared on the properties it overrides, unless it declares an attribute of the same type, matching
    /// <see cref="Attribute.GetCustomAttributes(System.Reflection.MemberInfo, bool)"/> used by reflection-based serialization.
    /// </summary>
    private static IEnumerable<AttributeData> GetMemberAttributes(KnownTypes knownTypes, ISymbol symbol)
    {
        var attributes = symbol.GetAttributes();
        if (symbol is not IPropertySymbol { OverriddenProperty: not null } property)
        {
            return attributes;
        }

        var result = new List<AttributeData>(attributes);
        var declaredAttributeTypes = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        foreach (var attribute in attributes)
        {
            if (attribute.AttributeClass is not null)
            {
                declaredAttributeTypes.Add(attribute.AttributeClass);
            }
        }

        for (var overridden = property.OverriddenProperty; overridden is not null; overridden = overridden.OverriddenProperty)
        {
            var overriddenAttributes = overridden.GetAttributes();
            foreach (var attribute in overriddenAttributes)
            {
                if (attribute.AttributeClass is null || declaredAttributeTypes.Contains(attribute.AttributeClass) || !IsInheritedAttribute(knownTypes, attribute.AttributeClass))
                {
                    continue;
                }

                result.Add(attribute);
            }

            foreach (var attribute in overriddenAttributes)
            {
                if (attribute.AttributeClass is not null)
                {
                    declaredAttributeTypes.Add(attribute.AttributeClass);
                }
            }
        }

        return result;
    }

    private static bool IsInheritedAttribute(KnownTypes knownTypes, INamedTypeSymbol attributeClass)
    {
        for (var current = attributeClass; current is not null; current = current.BaseType)
        {
            foreach (var attribute in current.GetAttributes())
            {
                if (!KnownTypes.IsAttribute(attribute, knownTypes.AttributeUsageAttribute))
                {
                    continue;
                }

                foreach (var pair in attribute.NamedArguments)
                {
                    if (string.Equals(pair.Key, "Inherited", StringComparison.Ordinal) && pair.Value.Value is bool inherited)
                    {
                        return inherited;
                    }
                }

                return true;
            }
        }

        return true;
    }

    private static bool HasAttribute(KnownTypes knownTypes, ISymbol symbol, INamedTypeSymbol? attributeType)
    {
        if (attributeType is null)
        {
            return false;
        }

        foreach (var attribute in GetMemberAttributes(knownTypes, symbol))
        {
            if (SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, attributeType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool DerivesFromYamlSerializerContext(KnownTypes knownTypes, INamedTypeSymbol symbol)
    {
        var yamlSerializerContext = knownTypes.YamlSerializerContext;
        if (yamlSerializerContext is null)
        {
            return false;
        }

        for (var current = symbol; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, yamlSerializerContext))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryCreateSerializableTypeModel(KnownTypes knownTypes, AttributeData attribute, out SerializableTypeModel model)
    {
        model = null!;

        if (!IsYamlSerializableAttribute(knownTypes, attribute))
        {
            return false;
        }

        if (attribute.ConstructorArguments.Length != 1)
        {
            return false;
        }

        var argument = attribute.ConstructorArguments[0];
        if (argument.Kind != TypedConstantKind.Type || argument.Value is not ITypeSymbol typeSymbol)
        {
            return false;
        }

        model = new SerializableTypeModel(typeSymbol, GetTypeInfoPropertyNameOverride(attribute), attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation());
        return true;
    }

    private static bool TryCreateDerivedTypeMappingModel(KnownTypes knownTypes, AttributeData attribute, out DerivedTypeMappingModel model)
    {
        model = null!;

        if (!KnownTypes.IsAttribute(attribute, knownTypes.YamlDerivedTypeMappingAttribute))
        {
            return false;
        }

        if (attribute.ConstructorArguments.Length < 2 ||
            attribute.ConstructorArguments[0].Kind != TypedConstantKind.Type ||
            attribute.ConstructorArguments[0].Value is not ITypeSymbol baseType ||
            attribute.ConstructorArguments[1].Kind != TypedConstantKind.Type ||
            attribute.ConstructorArguments[1].Value is not ITypeSymbol derivedType)
        {
            return false;
        }

        string? discriminator = null;
        if (attribute.ConstructorArguments.Length >= 3)
        {
            discriminator = attribute.ConstructorArguments[2].Value switch
            {
                string s => s,
                int i => i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => null,
            };
        }

        string? tag = null;
        foreach (var pair in attribute.NamedArguments)
        {
            if (string.Equals(pair.Key, "Tag", StringComparison.Ordinal) && pair.Value.Value is string tagValue)
            {
                tag = tagValue;
            }
        }

        model = new DerivedTypeMappingModel(
            baseType,
            derivedType,
            discriminator,
            tag,
            attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation());
        return true;
    }

    private static bool IsYamlSerializableAttribute(KnownTypes knownTypes, AttributeData attribute)
        => KnownTypes.IsAttribute(attribute, knownTypes.YamlSerializableAttribute);

    private static bool IsYamlSourceGenerationOptionsAttribute(KnownTypes knownTypes, AttributeData attribute)
        => KnownTypes.IsAttribute(attribute, knownTypes.YamlSourceGenerationOptionsAttribute);

    private static ImmutableArray<DerivedTypeMappingModel> ValidateDerivedTypeMappings(ContextModel model, ImmutableArray<Diagnostic>.Builder diagnostics)
    {
        var builder = ImmutableArray.CreateBuilder<DerivedTypeMappingModel>(model.DerivedTypeMappings.Length);
        var warnedBaseTypes = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var registrationsByBaseType = new Dictionary<ITypeSymbol, DerivedTypeRegistrationSet>(SymbolEqualityComparer.Default);

        for (var i = 0; i < model.DerivedTypeMappings.Length; i++)
        {
            var mapping = model.DerivedTypeMappings[i];
            var baseType = mapping.BaseType;
            var derivedType = mapping.DerivedType;

            if (!TryResolveDerivedType(baseType, derivedType, out var resolvedDerivedType) || !IsAssignableTo(resolvedDerivedType, baseType))
            {
                diagnostics.Add(Diagnostic.Create(
                    InvalidDerivedTypeMapping,
                    mapping.Location ?? model.ContextSymbol.Locations.FirstOrDefault(),
                    derivedType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    baseType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
                continue;
            }

            if (!registrationsByBaseType.TryGetValue(baseType, out var registrations))
            {
                registrations = new DerivedTypeRegistrationSet();
                registrationsByBaseType.Add(baseType, registrations);
            }

            if (registrations.TryAdd(resolvedDerivedType, mapping.Discriminator, mapping.Tag) is { } conflict)
            {
                diagnostics.Add(Diagnostic.Create(
                    DuplicateDerivedTypeRegistration,
                    mapping.Location ?? model.ContextSymbol.Locations.FirstOrDefault(),
                    baseType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    conflict));
                continue;
            }

            if (warnedBaseTypes.Add(baseType) && !HasYamlPolymorphicConfiguration(model.KnownTypes, baseType))
            {
                diagnostics.Add(Diagnostic.Create(
                    MissingYamlPolymorphicOnDerivedTypeMappingBase,
                    mapping.Location ?? model.ContextSymbol.Locations.FirstOrDefault(),
                    baseType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
            }

            builder.Add(mapping);
        }

        return builder.ToImmutable();
    }

    private static bool HasYamlPolymorphicConfiguration(KnownTypes knownTypes, ITypeSymbol typeSymbol)
    {
        foreach (var attribute in typeSymbol.GetAttributes())
        {
            if (KnownTypes.IsAttribute(attribute, knownTypes.YamlPolymorphicAttribute) ||
                KnownTypes.IsAttribute(attribute, knownTypes.YamlDerivedTypeAttribute))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAssignableTo(ITypeSymbol typeSymbol, ITypeSymbol baseType)
    {
        if (SymbolEqualityComparer.Default.Equals(typeSymbol, baseType))
        {
            return true;
        }

        if (typeSymbol is not INamedTypeSymbol namedType)
        {
            return false;
        }

        for (var current = namedType.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }
        }

        foreach (var implementedInterface in namedType.AllInterfaces)
        {
            if (SymbolEqualityComparer.Default.Equals(implementedInterface, baseType))
            {
                return true;
            }
        }

        return false;
    }

    private static string? GetTypeInfoPropertyNameOverride(AttributeData attribute)
    {
        foreach (var namedArgument in attribute.NamedArguments)
        {
            if (string.Equals(namedArgument.Key, "TypeInfoPropertyName", StringComparison.Ordinal) &&
                namedArgument.Value.Value is string typeInfoPropertyName)
            {
                return typeInfoPropertyName;
            }
        }

        return null;
    }

    private static IEnumerable<ITypeSymbol> GetPolymorphicDerivedTypes(
        KnownTypes knownTypes,
        INamedTypeSymbol baseType,
        ImmutableArray<DerivedTypeMappingModel> contextMappings,
        SourceGenerationOptionsModel sourceGenerationOptions)
    {
        if (TryGetPolymorphismInfo(knownTypes, baseType, contextMappings, sourceGenerationOptions, out var info))
        {
            for (var i = 0; i < info.DerivedTypes.Length; i++)
            {
                yield return info.DerivedTypes[i].DerivedType;
            }
        }
    }

    private static bool TryGetPolymorphismInfo(
        KnownTypes knownTypes,
        INamedTypeSymbol baseType,
        ImmutableArray<DerivedTypeMappingModel> contextMappings,
        SourceGenerationOptionsModel sourceGenerationOptions,
        out PolymorphismInfoModel info)
    {
        string? discriminatorPropertyNameOverride = null;
        int? discriminatorStyleOverrideValue = null;
        int? unknownOverrideValue = null;
        int? yamlUnknownOverrideValue = null;
        bool? inferClosedTypePolymorphismOverride = null;

        var derivedTypes = ImmutableArray.CreateBuilder<DerivedTypeInfoModel>();
        var seenDerived = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
        var seenDiscriminators = new HashSet<string>(StringComparer.Ordinal);
        var seenTags = new HashSet<string>(StringComparer.Ordinal);

        foreach (var attribute in baseType.GetAttributes())
        {
            if (KnownTypes.IsAttribute(attribute, knownTypes.YamlPolymorphicAttribute))
            {
                foreach (var pair in attribute.NamedArguments)
                {
                    if (string.Equals(pair.Key, "TypeDiscriminatorPropertyName", StringComparison.Ordinal) && pair.Value.Value is string name)
                    {
                        // A blank name is ignored, like the reflection-based serializer does
                        discriminatorPropertyNameOverride = string.IsNullOrWhiteSpace(name) ? null : name;
                    }
                    else if (string.Equals(pair.Key, "DiscriminatorStyle", StringComparison.Ordinal) && pair.Value.Value is int styleValue)
                    {
                        discriminatorStyleOverrideValue = styleValue;
                    }
                    else if (string.Equals(pair.Key, "UnknownDerivedTypeHandling", StringComparison.Ordinal) && pair.Value.Value is int unknownValue)
                    {
                        yamlUnknownOverrideValue = unknownValue;
                    }
                    else if (string.Equals(pair.Key, "InferClosedTypePolymorphism", StringComparison.Ordinal) && pair.Value.Value is bool inferValue)
                    {
                        inferClosedTypePolymorphismOverride = inferValue;
                    }
                }
            }
        }

        // -1 is YamlUnknownDerivedTypeHandling.Unspecified
        if (yamlUnknownOverrideValue is not null && yamlUnknownOverrideValue.Value != -1)
        {
            unknownOverrideValue = yamlUnknownOverrideValue;
        }

        // YamlDerivedTypeAttribute(Type derivedType) or YamlDerivedTypeAttribute(Type derivedType, string|int discriminator) { string? Tag }
        ITypeSymbol? defaultDerivedType = null;
        foreach (var attribute in baseType.GetAttributes())
        {
            if (!KnownTypes.IsAttribute(attribute, knownTypes.YamlDerivedTypeAttribute))
            {
                continue;
            }

            if (attribute.ConstructorArguments.Length < 1)
            {
                continue;
            }

            var derivedArg = attribute.ConstructorArguments[0];
            if (derivedArg.Kind != TypedConstantKind.Type || derivedArg.Value is not ITypeSymbol declaredDerivedType)
            {
                continue;
            }

            if (!TryResolveDerivedType(baseType, declaredDerivedType, out var derivedType))
            {
                continue;
            }

            string? discriminator = null;
            if (attribute.ConstructorArguments.Length >= 2)
            {
                discriminator = attribute.ConstructorArguments[1].Value switch
                {
                    string s => s,
                    int i => i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    _ => null,
                };
            }

            string? tag = null;
            foreach (var pair in attribute.NamedArguments)
            {
                if (string.Equals(pair.Key, "Tag", StringComparison.Ordinal) && pair.Value.Value is string tagValue)
                {
                    tag = tagValue;
                }
            }

            if (seenDerived.Add(derivedType))
            {
                if (discriminator is null && tag is null)
                {
                    defaultDerivedType = derivedType;
                }

                derivedTypes.Add(new DerivedTypeInfoModel(derivedType, discriminator, tag));
                if (discriminator is not null)
                {
                    seenDiscriminators.Add(discriminator);
                }

                if (tag is not null)
                {
                    seenTags.Add(tag);
                }
            }
        }

        for (var i = 0; i < contextMappings.Length; i++)
        {
            var mapping = contextMappings[i];
            if (!SymbolEqualityComparer.Default.Equals(mapping.BaseType, baseType))
            {
                continue;
            }

            if (!TryResolveDerivedType(baseType, mapping.DerivedType, out var mappedDerivedType))
            {
                continue;
            }

            var isDefaultMapping = mapping.Discriminator is null && mapping.Tag is null;
            if (!CanAddLowerPrecedenceMapping(
                mappedDerivedType,
                mapping.Discriminator,
                mapping.Tag,
                isDefaultMapping,
                defaultDerivedType,
                seenDerived,
                seenDiscriminators,
                seenTags))
            {
                continue;
            }

            if (isDefaultMapping)
            {
                defaultDerivedType ??= mappedDerivedType;
            }

            derivedTypes.Add(new DerivedTypeInfoModel(mappedDerivedType, mapping.Discriminator, mapping.Tag));
            if (mapping.Discriminator is not null)
            {
                seenDiscriminators.Add(mapping.Discriminator);
            }

            if (mapping.Tag is not null)
            {
                seenTags.Add(mapping.Tag);
            }
        }

        // A value set on the declaration overrides the source-generation option; the option applies when unset.
        // Explicit registrations replace inference, so the closed hierarchy is only enumerated when none was declared.
        // When neither the declaration nor the option decides, the hierarchy, which is known at build time, is still
        // inferred, and the generated code applies it only when the runtime options enable inference, like the
        // reflection-based serializer.
        var infersDerivedTypesAtRuntime = false;
        if (derivedTypes.Count == 0 && ClosedTypeSymbolHelper.IsClosedType(baseType))
        {
            var inferClosedTypePolymorphism = inferClosedTypePolymorphismOverride ?? sourceGenerationOptions.InferClosedTypePolymorphism;
            if (inferClosedTypePolymorphism is not false)
            {
                derivedTypes.AddRange(InferClosedTypeDerivedTypes(baseType, diagnostics: null));
                infersDerivedTypesAtRuntime = inferClosedTypePolymorphism is null;
            }
        }

        if (derivedTypes.Count == 0 && discriminatorPropertyNameOverride is null && discriminatorStyleOverrideValue is null)
        {
            info = null!;
            return false;
        }

        info = new PolymorphismInfoModel(
            discriminatorPropertyNameOverride,
            discriminatorStyleOverrideValue,
            unknownOverrideValue,
            derivedTypes.ToImmutable(),
            defaultDerivedType,
            infersDerivedTypesAtRuntime);
        return true;
    }

    private static bool CanAddLowerPrecedenceMapping(
        ITypeSymbol derivedType,
        string? discriminator,
        string? tag,
        bool isDefaultMapping,
        ITypeSymbol? defaultDerivedType,
        HashSet<ITypeSymbol> seenDerived,
        HashSet<string> seenDiscriminators,
        HashSet<string> seenTags)
    {
        if (seenDerived.Contains(derivedType))
        {
            return false;
        }

        if (isDefaultMapping)
        {
            if (defaultDerivedType is not null)
            {
                return false;
            }
        }
        else if (discriminator is not null && seenDiscriminators.Contains(discriminator))
        {
            return false;
        }

        if (tag is not null && seenTags.Contains(tag))
        {
            return false;
        }

        return true;
    }

    private static ImmutableArray<string> CreateTypeInfoPropertyNames(ContextModel model, ImmutableArray<ITypeSymbol> types)
    {
        var names = ImmutableArray.CreateBuilder<string>(types.Length);
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        var requestedNames = new Dictionary<ITypeSymbol, string>(SymbolEqualityComparer.Default);

        for (var i = 0; i < model.SerializableTypes.Length; i++)
        {
            var requestedName = model.SerializableTypes[i].TypeInfoPropertyName;
            if (requestedName is null || string.IsNullOrWhiteSpace(requestedName))
            {
                continue;
            }

            if (!requestedNames.ContainsKey(model.SerializableTypes[i].TypeSymbol))
            {
                requestedNames.Add(model.SerializableTypes[i].TypeSymbol, requestedName);
            }
        }

        foreach (var member in model.ContextSymbol.GetMembers())
        {
            usedNames.Add(member.Name);
        }

        usedNames.Add("Default");
        usedNames.Add("Options");
        usedNames.Add("TypeInfo");
        usedNames.Add("GetTypeInfo");

        // A member cannot have the name of its type, nor of the other members that are generated
        usedNames.Add(model.TypeName);
        usedNames.Add("FormatYamlEnumName");
        usedNames.Add("CreateDefaultOptions");
        usedNames.Add("RuntimeConverters");
        usedNames.Add("RuntimeCustomConverterCache");
        usedNames.Add("IsSourceGenerationConverter");
        usedNames.Add("_runtimeConverters");
        usedNames.Add("s_typeIndexByType");
        usedNames.Add("s_runtimeCustomConverterTypes");

        for (var i = 0; i < types.Length; i++)
        {
            var baseName = requestedNames.TryGetValue(types[i], out var requestedName)
                ? SanitizeTypeInfoPropertyName(requestedName)
                : SanitizeTypeInfoPropertyName(BuildTypeInfoPropertyBaseName(types[i]));
            if (string.IsNullOrEmpty(baseName))
            {
                baseName = "TypeInfo";
            }

            var candidate = baseName;
            var suffix = 1;
            while (!SyntaxFacts.IsValidIdentifier(candidate) || usedNames.Contains(candidate) || IsIndexedGeneratedMemberName(candidate))
            {
                if (IsIndexedGeneratedMemberName(candidate))
                {
                    // A suffix does not remove this conflict
                    baseName = "_" + baseName;
                    candidate = baseName;
                    suffix = 1;
                    continue;
                }

                candidate = baseName + suffix.ToString(CultureInfo.InvariantCulture);
                suffix++;
            }

            usedNames.Add(candidate);
            names.Add(candidate);
        }

        return names.ToImmutable();
    }

    /// <summary>Indicates the name can be the one of a member generated for a type, such as <c>WriteValue1</c>.</summary>
    private static bool IsIndexedGeneratedMemberName(string name)
    {
        ReadOnlySpan<string> prefixes =
        [
            "_typeInfo",
            "GeneratedTypeInfo",
            "WriteValue",
            "ReadValue",
            "PopulateValue",
            "WriteMembers",
            "ReadObjectCore",
            "GetPolymorphicClassifierContext",
            "GetUnionClassifierContext",
            "ReadCSharpUnionCase",
            "s_polymorphicClassifierContext",
            "s_unionClassifierContext",
            "s_sourceGenerationConverter",
            "__sortedMemberOrder",
            "__memberNames",
            "__encodedName",
            "__unsafeAccessor",
            "__UnsafeAccessors",
        ];
        foreach (var prefix in prefixes)
        {
            if (name.Length > prefix.Length && name.StartsWith(prefix, StringComparison.Ordinal) && char.IsAsciiDigit(name[prefix.Length]))
            {
                return true;
            }
        }

        return false;
    }

    private static string BuildTypeInfoPropertyBaseName(ITypeSymbol typeSymbol)
    {
        if (typeSymbol is IArrayTypeSymbol arrayType)
        {
            var elementName = BuildTypeInfoPropertyBaseName(arrayType.ElementType);
            return arrayType.Rank == 1
                ? elementName + "Array"
                : elementName + arrayType.Rank.ToString(CultureInfo.InvariantCulture) + "DArray";
        }

        if (typeSymbol is INamedTypeSymbol namedType)
        {
            if (namedType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T && namedType.TypeArguments.Length == 1)
            {
                return "Nullable" + BuildTypeInfoPropertyBaseName(namedType.TypeArguments[0]);
            }

            var name = new StringBuilder();
            AppendContainingTypeNames(name, namedType.ContainingType);
            name.Append(StripGenericArity(namedType.Name));
            if (namedType.IsGenericType)
            {
                for (var i = 0; i < namedType.TypeArguments.Length; i++)
                {
                    name.Append(BuildTypeInfoPropertyBaseName(namedType.TypeArguments[i]));
                }
            }

            return name.ToString();
        }

        if (!string.IsNullOrEmpty(typeSymbol.Name))
        {
            return typeSymbol.Name;
        }

        return typeSymbol.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
    }

    private static void AppendContainingTypeNames(StringBuilder builder, INamedTypeSymbol? containingType)
    {
        if (containingType is null)
        {
            return;
        }

        AppendContainingTypeNames(builder, containingType.ContainingType);
        builder.Append(StripGenericArity(containingType.Name));
    }

    private static string StripGenericArity(string typeName)
    {
        var tickIndex = typeName.IndexOf('`', StringComparison.Ordinal);
        return tickIndex >= 0 ? typeName.Substring(0, tickIndex) : typeName;
    }

    private static string SanitizeTypeInfoPropertyName(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "TypeInfo";
        }

        var builder = new StringBuilder(text.Length + 1);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                builder.Append(c);
            }
        }

        if (builder.Length == 0)
        {
            return "TypeInfo";
        }

        if (!char.IsLetter(builder[0]) && builder[0] != '_')
        {
            builder.Insert(0, '_');
        }

        var candidate = builder.ToString();
        if (SyntaxFacts.GetKeywordKind(candidate) != SyntaxKind.None)
        {
            candidate += "Value";
        }

        return candidate;
    }

    private static void ApplyYamlSourceGenerationOptionsAttribute(AttributeData attribute, SourceGenerationOptionsModel model)
    {
        foreach (var argument in attribute.NamedArguments)
        {
            switch (argument.Key)
            {
                case "WriteIndented":
                    model.WriteIndented = argument.Value.Value as bool?;
                    break;
                case "IndentSize":
                    model.IndentSize = argument.Value.Value as int?;
                    break;
                case "IndentBlockSequences":
                    model.IndentBlockSequences = argument.Value.Value as bool?;
                    break;
                case "StringStyle":
                    model.StringStyle = NormalizeEnumName(argument.Value.ToCSharpString());
                    break;
                case "PropertyNameCaseInsensitive":
                    model.PropertyNameCaseInsensitive = argument.Value.Value as bool?;
                    break;
                case "IncludeFields":
                    model.IncludeFields = argument.Value.Value as bool?;
                    break;
                case "IgnoreReadOnlyFields":
                    model.IgnoreReadOnlyFields = argument.Value.Value as bool?;
                    break;
                case "IgnoreReadOnlyProperties":
                    model.IgnoreReadOnlyProperties = argument.Value.Value as bool?;
                    break;
                case "RespectRequiredConstructorParameters":
                    model.RespectRequiredConstructorParameters = argument.Value.Value as bool?;
                    break;
                case "RespectNullableAnnotations":
                    model.RespectNullableAnnotations = argument.Value.Value as bool?;
                    break;
                case "DefaultIgnoreCondition":
                    model.DefaultIgnoreCondition = NormalizeEnumName(argument.Value.ToCSharpString());
                    break;
                case "PropertyNamingPolicy":
                    model.PropertyNamingPolicy = NormalizeEnumName(argument.Value.ToCSharpString());
                    break;
                case "DictionaryKeyPolicy":
                    model.DictionaryKeyPolicy = NormalizeEnumName(argument.Value.ToCSharpString());
                    break;
                case "MappingOrder":
                    model.MappingOrder = NormalizeEnumName(argument.Value.ToCSharpString());
                    break;
                case "BlockSequenceMappingStyle":
                    model.BlockSequenceMappingStyle = NormalizeEnumName(argument.Value.ToCSharpString());
                    break;
                case "BlockSequenceSequenceStyle":
                    model.BlockSequenceSequenceStyle = NormalizeEnumName(argument.Value.ToCSharpString());
                    break;
                case "Schema":
                    model.Schema = NormalizeEnumName(argument.Value.ToCSharpString());
                    break;
                case "UseSchema":
                    model.UseSchema = argument.Value.Value as bool?;
                    break;
                case "UnmappedMemberHandling":
                    model.UnmappedMemberHandling = NormalizeEnumName(argument.Value.ToCSharpString());
                    break;
                case "PreferredObjectCreationHandling":
                    model.PreferredObjectCreationHandling = NormalizeEnumName(argument.Value.ToCSharpString());
                    break;
                case "DuplicateKeyHandling":
                    model.DuplicateKeyHandling = NormalizeEnumName(argument.Value.ToCSharpString());
                    break;
                case "UnsafeAllowDeserializeFromTagTypeName":
                    model.UnsafeAllowDeserializeFromTagTypeName = argument.Value.Value as bool?;
                    break;
                case "ReferenceHandling":
                    model.ReferenceHandling = NormalizeEnumName(argument.Value.ToCSharpString());
                    break;
                case "SourceName":
                    model.SourceName = argument.Value.Value as string;
                    break;
                case "PreferPlainStyle":
                    model.PreferPlainStyle = argument.Value.Value as bool?;
                    break;
                case "PreferQuotedForAmbiguousScalars":
                    model.PreferQuotedForAmbiguousScalars = argument.Value.Value as bool?;
                    break;
                case "InferClosedTypePolymorphism":
                    model.InferClosedTypePolymorphism = argument.Value.Value as bool?;
                    break;
                case "DiscriminatorStyle":
                    model.DiscriminatorStyle = NormalizeEnumName(argument.Value.ToCSharpString());
                    break;
                case "TypeDiscriminatorPropertyName":
                    model.TypeDiscriminatorPropertyName = argument.Value.Value as string;
                    break;
                case "UnknownDerivedTypeHandling":
                    model.UnknownDerivedTypeHandling = NormalizeEnumName(argument.Value.ToCSharpString());
                    break;
                case "Converters":
                    if (argument.Value.Kind == TypedConstantKind.Array)
                    {
                        var builder = ImmutableArray.CreateBuilder<ITypeSymbol>();
                        foreach (var item in argument.Value.Values)
                        {
                            if (item.Kind == TypedConstantKind.Type && item.Value is ITypeSymbol converterType)
                            {
                                builder.Add(converterType);
                            }
                        }

                        model.ConverterTypes = builder.ToImmutable();
                    }
                    break;
            }
        }
    }

    private static string? NormalizeEnumName(object? value)
    {
        if (value is null)
        {
            return null;
        }

        var text = value.ToString();
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var lastDot = text.LastIndexOf('.', StringComparison.Ordinal);
        return lastDot >= 0 && lastDot < text.Length - 1 ? text.Substring(lastDot + 1) : text;
    }

    private static string? TryGetUnmappedMemberHandlingOverride(KnownTypes knownTypes, INamedTypeSymbol typeSymbol)
    {
        foreach (var attribute in typeSymbol.GetAttributes())
        {
            if (!KnownTypes.IsAttribute(attribute, knownTypes.YamlUnmappedMemberHandlingAttribute))
            {
                continue;
            }

            if (attribute.ConstructorArguments.Length != 0)
            {
                return NormalizeEnumName(attribute.ConstructorArguments[0].ToCSharpString());
            }

            foreach (var argument in attribute.NamedArguments)
            {
                if (string.Equals(argument.Key, "UnmappedMemberHandling", StringComparison.Ordinal))
                {
                    return NormalizeEnumName(argument.Value.ToCSharpString());
                }
            }
        }

        return null;
    }

    private static string? GetObjectCreationHandling(KnownTypes knownTypes, ISymbol member)
    {
        foreach (var attribute in GetMemberAttributes(knownTypes, member))
        {
            if (!KnownTypes.IsAttribute(attribute, knownTypes.YamlObjectCreationHandlingAttribute))
            {
                continue;
            }

            if (attribute.ConstructorArguments.Length != 0)
            {
                return NormalizeEnumName(attribute.ConstructorArguments[0].ToCSharpString());
            }

            foreach (var argument in attribute.NamedArguments)
            {
                if (string.Equals(argument.Key, "Handling", StringComparison.Ordinal))
                {
                    return NormalizeEnumName(argument.Value.ToCSharpString());
                }
            }
        }

        return null;
    }

    private static (string? MappingStyle, string? SequenceStyle) GetBlockSequenceItemStyles(KnownTypes knownTypes, ISymbol member)
    {
        foreach (var attribute in GetMemberAttributes(knownTypes, member))
        {
            if (!KnownTypes.IsAttribute(attribute, knownTypes.YamlBlockSequenceItemStyleAttribute))
            {
                continue;
            }

            string? mappingStyle = null;
            string? sequenceStyle = null;
            if (attribute.ConstructorArguments.Length == 1)
            {
                mappingStyle = NormalizeEnumName(attribute.ConstructorArguments[0].ToCSharpString());
            }

            foreach (var argument in attribute.NamedArguments)
            {
                if (string.Equals(argument.Key, "MappingStyle", StringComparison.Ordinal))
                {
                    mappingStyle = NormalizeEnumName(argument.Value.ToCSharpString());
                }
                else if (string.Equals(argument.Key, "SequenceStyle", StringComparison.Ordinal))
                {
                    sequenceStyle = NormalizeEnumName(argument.Value.ToCSharpString());
                }
            }

            return (mappingStyle, sequenceStyle);
        }

        return (null, null);
    }

    private static string? GetStringStyle(KnownTypes knownTypes, ISymbol member)
    {
        foreach (var attribute in GetMemberAttributes(knownTypes, member))
        {
            if (!KnownTypes.IsAttribute(attribute, knownTypes.YamlStringStyleAttribute))
            {
                continue;
            }

            if (attribute.ConstructorArguments.Length == 1)
            {
                return NormalizeEnumName(attribute.ConstructorArguments[0].ToCSharpString());
            }
        }

        return null;
    }

    private static string? TryGetObjectCreationHandlingOverride(KnownTypes knownTypes, INamedTypeSymbol typeSymbol)
    {
        foreach (var attribute in typeSymbol.GetAttributes())
        {
            if (!KnownTypes.IsAttribute(attribute, knownTypes.YamlObjectCreationHandlingAttribute))
            {
                continue;
            }

            if (attribute.ConstructorArguments.Length != 0)
            {
                return NormalizeEnumName(attribute.ConstructorArguments[0].ToCSharpString());
            }

            foreach (var argument in attribute.NamedArguments)
            {
                if (string.Equals(argument.Key, "Handling", StringComparison.Ordinal))
                {
                    return NormalizeEnumName(argument.Value.ToCSharpString());
                }
            }
        }

        return null;
    }

    internal static string ToLiteral(string value)
        => "@\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>Escapes an identifier that is a C# keyword (e.g. <c>class</c>) so it can be referenced from generated code.</summary>
    internal static string EscapeIdentifier(string name)
        => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    /// <summary>
    /// Converts a member name into a suffix usable in a generated local name. An explicit interface implementation has a
    /// name such as <c>Namespace.IInterface.Member</c>, which is not a valid identifier.
    /// </summary>
    internal static string GetIdentifierSuffix(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            builder.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        }

        return builder.ToString();
    }

    private static int? GetDefaultIgnoreCondition(SourceGenerationOptionsModel options)
        => options.DefaultIgnoreCondition switch
        {
            "Never" => IgnoreNever,
            "WhenWritingNull" => IgnoreWhenWritingNull,
            "WhenWritingDefault" => IgnoreWhenWritingDefault,
            "Always" => IgnoreAlways,
            "WhenWriting" => IgnoreWhenWriting,
            "WhenReading" => IgnoreWhenReading,
            _ => null,
        };

    private static int? GetDiscriminatorStyle(SourceGenerationOptionsModel options)
        => options.DiscriminatorStyle switch
        {
            "Tag" => DiscriminatorStyleTag,
            "Property" => DiscriminatorStyleProperty,
            "Both" => DiscriminatorStyleBoth,
            _ => null,
        };

    private static int? GetUnknownDerivedTypeHandling(SourceGenerationOptionsModel options)
        => options.UnknownDerivedTypeHandling switch
        {
            "Fail" => UnknownDerivedTypeHandlingFail,
            "FallBackToBase" => UnknownDerivedTypeHandlingFallBackToBase,
            _ => null,
        };

    private static string? GetUnmappedMemberHandling(SourceGenerationOptionsModel options)
        => options.UnmappedMemberHandling is { Length: > 0 } value ? value : null;

    private static string? GetPreferredObjectCreationHandling(SourceGenerationOptionsModel options)
        => options.PreferredObjectCreationHandling is { Length: > 0 } value ? value : null;

    private static string? GetDuplicateKeyHandling(SourceGenerationOptionsModel options)
        => options.DuplicateKeyHandling is { Length: > 0 } value ? value : null;

    private static string GetPreservesReferencesExpression(SourceGenerationOptionsModel options)
        => options.ReferenceHandling switch
        {
            null or "" => "reader.Options.ReferenceHandling != global::Meziantou.Framework.Yaml.YamlReferenceHandling.None",
            "None" => "false",
            _ => "true",
        };

    private static bool? GetSortedMappingOrder(SourceGenerationOptionsModel options)
        => options.MappingOrder switch
        {
            "Sorted" => true,
            "Declaration" => false,
            _ => null,
        };

    private static string GetPropertyNameComparerExpression(SourceGenerationOptionsModel options)
        => options.PropertyNameCaseInsensitive switch
        {
            true => "global::System.StringComparer.OrdinalIgnoreCase",
            false => "global::System.StringComparer.Ordinal",
            _ => "options.PropertyNameCaseInsensitive ? global::System.StringComparer.OrdinalIgnoreCase : global::System.StringComparer.Ordinal",
        };

    private static string GetPropertyNameComparisonExpression(SourceGenerationOptionsModel options)
        => options.PropertyNameCaseInsensitive switch
        {
            true => "global::System.StringComparison.OrdinalIgnoreCase",
            false => "global::System.StringComparison.Ordinal",
            _ => "options.PropertyNameCaseInsensitive ? global::System.StringComparison.OrdinalIgnoreCase : global::System.StringComparison.Ordinal",
        };

    /// <summary>
    /// Gets the expression that determines whether the <c>key</c> local, read with
    /// <c>YamlReader.GetScalarValue(__memberNames{typeIndex})</c>, names the member at <paramref name="memberIndex"/> of that array.
    /// </summary>
    /// <remarks>
    /// The reader returns the instance of the array that is equal to the key, so an ordinal comparison is a comparison of
    /// the references: the key is not compared again with the name of each member before its own.
    /// </remarks>
    private static string GetMemberNameMatchExpression(SourceGenerationOptionsModel options, int typeIndex, int memberIndex)
    {
        var memberName = "__memberNames" + typeIndex.ToString(CultureInfo.InvariantCulture) + "[" + memberIndex.ToString(CultureInfo.InvariantCulture) + "]";
        var referenceEquals = "(object)key == (object)" + memberName;
        var ignoreCaseEquals = "global::System.String.Equals(key, " + memberName + ", global::System.StringComparison.OrdinalIgnoreCase)";
        return options.PropertyNameCaseInsensitive switch
        {
            true => ignoreCaseEquals,
            false => referenceEquals,
            _ => "(options.PropertyNameCaseInsensitive ? " + ignoreCaseEquals + " : " + referenceEquals + ")",
        };
    }

    private static string GetMergeEnabledExpression(SourceGenerationOptionsModel options)
        => options.Schema switch
        {
            "Core" or "Extended" => "true",
            "Failsafe" or "Json" => "false",
            _ => "options.Schema is global::Meziantou.Framework.Yaml.YamlSchemaKind.Core or global::Meziantou.Framework.Yaml.YamlSchemaKind.Extended",
        };

    private static string GetDiscriminatorPropertyNameExpression(PolymorphismInfoModel polymorphism, SourceGenerationOptionsModel options)
    {
        if (polymorphism.DiscriminatorPropertyNameOverride is not null)
            return ToLiteral(polymorphism.DiscriminatorPropertyNameOverride);

        if (options.TypeDiscriminatorPropertyName is not null)
            return ToLiteral(options.TypeDiscriminatorPropertyName);

        return "options.PolymorphismOptions.TypeDiscriminatorPropertyName";
    }

    private static bool DiscriminatorStyleWritesTag(int style)
        => style is DiscriminatorStyleTag or DiscriminatorStyleBoth;

    private static bool DiscriminatorStyleWritesProperty(int style)
        => style is DiscriminatorStyleProperty or DiscriminatorStyleBoth;

    private static bool DiscriminatorStyleReadsTag(int style)
        => style is DiscriminatorStyleTag or DiscriminatorStyleBoth;

    private static bool DiscriminatorStyleReadsProperty(int style)
        => style is DiscriminatorStyleProperty or DiscriminatorStyleBoth;

    /// <summary>
    /// Emits the handling of a duplicate key of a dictionary before its value is read: the error is reported at the key,
    /// and the value of a key that keeps its first value is skipped. The last value is assigned after it is read.
    /// </summary>
    private static void EmitDuplicateKeyHandlingBeforeValue(StringBuilder builder, string? duplicateKeyHandlingOverride, string duplicateKeyExpression, string indent)
    {
        switch (duplicateKeyHandlingOverride)
        {
            case "Error":
                builder.Append(indent).Append("throw global::Meziantou.Framework.Yaml.Serialization.YamlThrowHelper.ThrowDuplicateMappingKey(reader, ").Append(duplicateKeyExpression).AppendLine(");");
                return;
            case "FirstWins":
                builder.Append(indent).AppendLine("reader.Skip();");
                builder.Append(indent).AppendLine("continue;");
                return;
            case "LastWins":
                builder.Append(indent).AppendLine("// The last value replaces the first one");
                return;
        }

        builder.Append(indent).AppendLine("if (options.DuplicateKeyHandling == global::Meziantou.Framework.Yaml.YamlDuplicateKeyHandling.Error)");
        builder.Append(indent).AppendLine("{");
        builder.Append(indent).Append("    throw global::Meziantou.Framework.Yaml.Serialization.YamlThrowHelper.ThrowDuplicateMappingKey(reader, ").Append(duplicateKeyExpression).AppendLine(");");
        builder.Append(indent).AppendLine("}");
        builder.AppendLine();
        builder.Append(indent).AppendLine("if (options.DuplicateKeyHandling == global::Meziantou.Framework.Yaml.YamlDuplicateKeyHandling.FirstWins)");
        builder.Append(indent).AppendLine("{");
        builder.Append(indent).AppendLine("    reader.Skip();");
        builder.Append(indent).AppendLine("    continue;");
        builder.Append(indent).AppendLine("}");
    }

    private static void EmitUnknownDerivedTypeFailure(
        StringBuilder builder,
        int? unknownDerivedTypeHandlingOverride,
        string throwExpression,
        string indent)
    {
        if (unknownDerivedTypeHandlingOverride.HasValue)
        {
            if (unknownDerivedTypeHandlingOverride.Value == UnknownDerivedTypeHandlingFail)
            {
                builder.Append(indent).Append("throw ").Append(throwExpression).AppendLine(";");
            }

            return;
        }

        builder.Append(indent).AppendLine("if (unknownDerivedTypeHandling == global::Meziantou.Framework.Yaml.YamlUnknownDerivedTypeHandling.Fail)");
        builder.Append(indent).AppendLine("{");
        builder.Append(indent).Append("    throw ").Append(throwExpression).AppendLine(";");
        builder.Append(indent).AppendLine("}");
    }

    private static void EmitHandleUnmatchedMember(
        StringBuilder builder,
        string typeName,
        string keyExpression,
        string? unmappedMemberHandlingOverride,
        string indent)
    {
        if (string.Equals(unmappedMemberHandlingOverride, "Disallow", StringComparison.Ordinal))
        {
            builder.Append(indent).Append("throw global::Meziantou.Framework.Yaml.Serialization.YamlThrowHelper.ThrowUnmappedMember(reader, typeof(").Append(typeName).Append("), ").Append(keyExpression).AppendLine(");");
            return;
        }

        if (unmappedMemberHandlingOverride is null)
        {
            builder.Append(indent).AppendLine("if (unmappedMemberHandling == global::Meziantou.Framework.Yaml.YamlUnmappedMemberHandling.Disallow)");
            builder.Append(indent).AppendLine("{");
            builder.Append(indent).Append("    throw global::Meziantou.Framework.Yaml.Serialization.YamlThrowHelper.ThrowUnmappedMember(reader, typeof(").Append(typeName).Append("), ").Append(keyExpression).AppendLine(");");
            builder.Append(indent).AppendLine("}");
        }

        builder.Append(indent).AppendLine("reader.Skip();");
    }

    private static void EmitMappingOrderBranch(
        StringBuilder builder,
        bool? sortedMappingOrderOverride,
        string indent,
        Action<string> emitSorted,
        Action<string> emitDeclaration)
    {
        if (sortedMappingOrderOverride.HasValue)
        {
            if (sortedMappingOrderOverride.Value)
                emitSorted(indent);
            else
                emitDeclaration(indent);
            return;
        }

        builder.Append(indent).AppendLine("if (options.MappingOrder == global::Meziantou.Framework.Yaml.YamlMappingOrderPolicy.Sorted)");
        builder.Append(indent).AppendLine("{");
        emitSorted(indent + "    ");
        builder.Append(indent).AppendLine("}");
        builder.Append(indent).AppendLine("else");
        builder.Append(indent).AppendLine("{");
        emitDeclaration(indent + "    ");
        builder.Append(indent).AppendLine("}");
    }

    private static ImmutableArray<ITypeSymbol> CollectRuntimeCustomConverterTypes(KnownTypes knownTypes, ImmutableArray<ITypeSymbol> types)
    {
        var builder = ImmutableArray.CreateBuilder<ITypeSymbol>();
        var seen = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);

        foreach (var type in types)
        {
            AddRuntimeCustomConverterType(knownTypes, type, includeMembers: true, builder, seen);
        }

        return builder.ToImmutable();
    }

    private static void AddRuntimeCustomConverterType(
        KnownTypes knownTypes,
        ITypeSymbol type,
        bool includeMembers,
        ImmutableArray<ITypeSymbol>.Builder builder,
        HashSet<ITypeSymbol> seen)
    {
        if (!seen.Add(type))
        {
            return;
        }

        builder.Add(type);

        if (type is IArrayTypeSymbol arrayType)
        {
            AddRuntimeCustomConverterType(knownTypes, arrayType.ElementType, includeMembers: true, builder, seen);
            return;
        }

        if (type is not INamedTypeSymbol namedType)
        {
            return;
        }

        if (namedType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T && namedType.TypeArguments.Length == 1)
        {
            AddRuntimeCustomConverterType(knownTypes, namedType.TypeArguments[0], includeMembers: includeMembers, builder, seen);
        }

        if (TryGetSequenceElementType(knownTypes, type, out var elementType, out _))
        {
            AddRuntimeCustomConverterType(knownTypes, elementType, includeMembers: true, builder, seen);
            return;
        }

        if (TryGetDictionaryTypes(knownTypes, type, out var keyType, out var valueType, out _))
        {
            AddRuntimeCustomConverterType(knownTypes, keyType, includeMembers: true, builder, seen);
            AddRuntimeCustomConverterType(knownTypes, valueType, includeMembers: true, builder, seen);
            return;
        }

        foreach (var typeArgument in namedType.TypeArguments)
        {
            AddRuntimeCustomConverterType(knownTypes, typeArgument, includeMembers: true, builder, seen);
        }

        // The cases of a union, including the cases of a nested union, are read through the runtime converters, and a
        // runtime converter for one of them lets the case read any YAML kind.
        if (TryGetCSharpUnionCaseParameters(namedType, out var unionCaseParameters))
        {
            foreach (var parameter in unionCaseParameters)
            {
                AddRuntimeCustomConverterType(knownTypes, GetCSharpUnionRuntimeType(parameter.Type), includeMembers: true, builder, seen);
            }

            return;
        }

        if (!includeMembers || IsKnownScalar(knownTypes, type) || IsYamlNodeType(knownTypes, type) || IsUntypedObject(type))
        {
            return;
        }

        foreach (var member in GetSerializableMembers(knownTypes, namedType))
        {
            var memberType = GetMemberType(member);
            if (memberType is not null)
            {
                AddRuntimeCustomConverterType(knownTypes, memberType, includeMembers: true, builder, seen);
            }
        }
    }
}
