#pragma warning disable MA0012 // Invalid metadata is reported with BadImageFormatException, like System.Reflection.Metadata does
using System.Globalization;
using System.Reflection.Metadata;

namespace Meziantou.Framework.Assertions.Architecture.Reading;

// Decodes the arguments of an attribute (ECMA-335, II.23.3). The value of an enum has the size of its underlying type, which is only written in the assembly that
// defines the enum. When this assembly is not found, the enum is assumed to be an int, then the other sizes are tried: the size is right when the arguments
// use all the bytes of the value.
internal sealed class CustomAttributeDecoder
{
    private const int MaxDepth = 32;

    // The enums of an attribute whose size is searched
    private const int MaxUnknownEnums = 3;

    private static readonly PrimitiveTypeCode[] UnknownEnumTypes = [PrimitiveTypeCode.Int32, PrimitiveTypeCode.Byte, PrimitiveTypeCode.Int16, PrimitiveTypeCode.Int64];

    private readonly TypeReferenceProvider _provider;
    private readonly IReadOnlyList<TypeReference> _parameterTypes;
    private readonly IReadOnlyList<TypeReference> _genericArguments;
    private readonly List<string> _unknownEnums = [];
    private readonly int _attempt;
    private BlobReader _blob;

    private CustomAttributeDecoder(TypeReferenceProvider provider, IReadOnlyList<TypeReference> parameterTypes, IReadOnlyList<TypeReference> genericArguments, BlobReader blob, int attempt)
    {
        _provider = provider;
        _parameterTypes = parameterTypes;
        _genericArguments = genericArguments;
        _blob = blob;
        _attempt = attempt;
    }

    public static Arguments Decode(TypeReferenceProvider provider, MetadataReader reader, CustomAttribute attribute)
    {
        IReadOnlyList<TypeReference> parameterTypes;
        IReadOnlyList<TypeReference> genericArguments = [];
        switch (attribute.Constructor.Kind)
        {
            case HandleKind.MethodDefinition:
                parameterTypes = reader.GetMethodDefinition((MethodDefinitionHandle)attribute.Constructor).DecodeSignature(provider, GenericContext.Empty).ParameterTypes;
                break;

            case HandleKind.MemberReference:
                var constructor = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
                parameterTypes = constructor.DecodeMethodSignature(provider, GenericContext.Empty).ParameterTypes;
                if (constructor.Parent.Kind == HandleKind.TypeSpecification)
                {
                    genericArguments = provider.GetTypeFromSpecification(reader, GenericContext.Empty, (TypeSpecificationHandle)constructor.Parent, rawTypeKind: 0).GenericArguments;
                }

                break;

            default:
                throw new BadImageFormatException("The constructor of the attribute is not a method.");
        }

        var blob = reader.GetBlobReader(attribute.Value);
        var result = TryDecode(attempt: 0, out var hasUnknownEnum);
        if (result is not null)
            return result;

        if (!hasUnknownEnum)
            throw new BadImageFormatException("The value of the attribute is not valid.");

        // Several sizes can match when the attribute uses several enums: the values are not known
        for (var attempt = 1; attempt < Pow(UnknownEnumTypes.Length, MaxUnknownEnums); attempt++)
        {
            if (TryDecode(attempt, out _) is { } candidate)
            {
                if (result is not null)
                    throw new BadImageFormatException("The size of the enums of the attribute is ambiguous.");

                result = candidate;
            }
        }

        return result ?? throw new BadImageFormatException("The size of the enums of the attribute is unknown.");

        Arguments? TryDecode(int attempt, out bool hasUnknownEnum)
        {
            var decoder = new CustomAttributeDecoder(provider, parameterTypes, genericArguments, blob, attempt);
            try
            {
                var arguments = decoder.ReadArguments();

                // An attempt that chooses the type of more enums than the attribute has is the same as a previous one
                return decoder._unknownEnums.Count == 0 || (decoder._blob.RemainingBytes == 0 && attempt < Pow(UnknownEnumTypes.Length, Math.Min(decoder._unknownEnums.Count, MaxUnknownEnums))) ? arguments : null;
            }
            catch (Exception ex) when (ex is BadImageFormatException or ArgumentException or InvalidOperationException)
            {
                return null;
            }
            finally
            {
                hasUnknownEnum = decoder._unknownEnums.Count > 0;
            }
        }

        static int Pow(int value, int exponent)
        {
            var result = 1;
            for (var i = 0; i < exponent; i++)
            {
                result *= value;
            }

            return result;
        }
    }

    private Arguments ReadArguments()
    {
        if (_blob.ReadUInt16() != 1)
            throw new BadImageFormatException("The prolog of the attribute is not valid.");

        var constructorArguments = new List<object?>(_parameterTypes.Count);
        foreach (var type in _parameterTypes)
        {
            constructorArguments.Add(ReadValue(type, depth: 0));
        }

        var namedArguments = new Dictionary<string, object?>(StringComparer.Ordinal);
        var namedArgumentCount = _blob.ReadUInt16();
        for (var i = 0; i < namedArgumentCount; i++)
        {
            if ((CustomAttributeNamedArgumentKind)_blob.ReadSerializationTypeCode() is not (CustomAttributeNamedArgumentKind.Field or CustomAttributeNamedArgumentKind.Property))
                throw new BadImageFormatException("The named argument is not a field or a property.");

            var type = ReadTypeTag(depth: 0);
            var name = _blob.ReadSerializedString();
            var value = ReadValue(type, depth: 0);
            if (name is not null)
            {
                namedArguments[name] = value;
            }
        }

        return new Arguments(constructorArguments, namedArguments);
    }

