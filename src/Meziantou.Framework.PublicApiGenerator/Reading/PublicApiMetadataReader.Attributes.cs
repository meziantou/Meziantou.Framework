using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace Meziantou.Framework.PublicApiGenerator;

internal sealed partial class PublicApiMetadataReader
{
    // An invalid type can inherit from itself
    private const int MaxBaseTypeDepth = 256;

    private const string NullableAttributeFullName = "System.Runtime.CompilerServices.NullableAttribute";
    private const string NullableContextAttributeFullName = "System.Runtime.CompilerServices.NullableContextAttribute";
    private const string TupleElementNamesAttributeFullName = "System.Runtime.CompilerServices.TupleElementNamesAttribute";
    private const string DynamicAttributeFullName = "System.Runtime.CompilerServices.DynamicAttribute";
    private const string DecimalConstantAttributeFullName = "System.Runtime.CompilerServices.DecimalConstantAttribute";
    private const string MemberNotNullAttributeFullName = "System.Diagnostics.CodeAnalysis.MemberNotNullAttribute";
    private const string MemberNotNullWhenAttributeFullName = "System.Diagnostics.CodeAnalysis.MemberNotNullWhenAttribute";

    /// <param name="attributes">The attributes to read.</param>
    /// <param name="declaringTypeHandle">The type that declares the method or property the attributes are applied to. When set, the members named by <c>MemberNotNull</c> and <c>MemberNotNullWhen</c> that are not visible from outside the assembly are removed.</param>
    private ImmutableArray<PublicApiAttribute> ReadAttributes(CustomAttributeHandleCollection attributes, TypeDefinitionHandle declaringTypeHandle = default)
    {
        if (attributes.Count == 0)
            return [];

        var result = ImmutableArray.CreateBuilder<PublicApiAttribute>(attributes.Count);
        foreach (var attributeHandle in attributes)
        {
            var attribute = _metadataReader.GetCustomAttribute(attributeHandle);
            if (GetAttributeType(attribute) is not { } attributeType)
                continue;

            if (TryDecodeAttributeArguments(attribute, out var constructorArguments, out var namedArguments))
            {
                var publicApiAttribute = new PublicApiAttribute(attributeType, constructorArguments, namedArguments, areArgumentsDecoded: true);
                if (!declaringTypeHandle.IsNil)
                {
                    publicApiAttribute = RemoveNonPublicNotNullMembers(declaringTypeHandle, publicApiAttribute);
                    if (publicApiAttribute is null)
                        continue;
                }

                result.Add(publicApiAttribute);
            }
            else
            {
                result.Add(new PublicApiAttribute(attributeType, [], [], areArgumentsDecoded: false));
            }
        }

        if (result.Count < 2)
            return result.ToImmutable();

        // Sorted so that the model does not depend on the order of the metadata table, which is the order of the declarations
        return [.. result.OrderBy(GetAttributeSortText, PublicApiOrdering.AttributeComparer)];
    }

    // MemberNotNull and MemberNotNullWhen often name private fields, which are not part of the public API.
    // Returns null when the attribute names only such members.
    private PublicApiAttribute? RemoveNonPublicNotNullMembers(TypeDefinitionHandle declaringTypeHandle, PublicApiAttribute attribute)
    {
        if (attribute.AttributeType.FullName is not (MemberNotNullAttributeFullName or MemberNotNullWhenAttributeFullName) || attribute.ConstructorArguments.IsEmpty)
            return attribute;

        var membersArgument = attribute.ConstructorArguments[^1];
        switch (membersArgument)
        {
            case { Kind: PublicApiAttributeArgumentKind.Constant, Value: string memberName }:
                return IsNonPublicFieldOrProperty(declaringTypeHandle, memberName) ? null : attribute;

            case { Kind: PublicApiAttributeArgumentKind.Array, Value: ImmutableArray<PublicApiAttributeArgument> memberNames }:
                var publicMemberNames = memberNames.RemoveAll(argument => argument.Value is string name && IsNonPublicFieldOrProperty(declaringTypeHandle, name));
                if (publicMemberNames.Length == memberNames.Length)
                    return attribute;

                if (publicMemberNames.IsEmpty)
                    return null;

                var constructorArguments = attribute.ConstructorArguments.SetItem(attribute.ConstructorArguments.Length - 1, new PublicApiAttributeArgument(membersArgument.Type, PublicApiAttributeArgumentKind.Array, publicMemberNames));
                return new PublicApiAttribute(attribute.AttributeType, constructorArguments, attribute.NamedArguments, areArgumentsDecoded: true);

            default:
                return attribute;
        }
    }

