using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;

namespace Meziantou.Framework.Yaml.SourceGeneration;

/// <summary>
/// The custom collections that cannot be filled once created, and the collections and the options of F#. The rules mirror
/// <c>YamlReadOnlyCollectionShape</c> and <c>YamlFSharpTypes</c> of the reflection-based serializer.
/// </summary>
public sealed partial class YamlSerializerContextGenerator
{
    private const string FSharpCoreNamespace = "Microsoft.FSharp.Core";
    private const string FSharpCollectionsNamespace = "Microsoft.FSharp.Collections";

    /// <summary>Matches a dictionary. <paramref name="constructor"/> is null when the type cannot be created from its entries.</summary>
    private static bool TryGetReadOnlyDictionaryTypes(KnownTypes knownTypes, ITypeSymbol type, out ITypeSymbol keyType, out ITypeSymbol valueType, out IMethodSymbol? constructor)
    {
        keyType = null!;
        valueType = null!;
        constructor = null;
        if (!IsCustomEnumerable(knownTypes, type, out var named))
        {
            return false;
        }

        var interfaceType = GetSingleInterface(named, symbol => KnownTypes.IsConstructedFrom(symbol, knownTypes.IReadOnlyDictionaryOfTKeyTValue)) ??
            GetSingleInterface(named, symbol => KnownTypes.IsConstructedFrom(symbol, knownTypes.IDictionaryOfTKeyTValue));
        if (interfaceType is null)
        {
            return false;
        }

        var arguments = interfaceType.TypeArguments;
        constructor = GetContentConstructor(
            named,
            parameterType => IsDictionary(parameterType, knownTypes.IReadOnlyDictionaryOfTKeyTValue),
            parameterType => IsDictionary(parameterType, knownTypes.IDictionaryOfTKeyTValue),
            parameterType => IsDictionary(parameterType, knownTypes.DictionaryOfTKeyTValue),
            parameterType => IsEnumerableOfPairs(parameterType, static pair => KnownTypes.HasFullName(pair, "System.Collections.Generic", "KeyValuePair`2")),
            parameterType => IsEnumerableOfPairs(parameterType, IsTuple));
        if (IsSerializedAsObject(knownTypes, named, constructor))
        {
            return false;
        }

        keyType = arguments[0];
        valueType = arguments[1];
        return true;

        bool IsDictionary(ITypeSymbol parameterType, INamedTypeSymbol? definition)
            => parameterType is INamedTypeSymbol parameter && KnownTypes.IsConstructedFrom(parameter, definition) && HasSameArguments(parameter);

        bool IsEnumerableOfPairs(ITypeSymbol parameterType, Func<INamedTypeSymbol, bool> isPair)
            => parameterType is INamedTypeSymbol parameter &&
               KnownTypes.IsConstructedFrom(parameter, SpecialType.System_Collections_Generic_IEnumerable_T) &&
               parameter.TypeArguments[0] is INamedTypeSymbol pair &&
               isPair(pair) &&
               HasSameArguments(pair);

        bool HasSameArguments(INamedTypeSymbol symbol)
            => SymbolEqualityComparer.Default.Equals(symbol.TypeArguments[0], arguments[0]) && SymbolEqualityComparer.Default.Equals(symbol.TypeArguments[1], arguments[1]);
    }