    // The type of a named argument, or of a value whose declared type is object
    private TypeReference ReadTypeTag(int depth)
    {
        if (depth > MaxDepth)
            throw new BadImageFormatException("The type is too deep.");

        var typeCode = _blob.ReadSerializationTypeCode();
        return typeCode switch
        {
            // The values of the primitive SerializationTypeCode and PrimitiveTypeCode are the same
            >= SerializationTypeCode.Boolean and <= SerializationTypeCode.String => _provider.GetPrimitiveType((PrimitiveTypeCode)typeCode),
            SerializationTypeCode.TaggedObject => _provider.GetPrimitiveType(PrimitiveTypeCode.Object),
            SerializationTypeCode.Type => _provider.GetSystemType(),
            SerializationTypeCode.SZArray => TypeReference.CreateArray(ReadTypeTag(depth + 1), rank: 1),
            SerializationTypeCode.Enum => ReadType() ?? throw new BadImageFormatException("The enum has no name."),
            _ => throw new BadImageFormatException($"The type '{typeCode}' is not valid in an attribute."),
        };
    }

    private object? ReadValue(TypeReference type, int depth)
    {
        if (depth > MaxDepth)
            throw new BadImageFormatException("The value is too deep.");

        switch (type.Kind)
        {
            case TypeReferenceKind.Array when type.ArrayRank == 1:
                return ReadArray(type.ElementType!, depth);

            // The parameter of a generic attribute, named "!0"
            case TypeReferenceKind.GenericParameter when int.TryParse(type.FullName.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index < _genericArguments.Count:
                return ReadValue(_genericArguments[index], depth + 1);

            case TypeReferenceKind.Named:
                return type.FullName switch
                {
                    "System.String" => _blob.ReadSerializedString(),
                    "System.Type" => ReadType(),
                    "System.Object" => ReadValue(ReadTypeTag(depth), depth + 1),
                    "System.Boolean" => ReadPrimitive(PrimitiveTypeCode.Boolean),
                    "System.Char" => ReadPrimitive(PrimitiveTypeCode.Char),
                    "System.SByte" => ReadPrimitive(PrimitiveTypeCode.SByte),
                    "System.Byte" => ReadPrimitive(PrimitiveTypeCode.Byte),
                    "System.Int16" => ReadPrimitive(PrimitiveTypeCode.Int16),
                    "System.UInt16" => ReadPrimitive(PrimitiveTypeCode.UInt16),
                    "System.Int32" => ReadPrimitive(PrimitiveTypeCode.Int32),
                    "System.UInt32" => ReadPrimitive(PrimitiveTypeCode.UInt32),
                    "System.Int64" => ReadPrimitive(PrimitiveTypeCode.Int64),
                    "System.UInt64" => ReadPrimitive(PrimitiveTypeCode.UInt64),
                    "System.Single" => ReadPrimitive(PrimitiveTypeCode.Single),
                    "System.Double" => ReadPrimitive(PrimitiveTypeCode.Double),
                    _ => ReadPrimitive(_provider.GetUnderlyingEnumType(type) ?? GetUnknownEnumType(type)),
                };

            default:
                throw new BadImageFormatException($"The type '{type}' is not valid in an attribute.");
        }
    }

    private List<object?>? ReadArray(TypeReference elementType, int depth)
    {
        var count = _blob.ReadInt32();
        if (count == -1)
            return null;

        // An item uses at least one byte
        if (count < 0 || count > _blob.RemainingBytes)
            throw new BadImageFormatException("The array is truncated.");

        var result = new List<object?>(count);
        for (var i = 0; i < count; i++)
        {
            result.Add(ReadValue(elementType, depth + 1));
        }

        return result;
    }

    private TypeReference? ReadType() => _blob.ReadSerializedString() is { } name ? _provider.GetTypeFromSerializedName(name) : null;

    private object ReadPrimitive(PrimitiveTypeCode typeCode)
    {
        return typeCode switch
        {
            PrimitiveTypeCode.Boolean => _blob.ReadBoolean(),
            PrimitiveTypeCode.Char => _blob.ReadChar(),
            PrimitiveTypeCode.SByte => _blob.ReadSByte(),
            PrimitiveTypeCode.Byte => _blob.ReadByte(),
            PrimitiveTypeCode.Int16 => _blob.ReadInt16(),
            PrimitiveTypeCode.UInt16 => _blob.ReadUInt16(),
            PrimitiveTypeCode.Int32 => _blob.ReadInt32(),
            PrimitiveTypeCode.UInt32 => _blob.ReadUInt32(),
            PrimitiveTypeCode.Int64 => _blob.ReadInt64(),
            PrimitiveTypeCode.UInt64 => _blob.ReadUInt64(),
            PrimitiveTypeCode.Single => _blob.ReadSingle(),
            PrimitiveTypeCode.Double => _blob.ReadDouble(),
            _ => throw new BadImageFormatException($"The type '{typeCode}' is not valid in an attribute."),
        };
    }

    // Each digit of the attempt, in base 4, is the type of an enum
    private PrimitiveTypeCode GetUnknownEnumType(TypeReference type)
    {
        var index = _unknownEnums.IndexOf(type.FullName);
        if (index < 0)
        {
            index = _unknownEnums.Count;
            _unknownEnums.Add(type.FullName);
        }

        if (index >= MaxUnknownEnums)
            return UnknownEnumTypes[0];

        return UnknownEnumTypes[(_attempt >> (index * 2)) % UnknownEnumTypes.Length];
    }

    internal sealed record Arguments(IReadOnlyList<object?> ConstructorArguments, IReadOnlyDictionary<string, object?> NamedArguments);
}
