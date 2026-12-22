using System.Numerics;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public sealed class YamlNumberHandlingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HalfAndWideIntegers(bool useSourceGeneration)
    {
        var value = new WideNumbersModel
        {
            Half = (Half)1.5,
            SpecialHalf = Half.PositiveInfinity,
            OptionalSpecialHalf = Half.NaN,
            Wide = Int128.MinValue,
            Unsigned = UInt128.MaxValue,
            Arbitrary = BigInteger.Pow(2, 200),
            OptionalWide = 42,
        };

        var context = new NumberHandlingContext();
        var yaml = useSourceGeneration ? YamlSerializer.Serialize(value, context) : YamlSerializer.Serialize(value);
        Assert.Equal("""
            Half: "1.5"
            SpecialHalf: "Infinity"
            OptionalSpecialHalf: "NaN"
            Wide: "-170141183460469231731687303715884105728"
            Unsigned: "340282366920938463463374607431768211455"
            Arbitrary: "1606938044258990275541962092341162602522202993782792835301376"
            OptionalWide: "42"
            OptionalNull: null

            """.ReplaceLineEndings("\n"), yaml);

        var copy = useSourceGeneration ? YamlSerializer.Deserialize<WideNumbersModel>(yaml, context)! : YamlSerializer.Deserialize<WideNumbersModel>(yaml)!;
        Assert.Equal(value.Half, copy.Half);
        Assert.Equal(value.SpecialHalf, copy.SpecialHalf);
        Assert.Equal(value.OptionalSpecialHalf, copy.OptionalSpecialHalf);
        Assert.Equal(value.Wide, copy.Wide);
        Assert.Equal(value.Unsigned, copy.Unsigned);
        Assert.Equal(value.Arbitrary, copy.Arbitrary);
        Assert.Equal(value.OptionalWide, copy.OptionalWide);
        Assert.Null(copy.OptionalNull);
    }

    [Theory]
    [InlineData(false, YamlSchemaKind.Core)]
    [InlineData(true, YamlSchemaKind.Core)]
    [InlineData(false, YamlSchemaKind.Json)]
    [InlineData(true, YamlSchemaKind.Json)]
    [InlineData(false, YamlSchemaKind.Extended)]
    [InlineData(true, YamlSchemaKind.Extended)]
    public void AllowReadingFromString_WithTheSchema_ReadsNumbersWrittenAsStrings(bool useSourceGeneration, YamlSchemaKind schema)
    {
        var options = new YamlSerializerOptions { UseSchema = true, Schema = schema };
        var value = new StringNumbersModel
        {
            Integer = 123,
            Long = long.MinValue,
            Unsigned = ulong.MaxValue,
            Double = 1.5e-7,
            Single = 0.25f,
            Half = (Half)(-2.5),
            Decimal = 79228162514264337593543950335m,
            Wide = Int128.MinValue,
            WideUnsigned = UInt128.MaxValue,
            Big = BigInteger.Pow(2, 200),
            Optional = -1,
        };

        var yaml = useSourceGeneration ? YamlSerializer.Serialize(value, new NumberHandlingContext(options)) : YamlSerializer.Serialize(value, options);
        Assert.Contains("\"Integer\": \"123\"\n", schema is YamlSchemaKind.Json ? yaml : yaml.Replace("Integer:", "\"Integer\":", StringComparison.Ordinal));

        var copy = Read(yaml);
        Assert.Equal(value.Integer, copy.Integer);
        Assert.Equal(value.Long, copy.Long);
        Assert.Equal(value.Unsigned, copy.Unsigned);
        Assert.Equal(value.Double, copy.Double);
        Assert.Equal(value.Single, copy.Single);
        Assert.Equal(value.Half, copy.Half);
        Assert.Equal(value.Decimal, copy.Decimal);
        Assert.Equal(value.Wide, copy.Wide);
        Assert.Equal(value.WideUnsigned, copy.WideUnsigned);
        Assert.Equal(value.Big, copy.Big);
        Assert.Equal(value.Optional, copy.Optional);

        Assert.Equal(5, Read("\"Integer\": !!str 5\n").Integer);
        Assert.Equal(5, Read("\"Integer\": ! 5\n").Integer);
        Assert.Equal(5, Read("\"Integer\": !!int '5'\n").Integer);
        Assert.Equal(5, Read("\"Integer\": 5\n").Integer);
        Assert.Throws<YamlException>(() => Read("\"Integer\": \"abc\"\n"));
        Assert.Throws<YamlException>(() => Read("\"Integer\": \"2147483648\"\n"));

        // The schema still resolves the plain scalars, and the members without the attribute
        Assert.Throws<YamlException>(() => Read("\"Integer\": !!float 5\n"));
        Assert.Throws<YamlException>(() => Read("\"Integer\": !!bool '5'\n"));
        Assert.Throws<YamlException>(() => Read("\"Strict\": \"5\"\n"));
        Assert.Throws<YamlException>(() => Read("\"WriteOnly\": \"5\"\n"));
        if (schema is not YamlSchemaKind.Extended)
        {
            Assert.Throws<YamlException>(() => Read("\"Integer\": 0b101\n"));
        }

        StringNumbersModel Read(string yaml) => useSourceGeneration
            ? YamlSerializer.Deserialize<StringNumbersModel>(yaml, new NumberHandlingContext(options))!
            : YamlSerializer.Deserialize<StringNumbersModel>(yaml, options)!;
    }

    [Fact]
    public void WriteAsString_EmitsQuotedNumber()
    {
        var yaml = YamlSerializer.Serialize(new WriteAsStringModel { Value = 123 });
        Assert.Contains("Value: \"123\"", yaml);
    }

    [Fact]
    public void WriteAsString_RoundTrips()
    {
        var yaml = YamlSerializer.Serialize(new WriteAsStringModel { Value = 123 });
        var roundTrip = YamlSerializer.Deserialize<WriteAsStringModel>(yaml)!;
        Assert.Equal(123, roundTrip.Value);
    }

    [Theory]
    [InlineData(double.NaN, ".nan", false)]
    [InlineData(double.PositiveInfinity, ".inf", false)]
    [InlineData(double.NegativeInfinity, "-.inf", false)]
    [InlineData(double.NaN, ".nan", true)]
    [InlineData(double.PositiveInfinity, ".inf", true)]
    [InlineData(double.NegativeInfinity, "-.inf", true)]
    public void WriteAsString_SpecialValues_RoundTrip(double number, string expected, bool useSourceGeneration)
    {
        foreach (var useSchema in new[] { false, true })
        {
            var options = new YamlSerializerOptions { UseSchema = useSchema };
            var context = new NumberHandlingContext(options);
            var value = new SpecialNumbersModel { Double = number, Single = (float)number, Half = (Half)number };

            var yaml = useSourceGeneration ? YamlSerializer.Serialize(value, context) : YamlSerializer.Serialize(value, options);
            var roundTrip = (useSourceGeneration ? YamlSerializer.Deserialize<SpecialNumbersModel>(yaml, context) : YamlSerializer.Deserialize<SpecialNumbersModel>(yaml, options))!;

            Assert.Equal($"Double: \"{expected}\"\nSingle: \"{expected}\"\nHalf: \"{expected}\"\n", yaml);
            Assert.Equal(number, roundTrip.Double);
            Assert.Equal((float)number, roundTrip.Single);
            Assert.Equal((Half)number, roundTrip.Half!.Value);
        }
    }

    [Fact]
    public void AllowNamedFloatingPointLiterals_WritesAndReadsNaN()
    {
        var yaml = YamlSerializer.Serialize(new NamedFloatModel { Value = double.NaN });
        Assert.Contains("Value: \"NaN\"", yaml);

        var roundTrip = YamlSerializer.Deserialize<NamedFloatModel>(yaml)!;
        Assert.True(double.IsNaN(roundTrip.Value));
    }

    [Fact]
    public void AllowNamedFloatingPointLiterals_WritesAndReadsInfinity()
    {
        var yaml = YamlSerializer.Serialize(new NamedFloatModel { Value = double.PositiveInfinity });
        Assert.Contains("Value: \"Infinity\"", yaml);

        var roundTrip = YamlSerializer.Deserialize<NamedFloatModel>(yaml)!;
        Assert.True(double.IsPositiveInfinity(roundTrip.Value));
    }

    [Fact]
    public void TypeLevel_AppliesToAllNumericMembers()
    {
        var yaml = YamlSerializer.Serialize(new TypeLevelModel { First = 1, Second = 2 });
        Assert.Contains("First: \"1\"", yaml);
        Assert.Contains("Second: \"2\"", yaml);
    }

    [Fact]
    public void SourceGenerated_WriteAsString_RoundTrips()
    {
        var yaml = YamlSerializer.Serialize(new WriteAsStringModel { Value = 123 }, NumberHandlingContext.Default);
        Assert.Contains("Value: \"123\"", yaml);

        var roundTrip = YamlSerializer.Deserialize("Value: \"456\"\n", NumberHandlingContext.Default.WriteAsStringModel)!;
        Assert.Equal(456, roundTrip.Value);
    }

