using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Fuzz;

/// <summary>
/// The reflection-based serializer and the source-generated one agree on the members that depend on their declaration
/// (constructor parameters, <c>init</c> and <c>required</c> members, fields, nullability attributes, type parameters,
/// converters of the type or of the options), whatever the options are: they read the same objects or both report an
/// error, create the same number of objects, and write the same text.
/// </summary>
internal static class YamlGeneratedMembersFuzzTarget
{
    public static readonly string[] Tokens =
    [
        "Constructed", "Field", "Duplicated", "Nullability", "Box", "NotNullBox", "NullWriting", "Items", "Blank", "Extensible", "Numbers", "Booleans", "Converted",
        "Id", "id", "Name", "name", "Mutable", "WithDefault", "A", "a", "B", "b", "renamed", "x", "X", "AllowNull", "DisallowNull", "MaybeNull", "NotNull", "NonNullable", "Nullable", "Value", "Optional",
        "$type", "\" \"", "d", "<<", "null", "~", "true", "false", "0x1F", "1_000", "-1", "\"", "'", ": ", "- ", "{", "}", "[", "]", ", ", "\n", "  ",
    ];

    // Each bit of the first byte of the input sets an option
    private static readonly YamlSerializerOptions[] GeneratedOptions = CreateOptions();
    private static readonly YamlSerializerOptions[] ReflectionOptions = Array.ConvertAll(GeneratedOptions, options => options with { TypeInfoResolver = null });

    private static YamlSerializerOptions[] CreateOptions()
    {
        var result = new YamlSerializerOptions[64];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = GeneratedMembersFuzzContext.Default.Options with
            {
                MaxDepth = 64,
                PropertyNameCaseInsensitive = (i & 1) != 0,
                IncludeFields = (i & 2) != 0,
                ScalarStylePreferences = new() { PreferPlainStyle = (i & 4) == 0 },
                DuplicateKeyHandling = (i & 8) != 0 ? YamlDuplicateKeyHandling.LastWins : YamlDuplicateKeyHandling.Error,
                RespectNullableAnnotations = (i & 16) == 0,
                Schema = (i & 32) != 0 ? YamlSchemaKind.Extended : YamlSchemaKind.Core,
            };
        }