    /// <summary>Matches a sequence. <paramref name="constructor"/> is null when the type cannot be created from its elements.</summary>
    private static bool TryGetReadOnlyCollectionElementType(KnownTypes knownTypes, ITypeSymbol type, out ITypeSymbol elementType, out IMethodSymbol? constructor)
    {
        elementType = null!;
        constructor = null;

        // A dictionary is also a sequence of its entries
        if (!IsCustomEnumerable(knownTypes, type, out var named) ||
            TryGetReadOnlyDictionaryTypes(knownTypes, type, out _, out _, out _) ||
            GetSingleInterface(named, static symbol => KnownTypes.IsConstructedFrom(symbol, SpecialType.System_Collections_Generic_IEnumerable_T)) is not { } interfaceType)
        {
            return false;
        }

        var element = interfaceType.TypeArguments[0];
        constructor = GetContentConstructor(
            named,
            parameterType => IsSequence(parameterType, SpecialType.System_Collections_Generic_IEnumerable_T),
            parameterType => IsSequence(parameterType, SpecialType.System_Collections_Generic_IReadOnlyCollection_T),
            parameterType => IsSequence(parameterType, SpecialType.System_Collections_Generic_IReadOnlyList_T),
            parameterType => IsSequence(parameterType, SpecialType.System_Collections_Generic_ICollection_T),
            parameterType => IsSequence(parameterType, SpecialType.System_Collections_Generic_IList_T),
            parameterType => TryGetListElementType(knownTypes, parameterType, out var listElement) && SymbolEqualityComparer.Default.Equals(listElement, element),
            parameterType => TryGetArrayElementType(parameterType, out var arrayElement) && SymbolEqualityComparer.Default.Equals(arrayElement, element));
        if (IsSerializedAsObject(knownTypes, named, constructor))
        {
            return false;
        }

        elementType = element;
        return true;

        bool IsSequence(ITypeSymbol parameterType, SpecialType definition)
            => parameterType is INamedTypeSymbol parameter && KnownTypes.IsConstructedFrom(parameter, definition) && SymbolEqualityComparer.Default.Equals(parameter.TypeArguments[0], element);
    }

    /// <summary>Gets whether an enumerable type is not a collection and would be written with members that do not hold its content.</summary>
    private static bool IsEnumerableWithLostContent(KnownTypes knownTypes, INamedTypeSymbol type)
        => IsCustomEnumerable(knownTypes, type, out _) && !IsSerializedAsObject(knownTypes, type, contentConstructor: null);

    private static bool IsCustomEnumerable(KnownTypes knownTypes, ITypeSymbol type, out INamedTypeSymbol named)
    {
        named = (type as INamedTypeSymbol)!;
        return named is { TypeKind: TypeKind.Class or TypeKind.Struct or TypeKind.Interface, IsRefLikeType: false } &&
            named.AllInterfaces.Any(static symbol => symbol.SpecialType == SpecialType.System_Collections_IEnumerable) &&
            !IsDeclaredInSystemNamespace(named) &&
            !IsKnownScalar(knownTypes, named) &&
            !IsYamlNodeType(knownTypes, named) &&
            !HasYamlConverterAttribute(knownTypes, named) &&
            !TryGetCSharpUnionCaseParameters(named, out _) &&
            !IsFSharpUnion(named) &&
            !named.AllInterfaces.Any(symbol => KnownTypes.IsConstructedFrom(symbol, knownTypes.IAsyncEnumerableOfT));
    }

