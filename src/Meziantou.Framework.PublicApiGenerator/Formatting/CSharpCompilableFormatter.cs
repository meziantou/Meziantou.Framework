using System.Collections.Immutable;

namespace Meziantou.Framework.PublicApiGenerator;

/// <summary>
/// Formats symbols as the compilable stubs written by <see cref="PublicApi.Generate(string, PublicApiOptions?)"/>.
/// The output is used to track API changes, so it must only depend on the API: the symbols of the model are sorted when it is read
/// (see <see cref="PublicApiOrdering"/>), and the formatter writes them in that order.
/// </summary>
/// <remarks>
/// Multi-line members are written relative to the indentation of the member. Nested types are referenced through their containing types,
/// each of them with its own type arguments.
/// </remarks>
internal sealed class CSharpCompilableFormatter
{
    private readonly PublicApiFormattingOptions _options;
    private readonly PublicApiAssembly? _assembly;
    private readonly bool _textOnly;
    private readonly CSharpNameTable? _names;

    // The names declared around the declaration being written. It is null when the references must not be qualified with global::.
    private CSharpNameScope? _scope;

    /// <param name="options">The options of the formatter.</param>
    /// <param name="assembly">The assembly that declares the symbols. It is used to find the attributes that refer to a type that is not visible.</param>
    /// <param name="textOnly">Whether to create text-only writers (see <see cref="DeclarationWriter"/>), for the callers that write to a text-only writer.</param>
    /// <param name="names">The names of the generated files. When it is set, the ambiguous references are qualified with <c>global::</c>.</param>
    public CSharpCompilableFormatter(PublicApiFormattingOptions options, PublicApiAssembly? assembly, bool textOnly = false, CSharpNameTable? names = null)
    {
        _options = options;
        _assembly = assembly;
        _textOnly = textOnly;
        _names = names;
    }

    /// <summary>Gets a formatter that writes the references without taking the names declared around them into account. It is only used to write type references and attributes.</summary>
    public static CSharpCompilableFormatter Unscoped { get; } = new(new PublicApiFormattingOptions(), assembly: null);

    public void WriteSymbol(DeclarationWriter writer, PublicApiSymbol symbol)
    {
        switch (symbol)
        {
            case PublicApiType type:
                WriteType(writer, type);
                break;

            case PublicApiMethod { AssociatedSymbol: { } associatedSymbol }:
                WriteSymbol(writer, associatedSymbol);
                break;

            case PublicApiField field:
                if (field.DeclaringType?.TypeKind == PublicApiTypeKind.Enum)
                {
                    WriteEnumMember(writer, field);
                }
                else
                {
                    WriteField(writer, field);
                }

                break;

            case PublicApiProperty property:
                WriteProperty(writer, property, GetImplementedMembers(property)[0]);
                break;

            case PublicApiEvent @event:
                WriteEvent(writer, @event, GetImplementedMembers(@event)[0]);
                break;

            case PublicApiMethod { MethodKind: PublicApiMethodKind.Constructor } constructor:
                WriteConstructor(writer, constructor);
                break;

            case PublicApiMethod method:
                WriteMethod(writer, method, GetImplementedMembers(method)[0]);
                break;
        }
    }

    // By default, [RequiresPreviewFeatures] is the only assembly attribute that is written. Otherwise, the attributes are filtered as the other ones,
    // except the ones that depend on the target framework, which is written in the header of the files.
    public string FormatAssemblyAttributes(PublicApiAssembly assembly, bool includeAllAttributes)
    {
        var writer = new DeclarationWriter(_options.NewLine, textOnly: true);
        var attributes = includeAllAttributes
            ? GetAttributes(assembly.Attributes).Where(static attribute => !CSharpSyntaxFacts.ExcludedAssemblyAttributes.Contains(attribute.AttributeType.FullName))
            : assembly.Attributes.Where(static attribute => string.Equals(attribute.AttributeType.FullName, CSharpSyntaxFacts.RequiresPreviewFeaturesAttributeFullName, StringComparison.Ordinal));
        foreach (var attribute in attributes)
        {
            writer.Punctuation("[");
            writer.Keyword("assembly");
            writer.Punctuation(":");
            writer.Space();
            WriteAttributeContent(writer, attribute);
            writer.Punctuation("]");
            writer.WriteLine();
        }

        return writer.GetText();
    }

    public void WriteType(DeclarationWriter writer, PublicApiType type)
    {
        var scope = _scope;
        try
        {
            _scope ??= _names is null ? null : CSharpNameScope.CreateNamespaceScope(_names, type.Namespace);
            WriteTypeCore(writer, type);
        }
        finally
        {
            _scope = scope;
        }
    }

    private void WriteTypeCore(DeclarationWriter writer, PublicApiType type)
    {
        var hasInlineArrayField = type.Members.Any(static member => member is PublicApiField { IsStatic: false });
        var mustWriteInlineArrayField = !hasInlineArrayField && type.InlineArrayElementType is not null && !ReferencesHiddenType(type.InlineArrayElementType);
        foreach (var attribute in GetAttributes(type.Attributes))
        {
            // An inline array must have a field, which cannot be written when its type is not part of the public API
            if (!hasInlineArrayField && !mustWriteInlineArrayField && attribute.AttributeType.FullName is "System.Runtime.CompilerServices.InlineArrayAttribute")
                continue;

            if (type.IsUnion && attribute.AttributeType.FullName.StartsWith("System.Runtime.CompilerServices.Union", StringComparison.Ordinal))
                continue;

            WriteAttribute(writer, attribute);
            writer.WriteLine();
        }

        // The members of the type are not in scope in its declaration
        var outerScope = _scope;
        _scope = outerScope?.CreateTypeParameterScope(type.GenericParameters);
        var accessibility = CSharpSyntaxFacts.GetAccessibilityText(type.Accessibility);
        if (type.TypeKind == PublicApiTypeKind.Delegate)
        {
            WriteDelegate(writer, type, accessibility);
            return;
        }

        if (type.TypeKind == PublicApiTypeKind.Enum)
        {
            writer.Keyword(accessibility);
            WriteNewModifier(writer, type);
            writer.Space();
            writer.Keyword("enum");
            writer.Space();
            WriteTypeDeclarationName(writer, type);
            if (type.EnumUnderlyingType is { } underlyingType && !underlyingType.IsSystemType("Int32"))
            {
                writer.Space();
                writer.Punctuation(":");
                writer.Space();
                WriteTypeReference(writer, underlyingType, includeNullableAnnotations: false);
            }

            writer.WriteLine();
            writer.Punctuation("{");
            writer.WriteLine();
            writer.Indentation++;
            _scope = outerScope?.CreateTypeScope(type);
            foreach (var member in type.Members)
            {
                if (member is PublicApiField field && CSharpIdentifierHelper.IsValidIdentifier(field.Name))
                {
                    WriteEnumMember(writer, field);
                    writer.Punctuation(",");
                    writer.WriteLine();
                }
            }

            writer.Indentation--;
            writer.Punctuation("}");
            writer.WriteLine();
            return;
        }

        writer.Keyword(accessibility);
        WriteNewModifier(writer, type);
        if (type.TypeKind == PublicApiTypeKind.Class)
        {
            if (type.IsStatic)
            {
                writer.Space();
                writer.Keyword("static");
            }
            else
            {
                if (type.IsClosed)
                {
                    writer.Space();
                    writer.Keyword("closed");
                }
                else if (type.IsAbstract)
                {
                    writer.Space();
                    writer.Keyword("abstract");
                }

                if (type.IsSealed)
                {
                    writer.Space();
                    writer.Keyword("sealed");
                }
            }
        }

        writer.Space();
        writer.Keyword(GetTypeKeyword(type));
        writer.Space();
        WriteTypeDeclarationName(writer, type);
        if (type.IsUnion)
        {
            writer.Punctuation("(");
            for (var i = 0; i < type.UnionCaseTypes.Length; i++)
            {
                if (i > 0)
                {
                    writer.Punctuation(",");
                    writer.Space();
                }

                WriteTypeReference(writer, type.UnionCaseTypes[i], includeNullableAnnotations: true);
            }

            writer.Punctuation(")");
        }

        WriteBaseTypes(writer, type);
        WriteConstraints(writer, type.GenericParameters);
        writer.WriteLine();
        writer.Punctuation("{");
        writer.WriteLine();
        writer.Indentation++;

        // The members of the C# 14 extension blocks are written in their blocks, and their implementation methods are not written: the compiler generates them
        var extensionImplementations = type.ExtensionBlocks
            .SelectMany(block => block.Members)
            .SelectMany(GetAccessors)
            .Select(accessor => accessor.ExtensionImplementation)
            .OfType<PublicApiMethod>()
            .ToHashSet();
        _scope = outerScope?.CreateTypeScope(type);
        var members = new List<(MemberSortKey SortKey, DeclarationWriter Writer)>();
        foreach (var member in type.Members)
        {
            if (member is PublicApiMethod method && (extensionImplementations.Contains(method) || IsImplicitConstructor(type, method)))
                continue;

            AddMember(writer, members, type, member);
        }

        if (type is { TypeKind: PublicApiTypeKind.Class, IsStatic: false } && !type.Members.Any(static member => member is PublicApiMethod { MethodKind: PublicApiMethodKind.Constructor }))
        {
            // Without a constructor, the class would have a public one
            var constructorWriter = writer.CreateWriter();
            WriteInaccessibleConstructor(constructorWriter, type);
            members.Add((new MemberSortKey(MemberSortKind.Constructor, string.Empty), constructorWriter));
        }

        if (mustWriteInlineArrayField)
        {
            // An inline array must have a field, whose type is the type of its elements
            var fieldName = GetInlineArrayFieldName(type);
            var fieldWriter = writer.CreateWriter();
            WriteInlineArrayField(fieldWriter, type.InlineArrayElementType!, fieldName);
            members.Add((new MemberSortKey(MemberSortKind.Field, fieldName), fieldWriter));
        }

        WriteMembers(writer, members);

        // The compiler merges the blocks that declare the same receiver, so there is one block per receiver declaration, whatever the order of the blocks in source
        var extensionBlockWriters = new List<(PublicApiExtensionBlock Block, DeclarationWriter Writer)>();
        foreach (var block in type.ExtensionBlocks)
        {
            var blockWriter = writer.CreateWriter();
            if (TryWriteExtensionBlock(blockWriter, type, block))
            {
                extensionBlockWriters.Add((block, blockWriter));
            }
        }

        foreach (var (_, blockWriter) in extensionBlockWriters
                     .OrderBy(item => PublicApiOrdering.GetTypeSortText(item.Block.Receiver.Type), StringComparer.Ordinal)
                     .ThenBy(item => item.Writer.GetText(), StringComparer.Ordinal))
        {
            writer.Write(blockWriter);
            writer.WriteLine();
        }

        foreach (var nestedType in type.NestedTypes)
        {
            if (!HasValidName(nestedType))
                continue;

            var nestedTypeWriter = writer.CreateWriter();
            WriteType(nestedTypeWriter, nestedType);
            writer.Write(nestedTypeWriter);
        }

        writer.Indentation--;
        writer.Punctuation("}");
        writer.WriteLine();
    }

