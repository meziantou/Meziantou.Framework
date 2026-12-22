using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace Meziantou.Framework.PublicApiGenerator;

/// <summary>
/// Decodes the arguments of the custom attributes. An enum is stored as its underlying value without the type of this value, so the arguments that follow
/// the value of an enum that cannot be found cannot be located. In this case, the sizes that do not match the content of the attribute are eliminated.
/// </summary>
internal sealed class CustomAttributeDecoder(MetadataReader reader, RawTypeProvider typeProvider, SignatureValidator signatureValidator, Func<RawType, PrimitiveTypeCode?> getUnderlyingEnumType)
{
    private const ushort Prolog = 1;
    private const int MaxDepth = 64;
    private const int MaxUnknownEnumCount = 3;

    // The unsigned types are not listed, as the sign cannot be found
    private static readonly ImmutableArray<PrimitiveTypeCode> UnknownEnumUnderlyingTypes = [PrimitiveTypeCode.Int32, PrimitiveTypeCode.Byte, PrimitiveTypeCode.Int16, PrimitiveTypeCode.Int64];

    /// <summary>Decodes the arguments of an attribute.</summary>
    /// <returns><see langword="false"/> when the attribute is not valid, or when the underlying type of an enum is unknown and cannot be deduced.</returns>
    public bool TryDecode(CustomAttribute attribute, out CustomAttributeValue<RawType> value)
    {
        value = default;
        if (attribute.Value.IsNil)
            return false;

        ImmutableArray<RawType> parameterTypes;
        try
        {
            parameterTypes = GetConstructorParameterTypes(attribute.Constructor);
        }
        catch (BadImageFormatException)
        {
            return false;
        }

        var results = new List<(CustomAttributeValue<RawType> Value, bool HasUnknownSign)>(capacity: 1);
        var context = new DecodingContext();
        if (!TryDecode(attribute.Value, parameterTypes, context, results) || results.Count != 1 || results[0].HasUnknownSign)
            return false;

        value = results[0].Value;
        return true;
    }

    // Returns false when there are too many possible values
    private bool TryDecode(BlobHandle handle, ImmutableArray<RawType> parameterTypes, DecodingContext context, List<(CustomAttributeValue<RawType> Value, bool HasUnknownSign)> results)
    {
        context.UnknownEnum = null;
        context.HasUnknownSign = false;
        try
        {
            var blobReader = reader.GetBlobReader(handle);
            var result = Decode(ref blobReader, parameterTypes, context);

            // Without unknown types, the content after the arguments is ignored, as the runtime does
            if (context.UnderlyingTypes.Count == 0 || blobReader.RemainingBytes == 0)
            {
                results.Add((result, context.HasUnknownSign));
            }

            return true;
        }
        catch (BadImageFormatException)
        {
        }

        if (context.UnknownEnum is not { } unknownEnum)
            return true;

        if (context.UnderlyingTypes.Count == MaxUnknownEnumCount)
            return false;

        foreach (var underlyingType in UnknownEnumUnderlyingTypes)
        {
            context.UnderlyingTypes.Add(unknownEnum, underlyingType);
            var isDecoded = TryDecode(handle, parameterTypes, context, results);
            context.UnderlyingTypes.Remove(unknownEnum);
            if (!isDecoded || results.Count > 1)
                return false;
        }

        return true;
    }

    private ImmutableArray<RawType> GetConstructorParameterTypes(EntityHandle constructor)
    {
        switch (constructor.Kind)
        {
            case HandleKind.MethodDefinition:
                {
                    var method = reader.GetMethodDefinition((MethodDefinitionHandle)constructor);
                    signatureValidator.ValidateMember(method.Signature);
                    return method.DecodeSignature(typeProvider, default).ParameterTypes;
                }

            case HandleKind.MemberReference:
                {
                    var member = reader.GetMemberReference((MemberReferenceHandle)constructor);
                    signatureValidator.ValidateMember(member.Signature);
                    if (member.GetKind() != MemberReferenceKind.Method)
                        break;

                    var parameterTypes = member.DecodeMethodSignature(typeProvider, default).ParameterTypes;
                    if (member.Parent.Kind != HandleKind.TypeSpecification)
                        return parameterTypes;

                    // The parameters of the constructor of a generic attribute can be of the type of a type argument
                    signatureValidator.ValidateTypeSpecification((TypeSpecificationHandle)member.Parent);
                    var attributeType = typeProvider.GetTypeFromSpecification(reader, default, (TypeSpecificationHandle)member.Parent, rawTypeKind: 0);
                    return attributeType is RawType.GenericInstance { TypeArguments: var typeArguments }
                        ? [.. parameterTypes.Select(type => Substitute(type, typeArguments))]
                        : parameterTypes;
                }
        }

        throw CreateException();
    }