#if NET11_0_OR_GREATER
    [Fact]
    public void AllowNamedFloatingPointLiterals_Ieee754_WritesAndReadsNaN()
    {
        var yaml = YamlSerializer.Serialize(new NamedIeee754Model
        {
            Brain = BFloat16.NaN,
            Small = Decimal32.NaN,
            Medium = Decimal64.NaN,
            Large = Decimal128.NaN,
            OptionalMedium = Decimal64.NaN,
        });

        Assert.Contains("Brain: \"NaN\"", yaml);
        Assert.Contains("Small: \"NaN\"", yaml);
        Assert.Contains("Medium: \"NaN\"", yaml);
        Assert.Contains("Large: \"NaN\"", yaml);
        Assert.Contains("OptionalMedium: \"NaN\"", yaml);

        var roundTrip = YamlSerializer.Deserialize<NamedIeee754Model>(yaml)!;
        Assert.True(BFloat16.IsNaN(roundTrip.Brain));
        Assert.True(Decimal32.IsNaN(roundTrip.Small));
        Assert.True(Decimal64.IsNaN(roundTrip.Medium));
        Assert.True(Decimal128.IsNaN(roundTrip.Large));
        Assert.True(Decimal64.IsNaN(roundTrip.OptionalMedium!.Value));
    }

    [Fact]
    public void AllowNamedFloatingPointLiterals_Ieee754_WritesAndReadsInfinity()
    {
        var yaml = YamlSerializer.Serialize(new NamedIeee754Model
        {
            Brain = BFloat16.PositiveInfinity,
            Small = Decimal32.NegativeInfinity,
            Medium = Decimal64.PositiveInfinity,
            Large = Decimal128.NegativeInfinity,
            OptionalMedium = Decimal64.NegativeInfinity,
        });

        Assert.Contains("Brain: \"Infinity\"", yaml);
        Assert.Contains("Small: \"-Infinity\"", yaml);
        Assert.Contains("Medium: \"Infinity\"", yaml);
        Assert.Contains("Large: \"-Infinity\"", yaml);
        Assert.Contains("OptionalMedium: \"-Infinity\"", yaml);

        var roundTrip = YamlSerializer.Deserialize<NamedIeee754Model>(yaml)!;
        Assert.Equal(BFloat16.PositiveInfinity, roundTrip.Brain);
        Assert.Equal(Decimal32.NegativeInfinity, roundTrip.Small);
        Assert.Equal(Decimal64.PositiveInfinity, roundTrip.Medium);
        Assert.Equal(Decimal128.NegativeInfinity, roundTrip.Large);
        Assert.Equal(Decimal64.NegativeInfinity, roundTrip.OptionalMedium);
    }

    [Fact]
    public void AllowNamedFloatingPointLiterals_Ieee754_ReadsPlusInfinity()
    {
        var roundTrip = YamlSerializer.Deserialize<NamedIeee754Model>("Medium: \"+Infinity\"\n")!;
        Assert.Equal(Decimal64.PositiveInfinity, roundTrip.Medium);
    }

    [Fact]
    public void AllowNamedFloatingPointLiterals_Ieee754_FiniteValuesUseYamlNumbers()
    {
        var yaml = YamlSerializer.Serialize(new NamedIeee754Model
        {
            Brain = (BFloat16)1.5f,
            Small = Decimal32.Parse("-5.30", CultureInfo.InvariantCulture),
            Medium = Decimal64.Parse("123.456", CultureInfo.InvariantCulture),
            Large = Decimal128.Parse("1.25", CultureInfo.InvariantCulture),
            OptionalMedium = null,
        });

        Assert.Contains("Brain: 1.5", yaml);
        Assert.Contains("Small: -5.30", yaml);
        Assert.Contains("Medium: 123.456", yaml);
        Assert.Contains("Large: 1.25", yaml);
        Assert.Contains("OptionalMedium: null", yaml);
    }

    [Fact]
    public void WriteAsString_Ieee754_RoundTrips()
    {
        var yaml = YamlSerializer.Serialize(new WriteAsStringIeee754Model { Value = Decimal64.Parse("123.456", CultureInfo.InvariantCulture) });
        Assert.Contains("Value: \"123.456\"", yaml);

        var roundTrip = YamlSerializer.Deserialize<WriteAsStringIeee754Model>(yaml)!;
        Assert.Equal(Decimal64.Parse("123.456", CultureInfo.InvariantCulture), roundTrip.Value);
    }

    [Fact]
    public void SourceGenerated_AllowNamedFloatingPointLiterals_Ieee754_RoundTrips()
    {
        var payload = new NamedIeee754Model
        {
            Brain = BFloat16.NaN,
            Small = Decimal32.PositiveInfinity,
            Medium = Decimal64.NegativeInfinity,
            Large = Decimal128.NaN,
            OptionalMedium = Decimal64.PositiveInfinity,
        };

        var yaml = YamlSerializer.Serialize(payload, NumberHandlingContext.Default.NamedIeee754Model);
        Assert.Contains("Brain: \"NaN\"", yaml);
        Assert.Contains("Small: \"Infinity\"", yaml);
        Assert.Contains("Medium: \"-Infinity\"", yaml);
        Assert.Contains("Large: \"NaN\"", yaml);
        Assert.Contains("OptionalMedium: \"Infinity\"", yaml);

        var roundTrip = YamlSerializer.Deserialize(yaml, NumberHandlingContext.Default.NamedIeee754Model)!;
        Assert.True(BFloat16.IsNaN(roundTrip.Brain));
        Assert.Equal(Decimal32.PositiveInfinity, roundTrip.Small);
        Assert.Equal(Decimal64.NegativeInfinity, roundTrip.Medium);
        Assert.True(Decimal128.IsNaN(roundTrip.Large));
        Assert.Equal(Decimal64.PositiveInfinity, roundTrip.OptionalMedium);
    }
