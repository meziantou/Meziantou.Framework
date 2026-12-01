#pragma warning disable MA0048 // File name must match type name
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public sealed class YamlEnumAndNullableTests
{
    private enum Color
    {
        Red = 1,
        Green = 2,
    }

    [Fact]
    public void Enum_ReadsFromNameOrNumber()
    {
        Assert.Equal(Color.Green, YamlSerializer.Deserialize<Color>("green"));
        Assert.Equal(Color.Green, YamlSerializer.Deserialize<Color>("2"));
    }

    [Fact]
    public void Enum_InvalidValue_ThrowsYamlExceptionWithContext()
    {
        var options = new YamlSerializerOptions { SourceName = "colors.yaml" };
        var ex = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Color>("unknown", options));

        Assert.Equal("colors.yaml", ex.SourceName);
        Assert.True(ex.Start.Index >= 0);
        Assert.Contains("unknown", ex.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Enum_NumbersOutOfTheRangeOfTheUnderlyingType_Throw(bool useSourceGeneration)
    {
        foreach (var useSchema in (bool[])[false, true])
        {
            var options = new YamlSerializerOptions { UseSchema = useSchema };
            AssertValues(SByteEnum.Min, SByteEnum.Max, "-129", "128", "-0x81", "0x80");
            AssertValues(ByteEnum.Min, ByteEnum.Max, "-1", "256", "257", "0x100");
            AssertValues(Int16Enum.Min, Int16Enum.Max, "-32769", "32768", "0x8000");
            AssertValues(UInt16Enum.Min, UInt16Enum.Max, "-1", "65536", "0x10000");
            AssertValues(Int32Enum.Min, Int32Enum.Max, "-2147483649", "2147483648", "0x80000000");
            AssertValues(UInt32Enum.Min, UInt32Enum.Max, "-1", "4294967296", "0x100000000");
            AssertValues(Int64Enum.Min, Int64Enum.Max, "-9223372036854775809", "9223372036854775808", "0x8000000000000000");
            AssertValues(UInt64Enum.Min, UInt64Enum.Max, "-1", "18446744073709551616", "0x10000000000000000");

            Assert.Equal(UInt64Enum.Max, Read<UInt64Enum>("0xffffffffffffffff"));
            Assert.Equal((UInt64Enum)0x8000000000000000, Read<UInt64Enum>("0x8000000000000000"));
            Assert.Equal(ByteEnum.Max, Read<ByteEnum>("0xFF"));
            Assert.Equal(ByteEnum.Max, Read<ByteEnum>("0o377"));
            Assert.Equal((ByteEnum)7, Read<ByteEnum>("007"));
            Assert.Equal(ByteEnum.Max, Read<ByteEnum>("max"));

            void AssertValues<T>(T min, T max, params string[] invalid)
                where T : struct, Enum
            {
                Assert.Equal(min, Read<T>(min.ToString("D")));
                Assert.Equal(max, Read<T>(max.ToString("D")));
                Assert.Equal(max, Read<T?>(max.ToString("D")));
                Assert.Equal(max, Read<EnumRangeHolder<T>>($"Value: {max:D}\nItems: [{max:D}]\nKeys: {{{max:D}: 1}}\n")!.Value);
                foreach (var value in invalid)
                {
                    Assert.Throws<YamlException>(() => Read<T>(value));
                    Assert.Throws<YamlException>(() => Read<T?>(value));
                    Assert.Throws<YamlException>(() => Read<EnumRangeHolder<T>>($"Value: {value}\n"));
                    Assert.Throws<YamlException>(() => Read<EnumRangeHolder<T>>($"Items: [{value}]\n"));
                    Assert.Throws<YamlException>(() => Read<EnumRangeHolder<T>>($"Keys: {{{value}: 1}}\n"));
                }
            }

            T? Read<T>(string yaml) => useSourceGeneration
                ? YamlSerializer.Deserialize<T>(yaml, new EnumRangeContext(options))
                : YamlSerializer.Deserialize<T>(yaml, options);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Enum_WithTheSchema_HonorsTheExplicitTagOfANumber(bool useSourceGeneration)
    {
        foreach (var yaml in (string[])["!!str 1", "! 1", "!!str '1'", "!!float 1", "!!bool 1", "!!null 1", "!!str 0x1", "!!str -1", "!!str ' 1'"])
        {
            Assert.Throws<YamlException>(() => Read<ByteEnum>(yaml, YamlSchemaKind.Core));
            Assert.Throws<YamlException>(() => Read<EnumRangeHolder<ByteEnum>>($"Value: {yaml}\n", YamlSchemaKind.Core));
            Assert.Throws<YamlException>(() => Read<EnumRangeHolder<ByteEnum>>($"Items: [{yaml}]\n", YamlSchemaKind.Core));
            Assert.Throws<YamlException>(() => Read<EnumRangeHolder<ByteEnum>>($"Keys: {{{yaml} : 1}}\n", YamlSchemaKind.Core));
        }

        Assert.Equal((ByteEnum)1, Read<ByteEnum>("1", YamlSchemaKind.Core));
        Assert.Equal((ByteEnum)1, Read<ByteEnum>("!!int 1", YamlSchemaKind.Core));
        Assert.Equal((ByteEnum)1, Read<ByteEnum>("!!int '1'", YamlSchemaKind.Core));
        Assert.Equal((ByteEnum)1, Read<ByteEnum>("!local 1", YamlSchemaKind.Core));
        Assert.Equal(ByteEnum.Max, Read<ByteEnum>("!!str Max", YamlSchemaKind.Core));
        Assert.Equal(ByteEnum.Max, Read<ByteEnum>("'Max'", YamlSchemaKind.Core));
        Assert.Equal((ByteEnum)17, Read<ByteEnum>("017", YamlSchemaKind.Core));
        Assert.Equal((ByteEnum)15, Read<ByteEnum>("017", YamlSchemaKind.Extended));
        Assert.Equal((ByteEnum)1, YamlSerializer.Deserialize<ByteEnum>("!!str 1"));

        T? Read<T>(string yaml, YamlSchemaKind schema)
        {
            var options = new YamlSerializerOptions { UseSchema = true, Schema = schema };
            return useSourceGeneration
                ? YamlSerializer.Deserialize<T>(yaml, new EnumRangeContext(options))
                : YamlSerializer.Deserialize<T>(yaml, options);
        }
    }

    [Fact]
    public void Nullable_Primitives_RoundTrip()
    {
        int? value = 123;
        var yaml = YamlSerializer.Serialize(value);
        Assert.Equal(123, YamlSerializer.Deserialize<int?>(yaml));

        int? nullValue = null;
        var nullYaml = YamlSerializer.Serialize(nullValue);
        Assert.Null(YamlSerializer.Deserialize<int?>(nullYaml));
    }

    [Fact]
    public void Nullable_Elements_RoundTripInSequence()
    {
        var yaml = "- 1\n- null\n- 3\n";
        var values = YamlSerializer.Deserialize<int?[]>(yaml);

        Assert.NotNull(values);
        Assert.Equal(new int?[] { 1, null, 3 }, values);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NullableStruct_RoundTrips(bool useSourceGeneration)
    {
        var value = new NullableStructHolder
        {
            Value = new NullableStructPoint { X = 1 },
            Items = [new NullableStructPoint { X = 2 }, null],
            Map = new Dictionary<string, NullableStructPoint?>(StringComparer.Ordinal) { ["a"] = null, ["b"] = new NullableStructPoint { X = 3 } },
        };

        var yaml = Serialize(value, useSourceGeneration);
        Assert.Equal("Value:\n  X: 1\nItems:\n  - X: 2\n  - null\nMap:\n  a: null\n  b:\n    X: 3\n", yaml);

        var result = Deserialize<NullableStructHolder>("Value: {X: 4}\nItems: [null, {X: 5}]\nMap: {c: null, d: {X: 6}}\n", useSourceGeneration)!;
        Assert.Equal(4, result.Value!.Value.X);
        Assert.Equal([null, new NullableStructPoint { X = 5 }], result.Items);
        Assert.Null(result.Map!["c"]);
        Assert.Equal(6, result.Map["d"]!.Value.X);

        Assert.Null(Deserialize<NullableStructHolder>("Value: null\n", useSourceGeneration)!.Value);
        Assert.Equal("null\n", Serialize<NullableStructPoint?>(null, useSourceGeneration));
        Assert.Equal("X: 7\n", Serialize<NullableStructPoint?>(new NullableStructPoint { X = 7 }, useSourceGeneration));
        Assert.Equal(8, Deserialize<NullableStructPoint?>("X: 8\n", useSourceGeneration)!.Value.X);
        Assert.Null(Deserialize<NullableStructPoint?>("null\n", useSourceGeneration));
        Assert.Equal(9, Deserialize<NullableStructConstructorModel>("Value: {X: 9}\n", useSourceGeneration)!.Value!.Value.X);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EnumMemberNamedNull_IsNotReadAsNull(bool useSourceGeneration)
    {
        var value = new NullNamedEnumHolder
        {
            Value = NullNamedEnum.Null,
            Optional = NullNamedEnum.Null,
            Items = [NullNamedEnum.Null, null, NullNamedEnum.True, NullNamedEnum.No],
            Keys = new Dictionary<NullNamedEnum, int> { [NullNamedEnum.Null] = 1 },
        };

        var yaml = Serialize(value, useSourceGeneration);
        var roundTrip = Deserialize<NullNamedEnumHolder>(yaml, useSourceGeneration)!;

        Assert.Equal("Value: \"Null\"\nOptional: \"Null\"\nItems:\n  - \"Null\"\n  - null\n  - True\n  - No\nKeys:\n  \"Null\": 1\n", yaml);
        Assert.Equal(NullNamedEnum.Null, roundTrip.Optional);
        Assert.Equal(value.Items, roundTrip.Items);
        Assert.Equal(1, roundTrip.Keys![NullNamedEnum.Null]);
        Assert.Equal(NullNamedEnum.Null, Deserialize<NullNamedEnum?>(Serialize<NullNamedEnum?>(NullNamedEnum.Null, useSourceGeneration), useSourceGeneration));
    }

#if NET11_0_OR_GREATER
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NullableScalarUnion_RoundTrips(bool useSourceGeneration)
    {
        Assert.Equal("Value: 5\n", Serialize(new NullableUnionHolder { Value = new NullableTestUnion(5) }, useSourceGeneration));
        Assert.Equal("Value: null\n", Serialize(new NullableUnionHolder(), useSourceGeneration));
        Assert.Equal("text\n", Serialize<NullableTestUnion?>(new NullableTestUnion("text"), useSourceGeneration));

        Assert.Equal("abc", Deserialize<NullableUnionHolder>("Value: abc\n", useSourceGeneration)!.Value!.Value.Value);
        Assert.Null(Deserialize<NullableUnionHolder>("Value: null\n", useSourceGeneration)!.Value);
        Assert.Equal(6, Deserialize<NullableTestUnion?>("6\n", useSourceGeneration)!.Value.Value);
        Assert.Null(Deserialize<NullableTestUnion?>("null\n", useSourceGeneration));
    }
#endif

    private static string Serialize<T>(T value, bool useSourceGeneration)
        => useSourceGeneration
            ? YamlSerializer.Serialize(value, NullableStructContext.Default)
            : YamlSerializer.Serialize(value);

    private static T? Deserialize<T>(string yaml, bool useSourceGeneration)
        => useSourceGeneration
            ? YamlSerializer.Deserialize<T>(yaml, NullableStructContext.Default)
            : YamlSerializer.Deserialize<T>(yaml);
}

internal enum NullNamedEnum
{
    Null,
    True,
    No,
}

internal sealed class NullNamedEnumHolder
{
    public NullNamedEnum Value { get; set; }

    public NullNamedEnum? Optional { get; set; }

    public List<NullNamedEnum?>? Items { get; set; }

    public Dictionary<NullNamedEnum, int>? Keys { get; set; }
}

internal struct NullableStructPoint
{
    public int X { get; set; }
}

internal sealed class NullableStructHolder
{
    public NullableStructPoint? Value { get; set; }

    public List<NullableStructPoint?>? Items { get; set; }

    public Dictionary<string, NullableStructPoint?>? Map { get; set; }
}

internal sealed class NullableStructConstructorModel
{
    public NullableStructConstructorModel(NullableStructPoint? value) => Value = value;

    public NullableStructPoint? Value { get; }
}

#if NET11_0_OR_GREATER
internal union NullableTestUnion(int, string);

internal sealed class NullableUnionHolder
{
    public NullableTestUnion? Value { get; set; }
}

[YamlSerializable(typeof(NullableUnionHolder))]
[YamlSerializable(typeof(NullableTestUnion?))]
#endif
[YamlSerializable(typeof(NullNamedEnumHolder))]
[YamlSerializable(typeof(NullNamedEnum?))]
[YamlSerializable(typeof(NullableStructHolder))]
[YamlSerializable(typeof(NullableStructPoint?))]
[YamlSerializable(typeof(NullableStructConstructorModel))]
internal sealed partial class NullableStructContext : YamlSerializerContext
{
}

internal enum SByteEnum : sbyte
{
    Min = sbyte.MinValue,
    Max = sbyte.MaxValue,
}

internal enum ByteEnum : byte
{
    Min = byte.MinValue,
    Max = byte.MaxValue,
}

internal enum Int16Enum : short
{
    Min = short.MinValue,
    Max = short.MaxValue,
}

internal enum UInt16Enum : ushort
{
    Min = ushort.MinValue,
    Max = ushort.MaxValue,
}

internal enum Int32Enum
{
    Min = int.MinValue,
    Max = int.MaxValue,
}

internal enum UInt32Enum : uint
{
    Min = uint.MinValue,
    Max = uint.MaxValue,
}

internal enum Int64Enum : long
{
    Min = long.MinValue,
    Max = long.MaxValue,
}

internal enum UInt64Enum : ulong
{
    Min = ulong.MinValue,
    Max = ulong.MaxValue,
}

internal sealed class EnumRangeHolder<T>
    where T : struct, Enum
{
    public T Value { get; set; }

    public List<T>? Items { get; set; }

    public Dictionary<T, int>? Keys { get; set; }
}

[YamlSerializable(typeof(SByteEnum))]
[YamlSerializable(typeof(SByteEnum?))]
[YamlSerializable(typeof(EnumRangeHolder<SByteEnum>))]
[YamlSerializable(typeof(ByteEnum))]
[YamlSerializable(typeof(ByteEnum?))]
[YamlSerializable(typeof(EnumRangeHolder<ByteEnum>))]
[YamlSerializable(typeof(Int16Enum))]
[YamlSerializable(typeof(Int16Enum?))]
[YamlSerializable(typeof(EnumRangeHolder<Int16Enum>))]
[YamlSerializable(typeof(UInt16Enum))]
[YamlSerializable(typeof(UInt16Enum?))]
[YamlSerializable(typeof(EnumRangeHolder<UInt16Enum>))]
[YamlSerializable(typeof(Int32Enum))]
[YamlSerializable(typeof(Int32Enum?))]
[YamlSerializable(typeof(EnumRangeHolder<Int32Enum>))]
[YamlSerializable(typeof(UInt32Enum))]
[YamlSerializable(typeof(UInt32Enum?))]
[YamlSerializable(typeof(EnumRangeHolder<UInt32Enum>))]
[YamlSerializable(typeof(Int64Enum))]
[YamlSerializable(typeof(Int64Enum?))]
[YamlSerializable(typeof(EnumRangeHolder<Int64Enum>))]
[YamlSerializable(typeof(UInt64Enum))]
[YamlSerializable(typeof(UInt64Enum?))]
[YamlSerializable(typeof(EnumRangeHolder<UInt64Enum>))]
internal sealed partial class EnumRangeContext : YamlSerializerContext
{
    public EnumRangeContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}
