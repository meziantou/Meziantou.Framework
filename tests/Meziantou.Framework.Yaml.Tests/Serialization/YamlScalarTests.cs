using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public sealed class YamlScalarTests
{
    [Fact]
    public void IsNull_Works()
    {
        var cases = new (string Text, bool Expected)[]
        {
            ("", true),
            ("   ", true),
            ("~", true),
            ("null", true),
            ("NULL", true),
            ("Null", true),
            ("nil", false),
            ("0", false),
            ("nULL", false),
            ("NuLl", false),
            ("\u00A0", false),
            ("\u3000", false),
            ("null\u3000", false),
        };

        foreach (var @case in cases)
        {
            Assert.Equal(@case.Expected, YamlScalar.IsNull(@case.Text.AsSpan()));
        }
    }

    // The digits of a number in decimal notation are read without the parsers of the BCL, which must return the same values
    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void TryParseDigits_MatchesBclParsers()
    {
        var cases = new List<string>
        {
            "0", "-0", "+0", "0.0", "-0.0", "-0.000", ".5", "-.5", "+.5", "1.", "007", "00.100", "522.76", "505.60", "3.14159",
            "9007199254740992", "9007199254740993", "-9007199254740992", "0.1", "0.2", "0.3", "1.7976931348623157", "123456789012345678",
            "1234567890123456789", "9999999999999999999", "18446744073709551615", "12345678901234567890", "0.0000000000000000000001",
            "1.0000000000000000000001", "0.14285714285714285", "16.011659366084103", "1428.5714285714287", "4503599627370496.5",
            "1e5", "1.5E-3", "1_000", "1.2.3", "--1", "+-1", "-", "+", ".", "", "1 ", " 1", "1a", "0x10", "١",
        };

        var random = new Random(42);
        for (var i = 0; i < 20000; i++)
        {
            var builder = new System.Text.StringBuilder();
            switch (random.Next(3))
            {
                case 0:
                    builder.Append('-');
                    break;
                case 1:
                    builder.Append('+');
                    break;
            }

            var length = random.Next(1, 22);
            var dot = random.Next(-1, length + 1);
            for (var j = 0; j < length; j++)
            {
                if (j == dot)
                {
                    builder.Append('.');
                }

                builder.Append((char)('0' + random.Next(10)));
            }

            cases.Add(builder.ToString());
        }

        // The digits of most doubles that the serializer writes do not fit in 53 bits, and the values right between two
        // doubles round to the even one
        for (var i = 0; i < 100000; i++)
        {
            var value = BitConverter.Int64BitsToDouble(random.NextInt64(BitConverter.DoubleToInt64Bits(1e-19), BitConverter.DoubleToInt64Bits(1e19)));
            var roundTrip = value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            cases.Add(roundTrip);
            cases.Add(value.ToString("F19", System.Globalization.CultureInfo.InvariantCulture).TrimEnd('0'));

            // An odd integer between 2^53 and 2^54 is right between two doubles, and so is its quotient by a power of two
            var odd = (decimal)(random.NextInt64(1L << 52, 1L << 53) * 2 + 1);
            cases.Add((odd / (1 << random.Next(4))).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        for (var i = 0; i < 100000; i++)
        {
            var digits = random.NextInt64(1, long.MaxValue).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var dot = random.Next(digits.Length + 1);
            cases.Add(digits[..dot] + "." + digits[dot..]);
        }

        foreach (var text in cases)
        {
            var utf8 = System.Text.Encoding.UTF8.GetBytes(text);
            if (YamlScalar.TryParseDoubleDigits(utf8, out var doubleValue))
            {
                Assert.True(double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var expected), text);
                Assert.Equal(BitConverter.DoubleToInt64Bits(expected), BitConverter.DoubleToInt64Bits(doubleValue));
            }

            if (YamlScalar.TryParseDecimalDigits(utf8, out var decimalValue))
            {
                Assert.True(decimal.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var expected), text);
                Assert.Equal(decimal.GetBits(expected), decimal.GetBits(decimalValue));
            }
        }

        // The numbers that the BCL parsers read with their digits
        Assert.True(YamlScalar.TryParseDoubleDigits("-12.50"u8, out _));
        Assert.True(YamlScalar.TryParseDecimalDigits("1234567890.123456789"u8, out _));
        Assert.False(YamlScalar.TryParseDoubleDigits("1e5"u8, out _));
        Assert.False(YamlScalar.TryParseDecimalDigits("12345678901234567890"u8, out _));
    }

    // The 128 most significant bits of 5^q, rounded up for the negative powers, as the fast_float library computes them
    [Fact]
    public void PowersOfFive128_AreTheMostSignificantBitsOfThePowers()
    {
        var expected = new List<ulong>();
        for (var q = -19; q <= 0; q++)
        {
            System.Numerics.BigInteger value;
            if (q < 0)
            {
                var power = System.Numerics.BigInteger.Pow(5, -q);
                var bits = (int)power.GetBitLength();
                if (System.Numerics.BigInteger.One << (bits - 1) == power)
                {
                    bits--;
                }

                value = (System.Numerics.BigInteger.One << (bits + 127)) / power + 1;
            }
            else
            {
                value = System.Numerics.BigInteger.One << 127;
            }

            expected.Add((ulong)(value >> 64));
            expected.Add((ulong)(value & ulong.MaxValue));
        }

        Assert.Equal(expected, YamlScalar.PowersOfFive128.ToArray());
    }

    [Fact]
    public void TryParseBool_Works()
    {
        var cases = new (string Text, bool ExpectedValue, bool ExpectedSuccess)[]
        {
            ("true", true, true),
            ("TRUE", true, true),
            (" false ", false, true),
            ("False", false, true),
            ("yes", false, false),
            ("", false, false),
            ("tRUE", false, false),
            ("fALSE", false, false),
        };

        foreach (var @case in cases)
        {
            var success = YamlScalar.TryParseBool(@case.Text.AsSpan(), out var value);
            Assert.Equal(@case.ExpectedSuccess, success);
            if (success)
            {
                Assert.Equal(@case.ExpectedValue, value);
            }
        }
    }

    [Fact]
    public void TryParseInt64_Works()
    {
        var cases = new (string Text, long ExpectedValue, bool ExpectedSuccess)[]
        {
            ("0", 0L, true),
            ("123", 123L, true),
            ("+123", 123L, true),
            ("-123", -123L, true),
            ("1_000", 1000L, true),
            ("0x10", 16L, true),
            ("0o10", 8L, true),
            ("0b10", 2L, true),
            ("-0x10", -16L, true),
            ("not-a-number", 0L, false),
        };

        foreach (var @case in cases)
        {
            var success = YamlScalar.TryParseInt64(@case.Text.AsSpan(), out var value);
            Assert.Equal(@case.ExpectedSuccess, success);
            if (success)
            {
                Assert.Equal(@case.ExpectedValue, value);
            }
        }
    }

    [Fact]
    public void TryParseUInt64_Works()
    {
        var cases = new (string Text, ulong ExpectedValue, bool ExpectedSuccess)[]
        {
            ("0", 0UL, true),
            ("123", 123UL, true),
            ("+123", 123UL, true),
            ("1_000", 1000UL, true),
            ("0xFF", 255UL, true),
            ("0o10", 8UL, true),
            ("0b10", 2UL, true),
            ("-1", 0UL, false),
            ("", 0UL, false),
        };

        foreach (var @case in cases)
        {
            var success = YamlScalar.TryParseUInt64(@case.Text.AsSpan(), out var value);
            Assert.Equal(@case.ExpectedSuccess, success);
            if (success)
            {
                Assert.Equal(@case.ExpectedValue, value);
            }
        }
    }

    [Fact]
    public void TryParseDecimal_Works()
    {
        var cases = new (string Text, string ExpectedInvariant, bool ExpectedSuccess)[]
        {
            ("1.5", "1.5", true),
            ("  1_000.25  ", "1000.25", true),
            (".inf", "0", false),
            ("-.inf", "0", false),
            (".nan", "0", false),
            ("not-a-decimal", "0", false),
        };

        foreach (var @case in cases)
        {
            var success = YamlScalar.TryParseDecimal(@case.Text.AsSpan(), out var value);
            Assert.Equal(@case.ExpectedSuccess, success);
            if (success)
            {
                Assert.Equal(@case.ExpectedInvariant, value.ToString(CultureInfo.InvariantCulture));
            }
        }
    }

    [Fact]
    public void TryParseDouble_Works()
    {
        var cases = new (string Text, double ExpectedValue, bool ExpectedSuccess)[]
        {
            (".inf", 0.0, true),
            ("+.inf", 0.0, true),
            ("-.inf", 0.0, true),
            (".nan", 0.0, true),
            ("1.5", 1.5, true),
            ("  1_000.25  ", 1000.25, true),
            ("not-a-double", 0.0, false),
            (".iNf", 0.0, false),
            (".nAn", 0.0, false),
            ("NaN", 0.0, false),
            ("Infinity", 0.0, false),
            ("-Infinity", 0.0, false),
            ("1\u00A0", 0.0, false),
        };

        foreach (var @case in cases)
        {
            var success = YamlScalar.TryParseDouble(@case.Text.AsSpan(), out var value);
            Assert.Equal(@case.ExpectedSuccess, success);
            if (!success)
            {
                continue;
            }

            if (@case.Text.Contains(".nan", StringComparison.OrdinalIgnoreCase))
            {
                Assert.True(double.IsNaN(value));
                continue;
            }

            if (@case.Text.Contains("-.inf", StringComparison.OrdinalIgnoreCase))
            {
                Assert.True(double.IsNegativeInfinity(value));
                continue;
            }

            if (@case.Text.Contains(".inf", StringComparison.OrdinalIgnoreCase))
            {
                Assert.True(double.IsPositiveInfinity(value));
                continue;
            }

            Assert.Equal(@case.ExpectedValue, value);
        }
    }

    [Fact]
    public void StringDeserializer_DistinguishesPlainAndQuotedScalars()
    {
        var yaml = """
            plainNull: null
            quotedNull: "null"
            plainEmpty:
            quotedBool: "true"
            quotedInt: "42"
            """;

        var values = YamlSerializer.Deserialize<Dictionary<string, string?>>(yaml)!;

        Assert.Null(values["plainNull"]);
        Assert.Null(values["plainEmpty"]);
        Assert.Equal("null", values["quotedNull"]);
        Assert.Equal("true", values["quotedBool"]);
        Assert.Equal("42", values["quotedInt"]);
    }

    [Fact]
    public void UntypedDeserializer_DistinguishesPlainAndQuotedScalars()
    {
        var yaml = """
            plainNull: null
            quotedNull: "null"
            plainBool: true
            quotedBool: "true"
            plainInt: 42
            quotedInt: "42"
            """;

        var values = YamlSerializer.Deserialize<Dictionary<string, object?>>(yaml)!;

        Assert.Null(values["plainNull"]);
        Assert.Equal("null", values["quotedNull"]);
        Assert.Equal(true, values["plainBool"]);
        Assert.Equal("true", values["quotedBool"]);
        Assert.Equal(42L, values["plainInt"]);
        Assert.Equal("42", values["quotedInt"]);
    }

    [Fact]
    public void StringSerializer_QuotesStandaloneQuestionMarkValue()
    {
        var yaml = YamlSerializer.Serialize(new IndicatorStringModel { Bar = "?" });

        Assert.Contains("Bar: \"?\"", yaml);
        var roundTrip = YamlSerializer.Deserialize<IndicatorStringModel>(yaml);

        Assert.NotNull(roundTrip);
        Assert.Equal("?", roundTrip.Bar);
    }

    [Fact]
    public void SchemaAwareDeserialization_UsesExtendedSchemaForPlainScalars()
    {
        var options = new YamlSerializerOptions
        {
            Schema = YamlSchemaKind.Extended,
            UseSchema = true,
        };

        Assert.Equal(true, YamlSerializer.Deserialize<bool>("yes", options));
        _ = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<bool>("\"yes\"", options));

        var yaml = """
            plainBool: yes
            quotedBool: "yes"
            plainNull:
            quotedNull: "null"
            binary: 0b10
            hex: 0x10
            """;
        var values = YamlSerializer.Deserialize<Dictionary<string, object?>>(yaml, options)!;

        Assert.Equal(true, values["plainBool"]);
        Assert.Equal("yes", values["quotedBool"]);
        Assert.Null(values["plainNull"]);
        Assert.Equal("null", values["quotedNull"]);
        Assert.Equal(2, values["binary"]);
        Assert.Equal(16, values["hex"]);
    }

    private sealed class IndicatorStringModel
    {
        public string? Bar { get; set; }
    }

    [Fact]
    public void TryParseUInt64_ReturnsFalseWhenTheValueOverflows()
    {
        var cases = new (string Text, bool ExpectedSuccess, ulong ExpectedValue)[]
        {
            ("0xFFFFFFFFFFFFFFFF", true, ulong.MaxValue),
            ("0x10000000000000000", false, 0),
            ("0o1777777777777777777777", true, ulong.MaxValue),
            ("0o2000000000000000000000", false, 0),
            ("0b1111111111111111111111111111111111111111111111111111111111111111", true, ulong.MaxValue),
            ("0b10000000000000000000000000000000000000000000000000000000000000000", false, 0),
            ("18446744073709551615", true, ulong.MaxValue),
            ("18446744073709551616", false, 0),
        };

        foreach (var @case in cases)
        {
            var success = YamlScalar.TryParseUInt64(@case.Text.AsSpan(), out var value);
            Assert.Equal(@case.ExpectedSuccess, success, @case.Text);
            if (success)
            {
                Assert.Equal(@case.ExpectedValue, value, @case.Text);
            }
        }
    }

    [Fact]
    public void TryParseInt64_ReturnsFalseWhenTheValueOverflows()
    {
        var cases = new (string Text, bool ExpectedSuccess, long ExpectedValue)[]
        {
            ("0x7FFFFFFFFFFFFFFF", true, long.MaxValue),
            ("-0x8000000000000000", true, long.MinValue),
            ("0x8000000000000000", false, 0),
            ("0x10000000000000000", false, 0),
            ("0o777777777777777777777", true, long.MaxValue),
            ("0o2000000000000000000000", false, 0),
            ("0b111111111111111111111111111111111111111111111111111111111111111", true, long.MaxValue),
            ("0b10000000000000000000000000000000000000000000000000000000000000000", false, 0),
        };

        foreach (var @case in cases)
        {
            var success = YamlScalar.TryParseInt64(@case.Text.AsSpan(), out var value);
            Assert.Equal(@case.ExpectedSuccess, success, @case.Text);
            if (success)
            {
                Assert.Equal(@case.ExpectedValue, value, @case.Text);
            }
        }
    }

    [Fact]
    public void Serialize_StringThatLooksLikeAnOverflowingNumber_RoundTrips()
    {
        var cases = new[]
        {
            "0x10000000000000000",
            "0o2000000000000000000000",
            "0b10000000000000000000000000000000000000000000000000000000000000000",
            "18446744073709551616",
        };

        foreach (var text in cases)
        {
            var yaml = YamlSerializer.Serialize(text);
            Assert.Equal(text, YamlSerializer.Deserialize<string>(yaml), text);
        }
    }

    [Fact]
    public void Deserialize_SchemaKeepsDecimalPrecision()
    {
        var options = new YamlSerializerOptions { UseSchema = true };

        Assert.Equal(0.1234567890123456789012345678m, YamlSerializer.Deserialize<decimal>("0.1234567890123456789012345678", options));
        Assert.Equal(1.0000000000000000000000000001m, YamlSerializer.Deserialize<decimal>("1.0000000000000000000000000001", options));
    }

    [Fact]
    public void Deserialize_SchemaSupportsDecimalsBeyondUInt64()
    {
        var options = new YamlSerializerOptions { UseSchema = true };

        Assert.Equal(decimal.MaxValue, YamlSerializer.Deserialize<decimal>("79228162514264337593543950335", options));
        Assert.Equal(decimal.MinValue, YamlSerializer.Deserialize<decimal>("-79228162514264337593543950335", options));
        Assert.Equal(18446744073709551616m, YamlSerializer.Deserialize<decimal>("18446744073709551616", options));
    }

    [Fact]
    public void Deserialize_SchemaKeepsTheBaseOfIntegerScalarsForDecimals()
    {
        var options = new YamlSerializerOptions { UseSchema = true };

        Assert.Equal(16m, YamlSerializer.Deserialize<decimal>("0x10", options));
        Assert.Equal(8m, YamlSerializer.Deserialize<decimal>("0o10", options));
    }

    [Fact]
    public void Deserialize_SchemaRejectsIntegersThatDoNotFitTheDestination()
    {
        var options = new YamlSerializerOptions { UseSchema = true };

        _ = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<int>("79228162514264337593543950335", options));
        _ = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<long>("79228162514264337593543950335", options));
    }

    [Theory]
    [InlineData("|-\n  true\n", "true")]
    [InlineData("|-\n  null\n", "null")]
    [InlineData("|-\n  123\n", "123")]
    [InlineData("|-\n  1.5\n", "1.5")]
    [InlineData(">-\n  true\n", "true")]
    [InlineData(">-\n  null\n", "null")]
    [InlineData(">-\n  123\n", "123")]
    public void Deserialize_SchemaKeepsBlockScalarsAsStrings(string yaml, string expected)
    {
        var options = new YamlSerializerOptions { UseSchema = true };

        var value = YamlSerializer.Deserialize<object>(yaml, options);

        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("|-\n  true\n", "true")]
    [InlineData(">-\n  null\n", "null")]
    public void Deserialize_BlockScalarsAreStringsWithoutSchema(string yaml, string expected)
    {
        var value = YamlSerializer.Deserialize<object>(yaml);

        Assert.Equal(expected, value);
    }

    [Fact]
    public void Deserialize_SchemaResolvesIntegerSpellings()
    {
        var options = new YamlSerializerOptions { UseSchema = true };

        Assert.Equal(12, YamlSerializer.Deserialize<int>("012", options));
        Assert.Equal(12, YamlSerializer.Deserialize<object>("012", options));
        Assert.Equal("0b101", YamlSerializer.Deserialize<object>("0b101", options));
        Assert.Equal("1_000", YamlSerializer.Deserialize<object>("1_000", options));

        var extended = new YamlSerializerOptions { UseSchema = true, Schema = YamlSchemaKind.Extended };
        Assert.Equal(5, YamlSerializer.Deserialize<object>("0b101", extended));
        Assert.Equal(1000, YamlSerializer.Deserialize<object>("1_000", extended));
    }

    // https://yaml.org/type/int.html: an underscore is ignored after the first digit or the base prefix
    [Theory]
    [InlineData("1_000", 1000)]
    [InlineData("1__0", 10)]
    [InlineData("1_", 1)]
    [InlineData("-1_0", -10)]
    [InlineData("+1_0", 10)]
    [InlineData("0_", 0)]
    [InlineData("0x_0A_74_AE", 685230)]
    [InlineData("-0x_1", -1)]
    [InlineData("0o_1_7", 15)]
    [InlineData("0b_1010_0111_0100_1010_1110", 685230)]
    [InlineData("0x1_", 1)]
    [InlineData("_1", null)]
    [InlineData("-_1", null)]
    [InlineData("+_1", null)]
    [InlineData("_-1", null)]
    [InlineData("_", null)]
    [InlineData("-_", null)]
    [InlineData("0_x10", null)]
    [InlineData("_0x10", null)]
    [InlineData("0_b1", null)]
    [InlineData("0x_", null)]
    [InlineData("0o_", null)]
    [InlineData("0b__", null)]
    [InlineData("0x_+1", null)]
    [InlineData("1 _", null)]
    [InlineData("1_ ", 1)]
    [InlineData("1_\0", null)]
    public void TryParseInteger_DigitSeparators(string text, int? expected)
    {
        Assert.Equal(expected, YamlScalar.TryParseInt64(text, out var int64) ? (int)int64 : null);
        Assert.Equal(expected, YamlScalar.TryParseInt32(text, out var int32) ? int32 : null);
        Assert.Equal(expected, YamlScalar.TryParseBigInteger(text, out System.Numerics.BigInteger bigInteger) ? (int)bigInteger : null);
        Assert.Equal(expected is < 0 ? null : expected, YamlScalar.TryParseUInt64(text, out var uint64) ? (int)uint64 : null);

        var yaml = "\"" + text.Replace("\0", "\\0", StringComparison.Ordinal) + "\"";
        Assert.Equal(expected, TryDeserialize<int>(yaml));
        Assert.Equal(expected, (int?)TryDeserialize<Int128>(yaml));
        Assert.Equal(expected is < 0 ? null : expected, (int?)TryDeserialize<UInt128>(yaml));
    }

    [Theory]
    [InlineData("1_000.5", 1000.5)]
    [InlineData("1.5_0", 1.5)]
    [InlineData("1._5", 1.5)]
    [InlineData("1_.5", 1.5)]
    [InlineData("1.5_", 1.5)]
    [InlineData("._5", 0.5)]
    [InlineData("-1_0.5", -10.5)]
    [InlineData("685.230_15e+03", 685230.15)]
    [InlineData("1_e2", 100.0)]
    [InlineData("1e_2", null)]
    [InlineData("1e2_", null)]
    [InlineData("1_0e1_0", null)]
    [InlineData("1e+_2", null)]
    [InlineData("_1.5", null)]
    [InlineData("-_1.5", null)]
    [InlineData("_.5", null)]
    [InlineData("._", null)]
    [InlineData("1.5_\0", null)]
    public void TryParseFloatingPoint_DigitSeparators(string text, double? expected)
    {
        decimal? expectedDecimal = expected is null ? null : decimal.Parse(text.Replace("_", "", StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture);
        Assert.Equal(expected, YamlScalar.TryParseDouble(text, out var number) ? number : null);
        Assert.Equal(expectedDecimal, YamlScalar.TryParseDecimal(text, out var decimalNumber) ? decimalNumber : null);
        Assert.Equal((float?)expected, YamlScalar.TryParseIeee754<float>(text, out var single) ? single : null);

        var yaml = "\"" + text.Replace("\0", "\\0", StringComparison.Ordinal) + "\"";
        Assert.Equal(expected, TryDeserialize<double>(yaml));
        Assert.Equal(expectedDecimal, TryDeserialize<decimal>(yaml));
        Assert.Equal((float?)expected, TryDeserialize<float>(yaml));
        Assert.Equal((Half?)expected, TryDeserialize<Half>(yaml));
    }

    // A text just above or below the middle of two values must not be rounded to this middle first, as a double
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Deserialize_SingleAndHalf_AreRoundedOnce(bool useSourceGeneration, bool useSchema)
    {
        const string SingleText = "1.000000059604644775390626";
        const string HalfText = "1.00048828125000000000001";
        var expectedSingle = float.Parse(SingleText, CultureInfo.InvariantCulture);
        var expectedHalf = Half.Parse(HalfText, CultureInfo.InvariantCulture);
        var options = new YamlSerializerOptions { UseSchema = useSchema };
        Assert.Equal(0x3f800001u, BitConverter.SingleToUInt32Bits(expectedSingle));
        Assert.Equal((ushort)0x3c01, BitConverter.HalfToUInt16Bits(expectedHalf));

        Assert.Equal(expectedSingle, Read<float>(SingleText));
        Assert.Equal(expectedSingle, Read<float?>(SingleText));
        Assert.Equal(expectedHalf, Read<Half>(HalfText));
        Assert.Equal(expectedHalf, Read<Half?>(HalfText));

        var holder = Read<RoundedNumbersHolder>($"Single: {SingleText}\nOptionalSingle: {SingleText}\nSingles: [{SingleText}]\nSingleKeys: {{{SingleText}: 1}}\nHalf: {HalfText}\nOptionalHalf: {HalfText}\nHalves: [{HalfText}]\nHalfKeys: {{{HalfText}: 1}}\n")!;
        Assert.Equal(expectedSingle, holder.Single);
        Assert.Equal(expectedSingle, holder.OptionalSingle);
        Assert.Equal([expectedSingle], holder.Singles!);
        Assert.Equal(expectedSingle, Assert.Single(holder.SingleKeys!).Key);
        Assert.Equal(expectedHalf, holder.Half);
        Assert.Equal(expectedHalf, holder.OptionalHalf);
        Assert.Equal([expectedHalf], holder.Halves!);
        Assert.Equal(expectedHalf, Assert.Single(holder.HalfKeys!).Key);

        Assert.Equal(float.PositiveInfinity, Read<float>(".inf"));
        Assert.Equal(float.NegativeInfinity, Read<float>("-.inf"));
        Assert.True(float.IsNaN(Read<float>(".nan")));
        Assert.Equal(float.PositiveInfinity, Read<float>("1e400"));
        Assert.Equal(Half.PositiveInfinity, Read<Half>(".INF"));
        Assert.Throws<YamlException>(() => Read<float>("NaN"));
        Assert.Throws<YamlException>(() => Read<Half>("Infinity"));

        T? Read<T>(string yaml) => useSourceGeneration
            ? YamlSerializer.Deserialize<T>(yaml, new ScalarYamlContext(options))
            : YamlSerializer.Deserialize<T>(yaml, options);
    }

    [Theory]
    [InlineData("0x10", 16d)]
    [InlineData("-0x10", -16d)]
    [InlineData("+0o17", 15d)]
    [InlineData("0b101", 5d)]
    [InlineData("0x1e1", 481d)]
    [InlineData("0x_FF", 255d)]
    [InlineData("0x10000000000000000", 18446744073709551616d)]
    [InlineData("0x", null)]
    [InlineData("0xZZ", null)]
    [InlineData("0o8", null)]
    [InlineData("0b1e1", null)]
    [InlineData("0x1.8", null)]
    [InlineData("0x10 _", null)]
    [InlineData("0x_ 10", null)]
    public void Deserialize_PrefixedIntegers_AreReadAsFractionalNumbers(string yaml, double? expected)
    {
        foreach (var useSourceGeneration in new[] { false, true })
        {
            Assert.Equal(expected, Read<double>(useSourceGeneration));
            Assert.Equal((float?)expected, Read<float>(useSourceGeneration));
            Assert.Equal(expected, (double?)Read<decimal>(useSourceGeneration));
        }

        T? Read<T>(bool useSourceGeneration)
            where T : struct
        {
            try
            {
                return useSourceGeneration ? YamlSerializer.Deserialize<T>(yaml, new ScalarYamlContext(new YamlSerializerOptions())) : YamlSerializer.Deserialize<T>(yaml);
            }
            catch (YamlException)
            {
                return null;
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_PrefixedIntegers_OutOfRange(bool useSchema)
    {
        var options = new YamlSerializerOptions { UseSchema = useSchema };
        var huge = "0x1" + new string('0', 20_000);

        Assert.Equal(decimal.MaxValue, YamlSerializer.Deserialize<decimal>("0xFFFFFFFFFFFFFFFFFFFFFFFF", options));
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<decimal>("0x1000000000000000000000000", options));
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<decimal>(huge, options));
        Assert.Equal(double.PositiveInfinity, YamlSerializer.Deserialize<double>("0x1" + new string('0', 300), options));
        Assert.Equal(double.PositiveInfinity, YamlSerializer.Deserialize<double>(huge, options));

        // The core schema has no sign before a base prefix
        if (!useSchema)
        {
            Assert.Equal(decimal.MinValue, YamlSerializer.Deserialize<decimal>("-0xFFFFFFFFFFFFFFFFFFFFFFFF", options));
            Assert.Equal(double.NegativeInfinity, YamlSerializer.Deserialize<double>("-" + huge, options));
        }
    }

    // The digits of the octal integers of the extended schema have no prefix: they must not be read again in base 10
    [Fact]
    public void Deserialize_ExtendedSchemaOctalInteger_IsReadAsDecimal()
    {
        var options = new YamlSerializerOptions { UseSchema = true, Schema = YamlSchemaKind.Extended };

        Assert.Equal(8m, YamlSerializer.Deserialize<decimal>("010", options));
        Assert.Equal(18446744073709551616m, YamlSerializer.Deserialize<decimal>("02000000000000000000000", options));
    }

    [Fact]
    public void Deserialize_SchemaIntegers_AreReadAsFloatingPointNumbers()
    {
        var core = new YamlSerializerOptions { UseSchema = true };
        var extended = new YamlSerializerOptions { UseSchema = true, Schema = YamlSchemaKind.Extended };

        Assert.Equal(16f, YamlSerializer.Deserialize<float>("0x10", core));
        Assert.Equal((Half)16, YamlSerializer.Deserialize<Half>("0x10", core));
        Assert.Equal(8f, YamlSerializer.Deserialize<float>("0o10", core));
        Assert.Equal(15f, YamlSerializer.Deserialize<float>("017", extended));
        Assert.Equal(17f, YamlSerializer.Deserialize<float>("017", core));
        Assert.Equal(1000f, YamlSerializer.Deserialize<float>("1_000", extended));
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<float>("1_000", core));
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<float>("'1'", core));

        // 2^64 + 2^40 + 1 is just above the middle of two float values, and 2^64 + 2^11 + 1 of two double values
        Assert.Equal(float.BitIncrement(18446744073709551616f), YamlSerializer.Deserialize<float>("0x10000010000000001", core));
        Assert.Equal(double.BitIncrement(18446744073709551616d), YamlSerializer.Deserialize<double>("0x10000000000000801", core));
        Assert.Equal(double.BitIncrement(18446744073709551616d), YamlSerializer.Deserialize<double>("18446744073709553665", core));
    }