    private static RawType Substitute(RawType type, ImmutableArray<RawType> typeArguments)
    {
        return type switch
        {
            RawType.TypeParameter { IsMethodTypeParameter: false } typeParameter when typeParameter.Index >= 0 && typeParameter.Index < typeArguments.Length => typeArguments[typeParameter.Index],
            RawType.Array array => array with { ElementType = Substitute(array.ElementType, typeArguments) },
            _ => type,
        };
    }

    private CustomAttributeValue<RawType> Decode(ref BlobReader blobReader, ImmutableArray<RawType> parameterTypes, DecodingContext context)
    {
        if (blobReader.ReadUInt16() != Prolog)
            throw CreateException();

        var fixedArguments = ImmutableArray.CreateBuilder<CustomAttributeTypedArgument<RawType>>(parameterTypes.Length);
        foreach (var parameterType in parameterTypes)
        {
            fixedArguments.Add(ReadArgument(ref blobReader, parameterType, context, depth: 0));
        }

        var namedArgumentCount = blobReader.ReadUInt16();
        var namedArguments = ImmutableArray.CreateBuilder<CustomAttributeNamedArgument<RawType>>();
        for (var i = 0; i < namedArgumentCount; i++)
        {
            var kind = (CustomAttributeNamedArgumentKind)blobReader.ReadSerializationTypeCode();
            if (kind is not (CustomAttributeNamedArgumentKind.Field or CustomAttributeNamedArgumentKind.Property))
                throw CreateException();

            var type = ReadSerializedType(ref blobReader, isArrayElement: false);
            var name = blobReader.ReadSerializedString();
            var argument = ReadArgument(ref blobReader, type, context, depth: 0);
            namedArguments.Add(new CustomAttributeNamedArgument<RawType>(name, kind, argument.Type, argument.Value));
        }

        return new CustomAttributeValue<RawType>(fixedArguments.MoveToImmutable(), namedArguments.ToImmutable());
    }

    // The value of a parameter of type object is stored with its type, so the type of the result can be different from the type of the parameter
    private CustomAttributeTypedArgument<RawType> ReadArgument(ref BlobReader blobReader, RawType type, DecodingContext context, int depth)
    {
        if (depth > MaxDepth)
            throw CreateException();

        switch (type)
        {
            case RawType.Array { IsSZArray: true } array:
                {
                    var count = blobReader.ReadInt32();
                    if (count == -1)
                        return new(type, value: null);

                    // Each element needs at least one byte
                    if (count < 0 || count > blobReader.RemainingBytes)
                        throw CreateException();

                    var elements = ImmutableArray.CreateBuilder<CustomAttributeTypedArgument<RawType>>(count);
                    for (var i = 0; i < count; i++)
                    {
                        elements.Add(ReadArgument(ref blobReader, array.ElementType, context, depth + 1));
                    }

                    return new(type, elements.MoveToImmutable());
                }

            case RawType.Named named when named.IsSystemType("String"):
                return new(type, blobReader.ReadSerializedString());

            case RawType.Named named when named.IsSystemType("Object"):
                return ReadArgument(ref blobReader, ReadSerializedType(ref blobReader, isArrayElement: false), context, depth + 1);

            case RawType.Named named when named.IsSystemType("Type"):
                return new(type, blobReader.ReadSerializedString() is { } typeName ? RawTypeProvider.GetTypeFromSerializedName(typeName) : null);

            case RawType.Named { IsPrimitive: true } primitive when Enum.TryParse<PrimitiveTypeCode>(primitive.MetadataName, ignoreCase: false, out var typeCode):
                return new(type, ReadPrimitive(ref blobReader, typeCode));

            case RawType.Named or RawType.GenericInstance:
                return new(type, ReadEnum(ref blobReader, type, context));

            default:
                throw CreateException();
        }
    }

