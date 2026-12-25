using Meziantou.Xunit;

namespace Meziantou.Framework.Tests;

public class DefaultConverterTests_Int32To
{
    [Fact, RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void TryConvert_Int32ToCultureInfo_LcidAsInt()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(1033, cultureInfo, out CultureInfo? value);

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

    [Fact]
    public void TryConvert_Int32ToInt64()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(15, cultureInfo, out long value);
        Assert.True(converted);
        Assert.Equal(15L, value);
    }

    [Fact]
    public void TryConvert_Int32ToInt16()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(15, cultureInfo, out short value);
        Assert.True(converted);
        Assert.Equal(15, value);
    }

    [Fact]
    public void TryConvert_Int32ToUInt16()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(15, cultureInfo, out ushort value);
        Assert.True(converted);
        Assert.Equal(15, value);
    }

    [Fact]
    public void TryConvert_Int32ToNullableInt64()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(12, typeof(long?), cultureInfo, out var value);
        Assert.True(converted);
        Assert.IsType<long>(value);
        Assert.Equal(12L, value);
    }

    [Fact]
    public void TryConvert_Int32ToNullableInt64_Generic()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(12, cultureInfo, out long? value);
        Assert.True(converted);
        Assert.Equal(12L, value);
    }

    [Fact]
    public void TryConvert_Int32ToNullableEnum()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(2, typeof(DayOfWeek?), cultureInfo, out var value);
        Assert.True(converted);
        Assert.IsType<DayOfWeek>(value);
        Assert.Equal(DayOfWeek.Tuesday, value);
    }

    [Fact]
    public void TryConvert_Int32ToNullableInt32()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(42, typeof(int?), cultureInfo, out var value);
        Assert.True(converted);
        Assert.IsType<int>(value);
        Assert.Equal(42, value);

        Assert.True(converter.TryChangeType(value, cultureInfo, out int roundTrip));
        Assert.Equal(42, roundTrip);
    }

    [Theory]
    [InlineData(typeof(DayOfWeek))]
    [InlineData(typeof(DayOfWeek?))]
    public void TryConvert_DoubleToEnum_ReturnsEnum(Type conversionType)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(1.5d, conversionType, cultureInfo, out var value);
        Assert.True(converted);
        Assert.IsType<DayOfWeek>(value);
        Assert.Equal(DayOfWeek.Tuesday, value);
    }

    [Theory]
    [InlineData(300, typeof(byte?))]
    [InlineData(-1, typeof(uint?))]
    [InlineData(1, typeof(Guid?))]
    [InlineData(1, typeof(DateTime?))]
    public void TryConvert_Int32ToNullable_InvalidValue(int input, Type conversionType)
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(input, conversionType, cultureInfo, out var value);
        Assert.False(converted);
        Assert.Null(value);
    }

    [Fact]
    public void TryConvert_ObjectToNullableInt32_InvalidValue()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(new object(), typeof(int?), cultureInfo, out var value);
        Assert.False(converted);
        Assert.Null(value);
    }

    [Fact]
    public void TryConvert_Int32ToByteArray()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        var converted = converter.TryChangeType(0x12345678, cultureInfo, out byte[]? value);
        Assert.True(converted);
        Assert.NotNull(value);
        Assert.Equal([0x78, 0x56, 0x34, 0x12], value);
    }

    // CultureInfo.GetCultureInfo throws an ArgumentOutOfRangeException for these identifiers, on Windows
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    [InlineData("0")]
    [InlineData("-1")]
    public void TryConvert_InvalidLcidToCultureInfo(object input)
    {
        var converter = new DefaultConverter();
        Assert.False(converter.TryChangeType(input, CultureInfo.InvariantCulture, out CultureInfo? value));
        Assert.Null(value);
        Assert.Same(CultureInfo.InvariantCulture, converter.ChangeType(input, CultureInfo.InvariantCulture, CultureInfo.InvariantCulture));
    }

    private enum SByteEnum : sbyte
    {
        Negative = -2,
    }

    [Fact]
    public void TryConvert_SByteToByteArray()
    {
        var converter = new DefaultConverter();
        var cultureInfo = CultureInfo.InvariantCulture;
        foreach (var (input, expected) in new (object, byte)[] { ((sbyte)-1, 0xFF), (sbyte.MinValue, 0x80), ((sbyte)0, 0x00), (sbyte.MaxValue, 0x7F), (SByteEnum.Negative, 0xFE) })
        {
            Assert.True(converter.TryChangeType(input, cultureInfo, out byte[]? value));
            Assert.Equal([expected], value);
        }
    }

    public static TheoryData<object, bool> NumbersToBoolean() => new()
    {
        { 0.4d, true },
        { -0.4d, true },
        { double.Epsilon, true },
        { double.MaxValue, true },
        { double.PositiveInfinity, true },
        { double.NaN, true },
        { 0d, false },
        { -0d, false },
        { 0.4f, true },
        { float.NaN, true },
        { 0f, false },
        { 0.5m, true },
        { decimal.MaxValue, true },
        { 0m, false },
        { ulong.MaxValue, true },
        { 0ul, false },
        { 2, true },
        { 0, false },
    };

    [Theory]
    [MemberData(nameof(NumbersToBoolean))]
    public void TryConvert_NumberToBoolean(object input, bool expected)
    {
        var converter = new DefaultConverter();
        Assert.True(converter.TryChangeType(input, CultureInfo.InvariantCulture, out bool value));
        Assert.Equal(expected, value);
    }
}