#if NET11_0_OR_GREATER
    [Theory]
    [InlineData("0x10", "16")]
    [InlineData("0o10", "8")]
    [InlineData("-123", "-123")]
    [InlineData("0xFFFFFFFFFFFFFFFF", "18446744073709551615")]
    [InlineData("0x10000000000000000000000001", "1267650600228229401496703205377")]
    [InlineData("0.1000000000000000000000000000000001", "0.1000000000000000000000000000000001")]
    public void Deserialize_SchemaIntegers_AreReadAsDecimal128(string yaml, string expected)
    {
        var options = new YamlSerializerOptions { UseSchema = true };

        Assert.Equal(System.Numerics.Decimal128.Parse(expected, CultureInfo.InvariantCulture), YamlSerializer.Deserialize<System.Numerics.Decimal128>(yaml, options));
        Assert.Equal(System.Numerics.Decimal32.Parse(expected, CultureInfo.InvariantCulture), YamlSerializer.Deserialize<System.Numerics.Decimal32>(yaml, options));
        Assert.Equal(System.Numerics.Decimal64.Parse(expected, CultureInfo.InvariantCulture), YamlSerializer.Deserialize<System.Numerics.Decimal64>(yaml, options));
        Assert.Equal(System.Numerics.BFloat16.Parse(expected, CultureInfo.InvariantCulture), YamlSerializer.Deserialize<System.Numerics.BFloat16>(yaml, options));
    }
