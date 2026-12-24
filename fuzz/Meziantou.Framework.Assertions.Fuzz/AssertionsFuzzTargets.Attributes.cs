#pragma warning disable MA0012 // The provider of the metadata reader reports invalid metadata with BadImageFormatException
using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using Meziantou.Framework.Assertions.Architecture;
using Meziantou.Framework.Fuzzing;
using TypeReference = Meziantou.Framework.Assertions.Architecture.TypeReference;

namespace Meziantou.Framework.Assertions.Fuzz;

/// <summary>
/// <c>assertions-attributes</c>: the architecture model reads the arguments of an attribute whose value is the input. It
/// never throws, whatever the value is, and it gives the arguments <see cref="CustomAttribute.DecodeValue"/> reads when this
/// method can read them.
/// </summary>
/// <remarks>
/// The input starts with the number of parameters of the constructor, followed by a byte for the type of each parameter
/// (<see cref="AttributeParameterTypes"/>, bit 7: an array). The rest is the value of the attribute.
/// </remarks>
public static partial class AssertionsFuzzTargets
{
    private const int MaxAttributeParameters = 8;
    private const byte ArrayParameter = 0x80;
    private const string AttributeEnumName = "App.Mode";
    private const string MissingEnumName = "Missing.Mode";

    private static readonly string[] AttributeParameterTypes =
    [
        nameof(Boolean), nameof(Char), nameof(SByte), nameof(Byte), nameof(Int16), nameof(UInt16), nameof(Int32), nameof(UInt32), nameof(Int64), nameof(UInt64),
        nameof(Single), nameof(Double), nameof(String), nameof(Object), nameof(Type), AttributeEnumName, MissingEnumName,
    ];

    // The prolog, the kinds of the named arguments, the types of the values, the null text and the null array, and the names of the types
    private static readonly byte[][] AttributeTokens =
    FuzzDictionary.Binary([
        Token(1, 0), Token(1, 0, 0, 0), Token(0x53), Token(0x54), Token(0x50), Token(0x51), Token(0x55), Token(0x1D), Token(0x0E), Token(0x08), Token(0xFF), Token(0xFF, 0xFF, 0xFF, 0xFF),
        "\x08App.Mode", "\x0CMissing.Mode", "\x0ASystem.Uri", "\x0DMissing.Other",
    ]);