    /// <summary>
    /// Gets a value indicating whether the name of a type can be written in C#. The names of the other languages can contain any character,
    /// which could change the meaning of the rest of the file.
    /// </summary>
    public static bool HasValidName(PublicApiType type)
    {
        return CSharpIdentifierHelper.IsValidIdentifier(type.Name) && (type.DeclaringType is not null || CSharpIdentifierHelper.IsValidNamespace(type.Namespace));
    }

    private static bool HasValidName(PublicApiMember member, PublicApiMemberReference? implementedMember)
    {
        // An indexer has no name in C#
        if (member is PublicApiProperty { IsIndexer: true } or PublicApiMethod { MethodKind: PublicApiMethodKind.Constructor })
            return true;

        return CSharpIdentifierHelper.IsValidIdentifier(GetSimpleName(member, implementedMember));
    }

    private static string GetSimpleName(PublicApiMember member, PublicApiMemberReference? implementedMember)
    {
        if (implementedMember is not null)
            return implementedMember.Name;

        return member.IsExplicitInterfaceImplementation ? member.Name[(member.Name.LastIndexOf('.', StringComparison.Ordinal) + 1)..] : member.Name;
    }

    // A method can implement several members in other languages than C#
    private static ImmutableArray<PublicApiMemberReference?> GetImplementedMembers(PublicApiMember member)
    {
        return member.IsExplicitInterfaceImplementation && !member.ExplicitInterfaceImplementations.IsEmpty ? [.. member.ExplicitInterfaceImplementations] : [null];
    }

    private void AddMember(DeclarationWriter writer, List<(MemberSortKey SortKey, DeclarationWriter Writer)> members, PublicApiType type, PublicApiMember member)
    {
        foreach (var implementedMember in GetImplementedMembers(member))
        {
            if (!HasValidName(member, implementedMember))
                continue;

            var memberWriter = writer.CreateWriter();
            if (TryWriteTypeMember(memberWriter, type, member, implementedMember))
            {
                members.Add((member.SortKey, memberWriter));
            }
        }
    }

    // The members of the model are sorted. The members that the model cannot tell apart (e.g. methods that only differ by a custom modifier) are sorted by text.
    private static void WriteMembers(DeclarationWriter writer, List<(MemberSortKey SortKey, DeclarationWriter Writer)> members)
    {
        members.Sort(static (x, y) =>
        {
            var result = MemberSortKey.Compare(x.SortKey, y.SortKey);
            return result != 0 ? result : string.CompareOrdinal(x.Writer.GetText(), y.Writer.GetText());
        });

        foreach (var (_, memberWriter) in members)
        {
            writer.Write(memberWriter);
            writer.WriteLine();
        }
    }

    private bool TryWriteTypeMember(DeclarationWriter writer, PublicApiType type, PublicApiMember member, PublicApiMemberReference? implementedMember)
    {
        switch (member)
        {
            case PublicApiField field:
                WriteField(writer, field);
                return true;

            case PublicApiProperty property:
                if (type.IsUnion && IsGeneratedUnionValueProperty(property))
                    return false;

                WriteProperty(writer, property, implementedMember);
                return true;

            case PublicApiEvent @event:
                WriteEvent(writer, @event, implementedMember);
                return true;

            case PublicApiMethod { MethodKind: PublicApiMethodKind.Constructor } constructor:
                if (type.IsUnion && IsGeneratedUnionCaseConstructor(constructor))
                    return false;

                WriteConstructor(writer, constructor);
                return true;

            case PublicApiMethod method:
                WriteMethod(writer, method, implementedMember);
                return true;

            default:
                return false;
        }
    }

    private static string GetTypeKeyword(PublicApiType type)
    {
        return type switch
        {
            { TypeKind: PublicApiTypeKind.Interface } => "interface",
            { IsUnion: true } => "union",
            { TypeKind: PublicApiTypeKind.Enum } => "enum",
            { TypeKind: PublicApiTypeKind.Delegate } => "delegate",
            { TypeKind: PublicApiTypeKind.Struct, IsRefLike: true, IsReadOnly: true } => "readonly ref struct",
            { TypeKind: PublicApiTypeKind.Struct, IsRefLike: true } => "ref struct",
            { TypeKind: PublicApiTypeKind.Struct, IsReadOnly: true } => "readonly struct",
            { TypeKind: PublicApiTypeKind.Struct } => "struct",
            _ => "class",
        };
    }

    private static void WriteNewModifier(DeclarationWriter writer, PublicApiType type)
    {
        if (type.IsNew)
        {
            writer.Space();
            writer.Keyword("new");
        }
    }

    private void WriteDelegate(DeclarationWriter writer, PublicApiType type, string accessibility)
    {
        var invokeMethod = type.DelegateInvokeMethod!;
        foreach (var attribute in GetAttributes(invokeMethod.ReturnAttributes))
        {
            WriteAttribute(writer, attribute, target: "return");
            writer.WriteLine();
        }

        var requiresNullableDirectives = RequiresNullableDirectives([invokeMethod.ReturnType, .. invokeMethod.Parameters.Select(static parameter => parameter.Type)], type.GenericParameters);
        if (requiresNullableDirectives)
        {
            WriteNullableDisableDirective(writer);
        }

        writer.Keyword(accessibility);
        WriteNewModifier(writer, type);

        // The unsafe modifier is not allowed on type declarations under the updated memory safety rules
        if (!type.Assembly.UsesUpdatedMemorySafetyRules && HasPointerInSignature(invokeMethod))
        {
            writer.Space();
            writer.Keyword("unsafe");
        }

        writer.Space();
        writer.Keyword("delegate");
        writer.Space();
        WriteReturnType(writer, invokeMethod);
        writer.Space();
        WriteTypeDeclarationName(writer, type);
        writer.Punctuation("(");
        var parameters = BuildParameters(invokeMethod.Parameters);
        for (var i = 0; i < parameters.Length; i++)
        {
            if (i > 0)
            {
                writer.Punctuation(",");
                writer.Space();
            }

            writer.Write(parameters[i].Writer);
        }

        writer.Punctuation(")");
        WriteConstraints(writer, type.GenericParameters);
        writer.Punctuation(";");
        if (requiresNullableDirectives)
        {
            WriteNullableRestoreDirective(writer);
        }

        writer.WriteLine();
    }

    private void WriteTypeDeclarationName(DeclarationWriter writer, PublicApiType type)
    {
        writer.Write(PublicApiDeclarationSegmentKind.Identifier, CSharpIdentifierHelper.GetValidTypeName(type.Name), symbol: type);

        // Metadata repeats the generic parameters of the containing types on nested types, but C# only declares the own ones
        WriteGenericParameterNames(writer, type.GenericParameters);
    }

    private void WriteGenericParameterNames(DeclarationWriter writer, ImmutableArray<PublicApiGenericParameter> genericParameters)
    {
        if (genericParameters.IsEmpty)
            return;

        writer.Punctuation("<");
        for (var i = 0; i < genericParameters.Length; i++)
        {
            if (i > 0)
            {
                writer.Punctuation(",");
                writer.Space();
            }

            foreach (var attribute in GetAttributes(genericParameters[i].Attributes))
            {
                WriteAttribute(writer, attribute);
                writer.Space();
            }

            if (genericParameters[i].Variance != PublicApiVariance.None)
            {
                writer.Keyword(genericParameters[i].Variance == PublicApiVariance.Covariant ? "out" : "in");
                writer.Space();
            }

            writer.Write(PublicApiDeclarationSegmentKind.TypeParameterName, CSharpIdentifierHelper.GetValidTypeName(genericParameters[i].Name));
        }

        writer.Punctuation(">");
    }

    private void WriteBaseTypes(DeclarationWriter writer, PublicApiType type)
    {
        var baseTypes = new List<DeclarationWriter>();
        if (type.TypeKind == PublicApiTypeKind.Class && type.BaseType is PublicApiNamedTypeReference baseType && !baseType.IsSystemType("Object") && !baseType.IsSystemType("ValueType"))
        {
            var baseTypeWriter = writer.CreateWriter();
            WriteTypeReference(baseTypeWriter, baseType, includeNullableAnnotations: true);
            baseTypes.Add(baseTypeWriter);
        }

        // The interface list is sorted using the formatted names, so the generated API does not depend on the order of the metadata table.
        // The base type stays first as C# requires it to precede the interfaces.
        foreach (var @interface in type.Interfaces.OrderBy(PublicApiOrdering.GetTypeSortText, StringComparer.Ordinal))
        {
            if (type.IsUnion && @interface is PublicApiNamedTypeReference named && string.Equals(named.FullName, PublicApiMetadataReader.IUnionInterfaceFullName, StringComparison.Ordinal))
                continue;

            var interfaceWriter = writer.CreateWriter();
            WriteTypeReference(interfaceWriter, @interface, includeNullableAnnotations: true);
            baseTypes.Add(interfaceWriter);
        }

        if (baseTypes.Count == 0)
            return;

        writer.Space();
        writer.Punctuation(":");
        writer.Space();
        var writtenTypes = new HashSet<string>(StringComparer.Ordinal);
        var isFirst = true;
        foreach (var baseTypeWriter in baseTypes)
        {
            if (!writtenTypes.Add(baseTypeWriter.GetText()))
                continue;

            if (!isFirst)
            {
                writer.Punctuation(",");
                writer.Space();
            }

            isFirst = false;
            writer.Write(baseTypeWriter);
        }
    }

    // The constraints of an override or of an explicit implementation are inherited, and cannot be repeated.
    // Only the ones that tell what T? means can be written: class, struct, or default when T has none of them.
    private static void WriteInheritedConstraints(DeclarationWriter writer, PublicApiMethod method)
    {
        foreach (var genericParameter in method.GenericParameters)
        {
            string constraint;
            if (genericParameter.HasReferenceTypeConstraint)
            {
                constraint = "class";
            }
            else if (genericParameter.HasValueTypeConstraint)
            {
                constraint = "struct";
            }
            else if (IsAnnotatedTypeParameterUsed(method.ReturnType, genericParameter.Ordinal) || method.Parameters.Any(parameter => IsAnnotatedTypeParameterUsed(parameter.Type, genericParameter.Ordinal)))
            {
                constraint = "default";
            }
            else
            {
                continue;
            }

            writer.Space();
            writer.Keyword("where");
            writer.Space();
            writer.Write(PublicApiDeclarationSegmentKind.TypeParameterName, CSharpIdentifierHelper.GetValidTypeName(genericParameter.Name));
            writer.Space();
            writer.Punctuation(":");
            writer.Space();
            writer.Keyword(constraint);
        }
    }

    private static bool IsAnnotatedTypeParameterUsed(PublicApiTypeReference type, int ordinal)
    {
        return type switch
        {
            PublicApiTypeParameterReference typeParameter => typeParameter.IsMethodTypeParameter && typeParameter.Ordinal == ordinal && typeParameter.NullableAnnotation == PublicApiNullableAnnotation.Annotated,
            PublicApiArrayTypeReference array => IsAnnotatedTypeParameterUsed(array.ElementType, ordinal),
            PublicApiPointerTypeReference pointer => IsAnnotatedTypeParameterUsed(pointer.ElementType, ordinal),
            PublicApiNamedTypeReference named => named.GetAllTypeArguments().Any(typeArgument => IsAnnotatedTypeParameterUsed(typeArgument, ordinal)),
            _ => false,
        };
    }

