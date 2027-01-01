using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Meziantou.Framework.Roslyn;

namespace Meziantou.Framework.StronglyTypedId;

[Generator]
public sealed partial class StronglyTypedIdSourceGenerator : IIncrementalGenerator
{
    private static readonly string Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0";
    private static readonly string GeneratedCodeAttribute = $"[global::System.CodeDom.Compiler.GeneratedCodeAttribute(\"Meziantou.Framework.StronglyTypedId\", \"{Version}\")]";

    private const string FieldName = "_value";
    private const string PropertyName = "Value";
    private const string PropertyAsStringName = "ValueAsString";

    internal const string GuidGenerationStrategyPropertyName = "GuidGenerationStrategy";
    internal const string StronglyTypedIdAttributeName = "Meziantou.Framework.Annotations.StronglyTypedIdAttribute";
    internal const string StronglyTypedIdGenericAttributeName = "Meziantou.Framework.Annotations.StronglyTypedIdAttribute`1";
    internal const string StronglyTypedIdDefaultsAttributeName = "Meziantou.Framework.Annotations.StronglyTypedIdDefaultsAttribute";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var nonGenericTypes = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                StronglyTypedIdAttributeName,
                predicate: static (syntax, cancellationToken) => IsSyntaxTargetForGeneration(syntax),
                transform: static (ctx, cancellationToken) => GetSemanticTargetForGeneration(ctx, cancellationToken))
            .Where(static m => m is not null)
            .WithTrackingName("Syntax");
        var genericTypes = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                StronglyTypedIdGenericAttributeName,
                predicate: static (syntax, _) => IsSyntaxTargetForGeneration(syntax),
                transform: static (ctx, cancellationToken) => GetSemanticTargetForGeneration(ctx, cancellationToken))
            .Where(static m => m is not null)
            .WithTrackingName("Syntax");
        var assemblyDefaults = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                StronglyTypedIdDefaultsAttributeName,
                predicate: static (_, _) => true,
                transform: static (ctx, _) => GetAssemblyDefaults(ctx))
            .Collect()
            .Select(static (options, _) => options.FirstOrDefault() ?? StronglyTypedIdOptions.Empty);

        // The features do not depend on the IDs, so they are computed once per compilation
        var features = context.CompilationProvider.Select(static (compilation, _) => CompilationFeatures.Create(compilation));
        var settings = assemblyDefaults.Combine(features);

        context.RegisterSourceOutput(nonGenericTypes.Combine(settings), static (context, item) => Execute(context, item.Left!.Resolve(item.Right.Left, item.Right.Right)));
        context.RegisterSourceOutput(genericTypes.Combine(settings), static (context, item) => Execute(context, item.Left!.Resolve(item.Right.Left, item.Right.Right)));

        static bool IsSyntaxTargetForGeneration(SyntaxNode syntax)
        {
            return (syntax.IsKind(SyntaxKind.StructDeclaration) || syntax.IsKind(SyntaxKind.ClassDeclaration) || syntax.IsKind(SyntaxKind.RecordDeclaration) || syntax.IsKind(SyntaxKind.RecordStructDeclaration)) &&
                   HasAttribute((TypeDeclarationSyntax)syntax);

            // Ensure there is at least one attribute with one parameter
            static bool HasAttribute(TypeDeclarationSyntax syntax)
            {
                if (syntax.AttributeLists.Count == 0)
                    return false;

                foreach (var attributeList in syntax.AttributeLists)
                {
                    foreach (var attribute in attributeList.Attributes)
                    {
                        if (attribute.ArgumentList is { Arguments.Count: > 0 } || IsGenericAttribute(attribute))
                            return true;
                    }
                }

                return false;
            }

            static bool IsGenericAttribute(AttributeSyntax attribute)
            {
                return attribute.Name.Arity == 1
                       || attribute.Name is QualifiedNameSyntax { Right: GenericNameSyntax { Arity: 1 } };
            }
        }

        static AttributeInfo? GetSemanticTargetForGeneration(GeneratorAttributeSyntaxContext ctx, CancellationToken cancellationToken)
        {
            // The analyzer reports the declarations that are not supported
            if (ctx.TargetSymbol is not INamedTypeSymbol targetSymbol || IsGenericTypeOrNestedInGenericType(targetSymbol) || GetUnsupportedDeclarationReason(targetSymbol) is not null)
                return null;

            // A type can have several attributes (generic and non-generic, or on several partial declarations), but the code must
            // be generated once: only the first one is used. The analyzer reports the other ones (MFSTID0005).
            var attribute = targetSymbol.GetAttributes().FirstOrDefault(static attribute => GetIdTypeSymbol(attribute) is not null);
            if (attribute?.ApplicationSyntaxReference is not { } syntaxReference || !ctx.Attributes.Contains(attribute))
                return null;

            // ctx.Attributes contains the attributes of all the declarations of the type in the file
            if (syntaxReference.SyntaxTree != ctx.TargetNode.SyntaxTree || !ctx.TargetNode.Span.Contains(syntaxReference.Span))
                return null;

            var type = GetIdTypeSymbol(attribute)!;
            var idType = GetIdType(type);
            if (idType is IdType.Unknown)
                return null;

            // The first argument of the non-generic attribute is the type
            var arguments = attribute.ConstructorArguments.AsSpan();
            if (attribute.AttributeClass!.Arity is 0)
            {
                arguments = arguments[1..];
            }

            var explicitConstructorArguments = GetExplicitConstructorArguments(attribute, syntaxReference.GetSyntax(cancellationToken));
            var options = new StronglyTypedIdOptions(
                GetConstructorArgument(explicitConstructorArguments, "generateSystemTextJsonConverter", arguments[0]),
                GetConstructorArgument(explicitConstructorArguments, "generateNewtonsoftJsonConverter", arguments[1]),
                GetConstructorArgument(explicitConstructorArguments, "generateSystemComponentModelTypeConverter", arguments[2]),
                GetConstructorArgument(explicitConstructorArguments, "generateMongoDBBsonSerialization", arguments[3]),
                GetConstructorArgument(explicitConstructorArguments, "addCodeGeneratedAttribute", arguments[4]),
                GetNamedProperty<StringComparison>(attribute, "StringComparison"),
                GetNamedProperty<bool>(attribute, "GenerateToStringAsRecord"),
                GetNamedProperty<GuidGenerationStrategy>(attribute, GuidGenerationStrategyPropertyName),
                GetNamedProperty<bool>(attribute, "GenerateYamlConverter"),
                GetNamedProperty<bool>(attribute, "GenerateTomlConverter"));

            return new AttributeInfo(targetSymbol, idType, type, options);

            static bool? GetConstructorArgument(HashSet<string> explicitConstructorArguments, string parameterName, TypedConstant value)
            {
                if (!explicitConstructorArguments.Contains(parameterName))
                    return null;

                return value.Value is bool result ? result : null;
            }
        }

        static StronglyTypedIdOptions GetAssemblyDefaults(GeneratorAttributeSyntaxContext ctx)
        {
            var options = StronglyTypedIdOptions.Empty;
            foreach (var attribute in ctx.Attributes)
            {
                options = options.Merge(new StronglyTypedIdOptions(
                    GetNamedProperty<bool>(attribute, "GenerateSystemTextJsonConverter"),
                    GetNamedProperty<bool>(attribute, "GenerateNewtonsoftJsonConverter"),
                    GetNamedProperty<bool>(attribute, "GenerateSystemComponentModelTypeConverter"),
                    GetNamedProperty<bool>(attribute, "GenerateMongoDBBsonSerialization"),
                    GetNamedProperty<bool>(attribute, "AddCodeGeneratedAttribute"),
                    GetNamedProperty<StringComparison>(attribute, "StringComparison"),
                    GetNamedProperty<bool>(attribute, "GenerateToStringAsRecord"),
                    GetNamedProperty<GuidGenerationStrategy>(attribute, GuidGenerationStrategyPropertyName),
                    GetNamedProperty<bool>(attribute, "GenerateYamlConverter"),
                    GetNamedProperty<bool>(attribute, "GenerateTomlConverter")));
            }

            return options;
        }
    }

    private static T? GetNamedProperty<T>(AttributeData attribute, string name) where T : struct
    {
        foreach (var arg in attribute.NamedArguments)
        {
            if (arg.Key == name)
            {
                if (arg.Value.Value is T result)
                    return result;

                if (typeof(T).IsEnum && arg.Value.Value is int i && Enum.IsDefined(typeof(T), i))
                    return (T)Enum.ToObject(typeof(T), i);

                break;
            }
        }

        return null;
    }

    /// <summary>
    /// Gets the names of the constructor parameters explicitly set in the source code, so optional parameters that are not set can fall back to the assembly-level defaults.
    /// </summary>
    private static HashSet<string> GetExplicitConstructorArguments(AttributeData attribute, SyntaxNode attributeSyntax)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (attributeSyntax is not AttributeSyntax { ArgumentList: not null } syntax)
            return result;

        var parameters = attribute.AttributeConstructor?.Parameters ?? ImmutableArray<IParameterSymbol>.Empty;
        var index = 0;
        foreach (var argument in syntax.ArgumentList.Arguments)
        {
            if (argument.NameEquals is not null)
                continue;

            if (argument.NameColon is not null)
            {
                result.Add(argument.NameColon.Name.Identifier.ValueText);
            }
            else
            {
                if (index < parameters.Length)
                {
                    result.Add(parameters[index].Name);
                }

                index++;
            }
        }

        return result;
    }

    private static void Execute(SourceProductionContext context, AttributeInfo attribute)
    {
        // The analyzer reports these cases (MFSTID0006 and MFSTID0007)
        if (!attribute.SupportNullableReferenceTypes || IsNamedAfterGeneratedMember(attribute.Name, attribute.IdType, attribute.GuidGenerationStrategy, attribute.MustImplementComparable()))
            return;

        var writer = new CSharpGeneratedFileWriter();

        // Write debug info
        writer.WriteLine("// Id Type: " + attribute.IdType);
        writer.WriteLine("// TypeName: " + attribute.Name);

        if (attribute.IdType is IdType.System_String)
        {
            writer.WriteLine("// StringComparison: " + attribute.StringComparison);
        }

        if (attribute.IdType is IdType.System_Guid)
        {
            writer.WriteLine("// GuidGenerationStrategy: " + attribute.GuidGenerationStrategy);
        }

        writer.WriteLine("#pragma warning disable RS0030");
        writer.WriteLine("#nullable enable");

        var baseTypes = $"global::System.IEquatable<{attribute.TypeName}>";
        if (attribute.CanImplementIParsable())
        {
            baseTypes += $", global::System.IParsable<{attribute.TypeName}>";
        }

        if (attribute.CanImplementISpanParsable())
        {
            baseTypes += $", global::System.ISpanParsable<{attribute.TypeName}>";
        }

        if (attribute.CanImplementIUtf8SpanParsable())
        {
            baseTypes += $", global::System.IUtf8SpanParsable<{attribute.TypeName}>";
        }

        if (attribute.CanImplementIFormattable())
        {
            baseTypes += ", global::System.IFormattable";
        }

        if (attribute.CanImplementISpanFormattable())
        {
            baseTypes += ", global::System.ISpanFormattable";
        }

        if (attribute.CanImplementIUtf8SpanFormattable())
        {
            baseTypes += ", global::System.IUtf8SpanFormattable";
        }

        if (attribute.SupportIStronglyTypedId)
        {
            baseTypes += $", global::Meziantou.Framework.IStronglyTypedId";
        }

        if (attribute.SupportIStronglyTypedIdOfT)
        {
            baseTypes += $", global::Meziantou.Framework.IStronglyTypedId<{attribute.ValueTypeCSharpTypeName}>";
        }

        if (attribute.ImplementsIComparable && !attribute.ImplementsIComparableOfT)
        {
            baseTypes += $", global::System.IComparable<{attribute.TypeName}>";
        }

        if (!attribute.ImplementsIComparable && attribute.ImplementsIComparableOfT)
        {
            baseTypes += $", global::System.IComparable";
        }

        void WriteAttributes(CSharpGeneratedFileWriter writer)
        {
            if (attribute.CanGenerateTypeConverter())
            {
                writer.WriteLine($"[global::System.ComponentModel.TypeConverterAttribute(typeof({attribute.TypeConverterTypeName}))]");
            }

            if (attribute.CanGenerateSystemTextJsonConverter())
            {
                writer.WriteLine($"[global::System.Text.Json.Serialization.JsonConverterAttribute(typeof({attribute.SystemTextJsonConverterTypeName}))]");
            }

            if (attribute.CanGenerateMongoDbConverter())
            {
                writer.WriteLine($"[global::MongoDB.Bson.Serialization.Attributes.BsonSerializerAttribute(typeof({attribute.MongoDbConverterTypeName}))]");
            }

            if (attribute.CanGenerateNewtonsoftJsonConverter())
            {
                writer.WriteLine($"[global::Newtonsoft.Json.JsonConverterAttribute(typeof({attribute.NewtonsoftJsonConverterTypeName}))]");
            }

            if (attribute.CanGenerateYamlConverter())
            {
                writer.WriteLine($"[global::Meziantou.Framework.Yaml.Serialization.YamlConverterAttribute(typeof({attribute.YamlConverterTypeName}))]");
            }

            if (attribute.CanGenerateTomlConverter())
            {
                writer.WriteLine($"[global::Meziantou.Framework.Toml.Serialization.TomlConverterAttribute(typeof({attribute.TomlConverterTypeName}))]");
            }
        }

        var indentation = BeginPartialContext(writer, attribute.PartialTypeContext, WriteAttributes, baseTypes);
        GenerateTypeMembers(writer, attribute);
        GenerateTypeConverter(writer, attribute);
        GenerateSystemTextJsonConverter(writer, attribute);
        GenerateMongoDBBsonSerializationConverter(writer, attribute);
        GenerateNewtonsoftJsonConverter(writer, attribute);
        GenerateYamlConverter(writer, attribute);
        GenerateTomlConverter(writer, attribute);
        for (var i = 0; i < indentation; i++)
        {
            writer.EndBlock();
        }

        Debug.Assert(writer.Indentation == 0);
        context.AddSource(GetHintName(attribute.PartialTypeContext), writer.ToSourceText());
    }

    /// <summary>
    /// Gets the name of the generated file for a type. Roslyn requires the name to be unique within a generator, so the fully-qualified name of the type is used instead of its short name.
    /// The names are not escaped (<c>@class</c> is written <c>class</c>) as Roslyn rejects the <c>@</c> character in a hint name.
    /// </summary>
    private static string GetHintName(PartialTypeContext context)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(context.HintNamespace))
        {
            AppendHintName(sb, context.HintNamespace);
            sb.Append('.');
        }

        AppendTypeNames(sb, context);
        sb.Append(".g.cs");
        return sb.ToString();

        static void AppendTypeNames(StringBuilder sb, PartialTypeContext context)
        {
            if (context.Parent is not null)
            {
                AppendTypeNames(sb, context.Parent);
                sb.Append('.');
            }

            AppendHintName(sb, context.Name);
        }

        // An identifier can contain characters that are not valid in a hint name, such as connector punctuations
        static void AppendHintName(StringBuilder sb, string value)
        {
            foreach (var c in value)
            {
                sb.Append(char.IsLetterOrDigit(c) || c is '.' or '_' ? c : '_');
            }
        }
    }

    /// <summary>Escapes an identifier when it is a reserved keyword so it can be written in the generated code.</summary>
    private static string EscapeIdentifier(string name) => SyntaxFacts.GetKeywordKind(name) is SyntaxKind.None ? name : "@" + name;

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Disposed manually")]
    private static int BeginPartialContext(CSharpGeneratedFileWriter writer, PartialTypeContext context, Action<CSharpGeneratedFileWriter>? writeAttributes = null, string? baseTypes = null)
    {
        var initialIndentation = writer.Indentation;
        if (!string.IsNullOrWhiteSpace(context.Namespace))
        {
            writer.Write("namespace ");
            writer.WriteLine(context.Namespace);
            writer.BeginBlock();
        }

        WriteContainingTypes(context.Parent);
        writeAttributes?.Invoke(writer);
        WriteBeginType(context, baseTypes);
        return writer.Indentation - initialIndentation;

        void WriteContainingTypes(PartialTypeContext? context)
        {
            if (context == null)
                return;

            WriteContainingTypes(context.Parent);
            WriteBeginType(context, baseTypes: null);
        }

        void WriteBeginType(PartialTypeContext context, string? baseTypes)
        {
            writer.Write("partial ");
            writer.Write(context.Keyword);
            writer.Write(' ');
            writer.Write(EscapeIdentifier(context.Name));
            if (baseTypes is not null)
            {
                writer.Write(" : ");
                writer.Write(baseTypes);
            }

            writer.WriteLine();
            _ = writer.BeginBlock();
        }
    }

    private static void WriteNewMember(CSharpGeneratedFileWriter writer, AttributeInfo info, bool addNewLine, XNode[]? xmlDocumentation = null)
    {
        if (addNewLine)
        {
            writer.WriteLine();
        }

        if (xmlDocumentation is not null)
        {
            writer.WriteXmlComment(xmlDocumentation);
        }

        if (info.AddCodeGeneratedAttribute)
        {
            writer.WriteLine(GeneratedCodeAttribute);
        }
    }

    /// <summary>
    /// Indicates whether the type is generic or is nested in a generic type. The generated code cannot support those types as an attribute argument cannot use a type parameter (CS0416), so the converters could not be associated with the type.
    /// </summary>
    internal static bool IsGenericTypeOrNestedInGenericType(INamedTypeSymbol symbol)
    {
        for (var current = symbol; current is not null; current = current.ContainingType)
        {
            if (current.Arity > 0)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Gets the reason why the generated code cannot be added to the declaration of a type, or <see langword="null"/> when the declaration is supported.
    /// </summary>
    internal static string? GetUnsupportedDeclarationReason(INamedTypeSymbol symbol)
    {
        if (symbol.IsStatic)
            return "it is static";

        if (symbol.IsAbstract)
            return "it is abstract";

        if (symbol.IsRefLikeType)
            return "it is a ref struct";

        // The generated code is in another file, where it would declare another type with the same name
        for (var current = symbol; current is not null; current = current.ContainingType)
        {
            if (current.IsFileLocal)
                return "it is a file-local type or it is nested in a file-local type";
        }

        return null;
    }

    /// <summary>
    /// Indicates whether a type has the name of a member the generator adds to it, which is an error in C# (CS0542).
    /// The members that are only implemented explicitly do not conflict with the name of the type.
    /// </summary>
    internal static bool IsNamedAfterGeneratedMember(string name, IdType idType, GuidGenerationStrategy guidGenerationStrategy, bool isComparable)
    {
        return name switch
        {
            FieldName or PropertyName or PropertyAsStringName or "Parse" or "TryParse" or TryParseUtf8MethodName or "ToString" or "Equals" or "GetHashCode" => true,
            "New" => idType is IdType.System_Guid && guidGenerationStrategy is not GuidGenerationStrategy.None,
            "CompareTo" => isComparable,
            _ => name == "From" + GetShortName(idType),
        };
    }

    /// <summary>
    /// Gets the underlying type set by a <c>[StronglyTypedId]</c> attribute, or <see langword="null"/> when the attribute is another one or when it is not valid.
    /// </summary>
    internal static ITypeSymbol? GetIdTypeSymbol(AttributeData attribute)
    {
        if (attribute.AttributeClass is not { Name: "StronglyTypedIdAttribute", ContainingType: null, ContainingNamespace: { Name: "Annotations", ContainingNamespace: { Name: "Framework", ContainingNamespace: { Name: "Meziantou", ContainingNamespace.IsGlobalNamespace: true } } } } attributeClass)
            return null;

        return attributeClass.Arity switch
        {
            0 when attribute.ConstructorArguments is [{ Value: ITypeSymbol type }, _, _, _, _, _] => type,
            1 when attribute.ConstructorArguments.Length is 5 => attributeClass.TypeArguments[0],
            _ => null,
        };
    }

    internal static IdType GetIdType(ITypeSymbol symbol)
    {
        return symbol.SpecialType switch
        {
            SpecialType.System_Boolean => IdType.System_Boolean,
            SpecialType.System_Byte => IdType.System_Byte,
            SpecialType.System_DateTime => IdType.System_DateTime,
            SpecialType.System_Decimal => IdType.System_Decimal,
            SpecialType.System_Double => IdType.System_Double,
            SpecialType.System_Int16 => IdType.System_Int16,
            SpecialType.System_Int32 => IdType.System_Int32,
            SpecialType.System_Int64 => IdType.System_Int64,
            SpecialType.System_SByte => IdType.System_SByte,
            SpecialType.System_Single => IdType.System_Single,
            SpecialType.System_String => IdType.System_String,
            SpecialType.System_UInt16 => IdType.System_UInt16,
            SpecialType.System_UInt32 => IdType.System_UInt32,
            SpecialType.System_UInt64 => IdType.System_UInt64,
            _ => GetIdTypeFromName(symbol),
        };

        // Comparing the names is much cheaper than looking up each type in the compilation for each ID.
        // A type that does not exist is an error type, which can have the expected name.
        static IdType GetIdTypeFromName(ITypeSymbol symbol)
        {
            if (symbol is not INamedTypeSymbol { TypeKind: TypeKind.Struct, Arity: 0, ContainingType: null } type)
                return IdType.Unknown;

            return (type.ContainingNamespace, type.Name) switch
            {
                ({ Name: "System", ContainingNamespace.IsGlobalNamespace: true }, "Guid") => IdType.System_Guid,
                ({ Name: "System", ContainingNamespace.IsGlobalNamespace: true }, "DateTimeOffset") => IdType.System_DateTimeOffset,
                ({ Name: "System", ContainingNamespace.IsGlobalNamespace: true }, "Half") => IdType.System_Half,
                ({ Name: "System", ContainingNamespace.IsGlobalNamespace: true }, "Int128") => IdType.System_Int128,
                ({ Name: "System", ContainingNamespace.IsGlobalNamespace: true }, "UInt128") => IdType.System_UInt128,
                ({ Name: "Numerics", ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } }, "BigInteger") => IdType.System_Numerics_BigInteger,
                ({ Name: "Bson", ContainingNamespace: { Name: "MongoDB", ContainingNamespace.IsGlobalNamespace: true } }, "ObjectId") => IdType.MongoDB_Bson_ObjectId,
                _ => IdType.Unknown,
            };
        }
    }

    /// <summary>Indicates whether a type declares <c>IComparable</c> or <c>IComparable&lt;T&gt;</c> of itself, so the generator adds the comparison members.</summary>
    internal static bool IsComparable(INamedTypeSymbol symbol) => symbol.AllInterfaces.Any(interfaceSymbol => IsComparableInterface(interfaceSymbol) || IsComparableOfInterface(interfaceSymbol, symbol));

    private static bool IsComparableInterface(INamedTypeSymbol symbol) => IsSystemType(symbol, "IComparable");

    private static bool IsComparableOfInterface(INamedTypeSymbol symbol, INamedTypeSymbol typeArgument) => IsSystemType(symbol, "IComparable", arity: 1) && SymbolEqualityComparer.Default.Equals(symbol.TypeArguments[0], typeArgument);

    /// <summary>Indicates whether a type is the type of the <c>System</c> namespace that has the specified name.</summary>
    private static bool IsSystemType(ITypeSymbol? symbol, string name, int arity = 0)
    {
        return symbol is INamedTypeSymbol { ContainingType: null, ContainingNamespace: { Name: "System", ContainingNamespace.IsGlobalNamespace: true } } type
            && type.Arity == arity
            && type.Name == name;
    }

    private static bool IsReadOnlySpanOf(ITypeSymbol symbol, SpecialType elementType) => IsSystemType(symbol, "ReadOnlySpan", arity: 1) && ((INamedTypeSymbol)symbol).TypeArguments[0].SpecialType == elementType;

    private static bool IsSpanOf(ITypeSymbol symbol, SpecialType elementType) => IsSystemType(symbol, "Span", arity: 1) && ((INamedTypeSymbol)symbol).TypeArguments[0].SpecialType == elementType;

    private static bool IsFormatProvider(ITypeSymbol symbol) => IsSystemType(symbol, "IFormatProvider");

    private static string GetShortName(IdType type)
    {
        return type switch
        {
            IdType.System_Boolean => "Boolean",
            IdType.System_Byte => "Byte",
            IdType.System_DateTime => "DateTime",
            IdType.System_DateTimeOffset => "DateTimeOffset",
            IdType.System_Decimal => "Decimal",
            IdType.System_Double => "Double",
            IdType.System_Guid => "Guid",
            IdType.System_Half => "Half",
            IdType.System_Int16 => "Int16",
            IdType.System_Int32 => "Int32",
            IdType.System_Int64 => "Int64",
            IdType.System_Int128 => "Int128",
            IdType.System_Numerics_BigInteger => "BigInteger",
            IdType.System_SByte => "SByte",
            IdType.System_Single => "Single",
            IdType.System_String => "String",
            IdType.System_UInt16 => "UInt16",
            IdType.System_UInt32 => "UInt32",
            IdType.System_UInt64 => "UInt64",
            IdType.System_UInt128 => "UInt128",
            IdType.MongoDB_Bson_ObjectId => "ObjectId",
            _ => throw new ArgumentException($"Type '{type}' not supported", nameof(type)),
        };
    }

    private static string GetPrivateOrProtectedModifier(AttributeInfo type)
    {
        if (type.IsReferenceType && !type.IsSealed)
            return "protected";

        return "private";
    }

    private sealed class AttributeInfo : IEquatable<AttributeInfo>
    {
        public AttributeInfo(INamedTypeSymbol typeSymbol, IdType idType, ITypeSymbol idTypeSymbol, StronglyTypedIdOptions options)
        {
            Debug.Assert(idType != IdType.Unknown);

            IdType = idType;
            Options = options;
            ApplyOptions();
            Name = typeSymbol.Name;
            TypeName = EscapeIdentifier(Name);
            IsSealed = typeSymbol.IsSealed;
            IsReferenceType = typeSymbol.IsReferenceType;
            PartialTypeContext = GetContext(typeSymbol);

            foreach (var member in typeSymbol.GetMembers())
            {
                switch (member)
                {
                    case IMethodSymbol { IsStatic: true, Name: "op_Equality", ReturnType.SpecialType: SpecialType.System_Boolean, Parameters: [var param1, var param2] } when SymbolEqual(param1.Type, typeSymbol) && SymbolEqual(param2.Type, typeSymbol):
                        IsOpEqualsDefined = true;
                        break;

                    case IMethodSymbol { IsStatic: true, Name: "op_Inequality", ReturnType.SpecialType: SpecialType.System_Boolean, Parameters: [var param1, var param2] } when SymbolEqual(param1.Type, typeSymbol) && SymbolEqual(param2.Type, typeSymbol):
                        IsOpNotEqualsDefined = true;
                        break;

                    case IMethodSymbol { IsStatic: true, Name: "op_LessThan", ReturnType.SpecialType: SpecialType.System_Boolean, Parameters: [var param1, var param2] } when SymbolEqual(param1.Type, typeSymbol) && SymbolEqual(param2.Type, typeSymbol):
                        IsOpLessThanDefined = true;
                        break;

                    case IMethodSymbol { IsStatic: true, Name: "op_GreaterThan", ReturnType.SpecialType: SpecialType.System_Boolean, Parameters: [var param1, var param2] } when SymbolEqual(param1.Type, typeSymbol) && SymbolEqual(param2.Type, typeSymbol):
                        IsOpGreaterThanDefined = true;
                        break;

                    case IMethodSymbol { IsStatic: true, Name: "op_LessThanOrEqual", ReturnType.SpecialType: SpecialType.System_Boolean, Parameters: [var param1, var param2] } when SymbolEqual(param1.Type, typeSymbol) && SymbolEqual(param2.Type, typeSymbol):
                        IsOpLessThanOrEqualDefined = true;
                        break;

                    case IMethodSymbol { IsStatic: true, Name: "op_GreaterThanOrEqual", ReturnType.SpecialType: SpecialType.System_Boolean, Parameters: [var param1, var param2] } when SymbolEqual(param1.Type, typeSymbol) && SymbolEqual(param2.Type, typeSymbol):
                        IsOpGreaterThanOrEqualDefined = true;
                        break;

                    case IMethodSymbol { IsStatic: true, Name: "New", Arity: 0, Parameters: [] }:
                        IsNewDefined = true;
                        break;

                    case IMethodSymbol { IsStatic: true, Name: "TryParse", Arity: 0, ReturnType.SpecialType: SpecialType.System_Boolean, Parameters: [{ RefKind: RefKind.None or RefKind.In, Type.SpecialType: SpecialType.System_String }, { RefKind: RefKind.Out } param2, .. var otherParams] } when SymbolEqual(param2.Type, typeSymbol) && CanBeOmitted(otherParams):
                        IsTryParseDefined_String = true;
                        break;

                    case IMethodSymbol { IsStatic: true, Name: "TryParse", Arity: 0, ReturnType.SpecialType: SpecialType.System_Boolean, Parameters: [{ RefKind: RefKind.None or RefKind.In } param1, { RefKind: RefKind.Out } param2, .. var otherParams] } when IsReadOnlySpanOf(param1.Type, SpecialType.System_Char) && SymbolEqual(param2.Type, typeSymbol) && CanBeOmitted(otherParams):
                        IsTryParseDefined_ReadOnlySpan = true;
                        break;

                    case IMethodSymbol { IsStatic: true, Name: "Parse", Arity: 0, Parameters: [{ RefKind: RefKind.None or RefKind.In, Type.SpecialType: SpecialType.System_String }, .. var otherParams] } when CanBeOmitted(otherParams):
                        IsParseDefined_String = true;
                        break;

                    case IMethodSymbol { IsStatic: true, Name: "Parse", Arity: 0, Parameters: [{ RefKind: RefKind.None or RefKind.In } param1, .. var otherParams] } when IsReadOnlySpanOf(param1.Type, SpecialType.System_Char) && CanBeOmitted(otherParams):
                        IsParseDefined_ReadOnlySpan = true;
                        break;

                    case IMethodSymbol { IsStatic: true, Name: "TryParse", ReturnType.SpecialType: SpecialType.System_Boolean, Parameters: [var param1, { RefKind: RefKind.Out } param2] } when IsReadOnlySpanOf(param1.Type, SpecialType.System_Byte) && SymbolEqual(param2.Type, typeSymbol):
                        IsTryParseDefined_Utf8 = true;
                        break;

                    case IMethodSymbol { IsStatic: true, Name: "Parse", Parameters: [var param1] } when IsReadOnlySpanOf(param1.Type, SpecialType.System_Byte):
                        IsParseDefined_Utf8 = true;
                        break;

                    case IMethodSymbol { IsStatic: false, Name: "ToString", ReturnType.SpecialType: SpecialType.System_String, Parameters: [{ Type.SpecialType: SpecialType.System_String }, var param2] } when IsFormatProvider(param2.Type):
                        IsToStringFormatDefined = true;
                        break;

                    case IMethodSymbol { IsStatic: false, Name: "TryFormat" } method when GetTryFormatSignature(method, SpecialType.System_Char) is TryFormatSignature.FormatAndProvider:
                        IsTryFormatDefined_Char = true;
                        break;

                    case IMethodSymbol { IsStatic: false, Name: "TryFormat" } method when GetTryFormatSignature(method, SpecialType.System_Byte) is TryFormatSignature.FormatAndProvider:
                        IsTryFormatDefined_Utf8 = true;
                        break;

                    case IMethodSymbol { IsStatic: false, Name: ".ctor", Parameters: [var param1] } when SymbolEqual(param1.Type, idTypeSymbol):
                        IsCtorDefined = true;
                        break;

                    case IFieldSymbol { IsStatic: false, Name: FieldName }:
                        IsFieldDefined = true;
                        break;

                    case IPropertySymbol { IsStatic: false, Name: PropertyName }:
                        IsValueDefined = true;
                        break;

                    case IPropertySymbol { IsStatic: false, Name: PropertyAsStringName }:
                        IsValueAsStringDefined = true;
                        break;

                    case IMethodSymbol { IsStatic: false, Name: "ToString", Parameters: [], ReturnType.SpecialType: SpecialType.System_String }:
                        IsToStringDefined = true;
                        break;

                    case IMethodSymbol { IsStatic: false, Name: "GetHashCode", Parameters: [], ReturnType.SpecialType: SpecialType.System_Int32 }:
                        IsGetHashcodeDefined = true;
                        break;

                    case IMethodSymbol { IsStatic: false, Name: "Equals", Parameters: [{ Type.SpecialType: SpecialType.System_Object }], ReturnType.SpecialType: SpecialType.System_Boolean }:
                        IsEqualsDefined = true;
                        break;

                    case IMethodSymbol { IsStatic: false, Name: "Equals", Parameters: [var param1], ReturnType.SpecialType: SpecialType.System_Boolean } when SymbolEqual(typeSymbol, param1.Type):
                        IsIEquatableEqualsDefined = true;
                        break;
                }
            }

            ValueTypeHasToStringFormat = idTypeSymbol.GetMembers("ToString").Any(static member => member is IMethodSymbol { IsStatic: false, DeclaredAccessibility: Accessibility.Public, ReturnType.SpecialType: SpecialType.System_String, Parameters: [{ Type.SpecialType: SpecialType.System_String }, var param2] } && IsFormatProvider(param2.Type));
            ValueTypeTryFormat_Char = GetValueTypeTryFormatSignature(idTypeSymbol, SpecialType.System_Char);
            ValueTypeTryFormat_Utf8 = GetValueTypeTryFormatSignature(idTypeSymbol, SpecialType.System_Byte);
            UserDeclaredConverters = GetUserDeclaredConverters(typeSymbol, Name);

            foreach (var interfaceSymbol in typeSymbol.AllInterfaces)
            {
                if (IsComparableInterface(interfaceSymbol))
                {
                    ImplementsIComparable = true;
                    ImplementsIComparable_CompareTo = IsCompareToImplemented(typeSymbol, interfaceSymbol);
                }
                else if (IsComparableOfInterface(interfaceSymbol, typeSymbol))
                {
                    ImplementsIComparableOfT = true;
                    ImplementsIComparableOfT_CompareTo = IsCompareToImplemented(typeSymbol, interfaceSymbol);
                }
            }

            CSharpNullableTypeName = IsReferenceType ? (TypeName + "?") : TypeName;
            ValueTypeShortName = GetShortName(IdType);
            ValueTypeCSharpTypeName = GetCSharpTypeName(IdType);
            ValueTypeCSharpNullableTypeName = ValueTypeCSharpTypeName + (IsReferenceType ? "?" : "");

            static bool SymbolEqual(ITypeSymbol? left, ITypeSymbol? right) => SymbolEqualityComparer.Default.Equals(left, right);

            // The generated members call Parse(value) and TryParse(value, out result), so a user-defined method that needs more arguments cannot replace the generated one
            static bool CanBeOmitted(ImmutableArray<IParameterSymbol> parameters) => parameters.All(static parameter => parameter.IsOptional || parameter.IsParams);

            static bool IsCompareToImplemented(INamedTypeSymbol typeSymbol, INamedTypeSymbol interfaceSymbol)
            {
                return interfaceSymbol.GetMembers("CompareTo").FirstOrDefault() is { } compareTo && typeSymbol.FindImplementationForInterfaceMember(compareTo) is not null;
            }

            // The generator cannot see its own output, so a nested type found here is declared by the user.
            // The generated part then has no modifier and the user's declaration sets the accessibility.
            static StronglyTypedIdConverters GetUserDeclaredConverters(INamedTypeSymbol typeSymbol, string typeName)
            {
                var result = StronglyTypedIdConverters.None;
                if (!typeSymbol.GetTypeMembers(typeName + TypeConverterSuffix, arity: 0).IsEmpty)
                    result |= StronglyTypedIdConverters.System_ComponentModel_TypeConverter;

                if (!typeSymbol.GetTypeMembers(typeName + SystemTextJsonConverterSuffix, arity: 0).IsEmpty)
                    result |= StronglyTypedIdConverters.System_Text_Json;

                if (!typeSymbol.GetTypeMembers(typeName + NewtonsoftJsonConverterSuffix, arity: 0).IsEmpty)
                    result |= StronglyTypedIdConverters.Newtonsoft_Json;

                if (!typeSymbol.GetTypeMembers(typeName + MongoDbConverterSuffix, arity: 0).IsEmpty)
                    result |= StronglyTypedIdConverters.MongoDB_Bson_Serialization;

                if (!typeSymbol.GetTypeMembers(typeName + YamlConverterSuffix, arity: 0).IsEmpty)
                    result |= StronglyTypedIdConverters.Meziantou_Framework_Yaml;

                if (!typeSymbol.GetTypeMembers(typeName + TomlConverterSuffix, arity: 0).IsEmpty)
                    result |= StronglyTypedIdConverters.Meziantou_Framework_Toml;

                return result;
            }

            static TryFormatSignature GetValueTypeTryFormatSignature(ITypeSymbol valueType, SpecialType destinationElementType)
            {
                var result = TryFormatSignature.None;
                foreach (var member in valueType.GetMembers("TryFormat"))
                {
                    if (member is IMethodSymbol { IsStatic: false, DeclaredAccessibility: Accessibility.Public } method)
                    {
                        var signature = GetTryFormatSignature(method, destinationElementType);
                        if (signature > result)
                        {
                            result = signature;
                        }
                    }
                }

                return result;
            }

            static PartialTypeContext GetContext(ITypeSymbol typeSymbol)
            {
                var ns = typeSymbol.ContainingNamespace?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted));
                var hintNs = typeSymbol.ContainingNamespace?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.WithGlobalNamespaceStyle(SymbolDisplayGlobalNamespaceStyle.Omitted).RemoveMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers));
                var partialType = new PartialTypeContext(GetType(typeSymbol), ns, hintNs, typeSymbol.Name);

                var current = partialType;
                var parentType = typeSymbol.ContainingSymbol as ITypeSymbol;
                while (parentType is not null)
                {
                    current.Parent = new PartialTypeContext(GetType(parentType), ns, hintNs, parentType.Name);
                    current = current.Parent;
                    parentType = parentType.ContainingSymbol as ITypeSymbol;
                }

                return partialType;

                static string GetType(ITypeSymbol namedTypeSymbol)
                {
                    return namedTypeSymbol switch
                    {
                        { TypeKind: TypeKind.Interface } => "interface",
                        { IsRecord: false, IsValueType: false } => "class",
                        { IsRecord: false, IsValueType: true } => "struct",
                        { IsRecord: true, IsValueType: false } => "record",
                        { IsRecord: true, IsValueType: true } => "record struct",
                        _ => "",
                    };
                }
            }
        }

        // Info provided by the attribute
        public PartialTypeContext PartialTypeContext { get; }
        public IdType IdType { get; }

        /// <summary>Gets the options explicitly set on the attribute. Options that are not set fall back to the assembly-level defaults, then to the default values.</summary>
        public StronglyTypedIdOptions Options { get; private set; }
        public StronglyTypedIdConverters Converters { get; private set; }
        public bool AddCodeGeneratedAttribute { get; private set; }
        public StringComparison StringComparison { get; private set; }
        public bool GenerateToStringAsRecord { get; private set; }
        public GuidGenerationStrategy GuidGenerationStrategy { get; private set; }

        /// <summary>Gets the features of the compilation, set by <see cref="Resolve"/>.</summary>
        public CompilationFeatures Features { get; private set; } = CompilationFeatures.None;

        /// <summary>Returns an instance for the specified compilation, where the options that are not explicitly set on the attribute use the assembly-level default values.</summary>
        public AttributeInfo Resolve(StronglyTypedIdOptions defaults, CompilationFeatures features)
        {
            var result = (AttributeInfo)MemberwiseClone();
            result.Features = features;
            result.Options = Options.Merge(defaults);
            result.ApplyOptions();
            return result;
        }

        private void ApplyOptions()
        {
            var converters = StronglyTypedIdConverters.None;
            AddConverter(Options.GenerateSystemTextJsonConverter, StronglyTypedIdConverters.System_Text_Json);
            AddConverter(Options.GenerateNewtonsoftJsonConverter, StronglyTypedIdConverters.Newtonsoft_Json);
            AddConverter(Options.GenerateSystemComponentModelTypeConverter, StronglyTypedIdConverters.System_ComponentModel_TypeConverter);
            AddConverter(Options.GenerateMongoDBBsonSerialization, StronglyTypedIdConverters.MongoDB_Bson_Serialization);
            AddConverter(Options.GenerateYamlConverter, StronglyTypedIdConverters.Meziantou_Framework_Yaml);
            AddConverter(Options.GenerateTomlConverter, StronglyTypedIdConverters.Meziantou_Framework_Toml);

            Converters = converters;
            AddCodeGeneratedAttribute = Options.AddCodeGeneratedAttribute ?? true;
            StringComparison = Options.StringComparison ?? StringComparison.Ordinal;
            GenerateToStringAsRecord = Options.GenerateToStringAsRecord ?? true;
            GuidGenerationStrategy = Options.GuidGenerationStrategy ?? GuidGenerationStrategy.Version4;

            void AddConverter(bool? value, StronglyTypedIdConverters converterValue)
            {
                if (value ?? true)
                {
                    converters |= converterValue;
                }
            }
        }

        // Computed info

        /// <summary>Gets the name of the type, as declared in metadata (<c>event</c> for <c>@event</c>).</summary>
        public string Name { get; }

        /// <summary>Gets the name of the type, escaped to be written in C# code (<c>@event</c>).</summary>
        public string TypeName { get; }
        public bool IsSealed { get; }
        public bool IsReferenceType { get; }
        public bool IsCtorDefined { get; }
        public bool IsNewDefined { get; }
        public bool IsFieldDefined { get; }
        public bool IsValueDefined { get; }
        public bool IsValueAsStringDefined { get; }
        public bool IsToStringDefined { get; }
        public bool IsGetHashcodeDefined { get; }
        public bool IsEqualsDefined { get; }
        public bool IsIEquatableEqualsDefined { get; }
        public bool IsOpEqualsDefined { get; }
        public bool IsOpNotEqualsDefined { get; }
        public bool IsTryParseDefined_String { get; }
        public bool IsTryParseDefined_ReadOnlySpan { get; }
        public bool IsParseDefined_String { get; }
        public bool IsParseDefined_ReadOnlySpan { get; }
        public bool IsTryParseDefined_Utf8 { get; }
        public bool IsParseDefined_Utf8 { get; }
        public bool IsToStringFormatDefined { get; }
        public bool IsTryFormatDefined_Char { get; }
        public bool IsTryFormatDefined_Utf8 { get; }
        public bool IsOpLessThanDefined { get; }
        public bool IsOpGreaterThanDefined { get; }
        public bool IsOpLessThanOrEqualDefined { get; }
        public bool IsOpGreaterThanOrEqualDefined { get; }
        public bool ImplementsIComparable { get; }
        public bool ImplementsIComparable_CompareTo { get; }
        public bool ImplementsIComparableOfT { get; }
        public bool ImplementsIComparableOfT_CompareTo { get; }

        public bool SupportNullableReferenceTypes => Features.SupportNullableReferenceTypes;
        public bool SupportStaticInterfaces => Features.SupportStaticInterfaces;
        public bool SupportGuidCreateVersion7 => Features.SupportGuidCreateVersion7;
        public bool SupportIParsable => Features.SupportIParsable;
        public bool SupportISpanParsable => Features.SupportISpanParsable;
        public bool SupportIUtf8SpanParsable => Features.SupportIUtf8SpanParsable;
        public bool SupportIFormattable => Features.SupportIFormattable;
        public bool SupportISpanFormattable => Features.SupportISpanFormattable;
        public bool SupportIUtf8SpanFormattable => Features.SupportIUtf8SpanFormattable;
        public bool SupportTypeConverter => Features.SupportTypeConverter;
        public bool SupportSystemTextJsonConverter => Features.SupportSystemTextJsonConverter;
        public bool SupportNewtonsoftJsonConverter => Features.SupportNewtonsoftJsonConverter;
        public bool SupportMongoDbConverter => Features.SupportMongoDbConverter;
        public bool SupportYamlConverter => Features.SupportYamlConverter;
        public bool SupportTomlConverter => Features.SupportTomlConverter;

        /// <summary>Gets a value indicating whether <c>TomlWriter.WriteDecimalValue(decimal)</c> is public. Older versions of Meziantou.Framework.Toml do not expose it.</summary>
        public bool SupportTomlWriteDecimalValue => Features.SupportTomlWriteDecimalValue;
        public bool SupportNotNullWhenAttribute => Features.SupportNotNullWhenAttribute;
        public bool SupportReadOnlySpanChar => Features.SupportReadOnlySpanChar;
        public bool SupportIStronglyTypedId => Features.SupportIStronglyTypedId;
        public bool SupportIStronglyTypedId_UnderlyingType => Features.SupportIStronglyTypedId_UnderlyingType;
        public bool SupportIStronglyTypedIdOfT => Features.SupportIStronglyTypedIdOfT;

        public bool SupportDisallowNullAttribute => Features.SupportDisallowNullAttribute;

        private const string TypeConverterSuffix = "TypeConverter";
        private const string SystemTextJsonConverterSuffix = "JsonConverter";
        private const string NewtonsoftJsonConverterSuffix = "NewtonsoftJsonConverter";
        private const string MongoDbConverterSuffix = "BsonConverter";
        private const string YamlConverterSuffix = "YamlConverter";
        private const string TomlConverterSuffix = "TomlConverter";

        public string TypeConverterTypeName => Name + TypeConverterSuffix;
        public string SystemTextJsonConverterTypeName => Name + SystemTextJsonConverterSuffix;
        public string NewtonsoftJsonConverterTypeName => Name + NewtonsoftJsonConverterSuffix;
        public string MongoDbConverterTypeName => Name + MongoDbConverterSuffix;
        public string YamlConverterTypeName => Name + YamlConverterSuffix;
        public string TomlConverterTypeName => Name + TomlConverterSuffix;

        /// <summary>Gets the converters whose nested type is already declared by the user.</summary>
        public StronglyTypedIdConverters UserDeclaredConverters { get; }

        /// <summary>Gets the modifiers of the declaration of a generated converter: <c>public</c>, unless the user declares the type and chooses its accessibility.</summary>
        public string GetConverterModifiers(StronglyTypedIdConverters converter) => (UserDeclaredConverters & converter) == converter ? "" : "public ";

        public string ValueTypeShortName { get; }
        public string ValueTypeCSharpTypeName { get; }
        public string ValueTypeCSharpNullableTypeName { get; }
        public string CSharpNullableTypeName { get; }

        /// <summary>Gets a value indicating whether the underlying type has a public <c>ToString(string, IFormatProvider)</c> method.</summary>
        public bool ValueTypeHasToStringFormat { get; }

        /// <summary>Gets the most complete public <c>TryFormat(Span&lt;char&gt;, ...)</c> method of the underlying type.</summary>
        public TryFormatSignature ValueTypeTryFormat_Char { get; }

        /// <summary>Gets the most complete public <c>TryFormat(Span&lt;byte&gt;, ...)</c> method of the underlying type.</summary>
        public TryFormatSignature ValueTypeTryFormat_Utf8 { get; }

        public bool IsValueTypeNullable => IdType is IdType.System_String;
        public bool UseGuidVersion7 => GuidGenerationStrategy is GuidGenerationStrategy.Version7 && SupportGuidCreateVersion7;
        public bool ValueTypeHasParseReadOnlySpan => IdType != IdType.MongoDB_Bson_ObjectId && SupportReadOnlySpanChar;

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is AttributeInfo attributeInfo && Equals(attributeInfo);

        public bool Equals([NotNullWhen(true)] AttributeInfo? other)
        {
            // Do not use TypeSymbol as it cannot be compared across Compilation.
            return other is not null
                && IsReferenceType == other.IsReferenceType
                && PartialTypeContext == other.PartialTypeContext
                && IdType == other.IdType
                && TypeName == other.TypeName
                && Options == other.Options
                && Features == other.Features
                && IsSealed == other.IsSealed
                && IsCtorDefined == other.IsCtorDefined
                && IsNewDefined == other.IsNewDefined
                && IsFieldDefined == other.IsFieldDefined
                && IsValueDefined == other.IsValueDefined
                && IsValueAsStringDefined == other.IsValueAsStringDefined
                && IsToStringDefined == other.IsToStringDefined
                && IsGetHashcodeDefined == other.IsGetHashcodeDefined
                && IsEqualsDefined == other.IsEqualsDefined
                && IsIEquatableEqualsDefined == other.IsIEquatableEqualsDefined
                && IsOpEqualsDefined == other.IsOpEqualsDefined
                && IsOpNotEqualsDefined == other.IsOpNotEqualsDefined
                && IsTryParseDefined_String == other.IsTryParseDefined_String
                && IsTryParseDefined_ReadOnlySpan == other.IsTryParseDefined_ReadOnlySpan
                && IsParseDefined_String == other.IsParseDefined_String
                && IsParseDefined_ReadOnlySpan == other.IsParseDefined_ReadOnlySpan
                && IsTryParseDefined_Utf8 == other.IsTryParseDefined_Utf8
                && IsParseDefined_Utf8 == other.IsParseDefined_Utf8
                && IsToStringFormatDefined == other.IsToStringFormatDefined
                && IsTryFormatDefined_Char == other.IsTryFormatDefined_Char
                && IsTryFormatDefined_Utf8 == other.IsTryFormatDefined_Utf8
                && ValueTypeHasToStringFormat == other.ValueTypeHasToStringFormat
                && ValueTypeTryFormat_Char == other.ValueTypeTryFormat_Char
                && ValueTypeTryFormat_Utf8 == other.ValueTypeTryFormat_Utf8
                && UserDeclaredConverters == other.UserDeclaredConverters
                && IsOpLessThanDefined == other.IsOpLessThanDefined
                && IsOpGreaterThanDefined == other.IsOpGreaterThanDefined
                && IsOpLessThanOrEqualDefined == other.IsOpLessThanOrEqualDefined
                && IsOpGreaterThanOrEqualDefined == other.IsOpGreaterThanOrEqualDefined
                && ImplementsIComparable == other.ImplementsIComparable
                && ImplementsIComparable_CompareTo == other.ImplementsIComparable_CompareTo
                && ImplementsIComparableOfT == other.ImplementsIComparableOfT
                && ImplementsIComparableOfT_CompareTo == other.ImplementsIComparableOfT_CompareTo;
        }

        public override int GetHashCode()
        {
            var hashcode = new HashCode();
            hashcode.Add(IsReferenceType);
            hashcode.Add(PartialTypeContext);
            hashcode.Add(IdType);
            hashcode.Add(TypeName, StringComparer.Ordinal);
            hashcode.Add(Options);
            hashcode.Add(Features);
            hashcode.Add(IsSealed);
            hashcode.Add(IsCtorDefined);
            hashcode.Add(IsNewDefined);
            hashcode.Add(IsFieldDefined);
            hashcode.Add(IsValueDefined);
            hashcode.Add(IsValueAsStringDefined);
            hashcode.Add(IsToStringDefined);
            hashcode.Add(IsGetHashcodeDefined);
            hashcode.Add(IsEqualsDefined);
            hashcode.Add(IsIEquatableEqualsDefined);
            hashcode.Add(IsOpEqualsDefined);
            hashcode.Add(IsOpNotEqualsDefined);
            hashcode.Add(IsTryParseDefined_String);
            hashcode.Add(IsTryParseDefined_ReadOnlySpan);
            hashcode.Add(IsParseDefined_String);
            hashcode.Add(IsParseDefined_ReadOnlySpan);
            hashcode.Add(IsTryParseDefined_Utf8);
            hashcode.Add(IsParseDefined_Utf8);
            hashcode.Add(IsToStringFormatDefined);
            hashcode.Add(IsTryFormatDefined_Char);
            hashcode.Add(IsTryFormatDefined_Utf8);
            hashcode.Add(ValueTypeHasToStringFormat);
            hashcode.Add(ValueTypeTryFormat_Char);
            hashcode.Add(ValueTypeTryFormat_Utf8);
            hashcode.Add(UserDeclaredConverters);
            hashcode.Add(IsOpLessThanDefined);
            hashcode.Add(IsOpGreaterThanDefined);
            hashcode.Add(IsOpLessThanOrEqualDefined);
            hashcode.Add(IsOpGreaterThanOrEqualDefined);
            hashcode.Add(ImplementsIComparable);
            hashcode.Add(ImplementsIComparable_CompareTo);
            hashcode.Add(ImplementsIComparableOfT);
            hashcode.Add(ImplementsIComparableOfT_CompareTo);
            return hashcode.ToHashCode();
        }

        public bool CanImplementISpanParsable()
        {
            return SupportStaticInterfaces && SupportISpanParsable && SupportReadOnlySpanChar && ValueTypeHasParseReadOnlySpan;
        }

        public bool CanImplementIParsable()
        {
            return SupportStaticInterfaces && SupportIParsable && SupportReadOnlySpanChar;
        }

        public bool CanImplementIUtf8SpanParsable()
        {
            return SupportStaticInterfaces && SupportIUtf8SpanParsable && SupportReadOnlySpanChar;
        }

        public bool CanImplementIFormattable()
        {
            return SupportIFormattable;
        }

        public bool CanImplementISpanFormattable()
        {
            return SupportIFormattable && SupportISpanFormattable && SupportReadOnlySpanChar;
        }

        public bool CanImplementIUtf8SpanFormattable()
        {
            return SupportIFormattable && SupportIUtf8SpanFormattable && SupportReadOnlySpanChar;
        }

        public bool CanGenerateTypeConverter()
        {
            return SupportTypeConverter && (Converters & StronglyTypedIdConverters.System_ComponentModel_TypeConverter) == StronglyTypedIdConverters.System_ComponentModel_TypeConverter;
        }

        public bool CanGenerateSystemTextJsonConverter()
        {
            return SupportSystemTextJsonConverter && (Converters & StronglyTypedIdConverters.System_Text_Json) == StronglyTypedIdConverters.System_Text_Json;
        }

        public bool CanGenerateNewtonsoftJsonConverter()
        {
            return SupportNewtonsoftJsonConverter && (Converters & StronglyTypedIdConverters.Newtonsoft_Json) == StronglyTypedIdConverters.Newtonsoft_Json;
        }

        public bool CanGenerateMongoDbConverter()
        {
            return SupportMongoDbConverter && (Converters & StronglyTypedIdConverters.MongoDB_Bson_Serialization) == StronglyTypedIdConverters.MongoDB_Bson_Serialization;
        }

        public bool CanGenerateYamlConverter()
        {
            return SupportYamlConverter && (Converters & StronglyTypedIdConverters.Meziantou_Framework_Yaml) == StronglyTypedIdConverters.Meziantou_Framework_Yaml;
        }

        public bool CanGenerateTomlConverter()
        {
            return SupportTomlConverter && (Converters & StronglyTypedIdConverters.Meziantou_Framework_Toml) == StronglyTypedIdConverters.Meziantou_Framework_Toml;
        }

        public bool MustImplementComparable()
        {
            return ImplementsIComparable || ImplementsIComparableOfT;
        }

        private static string GetCSharpTypeName(IdType type)
        {
            return type switch
            {
                IdType.System_Boolean => "bool",
                IdType.System_Byte => "byte",
                IdType.System_DateTime => "global::System.DateTime",
                IdType.System_DateTimeOffset => "global::System.DateTimeOffset",
                IdType.System_Decimal => "decimal",
                IdType.System_Double => "double",
                IdType.System_Guid => "global::System.Guid",
                IdType.System_Half => "global::System.Half",
                IdType.System_Int16 => "short",
                IdType.System_Int32 => "int",
                IdType.System_Int64 => "long",
                IdType.System_Int128 => "global::System.Int128",
                IdType.System_Numerics_BigInteger => "global::System.Numerics.BigInteger",
                IdType.System_SByte => "sbyte",
                IdType.System_Single => "float",
                IdType.System_String => "string",
                IdType.System_UInt16 => "ushort",
                IdType.System_UInt32 => "uint",
                IdType.System_UInt64 => "ulong",
                IdType.System_UInt128 => "global::System.UInt128",
                IdType.MongoDB_Bson_ObjectId => "global::MongoDB.Bson.ObjectId",
                _ => throw new ArgumentException($"Type '{type}' not supported", nameof(type)),
            };
        }
    }

    /// <summary>
    /// Options set on an attribute. A <see langword="null"/> value means the option is not set.
    /// </summary>
    internal sealed record StronglyTypedIdOptions(
        bool? GenerateSystemTextJsonConverter,
        bool? GenerateNewtonsoftJsonConverter,
        bool? GenerateSystemComponentModelTypeConverter,
        bool? GenerateMongoDBBsonSerialization,
        bool? AddCodeGeneratedAttribute,
        StringComparison? StringComparison,
        bool? GenerateToStringAsRecord,
        GuidGenerationStrategy? GuidGenerationStrategy,
        bool? GenerateYamlConverter,
        bool? GenerateTomlConverter)
    {
        public static StronglyTypedIdOptions Empty { get; } = new(null, null, null, null, null, null, null, null, null, null);

        /// <summary>Returns the current options where the options that are not set use the values from <paramref name="defaults"/>.</summary>
        public StronglyTypedIdOptions Merge(StronglyTypedIdOptions defaults)
        {
            return new StronglyTypedIdOptions(
                GenerateSystemTextJsonConverter ?? defaults.GenerateSystemTextJsonConverter,
                GenerateNewtonsoftJsonConverter ?? defaults.GenerateNewtonsoftJsonConverter,
                GenerateSystemComponentModelTypeConverter ?? defaults.GenerateSystemComponentModelTypeConverter,
                GenerateMongoDBBsonSerialization ?? defaults.GenerateMongoDBBsonSerialization,
                AddCodeGeneratedAttribute ?? defaults.AddCodeGeneratedAttribute,
                StringComparison ?? defaults.StringComparison,
                GenerateToStringAsRecord ?? defaults.GenerateToStringAsRecord,
                GuidGenerationStrategy ?? defaults.GuidGenerationStrategy,
                GenerateYamlConverter ?? defaults.GenerateYamlConverter,
                GenerateTomlConverter ?? defaults.GenerateTomlConverter);
        }
    }

    /// <summary>
    /// Returns the shape of a <c>TryFormat(Span&lt;T&gt; destination, out int written, ReadOnlySpan&lt;char&gt; format[, IFormatProvider? provider])</c> method.
    /// </summary>
    private static TryFormatSignature GetTryFormatSignature(IMethodSymbol method, SpecialType destinationElementType)
    {
        if (method.ReturnType.SpecialType is not SpecialType.System_Boolean)
            return TryFormatSignature.None;

        var parameters = method.Parameters;
        if (parameters.Length is not (3 or 4))
            return TryFormatSignature.None;

        if (!IsSpanOf(parameters[0].Type, destinationElementType)
            || parameters[1] is not { RefKind: RefKind.Out, Type.SpecialType: SpecialType.System_Int32 }
            || !IsReadOnlySpanOf(parameters[2].Type, SpecialType.System_Char))
        {
            return TryFormatSignature.None;
        }

        if (parameters.Length is 3)
            return TryFormatSignature.Format;

        if (IsFormatProvider(parameters[3].Type))
            return TryFormatSignature.FormatAndProvider;

        return TryFormatSignature.None;
    }

    private enum TryFormatSignature
    {
        None,
        Format,
        FormatAndProvider,
    }

    [Flags]
    private enum StronglyTypedIdConverters
    {
        None = 0x0,
        System_Text_Json = 0x1,
        Newtonsoft_Json = 0x2,
        System_ComponentModel_TypeConverter = 0x4,
        MongoDB_Bson_Serialization = 0x8,
        Meziantou_Framework_Yaml = 0x10,
        Meziantou_Framework_Toml = 0x20,
    }

    internal enum GuidGenerationStrategy
    {
        None,
        Version4,
        Version7,
    }

    internal enum IdType
    {
        Unknown,
        System_Boolean,
        System_Byte,
        System_DateTime,
        System_DateTimeOffset,
        System_Decimal,
        System_Double,
        System_Guid,
        System_Half,
        System_Int16,
        System_Int32,
        System_Int64,
        System_Int128,
        System_Numerics_BigInteger,
        System_SByte,
        System_Single,
        System_String,
        System_UInt16,
        System_UInt32,
        System_UInt64,
        System_UInt128,
        MongoDB_Bson_ObjectId,
    }

    /// <param name="Keyword">The keyword of the declaration (<c>class</c>, <c>record struct</c>, ...).</param>
    /// <param name="Namespace">The namespace, escaped to be written in C# code.</param>
    /// <param name="HintNamespace">The namespace, not escaped, used to compute the hint name.</param>
    /// <param name="Name">The name of the type, not escaped.</param>
    private sealed record PartialTypeContext(string Keyword, string? Namespace, string? HintNamespace, string Name)
    {
        public PartialTypeContext? Parent { get; set; }
    }

}