    [FuzzTarget("assertions-attributes", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetAttributeSeeds))]
    [FuzzDictionary(nameof(AttributeTokens))]
    internal static void Attributes(ReadOnlySpan<byte> data)
    {
        var parameters = new byte[FuzzReader.ReadByte(ref data) % (MaxAttributeParameters + 1)];
        for (var i = 0; i < parameters.Length; i++)
        {
            parameters[i] = FuzzReader.ReadByte(ref data);
        }

        var image = CreateAssemblyWithAttribute(parameters, data);
        var type = ArchitectureModel.FromBytes(image).FindType("App.Sample") ?? throw new FuzzAssertionException("The type is not found");
        var attribute = type.Attributes.Single();
        var constructorArguments = attribute.ConstructorArguments;

        // The arguments that are types are dependencies of the type
        _ = type.Dependencies;

        FuzzAssert.True(constructorArguments.Count == 0 || constructorArguments.Count == parameters.Length, $"The attribute has {constructorArguments.Count} arguments instead of {parameters.Length}");

        // DecodeValue allocates an array of the length the value gives, even when it is not in the value. The arrays are short when the model can read them.
        var isRead = constructorArguments.Count > 0 || attribute.NamedArguments.Count > 0;
        var mayContainArray = parameters.Any(parameter => (parameter & ArrayParameter) is not 0) || data.Contains((byte)SerializationTypeCode.SZArray);
        if ((isRead || !mayContainArray) && TryDecodeAttribute(image, out var expected))
        {
            var actual = Describe(constructorArguments) + string.Concat(attribute.NamedArguments.OrderBy(argument => argument.Key, StringComparer.Ordinal).Select(argument => $" {argument.Key}={Describe(argument.Value)}"));
            FuzzAssert.Equal(expected, actual, "The arguments of the attribute");
        }

        static string Describe(object? value) => value switch
        {
            TypeReference => "type",
            IReadOnlyList<object?> items => $"[{string.Join(", ", items.Select(Describe))}]",
            _ => DescribeAttributeScalar(value),
        };
    }

    private static bool TryDecodeAttribute(byte[] image, out string result)
    {
        using var peReader = new PEReader(new MemoryStream(image));
        var reader = peReader.GetMetadataReader();
        try
        {
            var value = reader.CustomAttributes.Select(reader.GetCustomAttribute).Single().DecodeValue(AttributeTypeProvider.Instance);
            var namedArguments = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var argument in value.NamedArguments)
            {
                if (argument.Name is not null)
                {
                    namedArguments[argument.Name] = Describe(argument.Value);
                }
            }

            result = $"[{string.Join(", ", value.FixedArguments.Select(argument => Describe(argument.Value)))}]" + string.Concat(namedArguments.Select(argument => $" {argument.Key}={argument.Value}"));
            return true;
        }
        catch (Exception ex) when (ex is BadImageFormatException or ArgumentException or InvalidOperationException)
        {
            result = "";
            return false;
        }

        static string Describe(object? value) => value switch
        {
            AttributeType => "type",
            IReadOnlyCollection<CustomAttributeTypedArgument<AttributeType>> items => $"[{string.Join(", ", items.Select(item => Describe(item.Value)))}]",
            _ => DescribeAttributeScalar(value),
        };
    }

    // The bits of a floating-point number, as two NaN are not always the same
    private static string DescribeAttributeScalar(object? value) => value switch
    {
        null => "null",
        string text => FuzzAssert.Format(text),
        float number => $"Single {BitConverter.SingleToUInt32Bits(number)}",
        double number => $"Double {BitConverter.DoubleToUInt64Bits(number)}",
        char character => $"Char {(int)character}",
        _ => $"{value.GetType().Name} {Convert.ToString(value, CultureInfo.InvariantCulture)}",
    };

    // [Values(...)] class Sample; with an enum of the assembly, whose size is known, and an enum of an assembly that does not exist
    private static byte[] CreateAssemblyWithAttribute(ReadOnlySpan<byte> parameters, ReadOnlySpan<byte> value)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString("Sample.dll"), metadata.GetOrAddGuid(new Guid(1, 2, 3, [4, 5, 6, 7, 8, 9, 10, 11])), default, default);
        metadata.AddAssembly(metadata.GetOrAddString("Sample"), new Version(1, 0, 0, 0), default, default, default, AssemblyHashAlgorithm.None);
        var core = AddAssemblyReference("System.Runtime");
        var missing = AddAssemblyReference("Missing");
        var objectType = AddTypeReference(core, "System", "Object");
        var enumType = AddTypeReference(core, "System", "Enum");
        var attributeType = AddTypeReference(core, "System", "Attribute");
        var typeType = AddTypeReference(core, "System", "Type");
        var missingEnumType = AddTypeReference(missing, "Missing", "Mode");

        var fieldSignature = new BlobBuilder();
        new BlobEncoder(fieldSignature).FieldSignature().Byte();
        var field = metadata.AddFieldDefinition(FieldAttributes.Public | FieldAttributes.SpecialName | FieldAttributes.RTSpecialName, metadata.GetOrAddString("value__"), metadata.GetOrAddBlob(fieldSignature));

        var firstMethod = MetadataTokens.MethodDefinitionHandle(1);
        var noMethod = MetadataTokens.MethodDefinitionHandle(2);
        var noField = MetadataTokens.FieldDefinitionHandle(2);
        metadata.AddTypeDefinition(default, default, metadata.GetOrAddString("<Module>"), default, field, firstMethod);
        var mode = metadata.AddTypeDefinition(TypeAttributes.Public | TypeAttributes.Sealed, metadata.GetOrAddString("App"), metadata.GetOrAddString("Mode"), enumType, field, firstMethod);
        metadata.AddTypeDefinition(TypeAttributes.Public, metadata.GetOrAddString("App"), metadata.GetOrAddString("ValuesAttribute"), attributeType, noField, firstMethod);
        var sample = metadata.AddTypeDefinition(TypeAttributes.Public, metadata.GetOrAddString("App"), metadata.GetOrAddString("Sample"), objectType, noField, noMethod);

        var signature = new BlobBuilder();
        new BlobEncoder(signature).MethodSignature(isInstanceMethod: true).Parameters(parameters.Length, out var returnType, out var parametersEncoder);
        returnType.Void();
        foreach (var parameter in parameters)
        {
            var type = parametersEncoder.AddParameter().Type();
            if ((parameter & ArrayParameter) is not 0)
            {
                type = type.SZArray();
            }

            switch (AttributeParameterTypes[(parameter & ~ArrayParameter) % AttributeParameterTypes.Length])
            {
                case nameof(Object):
                    type.Object();
                    break;

                case nameof(Type):
                    type.Type(typeType, isValueType: false);
                    break;

                case AttributeEnumName:
                    type.Type(mode, isValueType: true);
                    break;

                case MissingEnumName:
                    type.Type(missingEnumType, isValueType: true);
                    break;

                case var name:
                    type.PrimitiveType(Enum.Parse<PrimitiveTypeCode>(name));
                    break;
            }
        }

        var constructor = metadata.AddMethodDefinition(MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, MethodImplAttributes.Runtime, metadata.GetOrAddString(".ctor"), metadata.GetOrAddBlob(signature), bodyOffset: -1, MetadataTokens.ParameterHandle(1));
        metadata.AddCustomAttribute(sample, constructor, metadata.GetOrAddBlob(value.ToArray()));

        var image = new BlobBuilder();
        new ManagedPEBuilder(PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata), ilStream: new BlobBuilder()).Serialize(image);
        return image.ToArray();

        AssemblyReferenceHandle AddAssemblyReference(string name) => metadata.AddAssemblyReference(metadata.GetOrAddString(name), new Version(1, 0, 0, 0), default, default, default, default);
        TypeReferenceHandle AddTypeReference(AssemblyReferenceHandle assembly, string @namespace, string name) => metadata.AddTypeReference(assembly, metadata.GetOrAddString(@namespace), metadata.GetOrAddString(name));
    }

    /// <summary>The attributes of the unit tests (ModelTests): every type of argument, arrays, boxed values, named arguments and an enum of a missing assembly.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetAttributeSeeds()
    {
        const byte Named = 0x54;
        byte[] none = [0, 0];
        byte[] uri = Text("System.Uri");

        yield return Seed("no-argument", [], none);
        yield return Seed("primitives", ["Boolean", "Char", "SByte", "Byte", "Int16", "UInt16", "Int32"], [1, (byte)'b', 0, 0xFF, 2, 0xFD, 0xFF, 4, 0, 0xFB, 0xFF, 0xFF, 0xFF, .. none]);
        yield return Seed("large-primitives", ["UInt32", "Int64", "UInt64", "Single", "Double"], [6, 0, 0, 0, .. BitConverter.GetBytes(-7L), .. BitConverter.GetBytes(8L), .. BitConverter.GetBytes(9.5f), .. BitConverter.GetBytes(10.5), .. none]);
        yield return Seed("texts", ["String", "String", "String"], [.. Text("text"), 0, 0xFF, .. none]);
        yield return Seed("types", ["Type", "Type"], [.. uri, 0xFF, .. none]);
        yield return Seed("generic-type", ["Type"], [.. Text("System.Collections.Generic.List`1[[System.Int32, System.Runtime]], System.Runtime"), .. none]);
        yield return Seed("boxed", ["Object", "Object", "Object", "Object"], [0x0E, .. Text("a"), 0x08, 1, 0, 0, 0, 0x50, .. uri, 0x55, .. Text(AttributeEnumName), 2, .. none]);
        yield return Seed("boxed-array", ["Object"], [0x1D, 0x51, 2, 0, 0, 0, 0x0E, .. Text("a"), 0x0A, 1, 0, 0, 0, 0, 0, 0, 0, .. none]);
        yield return Seed("arrays", ["Int32[]", "Type[]", "Object[]"], [1, 0, 0, 0, 5, 0, 0, 0, 2, 0, 0, 0, .. uri, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, .. none]);
        yield return Seed("enum", [AttributeEnumName, AttributeEnumName + "[]"], [1, 2, 0, 0, 0, 1, 2, .. none]);
        yield return Seed("named", ["Int32"], [1, 0, 0, 0, 3, 0, Named, 0x0E, .. Text("Name"), .. Text("n"), 0x53, 0x1D, 0x08, .. Text("Items"), 1, 0, 0, 0, 1, 0, 0, 0, Named, 0x55, .. Text(AttributeEnumName), .. Text("Mode"), 1]);
        yield return Seed("truncated-array", ["Int32[]"], [0xFF, 0xFF, 0xFF, 0x7F, .. none]);

        // The size of the enum is the one that uses all the bytes of the value
        yield return Seed("missing-enum-byte", [MissingEnumName, "Type"], [1, .. uri, .. none]);
        yield return Seed("missing-enum-int16", [MissingEnumName, "Type"], [1, 0, .. uri, .. none]);
        yield return Seed("missing-enum-int32", [MissingEnumName, "Type"], [1, 0, 0, 0, .. uri, .. none]);
        yield return Seed("missing-enum-int64", [MissingEnumName, "Type"], [1, 0, 0, 0, 0, 0, 0, 0, .. uri, .. none]);
        yield return Seed("missing-enums-ambiguous", [MissingEnumName, "Object", "Type"], [1, 0, 0, 0, 0x55, .. Text("Missing.Other"), 1, .. uri, .. none]);

        static byte[] Text(string value) => [(byte)value.Length, .. Encoding.UTF8.GetBytes(value)];

        static (string Name, byte[] Data) Seed(string name, string[] parameters, byte[] arguments)
        {
            var types = parameters.Select(parameter => parameter.EndsWith("[]", StringComparison.Ordinal)
                ? (byte)(Array.IndexOf(AttributeParameterTypes, parameter[..^2]) | ArrayParameter)
                : (byte)Array.IndexOf(AttributeParameterTypes, parameter));
            return ($"attribute-{name}", [(byte)parameters.Length, .. types, 1, 0, .. arguments]);
        }
    }

    private sealed record AttributeType(string Name);

    // Only knows the enum of the assembly, by its exact name. The other enums make the decoding fail.
    private sealed class AttributeTypeProvider : ICustomAttributeTypeProvider<AttributeType>
    {
        public static AttributeTypeProvider Instance { get; } = new();

        public AttributeType GetPrimitiveType(PrimitiveTypeCode typeCode) => new(typeCode.ToString());

        public AttributeType GetSystemType() => new("System.Type");

        public bool IsSystemType(AttributeType type) => type.Name is "System.Type";

        public AttributeType GetSZArrayType(AttributeType elementType) => new(elementType.Name + "[]");

        public AttributeType GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            var definition = reader.GetTypeDefinition(handle);
            return new(reader.GetString(definition.Namespace) + "." + reader.GetString(definition.Name));
        }

        public AttributeType GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            var reference = reader.GetTypeReference(handle);
            return new(reader.GetString(reference.Namespace) + "." + reader.GetString(reference.Name));
        }

        public AttributeType GetTypeFromSerializedName(string name)
        {
            // The model does not read an invalid name
            return TypeName.TryParse(name, out _, new TypeNameParseOptions { MaxNodes = 1024 }) ? new(name) : throw new BadImageFormatException($"The type name '{name}' is not valid.");
        }

        public PrimitiveTypeCode GetUnderlyingEnumType(AttributeType type)
        {
            return type.Name is AttributeEnumName ? PrimitiveTypeCode.Byte : throw new BadImageFormatException($"The enum '{type.Name}' is not known.");
        }
    }
}