    private object ReadEnum(ref BlobReader blobReader, RawType type, DecodingContext context)
    {
        if (getUnderlyingEnumType(type) is { } knownType)
            return ReadPrimitive(ref blobReader, knownType);

        var name = (type as RawType.GenericInstance)?.Definition.FullName ?? ((RawType.Named)type).FullName;
        if (!context.UnderlyingTypes.TryGetValue(name, out var underlyingType))
        {
            context.UnknownEnum = name;
            throw CreateException();
        }

        var value = ReadPrimitive(ref blobReader, underlyingType);
        context.HasUnknownSign |= value is byte and > (byte)sbyte.MaxValue or short and < 0 or int and < 0 or long and < 0;
        return value;
    }

    private static object ReadPrimitive(ref BlobReader blobReader, PrimitiveTypeCode typeCode)
    {
        return typeCode switch
        {
            PrimitiveTypeCode.Boolean => blobReader.ReadByte() != 0,
            PrimitiveTypeCode.Char => blobReader.ReadChar(),
            PrimitiveTypeCode.SByte => blobReader.ReadSByte(),
            PrimitiveTypeCode.Byte => blobReader.ReadByte(),
            PrimitiveTypeCode.Int16 => blobReader.ReadInt16(),
            PrimitiveTypeCode.UInt16 => blobReader.ReadUInt16(),
            PrimitiveTypeCode.Int32 => blobReader.ReadInt32(),
            PrimitiveTypeCode.UInt32 => blobReader.ReadUInt32(),
            PrimitiveTypeCode.Int64 => blobReader.ReadInt64(),
            PrimitiveTypeCode.UInt64 => blobReader.ReadUInt64(),
            PrimitiveTypeCode.Single => blobReader.ReadSingle(),
            PrimitiveTypeCode.Double => blobReader.ReadDouble(),
            _ => throw CreateException(),
        };
    }

    private RawType ReadSerializedType(ref BlobReader blobReader, bool isArrayElement)
    {
        var typeCode = blobReader.ReadSerializationTypeCode();
        switch (typeCode)
        {
            case SerializationTypeCode.Boolean:
            case SerializationTypeCode.Char:
            case SerializationTypeCode.SByte:
            case SerializationTypeCode.Byte:
            case SerializationTypeCode.Int16:
            case SerializationTypeCode.UInt16:
            case SerializationTypeCode.Int32:
            case SerializationTypeCode.UInt32:
            case SerializationTypeCode.Int64:
            case SerializationTypeCode.UInt64:
            case SerializationTypeCode.Single:
            case SerializationTypeCode.Double:
            case SerializationTypeCode.String:
                return typeProvider.GetPrimitiveType((PrimitiveTypeCode)typeCode);

            case SerializationTypeCode.TaggedObject:
                return typeProvider.GetPrimitiveType(PrimitiveTypeCode.Object);

            case SerializationTypeCode.Type:
                return typeProvider.GetSystemType();

            case SerializationTypeCode.SZArray when !isArrayElement:
                return typeProvider.GetSZArrayType(ReadSerializedType(ref blobReader, isArrayElement: true));

            case SerializationTypeCode.Enum when blobReader.ReadSerializedString() is { Length: > 0 } typeName:
                return RawTypeProvider.GetTypeFromSerializedName(typeName);

            default:
                throw CreateException();
        }
    }

    private static BadImageFormatException CreateException() => new("The metadata contains an invalid custom attribute.");

    private sealed class DecodingContext
    {
        // The underlying types to use for the enums that cannot be found
        public Dictionary<string, PrimitiveTypeCode> UnderlyingTypes { get; } = new(StringComparer.Ordinal);

        // The enum that stopped the decoding
        public string? UnknownEnum { get; set; }

        // The value of an unknown enum is different when its underlying type is signed or not
        public bool HasUnknownSign { get; set; }
    }
}