    private void WriteConstraints(DeclarationWriter writer, ImmutableArray<PublicApiGenericParameter> genericParameters)
    {
        foreach (var genericParameter in genericParameters)
        {
            var constraints = new List<Action>();
            if (genericParameter.HasReferenceTypeConstraint)
            {
                // The nullable annotation of a generic parameter encodes the 'class?' and 'notnull' constraints
                constraints.Add(() =>
                {
                    writer.Keyword("class");
                    if (genericParameter.NullableAnnotation == PublicApiNullableAnnotation.Annotated)
                    {
                        writer.Punctuation("?");
                    }
                });
            }
            else if (!genericParameter.HasValueTypeConstraint && genericParameter.NullableAnnotation == PublicApiNullableAnnotation.NotAnnotated)
            {
                constraints.Add(() => writer.Keyword("notnull"));
            }

            if (genericParameter.HasUnmanagedTypeConstraint)
            {
                constraints.Add(() => writer.Keyword("unmanaged"));
            }
            else if (genericParameter.HasValueTypeConstraint)
            {
                constraints.Add(() => writer.Keyword("struct"));
            }

            foreach (var constraintType in genericParameter.ConstraintTypes)
            {
                constraints.Add(() => WriteTypeReference(writer, constraintType, includeNullableAnnotations: true));
            }

            if (genericParameter.HasConstructorConstraint)
            {
                constraints.Add(() =>
                {
                    writer.Keyword("new");
                    writer.Punctuation("()");
                });
            }

            if (genericParameter.AllowsRefLikeType)
            {
                constraints.Add(() =>
                {
                    writer.Keyword("allows");
                    writer.Space();
                    writer.Keyword("ref");
                    writer.Space();
                    writer.Keyword("struct");
                });
            }

            if (constraints.Count == 0)
                continue;

            writer.Space();
            writer.Keyword("where");
            writer.Space();
            writer.Write(PublicApiDeclarationSegmentKind.TypeParameterName, CSharpIdentifierHelper.GetValidTypeName(genericParameter.Name));
            writer.Space();
            writer.Punctuation(":");
            writer.Space();
            for (var i = 0; i < constraints.Count; i++)
            {
                if (i > 0)
                {
                    writer.Punctuation(",");
                    writer.Space();
                }

                constraints[i]();
            }
        }
    }

    private void WriteEnumMember(DeclarationWriter writer, PublicApiField field)
    {
        WriteMemberAttributes(writer, field.Attributes);
        writer.Write(PublicApiDeclarationSegmentKind.Identifier, CSharpIdentifierHelper.GetValidIdentifier(field.Name), symbol: field);
        if (field.HasConstantValue)
        {
            writer.Space();
            writer.Punctuation("=");
            writer.Space();
            WriteConstant(writer, field.ConstantValue);
        }
    }

    private void WriteField(DeclarationWriter writer, PublicApiField field)
    {
        WriteMemberAttributes(writer, field.Attributes);
        if (TryWriteFixedBuffer(writer, field))
            return;

        var requiresNullableDirectives = RequiresNullableDirectives([field.Type], genericParameters: []);
        if (requiresNullableDirectives)
        {
            WriteNullableDisableDirective(writer);
        }

        var modifiers = new List<string> { CSharpSyntaxFacts.GetAccessibilityText(field.Accessibility) };
        if (field.IsNew)
        {
            modifiers.Add("new");
        }

        if (field.IsStatic && !field.IsConst)
        {
            modifiers.Add("static");
        }

        if (field.IsRequired)
        {
            modifiers.Add("required");
        }

        if (field.IsReadOnly && field.RefKind == PublicApiRefKind.None)
        {
            modifiers.Add("readonly");
        }

        if (field.IsVolatile)
        {
            modifiers.Add("volatile");
        }

        if (field.IsConst)
        {
            modifiers.Add("const");
        }

        if (field.RequiresUnsafe || RequiresUnsafeModifier(field.Assembly, field.Type))
        {
            modifiers.Add("unsafe");
        }

        WriteKeywords(writer, modifiers);
        writer.Space();
        if (field.RefKind != PublicApiRefKind.None)
        {
            if (field.IsReadOnly)
            {
                writer.Keyword("readonly");
                writer.Space();
            }

            writer.Keyword("ref");
            writer.Space();
            if (field.RefKind == PublicApiRefKind.RefReadOnly)
            {
                writer.Keyword("readonly");
                writer.Space();
            }
        }

        WriteTypeReference(writer, field.Type, includeNullableAnnotations: true);
        writer.Space();
        writer.Write(PublicApiDeclarationSegmentKind.Identifier, CSharpIdentifierHelper.GetValidIdentifier(field.Name), symbol: field);
        if (field.IsConst && field.HasConstantValue)
        {
            writer.Space();
            writer.Punctuation("=");
            writer.Space();
            WriteConstant(writer, field.ConstantValue, field.Type, field.ConstantValueEnumMemberNames);
        }

        writer.Punctuation(";");
        if (requiresNullableDirectives)
        {
            WriteNullableRestoreDirective(writer);
        }
    }

    // The type of the field of a fixed-size buffer is generated by the compiler
    private bool TryWriteFixedBuffer(DeclarationWriter writer, PublicApiField field)
    {
        if (!CSharpSyntaxFacts.TryGetFixedBuffer(field, out var elementType, out var length))
            return false;

        writer.Keyword(CSharpSyntaxFacts.GetAccessibilityText(field.Accessibility));
        writer.Space();
        if (field.IsNew)
        {
            writer.Keyword("new");
            writer.Space();
        }

        writer.Keyword("unsafe");
        writer.Space();
        writer.Keyword("fixed");
        writer.Space();
        WriteAttributeTypeReference(writer, elementType);
        writer.Space();
        writer.Write(PublicApiDeclarationSegmentKind.Identifier, CSharpIdentifierHelper.GetValidIdentifier(field.Name), symbol: field);
        writer.Punctuation("[");
        writer.Write(PublicApiDeclarationSegmentKind.NumericLiteral, length.ToString(CultureInfo.InvariantCulture));
        writer.Punctuation("]");
        writer.Punctuation(";");
        return true;
    }

    // The field cannot have the name of the type, nor the name of one of its members, nested types or type parameters
    private static string GetInlineArrayFieldName(PublicApiType type)
    {
        HashSet<string> names =
        [
            type.Name,
            .. type.Members.Select(static member => member.Name),
            .. type.NestedTypes.Select(static nestedType => nestedType.Name),
            .. type.GenericParameters.Select(static genericParameter => genericParameter.Name),
        ];

        var index = 0;
        string name;
        do
        {
            name = "_element" + index.ToString(CultureInfo.InvariantCulture);
            index++;
        }
        while (names.Contains(name));

        return name;
    }

    private void WriteInlineArrayField(DeclarationWriter writer, PublicApiTypeReference elementType, string name)
    {
        var requiresNullableDirectives = RequiresNullableDirectives([elementType], genericParameters: []);
        if (requiresNullableDirectives)
        {
            WriteNullableDisableDirective(writer);
        }

        writer.Keyword("private");
        writer.Space();
        if (CSharpSyntaxFacts.ContainsPointer(elementType))
        {
            writer.Keyword("unsafe");
            writer.Space();
        }

        WriteTypeReference(writer, elementType, includeNullableAnnotations: true);
        writer.Space();
        writer.Write(PublicApiDeclarationSegmentKind.Identifier, name);
        writer.Punctuation(";");
        if (requiresNullableDirectives)
        {
            WriteNullableRestoreDirective(writer);
        }
    }

    private void WriteProperty(DeclarationWriter writer, PublicApiProperty property, PublicApiMemberReference? implementedMember)
    {
        WriteMemberAttributes(writer, property.Attributes);

        // The compiler moves the flow analysis attributes of a property to its accessors
        WriteAccessorFlowAttributes(writer, property, property.SetMethod?.Parameters.LastOrDefault()?.Attributes ?? [], "AllowNullAttribute", "DisallowNullAttribute");
        WriteAccessorFlowAttributes(writer, property, property.GetMethod?.ReturnAttributes ?? [], "MaybeNullAttribute", "NotNullAttribute");
        if (property is { IsIndexer: true, IsExplicitInterfaceImplementation: false, IsOverride: false } && property.Name is not "Item" && CSharpIdentifierHelper.IsValidIdentifier(property.Name))
        {
            // The name of an indexer, which is visible in the other languages. An override has the name of the overridden indexer.
            writer.Punctuation("[");
            WriteSystemTypeName(writer, "System.Runtime.CompilerServices.IndexerName");
            writer.Punctuation("(");
            writer.Write(PublicApiDeclarationSegmentKind.StringLiteral, CSharpLiteralFormatter.FormatString(property.Name));
            writer.Punctuation(")");
            writer.Punctuation("]");
            writer.WriteLine();
        }

        var requiresNullableDirectives = RequiresNullableDirectives([property.Type, .. property.Parameters.Select(static parameter => parameter.Type)], genericParameters: []);
        if (requiresNullableDirectives)
        {
            WriteNullableDisableDirective(writer);
        }

        var modifiers = new List<string>();
        AddMemberModifiers(modifiers, property);
        if (property.IsRequired)
        {
            modifiers.Add("required");
        }

        var getter = property.GetMethod;
        var setter = property.SetMethod;
        var isGetReadOnly = getter?.IsReadOnly is true;
        var isSetReadOnly = setter?.IsReadOnly is true;

        // readonly can be set on the property or on its accessors, but not on both
        if (property.IsReadOnly)
        {
            modifiers.Add("readonly");
            isGetReadOnly = false;
            isSetReadOnly = false;
        }

        var isGetUnsafe = getter?.RequiresUnsafe is true;
        var isSetUnsafe = setter?.RequiresUnsafe is true;

        // The unsafe modifier can be set on the property or on its accessors, but not on both
        var isPropertyUnsafe = property.RequiresUnsafe ||
                               RequiresUnsafeModifier(property.Assembly, property.Type) ||
                               property.Parameters.Any(parameter => RequiresUnsafeModifier(property.Assembly, parameter.Type)) ||
                               ((isGetUnsafe || isSetUnsafe) && isGetUnsafe == (getter is not null) && isSetUnsafe == (setter is not null));
        if (isPropertyUnsafe)
        {
            modifiers.Add("unsafe");
            isGetUnsafe = false;
            isSetUnsafe = false;
        }

        if (modifiers.Count > 0)
        {
            WriteKeywords(writer, modifiers);
            writer.Space();
        }

        WriteReturnRefKind(writer, property.RefKind);
        WriteTypeReference(writer, property.Type, includeNullableAnnotations: true);
        writer.Space();
        WriteExplicitInterfaceQualifier(writer, property, implementedMember);
        if (property.IsIndexer)
        {
            writer.Write(PublicApiDeclarationSegmentKind.Identifier, "this", symbol: property);
            writer.Punctuation("[");
            var parameters = BuildParameters(property.Parameters);
            for (var i = 0; i < parameters.Length; i++)
            {
                if (i > 0)
                {
                    writer.Punctuation(",");
                    writer.Space();
                }

                writer.Write(parameters[i].Writer);
            }

            writer.Punctuation("]");
        }
        else
        {
            writer.Write(PublicApiDeclarationSegmentKind.Identifier, CSharpIdentifierHelper.GetValidIdentifier(GetSimpleName(property, implementedMember)), symbol: property);
        }

        writer.Space();
        writer.Punctuation("{");
        if (getter is not null)
        {
            writer.Space();
            WriteAccessorAttributes(writer, property, getter);
            WriteAccessorModifiers(writer, getter, property.Accessibility, isGetReadOnly, isGetUnsafe);
            writer.Keyword("get");
            if (getter.IsAbstract)
            {
                writer.Punctuation(";");
            }
            else
            {
                WriteThrowNullBody(writer);
            }
        }

        if (setter is not null)
        {
            writer.Space();
            WriteAccessorAttributes(writer, property, setter);
            WriteAccessorModifiers(writer, setter, property.Accessibility, isSetReadOnly, isSetUnsafe);
            writer.Keyword(setter.IsInitOnly ? "init" : "set");
            if (setter.IsAbstract)
            {
                writer.Punctuation(";");
            }
            else
            {
                writer.Space();
                writer.Punctuation("{");
                writer.Space();
                writer.Punctuation("}");
            }
        }

        writer.Space();
        writer.Punctuation("}");
        if (requiresNullableDirectives)
        {
            WriteNullableRestoreDirective(writer);
        }
    }

