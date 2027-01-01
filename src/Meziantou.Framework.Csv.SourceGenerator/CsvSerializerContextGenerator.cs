using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Meziantou.Framework.Collections;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.Csv.SourceGeneration;

/// <summary>
/// Generates the metadata of the types declared with <c>CsvSerializableAttribute</c> on a class derived from <c>CsvSerializerContext</c>.
/// The generated code calls <c>CsvMetadataServices</c> with the same members, constructors and converters as the reflection-based metadata.
/// </summary>
[Generator]
public sealed class CsvSerializerContextGenerator : IIncrementalGenerator
{
    private const string SerializationNamespace = "Meziantou.Framework.Csv.Serialization";
    private const string CsvSerializableAttributeMetadataName = SerializationNamespace + ".CsvSerializableAttribute";
    private const string Category = "Meziantou.Framework.Csv.SourceGeneration";
    private const string Global = "global::" + SerializationNamespace;
    private const string CsvNamespace = "global::Meziantou.Framework.Csv";
    private const string Metadata = Global + ".Metadata";

    internal static readonly DiagnosticDescriptor ContextMustBePartial = new(
        id: "MFCSV001",
        title: "CSV serializer context must be partial",
        messageFormat: "Type '{0}' derives from CsvSerializerContext and must be declared partial, as must its containing types",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ContextMustDeriveFromCsvSerializerContext = new(
        id: "MFCSV002",
        title: "CsvSerializableAttribute is only valid on a CSV serializer context",
        messageFormat: "Type '{0}' has CsvSerializableAttribute but does not derive from Meziantou.Framework.Csv.Serialization.CsvSerializerContext",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor ContextMustNotBeGeneric = new(
        id: "MFCSV003",
        title: "CSV serializer context must not be generic",
        messageFormat: "Type '{0}' derives from CsvSerializerContext and must not be generic",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor TypeNotSupported = new(
        id: "MFCSV004",
        title: "The type cannot be serialized",
        messageFormat: "Type '{0}' cannot be serialized: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor InvalidConverter = new(
        id: "MFCSV005",
        title: "Invalid converter type",
        messageFormat: "The converter '{0}' of '{1}' must derive from CsvConverter<T> or CsvConverterFactory and have a public parameterless constructor",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor MemberNotSupported = new(
        id: "MFCSV006",
        title: "The member cannot be serialized",
        messageFormat: "Member '{0}' cannot be serialized: {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor DuplicateColumnName = new(
        id: "MFCSV007",
        title: "Duplicate column name",
        messageFormat: "Type '{0}' has more than one member with the column name '{1}': their columns are told apart by their order only",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor DuplicateTypeInfoPropertyName = new(
        id: "MFCSV008",
        title: "Duplicate type info property name",
        messageFormat: "The context '{0}' declares more than one type with the property name '{1}': set TypeInfoPropertyName",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor InvalidTypeInfoPropertyName = new(
        id: "MFCSV009",
        title: "Invalid type info property name",
        messageFormat: "'{1}' cannot be the name of a property of the context '{0}': set TypeInfoPropertyName to an identifier that is not the name of the context or of one of its members",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    internal static readonly DiagnosticDescriptor NoConverter = new(
        id: "MFCSV010",
        title: "No converter for the type of a member",
        messageFormat: "No built-in converter converts '{1}', the type of '{0}': add a CsvConverterAttribute or a CsvIgnoreAttribute to the member, or add a converter to the options. Without a converter, getting the metadata of the type throws at run time.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true);

    private static readonly HashSet<string> BuiltInTypes = new(StringComparer.Ordinal)
    {
        "string", "bool", "char", "byte", "sbyte", "short", "ushort", "int", "uint", "long", "ulong", "nint", "nuint", "float", "double", "decimal",
        "byte[]", "global::System.IntPtr", "global::System.UIntPtr", "global::System.Int128", "global::System.UInt128", "global::System.Half",
        "global::System.Numerics.BigInteger", "global::System.Guid", "global::System.DateTime", "global::System.DateTimeOffset", "global::System.DateOnly",
        "global::System.TimeOnly", "global::System.TimeSpan", "global::System.Uri", "global::System.Version",
    };

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var contexts = context.SyntaxProvider.ForAttributeWithMetadataName(
            CsvSerializableAttributeMetadataName,
            (node, _) => node is ClassDeclarationSyntax,
            (ctx, cancellationToken) => CreateContextOutput(ctx, cancellationToken));

        var outputs = contexts.Collect().Select((contexts, _) => Deduplicate(contexts));

        context.RegisterSourceOutput(outputs, (spc, outputs) =>
        {
            foreach (var output in outputs)
            {
                if (output.HintName is not null && output.Source is not null)
                {
                    spc.AddSource(output.HintName, output.Source);
                }
            }
        });

        var diagnostics = outputs.Select((outputs, _) => outputs.SelectMany(output => output.Diagnostics).Distinct().ToImmutableEquatableArray());
        context.RegisterSourceOutput(diagnostics.Combine(context.CompilationProvider), (spc, input) =>
        {
            if (input.Left.Length == 0)
                return;

            var trees = new Dictionary<string, SyntaxTree?>(StringComparer.Ordinal);
            foreach (var tree in input.Right.SyntaxTrees)
            {
                trees[tree.FilePath] = trees.ContainsKey(tree.FilePath) ? null : tree;
            }

            foreach (var diagnostic in input.Left)
            {
                spc.ReportDiagnostic(diagnostic.ToDiagnostic(trees));
            }
        });
    }

    private static ImmutableEquatableArray<ContextOutput> Deduplicate(ImmutableArray<ContextOutput?> contexts)
    {
        // A context is found once per partial declaration with the attribute
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<ContextOutput>();
        foreach (var output in contexts)
        {
            if (output is not null && keys.Add(output.Key))
            {
                result.Add(output);
            }
        }

        return result.ToImmutableEquatableArray();
    }

    private static ContextOutput? CreateContextOutput(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        if (context.TargetSymbol is not INamedTypeSymbol contextSymbol)
            return null;

        var compilation = context.SemanticModel.Compilation;
        var key = contextSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var diagnostics = new List<DiagnosticInfo>();
        var location = contextSymbol.Locations.FirstOrDefault();

        var knownTypes = KnownTypes.Get(compilation);
        var baseContext = knownTypes.CsvSerializerContext;
        if (baseContext is null || !InheritsFrom(contextSymbol, baseContext))
        {
            diagnostics.Add(DiagnosticInfo.Create(ContextMustDeriveFromCsvSerializerContext, location, contextSymbol.Name));
            return new ContextOutput(key, null, null, diagnostics.ToImmutableEquatableArray());
        }

        if (!IsPartial(contextSymbol, cancellationToken))
        {
            diagnostics.Add(DiagnosticInfo.Create(ContextMustBePartial, location, contextSymbol.Name));
            return new ContextOutput(key, null, null, diagnostics.ToImmutableEquatableArray());
        }

        if (contextSymbol.IsGenericType || HasGenericContainingType(contextSymbol))
        {
            diagnostics.Add(DiagnosticInfo.Create(ContextMustNotBeGeneric, location, contextSymbol.Name));
            return new ContextOutput(key, null, null, diagnostics.ToImmutableEquatableArray());
        }

        var emitter = new ContextEmitter(compilation, knownTypes, contextSymbol, diagnostics, cancellationToken);
        var source = emitter.Emit();
        var hintName = (key.StartsWith("global::", StringComparison.Ordinal) ? key.Substring("global::".Length) : key).Replace('<', '_').Replace('>', '_').Replace("@", "", StringComparison.Ordinal) + ".g.cs";
        return new ContextOutput(key, hintName, source, diagnostics.ToImmutableEquatableArray());
    }

    private static bool InheritsFrom(INamedTypeSymbol type, INamedTypeSymbol baseType)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
                return true;
        }

        return false;
    }

    private static bool IsPartial(INamedTypeSymbol type, CancellationToken cancellationToken)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            foreach (var reference in current.DeclaringSyntaxReferences)
            {
                if (reference.GetSyntax(cancellationToken) is TypeDeclarationSyntax declaration && !declaration.Modifiers.Any(SyntaxKind.PartialKeyword))
                    return false;
            }
        }

        return true;
    }

    private static bool HasGenericContainingType(INamedTypeSymbol type)
    {
        for (var current = type.ContainingType; current is not null; current = current.ContainingType)
        {
            if (current.IsGenericType)
                return true;
        }

        return false;
    }

    internal static string Fqn(ITypeSymbol type) => type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

    internal static string Literal(string? value) => value is null ? "null" : SymbolDisplay.FormatLiteral(value, quote: true);

    internal static string Literal(int value) => value.ToString(CultureInfo.InvariantCulture);

    internal static bool IsBuiltIn(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            return IsBuiltIn(nullable.TypeArguments[0]);

        return BuiltInTypes.Contains(Fqn(type));
    }

    private sealed record ContextOutput(string Key, string? HintName, string? Source, ImmutableEquatableArray<DiagnosticInfo> Diagnostics);

    internal sealed record LocationInfo(string FilePath, TextSpan TextSpan, LinePositionSpan LineSpan)
    {
        public static LocationInfo? Create(Location? location)
            => location is { SourceTree: { } tree } ? new LocationInfo(tree.FilePath, location.SourceSpan, location.GetLineSpan().Span) : null;

        public Location ToLocation(Dictionary<string, SyntaxTree?> trees)
            => trees.TryGetValue(FilePath, out var tree) && tree is not null ? Location.Create(tree, TextSpan) : Location.Create(FilePath, TextSpan, LineSpan);
    }

    internal sealed record DiagnosticInfo(DiagnosticDescriptor Descriptor, LocationInfo? Location, ImmutableEquatableArray<string> Arguments)
    {
        public static DiagnosticInfo Create(DiagnosticDescriptor descriptor, Location? location, params object?[] arguments)
            => new(descriptor, LocationInfo.Create(location), arguments.Select(argument => argument?.ToString() ?? string.Empty).ToImmutableEquatableArray());

        public Diagnostic ToDiagnostic(Dictionary<string, SyntaxTree?> trees) => Diagnostic.Create(Descriptor, Location?.ToLocation(trees), [.. Arguments]);
    }

    private sealed class ContextEmitter
    {
        private readonly Compilation _compilation;
        private readonly KnownTypes _knownTypes;
        private readonly INamedTypeSymbol _context;
        private readonly List<DiagnosticInfo> _diagnostics;
        private readonly CancellationToken _cancellationToken;
        private readonly StringBuilder _accessors = new();
        private readonly INamedTypeSymbol? _converterBase;
        private readonly INamedTypeSymbol? _converterOfT;
        private readonly INamedTypeSymbol? _converterFactory;
        private readonly INamedTypeSymbol? _spanParsable;
        private readonly INamedTypeSymbol? _spanFormattable;
        private readonly INamedTypeSymbol? _utf8SpanParsable;
        private readonly INamedTypeSymbol? _utf8SpanFormattable;
        private readonly string _extern;
        private string _accessorPrefix = "__";
        private int _accessorIndex;
        private bool _includeFields;
        private readonly List<INamedTypeSymbol> _optionsConverters = [];

        public ContextEmitter(Compilation compilation, KnownTypes knownTypes, INamedTypeSymbol context, List<DiagnosticInfo> diagnostics, CancellationToken cancellationToken)
        {
            _compilation = compilation;
            _knownTypes = knownTypes;
            _context = context;
            _diagnostics = diagnostics;
            _cancellationToken = cancellationToken;
            _converterBase = knownTypes.CsvConverter;
            _converterOfT = knownTypes.CsvConverterOfT;
            _converterFactory = knownTypes.CsvConverterFactory;
            _spanParsable = knownTypes.ISpanParsableOfT;
            _spanFormattable = knownTypes.ISpanFormattable;
            _utf8SpanParsable = knownTypes.IUtf8SpanParsableOfT;
            _utf8SpanFormattable = knownTypes.IUtf8SpanFormattable;

            // Under the updated memory safety rules, an extern member must be marked safe or unsafe, and older language versions reject both
            _extern = context.DeclaringSyntaxReferences.FirstOrDefault()?.SyntaxTree.Options.Features.ContainsKey("updated-memory-safety-rules") == true ? "safe extern " : "extern ";
        }

        public string Emit()
        {
            var contextName = _context.Name;
            var contextFqn = Fqn(_context);
            var location = _context.Locations.FirstOrDefault();

            var optionsCode = new StringBuilder();
            optionsCode.Append("new ").Append(Global).Append(".CsvSerializerOptions");
            var optionsAttribute = _context.GetAttributes().FirstOrDefault(a => KnownTypes.IsType(a.AttributeClass, _knownTypes.CsvSourceGenerationOptionsAttribute));
            var optionAssignments = new List<string>();
            if (optionsAttribute is not null)
            {
                foreach (var argument in optionsAttribute.NamedArguments)
                {
                    if (argument.Value.Kind is TypedConstantKind.Array)
                    {
                        if (argument.Key == "Converters" && !argument.Value.IsNull)
                        {
                            AddOptionsConverters(argument.Value.Values, optionAssignments, optionsAttribute.ApplicationSyntaxReference?.GetSyntax(_cancellationToken).GetLocation() ?? location);
                        }

                        continue;
                    }

                    var value = argument.Value.Value;
                    switch (argument.Key)
                    {
                        case "Separator" when value is char separator:
                            optionAssignments.Add("Separator = " + SymbolDisplay.FormatLiteral(separator, quote: true));
                            break;

                        // The arguments of an attribute cannot be a char?
                        case "Quote" or "CommentCharacter" when value is char character:
                            optionAssignments.Add(argument.Key + " = " + (character == '\0' ? "null" : SymbolDisplay.FormatLiteral(character, quote: true)));
                            break;
                        case "HasHeaderRow" or "ValidateColumnCount" or "EscapeFormulas" or "Strict" or "PropertyNameCaseInsensitive" or "PoolStrings" when value is bool boolean:
                            optionAssignments.Add(argument.Key + " = " + (boolean ? "true" : "false"));
                            break;
                        case "BufferSize" or "MaxRowLength" or "MaxColumnCount" or "MaxPooledStringLength" or "MaxDegreeOfParallelism" when value is int number:
                            optionAssignments.Add(argument.Key + " = " + Literal(number));
                            break;
                        case "Trim" when value is int trim:
                            optionAssignments.Add("Trim = (" + CsvNamespace + ".CsvTrimOptions)(" + Literal(trim) + ")");
                            break;
                        case "QuoteMode" when value is int quoteMode:
                            optionAssignments.Add("QuoteMode = (" + CsvNamespace + ".CsvQuoteMode)(" + Literal(quoteMode) + ")");
                            break;
                        case "NewLine" when value is string newLine:
                            optionAssignments.Add("NewLine = " + Literal(newLine));
                            break;
                        case "IncludeFields" when value is bool includeFields:
                            _includeFields = includeFields;
                            optionAssignments.Add("IncludeFields = " + (includeFields ? "true" : "false"));
                            break;
                        case "PropertyNamingPolicy" when value is int policy && GetNamingPolicyName(policy) is { } policyName:
                            optionAssignments.Add("PropertyNamingPolicy = " + Global + ".CsvNamingPolicy." + policyName);
                            break;
                        case "MissingColumnHandling" when value is int missing:
                            optionAssignments.Add("MissingColumnHandling = (" + Global + ".CsvMissingColumnHandling)(" + Literal(missing) + ")");
                            break;
                        case "UnmappedColumnHandling" when value is int unmapped:
                            optionAssignments.Add("UnmappedColumnHandling = (" + Global + ".CsvUnmappedColumnHandling)(" + Literal(unmapped) + ")");
                            break;
                    }
                }
            }

            optionsCode.Append(optionAssignments.Count == 0 ? "()" : "() { " + string.Join(", ", optionAssignments) + " }");

            var types = new List<(string PropertyName, string TypeFqn, string Method)>();
            var methods = new StringBuilder();
            var propertyNames = new HashSet<string>(StringComparer.Ordinal);
            var memberNames = _context.GetAttributes()
                .Where(attribute => KnownTypes.IsType(attribute.AttributeClass, _knownTypes.CsvSerializableAttribute))
                .SelectMany(attribute => attribute.ConstructorArguments.Select(argument => (argument.Value as ITypeSymbol)?.Name).Concat(attribute.NamedArguments.Select(argument => argument.Value.Value as string)))
                .Concat(_context.GetMembers().Select(member => member.Name))
                .OfType<string>()
                .ToArray();
            var methodPrefix = GetUnusedPrefix("Create_", memberNames);
            _accessorPrefix = GetUnusedPrefix("__", memberNames);
            var typeIndex = 0;
            foreach (var attribute in _context.GetAttributes())
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (!KnownTypes.IsType(attribute.AttributeClass, _knownTypes.CsvSerializableAttribute))
                    continue;

                if (attribute.ConstructorArguments.Length != 1 || attribute.ConstructorArguments[0].Value is not ITypeSymbol type)
                    continue;

                var attributeLocation = attribute.ApplicationSyntaxReference?.GetSyntax(_cancellationToken).GetLocation() ?? location;
                var propertyName = attribute.NamedArguments.FirstOrDefault(a => a.Key == "TypeInfoPropertyName").Value.Value as string;
                if ((propertyName is not null && !SyntaxFacts.IsValidIdentifier(propertyName)) || IsMemberName(propertyName ?? type.Name))
                {
                    _diagnostics.Add(DiagnosticInfo.Create(InvalidTypeInfoPropertyName, attributeLocation, contextName, propertyName ?? type.Name));
                    continue;
                }

                propertyName ??= type.Name;
                if (!propertyNames.Add(propertyName))
                {
                    _diagnostics.Add(DiagnosticInfo.Create(DuplicateTypeInfoPropertyName, attributeLocation, contextName, propertyName));
                    continue;
                }

                var methodName = methodPrefix + typeIndex.ToString(CultureInfo.InvariantCulture) + "_" + propertyName;
                typeIndex++;
                var method = EmitType(type, methodName, attributeLocation);
                if (method is null)
                    continue;

                methods.Append(method);
                types.Add((propertyName, Fqn(type), methodName));
            }

            var sb = new StringBuilder();
            sb.AppendLine("// <auto-generated/>");
            sb.AppendLine("#nullable disable");
            sb.AppendLine("#pragma warning disable CS0612, CS0618 // Obsolete members");
            sb.AppendLine();
            var hasNamespace = !_context.ContainingNamespace.IsGlobalNamespace;
            if (hasNamespace)
            {
                sb.Append("namespace ").Append(_context.ContainingNamespace.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted))).AppendLine();
                sb.AppendLine("{");
            }

            var containingTypes = new List<INamedTypeSymbol>();
            for (var current = _context.ContainingType; current is not null; current = current.ContainingType)
            {
                containingTypes.Insert(0, current);
            }

            foreach (var containingType in containingTypes)
            {
                sb.Append("partial ").Append(GetTypeKeyword(containingType)).Append(' ').Append(EscapeIdentifier(containingType.Name)).AppendLine();
                sb.AppendLine("{");
            }

            sb.Append("partial class ").Append(EscapeIdentifier(contextName)).AppendLine();
            sb.AppendLine("{");
            // A static initializer creates one instance even when several threads get it first, so the metadata of the default context is shared
            sb.AppendLine("    /// <summary>Gets the default instance of the context, with the options of its CsvSourceGenerationOptionsAttribute.</summary>");
            sb.Append("    public static ").Append(contextFqn).Append(" Default { get; } = new ").Append(contextFqn).AppendLine("(CreateDefaultOptions());");
            sb.AppendLine();
            sb.AppendLine("    /// <summary>Initializes a new instance of the context with the default options.</summary>");
            sb.Append("    public ").Append(EscapeIdentifier(contextName)).AppendLine("()");
            sb.AppendLine("        : base(null)");
            sb.AppendLine("    {");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine("    /// <summary>Initializes a new instance of the context with the specified options.</summary>");
            sb.Append("    public ").Append(EscapeIdentifier(contextName)).Append('(').Append(Global).AppendLine(".CsvSerializerOptions options)");
            sb.AppendLine("        : base(options)");
            sb.AppendLine("    {");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.Append("    private static ").Append(Global).Append(".CsvSerializerOptions CreateDefaultOptions() => ").Append(optionsCode).AppendLine(";");
            foreach (var (propertyName, typeFqn, _) in types)
            {
                sb.AppendLine();

                // A cref names a generic type by its type parameters: it cannot have type arguments, such as List{int}
                var summary = typeFqn.IndexOfAny(['<', '(', '?']) >= 0
                    ? "<c>" + typeFqn.Replace("global::", "", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal) + "</c>"
                    : "<see cref=\"" + typeFqn + "\"/>";
                sb.Append("    /// <summary>Gets the metadata of ").Append(summary).AppendLine(".</summary>");
                sb.Append(HidesInheritedMember(propertyName) ? "    public new " : "    public ").Append(Metadata).Append(".CsvTypeInfo<").Append(typeFqn).Append("> ").Append(EscapeIdentifier(propertyName)).Append(" => GetOrCreateTypeInfo<").Append(typeFqn).AppendLine(">();");
            }

            sb.AppendLine();
            sb.AppendLine("    /// <inheritdoc/>");
            sb.Append("    public override ").Append(Metadata).Append(".CsvTypeInfo GetTypeInfo(global::System.Type type, ").Append(Global).AppendLine(".CsvSerializerOptions options)");
            sb.AppendLine("    {");
            foreach (var (_, typeFqn, methodName) in types)
            {
                sb.Append("        if (type == typeof(").Append(typeFqn).Append(")) return ").Append(methodName).AppendLine("(options);");
            }

            sb.AppendLine("        return null;");
            sb.AppendLine("    }");
            sb.Append(methods);
            sb.Append(_accessors);
            sb.AppendLine("}");
            for (var i = 0; i < containingTypes.Count; i++)
            {
                sb.AppendLine("}");
            }

            if (hasNamespace)
            {
                sb.AppendLine("}");
            }

            return sb.ToString();
        }

        private void AddOptionsConverters(ImmutableArray<TypedConstant> values, List<string> optionAssignments, Location? location)
        {
            foreach (var value in values)
            {
                if (value.Value is INamedTypeSymbol converterType && IsValidConverter(converterType) && _compilation.IsSymbolAccessibleWithin(converterType, _context))
                {
                    _optionsConverters.Add(converterType);
                }
                else
                {
                    _diagnostics.Add(DiagnosticInfo.Create(InvalidConverter, location, (value.Value as ITypeSymbol)?.ToDisplayString() ?? "null", _context.ToDisplayString()));
                }
            }

            if (_optionsConverters.Count > 0)
            {
                optionAssignments.Add("Converters = new " + Global + ".CsvConverter[] { " + string.Join(", ", _optionsConverters.Select(converter => "new " + Fqn(converter) + "()")) + " }");
            }
        }

        // The members the generator adds to the context, the name of the context, which no member of it can have, and the other members of the context
        private bool IsMemberName(string name) => name is "Default" or "CreateDefaultOptions" or "GetTypeInfo" || name == _context.Name || !_context.GetMembers(name).IsEmpty;

        // The property hides the members of the base types that have its name, such as CsvSerializerContext.Options, except the generic ones
        private bool HidesInheritedMember(string name)
        {
            for (var current = _context.BaseType; current is not null; current = current.BaseType)
            {
                if (current.GetMembers(name).Any(member => member is not (IMethodSymbol { Arity: > 0 } or INamedTypeSymbol { Arity: > 0 }) && _compilation.IsSymbolAccessibleWithin(member, _context)))
                    return true;
            }

            return false;
        }

        // The names of the generated methods start with the prefix: no other member of the context has such a name
        private static string GetUnusedPrefix(string prefix, IEnumerable<string> names)
        {
            while (names.Any(name => name.StartsWith(prefix, StringComparison.Ordinal)))
            {
                prefix += "_";
            }

            return prefix;
        }

        private static string GetTypeKeyword(INamedTypeSymbol type)
        {
            if (type.IsRecord)
                return type.IsValueType ? "record struct" : "record";

            return type.TypeKind switch
            {
                TypeKind.Struct => "struct",
                TypeKind.Interface => "interface",
                _ => "class",
            };
        }

        private static string? GetNamingPolicyName(int value) => value switch
        {
            1 => "CamelCase",
            2 => "SnakeCaseLower",
            3 => "SnakeCaseUpper",
            4 => "KebabCaseLower",
            5 => "KebabCaseUpper",
            6 => "PascalCase",
            _ => null,
        };

        private string? EmitType(ITypeSymbol type, string methodName, Location? location)
        {
            var typeName = type.ToDisplayString();
            if (type is not INamedTypeSymbol namedType || type.IsAbstract || type.TypeKind is not (TypeKind.Class or TypeKind.Struct) || namedType.IsUnboundGenericType || type.IsRefLikeType || ContainsTypeParameters(namedType))
            {
                _diagnostics.Add(DiagnosticInfo.Create(TypeNotSupported, location, typeName, "it must be a concrete class or struct"));
                return null;
            }

            if (!_compilation.IsSymbolAccessibleWithin(type, _context))
            {
                _diagnostics.Add(DiagnosticInfo.Create(TypeNotSupported, location, typeName, "it is not accessible from the context"));
                return null;
            }

            // The columns of the fields depend on the options the context is created with, as with reflection. The fields also change which members the
            // constructor parameters match, and hide the members of the base types: the metadata is generated for both cases.
            if (!GetOptionalFields(namedType).Any())
                return EmitType(namedType, methodName, _includeFields, location);

            var method = EmitType(namedType, methodName + (_includeFields ? "_WithFields" : "_WithoutFields"), _includeFields, location);
            if (method is null)
                return null;

            // The other case is not the one the context asks for: what cannot be generated is an error only when it is used
            var diagnosticCount = _diagnostics.Count;
            var accessorsLength = _accessors.Length;
            string? otherMethod = null;
            if (_includeFields || !GetOptionalFields(namedType).Any(IsUnusable))
            {
                otherMethod = EmitType(namedType, methodName + (_includeFields ? "_WithoutFields" : "_WithFields"), !_includeFields, location);
            }

            _diagnostics.RemoveRange(diagnosticCount, _diagnostics.Count - diagnosticCount);
            var otherCall = methodName + (_includeFields ? "_WithoutFields(options)" : "_WithFields(options)");
            if (otherMethod is null)
            {
                _accessors.Length = accessorsLength;
                otherCall = "throw new global::System.NotSupportedException(" + Literal($"The generated metadata of '{typeName}' does not support this value of CsvSerializerOptions.IncludeFields. Set CsvSourceGenerationOptionsAttribute.IncludeFields to the same value to report the reason when building.") + ")";
            }

            var typeFqn = Fqn(type);
            var body = new StringBuilder();
            body.AppendLine();
            body.Append("    private static ").Append(Metadata).Append(".CsvTypeInfo<").Append(typeFqn).Append("> ").Append(methodName).Append('(').Append(Global).AppendLine(".CsvSerializerOptions options)");
            body.Append("        => ");
            if (_includeFields)
            {
                body.Append("options.IncludeFields ? ").Append(methodName).Append("_WithFields(options) : ");
            }
            else
            {
                body.Append("!options.IncludeFields ? ").Append(methodName).Append("_WithoutFields(options) : ");
            }

            body.Append(otherCall).AppendLine(";");
            return body.ToString() + method + otherMethod;
        }

        // A field the generated code cannot use without breaking the build, when the project did not ask for the fields
        private static bool IsUnusable(IFieldSymbol field) => IsObsoleteOrExperimental(field) || IsObsoleteOrExperimental(field.Type) || IsArrayOfPointers(field.Type);

        // Matched by name: an assembly can declare its own copy of these attributes
        private static bool IsObsoleteOrExperimental(ISymbol symbol)
            => symbol.GetAttributes().Any(a => KnownTypes.IsTopLevelType(a.AttributeClass, "System.Diagnostics.CodeAnalysis", "ExperimentalAttribute")
                || (KnownTypes.IsTopLevelType(a.AttributeClass, "System", "ObsoleteAttribute") && a.ConstructorArguments.Any(argument => argument.Value is true)));

        private static bool IsArrayOfPointers(ITypeSymbol type)
            => type is IArrayTypeSymbol array && (array.ElementType.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer || IsArrayOfPointers(array.ElementType));

        // The public fields that are columns only when CsvSerializerOptions.IncludeFields is true
        private IEnumerable<IFieldSymbol> GetOptionalFields(INamedTypeSymbol type)
        {
            for (var current = type; current is not null && current.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); current = current.BaseType)
            {
                foreach (var field in current.GetMembers().OfType<IFieldSymbol>())
                {
                    if (!field.IsStatic && !field.IsConst && !field.IsImplicitlyDeclared && field.DeclaredAccessibility is Accessibility.Public && field.RefKind is RefKind.None
                        && !field.Type.IsRefLikeType && field.Type.TypeKind is not (TypeKind.Pointer or TypeKind.FunctionPointer)
                        && !HasAttribute(field, _knownTypes.CsvIncludeAttribute) && !HasAttribute(field, _knownTypes.CsvIgnoreAttribute))
                    {
                        yield return field;
                    }
                }
            }
        }