#endif
}

#pragma warning disable MA0048 // File name must match type name
internal sealed class WriteAsStringModel
{
    [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
    public int Value { get; set; }
}

internal sealed class StringNumbersModel
{
    [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
    public int Integer { get; set; }

    [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
    public long Long { get; set; }

    [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
    public ulong Unsigned { get; set; }

    [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
    public double Double { get; set; }

    [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
    public float Single { get; set; }

    [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
    public Half Half { get; set; }

    [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
    public decimal Decimal { get; set; }

    [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
    public Int128 Wide { get; set; }

    [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
    public UInt128 WideUnsigned { get; set; }

    [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
    public BigInteger Big { get; set; }

    [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
    public int? Optional { get; set; }

    [YamlIgnore(Condition = YamlIgnoreCondition.WhenWritingDefault)]
    public int Strict { get; set; }

    [YamlIgnore(Condition = YamlIgnoreCondition.WhenWritingDefault)]
    [YamlNumberHandling(YamlNumberHandling.WriteAsString)]
    public int WriteOnly { get; set; }
}

[YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
internal sealed class SpecialNumbersModel
{
    public double Double { get; set; }

    public float Single { get; set; }

    public Half? Half { get; set; }
}

internal sealed class NamedFloatModel
{
    [YamlNumberHandling(YamlNumberHandling.AllowNamedFloatingPointLiterals)]
    public double Value { get; set; }
}

[YamlNumberHandling(YamlNumberHandling.WriteAsString)]
internal sealed class TypeLevelModel
{
    public int First { get; set; }
    public int Second { get; set; }
}

#if NET11_0_OR_GREATER
[YamlNumberHandling(YamlNumberHandling.AllowNamedFloatingPointLiterals)]
internal sealed class NamedIeee754Model
{
    public BFloat16 Brain { get; set; }
    public Decimal32 Small { get; set; }
    public Decimal64 Medium { get; set; }
    public Decimal128 Large { get; set; }
    public Decimal64? OptionalMedium { get; set; }
}

internal sealed class WriteAsStringIeee754Model
{
    [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
    public Decimal64 Value { get; set; }
}
#endif

internal sealed class WideNumbersModel
{
    [YamlNumberHandling(YamlNumberHandling.WriteAsString)]
    public Half Half { get; set; }

    [YamlNumberHandling(YamlNumberHandling.AllowNamedFloatingPointLiterals)]
    public Half SpecialHalf { get; set; }

    [YamlNumberHandling(YamlNumberHandling.AllowNamedFloatingPointLiterals)]
    public Half? OptionalSpecialHalf { get; set; }

    [YamlNumberHandling(YamlNumberHandling.WriteAsString)]
    public Int128 Wide { get; set; }

    [YamlNumberHandling(YamlNumberHandling.WriteAsString)]
    public UInt128 Unsigned { get; set; }

    [YamlNumberHandling(YamlNumberHandling.WriteAsString)]
    public BigInteger Arbitrary { get; set; }

    [YamlNumberHandling(YamlNumberHandling.WriteAsString)]
    public Int128? OptionalWide { get; set; }

    [YamlNumberHandling(YamlNumberHandling.WriteAsString)]
    public BigInteger? OptionalNull { get; set; }
}

[YamlSerializable(typeof(WriteAsStringModel))]
[YamlSerializable(typeof(StringNumbersModel))]
[YamlSerializable(typeof(SpecialNumbersModel))]
[YamlSerializable(typeof(WideNumbersModel))]
#if NET11_0_OR_GREATER
[YamlSerializable(typeof(NamedIeee754Model))]
#endif
internal sealed partial class NumberHandlingContext : YamlSerializerContext
{
    public NumberHandlingContext()
    {
    }

    public NumberHandlingContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}