    // The attributes that the compiler copies from the property or the event to its accessors are not written again
    private void WriteAccessorAttributes(DeclarationWriter writer, PublicApiMember member, PublicApiMethod accessor)
    {
        foreach (var attribute in GetAccessorAttributes(member, accessor))
        {
            WriteAttribute(writer, attribute.Attribute, attribute.Target);
            writer.Space();
        }
    }

    private IEnumerable<(PublicApiAttribute Attribute, string? Target)> GetAccessorAttributes(PublicApiMember member, PublicApiMethod accessor)
    {
        foreach (var attribute in GetAttributes(accessor.Attributes))
        {
            if (!IsDeclaredByMember(attribute))
                yield return (attribute, null);
        }

        foreach (var attribute in GetAttributes(accessor.ReturnAttributes))
        {
            if (!IsDeclaredByMember(attribute) && !IsFlowAttribute(attribute, "MaybeNullAttribute", "NotNullAttribute"))
                yield return (attribute, "return");
        }

        if (accessor.MethodKind != PublicApiMethodKind.PropertyGet && accessor.Parameters is [.., var value])
        {
            foreach (var attribute in GetAttributes(value.Attributes))
            {
                if (!IsDeclaredByMember(attribute) && !IsFlowAttribute(attribute, "AllowNullAttribute", "DisallowNullAttribute"))
                    yield return (attribute, "param");
            }
        }

        bool IsDeclaredByMember(PublicApiAttribute attribute)
        {
            var text = GetAttributeText(attribute);
            return member.Attributes.Any(memberAttribute => string.Equals(GetAttributeText(memberAttribute), text, StringComparison.Ordinal));
        }

        string GetAttributeText(PublicApiAttribute attribute)
        {
            var writer = new DeclarationWriter(_options.NewLine, textOnly: true);
            WriteAttributeContent(writer, attribute);
            return writer.GetText();
        }
    }

    private static bool IsFlowAttribute(PublicApiAttribute attribute, string firstAttributeName, string secondAttributeName)
    {
        var attributeType = attribute.AttributeType;
        return attributeType.Namespace is "System.Diagnostics.CodeAnalysis" && (attributeType.Name == firstAttributeName || attributeType.Name == secondAttributeName);
    }

    private void WriteAccessorFlowAttributes(DeclarationWriter writer, PublicApiProperty property, ImmutableArray<PublicApiAttribute> accessorAttributes, string firstAttributeName, string secondAttributeName)
    {
        foreach (var attribute in GetAttributes(accessorAttributes))
        {
            var attributeType = attribute.AttributeType;
            if (!IsFlowAttribute(attribute, firstAttributeName, secondAttributeName))
                continue;

            if (property.Attributes.Any(propertyAttribute => string.Equals(propertyAttribute.AttributeType.FullName, attributeType.FullName, StringComparison.Ordinal)))
                continue;

            WriteAttribute(writer, attribute);
            writer.WriteLine();
        }
    }

    private static void WriteAccessorModifiers(DeclarationWriter writer, PublicApiMethod accessor, PublicApiAccessibility propertyAccessibility, bool isReadOnly, bool isUnsafe)
    {
        if (accessor.Accessibility != propertyAccessibility)
        {
            writer.Keyword(CSharpSyntaxFacts.GetAccessibilityText(accessor.Accessibility));
            writer.Space();
        }

        if (isReadOnly)
        {
            writer.Keyword("readonly");
            writer.Space();
        }

        if (isUnsafe)
        {
            writer.Keyword("unsafe");
            writer.Space();
        }
    }

    private void WriteEvent(DeclarationWriter writer, PublicApiEvent @event, PublicApiMemberReference? implementedMember)
    {
        WriteMemberAttributes(writer, @event.Attributes);
        var isInterface = @event.DeclaringType!.TypeKind == PublicApiTypeKind.Interface;
        var hasAccessorAttributes = GetAccessorAttributes(@event, @event.AddMethod).Any() || (@event.RemoveMethod is not null && GetAccessorAttributes(@event, @event.RemoveMethod).Any());

        // An explicit implementation must declare its accessors. In an interface, an instance event without accessors is abstract.
        var writeAccessors = !@event.IsAbstract && (@event.IsExplicitInterfaceImplementation || hasAccessorAttributes || (isInterface && (!@event.IsStatic || @event.IsVirtual)));
        if (hasAccessorAttributes && !writeAccessors)
        {
            // The accessors of an abstract event cannot be declared, so their attributes are the same
            foreach (var attribute in GetAccessorAttributes(@event, @event.AddMethod))
            {
                WriteAttribute(writer, attribute.Attribute, attribute.Target ?? "method");
                writer.WriteLine();
            }
        }

        var requiresNullableDirectives = RequiresNullableDirectives([@event.Type], genericParameters: []);
        if (requiresNullableDirectives)
        {
            WriteNullableDisableDirective(writer);
        }

        var modifiers = new List<string>();
        AddMemberModifiers(modifiers, @event);

        // Event accessors cannot be marked as unsafe individually
        if (@event.RequiresUnsafe || RequiresUnsafeModifier(@event.Assembly, @event.Type))
        {
            modifiers.Add("unsafe");
        }

        if (modifiers.Count > 0)
        {
            WriteKeywords(writer, modifiers);
            writer.Space();
        }

        writer.Keyword("event");
        writer.Space();
        WriteTypeReference(writer, @event.Type, includeNullableAnnotations: true);
        writer.Space();
        WriteExplicitInterfaceQualifier(writer, @event, implementedMember);
        writer.Write(PublicApiDeclarationSegmentKind.Identifier, CSharpIdentifierHelper.GetValidIdentifier(GetSimpleName(@event, implementedMember)), symbol: @event);
        if (writeAccessors)
        {
            writer.Space();
            writer.Punctuation("{");
            writer.Space();
            WriteEventAccessor("add", @event.AddMethod);
            WriteEventAccessor("remove", @event.RemoveMethod);
            writer.Punctuation("}");
        }
        else
        {
            writer.Punctuation(";");
        }

        if (requiresNullableDirectives)
        {
            WriteNullableRestoreDirective(writer);
        }

        void WriteEventAccessor(string keyword, PublicApiMethod? accessor)
        {
            if (accessor is not null)
            {
                WriteAccessorAttributes(writer, @event, accessor);
            }

            writer.Keyword(keyword);
            writer.Space();
            writer.Punctuation("{");
            writer.Space();
            writer.Punctuation("}");
            writer.Space();
        }
    }

    private void WriteMethod(DeclarationWriter writer, PublicApiMethod method, PublicApiMemberReference? implementedMember)
    {
        var scope = _scope;
        if (method.IsGenericMethod)
        {
            _scope = scope?.CreateTypeParameterScope(method.GenericParameters);
        }

        WriteMethodCore(writer, method, implementedMember);
        _scope = scope;
    }

    private void WriteMethodCore(DeclarationWriter writer, PublicApiMethod method, PublicApiMemberReference? implementedMember)
    {
        var declaringType = method.DeclaringType!;
        if (method.MethodKind == PublicApiMethodKind.Destructor)
        {
            writer.Punctuation("~");
            writer.Write(PublicApiDeclarationSegmentKind.Identifier, CSharpIdentifierHelper.GetValidTypeName(declaringType.Name), symbol: method);
            writer.Punctuation("()");
            if (method.IsAbstract)
            {
                writer.Punctuation(";");
            }
            else
            {
                writer.Space();
                writer.Punctuation("{");
                writer.Space();
                writer.Punctuation("}");
            }

            return;
        }

        var modifiers = new List<string>();
        AddMemberModifiers(modifiers, method, method.IsReadOnly);
        var prefix = writer.CreateWriter();
        if (modifiers.Count > 0)
        {
            WriteKeywords(prefix, modifiers);
            prefix.Space();
        }

        if (RequiresUnsafeModifier(method))
        {
            prefix.Keyword("unsafe");
            prefix.Space();
        }

        // A static class cannot declare operators, but its extension blocks can
        var name = GetSimpleName(method, implementedMember);
        var isChecked = false;
        var operatorToken = !declaringType.IsStatic || method.ExtensionBlock is not null ? CSharpSyntaxFacts.GetOperatorToken(name, out isChecked) : null;
        if (operatorToken is "implicit" or "explicit")
        {
            prefix.Keyword(operatorToken);
            prefix.Space();
            WriteExplicitInterfaceQualifier(prefix, method, implementedMember);
            WriteOperatorKeyword();
            WriteReturnType(prefix, method);
        }
        else
        {
            WriteReturnType(prefix, method);
            prefix.Space();
            WriteExplicitInterfaceQualifier(prefix, method, implementedMember);
            if (operatorToken is not null)
            {
                WriteOperatorKeyword();
                prefix.Write(PublicApiDeclarationSegmentKind.Operator, operatorToken, symbol: method);
            }
            else
            {
                prefix.Write(PublicApiDeclarationSegmentKind.Identifier, CSharpIdentifierHelper.GetValidIdentifier(name), symbol: method);
                WriteGenericParameterNames(prefix, method.GenericParameters);
            }
        }

        void WriteOperatorKeyword()
        {
            prefix.Keyword("operator");
            prefix.Space();
            if (isChecked)
            {
                prefix.Keyword("checked");
                prefix.Space();
            }
        }

        var suffix = writer.CreateWriter();

        if (method.IsExplicitInterfaceImplementation || method.IsOverride)
        {
            WriteInheritedConstraints(suffix, method);
        }
        else
        {
            WriteConstraints(suffix, method.GenericParameters);
        }

        if (method.IsAbstract)
        {
            suffix.Punctuation(";");
        }
        else if (!method.ReturnsVoid || method.Parameters.Any(static parameter => parameter.HasOutAttribute))
        {
            WriteThrowNullBody(suffix);
        }
        else
        {
            suffix.Space();
            suffix.Punctuation("{");
            suffix.Space();
            suffix.Punctuation("}");
        }

        var parameters = BuildParameters(method.Parameters);
        WriteMemberAttributes(writer, method.Attributes);
        foreach (var attribute in GetAttributes(method.ReturnAttributes))
        {
            WriteAttribute(writer, attribute, target: "return");
            writer.WriteLine();
        }

        // The constraints of an override or of an explicit implementation have no annotation
        var genericParameters = method.IsExplicitInterfaceImplementation || method.IsOverride ? [] : method.GenericParameters;
        WriteDeclarationWithParameters(writer, prefix, method.ReturnType, genericParameters, parameters, suffix);
    }