        return result;
    }

    [FuzzTarget("yaml-generated-members")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    public static void Run(byte optionsIndex, string yaml)
    {
        var reflectionOptions = FuzzReader.Pick(ReflectionOptions, optionsIndex);
        var generatedOptions = FuzzReader.Pick(GeneratedOptions, optionsIndex);

        var (reflection, reflectionError, reflectionCount) = Read(yaml, reflectionOptions);
        var (generated, generatedError, generatedCount) = Read(yaml, generatedOptions);
        // The position is not compared: reflection reports a null value once it is read, at the token that follows it
        FuzzAssert.Equal(reflectionError is null, generatedError is null, $"The serializers disagree: {reflectionError?.Message ?? "no error"} / {generatedError?.Message ?? "no error"}");
        if (reflectionError is not null)
        {
            return;
        }

        FuzzAssert.Equal(reflectionCount, generatedCount, "The serializers do not create the same number of objects");

        var written = Write(reflection, reflectionOptions);
        FuzzAssert.Equal(written, Write(generated, reflectionOptions), "The serializers read different values");
        FuzzAssert.Equal(written, Write(reflection, generatedOptions), "The serializers write the same value differently");
    }

    private static (MembersPayload? Value, YamlException? Error, int CreatedCount) Read(string yaml, YamlSerializerOptions options)
    {
        MembersConstructed.CreatedCount = 0;
        try
        {
            var value = YamlSerializer.Deserialize<MembersPayload>(yaml, options);
            return (value, null, MembersConstructed.CreatedCount);
        }
        catch (YamlException ex)
        {
            return (null, ex, 0);
        }
    }

    // A null value that the YAML gives to a non-nullable type parameter, or that a [MaybeNull] member keeps, can be read
    // but not written
    private static string Write(MembersPayload? value, YamlSerializerOptions options)
    {
        try
        {
            return YamlSerializer.Serialize(value, options);
        }
        catch (YamlException)
        {
            return "error";
        }
    }

    public static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        string[] documents =
        [
            "Constructed: {Id: 1, Name: a, Mutable: 2, WithDefault: 3, other: 4}\n",
            "Constructed: {Name: a, Mutable: 2, Id: 1}\n",
            "Constructed: {Id: 1, Mutable: 2}\n",
            "Constructed: {Id: 1, <<: {Name: a, Mutable: 2}}\n",
            "Field: {a: 1, b: 2}\n",
            "Field: {A: 1, renamed: 2}\n",
            "Field: {<<: {a: 1, renamed: 2, A: 3, b: 4}}\n",
            "Duplicated: {x: a}\n",
            "Nullability: {AllowNull: null, NotNull: null, Nullable: null}\n",
            "Nullability: {DisallowNull: null}\n",
            "Nullability: {MaybeNull: null}\n",
            "Nullability: {NonNullable: null}\n",
            "Box: {Value: null}\n",
            "NotNullBox: {Optional: null}\n",
            "NotNullBox: {Value: null}\n",
            "NullWriting: a\nItems: [a, null]\n",
            "Blank: {$type: d, Id: 1}\n",
            "Blank: {\" \": d, Id: 1}\n",
            "Extensible: {Id: 1, x: 1, X: 2}\n",
            "Extensible: {Id: 1, Span: a}\n",
            "Numbers: {1: 1, -2: 2}\nBooleans: {true: 1, false: 0}\n",
            "Converted: {Value: 3, Optional: 4}\n",
            "Converted: {Value: 3, Optional: null}\n",
        ];

        for (var index = 0; index < documents.Length; index++)
        {
            foreach (var option in new byte[] { 0, 1, 2, 4, 9, 16, 32, 63 })
            {
                yield return FuzzSeed.FromText(FormattableString.Invariant($"members-{index}-{option}"), [option], documents[index]);
            }
        }
    }

    internal sealed class MembersPayload
    {
        public MembersConstructed? Constructed { get; set; }

        public MembersField? Field { get; set; }

        public MembersDuplicated? Duplicated { get; set; }

        public MembersNullability? Nullability { get; set; }

        public MembersBox<string>? Box { get; set; }

        public MembersNotNullBox<string>? NotNullBox { get; set; }

        public MembersNullWriting? NullWriting { get; set; }

        public List<MembersNullWriting?>? Items { get; set; }

        public MembersBlank? Blank { get; set; }

        public MembersExtensible? Extensible { get; set; }

        public Dictionary<int, int>? Numbers { get; set; }

        public Dictionary<bool, int>? Booleans { get; set; }

        public MembersConverted? Converted { get; set; }
    }

    internal sealed class MembersConstructed
    {
        [ThreadStatic]
        public static int CreatedCount;

        public MembersConstructed(int id)
        {
            CreatedCount++;
            Id = id;
        }

        public int Id { get; }

        public required string Name { get; init; }

        public required int Mutable { get; set; }

        public int WithDefault { get; init; } = 5;

        [YamlExtensionData]
        public Dictionary<string, object?>? Extra { get; init; }
    }

    internal sealed class MembersField(int a, int b)
    {
        public readonly int A = a;

        [YamlPropertyName("renamed")]
        public readonly int B = b;
    }

    internal sealed class MembersDuplicated
    {
        [YamlPropertyName("x")]
        public string? Field = "field";

        [YamlPropertyName("x")]
        public string? Property { get; set; }
    }

    internal sealed class MembersNullability
    {
        [AllowNull]
        public string AllowNull { get; set; } = "x";

        [DisallowNull]
        public string? DisallowNull { get; set; } = "x";

        [MaybeNull]
        public string MaybeNull { get; set; } = "x";

        [NotNull]
        public string? NotNull { get; set; } = "x";

        public string NonNullable { get; set; } = "x";

        public string? Nullable { get; set; } = "x";
    }

    internal sealed class MembersBox<T>
    {
        public T Value { get; set; } = default!;
    }

    internal sealed class MembersNotNullBox<T>
        where T : notnull
    {
        public T Value { get; set; } = default!;

        public T? Optional { get; set; }
    }

    [YamlConverter(typeof(MembersNullWritingConverter))]
    internal sealed class MembersNullWriting;

    internal sealed class MembersNullWritingConverter : YamlConverter<MembersNullWriting?>
    {
        public override MembersNullWriting? Read(YamlReader reader)
        {
            reader.Skip();
            return new MembersNullWriting();
        }

        public override void Write(YamlWriter writer, MembersNullWriting? value) => writer.WriteScalar(value is null ? "none" : "item");
    }

    [YamlPolymorphic(TypeDiscriminatorPropertyName = " ")]
    [YamlDerivedType(typeof(MembersBlankDerived), "d")]
    internal class MembersBlank
    {
        public int Id { get; set; }
    }

    internal sealed class MembersBlankDerived : MembersBlank;

    internal sealed class MembersExtensible
    {
        public int Id { get; set; }

        // Not a member: its key is extension data
        public ReadOnlySpan<char> Span => Id is 0 ? default : "span";

        [YamlExtensionData]
        public Dictionary<string, object?>? Extra { get; set; }
    }

    internal sealed class MembersConverted
    {
        public short Value { get; set; }

        public short? Optional { get; set; }
    }

    // Handles a type that the other members do not use
    internal sealed class NegateFactory : YamlConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert == typeof(short);

        public override YamlConverter CreateConverter(Type typeToConvert, YamlSerializerOptions options) => new NegateConverter();
    }

    private sealed class NegateConverter : YamlConverter<short>
    {
        public override short Read(YamlReader reader)
        {
            if (reader.TokenType is not YamlTokenType.Scalar || !short.TryParse(reader.GetScalarValue(), CultureInfo.InvariantCulture, out var value))
            {
                throw new YamlException(reader.SourceName, reader.Start, reader.End, "Invalid value.");
            }

            reader.Read();
            return unchecked((short)-value);
        }

        public override void Write(YamlWriter writer, short value) => writer.WriteScalar(unchecked((short)-value));
    }
}