        private string? EmitType(INamedTypeSymbol namedType, string methodName, bool includeFields, Location? location)
        {
            var typeName = namedType.ToDisplayString();
            var isGeneric = namedType.IsGenericType;
            var typeFqn = Fqn(namedType);
            var isValueType = namedType.IsValueType;
            var members = GetMembers(namedType, includeFields);

            // Constructor
            if (!TrySelectConstructor(namedType, out var constructor, out var error))
            {
                _diagnostics.Add(DiagnosticInfo.Create(TypeNotSupported, location, typeName, error));
                return null;
            }

            var parameters = constructor?.Parameters ?? ImmutableArray<IParameterSymbol>.Empty;
            if (!TryMatchParameters(parameters, members, out var parameterMembers, out error))
            {
                _diagnostics.Add(DiagnosticInfo.Create(TypeNotSupported, location, typeName, error));
                return null;
            }

            var body = new StringBuilder();
            body.AppendLine();
            body.Append("    private static ").Append(Metadata).Append(".CsvTypeInfo<").Append(typeFqn).Append("> ").Append(methodName).Append('(').Append(Global).AppendLine(".CsvSerializerOptions options)");
            body.AppendLine("    {");
            body.Append("        var properties = new ").Append(Metadata).AppendLine(".CsvPropertyInfo[]");
            body.AppendLine("        {");

            var readerStatements = new StringBuilder();
            var columnNames = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < members.Count; i++)
            {
                var parameterIndex = Array.IndexOf(parameterMembers, i);
                var property = EmitProperty(namedType, typeFqn, members[i], parameterIndex, location, out var setterBody);
                if (property is null)
                    return null;

                body.Append(property);
                if (setterBody is not null)
                {
                    // Each statement is in its own block, so that each value is named "value", as in the setter
                    readerStatements.Append("        { if (values.TryRead<").Append(Fqn(members[i].Type)).Append(">(").Append(Literal(i)).Append(", out var value)) ").Append(setterBody).AppendLine("; }");
                }

                CheckDuplicateColumnName(typeName, members[i], columnNames, location);
            }