    // Writes the interface of an explicit implementation, followed by a dot (e.g. "System.IDisposable.")
    private void WriteExplicitInterfaceQualifier(DeclarationWriter writer, PublicApiMember member, PublicApiMemberReference? implementedMember)
    {
        if (!member.IsExplicitInterfaceImplementation)
            return;

        if (implementedMember is not null)
        {
            // The annotations and the names of the tuple elements are only stored in the list of interfaces
            var interfaceType = member.DeclaringType!.Interfaces.FirstOrDefault(type => PublicApiTypeReferenceComparer.Identity.Equals(type, implementedMember.ContainingType)) ?? implementedMember.ContainingType;
            WriteTypeReference(writer, interfaceType, includeNullableAnnotations: true);
            writer.Punctuation(".");
            return;
        }

        // The implemented member is unknown: the name of the method starts with the name of the interface
        var separatorIndex = member.Name.LastIndexOf('.', StringComparison.Ordinal);
        if (separatorIndex > 0)
        {
            writer.Write(PublicApiDeclarationSegmentKind.TypeName, CSharpIdentifierHelper.GetValidNamespace(member.Name[..separatorIndex]));
            writer.Punctuation(".");
        }
    }

    // The compiler adds a constructor to a class that declares none: public, or protected when the class is abstract.
    // A parameterless constructor requiring an unsafe context is not equivalent to it as it doesn't satisfy the new() constraint.
    private bool IsImplicitConstructor(PublicApiType type, PublicApiMethod constructor)
    {
        return constructor.MethodKind == PublicApiMethodKind.Constructor &&
               constructor.Parameters.IsEmpty &&
               type.TypeKind == PublicApiTypeKind.Class &&
               constructor.Accessibility == (type.IsAbstract ? PublicApiAccessibility.Protected : PublicApiAccessibility.Public) &&
               type.BaseConstructorParameters is null &&
               !RequiresUnsafeModifier(constructor) &&
               !GetAttributes(constructor.Attributes).Any() &&
               type.Members.Count(static member => member is PublicApiMethod { MethodKind: PublicApiMethodKind.Constructor }) == 1;
    }

    private void WriteConstructor(DeclarationWriter writer, PublicApiMethod constructor)
    {
        var declaringType = constructor.DeclaringType!;
        var initializer = writer.CreateWriter();
        var isInitializerUnsafe = WriteConstructorInitializer(initializer, declaringType);
        var prefix = writer.CreateWriter();
        prefix.Keyword(CSharpSyntaxFacts.GetAccessibilityText(constructor.Accessibility));
        prefix.Space();
        if (isInitializerUnsafe || RequiresUnsafeModifier(constructor))
        {
            prefix.Keyword("unsafe");
            prefix.Space();
        }

        prefix.Write(PublicApiDeclarationSegmentKind.Identifier, CSharpIdentifierHelper.GetValidTypeName(declaringType.Name), symbol: constructor);

        var suffix = writer.CreateWriter();
        suffix.Write(initializer);
        if (constructor.IsAbstract)
        {
            suffix.Punctuation(";");
        }
        else if (constructor.Parameters.Any(static parameter => parameter.RefKind == PublicApiRefKind.Out))
        {
            // An out parameter must be assigned
            WriteThrowNullBody(suffix);
        }
        else
        {
            WriteEmptyBody(suffix);
        }

        var parameters = BuildParameters(constructor.Parameters);
        WriteMemberAttributes(writer, constructor.Attributes);
        WriteDeclarationWithParameters(writer, prefix, returnType: null, genericParameters: [], parameters, suffix);
    }

    // A class whose constructors are not visible outside the assembly. The constructor is internal, so the classes of the file can inherit from it.
    private void WriteInaccessibleConstructor(DeclarationWriter writer, PublicApiType type)
    {
        var initializer = writer.CreateWriter();
        var isInitializerUnsafe = WriteConstructorInitializer(initializer, type);
        writer.Keyword("internal");
        writer.Space();
        if (isInitializerUnsafe)
        {
            writer.Keyword("unsafe");
            writer.Space();
        }

        writer.Write(PublicApiDeclarationSegmentKind.Identifier, CSharpIdentifierHelper.GetValidTypeName(type.Name));
        writer.Punctuation("()");
        writer.Write(initializer);
        WriteEmptyBody(writer);
    }

    // Returns whether the initializer requires an unsafe context
    private bool WriteConstructorInitializer(DeclarationWriter writer, PublicApiType declaringType)
    {
        if (declaringType.BaseConstructorParameters is not { } parameters)
            return false;

        writer.Space();
        writer.Punctuation(":");
        writer.Space();
        writer.Keyword("base");
        writer.Punctuation("(");
        for (var i = 0; i < parameters.Length; i++)
        {
            if (i > 0)
            {
                writer.Punctuation(",");
                writer.Space();
            }

            switch (parameters[i].RefKind)
            {
                case PublicApiRefKind.Out:
                    // The type selects the constructor when the other ones also have an out parameter
                    writer.Keyword("out");
                    writer.Space();
                    WriteTypeReference(writer, parameters[i].Type, includeNullableAnnotations: false);
                    writer.Space();
                    writer.Text("_");
                    break;

                case PublicApiRefKind.Ref:
                    writer.Keyword("ref");
                    writer.Space();
                    WriteSystemTypeName(writer, "System.Runtime.CompilerServices.Unsafe", isExpression: true);
                    writer.Punctuation(".");
                    writer.Write(PublicApiDeclarationSegmentKind.MemberName, "NullRef");
                    writer.Punctuation("<");
                    WriteTypeReference(writer, parameters[i].Type, includeNullableAnnotations: false);
                    writer.Punctuation(">");
                    writer.Punctuation("()");
                    break;

                default:
                    writer.Keyword("default");
                    writer.Punctuation("(");
                    WriteTypeReference(writer, parameters[i].Type, includeNullableAnnotations: false);
                    writer.Punctuation(")");
                    break;
            }
        }

        writer.Punctuation(")");
        return parameters.Any(parameter => RequiresUnsafeModifier(declaringType.Assembly, parameter.Type));
    }

    private static void WriteDeclarationWithParameters(DeclarationWriter writer, DeclarationWriter prefix, PublicApiTypeReference? returnType, ImmutableArray<PublicApiGenericParameter> genericParameters, ImmutableArray<ParameterText> parameters, DeclarationWriter suffix)
    {
        PublicApiTypeReference[] types = [.. returnType is null ? [] : new[] { returnType }, .. parameters.Select(static parameter => parameter.Type)];
        var shouldWrapWithNullableDisableDirective = RequiresNullableDirectives(types, genericParameters);

        // The annotations cannot be written in a '#nullable disable' context, so each parameter has its own context when only some of them are annotated
        var shouldEmitNullableDirectives = !shouldWrapWithNullableDisableDirective && parameters.Any(static parameter => IsOblivious(parameter.Type) && !HasNullableAnnotation(parameter.Type));
        if (shouldWrapWithNullableDisableDirective)
        {
            WriteNullableDisableDirective(writer);
        }

        writer.Write(prefix);
        writer.Punctuation("(");
        if (!shouldEmitNullableDirectives)
        {
            for (var i = 0; i < parameters.Length; i++)
            {
                if (i > 0)
                {
                    writer.Punctuation(",");
                    writer.Space();
                }

                writer.Write(parameters[i].Writer);
            }

            writer.Punctuation(")");
            writer.Write(suffix);
        }
        else
        {
            writer.WriteLine();
            for (var i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                var requiresNullableDirectives = IsOblivious(parameter.Type) && !HasNullableAnnotation(parameter.Type);
                if (requiresNullableDirectives)
                {
                    WriteNullableDisableDirective(writer);
                }

                writer.Indentation++;
                writer.Write(parameter.Writer);
                if (i < parameters.Length - 1)
                {
                    writer.Punctuation(",");
                }

                writer.WriteLine();
                writer.Indentation--;
                if (requiresNullableDirectives)
                {
                    writer.Text("#nullable restore");
                    writer.WriteLine();
                }
            }

            writer.Indentation++;
            writer.Punctuation(")");
            writer.Indentation--;
            writer.Write(suffix);
        }

        if (shouldWrapWithNullableDisableDirective)
        {
            WriteNullableRestoreDirective(writer);
        }
    }

    private static void WriteNullableDisableDirective(DeclarationWriter writer)
    {
        writer.Text("#nullable disable");
        writer.WriteLine();
    }

    private static void WriteNullableRestoreDirective(DeclarationWriter writer)
    {
        writer.WriteLine();
        writer.Text("#nullable restore");
    }

    private ImmutableArray<ParameterText> BuildParameters(ImmutableArray<PublicApiParameter> parameters)
    {
        // A default value can only be written with the C# syntax when all the following parameters have one too, except a params parameter.
        // Otherwise, the parameter is written with the attributes the default value is compiled to.
        var usesDefaultValueSyntax = new bool[parameters.Length];
        var followingParametersHaveDefaultValue = true;
        for (var i = parameters.Length - 1; i >= 0; i--)
        {
            if (parameters[i].IsParams || parameters[i].IsParamsCollection)
                continue;

            usesDefaultValueSyntax[i] = followingParametersHaveDefaultValue && CanUseDefaultValueSyntax(parameters[i]);
            followingParametersHaveDefaultValue = usesDefaultValueSyntax[i];
        }

        var result = ImmutableArray.CreateBuilder<ParameterText>(parameters.Length);
        var names = GetParameterNames(parameters);
        foreach (var parameter in parameters)
        {
            var writer = new DeclarationWriter(_options.NewLine, _textOnly);
            if (parameter.IsOptional && !usesDefaultValueSyntax[parameter.Ordinal])
            {
                WriteOptionalParameterAttributes(writer, parameter);
            }

            WriteParameterModifiersAndType(writer, parameter);
            writer.Space();
            writer.Write(PublicApiDeclarationSegmentKind.ParameterName, names[parameter.Ordinal]);
            if (usesDefaultValueSyntax[parameter.Ordinal])
            {
                writer.Space();
                writer.Punctuation("=");
                writer.Space();
                WriteConstant(writer, parameter.DefaultValue, parameter.Type, parameter.DefaultValueEnumMemberNames);
            }

            result.Add(new ParameterText(writer, parameter.Type));
        }

        return result.MoveToImmutable();
    }

    // In C#, the default value of a parameter whose type is a reference type other than string can only be null
    private static bool CanUseDefaultValueSyntax(PublicApiParameter parameter)
    {
        return parameter.HasDefaultValue && (parameter.DefaultValue is null || parameter.Type is PublicApiNamedTypeReference type && (type.IsValueType || type.IsSystemType("String")));
    }