    /// <summary>Gets whether an enumerable type can be written as a mapping of its members without losing its content.</summary>
    private static bool IsSerializedAsObject(KnownTypes knownTypes, INamedTypeSymbol type, IMethodSymbol? contentConstructor)
    {
        if (IsPolymorphic(knownTypes, type))
        {
            return true;
        }

        // Its constructor accepts the values of its Head and Tail properties
        if (IsFSharpList(type))
        {
            return false;
        }

        var declaredIgnoreCondition = GetDeclaredIgnoreCondition(knownTypes, type);
        var properties = new List<IPropertySymbol>();
        foreach (var member in GetInstanceMembers(type))
        {
            if (IsIgnoredAlways(knownTypes, member, declaredIgnoreCondition) ||
                (TryGetIgnoreCondition(knownTypes, member, out var condition) && condition == IgnoreWhenReading))
            {
                continue;
            }

            if (HasAttribute(knownTypes, member, knownTypes.YamlExtensionDataAttribute))
            {
                return true;
            }

            var isIncluded = HasAttribute(knownTypes, member, knownTypes.YamlIncludeAttribute);
            if (member is IFieldSymbol { IsReadOnly: false } && isIncluded)
            {
                return true;
            }

            if (member is not IPropertySymbol { IsIndexer: false, GetMethod: { } getMethod } property ||
                (getMethod.DeclaredAccessibility != Accessibility.Public && !isIncluded))
            {
                continue;
            }

            if ((property.SetMethod is { } setMethod && (setMethod.DeclaredAccessibility == Accessibility.Public || isIncluded)) ||
                HasAttribute(knownTypes, property, knownTypes.YamlObjectCreationHandlingAttribute))
            {
                return true;
            }

            if (getMethod.DeclaredAccessibility == Accessibility.Public)
            {
                properties.Add(property);
            }
        }

        if (HasAttribute(knownTypes, type, knownTypes.YamlObjectCreationHandlingAttribute))
        {
            return true;
        }

        // The parameter that receives the content is not a member, so the content is not in the members. The types are
        // compared, as the parameter of a dictionary can have the name of its Values property.
        if (contentConstructor?.Parameters[0] is { } contentParameter &&
            !properties.Any(property => IsSameName(property, contentParameter) && (IsAssignableTo(property.Type, contentParameter.Type) || IsAssignableTo(contentParameter.Type, property.Type))))
        {
            return false;
        }

        return !type.IsAbstract && type.InstanceConstructors.Any(constructor =>
            (constructor.DeclaredAccessibility == Accessibility.Public || HasAttribute(knownTypes, constructor, knownTypes.YamlConstructorAttribute)) &&
            constructor.Parameters.Length != 0 &&
            constructor.Parameters.All(parameter => properties.Any(property => IsSameName(property, parameter))));

        static bool IsSameName(IPropertySymbol property, IParameterSymbol parameter) => string.Equals(property.Name, parameter.Name, StringComparison.OrdinalIgnoreCase);

        static bool IsAssignableTo(ITypeSymbol source, ITypeSymbol target)
        {
            for (var current = source; current is not null; current = current.BaseType)
            {
                if (SymbolEqualityComparer.Default.Equals(current, target))
                {
                    return true;
                }
            }

            return source.AllInterfaces.Any(symbol => SymbolEqualityComparer.Default.Equals(symbol, target));
        }
    }

    private static IEnumerable<ISymbol> GetInstanceMembers(INamedTypeSymbol type)
    {
        IEnumerable<INamedTypeSymbol> types = type.TypeKind is TypeKind.Interface ? type.AllInterfaces.Insert(0, type) : GetBaseTypesAndSelf(type);
        return types.SelectMany(static current => current.GetMembers()).Where(static member => !member.IsStatic && member is IPropertySymbol or IFieldSymbol);
    }

