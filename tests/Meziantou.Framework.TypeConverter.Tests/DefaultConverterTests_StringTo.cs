using Meziantou.Xunit;

namespace Meziantou.Framework.Tests;

public class DefaultConverterTests_StringTo
{
    [Flags]
    private enum SampleEnum
    {
        None = 0x0,
        Option1 = 0x1,
        Option2 = 0x2,
        Option3 = 0x4,
    }

    [Fact]
    public void TryConvert_StringToInt32_ValidValue()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("42", cultureInfo, out int value);
        Assert.True(converted);
        Assert.Equal(42, value);
    }

    [Fact]
    public void TryConvert_StringToInt32_EmptyString()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("", cultureInfo, out int _);
        Assert.False(converted);
    }

    [Fact]
    public void TryConvert_StringToNullableInt32_ValidInteger()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("42", cultureInfo, out int? value);
        Assert.True(converted);
        Assert.Equal(42, value);
    }

    [Fact]
    public void TryConvert_StringToNullableInt32_EmptyString()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("", cultureInfo, out int? value);
        Assert.True(converted);
        Assert.Null(value);
    }

    [Fact]
    public void TryConvert_StringToEnum_ValueAsString()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("2", cultureInfo, out SampleEnum value);
        Assert.True(converted);
        Assert.Equal(SampleEnum.Option2, value);
    }

    [Fact]
    public void TryConvert_StringToEnum_CommaSeparatedString()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("Option1, Option2", cultureInfo, out SampleEnum value);
        Assert.True(converted);
        Assert.Equal(SampleEnum.Option1 | SampleEnum.Option2, value);
    }

    [Fact]
    public void TryConvert_StringToEnum_CommaSeparatedStringAndInt()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("Option1, 2", cultureInfo, out SampleEnum value);
        Assert.True(converted);
        Assert.Equal(SampleEnum.Option1 | SampleEnum.Option2, value);
    }

    [Fact]
    public void TryConvert_StringToEnum_HexadecimalValue_ReturnsEnum()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("0x2", typeof(SampleEnum), cultureInfo, out var value);
        Assert.True(converted);
        Assert.IsType<SampleEnum>(value);
        Assert.Equal(SampleEnum.Option2, value);
    }

    [Fact]
    public void TryConvert_StringToNullableEnum_HexadecimalValue()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("0x2", typeof(SampleEnum?), cultureInfo, out var value);
        Assert.True(converted);
        Assert.IsType<SampleEnum>(value);
        Assert.Equal(SampleEnum.Option2, value);
    }

    private enum ByteEnum : byte
    {
        None = 0,
        First = 1,
        Max = 255,
    }

    private enum LongEnum : long
    {
        None = 0,
        Big = 4294967296L,
    }

    [Theory]
    [InlineData("Option1")]
    [InlineData("option1")]
    [InlineData("OPTION1")]
    public void TryConvert_StringToEnum_IsCaseInsensitive(string text)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(text, cultureInfo, out SampleEnum value);
        Assert.True(converted);
        Assert.Equal(SampleEnum.Option1, value);
    }

    // Enums whose underlying type is not Int32 must round-trip through the same path
    [Fact]
    public void TryConvert_StringToEnum_NonInt32UnderlyingType()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;

        Assert.True(converter.TryChangeType("Max", cultureInfo, out ByteEnum byteValue));
        Assert.Equal(ByteEnum.Max, byteValue);

        Assert.True(converter.TryChangeType("255", cultureInfo, out ByteEnum byteFromNumber));
        Assert.Equal(ByteEnum.Max, byteFromNumber);

        Assert.True(converter.TryChangeType("Big", cultureInfo, out LongEnum longValue));
        Assert.Equal(LongEnum.Big, longValue);

        Assert.True(converter.TryChangeType("4294967296", cultureInfo, out LongEnum longFromNumber));
        Assert.Equal(LongEnum.Big, longFromNumber);
    }

    [Theory]
    [InlineData("NotAnOption")]
    [InlineData("")]
    [InlineData("Option1, NotAnOption")]
    public void TryConvert_StringToEnum_InvalidValue(string text)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(text, cultureInfo, out SampleEnum value);
        Assert.False(converted);
        Assert.Equal(default, value);
    }

    [Fact]
    public void TryConvert_StringToNullableEnum()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;

        Assert.True(converter.TryChangeType("Option2", cultureInfo, out SampleEnum? value));
        Assert.Equal(SampleEnum.Option2, value);

        Assert.True(converter.TryChangeType("", cultureInfo, out SampleEnum? empty));
        Assert.Null(empty);
    }

    // A boxed Nullable<T> that has a value is a boxed T
    [Theory]
    [InlineData("42", typeof(int?), 42)]
    [InlineData("-1", typeof(int?), -1)]
    [InlineData("3000000000", typeof(long?), 3000000000L)]
    [InlineData("255", typeof(byte?), (byte)255)]
    [InlineData("true", typeof(bool?), true)]
    [InlineData("1.5", typeof(double?), 1.5d)]
    [InlineData("x", typeof(char?), 'x')]
    [InlineData("Option2", typeof(SampleEnum?), SampleEnum.Option2)]
    [InlineData("Option1, Option3", typeof(SampleEnum?), SampleEnum.Option1 | SampleEnum.Option3)]
    [InlineData("4", typeof(SampleEnum?), SampleEnum.Option3)]
    [InlineData("Friday", typeof(DayOfWeek?), DayOfWeek.Friday)]
    public void TryConvert_StringToNullable_ReturnsBoxedUnderlyingValue(string text, Type conversionType, object expected)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;

        Assert.True(converter.TryChangeType(text, conversionType, cultureInfo, out var value));
        Assert.NotNull(value);
        Assert.Equal(Nullable.GetUnderlyingType(conversionType), value.GetType());
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData(typeof(int?))]
    [InlineData(typeof(SampleEnum?))]
    [InlineData(typeof(DayOfWeek?))]
    [InlineData(typeof(Guid?))]
    public void TryConvert_StringToNullable_NullOrWhiteSpaceIsNull(Type conversionType)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;

        foreach (var text in new[] { null, "", " ", "\t" })
        {
            Assert.True(converter.TryChangeType(text, conversionType, cultureInfo, out var value));
            Assert.Null(value);
        }
    }

    [Theory]
    [InlineData("abc", typeof(int?))]
    [InlineData("Option9", typeof(SampleEnum?))]
    [InlineData("300", typeof(byte?))]
    public void TryConvert_StringToNullable_InvalidValue(string text, Type conversionType)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;

        Assert.False(converter.TryChangeType(text, conversionType, cultureInfo, out var value));
        Assert.Null(value);
    }

    [Fact]
    public void TryConvert_StringToNullableLong()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("3000000000", cultureInfo, out long? value);
        Assert.True(converted);
        Assert.Equal(3000000000L, value);
    }

    [Fact]
    public void TryConvert_StringToCultureInfo_CultureAsString()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("fr-FR", cultureInfo, out CultureInfo? value);
        Assert.True(converted);
        Assert.NotNull(value);
        Assert.Equal("fr-FR", value.Name);
    }

    [Fact]
    public void TryConvert_StringToCultureInfo_NeutralCultureAsString()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("es", cultureInfo, out CultureInfo? value);
        Assert.True(converted);
        Assert.NotNull(value);
        Assert.Equal("es", value.Name);
    }

    [Fact, RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void TryConvert_StringToCultureInfo_LcidAsString()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("1033", cultureInfo, out CultureInfo? value);

        if (OperatingSystem.IsWindows())
        {
            Assert.True(converted);
            Assert.NotNull(value);
            Assert.Equal("en-US", value.Name);
        }
        else
        {
            Assert.False(converted);
        }
    }

    [Fact, RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void TryConvert_StringToCultureInfo_InvalidCulture()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("dfgnksdfklgfg", cultureInfo, out CultureInfo? _);
        Assert.False(converted);
    }

    [Fact]
    public void TryConvert_StringToCultureInfo_EmptyString()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("", cultureInfo, out CultureInfo? value);
        Assert.True(converted);
        Assert.Equal(CultureInfo.InvariantCulture, value);
    }

    [Fact]
    public void TryConvert_StringToCultureInfo_NullValue()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        string? inputValue = null;
        var converted = converter.TryChangeType<CultureInfo>(inputValue, cultureInfo, out var value);
        Assert.True(converted);
        Assert.Null(value);
    }

    [Fact]
    public void TryConvert_StringToUri_EmptyString()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("", cultureInfo, out Uri? value);
        Assert.True(converted);
        Assert.Null(value);
    }

    [Fact]
    public void TryConvert_StringToUri_RelativeUri()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("test.png", cultureInfo, out Uri? value);
        Assert.True(converted);
        Assert.Equal(new Uri("test.png", UriKind.Relative), value);
    }

    [Fact]
    public void TryConvert_StringToUri_AbsoluteUri()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("https://meziantou.net", cultureInfo, out Uri? value);
        Assert.True(converted);
        Assert.Equal(new Uri("https://meziantou.net", UriKind.Absolute), value);
    }

    [Fact]
    public void TryConvert_StringToTimeSpan()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("12:30", cultureInfo, out TimeSpan value);
        Assert.True(converted);
        Assert.Equal(new TimeSpan(12, 30, 0), value);
    }

    [Fact]
    public void TryConvert_StringToGuid()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("2d8a54aa-569b-404f-933b-693918885dba", cultureInfo, out Guid value);
        Assert.True(converted);
        Assert.Equal(new Guid("2d8a54aa-569b-404f-933b-693918885dba"), value);
    }

    [Fact]
    public void TryConvert_StringToDecimal()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("42.24", cultureInfo, out decimal value);
        Assert.True(converted);
        Assert.Equal(42.24m, value);
    }

    [Fact]
    public void TryConvert_StringToByteArray_Base16_Prefixed()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("0x0AFF", cultureInfo, out byte[]? value);
        Assert.True(converted);
        Assert.NotNull(value);
        Assert.Equal([0x0A, 0xFF], value);
    }

    [Fact]
    public void TryConvert_StringToByteArray_Base64()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("AQIDBA==", cultureInfo, out byte[]? value);
        Assert.True(converted);
        Assert.NotNull(value);
        Assert.Equal([1, 2, 3, 4], value);
    }

    [Fact]
    public void TryConvert_StringToByteArray_Base64_Invalid()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("AQIDBA=", cultureInfo, out byte[]? _);
        Assert.False(converted);
    }

    [Fact]
    public void TryConvert_StringToDateTime()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("2018/06/24 14:21:01", cultureInfo, out DateTime value);
        Assert.True(converted);
        Assert.Equal(new DateTime(2018, 06, 24, 14, 21, 01), value);
    }

    [Fact]
    public void TryConvert_StringToDateTimeOffset()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("2018/06/24 14:21:01+0230", cultureInfo, out DateTimeOffset value);
        Assert.True(converted);
        Assert.Equal(new DateTimeOffset(2018, 06, 24, 14, 21, 01, new TimeSpan(2, 30, 0)), value);
    }

    [Fact]
    public void TryConvert_StringToByteArray_Base16()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("0d0102", cultureInfo, out byte[]? value);
        Assert.True(converted);
        Assert.NotNull(value);
        Assert.Equal([0x0d, 0x01, 0x02], value);
    }

    [Fact]
    public void TryConvert_StringToByteArray_Base16Prefixed()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("0x0d01", cultureInfo, out byte[]? value);
        Assert.True(converted);
        Assert.NotNull(value);
        Assert.Equal([0x0d, 0x01], value);
    }

    [Theory]
    [InlineData("True")]
    [InlineData("true")]
    [InlineData("t")]
    [InlineData("yes")]
    [InlineData("y")]
    public void TryConvert_StringToBoolean_TrueValue(string text)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(text, cultureInfo, out bool value);
        Assert.True(converted);
        Assert.True(value);
    }

    [Theory]
    [InlineData("False")]
    [InlineData("false")]
    [InlineData("f")]
    [InlineData("No")]
    [InlineData("n")]
    public void TryConvert_StringToBoolean_FalseValue(string text)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(text, cultureInfo, out bool value);
        Assert.True(converted);
        Assert.False(value);
    }

    // A character gives the same result as the text that contains it
    [Theory]
    [InlineData('N', false)]
    [InlineData('n', false)]
    [InlineData('F', false)]
    [InlineData('0', false)]
    [InlineData('Y', true)]
    [InlineData('t', true)]
    [InlineData('1', true)]
    [InlineData('x', null)]
    [InlineData(' ', null)]
    [InlineData('\0', null)]
    [InlineData('\u0001', null)]
    public void TryConvert_CharToBoolean(char input, bool? expected)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        foreach (var value in new object[] { input, input.ToString() })
        {
            Assert.Equal(expected is not null, converter.TryChangeType(value, cultureInfo, out bool result));
            Assert.Equal(expected ?? false, result);
        }
    }

    [Theory]
    [InlineData("trueish")]
    [InlineData("truefalse")]
    [InlineData("falsehood")]
    [InlineData("true false")]
    [InlineData("yesterday")]
    public void TryConvert_StringToBoolean_InvalidValue(string text)
    {
        var converter = new DefaultConverter();
        Assert.False(converter.TryChangeType(text, CultureInfo.InvariantCulture, out bool value));
        Assert.False(value);
        Assert.True(converter.ChangeType(text, defaultValue: true, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("0x1F", 31)]
    [InlineData("0X1F", 31)]
    [InlineData("0x0", 0)]
    [InlineData("0xff", 255)]
    public void TryConvert_HexStringToInt32(string text, int expected)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(text, cultureInfo, out int value);
        Assert.True(converted);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("0x1F", 31L)]
    [InlineData("0xFFFFFFFFFF", 1099511627775L)]
    public void TryConvert_HexStringToInt64(string text, long expected)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(text, cultureInfo, out long value);
        Assert.True(converted);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("0x0A")]
    [InlineData("0x7F")]
    public void TryConvert_HexStringToByte(string text)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(text, cultureInfo, out byte value);
        Assert.True(converted);
        Assert.Equal(Convert.ToByte(text[2..], fromBase: 16), value);
    }

    // A string starting with 'x' or '0x' used to combine NumberStyles.AllowHexSpecifier with
    // NumberStyles.Integer, which the BCL rejects with an ArgumentException.
    [Theory]
    [InlineData("xyz")]
    [InlineData("X-Men")]
    [InlineData("x")]
    [InlineData("0x")]
    [InlineData("0xZZ")]
    public void TryConvert_StringStartingWithX_DoesNotThrow(string text)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;

        Assert.False(converter.TryChangeType(text, cultureInfo, out int _));
        Assert.False(converter.TryChangeType(text, cultureInfo, out long _));
        Assert.False(converter.TryChangeType(text, cultureInfo, out short _));
        Assert.False(converter.TryChangeType(text, cultureInfo, out byte _));
        Assert.False(converter.TryChangeType(text, cultureInfo, out sbyte _));
        Assert.False(converter.TryChangeType(text, cultureInfo, out uint _));
        Assert.False(converter.TryChangeType(text, cultureInfo, out ulong _));
        Assert.False(converter.TryChangeType(text, cultureInfo, out ushort _));
        Assert.False(converter.TryChangeType(text, cultureInfo, out float _));
        Assert.False(converter.TryChangeType(text, cultureInfo, out double _));
        Assert.False(converter.TryChangeType(text, cultureInfo, out decimal _));
        Assert.False(converter.TryChangeType(text, cultureInfo, out int? _));
    }

    // Hexadecimal notation is not supported by the floating-point types
    [Fact]
    public void TryConvert_HexStringToDouble_ReturnsFalse()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType("0x1F", cultureInfo, out double _);
        Assert.False(converted);
    }

    // A word starting with 'x' is no longer treated as a hexadecimal literal
    [Fact]
    public void TryConvert_StringWithoutHexPrefix_IsNotParsedAsHexadecimal()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        Assert.False(converter.TryChangeType("xA", cultureInfo, out byte _));
    }

    // These used to reach the TypeDescriptor fallback because NumberStyles.Integer
    // rejects the decimal separator, the thousands separator and the exponent
    [Theory]
    [InlineData("1.5e3", 1500d)]
    [InlineData("42.24", 42.24d)]
    [InlineData("-0.5", -0.5d)]
    public void TryConvert_StringToDouble_SupportsFloatingPointNotation(string text, double expected)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(text, cultureInfo, out double value);
        Assert.True(converted);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("42.24")]
    [InlineData("1,234.56")]
    public void TryConvert_StringToDecimal_SupportsSeparators(string text)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(text, cultureInfo, out decimal value);
        Assert.True(converted);
        Assert.Equal(decimal.Parse(text, NumberStyles.Float | NumberStyles.AllowThousands, cultureInfo), value);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("AQ==", "01")]
    [InlineData("AQ ID BA==", "01020304")]
    [InlineData("0a1b", "D1AD5B")] // Also valid hexadecimal, but base64 has priority
    [InlineData("ab cd", "69B71D")]
    [InlineData("0x", "")]
    [InlineData("0X0a1b", "0A1B")]
    [InlineData("0A1B2C", "0A1B2C")]
    public void TryConvert_StringToByteArray_ValidText(string text, string expectedHex)
    {
        var converter = new DefaultConverter();
        var converted = converter.TryChangeType(text, CultureInfo.InvariantCulture, out byte[]? value);
        Assert.True(converted);
        Assert.Equal(Convert.FromHexString(expectedHex), value);
    }

    [Theory]
    [InlineData("AQ")]
    [InlineData("AQIDBA===")]
    [InlineData("0x0")]
    [InlineData("0xGG")]
    [InlineData("0x0A 1B")]
    [InlineData("not base64")]
    [InlineData("é")]
    public void TryConvert_StringToByteArray_InvalidText(string text)
    {
        var converter = new DefaultConverter();
        var converted = converter.TryChangeType(text, CultureInfo.InvariantCulture, out byte[]? value);
        Assert.False(converted);
        Assert.Null(value);
    }

    [Theory]
    [InlineData(191)]
    [InlineData(192)]
    [InlineData(193)]
    [InlineData(301)]
    public void TryConvert_StringToByteArray_LongText(int length)
    {
        var converter = new DefaultConverter();
        var bytes = new byte[length];
        for (var i = 0; i < bytes.Length; i++)
        {
            bytes[i] = (byte)(i * 7);
        }

        Assert.True(converter.TryChangeType(Convert.ToBase64String(bytes), CultureInfo.InvariantCulture, out byte[]? base64Value));
        Assert.Equal(bytes, base64Value);

        Assert.True(converter.TryChangeType("0x" + Convert.ToHexString(bytes), CultureInfo.InvariantCulture, out byte[]? prefixedValue));
        Assert.Equal(bytes, prefixedValue);

        // The length of the hexadecimal text of an odd number of bytes is not a multiple of 4: it is not valid base64
        if (length % 2 is 1)
        {
            Assert.True(converter.TryChangeType(Convert.ToHexString(bytes), CultureInfo.InvariantCulture, out byte[]? hexValue));
            Assert.Equal(bytes, hexValue);
        }
    }

    [Theory]
    [InlineData(typeof(int), "abc")]
    [InlineData(typeof(int), "3000000000")]
    [InlineData(typeof(double), "abc")]
    [InlineData(typeof(decimal), "abc")]
    [InlineData(typeof(bool), "true")]
    [InlineData(typeof(bool), "abc")]
    [InlineData(typeof(char), "abc")]
    [InlineData(typeof(Guid), "abc")]
    [InlineData(typeof(DateTime), "abc")]
    [InlineData(typeof(DateTimeOffset), "abc")]
    [InlineData(typeof(TimeSpan), "abc")]
    [InlineData(typeof(TimeSpan), "99999999.00:00:00")]
    [InlineData(typeof(DayOfWeek), "abc")]
    [InlineData(typeof(FileAttributes), "ReadOnly, abc")]
    [InlineData(typeof(DateTime?), "abc")]
    [InlineData(typeof(byte[]), "0A1B2C")]
    [InlineData(typeof(byte[]), "not base64")]
    public void TryConvert_DoesNotThrowInternally(Type type, string text)
    {
        var converter = new DefaultConverter();
        var threadId = Environment.CurrentManagedThreadId;
        var exceptions = new List<Exception>();
        EventHandler<System.Runtime.ExceptionServices.FirstChanceExceptionEventArgs> handler = (_, e) =>
        {
            if (Environment.CurrentManagedThreadId == threadId)
            {
                exceptions.Add(e.Exception);
            }
        };

        AppDomain.CurrentDomain.FirstChanceException += handler;
        try
        {
            converter.TryChangeType(text, type, CultureInfo.InvariantCulture, out _);
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= handler;
        }

        Assert.Empty(exceptions);
    }
}