    // The member is searched in the type and its base types declared in the assembly.
    // A member that is not found, such as a member of a base type declared in another assembly, is considered visible.
    private bool IsNonPublicFieldOrProperty(TypeDefinitionHandle typeDefinitionHandle, string memberName)
    {
        var handle = (EntityHandle)typeDefinitionHandle;
        for (var depth = 0; depth < MaxBaseTypeDepth && TryGetDefinitionInAssembly(handle, out var currentHandle); depth++)
        {
            var typeDefinition = _metadataReader.GetTypeDefinition(currentHandle);
            var isFound = false;
            foreach (var fieldHandle in typeDefinition.GetFields())
            {
                var field = _metadataReader.GetFieldDefinition(fieldHandle);
                if (!_metadataReader.StringComparer.Equals(field.Name, memberName))
                    continue;

                if (IsVisible(field.Attributes))
                    return false;

                isFound = true;
            }

            foreach (var propertyHandle in typeDefinition.GetProperties())
            {
                var property = _metadataReader.GetPropertyDefinition(propertyHandle);
                if (!_metadataReader.StringComparer.Equals(property.Name, memberName))
                    continue;

                var accessors = property.GetAccessors();
                if (IsVisibleAccessor(accessors.Getter) || IsVisibleAccessor(accessors.Setter))
                    return false;

                isFound = true;
            }

            if (isFound)
                return true;

            handle = typeDefinition.BaseType;
        }

        return false;

        bool IsVisibleAccessor(MethodDefinitionHandle accessorHandle)
        {
            return !accessorHandle.IsNil && IsVisible(_metadataReader.GetMethodDefinition(accessorHandle).Attributes);
        }
    }

    private bool TryGetDefinitionInAssembly(EntityHandle handle, out TypeDefinitionHandle typeDefinitionHandle)
    {
        switch (handle.Kind)
        {
            case HandleKind.TypeDefinition:
                typeDefinitionHandle = (TypeDefinitionHandle)handle;
                return true;

            case HandleKind.TypeSpecification:
                var typeSpecification = _metadataReader.GetTypeSpecification((TypeSpecificationHandle)handle);
                var blobReader = _metadataReader.GetBlobReader(typeSpecification.Signature);
                if (blobReader.ReadSignatureTypeCode() is SignatureTypeCode.GenericTypeInstance)
                {
                    blobReader.ReadCompressedInteger(); // CLASS or VALUETYPE
                    var genericTypeHandle = blobReader.ReadTypeHandle();
                    if (genericTypeHandle.Kind is HandleKind.TypeDefinition)
                    {
                        typeDefinitionHandle = (TypeDefinitionHandle)genericTypeHandle;
                        return true;
                    }
                }

                break;
        }

        typeDefinitionHandle = default;
        return false;
    }

    private static string GetAttributeSortText(PublicApiAttribute attribute)
    {
        var writer = new DeclarationWriter("\n", textOnly: true);
        CSharpCompilableFormatter.Unscoped.WriteAttributeContent(writer, attribute);
        return writer.GetText();
    }

    private PublicApiNamedTypeReference? GetAttributeType(CustomAttribute attribute)
    {
        EntityHandle typeHandle;
        switch (attribute.Constructor.Kind)
        {
            case HandleKind.MethodDefinition:
                typeHandle = _metadataReader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).GetDeclaringType();
                break;

            case HandleKind.MemberReference:
                typeHandle = _metadataReader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
                break;

            default:
                return null;
        }