    private static IEnumerable<INamedTypeSymbol> GetBaseTypesAndSelf(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            yield return current;
        }
    }

    private static bool IsPolymorphic(KnownTypes knownTypes, INamedTypeSymbol type)
        => GetBaseTypesAndSelf(type).Concat(type.AllInterfaces).Any(symbol =>
            HasAttribute(knownTypes, symbol, knownTypes.YamlPolymorphicAttribute) || HasAttribute(knownTypes, symbol, knownTypes.YamlDerivedTypeAttribute));

    private static INamedTypeSymbol? GetSingleInterface(INamedTypeSymbol type, Func<INamedTypeSymbol, bool> predicate)
    {
        INamedTypeSymbol? result = null;
        foreach (var interfaceType in type.AllInterfaces)
        {
            if (!predicate(interfaceType))
            {
                continue;
            }

            if (result is not null)
            {
                return null;
            }

            result = interfaceType;
        }

        return result;
    }

    private static IMethodSymbol? GetContentConstructor(INamedTypeSymbol type, params Func<ITypeSymbol, bool>[] parameterPredicates)
    {
        if (type.IsAbstract || type.TypeKind is TypeKind.Interface)
        {
            return null;
        }

        foreach (var predicate in parameterPredicates)
        {
            foreach (var constructor in type.InstanceConstructors)
            {
                if (constructor is { DeclaredAccessibility: Accessibility.Public, Parameters: [{ RefKind: RefKind.None } parameter] } && predicate(parameter.Type))
                {
                    return constructor;
                }
            }
        }

        return null;
    }

    private static bool IsTuple(INamedTypeSymbol type) => KnownTypes.HasFullName(type, "System", "Tuple`2");

    /// <summary>Gets the expression creating a collection from the <c>elements</c> local, a list.</summary>
    private static string GetReadOnlyCollectionCreationExpression(KnownTypes knownTypes, ITypeSymbol type)
    {
        _ = TryGetReadOnlyCollectionElementType(knownTypes, type, out _, out var constructor);
        var typeName = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (IsFSharpList(type))
        {
            return "global::" + FSharpCollectionsNamespace + ".ListModule.OfSeq(elements)";
        }

        return constructor is null
            ? GetCannotCreateExpression("elements", typeName)
            : "new " + typeName + "(" + (constructor.Parameters[0].Type is IArrayTypeSymbol ? "elements.ToArray()" : "elements") + ")";
    }

    /// <summary>Gets the expression creating a dictionary from the <c>dictionary</c> local.</summary>
    private static string GetReadOnlyDictionaryCreationExpression(KnownTypes knownTypes, ITypeSymbol type)
    {
        _ = TryGetReadOnlyDictionaryTypes(knownTypes, type, out _, out _, out var constructor);
        var typeName = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (constructor is null)
        {
            return GetCannotCreateExpression("dictionary", typeName);
        }

        var acceptsTuples = constructor.Parameters[0].Type is INamedTypeSymbol { TypeArguments: [INamedTypeSymbol element] } && IsTuple(element);
        return "new " + typeName + "(" + (acceptsTuples ? "global::System.Linq.Enumerable.Select(dictionary, static entry => global::System.Tuple.Create(entry.Key, entry.Value))" : "dictionary") + ")";
    }

    /// <summary>Gets an expression of the type of the collection that throws, as the type can only be written.</summary>
    private static string GetCannotCreateExpression(string localName, string typeName)
        => localName + " is null ? default(" + typeName + ")! : throw new global::System.NotSupportedException(\"Type '\" + typeof(" + typeName + ") + \"' cannot be deserialized: it has no public constructor that accepts its content. Add a constructor whose only parameter is an IEnumerable<T>, or an IReadOnlyDictionary<TKey, TValue> for a dictionary, or register a converter.\")";

    private static string GetEnumerableExpression(string valueExpression, bool isCustomCollection, string interfaceName)
        => isCustomCollection ? "((" + interfaceName + ")" + valueExpression + ")" : valueExpression;

    private static string GetEntriesTypeName(ITypeSymbol keyType, ITypeSymbol valueType)
        => "global::System.Collections.Generic.IEnumerable<global::System.Collections.Generic.KeyValuePair<" + keyType.ToDisplayString(FullyQualifiedNullableFormat) + ", " + valueType.ToDisplayString(FullyQualifiedNullableFormat) + ">>";

    /// <summary>Emits the statements writing a null collection or a reference to a collection already written, neither of which exists for a struct.</summary>
    private static void EmitWriteNullOrReference(StringBuilder builder, ITypeSymbol type)
    {
        if (type.IsValueType)
        {
            return;
        }

        builder.AppendLine("        if (value is null)");
        builder.AppendLine("        {");
        builder.AppendLine("            writer.WriteNullValue();");
        builder.AppendLine("            return;");
        builder.AppendLine("        }");
        builder.AppendLine();
        builder.AppendLine("        if (writer.TryWriteReference(value)) { return; }");
        builder.AppendLine();
    }

    private static bool IsFSharpList(ITypeSymbol type) => KnownTypes.HasFullName(type, FSharpCollectionsNamespace, "FSharpList`1");

    private static bool TryGetFSharpOptionValueType(ITypeSymbol type, out ITypeSymbol valueType)
    {
        if (type is INamedTypeSymbol { TypeArguments: [var argument] } &&
            (KnownTypes.HasFullName(type, FSharpCoreNamespace, "FSharpOption`1") || KnownTypes.HasFullName(type, FSharpCoreNamespace, "FSharpValueOption`1")))
        {
            valueType = argument;
            return true;
        }

        valueType = null!;
        return false;
    }

    private static bool CanOptionValueBeNull(ITypeSymbol valueType)
        => valueType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T || TryGetFSharpOptionValueType(valueType, out _);

    /// <summary>Gets whether a type is a discriminated union, other than the list and the options, which have their own representation.</summary>
    private static bool IsFSharpUnion(INamedTypeSymbol type)
    {
        if (IsFSharpList(type) || TryGetFSharpOptionValueType(type, out _))
        {
            return false;
        }

        // The arguments of the attribute start with SourceConstructFlags: the kind is in its first 5 bits, and SumType is 1
        return GetBaseTypesAndSelf(type).Any(static current => current.GetAttributes().Any(static attribute =>
            KnownTypes.HasFullName(attribute.AttributeClass, FSharpCoreNamespace, "CompilationMappingAttribute") &&
            attribute.ConstructorArguments is [{ Value: int flags }, ..] &&
            (flags & 31) == 1));
    }

    private static void EmitWriteFSharpOption(KnownTypes knownTypes, StringBuilder builder, SourceGenerationOptionsModel sourceGenerationOptions, ITypeSymbol type, ITypeSymbol valueType, Dictionary<ITypeSymbol, int> indexByType)
    {
        builder.Append("        if (").Append(type.IsValueType ? "value.IsValueNone" : "value is null").AppendLine(")");
        builder.AppendLine("        {");
        builder.AppendLine("            writer.WriteNullValue();");
        builder.AppendLine("            return;");
        builder.AppendLine("        }");
        builder.AppendLine();
        builder.AppendLine("        var element = value.Value;");
        if (!valueType.IsValueType)
        {
            builder.AppendLine("        if (element is null)");
            builder.AppendLine("        {");
            builder.Append("            throw new global::System.NotSupportedException(\"'Some null' of type '\" + typeof(").Append(type.ToDisplayString(FullyQualifiedTypeFormat)).AppendLine(") + \"' cannot be serialized: it would be read back as 'None'.\");");
            builder.AppendLine("        }");
        }

        EmitWriteKnownType(knownTypes, builder, sourceGenerationOptions, valueType, indexByType, "element", indent: "        ");
        builder.AppendLine("    }");
    }

    private static void EmitReadFSharpOption(KnownTypes knownTypes, StringBuilder builder, SourceGenerationOptionsModel sourceGenerationOptions, ITypeSymbol type, ITypeSymbol valueType, Dictionary<ITypeSymbol, int> indexByType)
    {
        builder.AppendLine("        if (reader.TokenType == global::Meziantou.Framework.Yaml.Serialization.YamlTokenType.Scalar && global::Meziantou.Framework.Yaml.Serialization.YamlScalar.IsNull(reader))");
        builder.AppendLine("        {");
        builder.AppendLine("            reader.Read();");
        builder.AppendLine("            return default;");
        builder.AppendLine("        }");
        builder.AppendLine();
        EmitReadKnownType(knownTypes, builder, sourceGenerationOptions, valueType, indexByType, "element", indent: "        ");
        if (!valueType.IsValueType)
        {
            builder.AppendLine("        if (element is null) { return default; }");
        }

        builder.Append("        return ").Append(type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).AppendLine(".Some(element);");
        builder.AppendLine("    }");
    }
}