    // The attributes, the modifiers and the type of a parameter (e.g. "[Attribute] this scoped ref int")
    private void WriteParameterModifiersAndType(DeclarationWriter writer, PublicApiParameter parameter)
    {
        foreach (var attribute in GetAttributes(parameter.Attributes))
        {
            WriteAttribute(writer, attribute);
            writer.Space();
        }

        if (parameter.IsThis)
        {
            writer.Keyword("this");
            writer.Space();
        }

        var scoped = parameter.IsScoped;
        switch (parameter.RefKind)
        {
            case PublicApiRefKind.None:
                if (parameter.IsParams || parameter.IsParamsCollection)
                {
                    writer.Keyword("params");
                    writer.Space();
                }
                else if (scoped)
                {
                    writer.Keyword("scoped");
                    writer.Space();
                }

                break;

            case PublicApiRefKind.Out:
                writer.Keyword("out");
                writer.Space();
                break;

            default:
                if (scoped)
                {
                    writer.Keyword("scoped");
                    writer.Space();
                }

                if (parameter.RefKind == PublicApiRefKind.In)
                {
                    writer.Keyword("in");
                    writer.Space();
                }
                else
                {
                    writer.Keyword("ref");
                    writer.Space();
                    if (parameter.RefKind == PublicApiRefKind.RefReadOnly)
                    {
                        writer.Keyword("readonly");
                        writer.Space();
                    }
                }

                break;
        }

        WriteTypeReference(writer, parameter.Type, includeNullableAnnotations: true);
    }

    // [Optional], followed by the attribute that stores the default value when the parameter has one
    private void WriteOptionalParameterAttributes(DeclarationWriter writer, PublicApiParameter parameter)
    {
        writer.Punctuation("[");
        WriteSystemTypeName(writer, "System.Runtime.InteropServices.Optional");
        writer.Punctuation("]");
        writer.Space();
        if (!parameter.HasDefaultValue)
            return;

        if (parameter.DefaultValue is decimal decimalValue)
        {
            var bits = decimal.GetBits(decimalValue);
            object[] arguments = [(byte)(bits[3] >> 16), (byte)(bits[3] < 0 ? 128 : 0), unchecked((uint)bits[2]), unchecked((uint)bits[1]), unchecked((uint)bits[0])];
            writer.Punctuation("[");
            WriteSystemTypeName(writer, "System.Runtime.CompilerServices.DecimalConstant");
            writer.Punctuation("(");
            for (var i = 0; i < arguments.Length; i++)
            {
                if (i > 0)
                {
                    writer.Punctuation(",");
                    writer.Space();
                }

                WriteConstant(writer, arguments[i]);
            }

            writer.Punctuation(")");
            writer.Punctuation("]");
            writer.Space();
            return;
        }

        // The default value of a value type or of a type parameter needs no attribute
        var valueWriter = writer.CreateWriter();
        WriteConstant(valueWriter, parameter.DefaultValue, parameter.Type, parameter.DefaultValueEnumMemberNames);
        if (valueWriter.GetText() is "default")
            return;

        writer.Punctuation("[");
        WriteSystemTypeName(writer, "System.Runtime.InteropServices.DefaultParameterValue");
        writer.Punctuation("(");
        writer.Write(valueWriter);
        writer.Punctuation(")");
        writer.Punctuation("]");
        writer.Space();
    }

    private void WriteSystemTypeName(DeclarationWriter writer, string name, bool isExpression = false)
    {
        writer.Write(PublicApiDeclarationSegmentKind.TypeName, _scope?.IsHidden("System", arity: 0, isExpression) is true ? "global::" + name : name);
    }

    // Two names can be the same once their invalid characters are replaced
    private static string[] GetParameterNames(ImmutableArray<PublicApiParameter> parameters)
    {
        var result = new string[parameters.Length];
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < parameters.Length; i++)
        {
            var name = parameters[i].Name is { } metadataName
                ? CSharpIdentifierHelper.GetValidIdentifier(metadataName)
                : "arg" + (i + 1).ToString(CultureInfo.InvariantCulture);
            var uniqueName = name;
            for (var suffix = 2; !usedNames.Add(uniqueName); suffix++)
            {
                uniqueName = name + "_" + suffix.ToString(CultureInfo.InvariantCulture);
            }

            result[i] = uniqueName;
        }