#endif

    [Theory]
    [InlineData("1e28", true)]
    [InlineData("1e29", false)]
    [InlineData("-1e29", false)]
    [InlineData("1e400", false)]
    [InlineData(".inf", false)]
    [InlineData(".nan", false)]
    [InlineData("79228162514264337593543950335", true)]
    [InlineData("-79228162514264337593543950335", true)]
    [InlineData("79228162514264337593543950336", false)]
    [InlineData("-79228162514264337593543950336", false)]
    [InlineData("79228162514264337593543950335.5", false)]
    [InlineData("0xFFFFFFFFFFFFFFFFFFFFFFFF", true)]
    [InlineData("0x1000000000000000000000000", false)]
    public void TryDeserialize_Schema_DecimalOutOfRange_ReturnsFalse(string yaml, bool expected)
    {
        foreach (var schema in (YamlSchemaKind[])[YamlSchemaKind.Core, YamlSchemaKind.Extended])
        {
            var options = new YamlSerializerOptions { UseSchema = true, Schema = schema };
            Assert.Equal(expected, YamlSerializer.TryDeserialize<decimal>(yaml, out _, options));
        }
    }

    [Theory]
    [InlineData("0X1F")]
    [InlineData("0O7")]
    [InlineData("0B1")]
    public void TryParseInt64_RejectsUppercaseBasePrefixes(string text)
    {
        Assert.False(YamlScalar.TryParseInt64(text.AsSpan(), out _));
        Assert.False(YamlScalar.TryParseUInt64(text.AsSpan(), out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_StringMember_KeepsSpellingsThatAreNotCoreNull(bool useSourceGeneration)
    {
        foreach (var text in new[] { "nULL", "NuLl", "\u00A0", "\u3000", "\u2028" })
        {
            var result = Deserialize<ScalarHolder>("Text: " + text + "\n", useSourceGeneration);

            Assert.NotNull(result);
            Assert.Equal(text, result.Text);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_UntypedMember_ResolvesPlainScalarsWithTheCoreSchemaSpellings(bool useSourceGeneration)
    {
        foreach (var text in new[] { "nULL", "tRUE", "fALSE", ".iNf", ".nAn", "NaN", "Infinity", "-Infinity", "0X1F", "0O7", "1\u00A0" })
        {
            var result = Deserialize<ScalarHolder>("Value: " + text + "\n", useSourceGeneration);

            Assert.NotNull(result);
            Assert.Equal(text, result.Value);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_UntypedMember_ReadsIntegersBeyondInt64(bool useSourceGeneration)
    {
        var result = Deserialize<ScalarHolder>("Value: 18446744073709551615\n", useSourceGeneration);

        Assert.NotNull(result);
        Assert.Equal(ulong.MaxValue, result.Value);
        Assert.Equal(ulong.MaxValue, YamlSerializer.Deserialize<object>("18446744073709551615"));
    }

    [Theory]
    [InlineData(false, "! 42", "42")]
    [InlineData(false, "! true", "true")]
    [InlineData(false, "! null", "null")]
    [InlineData(true, "! 42", "42")]
    [InlineData(true, "! true", "true")]
    [InlineData(true, "! null", "null")]
    public void Deserialize_NonSpecificTagMakesAPlainScalarAString(bool useSchema, string yaml, string expected)
    {
        var options = new YamlSerializerOptions { UseSchema = useSchema };

        Assert.Equal(expected, YamlSerializer.Deserialize<object>(yaml, options));
        Assert.Equal(expected, YamlSerializer.Deserialize<string>(yaml, options));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_Untyped_HonorsExplicitCoreTags(bool useSchema)
    {
        var options = new YamlSerializerOptions { UseSchema = useSchema };

        Assert.Equal(42L, Convert.ToInt64(YamlSerializer.Deserialize<object>("!!int \"42\"", options), CultureInfo.InvariantCulture));
        Assert.Equal(1.0, YamlSerializer.Deserialize<object>("!!float 1", options));
        Assert.Equal(true, YamlSerializer.Deserialize<object>("!!bool 'true'", options));
        Assert.Null(YamlSerializer.Deserialize<object>("!!null ''", options));
        Assert.Equal("42", YamlSerializer.Deserialize<object>("!!str 42", options));
    }

    [Theory]
    [InlineData(false, "!!int abc")]
    [InlineData(false, "!!int 4.5")]
    [InlineData(false, "!!bool yes")]
    [InlineData(false, "!!null abc")]
    [InlineData(false, "!!float 0x10")]
    [InlineData(true, "!!int abc")]
    [InlineData(true, "!!int 4.5")]
    [InlineData(true, "!!bool yes")]
    [InlineData(true, "!!null abc")]
    [InlineData(true, "!!float 0x10")]
    public void Deserialize_Untyped_RejectsContentThatDoesNotMatchItsExplicitTag(bool useSchema, string yaml)
    {
        var options = new YamlSerializerOptions { UseSchema = useSchema };

        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<object>(yaml, options));
    }

    [Theory]
    [InlineData(false, "!!int")]
    [InlineData(false, "!!float")]
    [InlineData(false, "!!bool")]
    [InlineData(false, "!!int ~")]
    [InlineData(true, "!!int")]
    [InlineData(true, "!!float")]
    [InlineData(true, "!!bool")]
    [InlineData(true, "!!int ~")]
    public void Deserialize_UntypedMember_RejectsNullContentWithAnotherExplicitTag(bool useSourceGeneration, string value)
    {
        Assert.Throws<YamlException>(() => Deserialize<ScalarHolder>("Value: " + value + "\n", useSourceGeneration));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deserialize_UntypedMember_AcceptsExplicitNullTag(bool useSourceGeneration)
    {
        var result = Deserialize<ScalarHolder>("Value: !!null\nText: !!null ~\n", useSourceGeneration);

        Assert.NotNull(result);
        Assert.Null(result.Value);
        Assert.Null(result.Text);
    }

    [Theory]
    [InlineData("0x1FFFFFFFFFFFFFFFF")]
    [InlineData("0o7777777777777777777777777")]
    [InlineData("99999999999999999999999999999999999999999999")]
    public void Serialize_StringThatLooksLikeAnIntegerOfAnyMagnitude_IsQuoted(string value)
    {
        var yaml = YamlSerializer.Serialize(new Dictionary<string, string>(StringComparer.Ordinal) { ["k"] = value });

        Assert.Equal("k: \"" + value + "\"\n", yaml);
        Assert.Equal(value, YamlSerializer.Deserialize<Dictionary<string, object>>(yaml, new YamlSerializerOptions { UseSchema = true })!["k"]);
    }

    [Theory]
    [InlineData("_2")]
    [InlineData("_1_000")]
    [InlineData("_0x10")]
    public void Serialize_StringThatStartsWithAnUnderscore_IsPlain(string value)
    {
        // A number cannot start with an underscore
        var yaml = YamlSerializer.Serialize(new List<object> { value });

        Assert.Equal("- " + value + "\n", yaml);
        Assert.Equal(value, Assert.Single(YamlSerializer.Deserialize<List<object>>(yaml)!));
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("on")]
    [InlineData("N")]
    [InlineData("Off")]
    [InlineData("2001-12-14")]
    [InlineData("0b101")]
    [InlineData("1_000")]
    public void Serialize_ExtendedSchema_QuotesStringsTheSchemaResolvesToAnotherType(string value)
    {
        var options = new YamlSerializerOptions { UseSchema = true, Schema = YamlSchemaKind.Extended };

        var yaml = YamlSerializer.Serialize(new Dictionary<string, object>(StringComparer.Ordinal) { ["a"] = value }, options);
        var result = YamlSerializer.Deserialize<Dictionary<string, object>>(yaml, options);

        Assert.NotNull(result);
        Assert.Equal(value, result["a"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Serialize_NegativeZero_KeepsItsSign(bool useSchema)
    {
        var options = new YamlSerializerOptions { UseSchema = useSchema };
        var value = new NegativeZeroHolder { Double = -0.0, Single = -0.0f, Half = -Half.Zero, Value = -0.0 };

        var yaml = YamlSerializer.Serialize(value, options);
        var result = YamlSerializer.Deserialize<NegativeZeroHolder>(yaml, options);

        Assert.Equal("Double: -0.0\nSingle: -0.0\nHalf: -0.0\nValue: -0.0\n", yaml);
        Assert.NotNull(result);
        Assert.True(double.IsNegative(result.Double));
        Assert.True(float.IsNegative(result.Single));
        Assert.True(Half.IsNegative(result.Half));
        Assert.True(double.IsNegative(Assert.IsType<double>(result.Value)));
    }

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void Serialize_DotNetFloatingPointNames_AreStillQuoted(string value)
    {
        Assert.Equal("\"" + value + "\"\n", YamlSerializer.Serialize(value));
    }

    // The parsers of the other values are not run for a long word or a text with an inner space: the strings that read as
    // another value are still quoted, the others are plain, and every string reads back as itself
    [Theory]
    [InlineData("Infinity", true)]
    [InlineData("NaN", true)]
    [InlineData("FALSE", true)]
    [InlineData("Infinityy", false)]
    [InlineData("Oankee Yilo", false)]
    [InlineData("Falsehood", false)]
    [InlineData("Nairobi", false)]
    [InlineData("893 tango street", false)]
    [InlineData("12 34", false)]
    [InlineData("1.5 kg", false)]
    [InlineData("1 _", false)]
    [InlineData("1_", true)]
    [InlineData("1__0", true)]
    [InlineData("1e_2", false)]
    [InlineData("007  __", false)]
    [InlineData("43532", true)]
    [InlineData("-1.5e3", true)]
    [InlineData("+12", true)]
    [InlineData(" 12", true)]
    [InlineData("12 ", true)]
    [InlineData("true ", true)]
    [InlineData("\ttrue", true)]
    public void Serialize_StringsThatReadAsAnotherValue_AreQuoted(string value, bool quoted)
    {
        var yaml = YamlSerializer.Serialize(new List<string> { value });

        Assert.Equal(quoted, yaml.StartsWith("- \"", StringComparison.Ordinal) || yaml.StartsWith("- '", StringComparison.Ordinal));
        Assert.Equal(value, Assert.Single(YamlSerializer.Deserialize<List<object>>(yaml)!));
        Assert.Equal(value, Assert.Single(YamlSerializer.Deserialize<List<object>>(yaml, new YamlSerializerOptions { UseSchema = true })!));
    }

    [Theory]
    [InlineData("2001-12-14 21:59:43.10 -5")]
    [InlineData("2001-12-14 21:59:43.10")]
    public void Serialize_ExtendedSchema_QuotesTimestampsWithSpaces(string value)
    {
        var options = new YamlSerializerOptions { UseSchema = true, Schema = YamlSchemaKind.Extended };

        var yaml = YamlSerializer.Serialize(new List<object> { value }, options);

        Assert.StartsWith("- \"", yaml, StringComparison.Ordinal);
        Assert.Equal(value, Assert.Single(YamlSerializer.Deserialize<List<object>>(yaml, options)!));
    }

    // The typed converters read the bytes of most scalars without decoding them: they read the values that the parsers of
    // the text give, whatever the spelling
    [Theory]
    [InlineData("0")]
    [InlineData("-0")]
    [InlineData("+5")]
    [InlineData("007")]
    [InlineData("2147483647")]
    [InlineData("2147483648")]
    [InlineData("-2147483648")]
    [InlineData("-2147483649")]
    [InlineData("4294967295")]
    [InlineData("4294967296")]
    [InlineData("123456789012345678")]
    [InlineData("9223372036854775807")]
    [InlineData("-9223372036854775808")]
    [InlineData("9223372036854775808")]
    [InlineData("18446744073709551615")]
    [InlineData("1_000")]
    [InlineData("0x1F")]
    [InlineData("0o17")]
    [InlineData("\"42\"")]
    [InlineData("' 42 '")]
    [InlineData("-")]
    [InlineData("+")]
    [InlineData("1.5")]
    [InlineData("1e3")]
    [InlineData("abc")]
    public void Deserialize_IntegersReadTheValuesOfTheTextParser(string scalar)
    {
        var text = GetScalarText(scalar);

        Assert.Equal(YamlScalar.TryParseInt32(text, out var int32) ? int32 : null, TryDeserialize<int>(scalar));
        Assert.Equal(YamlScalar.TryParseUInt32(text, out var uint32) ? uint32 : null, TryDeserialize<uint>(scalar));
        Assert.Equal(YamlScalar.TryParseInt64(text, out var int64) ? int64 : null, TryDeserialize<long>(scalar));
        Assert.Equal(YamlScalar.TryParseUInt64(text, out var uint64) ? uint64 : null, TryDeserialize<ulong>(scalar));
    }

    [Theory]
    [InlineData("1.50")]
    [InlineData("-0.0")]
    [InlineData(".5")]
    [InlineData("+.5")]
    [InlineData("-.5")]
    [InlineData("5.")]
    [InlineData("1e3")]
    [InlineData("1E+3")]
    [InlineData("1.5e-3")]
    [InlineData("1_000.5")]
    [InlineData(".inf")]
    [InlineData("-.inf")]
    [InlineData(".nan")]
    [InlineData("1,5")]
    [InlineData("0x10")]
    [InlineData("1e400")]
    [InlineData("79228162514264337593543950336")]
    [InlineData("1.0000000000000000000000000001")]
    [InlineData("\"2.5\"")]
    [InlineData("' 2.5 '")]
    [InlineData("1.5e")]
    [InlineData("NaN")]
    public void Deserialize_FloatingPointNumbersReadTheValuesOfTheTextParser(string scalar)
    {
        var text = GetScalarText(scalar);

        Assert.Equal(YamlScalar.TryParseDecimal(text, out var number) ? number : null, TryDeserialize<decimal>(scalar));
        Assert.Equal(YamlScalar.TryParseDouble(text, out var real) ? real : null, TryDeserialize<double>(scalar));
    }

    [Theory]
    [InlineData("2024-01-01T00:00:00.0000000Z")]
    [InlineData("2024-01-01T12:34:56.1234567Z")]
    [InlineData("2024-01-01T12:34:56.1234567")]
    [InlineData("2024-01-01T12:34:56.1234567+02:00")]
    [InlineData("2024-01-01T12:34:56Z")]
    [InlineData("2024-01-01")]
    [InlineData("2024-13-01T00:00:00.0000000Z")]
    [InlineData("2024-02-30T00:00:00.0000000Z")]
    [InlineData("2024-01-01T24:00:00.0000000Z")]
    [InlineData("2024-01-01X00:00:00.0000000Z")]
    [InlineData("\"2024-01-01T00:00:00.0000000Z\"")]
    public void Deserialize_DatesReadTheValuesOfTheTextParser(string scalar)
    {
        var text = GetScalarText(scalar);
        var parsed = DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var expected);

        var actual = TryDeserialize<DateTime>(scalar);

        Assert.Equal(parsed ? expected : null, actual);
        Assert.Equal(parsed ? expected.Kind : null, actual?.Kind);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("True")]
    [InlineData("TRUE")]
    [InlineData("false")]
    [InlineData("tRUE")]
    [InlineData("yes")]
    [InlineData("\"true\"")]
    [InlineData("' false '")]
    public void Deserialize_BooleansReadTheValuesOfTheTextParser(string scalar)
    {
        var text = GetScalarText(scalar);

        Assert.Equal(YamlScalar.TryParseBool(text, out var expected) ? expected : null, TryDeserialize<bool>(scalar));
    }

    [Theory]
    [InlineData("Text: null\n", null)]
    [InlineData("Text: Null\n", null)]
    [InlineData("Text: NULL\n", null)]
    [InlineData("Text: ~\n", null)]
    [InlineData("Text:\n", null)]
    [InlineData("Text: nULL\n", "nULL")]
    [InlineData("Text: nulls\n", "nulls")]
    [InlineData("Text: 'null'\n", "null")]
    [InlineData("Text: \"~\"\n", "~")]
    [InlineData("Text: !!str null\n", "null")]
    [InlineData("Text: !!null null\n", null)]
    [InlineData("Text: a null\n", "a null")]
    public void Deserialize_NullStringMembers(string yaml, string? expected)
    {
        Assert.Equal(expected, YamlSerializer.Deserialize<ScalarHolder>(yaml)!.Text);
        Assert.Equal(expected, YamlSerializer.Deserialize<ScalarHolder>(yaml, ScalarYamlContext.Default)!.Text);
    }

    // The value of a plain scalar is its text; a quoted scalar here has no escape
    private static string GetScalarText(string scalar) => scalar is ['"' or '\'', .., '"' or '\''] ? scalar[1..^1] : scalar;

    private static T? TryDeserialize<T>(string scalar)
        where T : struct
        => YamlSerializer.TryDeserialize<T>(scalar, out var value) ? value : null;

    private static T? Deserialize<T>(string yaml, bool useSourceGeneration)
        => useSourceGeneration
            ? YamlSerializer.Deserialize<T>(yaml, ScalarYamlContext.Default)
            : YamlSerializer.Deserialize<T>(yaml);

    internal sealed class ScalarHolder
    {
        public string? Text { get; set; }

        public object? Value { get; set; }
    }

    internal sealed class RoundedNumbersHolder
    {
        public float Single { get; set; }

        public float? OptionalSingle { get; set; }

        public List<float>? Singles { get; set; }

        public Dictionary<float, int>? SingleKeys { get; set; }

        public Half Half { get; set; }

        public Half? OptionalHalf { get; set; }

        public List<Half>? Halves { get; set; }

        public Dictionary<Half, int>? HalfKeys { get; set; }
    }

    private sealed class NegativeZeroHolder
    {
        public double Double { get; set; }

        public float Single { get; set; }

        public Half Half { get; set; }

        public object? Value { get; set; }
    }
}

#pragma warning disable MA0048 // File name must match type name
[YamlSerializable(typeof(YamlScalarTests.ScalarHolder))]
[YamlSerializable(typeof(YamlScalarTests.RoundedNumbersHolder))]
[YamlSerializable(typeof(float))]
[YamlSerializable(typeof(double))]
[YamlSerializable(typeof(decimal))]
[YamlSerializable(typeof(float?))]
[YamlSerializable(typeof(Half))]
[YamlSerializable(typeof(Half?))]
internal sealed partial class ScalarYamlContext : YamlSerializerContext
{
    public ScalarYamlContext()
    {
    }

    public ScalarYamlContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}