        return TypeReferenceBuilder.Build(DecodeTypeFromEntityHandle(typeHandle, genericContext: default)) as PublicApiNamedTypeReference;
    }

    private bool TryDecodeAttributeArguments(CustomAttribute attribute, out ImmutableArray<PublicApiAttributeArgument> constructorArguments, out ImmutableArray<PublicApiAttributeNamedArgument> namedArguments)
    {
        if (!_customAttributeDecoder.TryDecode(attribute, out var value))
        {
            constructorArguments = [];
            namedArguments = [];
            return false;
        }

        constructorArguments = [.. value.FixedArguments.Select(ConvertAttributeArgument)];
        namedArguments = [.. value.NamedArguments
            .Select(argument => new PublicApiAttributeNamedArgument(
                argument.Name ?? string.Empty,
                argument.Kind == CustomAttributeNamedArgumentKind.Field ? PublicApiAttributeNamedArgumentKind.Field : PublicApiAttributeNamedArgumentKind.Property,
                ConvertAttributeArgument(new CustomAttributeTypedArgument<RawType>(argument.Type, argument.Value))))
            .OrderBy(static argument => argument.Name, StringComparer.Ordinal)];
        return true;
    }

    private PublicApiAttributeArgument ConvertAttributeArgument(CustomAttributeTypedArgument<RawType> argument)
    {
        var type = TypeReferenceBuilder.Build(argument.Type);
        switch (argument.Value)
        {
            case ImmutableArray<CustomAttributeTypedArgument<RawType>> values:
                return new PublicApiAttributeArgument(type, PublicApiAttributeArgumentKind.Array, values.Select(ConvertAttributeArgument).ToImmutableArray());

            case RawType typeValue:
                return new PublicApiAttributeArgument(type, PublicApiAttributeArgumentKind.Type, TypeReferenceBuilder.Build(typeValue));
        }

        if (argument.Type is RawType.Array)
            return new PublicApiAttributeArgument(type, PublicApiAttributeArgumentKind.Array, value: null);

        if (argument.Type is RawType.Named namedType && namedType.IsSystemType("Type"))
            return new PublicApiAttributeArgument(type, PublicApiAttributeArgumentKind.Type, value: null);

        if (argument.Value is not null && GetTypeDefinition(argument.Type) is { } definition && IsEnumType(definition))
            return new PublicApiAttributeArgument(type, PublicApiAttributeArgumentKind.Enum, argument.Value, GetEnumMemberNames(definition, argument.Value));

        return new PublicApiAttributeArgument(type, PublicApiAttributeArgumentKind.Constant, argument.Value);
    }

    // An enum nested in a generic type is constructed with the type arguments of its containing types
    private static RawType.Named? GetTypeDefinition(RawType type)
    {
        return type switch
        {
            RawType.Named named => named,
            RawType.GenericInstance genericInstance => genericInstance.Definition,
            _ => null,
        };
    }

    private bool IsEnumType(RawType.Named type)
    {
        if (type.IsPrimitive || type.IsSystemType("String") || type.IsSystemType("Object") || type.IsSystemType("Type"))
            return false;

        if (TryGetTypeDefinition(type, out var typeDefinitionHandle))
        {
            var typeDefinition = _metadataReader.GetTypeDefinition(typeDefinitionHandle);
            return string.Equals(GetTypeFullName(typeDefinition.BaseType), "System.Enum", StringComparison.Ordinal);
        }

        // Types used as attribute arguments are primitive types, string, Type, enums or arrays.
        // A type declared in another assembly cannot be resolved, so it is assumed to be an enum.
        return true;
    }

    private ImmutableArray<string> GetEnumMemberNames(RawType.Named enumType, object value)
    {
        if (!EnumMetadata.TryGetValueBits(value, out var valueBits))
            return [];

        var key = (enumType.AssemblyName, enumType.FullName);
        if (!_enums.TryGetValue(key, out var enumMetadata))
        {
            enumMetadata = FindTypeDefinition(enumType) is { } definition ? EnumMetadata.Create(definition.Module.Reader, definition.Handle) : null;
            _enums.Add(key, enumMetadata);
        }

        return enumMetadata?.GetMemberNames(valueBits) ?? [];
    }

    // Finds a type declared in the assembly, or in an assembly it references
    private (MetadataModule Module, TypeDefinitionHandle Handle)? FindTypeDefinition(RawType.Named type)
    {
        if (TryGetTypeDefinition(type, out var typeDefinitionHandle))
            return (_assemblyResolver.MainModule, typeDefinitionHandle);

        // The name of a type serialized in an attribute has no assembly when the type is declared in the assembly, or in the core library
        var assemblyName = type.AssemblyName ?? _coreLibraryName;
        return assemblyName is null ? null : _assemblyResolver.FindType(assemblyName, type.FullName);
    }

    // A constant of an enum type, or of a nullable enum type, is stored as its underlying value.
    // A non-primitive value type cannot have any other integral constant, so the type does not need to be resolved to know it is an enum.
    private ImmutableArray<string> GetEnumConstantMemberNames(RawType type, object? value)
    {
        if (value is null)
            return [];

        if (type is RawType.GenericInstance { TypeArguments: [var underlyingType] } nullable && nullable.Definition.IsSystemType("Nullable`1"))
        {
            type = underlyingType;
        }

        return GetTypeDefinition(type) is { IsValueType: true, IsPrimitive: false } definition && EnumMetadata.TryGetValueBits(value, out _)
            ? GetEnumMemberNames(definition, value)
            : [];
    }

    // Returns null when the enum cannot be found
    private PrimitiveTypeCode? GetUnderlyingEnumType(RawType type)
    {
        if (GetTypeDefinition(type) is not { } definition || FindTypeDefinition(definition) is not { } result)
            return null;

        var reader = result.Module.Reader;
        return EnumMetadata.TryGetUnderlyingType(reader, reader.GetTypeDefinition(result.Handle), out var typeCode) ? typeCode : null;
    }

    private NullableMetadataInfo GetNullableMetadataInfo(
        TypeDefinitionHandle declaringTypeHandle,
        CustomAttributeHandleCollection? targetAttributes,
        MethodDefinitionHandle methodHandle = default,
        CustomAttributeHandleCollection? secondaryTargetAttributes = null)
    {
        if (!TryGetNullableFlags(targetAttributes, out var nullableFlags) && secondaryTargetAttributes is not null)
        {
            _ = TryGetNullableFlags(secondaryTargetAttributes.Value, out nullableFlags);
        }

        // The closest NullableContextAttribute applies, even when its value is 0 (oblivious)
        if (!TryGetNullableContextFlag(targetAttributes, out var nullableContextFlag) &&
            !(secondaryTargetAttributes is not null && TryGetNullableContextFlag(secondaryTargetAttributes.Value, out nullableContextFlag)) &&
            !(!methodHandle.IsNil && TryGetNullableContextFlag(_metadataReader.GetMethodDefinition(methodHandle).GetCustomAttributes(), out nullableContextFlag)))
        {
            nullableContextFlag = GetTypeNullableContextFlag(declaringTypeHandle);
        }

        return new NullableMetadataInfo(nullableFlags, nullableContextFlag);
    }

    // Returns the NullableContextAttribute value that applies to the members of a type: the one of the type, of its
    // closest declaring type, or of the assembly. It is the same for every member, so it is computed once per type.
    private byte GetTypeNullableContextFlag(TypeDefinitionHandle typeHandle)
    {
        var rowNumber = MetadataTokens.GetRowNumber(typeHandle);
        if ((uint)rowNumber >= (uint)_typeNullableContextFlags.Length)
            return ComputeTypeNullableContextFlag(typeHandle);

        var value = _typeNullableContextFlags[rowNumber];
        if (value < 0)
        {
            value = ComputeTypeNullableContextFlag(typeHandle);
            _typeNullableContextFlags[rowNumber] = value;
        }

        return (byte)value;
    }

    private byte ComputeTypeNullableContextFlag(TypeDefinitionHandle typeHandle)
    {
        var currentTypeHandle = typeHandle;
        while (!currentTypeHandle.IsNil)
        {
            var type = _metadataReader.GetTypeDefinition(currentTypeHandle);
            if (TryGetNullableContextFlag(type.GetCustomAttributes(), out var nullableContextFlag))
                return nullableContextFlag;

            currentTypeHandle = type.GetDeclaringType();
        }

        if (_metadataReader.IsAssembly)
        {
            _ = TryGetNullableContextFlag(_metadataReader.GetAssemblyDefinition().GetCustomAttributes(), out var nullableContextFlag);
            return nullableContextFlag;
        }

        return 0;
    }

    private bool TryGetNullableFlags(CustomAttributeHandleCollection? attributes, out ImmutableArray<byte> nullableFlags)
    {
        if (attributes is not null)
        {
            foreach (var attributeHandle in attributes.Value)
            {
                var attribute = _metadataReader.GetCustomAttribute(attributeHandle);
                if (!string.Equals(GetAttributeTypeFullName(attribute), NullableAttributeFullName, StringComparison.Ordinal))
                    continue;

                if (TryDecodeNullableAttributeFlags(attribute, out nullableFlags))
                    return true;
            }
        }

        nullableFlags = default;
        return false;
    }

    private bool TryGetNullableContextFlag(CustomAttributeHandleCollection? attributes, out byte nullableContextFlag)
    {
        if (attributes is not null)
        {
            foreach (var attributeHandle in attributes.Value)
            {
                var attribute = _metadataReader.GetCustomAttribute(attributeHandle);
                if (!string.Equals(GetAttributeTypeFullName(attribute), NullableContextAttributeFullName, StringComparison.Ordinal))
                    continue;

                var value = _metadataReader.GetBlobBytes(attribute.Value);
                if (value.Length < 5 || value[0] != 1 || value[1] != 0)
                    continue;

                nullableContextFlag = value[2];
                return true;
            }
        }

        nullableContextFlag = 0;
        return false;
    }

    private bool TryDecodeNullableAttributeFlags(CustomAttribute attribute, out ImmutableArray<byte> nullableFlags)
    {
        return TryDecodeNullableAttributeFlags(_metadataReader.GetBlobBytes(attribute.Value), out nullableFlags);
    }

    internal static bool TryDecodeNullableAttributeFlags(byte[] value, out ImmutableArray<byte> nullableFlags)
    {
        if (value.Length < 5 || value[0] != 1 || value[1] != 0)
        {
            nullableFlags = default;
            return false;
        }

        var payload = value.AsSpan(2);
        if (payload.Length == 3)
        {
            nullableFlags = [payload[0]];
            return true;
        }

        if (payload.Length < 7)
        {
            nullableFlags = default;
            return false;
        }

        var count = BinaryPrimitives.ReadInt32LittleEndian(payload);
        if (count <= 0 || payload.Length < 4 + count + 2)
        {
            nullableFlags = default;
            return false;
        }

        nullableFlags = [.. payload.Slice(4, count)];
        return true;
    }

    // Returns the flags of the DynamicAttribute. Without flags, the type itself is dynamic.
    private ImmutableArray<bool> GetDynamicFlags(CustomAttributeHandleCollection? attributes, int dynamicIndex = 0)
    {
        if (attributes is null)
            return default;

        foreach (var attributeHandle in attributes.Value)
        {
            var attribute = _metadataReader.GetCustomAttribute(attributeHandle);
            if (!string.Equals(GetAttributeTypeFullName(attribute), DynamicAttributeFullName, StringComparison.Ordinal))
                continue;

            if (!_customAttributeDecoder.TryDecode(attribute, out var value))
                return default;

            if (value.FixedArguments is [{ Value: ImmutableArray<CustomAttributeTypedArgument<RawType>> flags }])
                return [.. flags.Select(static flag => flag.Value is true)];

            return [.. Enumerable.Repeat(false, dynamicIndex), true];
        }

        return default;
    }

    // The value of a decimal constant is stored in a DecimalConstantAttribute, as metadata has no decimal constants
    private bool TryGetDecimalConstant(CustomAttributeHandleCollection? attributes, out decimal value)
    {
        value = default;
        if (attributes is null)
            return false;

        foreach (var attributeHandle in attributes.Value)
        {
            var attribute = _metadataReader.GetCustomAttribute(attributeHandle);
            if (!string.Equals(GetAttributeTypeFullName(attribute), DecimalConstantAttributeFullName, StringComparison.Ordinal))
                continue;

            if (!_customAttributeDecoder.TryDecode(attribute, out var attributeValue))
                return false;

            var arguments = attributeValue.FixedArguments;
            if (arguments.Length != 5 || arguments[0].Value is not byte scale || arguments[1].Value is not byte sign || arguments.Skip(2).Any(static argument => argument.Value is not (int or uint)))
                return false;

            try
            {
                var high = unchecked((int)Convert.ToInt64(arguments[2].Value, CultureInfo.InvariantCulture));
                var middle = unchecked((int)Convert.ToInt64(arguments[3].Value, CultureInfo.InvariantCulture));
                var low = unchecked((int)Convert.ToInt64(arguments[4].Value, CultureInfo.InvariantCulture));
                value = new decimal(low, middle, high, sign != 0, scale);
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
        }

        return false;
    }

    private ImmutableArray<string?> GetTupleElementNames(CustomAttributeHandleCollection? attributes)
    {
        if (attributes is null)
            return default;

        foreach (var attributeHandle in attributes.Value)
        {
            var attribute = _metadataReader.GetCustomAttribute(attributeHandle);
            if (!string.Equals(GetAttributeTypeFullName(attribute), TupleElementNamesAttributeFullName, StringComparison.Ordinal))
                continue;

            return DecodeTupleElementNames(_metadataReader.GetBlobReader(attribute.Value));
        }

        return default;
    }

    internal static ImmutableArray<string?> DecodeTupleElementNames(BlobReader blobReader)
    {
        if (blobReader.ReadUInt16() != 1)
            return default;

        // Each name needs at least one byte
        var count = blobReader.ReadInt32();
        if (count < 0 || count > blobReader.RemainingBytes)
            throw new BadImageFormatException("The number of names of a TupleElementNamesAttribute is invalid.");

        var builder = ImmutableArray.CreateBuilder<string?>(count);
        for (var i = 0; i < count; i++)
        {
            builder.Add(blobReader.ReadSerializedString());
        }

        return builder.MoveToImmutable();
    }

    private object? DecodeConstantValue(Constant constant)
    {
        // The strings are read as is, as they can contain unpaired surrogates
        var blobReader = _metadataReader.GetBlobReader(constant.Value);
        return constant.TypeCode switch
        {
            ConstantTypeCode.NullReference => null,
            ConstantTypeCode.Boolean => blobReader.ReadByte() != 0,
            ConstantTypeCode.Char => blobReader.ReadChar(),
            ConstantTypeCode.SByte => blobReader.ReadSByte(),
            ConstantTypeCode.Byte => blobReader.ReadByte(),
            ConstantTypeCode.Int16 => blobReader.ReadInt16(),
            ConstantTypeCode.UInt16 => blobReader.ReadUInt16(),
            ConstantTypeCode.Int32 => blobReader.ReadInt32(),
            ConstantTypeCode.UInt32 => blobReader.ReadUInt32(),
            ConstantTypeCode.Int64 => blobReader.ReadInt64(),
            ConstantTypeCode.UInt64 => blobReader.ReadUInt64(),
            ConstantTypeCode.Single => blobReader.ReadSingle(),
            ConstantTypeCode.Double => blobReader.ReadDouble(),
            ConstantTypeCode.String => blobReader.ReadUTF16(blobReader.RemainingBytes & ~1),
            _ => null,
        };
    }
}