        return result;
    }

    // An oblivious reference type must be written in a '#nullable disable' context, as it would be read as non-nullable otherwise.
    // The annotations cannot be written in this context.
    private static bool RequiresNullableDirectives(ReadOnlySpan<PublicApiTypeReference> types, ImmutableArray<PublicApiGenericParameter> genericParameters)
    {
        var isOblivious = false;
        foreach (var type in types)
        {
            if (HasNullableAnnotation(type))
                return false;

            isOblivious |= IsOblivious(type);
        }

        return isOblivious && !genericParameters.Any(static genericParameter =>
            (genericParameter.HasReferenceTypeConstraint && genericParameter.NullableAnnotation == PublicApiNullableAnnotation.Annotated) ||
            genericParameter.ConstraintTypes.Any(HasNullableAnnotation));
    }

    private static bool IsOblivious(PublicApiTypeReference type)
    {
        return AnyType(type, static type => type is PublicApiArrayTypeReference or PublicApiNamedTypeReference { IsValueType: false } && type.NullableAnnotation == PublicApiNullableAnnotation.Oblivious);
    }

    private static bool HasNullableAnnotation(PublicApiTypeReference type)
    {
        return AnyType(type, static type => type is not PublicApiNamedTypeReference { IsValueType: true } && type.NullableAnnotation == PublicApiNullableAnnotation.Annotated);
    }

    private static bool AnyType(PublicApiTypeReference type, Func<PublicApiTypeReference, bool> predicate)
    {
        return predicate(type) || type switch
        {
            PublicApiArrayTypeReference array => AnyType(array.ElementType, predicate),
            PublicApiPointerTypeReference pointer => AnyType(pointer.ElementType, predicate),
            PublicApiNamedTypeReference named => named.GetAllTypeArguments().Any(typeArgument => AnyType(typeArgument, predicate)),
            PublicApiFunctionPointerTypeReference functionPointer => AnyType(functionPointer.ReturnType, predicate) || functionPointer.Parameters.Any(parameter => AnyType(parameter.Type, predicate)),
            _ => false,
        };
    }

    // Under the updated memory safety rules, a pointer type does not require an unsafe context
    private static bool RequiresUnsafeModifier(PublicApiAssembly assembly, PublicApiTypeReference type) => !assembly.UsesUpdatedMemorySafetyRules && CSharpSyntaxFacts.ContainsPointer(type);

    private static bool RequiresUnsafeModifier(PublicApiMethod method)
    {
        // Under the updated memory safety rules, the compiler marks the members requiring an unsafe context with an attribute.
        // Otherwise, a member requires an unsafe context when a pointer type appears in its signature (compiler compat mode).
        return method.Assembly.UsesUpdatedMemorySafetyRules
            ? method.RequiresUnsafe
            : HasPointerInSignature(method);
    }

    private static bool HasPointerInSignature(PublicApiMethod method)
    {
        return CSharpSyntaxFacts.ContainsPointer(method.ReturnType) || method.Parameters.Any(static parameter => CSharpSyntaxFacts.ContainsPointer(parameter.Type));
    }

    private void WriteReturnType(DeclarationWriter writer, PublicApiMethod method)
    {
        WriteReturnRefKind(writer, method.ReturnRefKind);
        WriteTypeReference(writer, method.ReturnType, includeNullableAnnotations: true);
    }

    private static void WriteReturnRefKind(DeclarationWriter writer, PublicApiRefKind refKind)
    {
        if (refKind == PublicApiRefKind.None)
            return;

        writer.Keyword("ref");
        writer.Space();
        if (refKind == PublicApiRefKind.RefReadOnly)
        {
            writer.Keyword("readonly");
            writer.Space();
        }
    }

    private static void WriteEmptyBody(DeclarationWriter writer)
    {
        writer.Space();
        writer.Punctuation("{");
        writer.Space();
        writer.Punctuation("}");
    }

    private static void WriteThrowNullBody(DeclarationWriter writer)
    {
        writer.Space();
        writer.Punctuation("=>");
        writer.Space();
        writer.Keyword("throw");
        writer.Space();
        writer.Keyword("null");
        writer.Punctuation(";");
    }

    private static void AddMemberModifiers(List<string> modifiers, PublicApiMember member, bool isReadOnly = false)
    {
        // The other modifiers are not allowed on an explicit implementation. An interface can make an inherited member abstract again.
        if (member.IsExplicitInterfaceImplementation)
        {
            if (member.IsStatic)
            {
                modifiers.Add("static");
            }

            if (member.IsAbstract)
            {
                modifiers.Add("abstract");
            }

            return;
        }

        var isInterface = member.DeclaringType!.TypeKind == PublicApiTypeKind.Interface;
        if (!isInterface || !member.IsAbstract || member.Accessibility != PublicApiAccessibility.Public || member is PublicApiEvent)
        {
            modifiers.Add(CSharpSyntaxFacts.GetAccessibilityText(member.Accessibility));
        }

        if (member.IsNew)
        {
            modifiers.Add("new");
        }

        if (member.IsStatic)
        {
            modifiers.Add("static");
        }

        if (isReadOnly)
        {
            modifiers.Add("readonly");
        }

        if (!isInterface)
        {
            AddInheritanceModifiers(modifiers, member);
        }
        else if (member.IsStatic)
        {
            if (member.IsAbstract)
            {
                modifiers.Add("abstract");
            }
            else if (member.IsVirtual)
            {
                modifiers.Add("virtual");
            }
        }
        else if (!member.IsAbstract && !member.IsVirtual)
        {
            // The instance members of an interface are virtual by default
            modifiers.Add("sealed");
        }
    }

    private static void AddInheritanceModifiers(List<string> modifiers, PublicApiMember member)
    {
        if (member.IsAbstract)
        {
            modifiers.Add("abstract");
            if (member.IsOverride)
            {
                modifiers.Add("override");
            }
        }
        else if (member.IsVirtual)
        {
            modifiers.Add("virtual");
        }
        else if (member.IsSealed)
        {
            modifiers.Add("sealed");
            modifiers.Add("override");
        }
        else if (member.IsOverride)
        {
            modifiers.Add("override");
        }
    }

    private static void WriteKeywords(DeclarationWriter writer, List<string> keywords)
    {
        for (var i = 0; i < keywords.Count; i++)
        {
            if (i > 0)
            {
                writer.Space();
            }

            writer.Keyword(keywords[i]);
        }
    }

    private void WriteMemberAttributes(DeclarationWriter writer, ImmutableArray<PublicApiAttribute> attributes)
    {
        foreach (var attribute in GetAttributes(attributes))
        {
            WriteAttribute(writer, attribute);
            writer.WriteLine();
        }
    }

    private IEnumerable<PublicApiAttribute> GetAttributes(ImmutableArray<PublicApiAttribute> attributes)
    {
        if (!_options.IncludeAttributes)
            return [];

        var filter = _options.AttributeFilter;
        return attributes.Where(attribute => (filter is null ? CSharpSyntaxFacts.IsDisplayedAttribute(attribute) : filter(attribute)) && !ReferencesHiddenType(attribute));
    }

    // The files do not declare the types that are not visible outside the assembly, so an attribute that refers to one of them does not compile
    private bool ReferencesHiddenType(PublicApiAttribute attribute)
    {
        return _assembly is not null &&
               (attribute.ConstructorArguments.Any(HasHiddenType) || attribute.NamedArguments.Any(argument => HasHiddenType(argument.Value)));

        // An assembly can declare the attributes that its target framework doesn't have, with their enums (e.g. DynamicallyAccessedMembersAttribute).
        // These attributes are written, so that the API is the same as the one of the other target frameworks.
        bool HasHiddenType(PublicApiAttributeArgument argument) => ReferencesHiddenType(argument, ignoreEnums: IsHiddenType(attribute.AttributeType));
    }

    private bool ReferencesHiddenType(PublicApiAttributeArgument argument, bool ignoreEnums)
    {
        return argument.Value switch
        {
            // The type of the enum, or the type of the elements of the array, is written too
            _ when !ignoreEnums && argument.Kind is PublicApiAttributeArgumentKind.Enum or PublicApiAttributeArgumentKind.Array && argument.Value is not null && ReferencesHiddenType(argument.Type) => true,
            PublicApiTypeReference type => ReferencesHiddenType(type),
            ImmutableArray<PublicApiAttributeArgument> values => values.Any(value => ReferencesHiddenType(value, ignoreEnums)),
            _ => false,
        };
    }

    private bool ReferencesHiddenType(PublicApiTypeReference type)
    {
        return AnyType(type, IsHiddenType);
    }

    private bool IsHiddenType(PublicApiTypeReference type)
    {
        if (_assembly is null || type is not PublicApiNamedTypeReference { IsPrimitive: false } named)
            return false;

        return IsDeclaredInAssembly(named) && _assembly.FindType(named.FullName) is null;
    }

    private bool IsDeclaredInAssembly(PublicApiNamedTypeReference type)
    {
        // The name of a type stored in an attribute has no assembly name when the type is declared in the assembly
        return type.AssemblyName is null || string.Equals(type.AssemblyName, _assembly!.IsModuleOnly ? _assembly.Module.Name : _assembly.Name, StringComparison.Ordinal);
    }

    private void WriteAttribute(DeclarationWriter writer, PublicApiAttribute attribute, string? target = null)
    {
        writer.Punctuation("[");
        if (target is not null)
        {
            writer.Keyword(target);
            writer.Punctuation(":");
            writer.Space();
        }

        WriteAttributeContent(writer, attribute);
        writer.Punctuation("]");
    }

    public void WriteAttributeContent(DeclarationWriter writer, PublicApiAttribute attribute)
    {
        WriteAttributeName(writer, attribute.AttributeType);
        if (!attribute.AreArgumentsDecoded)
        {
            writer.Punctuation("(");
            writer.Text("/* The arguments cannot be read */");
            writer.Punctuation(")");
            return;
        }

        if (attribute.ConstructorArguments.IsEmpty && attribute.NamedArguments.IsEmpty)
            return;

        writer.Punctuation("(");
        var isFirst = true;
        foreach (var argument in attribute.ConstructorArguments)
        {
            if (!isFirst)
            {
                writer.Punctuation(",");
                writer.Space();
            }

            isFirst = false;
            if (argument.Value is null && argument.Kind is PublicApiAttributeArgumentKind.Type or PublicApiAttributeArgumentKind.Array)
            {
                // The type selects the constructor when there are several ones
                writer.Punctuation("(");
                WriteAttributeTypeReference(writer, argument.Type);
                writer.Punctuation(")");
            }

            WriteAttributeArgument(writer, argument);
        }

        foreach (var argument in attribute.NamedArguments)
        {
            if (!isFirst)
            {
                writer.Punctuation(",");
                writer.Space();
            }

            isFirst = false;
            writer.Write(PublicApiDeclarationSegmentKind.MemberName, CSharpIdentifierHelper.GetValidIdentifier(argument.Name));
            writer.Space();
            writer.Punctuation("=");
            writer.Space();
            WriteAttributeArgument(writer, argument.Value);
        }

        writer.Punctuation(")");
    }

    private void WriteAttributeName(DeclarationWriter writer, PublicApiNamedTypeReference type)
    {
        if (type.ContainingType is not null)
        {
            WriteNamedTypeReference(writer, type.ContainingType, includeNullableAnnotations: false, isExpression: false);
            writer.Punctuation(".");
        }

        var name = CSharpSyntaxFacts.GetAttributeName(type.Name);
        if (type.ContainingType is null)
        {
            var isHidden = type.Namespace.Length > 0
                ? IsHidden(type.Namespace, arity: 0, isExpression: false)
                : IsHidden(type.Name, arity: 0, isExpression: false) || IsHidden(name, arity: 0, isExpression: false);
            name = (isHidden ? "global::" : string.Empty) + (type.Namespace.Length > 0 ? CSharpIdentifierHelper.GetValidNamespace(type.Namespace) + "." : string.Empty) + name;
        }

        writer.Write(PublicApiDeclarationSegmentKind.TypeName, name, type);
    }

    // The name is the namespace of a type, or the name of a type of the global namespace
    private bool IsHidden(string name, int arity, bool isExpression)
    {
        if (_scope is null)
            return false;

        var separatorIndex = name.IndexOf('.', StringComparison.Ordinal);
        return _scope.IsHidden(separatorIndex < 0 ? name : name[..separatorIndex], arity, isExpression);
    }

    // The qualified name of a type, without its type arguments. The containing type of a nested type is written by the callers.
    private string GetQualifiedName(PublicApiNamedTypeReference type, bool isExpression)
    {
        var name = CSharpIdentifierHelper.GetValidTypeName(type.Name);
        if (type.ContainingType is not null)
            return name;

        if (type.Namespace.Length == 0)
            return IsHidden(type.Name, MetadataNameHelper.GetGenericArity(type.MetadataName), isExpression) ? "global::" + name : name;

        name = CSharpIdentifierHelper.GetValidNamespace(type.Namespace) + "." + name;
        return IsHidden(type.Namespace, arity: 0, isExpression) ? "global::" + name : name;
    }

    private void WriteAttributeArgument(DeclarationWriter writer, PublicApiAttributeArgument argument)
    {
        if (argument.Value is null)
        {
            writer.Keyword("null");
            return;
        }

        switch (argument.Kind)
        {
            case PublicApiAttributeArgumentKind.Array:
                {
                    var values = (ImmutableArray<PublicApiAttributeArgument>)argument.Value;
                    writer.Keyword("new");
                    writer.Space();
                    var elementType = (argument.Type as PublicApiArrayTypeReference)?.ElementType;
                    if (elementType is null)
                    {
                        writer.Write(PublicApiDeclarationSegmentKind.TypeName, "object");
                    }
                    else
                    {
                        WriteAttributeTypeReference(writer, elementType);
                    }

                    writer.Punctuation("[]");
                    writer.Space();
                    writer.Punctuation("{");
                    writer.Space();
                    for (var i = 0; i < values.Length; i++)
                    {
                        if (i > 0)
                        {
                            writer.Punctuation(",");
                            writer.Space();
                        }

                        WriteAttributeArgument(writer, values[i]);
                    }

                    writer.Space();
                    writer.Punctuation("}");
                    return;
                }

            case PublicApiAttributeArgumentKind.Type:
                writer.Keyword("typeof");
                writer.Punctuation("(");
                WriteAttributeTypeReference(writer, (PublicApiTypeReference)argument.Value);
                writer.Punctuation(")");
                return;

            case PublicApiAttributeArgumentKind.Enum:
                if (!argument.EnumMemberNames.IsEmpty)
                {
                    for (var i = 0; i < argument.EnumMemberNames.Length; i++)
                    {
                        if (i > 0)
                        {
                            writer.Space();
                            writer.Operator("|");
                            writer.Space();
                        }

                        WriteAttributeTypeReference(writer, argument.Type, isExpression: true);
                        writer.Punctuation(".");
                        writer.Write(PublicApiDeclarationSegmentKind.MemberName, CSharpIdentifierHelper.GetValidIdentifier(argument.EnumMemberNames[i]));
                    }

                    WriteEnumValueComment(writer, argument.Type, argument.Value);
                    return;
                }

                writer.Punctuation("(");
                WriteAttributeTypeReference(writer, argument.Type);
                writer.Punctuation(")");
                WriteEnumValue(writer, argument.Value);
                return;

            default:
                WriteConstant(writer, argument.Value);
                return;
        }
    }

    // Types used in attribute arguments are written without nullable annotations.
    // Types decoded from serialized names (typeof, named arguments) are not known to be primitive types, and can be unbound generic types.
    private void WriteAttributeTypeReference(DeclarationWriter writer, PublicApiTypeReference type, bool isExpression = false)
    {
        if (IsFromSerializedName(type))
        {
            WriteSerializedTypeName(writer, type, isExpression);
            return;
        }

        WriteTypeReference(writer, type, includeNullableAnnotations: false, isExpression);
    }

    private static bool IsFromSerializedName(PublicApiTypeReference type)
    {
        return type switch
        {
            PublicApiNamedTypeReference named => named.IsFromSerializedName,
            PublicApiArrayTypeReference array => IsFromSerializedName(array.ElementType),
            PublicApiPointerTypeReference pointer => IsFromSerializedName(pointer.ElementType),
            _ => false,
        };
    }

    private void WriteSerializedTypeName(DeclarationWriter writer, PublicApiTypeReference type, bool isExpression = false)
    {
        switch (type)
        {
            case PublicApiNamedTypeReference named:
                if (named.IsNullableValueType)
                {
                    WriteSerializedTypeName(writer, named.TypeArguments[0]);
                    writer.Punctuation("?");
                    return;
                }

                if (CSharpSyntaxFacts.GetKeywordTypeName(named) is { } keyword)
                {
                    writer.Write(PublicApiDeclarationSegmentKind.TypeName, keyword, named);
                    return;
                }

                if (named.ContainingType is not null)
                {
                    WriteSerializedTypeName(writer, named.ContainingType, isExpression);
                    writer.Punctuation(".");
                }

                writer.Write(PublicApiDeclarationSegmentKind.TypeName, GetQualifiedName(named, isExpression), named);
                if (named.TypeArguments.IsEmpty)
                {
                    // An unbound generic type (e.g. typeof(Dictionary<,>)) has no type arguments
                    var arity = MetadataNameHelper.GetGenericArity(named.MetadataName);
                    if (arity > 0)
                    {
                        writer.Punctuation("<" + new string(',', arity - 1) + ">");
                    }
                }
                else
                {
                    writer.Punctuation("<");
                    for (var i = 0; i < named.TypeArguments.Length; i++)
                    {
                        if (i > 0)
                        {
                            writer.Punctuation(",");
                            writer.Space();
                        }

                        WriteSerializedTypeName(writer, named.TypeArguments[i]);
                    }

                    writer.Punctuation(">");
                }

                return;

            case PublicApiArrayTypeReference array:
                WriteSerializedTypeName(writer, array.ElementType);
                writer.Punctuation("[" + new string(',', array.Rank - 1) + "]");
                return;

            case PublicApiPointerTypeReference pointer:
                WriteSerializedTypeName(writer, pointer.ElementType);
                writer.Punctuation("*");
                return;

            default:
                WriteTypeReference(writer, type, includeNullableAnnotations: false);
                return;
        }
    }

    public void WriteTypeReference(DeclarationWriter writer, PublicApiTypeReference type, bool includeNullableAnnotations, bool isExpression = false)
    {
        // A text-only writer receives the type reference directly instead of copying it from a child writer. A type reference has no
        // line break, so the text is the same: the first character written indents the line, and an empty reference writes nothing.
        var typeWriter = writer.IsTextOnly ? writer : writer.CreateWriter();
        var start = typeWriter.Position;
        var isReferenceType = false;
        switch (type)
        {
            case PublicApiNamedTypeReference named:
                if (named.IsNullableValueType)
                {
                    WriteTypeReference(typeWriter, named.TypeArguments[0], includeNullableAnnotations);
                    typeWriter.Punctuation("?");
                    break;
                }

                isReferenceType = !named.IsValueType;
                WriteNamedTypeReference(typeWriter, named, includeNullableAnnotations, isExpression);
                break;

            case PublicApiTypeParameterReference typeParameter:
                // A type parameter constrained to a value type is never annotated: T? is Nullable<T>
                isReferenceType = true;
                typeWriter.Write(PublicApiDeclarationSegmentKind.TypeParameterName, CSharpIdentifierHelper.GetValidTypeName(typeParameter.Name), typeParameter);
                break;

            case PublicApiArrayTypeReference array:
                isReferenceType = true;
                WriteTypeReference(typeWriter, array.ElementType, includeNullableAnnotations);
                typeWriter.Punctuation("[" + new string(',', array.Rank - 1) + "]");
                break;

            case PublicApiPointerTypeReference pointer:
                WriteTypeReference(typeWriter, pointer.ElementType, includeNullableAnnotations);
                typeWriter.Punctuation("*");
                break;

            case PublicApiFunctionPointerTypeReference functionPointer:
                typeWriter.Keyword("delegate");
                typeWriter.Punctuation("*");
                if (functionPointer.CallingConvention != PublicApiCallingConvention.Managed)
                {
                    typeWriter.Space();
                    typeWriter.Keyword("unmanaged");
                    var callingConventions = CSharpSyntaxFacts.GetCallingConventionNames(functionPointer);
                    if (!callingConventions.IsEmpty)
                    {
                        typeWriter.Punctuation("[");
                        typeWriter.Text(string.Join(", ", callingConventions.Select(CSharpIdentifierHelper.GetValidIdentifier)));
                        typeWriter.Punctuation("]");
                    }
                }

                typeWriter.Punctuation("<");
                foreach (var parameter in functionPointer.Parameters)
                {
                    switch (parameter.RefKind)
                    {
                        case PublicApiRefKind.In:
                            typeWriter.Keyword("in");
                            typeWriter.Space();
                            break;

                        case PublicApiRefKind.Out:
                            typeWriter.Keyword("out");
                            typeWriter.Space();
                            break;

                        default:
                            WriteReturnRefKind(typeWriter, parameter.RefKind);
                            break;
                    }

                    WriteTypeReference(typeWriter, parameter.Type, includeNullableAnnotations);
                    typeWriter.Punctuation(",");
                    typeWriter.Space();
                }

                WriteReturnRefKind(typeWriter, functionPointer.ReturnRefKind);
                WriteTypeReference(typeWriter, functionPointer.ReturnType, includeNullableAnnotations);
                typeWriter.Punctuation(">");
                break;
        }

        if (includeNullableAnnotations && isReferenceType && type.NullableAnnotation == PublicApiNullableAnnotation.Annotated && !typeWriter.EndsWith('?', start))
        {
            typeWriter.Punctuation("?");
        }

        if (typeWriter != writer)
        {
            writer.Write(typeWriter);
        }
    }

    // Each nesting level is written with its own type arguments (e.g. Outer<int>.Inner<string>)
    private void WriteNamedTypeReference(DeclarationWriter writer, PublicApiNamedTypeReference type, bool includeNullableAnnotations, bool isExpression)
    {
        // A tuple is written with the tuple syntax when its elements are named (e.g. (int Count, string Name))
        if (CSharpSyntaxFacts.TryGetTupleElements(type, out var elements) && elements.Exists(static element => element.Name is not null))
        {
            writer.Punctuation("(");
            for (var i = 0; i < elements.Count; i++)
            {
                if (i > 0)
                {
                    writer.Punctuation(",");
                    writer.Space();
                }

                WriteTypeReference(writer, elements[i].Type, includeNullableAnnotations);
                if (elements[i].Name is { } elementName)
                {
                    writer.Space();
                    writer.Write(PublicApiDeclarationSegmentKind.MemberName, CSharpIdentifierHelper.GetValidIdentifier(elementName));
                }
            }

            writer.Punctuation(")");
            return;
        }

        if (type.ContainingType is not null)
        {
            WriteNamedTypeReference(writer, type.ContainingType, includeNullableAnnotations, isExpression);
            writer.Punctuation(".");
        }

        writer.Write(PublicApiDeclarationSegmentKind.TypeName, GetCompilableTypeName(type, isExpression), type);
        if (type.TypeArguments.IsEmpty)
            return;

        writer.Punctuation("<");
        for (var i = 0; i < type.TypeArguments.Length; i++)
        {
            if (i > 0)
            {
                writer.Punctuation(",");
                writer.Space();
            }

            WriteTypeReference(writer, type.TypeArguments[i], includeNullableAnnotations);
        }

        writer.Punctuation(">");
    }

    private string GetCompilableTypeName(PublicApiNamedTypeReference type, bool isExpression)
    {
        if (type.IsDynamic)
            return "dynamic";

        if (type.IsPrimitive)
        {
            // TypedReference has never been mapped, and was written as object
            return CSharpSyntaxFacts.GetKeywordTypeName(type) ?? "object";
        }

        if (type.IsSystemType("Decimal"))
            return "decimal";

        return GetQualifiedName(type, isExpression);
    }

    // A constant of an enum type is stored as its underlying value, and is written using the members of the enum
    private void WriteConstant(DeclarationWriter writer, object? value, PublicApiTypeReference type, ImmutableArray<string> enumMemberNames)
    {
        // The default value of a value type or of a type parameter is stored as null
        if (value is null && type is PublicApiTypeParameterReference or PublicApiNamedTypeReference { IsValueType: true, IsNullableValueType: false })
        {
            writer.Keyword("default");
            return;
        }

        var enumType = type as PublicApiNamedTypeReference;
        if (enumType is { IsNullableValueType: true })
        {
            enumType = enumType.TypeArguments[0] as PublicApiNamedTypeReference;
        }

        if (enumType is not { IsValueType: true } || CSharpSyntaxFacts.GetKeywordTypeName(enumType) is not null || !EnumMetadata.TryGetValueBits(value, out _))
        {
            WriteConstant(writer, value);
            return;
        }

        if (enumMemberNames.IsEmpty)
        {
            writer.Punctuation("(");
            WriteTypeReference(writer, enumType, includeNullableAnnotations: false);
            writer.Punctuation(")");
            WriteEnumValue(writer, value!);
            return;
        }

        for (var i = 0; i < enumMemberNames.Length; i++)
        {
            if (i > 0)
            {
                writer.Space();
                writer.Punctuation("|");
                writer.Space();
            }

            WriteTypeReference(writer, enumType, includeNullableAnnotations: false, isExpression: true);
            writer.Punctuation(".");
            writer.Write(PublicApiDeclarationSegmentKind.MemberName, CSharpIdentifierHelper.GetValidIdentifier(enumMemberNames[i]));
        }

        WriteEnumValueComment(writer, enumType, value!);
    }

    // The compiler copies the value of the enum, not its name. The file does not contain the values of an enum that is not one of its types, so the value is
    // written after the name to show that it changes. An internal copy of an enum of the framework is written as the enum it replaces, so that the text is the
    // same for all the target frameworks.
    private void WriteEnumValueComment(DeclarationWriter writer, PublicApiTypeReference enumType, object value)
    {
        if (_assembly is null || enumType is not PublicApiNamedTypeReference named || IsDeclaredInAssembly(named) && _assembly.FindType(named.FullName) is not null)
            return;

        writer.Space();
        writer.Text("/* " + Convert.ToString(value, CultureInfo.InvariantCulture) + " */");
    }

    // The value that follows a cast to an enum type. The compiler reads "(Type)-1" as a subtraction.
    private static void WriteEnumValue(DeclarationWriter writer, object value)
    {
        writer.Write(PublicApiDeclarationSegmentKind.NumericLiteral, CSharpLiteralFormatter.FormatEnumValue(value));
    }

    private static void WriteConstant(DeclarationWriter writer, object? value)
    {
        var text = CSharpLiteralFormatter.Format(value);
        var kind = value switch
        {
            null or bool => PublicApiDeclarationSegmentKind.Keyword,
            string or char => PublicApiDeclarationSegmentKind.StringLiteral,
            _ => PublicApiDeclarationSegmentKind.NumericLiteral,
        };

        writer.Write(kind, text);
    }

    private static bool IsGeneratedUnionCaseConstructor(PublicApiMethod constructor)
    {
        return !constructor.IsStatic && constructor.Parameters.Length == 1 && constructor.Parameters[0].RefKind == PublicApiRefKind.None;
    }

    private static bool IsGeneratedUnionValueProperty(PublicApiProperty property)
    {
        return string.Equals(property.Name, "Value", StringComparison.Ordinal) &&
               property.GetMethod is not null &&
               property.Parameters.IsEmpty &&
               property.Type is PublicApiNamedTypeReference type &&
               type.IsSystemType("Object");
    }

    private static IEnumerable<PublicApiMethod> GetAccessors(PublicApiMember member)
    {
        return member switch
        {
            PublicApiMethod method => [method],
            PublicApiProperty property => new[] { property.GetMethod, property.SetMethod }.OfType<PublicApiMethod>(),
            PublicApiEvent @event => new[] { @event.AddMethod, @event.RemoveMethod, @event.RaiseMethod }.OfType<PublicApiMethod>(),
            _ => [],
        };
    }

    // extension<T>(Receiver receiver) where T : constraint { members }
    private bool TryWriteExtensionBlock(DeclarationWriter writer, PublicApiType type, PublicApiExtensionBlock block)
    {
        var scope = _scope;
        _scope = scope?.CreateTypeParameterScope(block.GenericParameters);
        try
        {
            return TryWriteExtensionBlockCore(writer, type, block);
        }
        finally
        {
            _scope = scope;
        }
    }

    private bool TryWriteExtensionBlockCore(DeclarationWriter writer, PublicApiType type, PublicApiExtensionBlock block)
    {
        var members = new List<(MemberSortKey SortKey, DeclarationWriter Writer)>();
        foreach (var member in block.Members)
        {
            AddMember(writer, members, type, member);
        }

        if (members.Count == 0)
            return false;

        writer.Keyword("extension");
        WriteGenericParameterNames(writer, block.GenericParameters);
        writer.Punctuation("(");
        WriteParameterModifiersAndType(writer, block.Receiver);
        if (!string.IsNullOrEmpty(block.Receiver.Name))
        {
            writer.Space();
            writer.Write(PublicApiDeclarationSegmentKind.ParameterName, CSharpIdentifierHelper.GetValidIdentifier(block.Receiver.Name));
        }

        writer.Punctuation(")");
        WriteConstraints(writer, block.GenericParameters);
        writer.WriteLine();
        writer.Punctuation("{");
        writer.WriteLine();
        writer.Indentation++;
        WriteMembers(writer, members);
        writer.Indentation--;
        writer.Punctuation("}");
        return true;
    }

    private sealed record ParameterText(DeclarationWriter Writer, PublicApiTypeReference Type);
}