            for (var i = 0; i < parameters.Length; i++)
            {
                if (parameterMembers[i] >= 0)
                    continue;

                var parameter = parameters[i];
                var member = new MemberData(parameter.Name, parameter.Type, Symbol: null, Include: false);
                var property = EmitProperty(namedType, typeFqn, member, i, location, out _);
                if (property is null)
                    return null;

                body.Append(property);
            }

            body.AppendLine("        };");

            body.Append("        return ").Append(Metadata).Append(".CsvMetadataServices.CreateObjectInfo(options, new ").Append(Metadata).Append(".CsvObjectInfoValues<").Append(typeFqn).AppendLine(">");
            body.AppendLine("        {");
            if (constructor is not null)
            {
                var needsAccessor = !_compilation.IsSymbolAccessibleWithin(constructor, _context) || (HasRequiredMembers(namedType) && !SetsRequiredMembers(constructor));
                string creation;
                if (needsAccessor)
                {
                    if (isGeneric)
                    {
                        _diagnostics.Add(DiagnosticInfo.Create(TypeNotSupported, location, typeName, "the constructor of a generic type must be accessible and must set the required members"));
                        return null;
                    }

                    var accessorName = NewAccessorName("Create");
                    _accessors.AppendLine();
                    _accessors.AppendLine("    [global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Constructor)]");
                    _accessors.Append("    private static ").Append(_extern).Append(typeFqn).Append(' ').Append(accessorName).Append('(');
                    _accessors.Append(string.Join(", ", parameters.Select((p, index) => Fqn(p.Type) + " p" + index.ToString(CultureInfo.InvariantCulture))));
                    _accessors.AppendLine(");");
                    creation = accessorName + "(";
                }
                else
                {
                    creation = "new " + typeFqn + "(";
                }

                if (parameters.Length == 0)
                {
                    body.Append("            ObjectCreator = () => ").Append(creation).AppendLine("),");
                }
                else
                {
                    body.Append("            ObjectWithParameterizedConstructorCreator = args => ").Append(creation);
                    // The values are read from typed slots: they are not boxed
                    body.Append(string.Join(", ", parameters.Select((p, index) => "args.GetValue<" + Fqn(p.Type) + ">(" + index.ToString(CultureInfo.InvariantCulture) + ")")));
                    body.AppendLine("),");
                    body.Append("            ConstructorParameters = new ").Append(Metadata).AppendLine(".CsvParameterInfoValues[]");
                    body.AppendLine("            {");
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        var parameter = parameters[i];
                        body.Append("                new ").Append(Metadata).Append(".CsvParameterInfoValues { Name = ").Append(Literal(parameter.Name));
                        body.Append(", ParameterType = typeof(").Append(Fqn(parameter.Type)).Append("), Position = ").Append(Literal(i));
                        if (parameter.HasExplicitDefaultValue)
                        {
                            body.Append(", HasDefaultValue = true, DefaultValue = ").Append(FormatDefaultValue(parameter));
                        }

                        body.AppendLine(" },");
                    }

                    body.AppendLine("            },");
                }
            }
            else if (isValueType)
            {
                body.AppendLine("            ObjectCreator = () => default,");
            }

            body.AppendLine("            Properties = properties,");
            if (readerStatements.Length > 0)
            {
                body.Append("            MembersReader = ").Append(methodName).AppendLine("_Read,");
                body.Append("            Utf8MembersReader = ").Append(methodName).AppendLine("_ReadUtf8,");
            }

            body.AppendLine("        });");
            body.AppendLine("    }");

            // The members readers convert and set the members without a virtual call: see CsvObjectInfoValues<T>.MembersReader. The same statements read
            // UTF-16 and UTF-8 values.
            if (readerStatements.Length > 0)
            {
                foreach (var (suffix, values) in new[] { ("_Read", "CsvMemberValues"), ("_ReadUtf8", "Utf8CsvMemberValues") })
                {
                    body.AppendLine();
                    body.Append("    private static void ").Append(methodName).Append(suffix).Append("(ref ").Append(typeFqn).Append(" obj, ref ").Append(Metadata).Append('.').Append(values).Append('<').Append(typeFqn).AppendLine("> values)");
                    body.AppendLine("    {");
                    body.Append(readerStatements);
                    body.AppendLine("    }");
                }
            }

            return body.ToString();
        }

        // The index of the member of each parameter, or -1. A member has the type of the parameter, and its exact name or its name with another case. The
        // reflection-based metadata uses the same rules.
        private static bool TryMatchParameters(ImmutableArray<IParameterSymbol> parameters, List<MemberData> members, out int[] result, out string error)
        {
            error = "";
            var exactMatches = parameters.Select(parameter => members.FindIndex(member => member.Name == parameter.Name && SymbolEqualityComparer.Default.Equals(member.Type, parameter.Type))).ToArray();
            result = exactMatches.ToArray();
            for (var i = 0; i < parameters.Length; i++)
            {
                if (exactMatches[i] >= 0)
                    continue;

                // The member whose exact name is the name of another parameter is the member of that parameter
                var parameter = parameters[i];
                for (var j = 0; j < members.Count; j++)
                {
                    if (!string.Equals(members[j].Name, parameter.Name, StringComparison.OrdinalIgnoreCase) || !SymbolEqualityComparer.Default.Equals(members[j].Type, parameter.Type) || Array.IndexOf(exactMatches, j) >= 0)
                        continue;

                    if (result[i] >= 0)
                    {
                        error = $"its constructor parameter '{parameter.Name}' matches the members '{members[result[i]].Name}' and '{members[j].Name}': use the exact name of the member";
                        return false;
                    }

                    var other = Array.IndexOf(result, j);
                    if (other >= 0)
                    {
                        error = $"its constructor parameters '{parameters[other].Name}' and '{parameter.Name}' match the member '{members[j].Name}': use the exact name of the member";
                        return false;
                    }

                    result[i] = j;
                }
            }

            return true;
        }

        private static string FormatDefaultValue(IParameterSymbol parameter)
        {
            var type = Fqn(parameter.Type);
            var value = parameter.ExplicitDefaultValue;
            if (value is null)
                return "(object)default(" + type + ")";

            var literal = value switch
            {
                string s => SymbolDisplay.FormatLiteral(s, quote: true),
                char c => SymbolDisplay.FormatLiteral(c, quote: true),
                bool b => b ? "true" : "false",
                float f => FormatFloatingPoint(f, "float", f.ToString("G9", CultureInfo.InvariantCulture) + "F", "-0F"),
                double d => FormatFloatingPoint(d, "double", d.ToString("G17", CultureInfo.InvariantCulture) + "D", "-0D"),
                decimal m => m.ToString(CultureInfo.InvariantCulture) + "M",
                // The literal has the type of the value, which a parameter of type 'object' keeps
                sbyte i => "(sbyte)(" + i.ToString(CultureInfo.InvariantCulture) + ")",
                byte i => "(byte)" + i.ToString(CultureInfo.InvariantCulture),
                short i => "(short)(" + i.ToString(CultureInfo.InvariantCulture) + ")",
                ushort i => "(ushort)" + i.ToString(CultureInfo.InvariantCulture),
                uint i => i.ToString(CultureInfo.InvariantCulture) + "U",
                long i => i.ToString(CultureInfo.InvariantCulture) + "L",
                ulong i => i.ToString(CultureInfo.InvariantCulture) + "UL",
                DateTime d => "new global::System.DateTime(" + d.Ticks.ToString(CultureInfo.InvariantCulture) + "L)",
                _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "default",
            };

            if (parameter.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            {
                type = Fqn(nullable.TypeArguments[0]);
            }

            return "(object)(" + type + ")(" + literal + ")";
        }

        // NaN and the infinities have no literal. .NET Framework, which runs the generator in Visual Studio, does not write the sign of a negative zero.
        private static string FormatFloatingPoint(double value, string type, string literal, string negativeZero)
        {
            if (double.IsNaN(value))
                return type + ".NaN";

            if (double.IsInfinity(value))
                return type + (value > 0 ? ".PositiveInfinity" : ".NegativeInfinity");

            return BitConverter.DoubleToInt64Bits(value) == long.MinValue ? negativeZero : literal;
        }

        private static bool ContainsTypeParameters(INamedTypeSymbol type)
        {
            foreach (var argument in type.TypeArguments)
            {
                if (argument is ITypeParameterSymbol || (argument is INamedTypeSymbol named && ContainsTypeParameters(named)))
                    return true;
            }

            return type.ContainingType is not null && ContainsTypeParameters(type.ContainingType);
        }

        private static bool HasRequiredMembers(INamedTypeSymbol type)
        {
            for (var current = type; current is not null; current = current.BaseType)
            {
                foreach (var member in current.GetMembers().OrderBy(m => m is IFieldSymbol ? 1 : 0))
                {
                    if (member is IPropertySymbol { IsRequired: true } or IFieldSymbol { IsRequired: true })
                        return true;
                }
            }

            return false;
        }

        // Matched by name: an assembly can declare its own copy of the attribute
        private static bool SetsRequiredMembers(IMethodSymbol constructor)
            => constructor.GetAttributes().Any(a => KnownTypes.IsTopLevelType(a.AttributeClass, "System.Diagnostics.CodeAnalysis", "SetsRequiredMembersAttribute"));

        private bool TrySelectConstructor(INamedTypeSymbol type, out IMethodSymbol? constructor, out string error)
        {
            error = "";
            var constructors = type.InstanceConstructors.Where(c => !(type.IsValueType && c.IsImplicitlyDeclared)).ToArray();
            var annotated = constructors.Where(c => HasAttribute(c, _knownTypes.CsvConstructorAttribute)).ToArray();
            if (annotated.Length > 1)
            {
                constructor = null;
                error = "it has more than one constructor with CsvConstructorAttribute";
                return false;
            }

            if (annotated.Length == 1)
            {
                constructor = annotated[0];
                return true;
            }

            var publicConstructors = constructors.Where(c => c.DeclaredAccessibility == Accessibility.Public).ToArray();
            constructor = publicConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
            if (constructor is not null)
                return true;

            if (type.IsValueType)
                return true;

            if (publicConstructors.Length == 1)
            {
                constructor = publicConstructors[0];
                return true;
            }

            error = "it has no public parameterless constructor and more than one public constructor: use CsvConstructorAttribute to select one";
            return false;
        }

        private static bool HasAttribute(ISymbol symbol, INamedTypeSymbol? attributeType) => GetAttribute(symbol, attributeType) is not null;

        // A property has the attributes of the properties it overrides, as with reflection
        private static AttributeData? GetAttribute(ISymbol? symbol, INamedTypeSymbol? attributeType)
        {
            if (attributeType is null)
                return null;

            for (var current = symbol; current is not null; current = (current as IPropertySymbol)?.OverriddenProperty)
            {
                var attribute = current.GetAttributes().FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, attributeType));
                if (attribute is not null)
                    return attribute;
            }

            return null;
        }

        private List<MemberData> GetMembers(INamedTypeSymbol type, bool includeFields)
        {
            var hierarchy = new List<INamedTypeSymbol>();
            for (var current = type; current is not null && current.SpecialType is not (SpecialType.System_Object or SpecialType.System_ValueType); current = current.BaseType)
            {
                hierarchy.Insert(0, current);
            }

            var result = new List<MemberData>();
            foreach (var current in hierarchy)
            {
                foreach (var member in current.GetMembers().OrderBy(m => m is IFieldSymbol ? 1 : 0))
                {
                    if (member.IsStatic || member.IsImplicitlyDeclared)
                        continue;

                    if (HasAttribute(member, _knownTypes.CsvIgnoreAttribute))
                    {
                        // The property of the base type would call the accessors of the ignored property
                        for (var overridden = (member as IPropertySymbol)?.OverriddenProperty; overridden is not null; overridden = overridden.OverriddenProperty)
                        {
                            result.RemoveAll(m => SymbolEqualityComparer.Default.Equals(m.Symbol, overridden));
                        }

                        continue;
                    }

                    var include = HasAttribute(member, _knownTypes.CsvIncludeAttribute);
                    ITypeSymbol memberType;
                    switch (member)
                    {
                        case IPropertySymbol property:
                            if (property.IsIndexer || property.RefKind is not RefKind.None)
                                continue;

                            var isPublic = property.GetMethod?.DeclaredAccessibility == Accessibility.Public || property.SetMethod?.DeclaredAccessibility == Accessibility.Public;
                            if (!isPublic && !include)
                                continue;

                            memberType = property.Type;
                            break;

                        case IFieldSymbol field:
                            if (field.IsConst || field.RefKind is not RefKind.None)
                                continue;

                            if (!(include || (field.DeclaredAccessibility == Accessibility.Public && includeFields)))
                                continue;

                            memberType = field.Type;
                            break;

                        default:
                            continue;
                    }

                    if (memberType.IsRefLikeType || memberType.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
                        continue;

                    var data = new MemberData(member.Name, memberType, member, include);
                    var existing = result.FindIndex(m => m.Name == member.Name);
                    if (existing >= 0)
                    {
                        result[existing] = data;
                    }
                    else
                    {
                        result.Add(data);
                    }
                }
            }

            return result;
        }

        private void CheckDuplicateColumnName(string typeName, MemberData member, HashSet<string> columnNames, Location? location)
        {
            var explicitName = GetAttribute(member.Symbol, _knownTypes.CsvPropertyNameAttribute)?.ConstructorArguments.FirstOrDefault().Value as string;
            if (explicitName is not null && !columnNames.Add(explicitName))
            {
                _diagnostics.Add(DiagnosticInfo.Create(DuplicateColumnName, location, typeName, explicitName));
            }
            else if (explicitName is null)
            {
                columnNames.Add(member.Name);
            }
        }

        // setterBody: the statement that sets the member to "value" in "obj", the body of the setter, or null when the member has no setter
        private string? EmitProperty(INamedTypeSymbol declaringType, string declaringFqn, MemberData member, int parameterIndex, Location? location, out string? setterBody)
        {
            setterBody = null;
            var valueFqn = Fqn(member.Type);
            var memberDisplayName = declaringType.ToDisplayString() + "." + member.Name;
            if (!_compilation.IsSymbolAccessibleWithin(member.Type, _context))
            {
                _diagnostics.Add(DiagnosticInfo.Create(MemberNotSupported, location, memberDisplayName, "its type is not accessible from the context"));
                return null;
            }

            // A member of a base type can be hidden by a member that is not a column, such as a field that is not included
            var target = IsHidden(declaringType, member) ? "((" + Fqn(member.Symbol!.ContainingType) + ")obj)." : "obj.";
            string? getter = null;
            string? setter = null;
            var isRequired = false;
            var refPrefix = declaringType.IsValueType ? "ref " : "";
            switch (member.Symbol)
            {
                case IPropertySymbol property:
                    isRequired = property.IsRequired;
                    if (property.GetMethod is { } getMethod && (getMethod.DeclaredAccessibility == Accessibility.Public || member.Include))
                    {
                        if (_compilation.IsSymbolAccessibleWithin(getMethod, _context))
                        {
                            getter = "obj => " + target + EscapeIdentifier(property.Name);
                        }
                        else if (!TryCreateMethodAccessor(property.ContainingType, getMethod.Name, valueFqn, [], out var accessorName, location, memberDisplayName))
                        {
                            return null;
                        }
                        else
                        {
                            getter = "obj => " + accessorName + "(" + refPrefix + "obj)";
                        }
                    }

                    if (parameterIndex < 0 && property.SetMethod is { } setMethod && (setMethod.DeclaredAccessibility == Accessibility.Public || member.Include))
                    {
                        if (!setMethod.IsInitOnly && _compilation.IsSymbolAccessibleWithin(setMethod, _context))
                        {
                            setterBody = target + EscapeIdentifier(property.Name) + " = value";
                        }
                        else if (!TryCreateMethodAccessor(property.ContainingType, setMethod.Name, "void", [valueFqn], out var accessorName, location, memberDisplayName))
                        {
                            return null;
                        }
                        else
                        {
                            setterBody = accessorName + "(" + refPrefix + "obj, value)";
                        }
                    }

                    break;

                case IFieldSymbol field:
                    isRequired = field.IsRequired;
                    var accessible = _compilation.IsSymbolAccessibleWithin(field, _context);
                    string? fieldAccessor = null;
                    if (!accessible && !TryCreateFieldAccessor(field, valueFqn, out fieldAccessor, location, memberDisplayName))
                        return null;

                    var fieldExpression = accessible ? target + EscapeIdentifier(field.Name) : fieldAccessor + "(" + refPrefix + "obj)";
                    getter = "obj => " + fieldExpression;
                    if (parameterIndex < 0 && !field.IsReadOnly)
                    {
                        setterBody = fieldExpression + " = value";
                    }

                    break;
            }

            if (setterBody is not null)
            {
                setter = "(ref " + declaringFqn + " obj, " + valueFqn + " value) => " + setterBody;
            }

            isRequired |= member.Symbol is not null && HasAttribute(member.Symbol, _knownTypes.CsvRequiredAttribute);

            var columnName = GetAttribute(member.Symbol, _knownTypes.CsvPropertyNameAttribute)?.ConstructorArguments.FirstOrDefault().Value as string;
            var order = GetAttribute(member.Symbol, _knownTypes.CsvPropertyOrderAttribute)?.ConstructorArguments.FirstOrDefault().Value as int?;
            var columnIndex = GetAttribute(member.Symbol, _knownTypes.CsvColumnIndexAttribute)?.ConstructorArguments.FirstOrDefault().Value as int?;
            var format = GetAttribute(member.Symbol, _knownTypes.CsvFormatAttribute)?.ConstructorArguments.FirstOrDefault().Value as string;

            string? converter = null;
            if (GetAttribute(member.Symbol, _knownTypes.CsvConverterAttribute) is { } converterAttribute)
            {
                if (converterAttribute.ConstructorArguments.FirstOrDefault().Value is not INamedTypeSymbol converterType || !IsValidConverter(converterType))
                {
                    _diagnostics.Add(DiagnosticInfo.Create(InvalidConverter, location, (converterAttribute.ConstructorArguments.FirstOrDefault().Value as ITypeSymbol)?.ToDisplayString() ?? "null", memberDisplayName));
                    return null;
                }

                converter = "new " + Fqn(converterType) + "()";
            }
            else if (!HasConverter(member.Type))
            {
                // The type can be declared in another assembly
                var memberLocation = member.Symbol?.Locations.FirstOrDefault(static symbolLocation => symbolLocation.IsInSource) ?? location;
                _diagnostics.Add(DiagnosticInfo.Create(NoConverter, memberLocation, memberDisplayName, member.Type.ToDisplayString()));
            }

            var sb = new StringBuilder();
            sb.Append("            ").Append(Metadata).Append(".CsvMetadataServices.CreatePropertyInfo(options, new ").Append(Metadata).Append(".CsvPropertyInfoValues<").Append(declaringFqn).Append(", ").Append(valueFqn).AppendLine(">");
            sb.AppendLine("            {");
            sb.Append("                MemberName = ").Append(Literal(member.Name)).AppendLine(",");
            if (columnName is not null)
            {
                sb.Append("                ColumnName = ").Append(Literal(columnName)).AppendLine(",");
            }

            if (order is { } orderValue)
            {
                sb.Append("                Order = ").Append(Literal(orderValue)).AppendLine(",");
            }

            if (columnIndex is { } indexValue)
            {
                sb.Append("                ColumnIndex = ").Append(Literal(indexValue)).AppendLine(",");
            }

            if (isRequired)
            {
                sb.AppendLine("                IsRequired = true,");
            }

            if (format is not null)
            {
                sb.Append("                Format = ").Append(Literal(format)).AppendLine(",");
            }

            if (getter is not null)
            {
                sb.Append("                Getter = ").Append(getter).AppendLine(",");
            }

            if (setter is not null)
            {
                sb.Append("                Setter = ").Append(setter).AppendLine(",");
            }

            if (converter is not null)
            {
                sb.Append("                Converter = ").Append(converter).AppendLine(",");
            }

            if (GetDefaultConverter(member.Type) is { } defaultConverter)
            {
                sb.Append("                DefaultConverter = ").Append(defaultConverter).AppendLine(",");
            }

            if (parameterIndex >= 0)
            {
                sb.Append("                ParameterIndex = ").Append(Literal(parameterIndex)).AppendLine(",");
            }

            sb.AppendLine("            }),");
            return sb.ToString();
        }

        private static bool IsHidden(INamedTypeSymbol type, MemberData member)
        {
            for (var current = type; member.Symbol is not null && current is not null && !SymbolEqualityComparer.Default.Equals(current, member.Symbol.ContainingType); current = current.BaseType)
            {
                if (current.GetMembers(member.Name).Any(m => !m.IsOverride))
                    return true;
            }

            return false;
        }

        private bool IsValidConverter(INamedTypeSymbol converterType)
        {
            if (converterType.IsAbstract || converterType.IsUnboundGenericType || ContainsTypeParameters(converterType))
                return false;

            if (_converterBase is null)
                return false;

            var isConverter = false;
            for (var current = converterType.BaseType; current is not null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, _converterOfT) || SymbolEqualityComparer.Default.Equals(current, _converterFactory))
                {
                    isConverter = true;
                    break;
                }
            }

            return isConverter && converterType.InstanceConstructors.Any(c => c.Parameters.Length == 0 && c.DeclaredAccessibility == Accessibility.Public);
        }

        // The converters added to the options at run time are not known
        private bool HasConverter(ITypeSymbol type)
        {
            if (IsBuiltIn(type) || _optionsConverters.Exists(converter => CanConvert(converter, type)))
                return true;

            // The converter of a nullable type calls the one of its underlying type
            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
                return HasConverter(nullable.TypeArguments[0]);

            return GetDefaultConverter(type) is not null;
        }

        private bool CanConvert(INamedTypeSymbol converterType, ITypeSymbol type)
        {
            for (var current = converterType.BaseType; current is not null; current = current.BaseType)
            {
                // The types that a factory converts are known at run time only
                if (SymbolEqualityComparer.Default.Equals(current, _converterFactory))
                    return true;

                if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, _converterOfT))
                    return SymbolEqualityComparer.Default.Equals(current.TypeArguments[0], type);
            }

            return false;
        }

        private string? GetDefaultConverter(ITypeSymbol type)
        {
            if (IsBuiltIn(type))
                return null;

            var typeFqn = Fqn(type);
            if (type.TypeKind is TypeKind.Enum)
                return Metadata + ".CsvMetadataServices.GetEnumConverter<" + typeFqn + ">()";

            if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            {
                var underlyingType = nullable.TypeArguments[0];
                var underlyingFqn = Fqn(underlyingType);
                var inner = GetDefaultConverter(underlyingType) ?? "null";
                return Metadata + ".CsvMetadataServices.GetDefaultNullableConverter<" + underlyingFqn + ">(" + inner + ")";
            }

            if (_spanParsable is not null && _spanFormattable is not null
                && type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, _spanParsable) && SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], type))
                && type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, _spanFormattable)))
            {
                if (_utf8SpanParsable is not null && _utf8SpanFormattable is not null
                    && type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, _utf8SpanParsable) && SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], type))
                    && type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i, _utf8SpanFormattable)))
                {
                    return Metadata + ".CsvMetadataServices.GetUtf8SpanParsableConverter<" + typeFqn + ">()";
                }

                return Metadata + ".CsvMetadataServices.GetSpanParsableConverter<" + typeFqn + ">()";
            }

            return null;
        }

        private bool TryCreateMethodAccessor(INamedTypeSymbol declaringType, string methodName, string returnType, string[] parameterTypes, out string accessorName, Location? location, string memberDisplayName)
        {
            accessorName = "";
            if (declaringType.IsGenericType)
            {
                _diagnostics.Add(DiagnosticInfo.Create(MemberNotSupported, location, memberDisplayName, "an accessor that is not accessible from the context, or an init accessor, is not supported on a generic type"));
                return false;
            }

            accessorName = NewAccessorName(methodName);
            var declaringFqn = Fqn(declaringType);
            _accessors.AppendLine();
            _accessors.Append("    [global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = ").Append(Literal(methodName)).AppendLine(")]");
            _accessors.Append("    private static ").Append(_extern).Append(returnType).Append(' ').Append(accessorName).Append('(').Append(declaringType.IsValueType ? "ref " : "").Append(declaringFqn).Append(" obj");
            for (var i = 0; i < parameterTypes.Length; i++)
            {
                _accessors.Append(", ").Append(parameterTypes[i]).Append(" value").Append(i.ToString(CultureInfo.InvariantCulture));
            }

            _accessors.AppendLine(");");
            return true;
        }

        private bool TryCreateFieldAccessor(IFieldSymbol field, string valueFqn, out string accessorName, Location? location, string memberDisplayName)
        {
            accessorName = "";
            var declaringType = field.ContainingType;
            if (declaringType.IsGenericType)
            {
                _diagnostics.Add(DiagnosticInfo.Create(MemberNotSupported, location, memberDisplayName, "a field that is not accessible from the context is not supported on a generic type"));
                return false;
            }

            accessorName = NewAccessorName("Field_" + field.Name);
            _accessors.AppendLine();
            _accessors.Append("    [global::System.Runtime.CompilerServices.UnsafeAccessor(global::System.Runtime.CompilerServices.UnsafeAccessorKind.Field, Name = ").Append(Literal(field.Name)).AppendLine(")]");
            _accessors.Append("    private static ").Append(_extern).Append("ref ").Append(valueFqn).Append(' ').Append(accessorName).Append('(').Append(declaringType.IsValueType ? "ref " : "").Append(Fqn(declaringType)).AppendLine(" obj);");
            return true;
        }

        private string NewAccessorName(string name)
        {
            var sanitized = new StringBuilder();
            foreach (var c in name)
            {
                sanitized.Append(char.IsLetterOrDigit(c) ? c : '_');
            }

            return _accessorPrefix + sanitized + "_" + (_accessorIndex++).ToString(CultureInfo.InvariantCulture);
        }

        private static string EscapeIdentifier(string name) => SyntaxFacts.GetKeywordKind(name) is SyntaxKind.None && SyntaxFacts.GetContextualKeywordKind(name) is SyntaxKind.None ? name : "@" + name;
    }

    private sealed record MemberData(string Name, ITypeSymbol Type, ISymbol? Symbol, bool Include);
}
